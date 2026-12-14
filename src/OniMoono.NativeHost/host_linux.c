/* OniMoono, the Linux and the macOS player's executable (ARCHITECTURE §2, "The Linux executable",
 * "The macOS executable").
 *
 * In place of the .NET SDK's apphost, as host.c is on Windows, for the native crash records
 * (crash_linux.c; on macOS crash_mac.c): a process that sees how the game ended and writes what a crash in native code
 * leaves to Player.log, with a dump beside it, and then shows the crash window
 * (crash_window_linux.c). The apphost has no native code of ours to run before the runtime.
 *
 * Otherwise it does what the apphost does, the documented way (dotnet/runtime,
 * docs/design/features/native-hosting.md): find hostfxr, start OniMoono.dll with this process's
 * arguments, and return its exit code. Also as on Windows: the garbage collection option
 * (GcMode.cs), set as the runtime property System.GC.Server before the runtime starts, so the
 * player no longer starts itself again to apply it; and the versioned install's entry point
 * (docs/INSTALL-MODES.md), which picks the installed version before any runtime loads.
 *
 * A self-contained player (setup and releases) has libhostfxr.so (libhostfxr.dylib) beside this
 * executable; a framework-dependent one (dotnet build) finds the installed .NET where the apphost
 * looks: DOTNET_ROOT, /etc/dotnet/install_location, /usr/share/dotnet, /usr/lib/dotnet (macOS:
 * /usr/local/share/dotnet).
 *
 * Built by build-linux.sh with gcc or clang (scripts/build-native-host-linux.sh: the Steam
 * Runtime's sniper SDK, glibc 2.31), C only, no libstdc++; on macOS by build-mac.sh with clang
 * (scripts/build-native-host-mac.sh). */

#define _GNU_SOURCE
#include <dirent.h>
#include <dlfcn.h>
#include <errno.h>
#include <fcntl.h>
#include <limits.h>
#include <signal.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <sys/wait.h>
#include <unistd.h>
#ifdef __APPLE__
#include <CoreFoundation/CoreFoundation.h>
#include <mach-o/dyld.h>
#include <sys/sysctl.h>
#define FXR_NAME "libhostfxr.dylib"
#else
#include <sched.h>
#define FXR_NAME "libhostfxr.so"
#endif
#include "crash_linux.h"

#define APP_DLL "OniMoono.dll"
#define SWITCH_EXIT 77

/* hostfxr.h's, with char_t = char as on every platform but Windows. */
typedef void *hostfxr_handle;
struct hostfxr_initialize_parameters
{
    size_t size;
    const char *host_path;
    const char *dotnet_root;
};
typedef void (*hostfxr_error_writer_fn)(const char *message);
typedef hostfxr_error_writer_fn (*hostfxr_set_error_writer_fn)(hostfxr_error_writer_fn writer);
typedef int (*hostfxr_initialize_for_dotnet_command_line_fn)(int argc, const char **argv,
    const struct hostfxr_initialize_parameters *parameters, hostfxr_handle *context);
typedef int (*hostfxr_run_app_fn)(const hostfxr_handle context);
typedef int (*hostfxr_close_fn)(const hostfxr_handle context);
typedef int (*hostfxr_set_runtime_property_value_fn)(const hostfxr_handle context, const char *name, const char *value);

/* What hostfxr reported while starting the app, for the failure message. */
static char hostfxr_messages[4096];

static void collect_error(const char *message)
{
    size_t used = strlen(hostfxr_messages), n = strlen(message);
    if (used + n + 2 < sizeof hostfxr_messages)
    {
        memcpy(hostfxr_messages + used, message, n);
        hostfxr_messages[used + n] = '\n';
        hostfxr_messages[used + n + 1] = 0;
    }
}

static const char *run_home_of(int argc, char **argv)
{
    const char *run_home = NULL;
    for (int i = 1; i + 1 < argc; i++)
        if (strcmp(argv[i], "--run-home") == 0) run_home = argv[i + 1];
    return run_home;
}

/* The game's folder of per-user files, as Program.ConfigureLinux makes it:
 * `--run-home DIR` → DIR/config, else $XDG_CONFIG_HOME, else ~/.config, then
 * /unity3d/Klei/Oxygen Not Included. On macOS as ConfigureMac makes it (MacUserFolders): the
 * run home or HOME, then Library/Application Support/unity.Klei.Oxygen Not Included when that
 * folder is there, else Library/Application Support/Klei/Oxygen Not Included. 0 when unknown. */
static int persistent_dir(int argc, char **argv, char *out, size_t most)
{
    const char *run_home = run_home_of(argc, argv), *config = getenv("XDG_CONFIG_HOME"), *home = getenv("HOME");
    char full[PATH_MAX];
    int n;
#ifdef __APPLE__
    (void)config;
    if (run_home) { if (!realpath(run_home, full)) snprintf(full, sizeof full, "%s", run_home); }
    else if (home && home[0]) snprintf(full, sizeof full, "%s", home);
    else return 0;
    n = snprintf(out, most, "%s/Library/Application Support/unity.Klei.Oxygen Not Included", full);
    struct stat legacy;
    if (n > 0 && (size_t)n < most && stat(out, &legacy) == 0 && S_ISDIR(legacy.st_mode)) return 1;
    n = snprintf(out, most, "%s/Library/Application Support/Klei/Oxygen Not Included", full);
    return n > 0 && (size_t)n < most;
#else
    if (run_home)
    {
        if (!realpath(run_home, full)) snprintf(full, sizeof full, "%s", run_home);
        n = snprintf(out, most, "%s/config/unity3d/Klei/Oxygen Not Included", full);
    }
    else if (config && config[0]) n = snprintf(out, most, "%s/unity3d/Klei/Oxygen Not Included", config);
    else if (home && home[0]) n = snprintf(out, most, "%s/.config/unity3d/Klei/Oxygen Not Included", home);
    else return 0;
    return n > 0 && (size_t)n < most;
#endif
}

/* The game's Player.log: in the folder of per-user files; on macOS Library/Logs/Klei/Oxygen Not
 * Included under the run home or HOME, as Unity's Mac player keeps it. 0 when unknown. */
static int player_log(int argc, char **argv, char *out, size_t most)
{
#ifdef __APPLE__
    const char *run_home = run_home_of(argc, argv), *home = getenv("HOME");
    char full[PATH_MAX];
    if (run_home) { if (!realpath(run_home, full)) snprintf(full, sizeof full, "%s", run_home); }
    else if (home && home[0]) snprintf(full, sizeof full, "%s", home);
    else return 0;
    int n = snprintf(out, most, "%s/Library/Logs/Klei/Oxygen Not Included/Player.log", full);
    return n > 0 && (size_t)n < most;
#else
    if (!persistent_dir(argc, argv, out, most - 16)) return 0;
    strcat(out, "/Player.log");
    return 1;
#endif
}

/* The failure, on standard error (a terminal, Steam's log, a script's redirection), and as a
 * line appended to the game's Player.log, where a player who started it from Steam looks (the
 * player keeps that as Player-prev.log on its next start). Test runs (ONI_HOST_NO_DIALOG=1)
 * leave the log alone and write the line to ONI_HOST_MESSAGES' file when that names one. */
static int fail_args_count;
static char **fail_args;

static int fail(int status, const char *what, const char *detail)
{
    char message[8192];
    snprintf(message, sizeof message, "Moono could not start: %s%s%s (status 0x%08x)%s%s", what, detail ? ": " : "", detail ? detail : "",
             (unsigned)status, hostfxr_messages[0] ? "\n\n" : "", hostfxr_messages);
    char line[8300];
    int n = snprintf(line, sizeof line, "[OniMoono] %s\n", message);
    if (n < 0) n = 0;
    if ((size_t)n >= sizeof line) n = sizeof line - 1;
    if (write(2, line, (size_t)n) < 0) { /* nowhere to say it */ }
    const char *quiet = getenv("ONI_HOST_NO_DIALOG");
    char log[PATH_MAX + 32];
    const char *messages = getenv("ONI_HOST_MESSAGES");
    int fd = -1;
    if (quiet && strcmp(quiet, "1") == 0)
    {
        if (messages && messages[0]) fd = open(messages, O_WRONLY | O_APPEND | O_CREAT | O_CLOEXEC, 0644);
    }
    else if (player_log(fail_args_count, fail_args, log, sizeof log))
        fd = open(log, O_WRONLY | O_APPEND | O_CREAT | O_CLOEXEC, 0644);
    if (fd >= 0)
    {
        if (write(fd, line, (size_t)n) < 0) { /* nothing more to do */ }
        close(fd);
    }
    return status > 0 && status < 256 ? status : 1;
}

#ifdef __APPLE__
/* The oldest macOS the player runs on (build-mac.sh's MOONO_MACOS_MIN, "15.0"): the libraries it
 * loads (BRUTAL's GLFW, FreeType and stb, SDL 3) are built for it, and .NET 10 supports macOS 15
 * and later. This executable itself is built for an older macOS (build-mac.sh's deployment
 * target), so that it starts there and says so, where the player would otherwise fail in dyld or
 * at its first newer call. */
#ifndef MOONO_MACOS_MIN
#error "MOONO_MACOS_MIN (build-mac.sh) names the oldest macOS"
#endif
#define TEXT_OF_(x) #x
#define TEXT_OF(x) TEXT_OF_(x)
#define MACOS_MIN TEXT_OF(MOONO_MACOS_MIN)

/* "MAJOR.MINOR[.PATCH]" as MAJOR * 10000 + MINOR * 100 + PATCH; 0 when unreadable. */
static long version_number(const char *text)
{
    long part[3] = { 0, 0, 0 };
    int n = 0;
    for (const char *c = text; *c && n < 3; c++)
    {
        if (*c >= '0' && *c <= '9') part[n] = part[n] * 10 + (*c - '0');
        else if (*c == '.') n++;
        else break;
    }
    return part[0] > 0 ? part[0] * 10000 + part[1] * 100 + part[2] : 0;
}

/* sched_mac.c: .NET's thread priorities kept off macOS's QoS classes. */
void moono_sched_install(void);

/* The running macOS older than MOONO_MACOS_MIN: the message on standard error and in Player.log
 * (fail), and an alert (CoreFoundation's, which needs no application of ours) unless test runs
 * ask for no dialog (ONI_HOST_NO_DIALOG=1). In test builds (not MOONO_NO_TEST_HOOKS)
 * ONI_MOONO_TEST_MACOS_VERSION stands in for the running version, and
 * ONI_MOONO_TEST_ALERT_SECONDS closes the alert after that many seconds and prints whether it
 * was shown. 0 when the macOS is new enough. */
static int macos_too_old(void)
{
    char running[64] = "";
#ifndef MOONO_NO_TEST_HOOKS
    const char *given = getenv("ONI_MOONO_TEST_MACOS_VERSION");
    if (given && given[0]) snprintf(running, sizeof running, "%s", given);
    else
#endif
    {
        size_t size = sizeof running - 1;
        if (sysctlbyname("kern.osproductversion", running, &size, NULL, 0) != 0) return 0;
        running[size < sizeof running ? size : sizeof running - 1] = 0;
    }
    long have = version_number(running), need = version_number(MACOS_MIN);
    /* 10.16 is how macOS 11 and later present themselves to programs built for an old SDK. */
    if (have == 0 || need == 0 || (have >= need && have != 101600)) return 0;
    char detail[160];
    snprintf(detail, sizeof detail, "it needs macOS %s or later, and this Mac runs macOS %s", MACOS_MIN, running);
    int status = fail(1, "this version of macOS is too old", detail);
    const char *quiet = getenv("ONI_HOST_NO_DIALOG");
    if (quiet && strcmp(quiet, "1") == 0) return status;
    char text[300];
    snprintf(text, sizeof text, "Moono needs macOS %s or later. This Mac runs macOS %s.\n\nUpdate macOS in System Settings, or play Oxygen Not Included without Moono.",
             MACOS_MIN, running);
    CFStringRef header = CFStringCreateWithCString(NULL, "Moono can't start", kCFStringEncodingUTF8);
    CFStringRef message = CFStringCreateWithCString(NULL, text, kCFStringEncodingUTF8);
#ifndef MOONO_NO_TEST_HOOKS
    const char *seconds = getenv("ONI_MOONO_TEST_ALERT_SECONDS");
#else
    const char *seconds = NULL;
#endif
    CFOptionFlags response = 0;
    SInt32 shown = CFUserNotificationDisplayAlert(seconds && seconds[0] ? atof(seconds) : 0, kCFUserNotificationStopAlertLevel, NULL, NULL, NULL,
                                                  header, message, NULL, NULL, NULL, &response);
    if (seconds && seconds[0]) fprintf(stderr, "[OniMoono] alert: %s (response %lu)\n", shown == 0 ? "shown" : "not shown", (unsigned long)response);
    if (header) CFRelease(header);
    if (message) CFRelease(message);
    return status;
}
#endif

#ifndef __APPLE__
/* Whether the CPU is hybrid (Intel's P and E cores, Arm's big and little ones): the kernel lists
 * Intel's two core PMUs (/sys/devices/cpu_core and cpu_atom), or the CPUs' cpu_capacity differs.
 * `what` gets a note for the log either way. (macOS: the runtime pins no thread there.) */
static int cpu_is_hybrid(char *what, size_t most)
{
    struct stat st;
    if (stat("/sys/devices/cpu_core", &st) == 0 && stat("/sys/devices/cpu_atom", &st) == 0)
    {
        snprintf(what, most, "Intel hybrid (cpu_core and cpu_atom)");
        return 1;
    }
    long first = -1;
    int seen = 0;
    DIR *cpus = opendir("/sys/devices/system/cpu");
    struct dirent *e;
    while (cpus && (e = readdir(cpus)) != NULL)
    {
        if (strncmp(e->d_name, "cpu", 3) != 0 || e->d_name[3] < '0' || e->d_name[3] > '9') continue;
        char path[PATH_MAX];
        snprintf(path, sizeof path, "/sys/devices/system/cpu/%s/cpu_capacity", e->d_name);
        FILE *f = fopen(path, "r");
        if (!f) continue;
        long capacity;
        if (fscanf(f, "%ld", &capacity) == 1)
        {
            seen = 1;
            if (first < 0) first = capacity;
            else if (capacity != first)
            {
                fclose(f);
                closedir(cpus);
                snprintf(what, most, "cpu_capacity %ld and %ld", first, capacity);
                return 1;
            }
        }
        fclose(f);
    }
    if (cpus) closedir(cpus);
    snprintf(what, most, seen ? "one cpu_capacity" : "no hybrid cores listed");
    return 0;
}
#endif

/* The settings file's text, read once, for the options OniMoono applies before the runtime
 * starts (wants_workstation_gc, gc_pinning): PERSISTENT/oni-moono/settings.json
 * (PlayerSettings.cs); NULL when there is none. */
static const char *settings_text(int argc, char **argv)
{
    static int read_once;
    static char text[65536];
    static const char *result;
    if (read_once) return result;
    read_once = 1;
    char path[PATH_MAX + 64];
    if (!persistent_dir(argc, argv, path, PATH_MAX)) return NULL;
    strcat(path, "/oni-moono/settings.json");
    int fd = open(path, O_RDONLY | O_CLOEXEC);
    if (fd < 0) return NULL;
    ssize_t got = read(fd, text, sizeof text - 1);
    close(fd);
    if (got <= 0) return NULL;
    text[got] = 0;
    result = text;
    return result;
}

/* The settings file's string value for `key` (with its quotes: "\"gc\""): the text after the
 * value's opening quote, or NULL. The file is the player's own, written by its JSON writer, so a
 * plain scan for the key is enough; when the two read differently, the log shows it. */
static const char *settings_value(const char *text, const char *key)
{
    const char *at = text ? strstr(text, key) : NULL;
    if (at == NULL) return NULL;
    at += strlen(key);
    while (*at == ' ' || *at == '\t' || *at == '\r' || *at == '\n') at++;
    if (*at++ != ':') return NULL;
    while (*at == ' ' || *at == '\t' || *at == '\r' || *at == '\n') at++;
    return *at == '"' ? at + 1 : NULL;
}

/* The last `NAME VALUE` on the command line: VALUE, or NULL. */
static const char *last_option(int argc, char **argv, const char *name)
{
    const char *value = NULL;
    for (int i = 1; i + 1 < argc; i++)
        if (strcmp(argv[i], name) == 0) value = argv[i + 1];
    return value;
}

/* The garbage collection option (GcMode.cs, docs/TWEAKS.md): true for low-memory (Workstation
 * GC). As the player reads it: the last `--gc VALUE` on the command line, else the settings
 * file's "gc"; when the two read differently, the log's `gc:` line shows it. */
static int wants_workstation_gc(int argc, char **argv)
{
    const char *gc = last_option(argc, argv, "--gc");
    if (gc) return strcmp(gc, "low-memory") == 0;
    const char *value = settings_value(settings_text(argc, argv), "\"gc\"");
    return value != NULL && strncmp(value, "low-memory\"", 11) == 0;
}

#ifndef __APPLE__
/* The GC thread pinning option (GcMode.cs, docs/TWEAKS.md): "auto", "on" or "off". As the
 * player reads it: the last `--gc-pinning VALUE` on the command line, else the settings file's
 * "gcPinning", else auto; the log's `gc config:` line names it. */
static const char *gc_pinning(int argc, char **argv)
{
    const char *pin = last_option(argc, argv, "--gc-pinning");
    if (pin) return strcmp(pin, "on") == 0 ? "on" : strcmp(pin, "off") == 0 ? "off" : "auto";
    const char *value = settings_value(settings_text(argc, argv), "\"gcPinning\"");
    if (value != NULL && strncmp(value, "on\"", 3) == 0) return "on";
    if (value != NULL && strncmp(value, "off\"", 4) == 0) return "off";
    return "auto";
}
#endif

static int is_dir(const char *path)
{
    struct stat s;
    return stat(path, &s) == 0 && S_ISDIR(s.st_mode);
}

static int is_file(const char *path)
{
    struct stat s;
    return stat(path, &s) == 0 && S_ISREG(s.st_mode);
}

/* ---- the versioned install's entry point ---------------------------------------------------- */

/* A version folder's name: letters, digits, dots and dashes, not starting with a dot. */
static int is_version_name(const char *name)
{
    if (name[0] == 0 || name[0] == '.' || strlen(name) > 64) return 0;
    for (const char *c = name; *c; c++)
        if (!((*c >= '0' && *c <= '9') || (*c >= 'a' && *c <= 'z') || (*c >= 'A' && *c <= 'Z') || *c == '.' || *c == '-')) return 0;
    return 1;
}

/* ROOT/state/current's version, else the newest version folder by name; 0 when none. */
static int pick_version(const char *root, char *version, size_t most)
{
    char path[PATH_MAX];
    version[0] = 0;
    snprintf(path, sizeof path, "%s/state/current", root);
    int fd = open(path, O_RDONLY | O_CLOEXEC);
    if (fd >= 0)
    {
        char text[80];
        ssize_t got = read(fd, text, sizeof text - 1);
        close(fd);
        size_t n = 0;
        for (ssize_t i = 0; i < got && n + 1 < most && text[i] != '\r' && text[i] != '\n'; i++) version[n++] = text[i];
        version[n] = 0;
        snprintf(path, sizeof path, "%s/player/%s/OniMoono", root, version);
        if (is_version_name(version) && access(path, X_OK) == 0) return 1;
        version[0] = 0;
    }
    snprintf(path, sizeof path, "%s/player", root);
    DIR *dir = opendir(path);
    if (!dir) return 0;
    for (struct dirent *e; (e = readdir(dir)) != NULL;)
        if (is_version_name(e->d_name) && strcmp(e->d_name, version) > 0 && strlen(e->d_name) < most)
        {
            snprintf(path, sizeof path, "%s/player/%s/OniMoono", root, e->d_name);
            if (access(path, X_OK) == 0) strcpy(version, e->d_name);
        }
    closedir(dir);
    return version[0] != 0;
}

static volatile pid_t entry_child;

static void forward_signal(int sig)
{
    if (entry_child > 0) kill(entry_child, sig);
}

/* ROOT/OniMoono, with no OniMoono.dll beside it and a player/ folder: the entry point. It starts
 * ROOT/player/<state/current>/OniMoono (else the newest) with ONI_MOONO_INSTALL_ROOT set, as a
 * child it waits for, and starts the then current one again when that exits with SWITCH_EXIT
 * having written ROOT/state/switch (at most three times). It stays a small parent rather than
 * hosting the runtime itself: the game's App.Restart then names the version's executable, as the
 * entry-point script's did (RestartEntry.cs), and any version's player works under it. Its exit
 * status is the player's (128 + the signal for a signal). */
static int entry_main(const char *root, int argc, char **argv)
{
    setenv("ONI_MOONO_INSTALL_ROOT", root, 1);
    unsetenv("ONI_MOONO_INSTALL_SOURCE");
    struct sigaction ignore = { 0 }, forward = { 0 };
    ignore.sa_handler = SIG_IGN;
    forward.sa_handler = forward_signal;
    sigemptyset(&forward.sa_mask);
    /* A terminal's Ctrl+C reaches the whole group, the player too, which handles it. */
    sigaction(SIGINT, &ignore, NULL);
    sigaction(SIGQUIT, &ignore, NULL);
    sigaction(SIGTERM, &forward, NULL);
    sigaction(SIGHUP, &forward, NULL);
    for (int switches = 0;; switches++)
    {
        char version[80], exe[PATH_MAX];
        if (!pick_version(root, version, sizeof version)) return fail(1, "no version of Moono is installed here", root);
        snprintf(exe, sizeof exe, "%s/player/%s/OniMoono", root, version);
        pid_t child = fork();
        if (child < 0) return fail(errno, "the installed player could not be started", exe);
        if (child == 0)
        {
            struct sigaction dfl = { 0 };
            dfl.sa_handler = SIG_DFL;
            sigaction(SIGINT, &dfl, NULL);
            sigaction(SIGQUIT, &dfl, NULL);
            sigaction(SIGTERM, &dfl, NULL);
            sigaction(SIGHUP, &dfl, NULL);
            argv[0] = exe;
            execv(exe, argv);
            _exit(fail(errno, "the installed player could not be started", exe));
        }
        entry_child = child;
        int status = 0;
        while (waitpid(child, &status, 0) < 0 && errno == EINTR) { }
        entry_child = 0;
        if (WIFSIGNALED(status)) return 128 + WTERMSIG(status);
        int code = WIFEXITED(status) ? WEXITSTATUS(status) : 1;
        char path[PATH_MAX];
        snprintf(path, sizeof path, "%s/state/switch", root);
        if (code == SWITCH_EXIT && is_file(path) && switches < 3)
        {
            unlink(path);
            continue;
        }
        (void)argc;
        return code;
    }
}

#ifdef __APPLE__
/* macOS decides at a process's start whether it is a game, from the Launch Services record of
 * its executable's bundle: LSApplicationCategoryType games and LSSupportsGameMode in
 * Contents/Info.plist turn Game Mode on in a full-screen Space. An executable outside a bundle is
 * registered as BackgroundOnly with no category whatever its embedded __info_plist says
 * (docs/research/macos-metal.md §19.9). So the player's OniMoono, which every way of starting
 * it names (Steam's launch option, setup, the versioned install's entry point, the Restarter),
 * replaces itself (execv: the same process, its arguments and environment) with the copy of
 * itself in DIR/OniMoono.app/Contents/MacOS, which macOS then sees as the game. That copy finds
 * the player in DIR (moono_player_folder). ONI_MOONO_MAC_BUNDLE=off, or no bundle there (a player
 * from before it, or built with the SDK's apphost), keeps this process as it is. */
static void enter_bundle(const char *dir, char **argv)
{
    const char *off = getenv("ONI_MOONO_MAC_BUNDLE");
    if ((off && strcmp(off, "off") == 0) || argv[0] == NULL) return;
    char bundled[PATH_MAX + 48];
    if (snprintf(bundled, sizeof bundled, "%s/OniMoono.app/Contents/MacOS/OniMoono", dir) >= (int)sizeof bundled) return;
    if (access(bundled, X_OK) != 0) return;
    char *given = argv[0];
    argv[0] = bundled;
    execv(bundled, argv);
    argv[0] = given;
    fprintf(stderr, "[OniMoono] %s could not be started (%s): running without the app bundle, so without Game Mode\n", bundled, strerror(errno));
}

/* The app bundle's Restarter, Contents/MacOS/Restarter: a copy of this executable. The game's
 * App.Restart starts the Restarter beside the process's executable, the bundle's; there a sealed
 * bundle (build-native-host-mac.sh signs it) takes only signed programs, which a script is not
 * once a copy has lost its extended attributes. So this executable, named Restarter, runs the
 * player's own Restarter script (in the folder holding the bundle) with its arguments, in its
 * place (the same process, whose parent the script waits for). 0 when this is not the bundle's
 * Restarter; otherwise it returns only when the script could not be started. */
static int bundle_restarter(int argc, char **argv)
{
    char given[PATH_MAX], self[PATH_MAX];
    uint32_t given_size = sizeof given;
    if (argc < 1 || _NSGetExecutablePath(given, &given_size) != 0 || !realpath(given, self)) return 0;
    char *slash = strrchr(self, '/');
    if (slash == NULL || strcmp(slash + 1, "Restarter") != 0) return 0;
    *slash = 0;
    if (!moono_player_folder(self)) return 0;
    char script[PATH_MAX + 16];
    snprintf(script, sizeof script, "%s/Restarter", self);
    char **args = calloc((size_t)argc + 2, sizeof *args);
    if (args == NULL) return 1;
    args[0] = (char *)"/bin/sh";
    args[1] = script;
    for (int i = 1; i < argc; i++) args[i + 1] = argv[i];
    execv("/bin/sh", args);
    return 1;
}
#endif

/* ---- hostfxr --------------------------------------------------------------------------------- */

/* Compares two version folder names as versions (1.10.0 after 1.9.0; a pre-release before its
 * release). */
static int compare_versions(const char *a, const char *b)
{
    for (;;)
    {
        char *ea, *eb;
        unsigned long na = strtoul(a, &ea, 10), nb = strtoul(b, &eb, 10);
        if (na != nb) return na < nb ? -1 : 1;
        a = ea;
        b = eb;
        if (*a == '.' && *b == '.') { a++; b++; continue; }
        if (*a == *b) return *a == 0 ? 0 : strcmp(a, b);
        if (*a == 0) return 1;     /* 10.0.0 after 10.0.0-rc.1 */
        if (*b == 0) return -1;
        return strcmp(a, b);
    }
}

/* ROOT/host/fxr/<newest>/libhostfxr.so (.dylib); 0 when none. */
static int fxr_in(const char *root, char *out, size_t most)
{
    char path[PATH_MAX], best[128] = "";
    snprintf(path, sizeof path, "%s/host/fxr", root);
    DIR *dir = opendir(path);
    if (!dir) return 0;
    for (struct dirent *e; (e = readdir(dir)) != NULL;)
    {
        if (e->d_name[0] < '0' || e->d_name[0] > '9' || strlen(e->d_name) >= sizeof best) continue;
        snprintf(path, sizeof path, "%s/host/fxr/%s/" FXR_NAME, root, e->d_name);
        if (is_file(path) && (!best[0] || compare_versions(e->d_name, best) > 0)) strcpy(best, e->d_name);
    }
    closedir(dir);
    if (!best[0]) return 0;
    return snprintf(out, most, "%s/host/fxr/%s/" FXR_NAME, root, best) < (int)most;
}

/* The first line of an install_location file. */
static int read_location(const char *file, char *out, size_t most)
{
    int fd = open(file, O_RDONLY | O_CLOEXEC);
    if (fd < 0) return 0;
    ssize_t got = read(fd, out, most - 1);
    close(fd);
    if (got <= 0) return 0;
    out[got] = 0;
    out[strcspn(out, "\r\n")] = 0;
    return out[0] != 0;
}

/* An installed .NET's hostfxr, where the apphost looks for one. */
static int installed_fxr(char *fxr, size_t most, char *root, size_t root_most)
{
#if defined(__APPLE__) && defined(__aarch64__)
    const char *names[] = { "DOTNET_ROOT_ARM64", "DOTNET_ROOT" };
    const char *files[] = { "/etc/dotnet/install_location_arm64", "/etc/dotnet/install_location" };
#else
    const char *names[] = { "DOTNET_ROOT_X64", "DOTNET_ROOT" };
    const char *files[] = { "/etc/dotnet/install_location_x64", "/etc/dotnet/install_location" };
#endif
    for (int i = 0; i < 2; i++)
    {
        const char *v = getenv(names[i]);
        if (v && v[0] && fxr_in(v, fxr, most)) { snprintf(root, root_most, "%s", v); return 1; }
    }
    char location[PATH_MAX];
    for (int i = 0; i < 2; i++)
        if (read_location(files[i], location, sizeof location) && fxr_in(location, fxr, most)) { snprintf(root, root_most, "%s", location); return 1; }
#ifdef __APPLE__
    const char *defaults[] = { "/usr/local/share/dotnet", "/opt/homebrew/share/dotnet", "/usr/local/share/dotnet/x64" };
#else
    const char *defaults[] = { "/usr/share/dotnet", "/usr/lib/dotnet", "/usr/lib64/dotnet" };
#endif
    for (int i = 0; i < 3; i++)
        if (fxr_in(defaults[i], fxr, most)) { snprintf(root, root_most, "%s", defaults[i]); return 1; }
    return 0;
}

int main(int argc, char **argv)
{
    fail_args_count = argc;
    fail_args = argv;
    if (argc >= 2 && strcmp(argv[1], "--crash-window") == 0) return crash_window_main(argc, argv);
    if (argc >= 2 && strcmp(argv[1], "--crash-dialog-render") == 0) return crash_dialog_render(argc, argv);
#ifdef __APPLE__
    if (bundle_restarter(argc, argv)) return fail(errno ? errno : 1, "the player's Restarter could not be started", NULL);
    if (macos_too_old()) return 1;
    moono_sched_install();
#else
    /* ONI_AFFINITY=HEXMASK (tests of small machines): the logical processors this process may
       run on, set before the runtime starts so that it counts only those (Linux only: macOS
       has no affinity masks). */
    const char *affinity = getenv("ONI_AFFINITY");
    if (affinity && affinity[0])
    {
        unsigned long long mask = strtoull(affinity, NULL, 16);
        cpu_set_t set;
        CPU_ZERO(&set);
        for (int i = 0; i < 64; i++) if (mask & (1ull << i)) CPU_SET(i, &set);
        if (mask) sched_setaffinity(0, sizeof set, &set);
    }
#endif
    static char exe[PATH_MAX], dir[PATH_MAX], app[PATH_MAX + 32], fxr[PATH_MAX], dotnet_root[PATH_MAX];
#ifdef __APPLE__
    char given[PATH_MAX];
    uint32_t given_size = sizeof given;
    if (_NSGetExecutablePath(given, &given_size) != 0 || !realpath(given, exe)) return fail(errno ? errno : 1, "the executable's own path is unknown", NULL);
#else
    ssize_t length = readlink("/proc/self/exe", exe, sizeof exe - 1);
    if (length <= 0) return fail(errno, "the executable's own path is unknown", NULL);
    exe[length] = 0;
#endif
    strcpy(dir, exe);
    char *slash = strrchr(dir, '/');
    if (slash == NULL) return fail(1, "the executable's own path is unknown", exe);
    *slash = 0;
#ifdef __APPLE__
    /* In the app bundle (OniMoono.app/Contents/MacOS): the player is the folder holding it. */
    int in_bundle = moono_player_folder(dir);
#endif
    snprintf(app, sizeof app, "%s/%s", dir, APP_DLL);
    /* The versioned install's entry point (see entry_main). */
    if (!is_file(app))
    {
        char player[PATH_MAX + 16];
        snprintf(player, sizeof player, "%s/player", dir);
        if (is_dir(player)) return entry_main(dir, argc, argv);
        return fail(1, "the player is incomplete; reinstall it (run setup again)", app);
    }
#ifdef __APPLE__
    /* The player's OniMoono outside the bundle: the bundle's executable in its place. */
    if (!in_bundle) enter_bundle(dir, argv);
#endif

    /* From here on this is the game, a child of the watcher (or the process itself, with
     * ONI_MOONO_CRASH_WATCH=off). */
    crash_start(exe, argc, argv);

    /* hostfxr: the app's own (self-contained), else the installed .NET's. */
    const char *root = NULL;
    snprintf(fxr, sizeof fxr, "%s/" FXR_NAME, dir);
    if (is_file(fxr)) root = dir;
    else if (installed_fxr(fxr, sizeof fxr, dotnet_root, sizeof dotnet_root)) root = dotnet_root;
    else return fail(1, "no .NET runtime was found (" FXR_NAME " is neither beside OniMoono nor in an installed .NET 10; set DOTNET_ROOT)", NULL);
    void *lib = dlopen(fxr, RTLD_NOW | RTLD_LOCAL);
    if (lib == NULL) return fail(1, FXR_NAME " could not be loaded", dlerror());
    hostfxr_set_error_writer_fn set_error_writer = (hostfxr_set_error_writer_fn)dlsym(lib, "hostfxr_set_error_writer");
    hostfxr_initialize_for_dotnet_command_line_fn initialize =
        (hostfxr_initialize_for_dotnet_command_line_fn)dlsym(lib, "hostfxr_initialize_for_dotnet_command_line");
    hostfxr_run_app_fn run_app = (hostfxr_run_app_fn)dlsym(lib, "hostfxr_run_app");
    hostfxr_close_fn close_context = (hostfxr_close_fn)dlsym(lib, "hostfxr_close");
    hostfxr_set_runtime_property_value_fn set_property = (hostfxr_set_runtime_property_value_fn)dlsym(lib, "hostfxr_set_runtime_property_value");
    if (!set_error_writer || !initialize || !run_app || !close_context || !set_property)
        return fail(1, FXR_NAME " is too old (no hostfxr_initialize_for_dotnet_command_line)", fxr);

    /* The app's command line: the dll, then this process's arguments, unchanged. */
    const char **args = calloc((size_t)(argc > 0 ? argc : 1) + 1, sizeof *args);
    if (args == NULL) return fail(1, "out of memory", NULL);
    args[0] = app;
    for (int i = 1; i < argc; i++) args[i] = argv[i];

    set_error_writer(collect_error);
    struct hostfxr_initialize_parameters parameters = { sizeof parameters, exe, root };
    hostfxr_handle context = NULL;
    int rc = initialize(argc > 0 ? argc : 1, args, &parameters, &context);
    if (rc < 0 || context == NULL)
    {
        if (context) close_context(context);
        return fail(rc, "the .NET runtime could not be initialized", app);
    }
    /* Low memory: Workstation GC over the runtimeconfig's Server GC (a DOTNET_gcServer in the
     * environment still wins, as the runtime reads it first). */
    int workstation = wants_workstation_gc(argc, argv);
    if (workstation)
    {
        rc = set_property(context, "System.GC.Server", "false");
        if (rc < 0)
        {
            close_context(context);
            return fail(rc, "the garbage collection option could not be set", NULL);
        }
    }
#ifndef __APPLE__
    /* Server GC's threads pinned one to each logical processor, or not (System.GC.NoAffinitize),
     * as the GC thread pinning option says, as host.c does on Windows (#183, crash-repo #2): auto
     * pins except on a hybrid CPU, on always pins, off never does. A DOTNET_GCNoAffinitize in the
     * environment still wins. The choice and the CPU's note go to the log's gc config line
     * (GcMode.PinningNote). */
    if (!workstation)
    {
        static char what[96];
        int hybrid = cpu_is_hybrid(what, sizeof what);
        const char *pin = gc_pinning(argc, argv);
        set_property(context, "OniMoono.GcCpu", what);
        set_property(context, "OniMoono.GcPinning", pin);
        int unpin = strcmp(pin, "off") == 0 || (strcmp(pin, "auto") == 0 && hybrid);
        set_property(context, "System.GC.NoAffinitize", unpin ? "true" : "false");
    }
#endif
    /* The app's exit code; or a hosting status (0x8000808x) with hostfxr's reasons when the
     * runtime itself could not start (the app writes its own errors to Player.log). */
    rc = run_app(context);
    crash_exiting(rc);
    close_context(context);
    if (((unsigned)rc & 0xFFFFFF00u) == 0x80008000u && hostfxr_messages[0]) return fail(rc, "the .NET runtime could not start", app);
    return rc;
}
