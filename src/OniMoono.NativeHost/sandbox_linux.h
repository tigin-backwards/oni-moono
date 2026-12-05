/* Moono's sandbox on Linux (sandbox_linux.c; docs/SANDBOX.md, "Linux"). */
#ifndef MOONO_SANDBOX_LINUX_H
#define MOONO_SANDBOX_LINUX_H

#include <sys/types.h>

/* The game's exit status when its sandbox could not be applied (the launcher tells the player). */
#define SANDBOX_FAILED_STATUS 78

/* 1 when the launcher asked for the sandbox (ONI_MOONO_SANDBOX_RULES), read and taken out of
 * the environment once; then crash_start forks even with ONI_MOONO_CRASH_WATCH=off, as the
 * watcher is the sandbox's supervisor. */
int sandbox_wanted(void);

/* The first rule of a kind (`log`: Player.log's path; `game`: the game's folder), or NULL. */
const char *sandbox_rule(const char *kind);

/* Before the fork: the channel the game hands its seccomp listener over. 0 when it can't. */
int sandbox_before_fork(void);

/* The sandbox can't be set up: a line on standard error, and the exit (SANDBOX_FAILED_STATUS). */
void sandbox_failed(const char *what, int error) __attribute__((noreturn));

/* In the game, after the fork, before it starts this executable again (crash_start's exec): what
 * the sandbox needs goes through the exec, and with it only `keep` (`count` descriptors of the
 * watcher's: its record's page, the kept standard error) and standard input, output and error. */
void sandbox_before_exec(const int *keep, int count);

/* In the game's new image: 1 when the sandbox was handed through the exec (then
 * sandbox_in_game applies it); a hand-over that can't be taken up ends the game. */
int sandbox_after_exec(void);

/* In the game, after the fork, before the runtime: Landlock and seccomp applied; never returns
 * on a failure (exits with SANDBOX_FAILED_STATUS after a line on standard error). */
void sandbox_in_game(void);

/* In the watcher, after the fork: takes the game's listener and answers its connect and bind
 * calls on a thread of its own (the network and socket rules); and writes the game's crash dump
 * when its fault handler asks (sandbox_dump), as crash-PID.dmp in `dump_dir`, of the kind
 * `dumps` names (0 the crash report alone, 1 a Mini dump, 2 a Heap dump). */
void sandbox_in_watcher(pid_t game, const char *dump_dir, int dumps);

/* In the game's fault handler: asks the watcher for the dump the runtime's createdump would have
 * written (the sandbox starts no programs) and waits for it. Async-signal-safe. */
void sandbox_dump(int tid, int sig);

#endif
