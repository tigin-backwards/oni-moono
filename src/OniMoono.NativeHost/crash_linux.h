/* Native crash records of the Linux player (crash_linux.c; ARCHITECTURE §7, "Native crashes"). */
#ifndef MOONO_CRASH_LINUX_H
#define MOONO_CRASH_LINUX_H

/* Before the runtime starts: forks the game, a child of this process, which returns here with
 * the signal handlers, the dump settings and standard error through the watcher in place; this
 * process stays the watcher and never returns (it exits with the game's status, after the
 * record and the crash window). With ONI_MOONO_CRASH_WATCH=off it returns at once, no fork.
 * `exe`: this executable's path; `argc`/`argv`: the command line (for --run-home, --log,
 * --crash-dumps). */
void crash_start(const char *exe, int argc, char **argv);

/* The runtime returned the app's exit code: an exit the watcher does not report. */
void crash_exiting(int code);

/* `OniMoono --crash-window FD`: the watcher, started again in place after a crash, showing the
 * crash window for the report in FD (crash_window_linux.c). */
int crash_window_main(int argc, char **argv);

/* That window in a process of its own, for the report in descriptor `number` (the child inherits
 * it), without the libraries preloaded into the game (Steam's overlay). 0 when it didn't start. */
int crash_spawn_window(const char *exe, const char *number);

/* `OniMoono --crash-dialog-render OUT.png ...` (crash_window_linux.c). */
int crash_dialog_render(int argc, char **argv);

#ifdef __APPLE__
#include <stdio.h>
#include <string.h>
#include <unistd.h>

/* macOS: FOLDER (an executable's folder) changed in place to the player's folder. The player's
 * executable runs from OniMoono.app/Contents/MacOS/, the app bundle Game Mode needs (ARCHITECTURE
 * §2, "The macOS app bundle"), while OniMoono.dll, the runtime and the libraries stay in the
 * folder holding OniMoono.app. 1 when FOLDER was such a bundle's (NAME.app/Contents/MacOS, with no
 * OniMoono.dll in it); 0, FOLDER unchanged, otherwise. */
static inline int moono_player_folder(char *folder)
{
    static const char suffix[] = ".app/Contents/MacOS";
    size_t n = strlen(folder), k = sizeof suffix - 1;
    if (n <= k || strcmp(folder + n - k, suffix) != 0) return 0;
    char probe[4096];
    if (snprintf(probe, sizeof probe, "%s/OniMoono.dll", folder) < (int)sizeof probe && access(probe, F_OK) == 0) return 0;
    char *name = folder + n - k;
    while (name > folder && name[-1] != '/') name--;
    if (name == folder + n - k || name == folder) return 0;
    if (name - 1 == folder) name[0] = 0; /* a bundle at the root: "/" */
    else name[-1] = 0;
    return 1;
}
#endif

#endif
