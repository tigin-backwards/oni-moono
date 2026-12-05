/* Moono's sandbox on Linux (docs/SANDBOX.md, "Linux").
 *
 * The launcher (Sandbox/SandboxLinux.cs, outside the sandbox) starts this executable with
 * ONI_MOONO_SANDBOX_RULES, the sandbox's rules as lines of "KIND VALUE". crash_start forks the
 * game as always; the game, before any runtime loads, applies them:
 *  - Landlock: the files it may read (`ro`), read and write (`rw`), the devices it may use
 *    (`dev`) and the folders whose names it may list (`list`); nothing else. Network rules (ABI 4) refuse every TCP bind and connect of its own, and
 *    the scopes (ABI 6) its abstract Unix sockets out of the sandbox and its signals to processes
 *    outside it.
 *  - seccomp: no programs (execve, execveat), no ptrace or other processes' memory, no
 *    namespaces, mounts, keyrings, BPF, io_uring (whose operations pass by seccomp), no terminal
 *    input (TIOCSTI); sockets: Unix (not datagram) and netlink, and the internet's only at
 *    `level relaxed`, none listening. connect and bind go to the watcher (SECCOMP_RET_USER_NOTIF);
 *    no seccomp listener of the game's own, no limits on other processes and its parent-death
 *    signal kept, so the watcher answers them for as long as the game runs.
 * The watcher, this process's parent and outside the sandbox, answers those: Landlock has no rule
 * for connecting to a Unix socket by its path, so the watcher allows only the ones the launcher
 * named (`unix`, `abstract`: the display, the sound server, the launcher's broker) and, at relaxed,
 * the internet but the local machine and network (`dns` excepted). It does the connect itself on
 * the game's own socket (pidfd_getfd: the same socket), so what it checked is what it connects
 * to: the game can't change the address in between. Refusals go to the launcher's block log
 * (`broker`), as the game's own do. */

#define _GNU_SOURCE
#include "sandbox_linux.h"

#include <arpa/inet.h>
#include <errno.h>
#include <fcntl.h>
#include <ifaddrs.h>
#include <linux/audit.h>
#include <linux/filter.h>
#include <linux/netlink.h>
#include <linux/seccomp.h>
#include <netinet/in.h>
#include <poll.h>
#include <signal.h>
#include <pthread.h>
#include <stddef.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ioctl.h>
#include <sys/prctl.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/syscall.h>
#include <sys/uio.h>
#include <sys/un.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>

#define EXPORT __attribute__((visibility("default")))

/* Landlock (linux/landlock.h, which the Steam Runtime's headers predate). */
#define LL_CREATE_RULESET_VERSION (1U << 0)
#define LL_RULE_PATH_BENEATH 1
#define LL_EXECUTE (1ULL << 0)
#define LL_WRITE_FILE (1ULL << 1)
#define LL_READ_FILE (1ULL << 2)
#define LL_READ_DIR (1ULL << 3)
#define LL_REMOVE_DIR (1ULL << 4)
#define LL_REMOVE_FILE (1ULL << 5)
#define LL_MAKE_CHAR (1ULL << 6)
#define LL_MAKE_DIR (1ULL << 7)
#define LL_MAKE_REG (1ULL << 8)
#define LL_MAKE_SOCK (1ULL << 9)
#define LL_MAKE_FIFO (1ULL << 10)
#define LL_MAKE_BLOCK (1ULL << 11)
#define LL_MAKE_SYM (1ULL << 12)
#define LL_REFER (1ULL << 13)
#define LL_TRUNCATE (1ULL << 14)
#define LL_IOCTL_DEV (1ULL << 15)
#define LL_NET_BIND_TCP (1ULL << 0)
#define LL_NET_CONNECT_TCP (1ULL << 1)
#define LL_SCOPE_ABSTRACT_UNIX_SOCKET (1ULL << 0)
#define LL_SCOPE_SIGNAL (1ULL << 1)
#define LL_FILE_RIGHTS (LL_EXECUTE | LL_WRITE_FILE | LL_READ_FILE | LL_TRUNCATE | LL_IOCTL_DEV)

struct ll_ruleset_attr { uint64_t handled_access_fs, handled_access_net, scoped; };
struct ll_path_beneath { uint64_t allowed_access; int32_t parent_fd; } __attribute__((packed));

/* x86-64 system calls, by number (the headers here may predate some). */
enum
{
    NR_open = 2, NR_ioctl = 16, NR_truncate = 76, NR_prctl = 157, NR_prlimit64 = 302, NR_openat = 257, NR_openat2 = 437, NR_listen = 50,
    NR_socket = 41, NR_connect = 42, NR_sendto = 44, NR_sendmsg = 46, NR_bind = 49, NR_socketpair = 53, NR_clone = 56, NR_fork = 57, NR_vfork = 58, NR_execve = 59,
    NR_ptrace = 101, NR_syslog = 103, NR_uselib = 134, NR_vhangup = 153, NR_pivot_root = 155,
    NR_acct = 163, NR_mount = 165, NR_umount2 = 166, NR_swapon = 167, NR_swapoff = 168,
    NR_reboot = 169, NR_iopl = 172, NR_ioperm = 173, NR_init_module = 175, NR_delete_module = 176,
    NR_quotactl = 179, NR_lookup_dcookie = 212, NR_kexec_load = 246, NR_add_key = 248,
    NR_request_key = 249, NR_keyctl = 250, NR_unshare = 272, NR_perf_event_open = 298,
    NR_fanotify_init = 300, NR_name_to_handle_at = 303, NR_open_by_handle_at = 304, NR_setns = 308,
    NR_process_vm_readv = 310, NR_process_vm_writev = 311, NR_kcmp = 312, NR_finit_module = 313,
    NR_seccomp = 317, NR_kexec_file_load = 320, NR_bpf = 321, NR_execveat = 322,
    NR_userfaultfd = 323, NR_io_uring_setup = 425, NR_io_uring_enter = 426,
    NR_io_uring_register = 427, NR_open_tree = 428, NR_move_mount = 429, NR_fsopen = 430,
    NR_fsconfig = 431, NR_fsmount = 432, NR_fspick = 433, NR_pidfd_open = 434, NR_clone3 = 435,
    NR_sendmmsg = 307, NR_pidfd_getfd = 438, NR_process_madvise = 440, NR_mount_setattr = 442,
    NR_landlock_create_ruleset = 444, NR_landlock_add_rule = 445, NR_landlock_restrict_self = 446,
};

#define CLONE_THREAD_FLAG 0x00010000u
#define CLONE_NAMESPACES 0x7E020000u /* NEWNS | NEWCGROUP | NEWUTS | NEWIPC | NEWUSER | NEWPID | NEWNET */
#define IOCTL_TIOCSTI 0x5412
#define IOCTL_TIOCLINUX 0x541C
#define SECCOMP_NEW_LISTENER_FLAG 8u   /* SECCOMP_FILTER_FLAG_NEW_LISTENER */
#define OPEN_TRUNC 01000u              /* O_TRUNC */

/* ----- The rules ----- */

enum { LEVEL_RELAXED = 1, LEVEL_STANDARD = 2, LEVEL_STRICT = 3 };

typedef struct { char kind[12]; char *value; } rule_t;

static char *rules_text;
static rule_t *rules;
static int rule_count;
static int level;
static const char *broker_path;
static int channel[2] = { -1, -1 };

/* What the game applied, for moono_sandbox_applied (Player.log). */
static char applied[2048];

static int parse_rules(char *text)
{
    int most = 1;
    for (char *c = text; *c; c++) if (*c == '\n') most++;
    rules = calloc((size_t)most, sizeof *rules);
    if (!rules) return 0;
    for (char *line = text; line && *line;)
    {
        char *next = strchr(line, '\n');
        if (next) *next++ = 0;
        char *space = strchr(line, ' ');
        if (space && space - line < (long)sizeof rules[0].kind)
        {
            rule_t *r = &rules[rule_count++];
            memcpy(r->kind, line, (size_t)(space - line));
            r->value = space + 1;
            if (strcmp(r->kind, "level") == 0)
                level = strcmp(r->value, "relaxed") == 0 ? LEVEL_RELAXED : strcmp(r->value, "standard") == 0 ? LEVEL_STANDARD : LEVEL_STRICT;
            else if (strcmp(r->kind, "broker") == 0) broker_path = r->value;
        }
        line = next;
    }
    if (!level) level = LEVEL_STRICT;
    return 1;
}

const char *sandbox_rule(const char *kind)
{
    for (int i = 0; i < rule_count; i++)
        if (strcmp(rules[i].kind, kind) == 0) return rules[i].value;
    return NULL;
}

static char *rules_given;   /* the rules as handed over, for the game's exec (sandbox_before_exec) */

int sandbox_wanted(void)
{
    static int checked, wanted;
    if (checked) return wanted;
    checked = 1;
    const char *given = getenv("ONI_MOONO_SANDBOX_RULES");
    if (!given || !given[0]) return 0;
    rules_given = strdup(given);
    rules_text = strdup(given);
    unsetenv("ONI_MOONO_SANDBOX_RULES");
    wanted = rules_text && parse_rules(rules_text);
    return wanted;
}

/* The crash dump: the runtime can't start createdump from the sandbox (no programs), so the
 * game's fault handler asks the watcher for it (`dump_request`), and waits (`dump_reply`). */
static int dump_request[2] = { -1, -1 }, dump_reply[2] = { -1, -1 };

int sandbox_before_fork(void)
{
    if (pipe2(dump_request, O_CLOEXEC) != 0 || pipe2(dump_reply, O_CLOEXEC) != 0) return 0;
    return socketpair(AF_UNIX, SOCK_STREAM | SOCK_CLOEXEC, 0, channel) == 0;
}

/* Every descriptor of this process from 3 up marked close-on-exec: what the launcher held
 * without the mark went through its start of this process, and would reach the game past
 * Landlock and the watcher. With a real Steam that is Steam's client's, in the launcher's
 * broker: its event polls, an eventfd and a pipe (measured, docs/SANDBOX-LINUX.md). The kernel's
 * close_range (5.11; the sandbox needs 5.13), else each one /proc/self/fd lists. */
static void cloexec_from_3(void)
{
    if (syscall(436 /* __NR_close_range */, 3U, ~0U, 4U /* CLOSE_RANGE_CLOEXEC */) == 0) return;
    char path[64];
    for (int fd = 3; fd < 65536; fd++)
    {
        snprintf(path, sizeof path, "/proc/self/fd/%d", fd);
        if (access(path, F_OK) == 0) fcntl(fd, F_SETFD, FD_CLOEXEC);
    }
}

/* In the game, after the fork and before its exec: the descriptors it keeps (its end of the
 * channel, of the dump's pipes, and `keep`) made to survive the exec, every other one closed by
 * it, and the kept ones named with the rules in the environment for the new image
 * (sandbox_after_exec). The watcher's ends are closed. */
void sandbox_before_exec(const int *keep, int count)
{
    close(channel[0]);
    close(dump_request[0]);
    close(dump_reply[1]);
    channel[0] = dump_request[0] = dump_reply[1] = -1;
    cloexec_from_3();
    for (int i = 0; i < count; i++) if (keep[i] >= 0) fcntl(keep[i], F_SETFD, 0);
    fcntl(channel[1], F_SETFD, 0);
    fcntl(dump_request[1], F_SETFD, 0);
    fcntl(dump_reply[0], F_SETFD, 0);
    char fds[48];
    snprintf(fds, sizeof fds, "%d,%d,%d", channel[1], dump_request[1], dump_reply[0]);
    setenv("ONI_MOONO_SANDBOX_FDS", fds, 1);
    if (rules_given) setenv("ONI_MOONO_SANDBOX_RULES", rules_given, 1);
}

int sandbox_after_exec(void)
{
    const char *fds = getenv("ONI_MOONO_SANDBOX_FDS");
    if (!fds) return 0;
    int a = -1, b = -1, c = -1;
    int n = sscanf(fds, "%d,%d,%d", &a, &b, &c);
    unsetenv("ONI_MOONO_SANDBOX_FDS");
    if (!sandbox_wanted()) sandbox_failed("the sandbox's rules after the exec", EINVAL);
    if (n != 3 || a < 3 || b < 3 || c < 3) sandbox_failed("the channel to the watcher after the exec", EBADF);
    channel[1] = a;
    dump_request[1] = b;
    dump_reply[0] = c;
    channel[0] = dump_request[0] = dump_reply[1] = -1;
    fcntl(a, F_SETFD, FD_CLOEXEC);
    fcntl(b, F_SETFD, FD_CLOEXEC);
    fcntl(c, F_SETFD, FD_CLOEXEC);
    return 1;
}

/* In the game's fault handler (async-signal-safe): the watcher may trace this process, and
 * writes its dump with the runtime's createdump; this thread waits for it (at most 60 s). */
void sandbox_dump(int tid, int sig)
{
    if (dump_request[1] < 0 || dump_reply[0] < 0) return;
    prctl(PR_SET_PTRACER, (unsigned long)getppid(), 0, 0, 0);
    int ask[2] = { tid, sig };
    if (write(dump_request[1], ask, sizeof ask) != (ssize_t)sizeof ask) return;
    struct pollfd done = { dump_reply[0], POLLIN, 0 };
    char byte;
    if (poll(&done, 1, 60000) == 1 && read(dump_reply[0], &byte, 1) < 0) { /* the watcher has gone */ }
}

/* ----- In the game: Landlock and seccomp ----- */

void sandbox_failed(const char *what, int error)
{
    char line[512];
    int n = snprintf(line, sizeof line, "[OniMoono] sandbox: could not be applied: %s (%s); the game does not start without it\n", what, strerror(error));
    if (n > 0) { ssize_t w = write(2, line, (size_t)n); (void)w; }
    /* For the launcher's question (`failure`, in a folder of its own; writable until Landlock is in place). */
    for (int i = 0; i < rule_count && n > 0; i++)
        if (strcmp(rules[i].kind, "failure") == 0)
        {
            int fd = open(rules[i].value, O_WRONLY | O_CREAT | O_TRUNC | O_CLOEXEC, 0600);
            if (fd >= 0)
            {
                int k = snprintf(line, sizeof line, "%s (%s)", what, strerror(error));
                ssize_t w = write(fd, line, (size_t)(k > 0 ? k : 0));
                (void)w;
                close(fd);
            }
        }
    _exit(SANDBOX_FAILED_STATUS);
}

static void note(const char *fmt, const char *value)
{
    size_t n = strlen(applied);
    if (n + 2 >= sizeof applied) return;
    snprintf(applied + n, sizeof applied - n, fmt, value);
}

static int landlock_abi(void)
{
    long abi = syscall(NR_landlock_create_ruleset, NULL, 0, LL_CREATE_RULESET_VERSION);
    return abi < 0 ? -errno : (int)abi;
}

/* Landlock's ABI as applied (seccomp makes up for what an older one doesn't handle). */
static int applied_abi;

static void apply_landlock(void)
{
    int abi = landlock_abi();
    if (abi < 1) sandbox_failed("Landlock is not available (Linux 5.13 or later, with Landlock among the LSMs)", abi < 0 ? -abi : ENOSYS);
#ifndef MOONO_NO_TEST_HOOKS
    /* Tests (sandbox-check-linux.sh oldabi): an older Linux's Landlock, whose rights and scopes
       this one's rules then leave unhandled, as that Linux has none of them. */
    const char *older = getenv("ONI_TEST_SANDBOX_LANDLOCK_ABI");
    if (older && atoi(older) >= 1 && atoi(older) < abi) abi = atoi(older);
#endif
    uint64_t fs = LL_EXECUTE | LL_WRITE_FILE | LL_READ_FILE | LL_READ_DIR | LL_REMOVE_DIR | LL_REMOVE_FILE | LL_MAKE_CHAR | LL_MAKE_DIR
                  | LL_MAKE_REG | LL_MAKE_SOCK | LL_MAKE_FIFO | LL_MAKE_BLOCK | LL_MAKE_SYM;
    if (abi >= 2) fs |= LL_REFER;
    if (abi >= 3) fs |= LL_TRUNCATE;
    if (abi >= 5) fs |= LL_IOCTL_DEV;
    struct ll_ruleset_attr attr = { fs, abi >= 4 ? LL_NET_BIND_TCP | LL_NET_CONNECT_TCP : 0, abi >= 6 ? LL_SCOPE_ABSTRACT_UNIX_SOCKET | LL_SCOPE_SIGNAL : 0 };
    int ruleset = (int)syscall(NR_landlock_create_ruleset, &attr, sizeof attr, 0);
    if (ruleset < 0) sandbox_failed("Landlock's rule set", errno);
    uint64_t read = LL_READ_FILE | LL_READ_DIR;
    /* No links: one in the game's folders could point a program outside the sandbox (the crash
       zip, a file manager) at the user's files. */
    uint64_t write = read | LL_WRITE_FILE | LL_REMOVE_DIR | LL_REMOVE_FILE | LL_MAKE_DIR | LL_MAKE_REG
                     | (abi >= 2 ? LL_REFER : 0) | (abi >= 3 ? LL_TRUNCATE : 0);
    uint64_t device = LL_READ_FILE | LL_READ_DIR | LL_WRITE_FILE | (abi >= 3 ? LL_TRUNCATE : 0) | (abi >= 5 ? LL_IOCTL_DEV : 0);
    int added = 0, missing = 0;
    for (int i = 0; i < rule_count; i++)
    {
        rule_t *r = &rules[i];
        uint64_t access = strcmp(r->kind, "ro") == 0 ? read : strcmp(r->kind, "rw") == 0 ? write : strcmp(r->kind, "dev") == 0 ? device
                          : strcmp(r->kind, "list") == 0 ? LL_READ_DIR : 0;
        if (!access) continue;
        int fd = open(r->value, O_PATH | O_CLOEXEC);
        if (fd < 0) { missing++; continue; }
        struct stat s;
        if (fstat(fd, &s) == 0 && !S_ISDIR(s.st_mode)) access &= LL_FILE_RIGHTS;
        if (!access) { close(fd); missing++; continue; }   /* `list` naming a file */
        struct ll_path_beneath beneath = { access, fd };
        if (syscall(NR_landlock_add_rule, ruleset, LL_RULE_PATH_BENEATH, &beneath, 0) != 0)
        {
            int e = errno;
            close(fd);
            close(ruleset);
            char what[600];
            snprintf(what, sizeof what, "Landlock's rule for %.500s", r->value);
            sandbox_failed(what, e);
        }
        close(fd);
        added++;
    }
    if (syscall(NR_landlock_restrict_self, ruleset, 0) != 0) sandbox_failed("Landlock", errno);
    applied_abi = abi;
    close(ruleset);
    char text[160];
    snprintf(text, sizeof text, "Landlock ABI %d: %d folders and files (%d not there), %s, %s",
             abi, added, missing, abi >= 4 ? "its own TCP refused" : "no TCP rules (ABI < 4)",
             abi >= 6 ? "abstract sockets and signals kept inside" : "abstract sockets and signals not scoped (ABI < 6)");
    note("%s", text);
}

/* A growing BPF program. */
typedef struct { struct sock_filter code[512]; int n; } program_t;

static void emit(program_t *p, struct sock_filter f)
{
    if (p->n < (int)(sizeof p->code / sizeof p->code[0])) p->code[p->n] = f;
    p->n++;
}

#define RET(value) BPF_STMT(BPF_RET | BPF_K, (value))
#define ERRNO(e) RET(SECCOMP_RET_ERRNO | ((e) & SECCOMP_RET_DATA))
#define LOAD_NR BPF_STMT(BPF_LD | BPF_W | BPF_ABS, offsetof(struct seccomp_data, nr))
#define LOAD_ARG(i) BPF_STMT(BPF_LD | BPF_W | BPF_ABS, offsetof(struct seccomp_data, args) + (i) * 8)

/* `if (nr == number) return value;` */
static void deny(program_t *p, int number, uint32_t value)
{
    emit(p, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, (uint32_t)number, 0, 1));
    emit(p, (struct sock_filter)RET(value));
}

/* `if (nr == number) { block }`: the block ends in a return. */
static void when(program_t *p, int number, const program_t *block)
{
    emit(p, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, (uint32_t)number, 0, (uint8_t)block->n));
    for (int i = 0; i < block->n; i++) emit(p, block->code[i]);
}

static int apply_seccomp(void)
{
    program_t p = { .n = 0 };
    emit(&p, (struct sock_filter)BPF_STMT(BPF_LD | BPF_W | BPF_ABS, offsetof(struct seccomp_data, arch)));
    emit(&p, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, AUDIT_ARCH_X86_64, 1, 0));
    emit(&p, (struct sock_filter)RET(SECCOMP_RET_KILL_PROCESS));
    emit(&p, (struct sock_filter)LOAD_NR);
    /* x32's numbers. */
    emit(&p, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JGE | BPF_K, 0x40000000u, 0, 1));
    emit(&p, (struct sock_filter)ERRNO(ENOSYS));
    /* No programs. */
    deny(&p, NR_execve, SECCOMP_RET_ERRNO | EACCES);
    deny(&p, NR_execveat, SECCOMP_RET_ERRNO | EACCES);
    /* Other processes, the kernel's surfaces a game has no use for. */
    static const int refused[] = {
        NR_ptrace, NR_process_vm_readv, NR_process_vm_writev, NR_pidfd_getfd, NR_kcmp, NR_process_madvise,
        NR_add_key, NR_request_key, NR_keyctl, NR_bpf, NR_perf_event_open, NR_userfaultfd, NR_unshare, NR_setns,
        NR_mount, NR_umount2, NR_pivot_root, NR_open_tree, NR_move_mount, NR_fsopen, NR_fsconfig, NR_fsmount, NR_fspick,
        NR_mount_setattr, NR_init_module, NR_finit_module, NR_delete_module, NR_kexec_load, NR_kexec_file_load, NR_reboot,
        NR_swapon, NR_swapoff, NR_acct, NR_syslog, NR_uselib, NR_iopl, NR_ioperm, NR_quotactl, NR_lookup_dcookie,
        NR_name_to_handle_at, NR_open_by_handle_at, NR_fanotify_init, NR_vhangup,
    };
    for (size_t i = 0; i < sizeof refused / sizeof refused[0]; i++) deny(&p, refused[i], SECCOMP_RET_ERRNO | EPERM);
    /* System V IPC: an object's ID is all it takes to attach, read or hold another program's
       (an X client's MIT-SHM image, ALSA dmix's buffer and locks); Landlock has no rule for it.
       Refused as a kernel without it answers (shmget..shmctl 29-31, semget..msgctl 64-71,
       semtimedop 220), unless the launcher allows it for ALSA's dmix (`sysv`: no sound server). */
    if (!sandbox_rule("sysv"))
    {
        emit(&p, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JGE | BPF_K, 29, 0, 2));
        emit(&p, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JGT | BPF_K, 31, 1, 0));
        emit(&p, (struct sock_filter)ERRNO(ENOSYS));
        emit(&p, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JGE | BPF_K, 64, 0, 2));
        emit(&p, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JGT | BPF_K, 71, 1, 0));
        emit(&p, (struct sock_filter)ERRNO(ENOSYS));
        deny(&p, 220, SECCOMP_RET_ERRNO | ENOSYS);
    }
    /* io_uring's operations (a socket, a connect) don't pass through this filter. */
    deny(&p, NR_io_uring_setup, SECCOMP_RET_ERRNO | ENOSYS);
    deny(&p, NR_io_uring_enter, SECCOMP_RET_ERRNO | ENOSYS);
    deny(&p, NR_io_uring_register, SECCOMP_RET_ERRNO | ENOSYS);
    /* clone3's flags are behind a pointer: the C library falls back to clone. */
    deny(&p, NR_clone3, SECCOMP_RET_ERRNO | ENOSYS);
    /* No processes of its own either (no fork, which could outlive the game and keep its
       memory shared with the watcher): threads only, without namespaces. */
    deny(&p, NR_fork, SECCOMP_RET_ERRNO | EPERM);
    deny(&p, NR_vfork, SECCOMP_RET_ERRNO | EPERM);
    program_t block = { .n = 0 };
    emit(&block, (struct sock_filter)LOAD_ARG(0));
    emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JSET | BPF_K, CLONE_NAMESPACES, 0, 1));
    emit(&block, (struct sock_filter)ERRNO(EPERM));
    emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JSET | BPF_K, CLONE_THREAD_FLAG, 1, 0));
    emit(&block, (struct sock_filter)ERRNO(EPERM));
    emit(&block, (struct sock_filter)RET(SECCOMP_RET_ALLOW));
    when(&p, NR_clone, &block);
    /* The watcher answers connect and bind through this filter's listener. A filter of the game's
       own with a listener (seccomp refuses a second one while the watcher's is open, not once
       it has closed) would let them through without it: so no listener of the game's, and the
       watcher kept alive (no limits of the game's on another process, prlimit: RLIMIT_CPU ends
       one, and Landlock's scopes don't cover it), and the game ended with it (its parent-death
       signal, which it may not change). */
    block.n = 0;
    emit(&block, (struct sock_filter)LOAD_ARG(1));
    emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JSET | BPF_K, SECCOMP_NEW_LISTENER_FLAG, 0, 1));
    emit(&block, (struct sock_filter)ERRNO(EPERM));
    emit(&block, (struct sock_filter)RET(SECCOMP_RET_ALLOW));
    when(&p, NR_seccomp, &block);
    block.n = 0;
    emit(&block, (struct sock_filter)LOAD_ARG(0));
    emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, 0, 2, 0));
    emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, (uint32_t)getpid(), 1, 0));
    emit(&block, (struct sock_filter)ERRNO(EPERM));
    emit(&block, (struct sock_filter)RET(SECCOMP_RET_ALLOW));
    when(&p, NR_prlimit64, &block);
    block.n = 0;
    emit(&block, (struct sock_filter)LOAD_ARG(0));
    emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, PR_SET_PDEATHSIG, 0, 1));
    emit(&block, (struct sock_filter)ERRNO(EPERM));
    emit(&block, (struct sock_filter)RET(SECCOMP_RET_ALLOW));
    when(&p, NR_prctl, &block);
    /* A port of the game's own: listen on a socket bound to none takes one (the kernel's
       autobind), past the watcher's bind check and Landlock's TCP rule. The game binds nothing
       but netlink, which doesn't listen. */
    deny(&p, NR_listen, SECCOMP_RET_ERRNO | EPERM);
    /* Truncation, which Landlock handles from its ABI 3 (Linux 6.2): before, truncate(2) reached
       any file of the user's, and an open for reading with O_TRUNC truncates one the game may
       read. (An open for writing meets Landlock's write right; openat2's flags are behind a
       pointer.) */
    if (applied_abi < 3)
    {
        deny(&p, NR_truncate, SECCOMP_RET_ERRNO | EPERM);
        deny(&p, NR_openat2, SECCOMP_RET_ERRNO | ENOSYS);
        for (int at = 1; at <= 2; at++)
        {
            block.n = 0;
            emit(&block, (struct sock_filter)LOAD_ARG(at));
            emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JSET | BPF_K, OPEN_TRUNC, 0, 2));
            emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JSET | BPF_K, 3u /* O_ACCMODE */, 1, 0));
            emit(&block, (struct sock_filter)ERRNO(EPERM));
            emit(&block, (struct sock_filter)RET(SECCOMP_RET_ALLOW));
            when(&p, at == 1 ? NR_open : NR_openat, &block);
        }
    }
    /* Typing into the terminal the game was started from. */
    block.n = 0;
    emit(&block, (struct sock_filter)LOAD_ARG(1));
    emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, IOCTL_TIOCSTI, 0, 1));
    emit(&block, (struct sock_filter)ERRNO(EPERM));
    emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, IOCTL_TIOCLINUX, 0, 1));
    emit(&block, (struct sock_filter)ERRNO(EPERM));
    emit(&block, (struct sock_filter)RET(SECCOMP_RET_ALLOW));
    when(&p, NR_ioctl, &block);
    /* Sockets: Unix (stream and seqpacket; a datagram can be sent to any path, unchecked, and
       SOCK_RAW is one too) and netlink's route and uevent; the internet's at relaxed (TCP and UDP: SCTP sets up
       associations in sendmsg and setsockopt, which the watcher doesn't see). */
    block.n = 0;
    emit(&block, (struct sock_filter)LOAD_ARG(0));
    emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, AF_UNIX, 0, 6));
    emit(&block, (struct sock_filter)LOAD_ARG(1));
    emit(&block, (struct sock_filter)BPF_STMT(BPF_ALU | BPF_AND | BPF_K, 0xF));
    emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, SOCK_STREAM, 1, 0));
    emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, SOCK_SEQPACKET, 0, 1));
    emit(&block, (struct sock_filter)RET(SECCOMP_RET_ALLOW));
    emit(&block, (struct sock_filter)ERRNO(EACCES));
    /* Netlink: the network's state (route) and device hot-plug (uevent); not generic netlink's
       families (nl80211's scan results: the Wi-Fi networks around, so where the machine is),
       sock_diag (every socket on the machine) or the others. */
    emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, AF_NETLINK, 0, 5));
    emit(&block, (struct sock_filter)LOAD_ARG(2));
    emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, NETLINK_ROUTE, 2, 0));
    emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, NETLINK_KOBJECT_UEVENT, 1, 0));
    emit(&block, (struct sock_filter)ERRNO(EACCES));
    emit(&block, (struct sock_filter)RET(SECCOMP_RET_ALLOW));
    emit(&block, (struct sock_filter)LOAD_ARG(0));
    emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, AF_INET, 1, 0));
    emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, AF_INET6, 0, level == LEVEL_RELAXED ? 10 : 1));
    if (level != LEVEL_RELAXED) emit(&block, (struct sock_filter)ERRNO(EACCES));
    else
    {
        /* SOCK_STREAM or SOCK_DGRAM, protocol 0, TCP or UDP. */
        emit(&block, (struct sock_filter)LOAD_ARG(1));
        emit(&block, (struct sock_filter)BPF_STMT(BPF_ALU | BPF_AND | BPF_K, 0xF));
        emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, SOCK_STREAM, 1, 0));
        emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, SOCK_DGRAM, 0, 5));
        emit(&block, (struct sock_filter)LOAD_ARG(2));
        emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, 0, 2, 0));
        emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, IPPROTO_TCP, 1, 0));
        emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, IPPROTO_UDP, 0, 1));
        emit(&block, (struct sock_filter)RET(SECCOMP_RET_ALLOW));
        emit(&block, (struct sock_filter)ERRNO(EACCES));
    }
    emit(&block, (struct sock_filter)ERRNO(EAFNOSUPPORT));
    when(&p, NR_socket, &block);
    /* A pair of Unix sockets: stream or seqpacket (a datagram pair's sendto reaches any path). */
    block.n = 0;
    emit(&block, (struct sock_filter)LOAD_ARG(1));
    emit(&block, (struct sock_filter)BPF_STMT(BPF_ALU | BPF_AND | BPF_K, 0xF));
    emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, SOCK_STREAM, 1, 0));
    emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, SOCK_SEQPACKET, 0, 1));
    emit(&block, (struct sock_filter)RET(SECCOMP_RET_ALLOW));
    emit(&block, (struct sock_filter)ERRNO(EACCES));
    when(&p, NR_socketpair, &block);
    /* TCP Fast Open: a sendto or sendmsg with MSG_FASTOPEN connects, past the watcher and
       Landlock's TCP rule (whose hook is connect's). */
    block.n = 0;
    emit(&block, (struct sock_filter)LOAD_ARG(3));
    emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JSET | BPF_K, MSG_FASTOPEN, 0, 1));
    emit(&block, (struct sock_filter)ERRNO(EPERM));
    emit(&block, (struct sock_filter)RET(SECCOMP_RET_ALLOW));
    when(&p, NR_sendto, &block);
    when(&p, NR_sendmmsg, &block);
    block.n = 0;
    emit(&block, (struct sock_filter)LOAD_ARG(2));
    emit(&block, (struct sock_filter)BPF_JUMP(BPF_JMP | BPF_JSET | BPF_K, MSG_FASTOPEN, 0, 1));
    emit(&block, (struct sock_filter)ERRNO(EPERM));
    emit(&block, (struct sock_filter)RET(SECCOMP_RET_ALLOW));
    when(&p, NR_sendmsg, &block);
    /* Where a socket connects or binds: the watcher's to decide. */
    deny(&p, NR_connect, SECCOMP_RET_USER_NOTIF);
    deny(&p, NR_bind, SECCOMP_RET_USER_NOTIF);
    emit(&p, (struct sock_filter)RET(SECCOMP_RET_ALLOW));
    if (p.n > (int)(sizeof p.code / sizeof p.code[0])) sandbox_failed("seccomp (the filter is too long)", E2BIG);
    struct sock_fprog prog = { (unsigned short)p.n, p.code };
    int listener = (int)syscall(NR_seccomp, SECCOMP_SET_MODE_FILTER, SECCOMP_FILTER_FLAG_NEW_LISTENER, &prog);
    if (listener < 0) sandbox_failed("seccomp", errno);
    note("; seccomp: %s", level == LEVEL_RELAXED ? "no programs or processes, internet sockets allowed" : "no programs or processes, no internet sockets");
    note("%s", sandbox_rule("sysv") ? ", System V IPC allowed (ALSA)" : ", no System V IPC");
    if (applied_abi < 3) note("%s", ", no truncate(2) or O_TRUNC open for reading (Landlock ABI < 3)");
    return listener;
}

static int send_fd(int s, int fd)
{
    char byte = 0;
    struct iovec io = { &byte, 1 };
    char control[CMSG_SPACE(sizeof(int))];
    memset(control, 0, sizeof control);
    struct msghdr m = { 0 };
    m.msg_iov = &io;
    m.msg_iovlen = 1;
    m.msg_control = control;
    m.msg_controllen = sizeof control;
    struct cmsghdr *h = CMSG_FIRSTHDR(&m);
    h->cmsg_level = SOL_SOCKET;
    h->cmsg_type = SCM_RIGHTS;
    h->cmsg_len = CMSG_LEN(sizeof(int));
    memcpy(CMSG_DATA(h), &fd, sizeof fd);
    return sendmsg(s, &m, MSG_NOSIGNAL) == 1 ? 0 : -1;
}

static int receive_fd(int s)
{
    char byte;
    struct iovec io = { &byte, 1 };
    char control[CMSG_SPACE(sizeof(int))];
    struct msghdr m = { 0 };
    m.msg_iov = &io;
    m.msg_iovlen = 1;
    m.msg_control = control;
    m.msg_controllen = sizeof control;
    if (recvmsg(s, &m, MSG_CMSG_CLOEXEC) != 1) return -1;
    struct cmsghdr *h = CMSG_FIRSTHDR(&m);
    if (!h || h->cmsg_type != SCM_RIGHTS) return -1;
    int fd;
    memcpy(&fd, CMSG_DATA(h), sizeof fd);
    return fd;
}

void sandbox_in_game(void)
{
    if (channel[1] < 0) sandbox_failed("the channel to the watcher", EBADF);
    if (channel[0] >= 0) close(channel[0]);
    if (dump_request[0] >= 0) close(dump_request[0]);
    if (dump_reply[1] >= 0) close(dump_reply[1]);
    dump_request[0] = dump_reply[1] = -1;
    if (prctl(PR_SET_NO_NEW_PRIVS, 1, 0, 0, 0) != 0) sandbox_failed("no_new_privs", errno);
    /* Ended with the watcher (the filter keeps the game from changing it): without it the
       game's connects and binds have no one to answer them. The watcher is the channel's peer
       (it made the pair before the fork) and must still be this process's parent. */
    struct ucred watcher;
    socklen_t length = sizeof watcher;
    if (getsockopt(channel[1], SOL_SOCKET, SO_PEERCRED, &watcher, &length) != 0) sandbox_failed("the watcher's process", errno);
    if (prctl(PR_SET_PDEATHSIG, SIGKILL, 0, 0, 0) != 0) sandbox_failed("the parent-death signal", errno);
    if (getppid() != watcher.pid) sandbox_failed("the watcher (it has ended)", ESRCH);
    apply_landlock();
    int listener = apply_seccomp();
    if (send_fd(channel[1], listener) != 0) sandbox_failed("handing the watcher its listener", errno);
    close(listener);
    close(channel[1]);
    note("%s", "; connect and bind answered by the watcher, outside the sandbox");
}

/* What the game applied (in the game; empty outside the sandbox), for Player.log. */
EXPORT int moono_sandbox_applied(char *out, int most)
{
    if (!out || most <= 0) return 0;
    snprintf(out, (size_t)most, "%s", applied);
    return applied[0] != 0;
}

/* What this system supports (in the launcher, before it starts the game): Landlock's ABI (or a
 * negative errno), and in `out` why the sandbox can't run here, empty when it can. */
EXPORT int moono_sandbox_support(char *out, int most)
{
    if (!out || most <= 0) return 0;
    out[0] = 0;
    int abi = landlock_abi();
    if (abi < 1)
    {
        snprintf(out, (size_t)most, abi == -EOPNOTSUPP ? "Landlock is turned off in this Linux (it is not among the LSMs at boot: lsm=landlock,...)"
                 : abi == -ENOSYS ? "this Linux has no Landlock (5.13 or later is needed)" : "Landlock can't be used here (%s)", strerror(-abi));
        return abi;
    }
    int fd = open("/proc/sys/kernel/yama/ptrace_scope", O_RDONLY | O_CLOEXEC);
    if (fd >= 0)
    {
        char c = '0';
        ssize_t n = read(fd, &c, 1);
        close(fd);
        if (n == 1 && c >= '2')
            snprintf(out, (size_t)most, "Yama's ptrace_scope is %c: the sandbox's watcher can't reach the game's sockets (it needs 0 or 1)", c);
    }
    /* seccomp's listener, and what the watcher reads the game with (pidfd_getfd,
       process_vm_readv): a container's own seccomp filter may refuse those (Docker's does). */
    long r = syscall(NR_seccomp, SECCOMP_GET_NOTIF_SIZES, 0, &(struct seccomp_notif_sizes){ 0 });
    if (r != 0 && !out[0]) snprintf(out, (size_t)most, "seccomp's user notifications are not available (%s)", strerror(errno));
    /* As the watcher will do it: a child of this process, its file and its memory. A child (not
       this process itself) so a security module's rules between two processes apply too. */
    int gate[2];
    if (!out[0] && pipe2(gate, O_CLOEXEC) == 0)
    {
        static volatile long marker = 0x6d6f6f6e6f;
        pid_t child = fork();
        if (child == 0)
        {
            char byte;
            ssize_t r = read(gate[0], &byte, 1);
            (void)r;
            _exit(0);
        }
        if (child > 0)
        {
            int pidfd = (int)syscall(NR_pidfd_open, child, 0);
            int copy = pidfd >= 0 ? (int)syscall(NR_pidfd_getfd, pidfd, gate[0], 0) : -1;
            int e = errno;
            if (copy < 0)
                snprintf(out, (size_t)most, "%s is refused here (%s): the sandbox's watcher couldn't answer the game's connects", pidfd < 0 ? "pidfd_open" : "pidfd_getfd", strerror(e));
            long seen = 0;
            struct iovec local = { &seen, sizeof seen }, remote = { (void *)&marker, sizeof marker };
            if (!out[0] && (process_vm_readv(child, &local, 1, &remote, 1, 0) != (ssize_t)sizeof seen || seen != marker))
                snprintf(out, (size_t)most, "process_vm_readv is refused here (%s): the sandbox's watcher couldn't read the game's connects", strerror(errno));
            if (copy >= 0) close(copy);
            if (pidfd >= 0) close(pidfd);
            ssize_t w = write(gate[1], "", 1);
            (void)w;
            int status;
            while (waitpid(child, &status, 0) < 0 && errno == EINTR) { }
        }
        close(gate[0]);
        close(gate[1]);
    }
    return abi;
}

/* ----- In the watcher: connect and bind ----- */

static int listener_fd = -1;
static int game_pidfd = -1;
static struct seccomp_notif_sizes sizes;

typedef struct { struct sockaddr_storage address; socklen_t length; } address_t;

static int is_local_v4(const unsigned char *a)
{
    return a[0] == 0 || a[0] == 10 || a[0] == 127 || (a[0] == 100 && (a[1] & 0xC0) == 64) || (a[0] == 169 && a[1] == 254)
           || (a[0] == 172 && (a[1] & 0xF0) == 16) || (a[0] == 192 && a[1] == 168) || a[0] >= 224;
}

static int is_local_v6(const unsigned char *a)
{
    static const unsigned char zero[16];
    if (memcmp(a, zero, 15) == 0 && (a[15] == 0 || a[15] == 1)) return 1;      /* :: and ::1 */
    if ((a[0] & 0xFE) == 0xFC) return 1;                                         /* fc00::/7 */
    if (a[0] == 0xFE && (a[1] & 0xC0) == 0x80) return 1;                         /* fe80::/10 */
    if (a[0] == 0xFF) return 1;                                                  /* multicast */
    static const unsigned char mapped[12] = { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF };
    if (memcmp(a, mapped, 12) == 0) return is_local_v4(a + 12);
    /* NAT64's prefixes (a local IPv4 address through the network's translator; the local-use
       one), and 6to4's (an IPv4 address in bytes 2 to 5). */
    static const unsigned char nat64[12] = { 0, 0x64, 0xFF, 0x9B, 0, 0, 0, 0, 0, 0, 0, 0 };
    if (memcmp(a, nat64, 12) == 0) return is_local_v4(a + 12);
    if (memcmp(a, nat64, 4) == 0 && a[4] == 0 && a[5] == 1) return 1;
    if (a[0] == 0x20 && a[1] == 0x02) return is_local_v4(a + 2);
    return 0;
}

/* Whether `a` (family's bytes) is one of this machine's own addresses or on a network one of its
 * interfaces is on (its prefix): a global IPv6 address, or a public IPv4 one, reaches the
 * machine's own services and the local network as the private ranges do. When the interfaces
 * can't be read, the answer is yes (refused). */
static int on_this_network(int family, const unsigned char *a)
{
    struct ifaddrs *all;
    if (getifaddrs(&all) != 0) return 1;
    int found = 0;
    size_t n = family == AF_INET ? 4 : 16;
    for (struct ifaddrs *i = all; i && !found; i = i->ifa_next)
    {
        if (!i->ifa_addr || i->ifa_addr->sa_family != family) continue;
        const unsigned char *own = family == AF_INET ? (const unsigned char *)&((struct sockaddr_in *)i->ifa_addr)->sin_addr
                                                     : (const unsigned char *)&((struct sockaddr_in6 *)i->ifa_addr)->sin6_addr;
        const unsigned char *mask = !i->ifa_netmask ? NULL
                                    : family == AF_INET ? (const unsigned char *)&((struct sockaddr_in *)i->ifa_netmask)->sin_addr
                                                        : (const unsigned char *)&((struct sockaddr_in6 *)i->ifa_netmask)->sin6_addr;
        int same = 1;
        for (size_t k = 0; k < n && same; k++) same = ((own[k] ^ a[k]) & (mask ? mask[k] : 0xFF)) == 0;
        found = same;
    }
    freeifaddrs(all);
    return found;
}

/* The address as text, for the block log. */
static void describe(const address_t *a, char *out, size_t most)
{
    int family = a->address.ss_family;
    if (family == AF_UNIX)
    {
        const struct sockaddr_un *u = (const struct sockaddr_un *)&a->address;
        size_t n = a->length > offsetof(struct sockaddr_un, sun_path) ? a->length - offsetof(struct sockaddr_un, sun_path) : 0;
        if (n > 0 && u->sun_path[0] == 0) snprintf(out, most, "unix:@%.*s", (int)(n - 1), u->sun_path + 1);
        else snprintf(out, most, "unix:%.*s", (int)strnlen(u->sun_path, n), u->sun_path);
    }
    else if (family == AF_INET)
    {
        const struct sockaddr_in *v4 = (const struct sockaddr_in *)&a->address;
        char ip[64];
        inet_ntop(AF_INET, &v4->sin_addr, ip, sizeof ip);
        snprintf(out, most, "%s:%d", ip, ntohs(v4->sin_port));
    }
    else if (family == AF_INET6)
    {
        const struct sockaddr_in6 *v6 = (const struct sockaddr_in6 *)&a->address;
        char ip[64];
        inet_ntop(AF_INET6, &v6->sin6_addr, ip, sizeof ip);
        snprintf(out, most, "[%s]:%d", ip, ntohs(v6->sin6_port));
    }
    else snprintf(out, most, "address family %d", family);
}

static int rule_is(const char *kind, const char *value, size_t length)
{
    for (int i = 0; i < rule_count; i++)
        if (strcmp(rules[i].kind, kind) == 0 && strlen(rules[i].value) == length && memcmp(rules[i].value, value, length) == 0) return 1;
    return 0;
}

/* 0 when the game may connect there, else the errno and why. */
static int may_connect(const address_t *a, const char **why)
{
    int family = a->address.ss_family;
    if (family == AF_UNIX)
    {
        const struct sockaddr_un *u = (const struct sockaddr_un *)&a->address;
        size_t n = a->length > offsetof(struct sockaddr_un, sun_path) ? a->length - offsetof(struct sockaddr_un, sun_path) : 0;
        if (n == 0) { *why = "no address"; return EINVAL; }
        if (u->sun_path[0] == 0)
        {
            if (rule_is("abstract", u->sun_path + 1, n - 1)) return 0;
            *why = "an abstract socket the sandbox doesn't share";
            return EACCES;
        }
        size_t length = strnlen(u->sun_path, n);
        if (u->sun_path[0] == '/' && rule_is("unix", u->sun_path, length)) return 0;
        *why = "a socket the sandbox doesn't share (only the display's, the sound server's and the launcher's)";
        return EACCES;
    }
    if (family == AF_NETLINK) return 0;
    if (family == AF_INET || family == AF_INET6)
    {
        if (level != LEVEL_RELAXED) { *why = "no internet at this level: only through the launcher"; return EACCES; }
        char text[96];
        describe(a, text, sizeof text);
        int port = ntohs(family == AF_INET ? ((const struct sockaddr_in *)&a->address)->sin_port : ((const struct sockaddr_in6 *)&a->address)->sin6_port);
        const unsigned char *bytes = family == AF_INET ? (const unsigned char *)&((const struct sockaddr_in *)&a->address)->sin_addr
                                                       : (const unsigned char *)&((const struct sockaddr_in6 *)&a->address)->sin6_addr;
        static const unsigned char mapped[12] = { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF };
        int v4 = family == AF_INET || memcmp(bytes, mapped, 12) == 0;
        if (!(family == AF_INET ? is_local_v4(bytes) : is_local_v6(bytes)) && !on_this_network(v4 ? AF_INET : AF_INET6, family == AF_INET6 && v4 ? bytes + 12 : bytes))
            return 0;
        if (port == 53)
        {
            char ip[64];
            inet_ntop(family, bytes, ip, sizeof ip);
            if (rule_is("dns", ip, strlen(ip))) return 0;
        }
        *why = "the local machine or network (relaxed reaches the internet only): a private address, or one of this machine's networks";
        return EACCES;
    }
    if (family == AF_UNSPEC) return 0; /* a datagram socket's disconnect */
    *why = "an address family the sandbox doesn't share";
    return EAFNOSUPPORT;
}

/* 0 when the game may bind there: netlink alone (a Unix socket's file or abstract name, or a
 * port, it may not make). */
static int may_bind(const address_t *a, const char **why)
{
    if (a->address.ss_family == AF_NETLINK) return 0;
    *why = a->address.ss_family == AF_UNIX ? "a socket of its own for others to connect to" : "a port of its own";
    return EACCES;
}

/* The launcher's block log: {"op":"block","record":{...}} over its broker, as the game's own
 * records go (BrokerProtocol), at most five times for one target. */
static pthread_mutex_t told_lock = PTHREAD_MUTEX_INITIALIZER;
static struct { char target[128]; int count; } told[64];

static void json_text(char *out, size_t most, const char *text)
{
    size_t o = 0;
    for (const unsigned char *c = (const unsigned char *)text; *c && o + 7 < most; c++)
    {
        if (*c == '"' || *c == '\\') { out[o++] = '\\'; out[o++] = (char)*c; }
        else if (*c < 0x20) o += (size_t)snprintf(out + o, most - o, "\\u%04x", *c);
        else out[o++] = (char)*c;
    }
    out[o] = 0;
}

static void report(const char *kind, const char *target, const char *detail)
{
    if (!broker_path) return;
    pthread_mutex_lock(&told_lock);
    int slot = -1, seen = 0;
    for (int i = 0; i < 64; i++)
    {
        if (told[i].count && strncmp(told[i].target, target, sizeof told[i].target - 1) == 0) { seen = ++told[i].count; slot = i; break; }
        if (!told[i].count && slot < 0) slot = i;
    }
    if (!seen && slot >= 0) { snprintf(told[slot].target, sizeof told[slot].target, "%s", target); told[slot].count = seen = 1; }
    pthread_mutex_unlock(&told_lock);
    if (seen > 5) return;
    char t[512], d[512], json[1400];
    json_text(t, sizeof t, target);
    json_text(d, sizeof d, detail);
    time_t now = time(NULL);
    struct tm utc;
    gmtime_r(&now, &utc);
    char when[40];
    strftime(when, sizeof when, "%Y-%m-%dT%H:%M:%SZ", &utc);
    int n = snprintf(json, sizeof json,
                     "{\"op\":\"block\",\"record\":{\"kind\":\"%s\",\"target\":\"%s\",\"detail\":\"%s\",\"who\":\"unknown (seen by the watcher: a call of native code, or of the game's runtime)\","
                     "\"mod\":null,\"assembly\":null,\"workshopId\":null,\"stack\":[],\"error\":null,\"native\":true,\"time\":\"%s\"}}",
                     kind, t, d, when);
    if (n <= 0 || n >= (int)sizeof json) return;
    int s = socket(AF_UNIX, SOCK_STREAM | SOCK_CLOEXEC, 0);
    if (s < 0) return;
    struct sockaddr_un to = { .sun_family = AF_UNIX };
    snprintf(to.sun_path, sizeof to.sun_path, "%s", broker_path);
    struct timeval limit = { 2, 0 };
    setsockopt(s, SOL_SOCKET, SO_SNDTIMEO, &limit, sizeof limit);
    setsockopt(s, SOL_SOCKET, SO_RCVTIMEO, &limit, sizeof limit);
    if (connect(s, (struct sockaddr *)&to, sizeof to) == 0)
    {
        uint32_t lengths[2] = { (uint32_t)n, 0 };   /* little-endian on x86-64 */
        struct iovec parts[3] = { { &lengths[0], 4 }, { json, (size_t)n }, { &lengths[1], 4 } };
        if (writev(s, parts, 3) == n + 8)
        {
            char answer[256];
            ssize_t r = read(s, answer, sizeof answer);
            (void)r;
        }
    }
    close(s);
}

typedef struct { struct seccomp_notif notif; } request_t;

static void respond(uint64_t id, int error)
{
    struct seccomp_notif_resp *response = calloc(1, sizes.seccomp_notif_resp > sizeof *response ? sizes.seccomp_notif_resp : sizeof *response);
    if (!response) return;
    response->id = id;
    response->val = 0;
    response->error = error ? -error : 0;
    ioctl(listener_fd, SECCOMP_IOCTL_NOTIF_SEND, response);
    free(response);
}

static void *answer(void *given)
{
    request_t *request = given;
    struct seccomp_notif *n = &request->notif;
    int connecting = n->data.nr == NR_connect;
    int fd = (int)n->data.args[0];
    uint64_t at = n->data.args[1];
    address_t a;
    memset(&a, 0, sizeof a);
    a.length = (socklen_t)n->data.args[2];
    int error = 0;
    const char *why = "";
    if (a.length < sizeof(sa_family_t) || a.length > sizeof a.address) error = EINVAL;
    else
    {
        struct iovec local = { &a.address, a.length }, remote = { (void *)(uintptr_t)at, a.length };
        if (process_vm_readv((pid_t)n->pid, &local, 1, &remote, 1, 0) != (ssize_t)a.length) error = EFAULT;
    }
    /* The thread is still in that call (not a reused id). */
    if (ioctl(listener_fd, SECCOMP_IOCTL_NOTIF_ID_VALID, &n->id) != 0) { free(request); return NULL; }
    if (!error) error = connecting ? may_connect(&a, &why) : may_bind(&a, &why);
    if (!error)
    {
        int own = (int)syscall(NR_pidfd_getfd, game_pidfd, fd, 0);
        if (own < 0) error = errno == EBADF ? EBADF : errno;
        else
        {
            int r = connecting ? connect(own, (struct sockaddr *)&a.address, a.length) : bind(own, (struct sockaddr *)&a.address, a.length);
            error = r == 0 ? 0 : errno;
            close(own);
        }
    }
    else if (error == EACCES || error == EAFNOSUPPORT)
    {
        char target[300];
        describe(&a, target, sizeof target);
        char detail[400];
        snprintf(detail, sizeof detail, "%s refused: %s", connecting ? "connect" : "bind", why);
        report(a.address.ss_family == AF_UNIX ? "socket" : "network", target, detail);
    }
    respond(n->id, error);
    free(request);
    return NULL;
}

static void *supervise(void *unused)
{
    (void)unused;
    size_t size = sizes.seccomp_notif > sizeof(request_t) ? sizes.seccomp_notif : sizeof(request_t);
    for (;;)
    {
        request_t *request = calloc(1, size);
        if (!request) { usleep(10000); continue; }
        if (ioctl(listener_fd, SECCOMP_IOCTL_NOTIF_RECV, &request->notif) != 0)
        {
            int e = errno;
            free(request);
            if (e == EINTR || e == ENOENT) continue;
            return NULL; /* the game has gone */
        }
        pthread_attr_t attributes;
        pthread_attr_init(&attributes);
        pthread_attr_setdetachstate(&attributes, PTHREAD_CREATE_DETACHED);
        pthread_attr_setstacksize(&attributes, 128 * 1024);
        pthread_t thread;
        if (pthread_create(&thread, &attributes, answer, request) != 0) answer(request);
        pthread_attr_destroy(&attributes);
    }
}

/* createdump beside the game's runtime, as the launcher named it (`createdump`, in Moono's
 * player or the .NET it runs on: folders the game can't write). Never from the game's maps: a
 * mod can map a file named libcoreclr.so from its own folder, and its `createdump` there would
 * run here, outside the sandbox. */
static int find_createdump(char *out, size_t most)
{
    const char *named = sandbox_rule("createdump");
    if (!named || named[0] != '/') return 0;
    return snprintf(out, most, "%s", named) < (int)most && access(out, X_OK) == 0;
}

static pid_t dump_game;
static char dump_name[1024];
static int dump_kind;   /* 0: the crash report alone, 1: a Mini dump, 2: a Heap dump */

static void *dumping(void *unused)
{
    (void)unused;
    int ask[2];
    while (read(dump_request[0], ask, sizeof ask) == (ssize_t)sizeof ask)
    {
        char tool[1100], tid[16], sig[16], pid[16];
        if (find_createdump(tool, sizeof tool))
        {
            snprintf(tid, sizeof tid, "%d", ask[0]);
            snprintf(sig, sizeof sig, "%d", ask[1]);
            snprintf(pid, sizeof pid, "%d", (int)dump_game);
            const char *argv[16];
            int n = 0;
            argv[n++] = tool;
            argv[n++] = "--name";
            argv[n++] = dump_name;
            if (dump_kind == 0) argv[n++] = "--crashreportonly";
            else
            {
                argv[n++] = dump_kind == 2 ? "--withheap" : "--normal";
                argv[n++] = "--crashreport";
            }
            argv[n++] = "--crashthread";
            argv[n++] = tid;
            argv[n++] = "--signal";
            argv[n++] = sig;
            argv[n++] = pid;
            argv[n] = NULL;
            pid_t child = fork();
            if (child == 0)
            {
                int null = open("/dev/null", O_RDWR);
                if (null >= 0) { dup2(null, 0); dup2(null, 1); }
                execv(tool, (char *const *)argv);
                _exit(127);
            }
            int status;
            if (child > 0) while (waitpid(child, &status, 0) < 0 && errno == EINTR) { }
        }
        char byte = 1;
        ssize_t w = write(dump_reply[1], &byte, 1);
        (void)w;
    }
    return NULL;
}

void sandbox_in_watcher(pid_t game, const char *dump_dir, int dumps)
{
    if (channel[0] < 0) return;
    close(channel[1]);
    close(dump_request[1]);
    close(dump_reply[0]);
    dump_game = game;
    dump_kind = dumps;
    snprintf(dump_name, sizeof dump_name, "%s/crash-%d.dmp", dump_dir && dump_dir[0] ? dump_dir : "/tmp", (int)game);
    pthread_t dumper;
    pthread_attr_t detached;
    pthread_attr_init(&detached);
    pthread_attr_setdetachstate(&detached, PTHREAD_CREATE_DETACHED);
    pthread_create(&dumper, &detached, dumping, NULL);
    pthread_attr_destroy(&detached);
    syscall(NR_seccomp, SECCOMP_GET_NOTIF_SIZES, 0, &sizes);
    game_pidfd = (int)syscall(NR_pidfd_open, game, 0);
    /* The game sends its listener once its filter is in place (or exits). */
    struct pollfd wait = { channel[0], POLLIN, 0 };
    if (poll(&wait, 1, 60000) == 1) listener_fd = receive_fd(channel[0]);
    close(channel[0]);
    if (listener_fd < 0 || game_pidfd < 0) return;
    pthread_t thread;
    pthread_attr_t attributes;
    pthread_attr_init(&attributes);
    pthread_attr_setdetachstate(&attributes, PTHREAD_CREATE_DETACHED);
    pthread_create(&thread, &attributes, supervise, NULL);
    pthread_attr_destroy(&attributes);
}
