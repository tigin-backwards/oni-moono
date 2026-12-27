/* Native crash records of the macOS player (ARCHITECTURE §7, "Native crashes", "On macOS").
 *
 * The shape is Linux's (crash_linux.c): the process Steam started stays the watcher, the parent
 * of the game, so it learns how the game ended (the signal, an end by SIGKILL). The game is not a
 * fork of it but the same executable started again (posix_spawn): a forked child may not use
 * CoreFoundation or Cocoa without an exec, and the game's window needs both. The two share a page
 * of memory (an unlinked file, its descriptor inherited) and two pipes.
 *
 * What sees what (.NET 10 on macOS arm64):
 *  - Our handlers for SIGSEGV, SIGBUS, SIGILL, SIGFPE, SIGTRAP and SIGABRT go in before the
 *    runtime starts. The runtime's (its PAL's) keep them as their "previous action" and call them
 *    for a fault they do not turn into a managed exception, so a managed null reference never
 *    reaches them. A fault no handler of the runtime's sees reaches ours directly.
 *  - An unhandled managed exception, Environment.FailFast, a stack overflow on a managed thread
 *    and libmalloc's checks print their text to standard error and abort(): SIGABRT, with that
 *    text, which passes through the watcher.
 *  - SIGKILL (Force Quit, kill -9, the system when memory runs out) runs nothing in the game.
 *
 * The dumps are the runtime's createdump's (a Mach-O core, MH_CORE, with its .crashreport.json),
 * but run by the watcher, not by the runtime: our handler asks for one and waits, the game
 * stopped in it, while the watcher runs createdump on the game (task_for_pid, as the runtime's own
 * request would). So a fault the runtime never sees gets its dump too, and the watcher writes the
 * hang dumps the same way. createdump runs only when ONI_MOONO_CRASH_CREATEDUMP=1 asks for it and
 * macOS gives it the game without asking for a password (createdump_may_read); otherwise, the
 * default, the game writes its own core (crash_core_mac.c). In
 * the crashing process nothing allocates: a handler copies the fault
 * (siginfo, registers, the top 64 KB of the stack) into the shared page and wakes a thread made
 * at start, which formats it there.
 *
 * Hangs, as on Windows (crash.c): macOS calls an app not responding when its main thread has not
 * taken its events for a few seconds. The game marks each pass of its main run loop in the shared
 * page (a CFRunLoop observer, from moono_crash_install), and once a second the watcher compares
 * that with the clock. A game whose run loop never ran (headless) is never called hung. */

#define _DARWIN_C_SOURCE
#include <CoreFoundation/CoreFoundation.h>
#include <Security/Authorization.h>
#include <dirent.h>
#include <dlfcn.h>
#include <errno.h>
#include <fcntl.h>
#include <limits.h>
#include <mach-o/dyld.h>
#include <mach-o/getsect.h>
#include <mach-o/loader.h>
#include <mach/mach.h>
#include <mach/mach_vm.h>
#include <poll.h>
#include <pthread.h>
#include <pthread/qos.h>
#include <signal.h>
#include <spawn.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <strings.h>
#include <sys/mman.h>
#include <sys/proc.h>
#include <sys/stat.h>
#include <sys/sysctl.h>
#include <sys/types.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>
#include "crash_common.h"
#include "crash_core_mac.h"
#include "crash_linux.h"
#include "crash_report.h"
#include "crash_window.h"

extern char **environ;

#define EXPORT __attribute__((visibility("default"), used))
#define TEXT_MOST 12288
#define PATH_MOST 1024
#define PREFIX_MOST CRASH_HIDE_MOST
#define STACK_COPY (64 * 1024)
#define FRAMES_MOST 24
#define HANG_RULE_MS 5000
#define HANG_DUMPS_MOST CW_HANG_DUMPS_MOST   /* a session's, as on Windows */
#define HANG_DUMPS_WRITTEN 1                 /* the ones a session writes, as on Windows (#222) */
#define HANG_LATE_MS 10000                   /* an end this soon after an episode counts as during it */

enum { SEEN_NONE, SEEN_SIGNAL };
enum { HANG_NONE, HANG_HUNG, HANG_RECOVERED };

/* crash.c's hang_slot_t, read by the player (NativeCrashes.Frame): it logs `line` once
 * `episodes` moves. */
typedef struct
{
    volatile int32_t episodes;
    volatile int32_t state;
    volatile int32_t frame;          /* the player's: the last frame it started, -1 before the first */
    int32_t reserved;
    char line[1536];
} hang_slot_t;

/* The record the game and the watcher share. */
typedef struct
{
    hang_slot_t hang;                /* first: NativeCrashes reads it by these offsets */
    volatile int installed;
    volatile int clean;
    int clean_code;
    volatile int seen;
    int seen_signal, seen_code;
    uint32_t seen_tid;
    uint64_t seen_addr, seen_ip, seen_sp, seen_fp, seen_lr, seen_err, seen_ms;
    uint64_t stack_base;             /* the address `stack` was copied from */
    char seen_thread[64];
    int dumps;                       /* 0: the crash report only, 1: a normal dump, 2: with the heap */
    int user_dumps;                  /* the user's own DOTNET_DbgEnableMiniDump: the runtime's dump */
    int64_t started;
    volatile uint64_t pumped_ms;     /* the main run loop's last pass (monotonic ms); 0: none yet */
    uint32_t main_tid;
    uint32_t text_length;
    char text[TEXT_MOST];
    char log_path[PATH_MOST];
    char createdump[PATH_MOST];      /* beside the runtime's libcoreclr.dylib */
    char prefix[PREFIX_MOST][PATH_MOST / 2];
    char replacement[PREFIX_MOST][32];
    char fault_module[64];
    char version[64], game_build[32], language[16], gpu[128];
    volatile int mods;
    volatile int dialog_off;
    /* A failure the game saw itself (moono_crash_failure): CW_FAIL_*, and why, in English. */
    volatile int failure;
    char failure_text[1024];
    uint32_t stack_length;
    unsigned char stack[STACK_COPY];
    char save_path[PATH_MOST];
    char reason[512];                /* an abort's message, as the libraries left it for crash reports */
    char reason_image[64];
    /* The handler's dump request, answered by the watcher (crash_dump_wanted, crash_dump_done). */
    char dump_path[PATH_MOST];
    uint64_t dump_size;
    volatile int dump_state;         /* 0 none, 1 asked, 2 written, 3 failed */
    char dump_failure[160];
    /* The game's own core (crash_core_mac.c), ordered by the watcher when createdump may not read
     * the game: where, which, and when it is done. */
    char self_path[PATH_MOST];
    int self_heap, self_crash;
    volatile int self_state;         /* 0 none, 1 ordered, 2 written, 3 failed */
    uint64_t self_size;
#if defined(__aarch64__)
    arm_thread_state64_t seen_state; /* the crashed thread's registers at the fault */
#else
    x86_thread_state64_t seen_state;
#endif
    /* What the main thread and the device thread are in (crash_common.h, Breadcrumbs.cs). */
    crash_crumbs crumbs;
} shared_t;

/* ---- the launcher's values for the watcher -------------------------------------------------- */

/* In the sandbox the record is the game's to write, so the watcher takes the paths it writes,
 * deletes, zips or shows from the launcher (SandboxLauncherMac), never from the record
 * (docs/SANDBOX-MACOS.md, "The crash watcher"). The launcher puts them in the watcher's
 * environment, which the watcher takes out before it starts the game:
 * ONI_MOONO_CRASH_TRUST_LOG (Player.log; the dumps go beside it), ONI_MOONO_CRASH_TRUST_SAVES
 * (a save the crash zip may take is a .sav under it) and ONI_MOONO_CRASH_TRUST_HIDE (the personal
 * folders to hide: PATH, REPLACEMENT, ... separated by U+001F). */
#define TRUST_LOG "ONI_MOONO_CRASH_TRUST_LOG"
#define TRUST_SAVES "ONI_MOONO_CRASH_TRUST_SAVES"
#define TRUST_HIDE "ONI_MOONO_CRASH_TRUST_HIDE"

typedef struct
{
    int on;
    char log_path[PATH_MOST];
    char save_folder[PATH_MOST];
    char prefix[PREFIX_MOST][PATH_MOST / 2];
    char replacement[PREFIX_MOST][32];
} trusted_t;

static trusted_t trusted;

/* 1: none asked for, or taken; 0: asked for and unusable (no watcher then, rather than one that
 * trusts the record). */
static int take_trust(void)
{
    const char *log = getenv(TRUST_LOG), *saves = getenv(TRUST_SAVES), *hide = getenv(TRUST_HIDE);
    int asked = log || saves || hide;
    int ok = !asked || (log && log[0] == '/' && strlen(log) < PATH_MOST && saves && saves[0] == '/' && strlen(saves) < PATH_MOST);
    if (asked && ok)
    {
        trusted.on = 1;
        snprintf(trusted.log_path, sizeof trusted.log_path, "%s", log);
        snprintf(trusted.save_folder, sizeof trusted.save_folder, "%s", saves);
        for (int i = 0; hide && *hide && i < PREFIX_MOST; i++)
        {
            const char *end = strchr(hide, 0x1F);
            size_t n = end ? (size_t)(end - hide) : strlen(hide);
            snprintf(trusted.prefix[i], sizeof trusted.prefix[i], "%.*s", (int)n, hide);
            hide = end ? end + 1 : hide + n;
            end = strchr(hide, 0x1F);
            n = end ? (size_t)(end - hide) : strlen(hide);
            snprintf(trusted.replacement[i], sizeof trusted.replacement[i], "%.*s", (int)n, hide);
            hide = end ? end + 1 : hide + n;
        }
    }
    unsetenv(TRUST_LOG);
    unsetenv(TRUST_SAVES);
    unsetenv(TRUST_HIDE);
    return ok;
}

static shared_t *shared;

/* Player.log's path: the launcher's in the sandbox, the record's otherwise (the game outside the
 * sandbox can write anything the watcher can). */
static const char *log_path_of(void)
{
    static char taken[PATH_MOST];
    if (trusted.on) return trusted.log_path;
    snprintf(taken, sizeof taken, "%.*s", (int)sizeof shared->log_path, shared->log_path);
    return taken;
}

/* The personal folders to hide: the launcher's in the sandbox. */
static void hide_of(crash_hide *hide)
{
    hide->count = 0;
    for (int i = 0; i < PREFIX_MOST; i++)
    {
        const char *path = trusted.on ? trusted.prefix[i] : shared->prefix[i];
        const char *with = trusted.on ? trusted.replacement[i] : shared->replacement[i];
        if (!path[0] || !memchr(path, 0, PATH_MOST / 2) || !memchr(with, 0, 32)) break;
        hide->path[i] = path;
        hide->replacement[i] = with;
        hide->count++;
    }
}

/* ONI_MOONO_CRASH_DEBUG=1 (the CI's checks): the watcher's and the handler's steps on standard
 * error, "[crash-watch] ...". */
static int debugging;

static void debug_text(const char *text)
{
    if (!debugging) return;
    char line[600];
    size_t n = 0;
    for (const char *p = "[crash-watch] "; *p && n < sizeof line - 2; p++) line[n++] = *p;
    for (const char *p = text; *p && n < sizeof line - 2; p++) line[n++] = *p;
    line[n++] = '\n';
    if (write(2, line, n) < 0) { }
}

static uint64_t monotonic_ms(void)
{
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return (uint64_t)t.tv_sec * 1000 + (uint64_t)t.tv_nsec / 1000000;
}

static uint32_t thread_id(void)
{
    uint64_t id = 0;
    pthread_threadid_np(NULL, &id);
    return (uint32_t)id;
}

static const char *signal_name(int sig)
{
    switch (sig)
    {
    case SIGSEGV: return "SIGSEGV";
    case SIGBUS: return "SIGBUS";
    case SIGILL: return "SIGILL";
    case SIGFPE: return "SIGFPE";
    case SIGABRT: return "SIGABRT";
    case SIGTRAP: return "SIGTRAP";
    case SIGSYS: return "SIGSYS";
    case SIGKILL: return "SIGKILL";
    case SIGTERM: return "SIGTERM";
    case SIGINT: return "SIGINT";
    case SIGHUP: return "SIGHUP";
    case SIGQUIT: return "SIGQUIT";
    case SIGPIPE: return "SIGPIPE";
    default: return NULL;
    }
}

static const char *signal_meaning(int sig)
{
    switch (sig)
    {
    case SIGSEGV: return "invalid memory access";
    case SIGBUS: return "bus error";
    case SIGILL: return "illegal instruction";
    case SIGFPE: return "arithmetic error";
    case SIGABRT: return "abort";
    case SIGTRAP: return "trap (a fast fail)";
    case SIGSYS: return "bad system call";
    case SIGKILL: return "killed";
    case SIGTERM: return "terminated";
    case SIGINT: return "interrupted (Ctrl+C)";
    case SIGHUP: return "hang-up";
    case SIGQUIT: return "quit";
    case SIGPIPE: return "broken pipe";
    default: return NULL;
    }
}

static const char *code_meaning(int sig, int code)
{
    if (sig == SIGSEGV && code == SEGV_MAPERR) return "address not mapped";
    if (sig == SIGSEGV && code == SEGV_ACCERR) return "no access";
    if (sig == SIGBUS && code == BUS_ADRALN) return "misaligned address";
    if (sig == SIGBUS && code == BUS_ADRERR) return "no such physical address (a truncated file?)";
    if (sig == SIGFPE && code == FPE_INTDIV) return "integer division by zero";
    if (sig == SIGFPE && code == FPE_INTOVF) return "integer overflow";
    if (sig == SIGILL && code == ILL_ILLOPN) return "illegal operand";
    if (sig == SIGILL && code == ILL_ILLOPC) return "illegal opcode";
    return NULL;
}

static int is_fault(int sig)
{
    return sig == SIGSEGV || sig == SIGBUS || sig == SIGILL || sig == SIGFPE || sig == SIGTRAP;
}

static void put_signal(crash_out *o, int sig)
{
    const char *name = signal_name(sig);
    if (name) crash_put(o, name);
    else { crash_put(o, "signal "); crash_put_dec(o, (uint64_t)sig); }
}

static void from_utf16(const uint16_t *s, char *out, size_t most)
{
    size_t n = 0;
    while (s && *s && n + 4 < most)
    {
        uint32_t c = *s++;
        if (c >= 0xD800 && c < 0xDC00 && *s >= 0xDC00 && *s < 0xE000) c = 0x10000 + ((c - 0xD800) << 10) + (*s++ - 0xDC00);
        if (c < 0x80) out[n++] = (char)c;
        else if (c < 0x800) { out[n++] = (char)(0xC0 | c >> 6); out[n++] = (char)(0x80 | (c & 63)); }
        else if (c < 0x10000) { out[n++] = (char)(0xE0 | c >> 12); out[n++] = (char)(0x80 | (c >> 6 & 63)); out[n++] = (char)(0x80 | (c & 63)); }
        else { out[n++] = (char)(0xF0 | c >> 18); out[n++] = (char)(0x80 | (c >> 12 & 63)); out[n++] = (char)(0x80 | (c >> 6 & 63)); out[n++] = (char)(0x80 | (c & 63)); }
    }
    if (most) out[n] = 0;
}

static void put_path(crash_out *o, const char *path)
{
    for (int i = 0; i < PREFIX_MOST; i++)
    {
        const char *prefix = shared->prefix[i];
        size_t n = strlen(prefix);
        if (n && strncmp(path, prefix, n) == 0 && (path[n] == 0 || path[n] == '/'))
        {
            crash_put(o, shared->replacement[i]);
            crash_put(o, path + n);
            return;
        }
    }
    crash_put(o, path);
}

static const char *file_part(const char *path)
{
    const char *slash = strrchr(path, '/');
    return slash ? slash + 1 : path;
}

static int env_is(const char *name, const char *value)
{
    const char *v = getenv(name);
    return v && strcmp(v, value) == 0;
}

/* ---- the game's side ---------------------------------------------------------------------- */

static int format_wanted[2] = { -1, -1 }, format_done[2] = { -1, -1 };   /* pipes: handler to formatter and back */
static int dump_ask = -1, dump_answer = -1;                              /* to the watcher and back (inherited) */
static int dump_order = -1;                                              /* the watcher's orders for the game's own core */
static uint32_t formatter_tid;
static volatile int noting;
static int watched;

/* `n` bytes of this process's memory at `at`, read without faulting: what could be read. */
static size_t safe_read(uint64_t at, void *to, size_t n)
{
    mach_vm_size_t got = 0;
    if (mach_vm_read_overwrite(mach_task_self(), (mach_vm_address_t)at, (mach_vm_size_t)n, (mach_vm_address_t)(uintptr_t)to, &got) != KERN_SUCCESS) return 0;
    return (size_t)got;
}

/* The image holding `address`: its path and header (the base its offsets count from); 0 for
 * none (generated code). */
static int module_of(uint64_t address, const char **path, uint64_t *base)
{
    Dl_info info;
    if (!address || !dladdr((const void *)(uintptr_t)address, &info) || !info.dli_fname || !info.dli_fbase) return 0;
    *path = info.dli_fname;
    *base = (uint64_t)(uintptr_t)info.dli_fbase;
    return 1;
}

/* The image's LC_UUID, as dyld and Apple's crash reports print it; empty when none. */
static void image_uuid(uint64_t base, char *out, size_t most)
{
    out[0] = 0;
    struct mach_header_64 h;
    if (safe_read(base, &h, sizeof h) != sizeof h || h.magic != MH_MAGIC_64 || h.ncmds > 512) return;
    uint64_t at = base + sizeof h;
    for (uint32_t i = 0; i < h.ncmds; i++)
    {
        struct load_command lc;
        if (safe_read(at, &lc, sizeof lc) != sizeof lc || lc.cmdsize < sizeof lc) return;
        if (lc.cmd == LC_UUID)
        {
            struct uuid_command u;
            if (safe_read(at, &u, sizeof u) != sizeof u) return;
            size_t k = 0;
            for (int j = 0; j < 16 && k + 3 < most; j++)
            {
                if (j == 4 || j == 6 || j == 8 || j == 10) out[k++] = '-';
                out[k++] = "0123456789ABCDEF"[u.uuid[j] >> 4];
                out[k++] = "0123456789ABCDEF"[u.uuid[j] & 15];
            }
            out[k] = 0;
            return;
        }
        at += lc.cmdsize;
    }
}

static void put_frame(crash_out *o, uint64_t ip)
{
    const char *path;
    uint64_t base;
    if (module_of(ip, &path, &base))
    {
        crash_put(o, file_part(path));
        crash_put(o, "+");
        crash_put_hex(o, ip - base, 1);
    }
    else crash_put_hex(o, ip, 1);
}

/* The message a system library left for the crash report before an abort (libmalloc's
 * "pointer being freed was not allocated", assert's, the stack protector's): each image's
 * __DATA,__crash_info section (crashreporter_annotations_t: version, then the message's address). */
static void abort_reason(void)
{
    shared->reason[0] = shared->reason_image[0] = 0;
    for (uint32_t i = 0, n = _dyld_image_count(); i < n; i++)
    {
        const struct mach_header_64 *h = (const struct mach_header_64 *)_dyld_get_image_header(i);
        if (!h || h->magic != MH_MAGIC_64) continue;
        unsigned long size = 0;
        const uint8_t *info = getsectiondata(h, "__DATA", "__crash_info", &size);
        if (!info || size < 16) continue;
        uint64_t version = 0, message = 0;
        if (safe_read((uint64_t)(uintptr_t)info, &version, 8) != 8 || safe_read((uint64_t)(uintptr_t)info + 8, &message, 8) != 8 || !message || version > 16) continue;
        char text[sizeof shared->reason];
        size_t got = safe_read(message, text, sizeof text - 1);
        if (!got) continue;
        text[got] = 0;
        size_t k = 0;
        for (size_t j = 0; text[j] && k + 1 < sizeof text; j++) text[k++] = text[j] == '\n' || text[j] == '\r' ? ' ' : text[j];
        while (k && text[k - 1] == ' ') k--;
        text[k] = 0;
        if (!k) continue;
        /* abort()'s own "abort() called" only when no library said more */
        int plain = strcmp(text, "abort() called") == 0;
        if (shared->reason[0] && plain) continue;
        memcpy(shared->reason, text, k + 1);
        const char *name = _dyld_get_image_name(i);
        snprintf(shared->reason_image, sizeof shared->reason_image, "%s", name ? file_part(name) : "?");
        if (!plain) return;
    }
}

/* Return addresses with any pointer authentication bits stripped (47-bit user addresses). */
static uint64_t strip(uint64_t a) { return a & 0x00007FFFFFFFFFFFull; }

/* The fault in the shared record as two lines: what, where, which thread; the stack walked by its
 * frame pointers on the copied stack (the watcher puts the runtime's crash report's in its place
 * when that one reaches the fault). */
static void format_fault(void)
{
    crash_out o = { shared->text, 0, TEXT_MOST };
    int sig = shared->seen_signal;
    crash_put(&o, "[engine] native crash: ");
    put_signal(&o, sig);
    const char *meaning = signal_meaning(sig), *detail = code_meaning(sig, shared->seen_code);
    if (meaning) { crash_put(&o, " "); crash_put(&o, meaning); }
    if (is_fault(sig) && sig != SIGTRAP)
    {
        crash_put(&o, " (");
        if (detail) { crash_put(&o, detail); crash_put(&o, ", "); }
        if (sig == SIGSEGV || sig == SIGBUS)
            crash_put(&o, shared->seen_err & 0x10 ? "executing " : shared->seen_err & 2 ? "writing " : "reading ");
        else crash_put(&o, "at ");
        crash_put_hex(&o, shared->seen_addr, 1);
        crash_put(&o, ")");
    }
    crash_put(&o, " in ");
    const char *path;
    uint64_t base, ip = shared->seen_ip;
    shared->fault_module[0] = 0;
    if (module_of(ip, &path, &base))
    {
        snprintf(shared->fault_module, sizeof shared->fault_module, "%s", file_part(path));
        crash_put(&o, file_part(path));
        crash_put(&o, "+");
        crash_put_hex(&o, ip - base, 1);
        char id[48];
        image_uuid(base, id, sizeof id);
        crash_put(&o, " (");
        if (id[0]) { crash_put(&o, "uuid "); crash_put(&o, id); crash_put(&o, ", "); }
        put_path(&o, path);
        crash_put(&o, ")");
    }
    else
    {
        crash_put_hex(&o, ip, 1);
        crash_put(&o, " (no module: generated code)");
    }
    crash_put(&o, " on thread ");
    crash_put_dec(&o, shared->seen_tid);
    if (shared->seen_tid == shared->main_tid) crash_put(&o, " (main)");
    else if (shared->seen_thread[0]) { crash_put(&o, " \""); crash_put(&o, shared->seen_thread); crash_put(&o, "\""); }
    crash_put(&o, "\n");
    if (sig == SIGABRT)
    {
        abort_reason();
        if (shared->reason[0])
        {
            crash_put(&o, "[engine] native crash: reason (");
            crash_put(&o, shared->reason_image);
            crash_put(&o, "): ");
            crash_put(&o, shared->reason);
            crash_put(&o, "\n");
        }
    }

    /* The stack: the fault, the link register (a leaf function's caller), then the frame records
     * (x29: the caller's frame pointer, then the return address) on the copied stack. Runs of
     * one frame (recursion) and of frames outside any image (generated code) as one. */
    static uint64_t frames[FRAMES_MOST * 8];
    static int in_module[FRAMES_MOST * 8];
    int count = 0;
    const char *p;
    uint64_t b;
    in_module[count] = module_of(ip, &p, &b);
    frames[count++] = ip;
    uint64_t lr = strip(shared->seen_lr), sp = shared->stack_base, fp = shared->seen_fp;
#if defined(__x86_64__)
    /* x86_64 has no link register: a leaf function's return address is the word at the stack
     * pointer, taken when it points into an image (a frame's local otherwise). */
    if (!lr && sp == shared->seen_sp && shared->stack_length >= 8)
    {
        uint64_t top;
        memcpy(&top, shared->stack, 8);
        if (module_of(strip(top), &p, &b)) lr = strip(top);
    }
#endif
    uint64_t first_return = 0;
    if (fp >= sp && fp + 16 <= sp + shared->stack_length) memcpy(&first_return, shared->stack + (fp - sp) + 8, 8);
    if (lr && strip(first_return) != lr) { in_module[count] = module_of(lr, &p, &b); frames[count++] = lr; }
    for (int guard = 0; fp >= sp && fp + 16 <= sp + shared->stack_length && count < FRAMES_MOST * 8 && guard < 4096; guard++)
    {
        uint64_t next, ret;
        memcpy(&next, shared->stack + (fp - sp), 8);
        memcpy(&ret, shared->stack + (fp - sp) + 8, 8);
        ret = strip(ret);
        if (!ret) break;
        in_module[count] = module_of(ret, &p, &b);
        frames[count++] = ret;
        if (next <= fp) break;
        fp = next;
    }
    crash_put(&o, "[engine] native crash stack (frame pointers): ");
    int groups = 0, i = 0;
    for (; i < count && groups < FRAMES_MOST; groups++)
    {
        int run = 1;
        while (i + run < count && (in_module[i] ? frames[i + run] == frames[i] : !in_module[i + run])) run++;
        if (groups) crash_put(&o, ", ");
        if (in_module[i]) put_frame(&o, frames[i]);
        else { crash_put_dec(&o, (uint64_t)run); crash_put(&o, run == 1 ? " frame of generated code" : " frames of generated code"); }
        if (in_module[i] && run > 1) { crash_put(&o, " (x"); crash_put_dec(&o, (uint64_t)run); crash_put(&o, ")"); }
        i += run;
    }
    if (i < count) crash_put(&o, ", ...");
    crash_put(&o, "\n");
    shared->text_length = o.length;
}

static void *formatter(void *unused)
{
    (void)unused;
    formatter_tid = thread_id();
    pthread_setname_np("Crash record");
    /* Asleep until a crash: utility, as the watcher's threads (ThreadQos in the player). */
    pthread_set_qos_class_self_np(QOS_CLASS_UTILITY, 0);
    char v;
    for (;;)
    {
        struct pollfd wait[2] = { { format_wanted[0], POLLIN, 0 }, { dump_order, POLLIN, 0 } };
        if (poll(wait, dump_order >= 0 ? 2 : 1, -1) < 0) { if (errno == EINTR) continue; break; }
        if (wait[0].revents & POLLIN)
        {
            if (read(format_wanted[0], &v, 1) != 1) break;
            format_fault();
            v = 1;
            if (write(format_done[1], &v, 1) < 0) { /* the handler gives up after its wait */ }
        }
        if (dump_order >= 0 && (wait[1].revents & (POLLIN | POLLHUP)))
        {
            if (read(dump_order, &v, 1) != 1) { dump_order = -1; continue; }
            /* The core the watcher ordered (its path in the page), written here. */
            int fd = open(shared->self_path, O_WRONLY | O_CREAT | O_TRUNC | O_CLOEXEC, 0644);
            uint64_t size = 0;
            if (fd >= 0)
            {
                const void *state = shared->self_crash ? &shared->seen_state : NULL;
                size = crash_core_write(fd, shared->self_crash ? shared->seen_tid : 0, state, shared->self_heap);
                close(fd);
            }
            shared->self_size = size;
            __sync_synchronize();
            shared->self_state = size ? 2 : 3;
        }
    }
    return NULL;
}

/* The watcher's createdump on this process, which stays stopped here until it is written (or the
 * watcher gives up). Called from a handler: only reads and writes. */
static void ask_dump(int sig)
{
    if (dump_ask < 0 || dump_answer < 0 || shared->user_dumps) return;
    shared->dump_state = 1;
    char v = (char)sig;
    if (write(dump_ask, &v, 1) != 1) return;
    struct pollfd done = { dump_answer, POLLIN, 0 };
    int wait_ms = shared->dumps == 2 ? 900000 : 180000;
    for (int waited = 0; waited < wait_ms; waited += 1000)
        if (poll(&done, 1, 1000) == 1) { if (read(dump_answer, &v, 1) < 0) { } break; }
}

static const int handled[] = { SIGSEGV, SIGBUS, SIGILL, SIGFPE, SIGTRAP, SIGABRT };

/* A fault the runtime left alone (so not in managed code), or abort(): noted in the shared
 * record, formatted by the formatter thread, dumped by the watcher; then the signal's default
 * action, so the fault run again (or abort's own raise) ends the process with it. */
static void handler(int sig, siginfo_t *info, void *context)
{
    int saved = errno;
    ucontext_t *uc = (ucontext_t *)context;
    uint32_t tid = thread_id();
    if (shared && shared->installed && tid != formatter_tid && __sync_bool_compare_and_swap(&noting, 0, 1))
    {
        shared->seen_signal = sig;
        shared->seen_code = info->si_code;
        shared->seen_addr = (uint64_t)(uintptr_t)info->si_addr;
        shared->seen_tid = tid;
        shared->seen_thread[0] = 0;
        pthread_getname_np(pthread_self(), shared->seen_thread, sizeof shared->seen_thread);
#if defined(__aarch64__)
        shared->seen_ip = strip((uint64_t)__darwin_arm_thread_state64_get_pc(uc->uc_mcontext->__ss));
        shared->seen_sp = (uint64_t)__darwin_arm_thread_state64_get_sp(uc->uc_mcontext->__ss);
        shared->seen_fp = (uint64_t)__darwin_arm_thread_state64_get_fp(uc->uc_mcontext->__ss);
        shared->seen_lr = (uint64_t)__darwin_arm_thread_state64_get_lr(uc->uc_mcontext->__ss);
        memcpy(&shared->seen_state, &uc->uc_mcontext->__ss, sizeof shared->seen_state);
        /* ESR: a data abort (class 0x24/0x25) says write in WnR (bit 6); an instruction abort
         * (0x20/0x21) is an execution. As Linux's page fault error code: 2 write, 0x10 execute. */
        uint32_t esr = uc->uc_mcontext->__es.__esr, ec = esr >> 26;
        /* The fault address register: si_addr is the page's on macOS (0 for address 1). */
        if (sig == SIGSEGV || sig == SIGBUS) shared->seen_addr = (uint64_t)uc->uc_mcontext->__es.__far;
        shared->seen_err = (ec == 0x20 || ec == 0x21) ? 0x10 : (ec == 0x24 || ec == 0x25) && (esr & 0x40) ? 2 : 0;
#else
        shared->seen_ip = (uint64_t)uc->uc_mcontext->__ss.__rip;
        shared->seen_sp = (uint64_t)uc->uc_mcontext->__ss.__rsp;
        shared->seen_fp = (uint64_t)uc->uc_mcontext->__ss.__rbp;
        shared->seen_lr = 0;
        shared->seen_err = (uint64_t)uc->uc_mcontext->__es.__err;
        memcpy(&shared->seen_state, &uc->uc_mcontext->__ss, sizeof shared->seen_state);
#endif
        shared->seen_ms = monotonic_ms();
        /* From the stack pointer up; past it when that is in the guard page (a stack overflow). */
        uint32_t copied = 0;
        uint64_t base = shared->seen_sp;
        for (int skipped = 0; skipped < 8 && safe_read(base, shared->stack, 8) != 8; skipped++) base = (base + 4096) & ~(uint64_t)4095;
        shared->stack_base = base;
        while (copied < STACK_COPY)
        {
            size_t got = safe_read(base + copied, shared->stack + copied, 4096 - ((base + copied) & 4095));
            if (got == 0) break;
            copied += (uint32_t)got;
        }
        shared->stack_length = copied > STACK_COPY ? STACK_COPY : copied;
        shared->text_length = 0;
        shared->text[0] = 0;
        if (format_wanted[1] >= 0)
        {
            char v = 1;
            if (write(format_wanted[1], &v, 1) == 1)
            {
                struct pollfd done = { format_done[0], POLLIN, 0 };
                if (poll(&done, 1, 5000) == 1 && read(format_done[0], &v, 1) < 0) { /* the note stands */ }
            }
        }
        __sync_synchronize();
        shared->seen = SEEN_SIGNAL;
        debug_text("handler: noted, asking for the dump");
        ask_dump(sig);
        debug_text("handler: the dump's answer came (or the wait ended)");
    }
    struct sigaction dfl;
    memset(&dfl, 0, sizeof dfl);
    dfl.sa_handler = SIG_DFL;
    sigaction(sig, &dfl, NULL);
    errno = saved;
}

static void watch(pid_t game, int pipe_read, int err_out, int ask_read, int answer_write, const char *exe, int argc, char **argv);
static int order_write = -1;

static void set_cloexec(int fd, int on)
{
    int flags = fcntl(fd, F_GETFD);
    if (flags >= 0) fcntl(fd, F_SETFD, on ? flags | FD_CLOEXEC : flags & ~FD_CLOEXEC);
}

static int pipe_cloexec(int fds[2])
{
    if (pipe(fds) != 0) { fds[0] = fds[1] = -1; return 0; }
    set_cloexec(fds[0], 1);
    set_cloexec(fds[1], 1);
    return 1;
}

/* The game: started by the watcher with the shared page and the dump pipes as
 * ONI_MOONO_CRASH_PAGE=PAGE:ASK:ANSWER:ORDER. */
static void start_game(const char *page)
{
    debugging = getenv("ONI_MOONO_CRASH_DEBUG") != NULL;
    int fd = -1, ask = -1, answer = -1, order = -1;
    if (sscanf(page, "%d:%d:%d:%d", &fd, &ask, &answer, &order) != 4) return;
    unsetenv("ONI_MOONO_CRASH_PAGE");
    void *map = mmap(NULL, sizeof(shared_t), PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
    close(fd);
    if (map == MAP_FAILED) return;
    shared = (shared_t *)map;
    dump_ask = ask;
    dump_answer = answer;
    dump_order = order;
    if (order >= 0) set_cloexec(order, 1);
    set_cloexec(ask, 1);
    set_cloexec(answer, 1);
    watched = 1;
    shared->main_tid = thread_id();
    struct sigaction ours;
    memset(&ours, 0, sizeof ours);
    ours.sa_sigaction = handler;
    ours.sa_flags = SA_SIGINFO | SA_ONSTACK;
    sigemptyset(&ours.sa_mask);
    for (size_t i = 0; i < sizeof handled / sizeof handled[0]; i++) sigaction(handled[i], &ours, NULL);
}

void crash_start(const char *exe, int argc, char **argv)
{
    const char *page = getenv("ONI_MOONO_CRASH_PAGE");
    if (page) { start_game(page); return; }
    /* Standard error as this process was started with it (crash_linux.c says why). */
    const char *marker = getenv("ONI_MOONO_STDERR");
    struct stat err_stat;
    if (marker && fstat(2, &err_stat) == 0 && S_ISFIFO(err_stat.st_mode))
    {
        unsigned long long dev = 0, ino = 0;
        int fd = -1;
        struct stat kept;
        if (strcmp(marker, "none") == 0)
        {
            int null = open("/dev/null", O_WRONLY | O_CLOEXEC);
            if (null >= 0) { dup2(null, 2); close(null); }
        }
        else if (sscanf(marker, "%llu:%llu:%d", &dev, &ino, &fd) == 3 && fd > 2 && fstat(fd, &kept) == 0
                 && (unsigned long long)kept.st_dev == dev && (unsigned long long)kept.st_ino == ino)
            dup2(fd, 2);
    }
    unsetenv("ONI_MOONO_STDERR");
    if (env_is("ONI_MOONO_CRASH_WATCH", "off")) return;
    if (!take_trust()) return;
    debugging = getenv("ONI_MOONO_CRASH_DEBUG") != NULL;

    /* The shared page: an unlinked file, its descriptor inherited by the game. */
    const char *tmp = getenv("TMPDIR");
    char name[PATH_MOST];
    snprintf(name, sizeof name, "%s/oni-moono-crash-XXXXXX", tmp && tmp[0] ? tmp : "/tmp");
    int page_fd = mkstemp(name);
    if (page_fd < 0) return;
    unlink(name);
    if (ftruncate(page_fd, (off_t)sizeof(shared_t)) != 0) { close(page_fd); return; }
    void *map = mmap(NULL, sizeof(shared_t), PROT_READ | PROT_WRITE, MAP_SHARED, page_fd, 0);
    if (map == MAP_FAILED) { close(page_fd); return; }
    shared = (shared_t *)map;
    shared->mods = -1;
    shared->hang.frame = -1;
    shared->started = (int64_t)time(NULL);

    /* --crash-dumps (ONI_CRASH_DUMPS in its place): on, a normal dump (createdump --normal: the
     * threads' stacks, the modules, the runtime's data); full, with the heap (--withheap); off,
     * the crash report alone. The user's own DOTNET_DbgEnableMiniDump: the runtime writes its
     * dump as that says, and ours stays out. */
    const char *dumps = "on";
    for (int i = 1; i + 1 < argc; i++) if (strcmp(argv[i], "--crash-dumps") == 0) dumps = argv[i + 1];
    const char *forced = getenv("ONI_CRASH_DUMPS");
    if (forced && (strcmp(forced, "on") == 0 || strcmp(forced, "off") == 0 || strcmp(forced, "full") == 0)) dumps = forced;
    shared->dumps = strcmp(dumps, "full") == 0 ? 2 : strcmp(dumps, "off") == 0 ? 0 : 1;
    shared->user_dumps = getenv("DOTNET_DbgEnableMiniDump") != NULL;

    int fds[2] = { -1, -1 }, ask[2] = { -1, -1 }, answer[2] = { -1, -1 }, order[2] = { -1, -1 };
    int err_valid = fcntl(2, F_GETFD) >= 0;
    if (!err_valid || !isatty(2)) pipe_cloexec(fds);
    int err_copy = fds[0] >= 0 && err_valid ? fcntl(2, F_DUPFD_CLOEXEC, 3) : -1;
    pipe_cloexec(ask);
    pipe_cloexec(answer);
    pipe_cloexec(order);

    /* What the game inherits: the page, its ends of the dump pipes, a copy of where standard error
     * went (ONI_MOONO_STDERR, for a player App.Restart starts), the pipe as standard error. */
    char value[96];
    int kept = err_copy >= 0 ? fcntl(err_copy, F_DUPFD, 3) : -1;
    struct stat s;
    if (kept >= 0 && fstat(kept, &s) == 0) snprintf(value, sizeof value, "%llu:%llu:%d", (unsigned long long)s.st_dev, (unsigned long long)s.st_ino, kept);
    else snprintf(value, sizeof value, "none");
    setenv("ONI_MOONO_STDERR", value, 1);
    set_cloexec(page_fd, 0);
    if (ask[1] >= 0) set_cloexec(ask[1], 0);
    if (answer[0] >= 0) set_cloexec(answer[0], 0);
    if (order[0] >= 0) set_cloexec(order[0], 0);
    snprintf(value, sizeof value, "%d:%d:%d:%d", page_fd, ask[1], answer[0], order[0]);
    setenv("ONI_MOONO_CRASH_PAGE", value, 1);
    /* The runtime takes breakpoint exceptions through its Mach exception port (for a managed
     * debugger) and, for a trap in native code (__builtin_trap, Swift's and the system's checks),
     * restarts it at the same instruction: the game spins there forever. PAL_MachExceptionMode=2
     * leaves breakpoints to the system, which ends the game with SIGTRAP through our handler (no
     * managed debugger then; the user's own setting wins). */
    int pal_mode_ours = !getenv("PAL_MachExceptionMode");
    if (pal_mode_ours) setenv("PAL_MachExceptionMode", "2", 1);

    posix_spawn_file_actions_t actions;
    posix_spawn_file_actions_init(&actions);
    if (fds[1] >= 0) posix_spawn_file_actions_adddup2(&actions, fds[1], 2);
    posix_spawnattr_t attributes;
    posix_spawnattr_init(&attributes);
    /* The runtime keeps its handlers off SIGINT and SIGQUIT when they are ignored at its start. */
    sigset_t defaults;
    sigemptyset(&defaults);
    sigaddset(&defaults, SIGINT);
    sigaddset(&defaults, SIGQUIT);
    sigaddset(&defaults, SIGPIPE);
    posix_spawnattr_setsigdefault(&attributes, &defaults);
    posix_spawnattr_setflags(&attributes, POSIX_SPAWN_SETSIGDEF);
    fflush(NULL);
    pid_t game = -1;
    int spawned = posix_spawn(&game, exe, &actions, &attributes, argv, environ);
    posix_spawn_file_actions_destroy(&actions);
    posix_spawnattr_destroy(&attributes);
    unsetenv("ONI_MOONO_CRASH_PAGE");
    unsetenv("ONI_MOONO_STDERR");
    if (pal_mode_ours) unsetenv("PAL_MachExceptionMode");
    close(page_fd);
    if (kept >= 0) close(kept);
    if (fds[1] >= 0) close(fds[1]);
    if (ask[1] >= 0) close(ask[1]);
    if (answer[0] >= 0) close(answer[0]);
    if (order[0] >= 0) close(order[0]);
    order_write = order[1];
    if (spawned != 0)
    {
        /* No watcher: this process runs the game, unrecorded. */
        if (fds[0] >= 0) close(fds[0]);
        if (err_copy >= 0) close(err_copy);
        if (ask[0] >= 0) close(ask[0]);
        if (answer[1] >= 0) close(answer[1]);
        if (order[1] >= 0) close(order[1]);
        munmap(shared, sizeof(shared_t));
        shared = NULL;
        return;
    }
    watch(game, fds[0], err_copy, ask[0], answer[1], exe, argc, argv);
    _exit(1);   /* not reached */
}

void crash_exiting(int code)
{
    if (!shared) return;
    shared->clean_code = code;
    __sync_synchronize();
    shared->clean = 1;
}

/* Each pass of the main run loop (Cocoa's event loop, GLFW's polls): what the watcher's hang
 * check compares with the clock. */
static void run_loop_pass(CFRunLoopObserverRef observer, CFRunLoopActivity activity, void *unused)
{
    (void)observer;
    (void)activity;
    (void)unused;
    if (shared) shared->pumped_ms = monotonic_ms();
}

/* createdump beside the runtime's libcoreclr.dylib, as loaded. */
static void find_createdump(void)
{
    for (uint32_t i = 0, n = _dyld_image_count(); i < n; i++)
    {
        const char *image = _dyld_get_image_name(i);
        if (!image || strcmp(file_part(image), "libcoreclr.dylib") != 0) continue;
        char path[PATH_MOST];
        snprintf(path, sizeof path, "%.*s/createdump", (int)(file_part(image) - image - 1), image);
        if (access(path, X_OK) == 0) snprintf(shared->createdump, sizeof shared->createdump, "%s", path);
        return;
    }
}

/* Called by the player (NativeCrashes.cs) once Player.log is open, on the main thread: as on
 * Linux (crash_linux.c). 1 when the watcher runs, with 2 added when the user's own
 * DOTNET_DbgEnableMiniDump settings write the dump. */
EXPORT int moono_crash_install(const uint16_t *log_path, uint32_t main, int dumps, const uint16_t *prefixes)
{
    static int installed;
    if (!shared || installed) return 0;
    installed = 1;
    (void)dumps;
    shared->main_tid = main;
    from_utf16(log_path, shared->log_path, sizeof shared->log_path);
    for (int i = 0; prefixes && *prefixes && i < PREFIX_MOST; i++)
    {
        from_utf16(prefixes, shared->prefix[i], sizeof shared->prefix[i]);
        while (*prefixes) prefixes++;
        prefixes++;
        from_utf16(prefixes, shared->replacement[i], sizeof shared->replacement[i]);
        while (*prefixes) prefixes++;
        prefixes++;
    }
    find_createdump();
    /* The runtime's handlers for SIGSEGV and SIGBUS (which call ours) on the alternate stack of a
     * thread that has one, as ours are: macOS's runtime installs them without, so a stack
     * overflow on a native thread could not run them (the system then ends it with SIGILL). */
    const int on_stack[] = { SIGSEGV, SIGBUS };
    for (int i = 0; i < 2; i++)
    {
        struct sigaction current;
        if (sigaction(on_stack[i], NULL, &current) == 0 && (current.sa_flags & SA_SIGINFO) && current.sa_sigaction != handler && !(current.sa_flags & SA_ONSTACK))
        {
            current.sa_flags |= SA_ONSTACK;
            sigaction(on_stack[i], &current, NULL);
        }
    }
    if (!pipe_cloexec(format_wanted) || !pipe_cloexec(format_done)) return 0;
    pthread_attr_t attributes;
    pthread_attr_init(&attributes);
    pthread_attr_setstacksize(&attributes, 512 * 1024);
    pthread_t thread;
    int started = pthread_create(&thread, &attributes, formatter, NULL) == 0;
    pthread_attr_destroy(&attributes);
    if (!started) return 0;
    pthread_detach(thread);
    CFRunLoopObserverRef observer = CFRunLoopObserverCreate(NULL, kCFRunLoopEntry | kCFRunLoopBeforeSources | kCFRunLoopAfterWaiting | kCFRunLoopExit,
                                                            true, 0, run_loop_pass, NULL);
    if (observer) CFRunLoopAddObserver(CFRunLoopGetMain(), observer, kCFRunLoopCommonModes);
    __sync_synchronize();
    shared->installed = 1;
    return watched ? 1 | (shared->user_dumps ? 2 : 0) : 0;
}

static int key_is(const uint16_t *key, const char *name)
{
    while (*name && *key == (uint16_t)(unsigned char)*name) { key++; name++; }
    return *name == 0 && *key == 0;
}

EXPORT void moono_crash_describe(const uint16_t *key, const uint16_t *value)
{
    if (!shared || !key || !value) return;
    char v[PATH_MOST];
    from_utf16(value, v, sizeof v);
    if (key_is(key, "version")) snprintf(shared->version, sizeof shared->version, "%s", v);
    else if (key_is(key, "build")) snprintf(shared->game_build, sizeof shared->game_build, "%s", v);
    else if (key_is(key, "language")) snprintf(shared->language, sizeof shared->language, "%s", v);
    else if (key_is(key, "gpu")) snprintf(shared->gpu, sizeof shared->gpu, "%s", v);
    else if (key_is(key, "mods")) shared->mods = atoi(v);
    else if (key_is(key, "dialog")) shared->dialog_off = strcmp(v, "off") == 0;
    else if (key_is(key, "save")) snprintf(shared->save_path, sizeof shared->save_path, "%s", v);
}

EXPORT void moono_crash_exiting(uint32_t code)
{
    crash_exiting((int)code);
}

/* The hang record, for the player's per-frame check (NativeCrashes.Frame); NULL without the
 * watcher. */
EXPORT hang_slot_t *moono_crash_hang_slot(void)
{
    return shared && watched ? &shared->hang : NULL;
}

/* The breadcrumbs (crash_crumbs), for the player's Breadcrumbs; NULL without the watcher. */
EXPORT crash_crumbs *moono_crash_crumbs(void)
{
    return shared && watched ? &shared->crumbs : NULL;
}

/* ---- the test hook (--test-native-crash) ---------------------------------------------------- */

/* Release builds leave it out (MOONO_NO_TEST_HOOKS: scripts/release.sh, docs/DEVELOPMENT.md
 * "Test hooks"); the player's test hooks find no moono_crash_test then. */
#ifndef MOONO_NO_TEST_HOOKS

static volatile int *volatile nowhere;

__attribute__((noinline)) static int recurse(volatile int depth)
{
    volatile char frame[1024];
    frame[0] = (char)depth;
    if (depth < 0) return 0;   /* never: a way out, so clang sees a recursion, not a loop forever */
    return recurse(depth + 1) + frame[0];
}

static void *faulting_thread(void *what)
{
    if (what)
    {
        static char alternate[64 * 1024];
        stack_t s = { alternate, sizeof alternate, 0 };
        sigaltstack(&s, NULL);
        recurse(0);
    }
    else *nowhere = 1;
    return NULL;
}

static void tick(CFRunLoopTimerRef timer, void *unused)
{
    (void)timer;
    (void)unused;
}

/* The main run loop's passes for `ms` (the test's "window" taking its events), or until the
 * watcher ends a hang episode (`until_episode`). A run loop with nothing in its mode returns at
 * once without a pass, so a timer stands in for the window's event source. */
static void pump(int ms, int until_episode)
{
    static CFRunLoopTimerRef timer;
    if (!timer)
    {
        timer = CFRunLoopTimerCreate(NULL, CFAbsoluteTimeGetCurrent() + 0.02, 0.02, 0, 0, tick, NULL);
        if (timer) CFRunLoopAddTimer(CFRunLoopGetMain(), timer, kCFRunLoopCommonModes);
    }
    int32_t episodes = shared->hang.episodes;
    uint64_t until = monotonic_ms() + (uint64_t)ms;
    while (monotonic_ms() < until && !(until_episode && shared->hang.episodes != episodes))
        CFRunLoopRunInMode(kCFRunLoopDefaultMode, 0.05, false);
}

/* `hang`: as macOS's Force Quit ends a game that does not answer, once the watcher has seen the
 * hang and written its dump (30 s at most). */
static void *hang_ender(void *unused)
{
    (void)unused;
    for (int i = 0; i < 300 && shared->hang.state != HANG_HUNG; i++) usleep(100000);
    kill(getpid(), SIGKILL);
    return NULL;
}

/* Faults on purpose, in native code: as on Linux (`access-violation`, `recursion`, `thread`,
 * `stack-overflow`, `abort`, `heap`: a double free libmalloc finds, `exit`, `kill9`), and
 * `fastfail` (a trap instruction, as __builtin_trap and Swift's checks end a process); `hang`
 * a main run loop that stops taking its events until Force Quit's SIGKILL, `hang-recover` one
 * that stops for 9 s and goes on (returning once the watcher ends the episode, 25 s at most),
 * `hang-later` that, then taking its events for 12 s (past HANG_LATE_MS) before a SIGKILL.
 * Returns 0 for an unknown name (or a hang case without the watcher). */
EXPORT int moono_crash_test(const uint16_t *what)
{
    if (key_is(what, "access-violation")) *nowhere = 1;
    else if (key_is(what, "thread") || key_is(what, "stack-overflow"))
    {
        pthread_t thread;
        pthread_attr_t attributes;
        pthread_attr_init(&attributes);
        pthread_attr_setstacksize(&attributes, 256 * 1024);
        if (pthread_create(&thread, &attributes, faulting_thread, (void *)(uintptr_t)(what[0] == 's')) == 0) pthread_join(thread, NULL);
        pthread_attr_destroy(&attributes);
    }
    else if (key_is(what, "recursion")) recurse(0);
    else if (key_is(what, "abort")) abort();
    else if (key_is(what, "fastfail")) __builtin_trap();
    else if (key_is(what, "heap"))
    {
        void *volatile block = malloc(64);
        free(block);
        free(block);
    }
    else if (key_is(what, "exit")) _exit(3);
    else if (key_is(what, "kill9")) kill(getpid(), SIGKILL);
    else if (key_is(what, "hang") || key_is(what, "hang-recover") || key_is(what, "hang-later"))
    {
        if (!shared || !watched) return 0;
        pump(1000, 0);
        if (what[4] == 0)
        {
            pthread_t ender;
            if (pthread_create(&ender, NULL, hang_ender, NULL) == 0) pthread_detach(ender);
            for (;;) pause();
        }
        sleep(9);
        pump(25000, 1);
        if (what[5] == 'l')
        {
            pump(12000, 0);
            kill(getpid(), SIGKILL);
        }
    }
    else return 0;
    return 1;
}

#endif

/* ---- the watcher ---------------------------------------------------------------------------- */

static crash_runtime_text runtime = { .eol = "\n" };
static int stderr_out = -1;
static volatile int reader_done;
static volatile pid_t watched_game;
static pthread_mutex_t dump_lock = PTHREAD_MUTEX_INITIALIZER;
static char log_folder[PATH_MOST];

/* libmalloc's lines before its abort() ("NAME(PID,0x...) malloc: *** error for object ..."),
 * assert's, and the stack protector's. */
static const char *const libc_lines[] = { "~ malloc: ", "Assertion failed: ", "*** ", NULL };

static void *pass_on(void *pipe_fd)
{
    int fd = (int)(intptr_t)pipe_fd;
    static char chunk[4096], line[1024];
    size_t line_length = 0;
    for (int open = 1; open;)
    {
        ssize_t got = read(fd, chunk, sizeof chunk);
        if (got < 0 && errno == EINTR) continue;
        if (got <= 0)
        {
            if (!line_length) break;
            chunk[0] = '\n';
            got = 1;
            open = 0;
        }
        else if (stderr_out >= 0)
        {
            for (ssize_t done = 0; done < got;)
            {
                ssize_t w = write(stderr_out, chunk + done, (size_t)(got - done));
                if (w <= 0) { if (w < 0 && errno == EINTR) continue; stderr_out = -1; break; }
                done += w;
            }
        }
        for (ssize_t i = 0; i < got; i++)
        {
            char c = chunk[i];
            if (c != '\n' && line_length + 1 < sizeof line) { if (c != '\r') line[line_length++] = c; continue; }
            line[line_length] = 0;
            crash_runtime_line(&runtime, line, libc_lines);
            line_length = 0;
        }
    }
    __sync_synchronize();
    reader_done = 1;
    return NULL;
}

static void forward(int sig)
{
    if (watched_game > 0) kill(watched_game, sig);
}

/* The watcher's command line, as `ps` shows it: OniMoono --crash-watch, not the game's (scripts
 * find the game by its run home). */
static void set_title(int argc, char **argv)
{
    char *start = argv[0], *end = argv[argc - 1] + strlen(argv[argc - 1]);
    const char title[] = "OniMoono\0--crash-watch";
    if ((size_t)(end - start) >= sizeof title)
    {
        memset(start, 0, (size_t)(end - start));
        memcpy(start, title, sizeof title);
    }
}

/* ---- dumps ---------------------------------------------------------------------------------- */

/* PREFIX-YYYYMMDD-hhmmss.dmp (crash-, hang-), and a crash dump's crash report (createdump names it
 * DUMP.crashreport.json): the stem's length when `name` is one with `prefix`, else 0. */
static int dump_stem(const char *name, const char *prefix)
{
    size_t p = strlen(prefix);
    if (strncmp(name, prefix, p) != 0) return 0;
    static const char shape[] = "-########-######";
    for (int i = 0; shape[i]; i++)
        if (shape[i] == '#' ? name[p + i] < '0' || name[p + i] > '9' : name[p + i] != shape[i]) return 0;
    size_t n = p + 16;
    return strcmp(name + n, ".dmp") == 0 || (prefix[0] == 'c' && strcmp(name + n, ".dmp.crashreport.json") == 0) ? (int)n : 0;
}

/* The hang dumps this watcher wrote (this session's), oldest first. */
static char session_hangs[HANG_DUMPS_MOST][PATH_MOST];
static uint64_t session_hang_sizes[HANG_DUMPS_MOST];
static int session_hang_count;

static int session_hang(const char *name)
{
    for (int i = 0; i < session_hang_count; i++)
        if (strcmp(file_part(session_hangs[i]), name) == 0) return 1;
    return 0;
}

/* The two newest dumps with `prefix` in the log's folder kept (by their names, which are their
 * times), with their crash reports, and every one of this session's hang dumps; the others'
 * files deleted. Plain files only. */
static void prune_dumps(const char *prefix)
{
    char newest[2][48] = { "", "" };
    DIR *dir = opendir(log_folder);
    if (!dir) return;
    for (struct dirent *e; (e = readdir(dir)) != NULL;)
    {
        int n = dump_stem(e->d_name, prefix);
        if (!n) continue;
        char stem[48];
        snprintf(stem, sizeof stem, "%.*s", n, e->d_name);
        if (strcmp(stem, newest[0]) == 0 || strcmp(stem, newest[1]) == 0) continue;
        if (strcmp(stem, newest[0]) > 0) { strcpy(newest[1], newest[0]); strcpy(newest[0], stem); }
        else if (strcmp(stem, newest[1]) > 0) strcpy(newest[1], stem);
    }
    rewinddir(dir);
    char path[PATH_MOST + 64];
    for (struct dirent *e; (e = readdir(dir)) != NULL;)
    {
        int n = dump_stem(e->d_name, prefix);
        if (!n || (newest[0][0] && strncmp(e->d_name, newest[0], (size_t)n) == 0) || (newest[1][0] && strncmp(e->d_name, newest[1], (size_t)n) == 0)
            || session_hang(e->d_name)) continue;
        snprintf(path, sizeof path, "%s/%s", log_folder, e->d_name);
        struct stat s;
        if (lstat(path, &s) == 0 && S_ISREG(s.st_mode)) unlink(path);
    }
    closedir(dir);
}

/* `prefix`-YYYYMMDD-hhmmss.dmp in the log's folder, a later second when one is there. */
static void dump_name(const char *prefix, char *out, size_t most)
{
    time_t now = time(NULL);
    for (int tries = 0; tries < 30; tries++, now++)
    {
        struct tm local;
        localtime_r(&now, &local);
        char stem[64];
        strftime(stem, sizeof stem, "-%Y%m%d-%H%M%S", &local);
        snprintf(out, most, "%s/%s%s.dmp", log_folder, prefix, stem);
        struct stat s;
        if (stat(out, &s) != 0) return;
    }
}

/* createdump on the game: `kind` 0 the crash report alone, 1 normal, 2 with the heap; with its
 * crash report (`report`), naming the crashed thread and signal when given. Its size (0: none)
 * and how long the game was stopped for it. */
static int createdump_denied;   /* once: the rest of the session's dumps are the game's own */
static int createdump_checked;  /* createdump_may_read asked */

static uint64_t run_createdump(const char *path, int kind, int report, uint32_t thread, int sig, double *took_ms, char *why, size_t why_most)
{
    if (!shared->createdump[0] || trusted.on) { snprintf(why, why_most, trusted.on ? "createdump is not used in the sandbox" : "no createdump beside the runtime"); return 0; }
    char pid[16], tid[16], signal_text[16];
    snprintf(pid, sizeof pid, "%d", (int)watched_game);
    snprintf(tid, sizeof tid, "%u", thread);
    snprintf(signal_text, sizeof signal_text, "%d", sig);
    char *args[16];
    int n = 0;
    args[n++] = shared->createdump;
    args[n++] = pid;
    args[n++] = (char *)"-f";
    args[n++] = (char *)path;
    args[n++] = kind == 2 ? (char *)"--withheap" : (char *)"--normal";
    if (kind == 0) args[n++] = (char *)"--crashreportonly";
    else if (report) args[n++] = (char *)"--crashreport";
    if (thread) { args[n++] = (char *)"--crashthread"; args[n++] = tid; }
    if (debugging) args[n++] = (char *)"--diag";
    if (sig) { args[n++] = (char *)"--signal"; args[n++] = signal_text; }
    args[n] = NULL;
    posix_spawn_file_actions_t actions;
    posix_spawn_file_actions_init(&actions);
    char log[PATH_MOST + 16];
    snprintf(log, sizeof log, "%s.createdump.txt", path);
    posix_spawn_file_actions_addopen(&actions, 1, log, O_WRONLY | O_CREAT | O_TRUNC, 0644);
    posix_spawn_file_actions_adddup2(&actions, 1, 2);
    uint64_t start = monotonic_ms();
    pid_t child;
    if (debugging)
    {
        char text[600];
        snprintf(text, sizeof text, "createdump %s %s %s %s%s%s", pid, path, args[4], args[5] ? args[5] : "", thread ? " thread " : "", thread ? tid : "");
        debug_text(text);
    }
    int rc = posix_spawn(&child, shared->createdump, &actions, NULL, args, environ);
    posix_spawn_file_actions_destroy(&actions);
    if (rc != 0) { snprintf(why, why_most, "createdump did not start (%s)", strerror(rc)); unlink(log); return 0; }
    /* Ended after 2 min (10 with the heap): the game waits for it, and a createdump stuck on
     * the system's permission to read it would keep the game from ending. */
    int status = 0, ended = 0, started = 0;
    uint64_t most = kind == 2 ? 600000 : 120000;
    for (;;)
    {
        pid_t got = waitpid(child, &status, WNOHANG);
        if (got == child || (got < 0 && errno != EINTR)) break;
        /* createdump says "Gathering state" once it may read the game (task_for_pid); waiting on
         * the system's permission for that (a prompt nobody answers) it says nothing. */
        uint64_t now = monotonic_ms();
        if (!started && now - start > 1000)
        {
            FILE *f = fopen(log, "r");
            for (char line[400]; f && !started && fgets(line, sizeof line, f);) started = strstr(line, "Gathering state") != NULL;
            if (f) fclose(f);
        }
        if (!ended && ((!started && now - start > 10000) || now - start > most)) { kill(child, SIGKILL); ended = started ? 1 : 2; }
        usleep(20000);
    }
    *took_ms = (double)(monotonic_ms() - start);
    if (debugging)
    {
        char text[600];
        snprintf(text, sizeof text, "createdump ended (status 0x%x) after %.0f ms; its output:", status, *took_ms);
        debug_text(text);
        FILE *f = fopen(log, "r");
        for (char line[400]; f && fgets(line, sizeof line, f);) { line[strcspn(line, "\r\n")] = 0; debug_text(line); }
        if (f) fclose(f);
    }
    if (ended)
    {
        if (ended == 2) { snprintf(why, why_most, "createdump could not read the game: macOS did not let it (Developer Tools access)"); createdump_denied = 1; }
        else snprintf(why, why_most, "createdump did not finish in %u s", (unsigned)(most / 1000));
        unlink(log);
        unlink(path);
        return 0;
    }
    struct stat s;
    uint64_t size = kind && stat(path, &s) == 0 && S_ISREG(s.st_mode) ? (uint64_t)s.st_size : 0;
    if ((kind && !size) || !WIFEXITED(status) || WEXITSTATUS(status) != 0)
    {
        /* Its first error line, for the record. */
        char text[512] = "";
        FILE *f = fopen(log, "r");
        if (f) { if (!fgets(text, sizeof text, f)) text[0] = 0; fclose(f); }
        text[strcspn(text, "\r\n")] = 0;
        snprintf(why, why_most, "createdump failed%s%s", text[0] ? ": " : "", text);
        if (!kind || !size) { unlink(log); return 0; }
    }
    unlink(log);
    return size;
}

/* Whether macOS lets createdump read the game without asking anyone. createdump takes the game's
 * task port (task_for_pid), which macOS gives a process of the same user through the
 * system.privilege.taskport rights (taskgated). Unless they are granted outright (DevToolsSecurity
 * on and the user in _developer, or a password typed in the last 10 hours), macOS shows "Developer
 * Tools Access is trying to take control of another process" and asks for a password: on a
 * player's Mac, in the middle of play, for a dump nobody asked for. So the rights are evaluated
 * here first, with no interaction allowed, which shows nothing; createdump runs only when they are
 * granted, else the game writes its own core. Measured on a real Mac (M13, macOS 27.2.1):
 * DevToolsSecurity off, the user in _developer, createdump raised that prompt. Asked only when
 * ONI_MOONO_CRASH_CREATEDUMP=1 asks for createdump at all (take_dump). 1: may read. */
static int createdump_may_read(char *why, size_t why_most)
{
    AuthorizationRef authorization = NULL;
    OSStatus status = AuthorizationCreate(NULL, kAuthorizationEmptyEnvironment, kAuthorizationFlagDefaults, &authorization);
    if (status == errAuthorizationSuccess)
    {
        AuthorizationItem items[2] = {
            { "system.privilege.taskport", 0, NULL, 0 },
            { "system.privilege.taskport.debug", 0, NULL, 0 },
        };
        AuthorizationRights rights = { 2, items };
        status = AuthorizationCopyRights(authorization, &rights, kAuthorizationEmptyEnvironment, kAuthorizationFlagExtendRights, NULL);
        AuthorizationFree(authorization, kAuthorizationFlagDefaults);
    }
    if (debugging)
    {
        char text[160];
        snprintf(text, sizeof text, "createdump's access to the game (system.privilege.taskport, no interaction): %d", (int)status);
        debug_text(text);
    }
    if (status == errAuthorizationSuccess) return 1;
    if (status == errAuthorizationInteractionNotAllowed)
        snprintf(why, why_most, "macOS would ask for a password to let createdump read the game (Developer Tools access)");
    else snprintf(why, why_most, "macOS does not let createdump read the game (Developer Tools access, %d)", (int)status);
    return 0;
}

/* A dump of the game at `path`: createdump's (with a crash report when `report`), else, when
 * macOS does not let createdump read the game or it fails, the game's own core
 * (crash_core_mac.c), ordered through the page and written by its formatter thread. `kind` 0 is
 * the crash report alone, which only createdump writes. Its size, 0 for none (`why` says why). */
static uint64_t take_dump(const char *path, int kind, int report, int crash, uint32_t thread, int sig, double *took_ms, char *why, size_t why_most)
{
    uint64_t size = 0;
    *took_ms = 0;
    why[0] = 0;
    /* createdump only when asked for (ONI_MOONO_CRASH_CREATEDUMP=1) and granted the game without
     * a prompt; decided once a session, before the first dump (dump_lock held). On the rented Mac
     * (M13) it never finished, with DevToolsSecurity off or on and the user in _developer: it
     * waited before reading the game until the watcher ended it after 10 s, while the game's own
     * core took 0.1 to 0.4 s; on the runners it waits the same way. */
    static char denied_why[160];
    if (!createdump_checked)
    {
        createdump_checked = 1;
        const char *wanted = getenv("ONI_MOONO_CRASH_CREATEDUMP");
        if (trusted.on)
        {
            /* Its path is the game's to write (find_createdump runs in the game). */
            createdump_denied = 1;
            snprintf(denied_why, sizeof denied_why, "createdump is not used in the sandbox");
        }
        else if (!wanted || strcmp(wanted, "1") != 0)
        {
            createdump_denied = 1;
            snprintf(denied_why, sizeof denied_why, "createdump is not used on macOS (ONI_MOONO_CRASH_CREATEDUMP=1 asks for it)");
            debug_text(denied_why);
        }
        else if (shared->createdump[0] && !createdump_may_read(denied_why, sizeof denied_why)) createdump_denied = 1;
    }
    if (!createdump_denied) size = run_createdump(path, kind, report, thread, sig, took_ms, why, why_most);
    else snprintf(why, why_most, "%s", denied_why[0] ? denied_why : "macOS does not let createdump read the game");
    if (size || !kind || order_write < 0) return size;
    char first[200];
    snprintf(first, sizeof first, "%s", why);
    snprintf(shared->self_path, sizeof shared->self_path, "%s", path);
    shared->self_heap = kind == 2;
    shared->self_crash = crash;
    shared->self_size = 0;
    __sync_synchronize();
    shared->self_state = 1;
    char v = 1;
    uint64_t start = monotonic_ms(), most = kind == 2 ? 600000 : 60000;
    debug_text("the game's own core ordered");
    if (write(order_write, &v, 1) != 1) { snprintf(why, why_most, "%s; the game could not be asked for its own core", first); return 0; }
    while (shared->self_state == 1 && monotonic_ms() - start < most && (watched_game <= 0 || kill(watched_game, 0) == 0)) usleep(10000);
    *took_ms = (double)(monotonic_ms() - start);
    if (shared->self_state == 2 && shared->self_size)
    {
        debug_text("the game's own core written");
        why[0] = 0;
        return shared->self_size;
    }
    unlink(path);
    snprintf(why, why_most, "%s%sthe game's own core was not written", first, first[0] ? "; " : "");
    return 0;
}

/* The crash's dump, asked for by the game's handler (ask_dump): written while it waits. */
static char crash_dump[PATH_MOST + 64], crash_report_file[PATH_MOST + 96];
static uint64_t crash_dump_size;
static char crash_dump_why[200];

typedef struct { int ask, answer; } dump_pipes;

/* The log's folder, once the game has given the log's path: the dumps go beside the log. */
static int have_log_folder(void)
{
    if (log_folder[0]) return 1;
    if (!shared->installed) return 0;
    char folder[PATH_MOST];
    snprintf(folder, sizeof folder, "%s", log_path_of());
    char *slash = strrchr(folder, '/');
    if (!slash) return 0;
    *slash = 0;
    memcpy(log_folder, folder, sizeof folder);
    return 1;
}

static void *serve_dumps(void *pipes_p)
{
    dump_pipes *pipes = (dump_pipes *)pipes_p;
    pthread_set_qos_class_self_np(QOS_CLASS_UTILITY, 0);
    char v;
    while (read(pipes->ask, &v, 1) == 1)
    {
        debug_text("a dump asked for");
        pthread_mutex_lock(&dump_lock);
        char path[PATH_MOST + 64];
        if (!have_log_folder()) { shared->dump_state = 3; pthread_mutex_unlock(&dump_lock); continue; }
        dump_name("crash", path, sizeof path);
        double took = 0;
        crash_dump_why[0] = 0;
        int kind = shared->dumps;
        uint64_t size = take_dump(path, kind, 1, 1, shared->seen_tid, (int)(unsigned char)v, &took, crash_dump_why, sizeof crash_dump_why);
        char report[PATH_MOST + 96];
        snprintf(report, sizeof report, "%s.crashreport.json", path);
        struct stat s;
        if (stat(report, &s) == 0) snprintf(crash_report_file, sizeof crash_report_file, "%s", report);
        if (size) { snprintf(crash_dump, sizeof crash_dump, "%s", path); crash_dump_size = size; }
        else if (kind) unlink(path);
        if (size || crash_report_file[0]) prune_dumps("crash");
        shared->dump_state = size ? 2 : 3;
        pthread_mutex_unlock(&dump_lock);
        v = 1;
        if (write(pipes->answer, &v, 1) < 0) { }
    }
    return NULL;
}

/* ---- hangs ---------------------------------------------------------------------------------- */

static struct
{
    int active, quiet, dumps;
    int decided;                     /* the episode's dump is written or refused (HANG_HUNG) */
    int in_load;                     /* a colony load was under way at one of its hung ticks */
    uint64_t first, last, ended;     /* ms: the episode's first and last hung ticks, its end */
    struct tm started;               /* local time, HANG_RULE_MS before the first hung tick */
    int32_t frame;
    uint64_t dump_at;                /* 0: none */
    const char *no_dump;
    char why[200];
    char path[PATH_MOST + 64];
    uint64_t size;
    double paused;
    char crumb[512];                 /* the main thread's breadcrumb at the last hung tick, or "" */
} hang;

static volatile int game_over;

/* The main thread's breadcrumb as the watcher last looked (crumb_look, 4 times a second). */
static crash_crumb_sample crumb_seen;

static void crumb_look(void)
{
    crash_crumb_take(&crumb_seen, &shared->crumbs, shared->hang.frame, monotonic_ms());
}

/* "the main thread was in Type.Message for at least N ms (phase)" into `to`, or ""; "... when
 * the game crashed (phase)" when `crashed`: the time would count on while the crashed process is
 * held, and read as a stall. */
static void crumb_text(char *to, uint32_t most, int crashed)
{
    crumb_look();
    crash_out c = { to, 0, most };
    to[0] = 0;
    crash_put_main_crumb(&c, &shared->crumbs, &crumb_seen, crashed ? CRASH_CRUMB_CRASHED : monotonic_ms());
}

/* The breadcrumbs at the end, as on Windows (crash.c's crumb_record). */
static void crumb_record(crash_out *o, int in_hang, int crashed)
{
    static char line[1024];
    crash_out c = { line, 0, sizeof line };
    char main[512];
    main[0] = 0;
    if (!in_hang) crumb_text(main, sizeof main, crashed);
    if (main[0]) crash_put(&c, main);
    if (shared->crumbs.device > 0)
    {
        if (main[0]) crash_put(&c, "; ");
        crash_put_device_crumb(&c, &shared->crumbs);
    }
    if (!c.length) return;
    crash_put(o, "[engine] native crash: breadcrumbs: ");
    crash_put(o, line);
    crash_put(o, "\n");
}

static int game_debugged(void)
{
    struct kinfo_proc info;
    size_t size = sizeof info;
    int mib[4] = { CTL_KERN, KERN_PROC, KERN_PROC_PID, (int)watched_game };
    memset(&info, 0, sizeof info);
    return sysctl(mib, 4, &info, &size, NULL, 0) == 0 && size == sizeof info && (info.kp_proc.p_flag & P_TRACED);
}

/* The game's main run loop has passed before, and not for HANG_RULE_MS: macOS calls it not
 * responding (its windows show the spinning wait cursor). Not while it exits, after a fault, or
 * under a debugger. */
static int game_hung(uint64_t now)
{
    if (!shared->installed || shared->clean || shared->seen != SEEN_NONE) return 0;
    uint64_t pumped = shared->pumped_ms;
    return pumped && now > pumped && now - pumped >= HANG_RULE_MS && !game_debugged();
}

static void put_two(crash_out *o, unsigned v)
{
    char s[3] = { (char)('0' + v / 10 % 10), (char)('0' + v % 10), 0 };
    crash_put(o, s);
}

static void put_hang_where(crash_out *o)
{
    crash_put(o, " (main thread ");
    crash_put_dec(o, shared->main_tid);
    if (hang.frame >= 0) { crash_put(o, ", after frame "); crash_put_dec(o, (uint64_t)hang.frame); }
    else crash_put(o, ", before the first frame");
    crash_put(o, hang.in_load ? ") during a colony load" : ")");
}

static void put_hang_dump(crash_out *o, int with_path)
{
    if (hang.dump_at)
    {
        crash_put(o, "; a dump was written ");
        crash_put_dec(o, (hang.dump_at - (hang.first - HANG_RULE_MS)) / 1000);
        crash_put(o, " s in");
        if (with_path) { crash_put(o, ": "); put_path(o, hang.path); }
        crash_put(o, " (");
        crash_put_dec(o, (hang.size + 1023) / 1024);
        crash_put(o, " KB; the game paused ");
        crash_put_dec(o, (uint64_t)(hang.paused + 0.5));
        crash_put(o, " ms for it)");
    }
    else if (hang.no_dump)
    {
        crash_put(o, "; no dump (");
        crash_put(o, hang.no_dump);
        crash_put(o, ")");
    }
}

/* Once a second: a new episode's dump (during a colony load, once the load stops moving:
 * crash_load_waits, as on Windows), or its end (the line for the game to log). */
static void hang_tick(void)
{
    uint64_t now = monotonic_ms();
    if (game_hung(now))
    {
        hang.quiet = 0;
        hang.last = now;
        crumb_text(hang.crumb, sizeof hang.crumb, 0);
        if (!hang.active)
        {
            hang.active = 1;
            hang.decided = 0;
            hang.in_load = 0;
            hang.first = now;
            hang.frame = shared->hang.frame;
            hang.dump_at = 0;
            hang.path[0] = 0;
            hang.size = 0;
            hang.paused = 0;
            hang.no_dump = NULL;
            time_t t = time(NULL) - HANG_RULE_MS / 1000;
            localtime_r(&t, &hang.started);
        }
        if (hang.decided) return;
        if (shared->crumbs.load) hang.in_load = 1;
        if (crash_load_waits(&shared->crumbs, &crumb_seen, now - (hang.first - HANG_RULE_MS), now)) return;
        hang.decided = 1;
        if (!shared->dumps || shared->user_dumps) hang.no_dump = "--crash-dumps off";
        else if (hang.dumps >= HANG_DUMPS_WRITTEN) hang.no_dump = "one already this session";
        else
        {
            /* Normal even with --crash-dumps full: one with the heap is GBs in a colony, the game
             * stopped all the while. */
            hang.dumps++;
            pthread_mutex_lock(&dump_lock);
            if (crash_dump[0] || shared->dump_state) hang.no_dump = "the crash's dump came first";
            else if (!have_log_folder()) hang.no_dump = "the log is not open yet";
            else
            {
                dump_name("hang", hang.path, sizeof hang.path);
                hang.size = take_dump(hang.path, 1, 0, 0, shared->main_tid, 0, &hang.paused, hang.why, sizeof hang.why);
                if (hang.size)
                {
                    hang.dump_at = monotonic_ms();
                    if (session_hang_count < HANG_DUMPS_MOST)
                    {
                        snprintf(session_hangs[session_hang_count], PATH_MOST, "%s", hang.path);
                        session_hang_sizes[session_hang_count++] = hang.size;
                    }
                    prune_dumps("hang");
                }
                else
                {
                    unlink(hang.path);
                    hang.path[0] = 0;
                    hang.no_dump = hang.why[0] ? hang.why : "it could not be written";
                }
            }
            pthread_mutex_unlock(&dump_lock);
        }
        __sync_synchronize();
        shared->hang.state = HANG_HUNG;
    }
    else if (hang.active && ++hang.quiet >= 2)
    {
        hang.active = 0;
        hang.ended = now;
        if (!hang.decided) hang.no_dump = "the load went on";
        crash_out o = { shared->hang.line, 0, sizeof shared->hang.line };
        crash_put(&o, "hang: the game did not take macOS's events for ");
        crash_put_dec(&o, (hang.last + 500 - hang.first + HANG_RULE_MS) / 1000);
        crash_put(&o, " s (from ");
        put_two(&o, (unsigned)hang.started.tm_hour); crash_put(&o, ":"); put_two(&o, (unsigned)hang.started.tm_min); crash_put(&o, ":"); put_two(&o, (unsigned)hang.started.tm_sec);
        if (hang.frame >= 0) { crash_put(&o, ", after frame "); crash_put_dec(&o, (uint64_t)hang.frame); }
        else crash_put(&o, ", before the first frame");
        crash_put(&o, hang.in_load ? ") during a colony load" : ")");
        if (hang.crumb[0]) { crash_put(&o, "; "); crash_put(&o, hang.crumb); }
        put_hang_dump(&o, 1);
        __sync_synchronize();
        shared->hang.state = HANG_RECOVERED;
        __sync_fetch_and_add(&shared->hang.episodes, 1);
    }
}

static void *hang_watch(void *unused)
{
    (void)unused;
    /* Utility, not background: background QoS throttles the disk the hang dumps go to. */
    pthread_set_qos_class_self_np(QOS_CLASS_UTILITY, 0);
    /* The breadcrumbs looked at 4 times a second (crumb_look), the rest once a second. */
    for (int tick = 0; !game_over; tick++)
    {
        usleep(250000);
        if (game_over) break;
        crumb_look();
        if (tick % 4 == 3) hang_tick();
    }
    return NULL;
}

/* The end came during a hang episode or just after one: its line (before the end's), and its
 * dump as the crash's when the crash has none. 1 when there was such an episode with a dump. */
static int hang_record(crash_out *o, uint64_t end)
{
    if (!hang.active && (!hang.ended || end - hang.ended > HANG_LATE_MS)) return 0;
    uint64_t from = hang.first - HANG_RULE_MS;
    crash_put(o, "[engine] native crash: the game ");
    if (hang.active)
    {
        crash_put(o, "stopped taking macOS's events ");
        crash_put_dec(o, (end - from) / 1000);
        crash_put(o, " s before the end");
    }
    else
    {
        crash_put(o, "did not take macOS's events for ");
        crash_put_dec(o, (hang.last + 500 - hang.first + HANG_RULE_MS) / 1000);
        crash_put(o, " s, until ");
        crash_put_dec(o, (end - hang.ended) / 1000);
        crash_put(o, " s before the end");
    }
    put_hang_where(o);
    if (hang.active && !hang.decided) crash_put(o, "; no dump yet (the load was still going)");
    else put_hang_dump(o, 0);
    crash_put(o, "\n");
    if (hang.crumb[0])
    {
        crash_put(o, "[engine] native crash: hang: ");
        crash_put(o, hang.crumb);
        crash_put(o, "\n");
    }
    if (!hang.dump_at) return 0;
    if (!crash_dump[0])
    {
        snprintf(crash_dump, sizeof crash_dump, "%s", hang.path);
        crash_dump_size = hang.size;
    }
    else
    {
        crash_put(o, "[engine] native crash: hang dump: ");
        put_path(o, hang.path);
        crash_put(o, " (");
        crash_put_dec(o, (hang.size + 1023) / 1024);
        crash_put(o, " KB)\n");
    }
    return 1;
}

/* ---- what the watcher takes from the record -------------------------------------------------- */

/* A string of the record as the watcher uses it: cut to its field (the game may leave out the
 * NUL) and without control characters. */
static void take_field(char *to, size_t to_most, const char *from, size_t from_most)
{
    size_t n = strnlen(from, from_most);
    crash_out o = { to, 0, (uint32_t)to_most };
    to[0] = 0;
    crash_put_line(&o, from, n);
}

/* The fault lines: at most TEXT_MOST bytes whatever text_length says, up to the first NUL. In
 * the sandbox each line is one of the watcher's own kind ("[engine] native crash"), with no
 * control character in it (crash_put_line), so the game's text can't start a line of another
 * kind in the log. */
static const char *take_text(void)
{
    static const char mark[] = "[engine] native crash";
    static char raw[TEXT_MOST + 1], taken[TEXT_MOST + TEXT_MOST / 2];
    memcpy(raw, shared->text, TEXT_MOST);
    size_t n = strnlen(raw, TEXT_MOST);
    uint32_t said = shared->text_length;
    if (trusted.on && said < n) n = said;
    raw[n] = 0;
    if (!trusted.on) return raw;
    crash_out o = { taken, 0, (uint32_t)sizeof taken };
    taken[0] = 0;
    for (size_t at = 0; at < n;)
    {
        const char *end = memchr(raw + at, '\n', n - at);
        size_t length = end ? (size_t)(end - (raw + at)) : n - at;
        if (length)
        {
            if (length < sizeof mark - 1 || memcmp(raw + at, mark, sizeof mark - 1)) crash_put(&o, "[engine] native crash: ");
            crash_put_line(&o, raw + at, length);
            crash_put(&o, "\n");
        }
        at += length + 1;
    }
    return taken;
}

/* The save the crash zip may take, into `out` (empty: none). In the sandbox the record's path is
 * the game's to write: only a .sav file under the launcher's save folder, where it really is
 * (realpath, no link at the file), is taken. */
static void take_save(char *out, size_t most)
{
    char asked[PATH_MOST];
    take_field(asked, sizeof asked, shared->save_path, sizeof shared->save_path);
    out[0] = 0;
    if (!asked[0]) return;
    if (!trusted.on) { snprintf(out, most, "%s", asked); return; }
    size_t n = strlen(asked);
    if (asked[0] != '/' || n < 5 || strcasecmp(asked + n - 4, ".sav") != 0) return;
    char file[PATH_MAX], folder[PATH_MAX];
    struct stat s;
    if (!realpath(asked, file) || !realpath(trusted.save_folder, folder)) return;
    if (lstat(file, &s) != 0 || !S_ISREG(s.st_mode) || s.st_nlink != 1) return;
    size_t f = strlen(folder);
    if (strncmp(file, folder, f) != 0 || file[f] != '/') return;
    snprintf(out, most, "%s", file);
}

/* ---- the record ------------------------------------------------------------------------------ */

static void error_line(int sig, int used_fault, char *out, size_t most)
{
    crash_out o = { out, 0, (uint32_t)most };
    out[0] = 0;
    if (used_fault)
    {
        put_signal(&o, shared->seen_signal);
        const char *meaning = signal_meaning(shared->seen_signal);
        if (meaning) { crash_put(&o, " ("); crash_put(&o, meaning); crash_put(&o, ")"); }
        char field[sizeof shared->reason];
        take_field(field, sizeof field, shared->fault_module, sizeof shared->fault_module);
        if (field[0]) { crash_put(&o, " in "); crash_put(&o, field); }
        take_field(field, sizeof field, shared->reason, sizeof shared->reason);
        if (shared->seen_signal == SIGABRT && field[0]) { crash_put(&o, ": "); crash_put(&o, field); }
    }
    else if (crash_managed_error(&runtime, &o)) { }
    else if (sig)
    {
        put_signal(&o, sig);
        const char *meaning = signal_meaning(sig);
        if (meaning) { crash_put(&o, " ("); crash_put(&o, meaning); crash_put(&o, ")"); }
        /* libmalloc's reason, as the first kept line says it (without its "NAME(PID,0x...) ") */
        const char *kept = strstr(runtime.text, "runtime: ");
        if (sig == SIGABRT && kept && !crash_starts_with(kept + 9, "Fatal error.") && !crash_starts_with(kept + 9, "Process terminated.")
            && !crash_starts_with(kept + 9, "Stack overflow."))
        {
            kept += 9;
            const char *end = strchr(kept, '\n'), *malloc_at = strstr(kept, " malloc: ");
            if (malloc_at && (!end || malloc_at < end)) kept = malloc_at + 1;
            crash_put(&o, ": ");
            crash_put_n(&o, kept, end ? (size_t)(end - kept) : strlen(kept));
        }
    }
}

/* The crash window: -1 none (ONI_MOONO_CRASH_DIALOG=off, --crash-dialog off, a run with
 * --run-home, a test run's ONI_HOST_NO_DIALOG=1, an end from outside: SIGTERM, SIGINT, SIGHUP,
 * SIGQUIT, a SIGKILL unless it came during a hang with a dump: Force Quit of a game that did not
 * answer), 1 shown and activated, 0 shown without taking the focus
 * (ONI_MOONO_CRASH_DIALOG=inactive). ONI_MOONO_CRASH_DIALOG wins over ONI_HOST_NO_DIALOG and the
 * option. */
static int dialog_wanted(int sig, int hang_dumped)
{
    if (sig == SIGTERM || sig == SIGINT || sig == SIGHUP || sig == SIGQUIT || sig == SIGPIPE || (sig == SIGKILL && !hang_dumped)) return -1;
    const char *value = getenv("ONI_MOONO_CRASH_DIALOG");
    if (value && strcmp(value, "off") == 0) return -1;
    if (value && strcmp(value, "inactive") == 0) return 0;
    if (value && strcmp(value, "on") == 0) return 1;
    const char *quiet = getenv("ONI_HOST_NO_DIALOG");
    if (quiet && strcmp(quiet, "1") == 0) return -1;
    return shared->dialog_off ? -1 : 1;
}

/* The environment without Steam's overlay, which would hook the crash window. */
static void drop_overlay(void)
{
    unsetenv("DYLD_INSERT_LIBRARIES");
    unsetenv("STEAM_DYLD_INSERT_LIBRARIES");
}

/* The report in an unlinked file for the window's process; -1 when there is none. `failure`: the
 * game's own report of one (moono_crash_failure), not a crash; else 0. */
static int report_file(int status, int sig, int used_fault, int failure, int activate)
{
    static cw_report r;
    memset(&r, 0, sizeof r);
    static char language[sizeof shared->language];
    take_field(language, sizeof language, shared->language, sizeof shared->language);
    const char *lang = language;
    if (!lang[0])
    {
        lang = getenv("LC_ALL");
        if (!lang || !lang[0]) lang = getenv("LC_MESSAGES");
        if (!lang || !lang[0]) lang = getenv("LANG");
        if (!lang) lang = "";
    }
    r.language = cw_language_of(lang);
    r.failure = failure;
    if (failure) take_field(r.error, sizeof r.error, shared->failure_text, sizeof shared->failure_text);
    else error_line(sig, used_fault, r.error, sizeof r.error);
    if (!r.error[0] && sig == SIGKILL) snprintf(r.error, sizeof r.error, "SIGKILL: Force Quit of a game that did not answer macOS");
    r.exit_code = (uint32_t)status;
    take_field(r.version, sizeof r.version, shared->version, sizeof shared->version);
    take_field(r.game_build, sizeof r.game_build, shared->game_build, sizeof shared->game_build);
    take_field(r.gpu, sizeof r.gpu, shared->gpu, sizeof shared->gpu);
    r.mods = shared->mods;
    int64_t now = (int64_t)time(NULL);
    r.play_seconds = now >= shared->started ? (uint64_t)(now - shared->started) : ~0ull;
    snprintf(r.log_path, sizeof r.log_path, "%s", log_path_of());
    snprintf(r.dump_path, sizeof r.dump_path, "%s", crash_dump);
    r.dump_size = crash_dump[0] ? crash_dump_size : 0;
    for (int i = 0; i < session_hang_count && i < CW_SESSION_DUMPS_MOST; i++)
    {
        snprintf(r.hang_dumps[i].path, sizeof r.hang_dumps[i].path, "%s", session_hangs[i]);
        struct stat s;
        r.hang_dumps[i].size = stat(session_hangs[i], &s) == 0 && S_ISREG(s.st_mode) ? (uint64_t)s.st_size : 0;
        r.hang_dump_count = i + 1;
    }
    take_save(r.save_path, sizeof r.save_path);
    time_t t = (time_t)now;
    struct tm local;
    localtime_r(&t, &local);
    r.year = local.tm_year + 1900; r.month = local.tm_mon + 1; r.day = local.tm_mday;
    r.hour = local.tm_hour; r.minute = local.tm_min; r.second = local.tm_sec;
    r.activate = activate;
    /* The window in a fresh image of this executable: the report in an unlinked file. */
    const char *tmp = getenv("TMPDIR");
    char name[PATH_MOST];
    snprintf(name, sizeof name, "%s/oni-moono-report-XXXXXX", tmp && tmp[0] ? tmp : "/tmp");
    int fd = mkstemp(name);
    if (fd < 0) return -1;
    unlink(name);
    if (write(fd, &r, sizeof r) != (ssize_t)sizeof r || lseek(fd, 0, SEEK_SET) != 0) { close(fd); return -1; }
    return fd;
}

static void show_dialog(const char *exe, int status, int sig, int used_fault, int failure, int activate)
{
    int fd = report_file(status, sig, used_fault, failure, activate);
    if (fd < 0) return;
    char number[16];
    snprintf(number, sizeof number, "%d", fd);
    drop_overlay();
    char *args[] = { (char *)exe, (char *)"--crash-window", number, NULL };
    execv(exe, args);
}

/* The window while the game runs on (moono_crash_failure), without the preloaded overlay. */
static int spawn_dialog(int failure)
{
    static char exe[PATH_MAX];
    uint32_t size = sizeof exe;
    if (_NSGetExecutablePath(exe, &size) != 0) return 0;
    int fd = report_file(0, 0, 0, failure, dialog_wanted(0, 0));
    if (fd < 0) return 0;
    char number[16];
    snprintf(number, sizeof number, "%d", fd);
    int started = crash_spawn_window(exe, number);
    close(fd);
    return started;
}

/* A failure the player saw itself (NativeCrashes.Failure). `kind`: crash_window.h's CW_FAIL_*;
 * `text`: why, in English. A refused write leaves the game running, so its window opens now, a
 * process of its own; the others end the process with its own exit code next, and the watcher then
 * shows it. 0 when no window will show: the player tells it otherwise. */
EXPORT int moono_crash_failure(int kind, const uint16_t *text)
{
    if (!shared || !shared->installed || !watched || !text || dialog_wanted(0, 0) < 0) return 0;
    from_utf16(text, shared->failure_text, sizeof shared->failure_text);
    __sync_synchronize();
    if (kind == CW_FAIL_WRITE) return spawn_dialog(kind);
    shared->failure = kind;
    return 1;
}

static void watch(pid_t game, int pipe_read, int err_out, int ask_read, int answer_write, const char *exe, int argc, char **argv)
{
    static char exe_copy[PATH_MAX];
    snprintf(exe_copy, sizeof exe_copy, "%s", exe);
    stderr_out = err_out;
    watched_game = game;
    struct sigaction ignore, pass;
    memset(&ignore, 0, sizeof ignore);
    memset(&pass, 0, sizeof pass);
    ignore.sa_handler = SIG_IGN;
    pass.sa_handler = forward;
    sigemptyset(&pass.sa_mask);
    sigaction(SIGINT, &ignore, NULL);
    sigaction(SIGQUIT, &ignore, NULL);
    sigaction(SIGPIPE, &ignore, NULL);
    sigaction(SIGTERM, &pass, NULL);
    sigaction(SIGHUP, &pass, NULL);
    set_title(argc, argv);
    pthread_t reader, dumps_thread, hangs_thread;
    int reading = pipe_read >= 0 && pthread_create(&reader, NULL, pass_on, (void *)(intptr_t)pipe_read) == 0;
    if (pipe_read >= 0 && !reading) close(pipe_read);
    static dump_pipes pipes;
    pipes.ask = ask_read;
    pipes.answer = answer_write;
    int serving = ask_read >= 0 && answer_write >= 0 && pthread_create(&dumps_thread, NULL, serve_dumps, &pipes) == 0;
    int hang_watching = pthread_create(&hangs_thread, NULL, hang_watch, NULL) == 0;

    int status = 0;
    while (waitpid(game, &status, 0) < 0 && errno == EINTR) { }
    uint64_t end = monotonic_ms();
    if (debugging) { char text[96]; snprintf(text, sizeof text, "the game ended: status 0x%x", status); debug_text(text); }
    game_over = 1;
    if (hang_watching) pthread_join(hangs_thread, NULL);
    (void)serving;
    watched_game = 0;
    int sig = WIFSIGNALED(status) ? WTERMSIG(status) : 0;
    int code = sig ? 128 + sig : WIFEXITED(status) ? WEXITSTATUS(status) : 1;
    __sync_synchronize();
    if (!shared->installed) _exit(code);
    if (!sig && shared->clean && (shared->clean_code & 255) == code)
    {
        /* The player's own end: a window only for a failure it reports. */
        int failure = shared->failure, show = failure ? dialog_wanted(0, 0) : -1;
        if (show >= 0) show_dialog(exe_copy, code, 0, 0, failure, show);
        _exit(code);
    }
    if (reading)
        for (int i = 0; i < 200 && !reader_done; i++) usleep(10000);
    pthread_mutex_lock(&dump_lock);   /* a dump being written is done */
    pthread_mutex_unlock(&dump_lock);

    int seen = shared->seen;
    int used_fault = seen == SEEN_SIGNAL && shared->seen_signal == (sig ? sig : -1);
    int have_report = crash_report_file[0] && crash_report_read(crash_report_file);
    const char *record = take_text();

    static char text[TEXT_MOST + CRASH_RUNTIME_TEXT_MOST + 16384];
    crash_out o = { text, 0, sizeof text };
    if (used_fault)
    {
        /* The fault line; the report's stack when it reaches the fault, else ours. */
        const char *stack = strstr(record, "[engine] native crash stack (frame pointers): ");
        int reaches = 0;
        if (have_report && stack)
        {
            static char report_stack[8192];
            crash_out r = { report_stack, 0, sizeof report_stack };
            crash_report_put_stack(&r, shared->seen_ip);
            const char *first = strstr(report_stack, "native crash stack: ");
            char want[64];
            crash_out w = { want, 0, sizeof want };
            want[0] = 0;
            char module[sizeof shared->fault_module];
            take_field(module, sizeof module, shared->fault_module, sizeof shared->fault_module);
            if (module[0]) { crash_put(&w, module); crash_put(&w, "+"); }
            reaches = first && want[0] && strncmp(first + 20, want, strlen(want)) == 0;
            if (reaches)
            {
                crash_put_n(&o, record, (size_t)(stack - record));
                crash_put(&o, report_stack);
            }
            else
            {
                crash_put(&o, record);
                /* the managed frames alone */
                for (const char *m = strstr(report_stack, "[engine] native crash: managed:"); m; m = strstr(m + 1, "[engine] native crash: managed:"))
                {
                    const char *eol = strchr(m, '\n');
                    crash_put_n(&o, m, eol ? (size_t)(eol - m + 1) : strlen(m));
                }
            }
        }
        else crash_put(&o, record);
    }
    else if (have_report && sig && sig != SIGKILL) crash_report_put_stack(&o, 0);
    if (runtime.length) crash_put(&o, runtime.text);
    int hang_dumped = hang_record(&o, end);
    /* A crash, not a kill or an exit: the breadcrumb without its time (crumb_text). */
    int crashed = used_fault || runtime.length || (sig && (is_fault(sig) || sig == SIGABRT));
    crumb_record(&o, hang_dumped || hang.active || (hang.ended && end - hang.ended <= HANG_LATE_MS), crashed);
    crash_put(&o, "[engine] native crash: the process ended with ");
    if (sig)
    {
        put_signal(&o, sig);
        const char *meaning = signal_meaning(sig);
        if (meaning) { crash_put(&o, " ("); crash_put(&o, meaning); crash_put(&o, ")"); }
    }
    else crash_put_dec(&o, (uint64_t)code);
    if (shared->clean)
    {
        crash_put(&o, " while exiting with ");
        crash_put_dec(&o, (uint64_t)(unsigned)shared->clean_code);
    }
    else if (sig == SIGKILL)
        crash_put(&o, hang_dumped ? "; Force Quit, or the system, ended it while it did not answer"
                                  : "; from outside (Force Quit, kill -9, a debugger, or the system when memory ran out)");
    else if (!sig) crash_put(&o, " without the player's own exit (exit or _exit from native code, or from outside)");
    else if (is_fault(sig) && seen == SEEN_NONE) crash_put(&o, "; no handler of ours saw it");
    crash_put(&o, "\n");
    if (crash_dump[0])
    {
        crash_put(&o, "[engine] native crash dump: ");
        put_path(&o, crash_dump);
        crash_put(&o, " (");
        crash_put_dec(&o, (crash_dump_size + 1023) / 1024);
        crash_put(&o, " KB)\n");
    }
    else if (shared->user_dumps && sig && sig != SIGKILL)
        crash_put(&o, "[engine] native crash dump: the runtime writes it as DOTNET_DbgEnableMiniDump in the environment says\n");
    else if (sig && sig != SIGKILL && shared->dumps && (is_fault(sig) || sig == SIGABRT))
    {
        crash_put(&o, "[engine] native crash dump: none was written (");
        crash_put(&o, crash_dump_why[0] ? crash_dump_why : seen == SEEN_NONE ? "no handler of ours saw the end" : "createdump did not run");
        crash_put(&o, ")\n");
    }
    if (crash_report_file[0] && !crash_dump[0])
    {
        crash_put(&o, "[engine] native crash report: ");
        put_path(&o, crash_report_file);
        crash_put(&o, "\n");
    }
    /* This session's hang dumps besides the crash's, newest first (crash.c's). */
    int listed = 0;
    for (int i = session_hang_count - 1; i >= 0; i--)
    {
        struct stat s;
        if (strcmp(session_hangs[i], crash_dump) == 0 || stat(session_hangs[i], &s) != 0) continue;
        crash_put(&o, listed++ ? ", " : "[engine] native crash: earlier hang dumps this session: ");
        put_path(&o, session_hangs[i]);
        crash_put(&o, " (");
        crash_put_dec(&o, ((uint64_t)s.st_size + 1023) / 1024);
        crash_put(&o, " KB)");
    }
    if (listed) crash_put(&o, "\n");
    static char scrubbed[sizeof text + 4096];
    crash_hide hide = { 0, 0, { 0 }, { 0 } };
    hide_of(&hide);
    size_t length = crash_scrub(&hide, text, o.length, scrubbed, sizeof scrubbed);
    /* In the sandbox, not through a link at the log itself (the game can make one there). */
    int log = open(log_path_of(), O_WRONLY | O_APPEND | O_CLOEXEC | (trusted.on ? O_NOFOLLOW : 0));
    if (log >= 0)
    {
        if (write(log, scrubbed, length) < 0) { }
        fsync(log);
        close(log);
    }
    int activate = dialog_wanted(sig, hang_dumped);
    if (activate >= 0) show_dialog(exe_copy, code, sig, used_fault, 0, activate);
    _exit(code);
}
