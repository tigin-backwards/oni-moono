/* OniMoonoHost.dll, the Windows player's native host (ARCHITECTURE §2, "The Windows executable"),
 * which OniMoono.exe (stub.c, the same in every release) loads from its own folder and calls
 * (moono_host_main) with its arguments.
 *
 * In place of the .NET SDK's apphost, for one reason: the GPU drivers of hybrid-graphics laptops
 * read two exported variables from the process's main executable (stub.c), and the SDK's apphost
 * cannot export data.
 *
 * Otherwise it does what the apphost does, the documented way (dotnet/runtime,
 * docs/design/features/native-hosting.md): find hostfxr, start OniMoono.dll with this process's
 * arguments, and return its exit code. One thing more: the garbage collection option (GcMode.cs),
 * which the runtime fixes as it starts, set as the runtime property System.GC.Server; and the
 * native crash records (crash.c): a watcher process, started first, that writes what a crash in
 * native code leaves to Player.log and, after a crash, shows the crash window (crash_dialog.cpp),
 * which `--crash-dialog-render` also draws to a PNG without showing it. A self-contained player
 * (setup and releases) has hostfxr.dll beside OniMoono.exe, which the apphost uses first, and so
 * does this; a framework-dependent one (scripts/build-windows.sh) finds the installed .NET through
 * nethost, which looks where the apphost looks (DOTNET_ROOT, the registered install, Program Files).
 *
 * Built by build.cmd with MSVC (static CRT, so nothing beyond Windows itself is needed). */

#define WIN32_LEAN_AND_MEAN
#define NETHOST_USE_AS_STATIC
#include <windows.h>
#include <shlobj.h>
#include <stdlib.h>
#include <wchar.h>
#include <string.h>
#include "nethost.h"
#include "hostfxr.h"
#include "crash.h"
#include "crash_dialog.h"
#include "crash_window.h"
#include "sandbox_blocks.h"

#define APP_DLL L"OniMoono.dll"
#define LONG_PATH 32768

/* What hostfxr reported while starting the app, for the failure message. */
static wchar_t hostfxr_messages[4096];

static void HOSTFXR_CALLTYPE collect_error(const wchar_t *message)
{
    size_t used = wcslen(hostfxr_messages);
    if (used + 2 < _countof(hostfxr_messages))
    {
        wcsncat_s(hostfxr_messages, _countof(hostfxr_messages), message, _TRUNCATE);
        wcsncat_s(hostfxr_messages, _countof(hostfxr_messages), L"\n", _TRUNCATE);
    }
}

/* stderr when the parent redirected it (a pipe or a file: WSL interop, `2> err.txt`). */
static HANDLE startup_stderr = INVALID_HANDLE_VALUE;  /* as started (crash_start's copy), not its pipe */

static HANDLE redirected_stderr(void)
{
    HANDLE handle = startup_stderr != INVALID_HANDLE_VALUE ? startup_stderr : GetStdHandle(STD_ERROR_HANDLE);
    if (handle == NULL || handle == INVALID_HANDLE_VALUE) return NULL;
    DWORD type = GetFileType(handle);
    return type == FILE_TYPE_PIPE || type == FILE_TYPE_DISK ? handle : NULL;
}

static void write_utf8(HANDLE file, const wchar_t *text)
{
    char buffer[16384];
    int length = WideCharToMultiByte(CP_UTF8, 0, text, -1, buffer, sizeof buffer, NULL, NULL);
    DWORD written;
    if (length > 1) WriteFile(file, buffer, (DWORD)(length - 1), &written, NULL);
}

/* Windows' application control (Smart App Control) refused a file the host loads: LoadLibrary's
 * ERROR_SYSTEM_INTEGRITY_POLICY_VIOLATION (4551), or HRESULT 0x800711C7 in hostfxr's reasons
 * (#135). Then the crash window's page for a blocked file, not a message box; 0 when it was
 * something else. */
static int show_blocked(int status, const wchar_t *what, const wchar_t *detail, const wchar_t *log)
{
    static crash_report_t r;
    static char utf8[4096];
    const wchar_t *code = wcsstr(hostfxr_messages, L"0x800711C7");
    if (status == 4551 || (unsigned)status == 0x800711C7u)
        swprintf_s(r.error, _countof(r.error), L"%ls%ls%ls (0x800711C7)", what, detail ? L": " : L"", detail ? detail : L"");
    else if (code)
    {
        /* hostfxr's line that names it: "Failed to load the dll from [PATH], HRESULT: 0x800711C7" */
        const wchar_t *start = code, *end = code;
        while (start > hostfxr_messages && start[-1] != L'\n') start--;
        while (*end && *end != L'\r' && *end != L'\n') end++;
        wcsncpy_s(r.error, _countof(r.error), start, (size_t)(end - start) < _countof(r.error) ? (size_t)(end - start) : _TRUNCATE);
    }
    else return 0;
    WideCharToMultiByte(CP_UTF8, 0, r.error, -1, utf8, sizeof utf8, NULL, NULL);
    if (!cw_blocked_file(utf8, NULL, 0)) return 0;
    r.language = crash_language(NULL);
    r.exit_code = (DWORD)status;
    r.mods = -1;
    r.play_seconds = ~0ull;
    if (log) wcsncpy_s(r.log_path, _countof(r.log_path), log, _TRUNCATE);
    GetLocalTime(&r.crashed);
    r.activate = 1;
    crash_dialog_show(&r);
    return 1;
}

/* The failure, where it is seen: stderr when the parent redirected it (scripts and test runs,
 * whose run homes keep the user's own files out of reach); otherwise, as Steam or Explorer
 * start it, a message box (the crash window for a file Windows blocked) and a line appended to
 * the game's Player.log (the player keeps that as Player-prev.log on its next start). */
static int fail(int status, const wchar_t *what, const wchar_t *detail)
{
    wchar_t message[8192];
    swprintf_s(message, _countof(message), L"Moono could not start: %ls%ls%ls (status 0x%08x)%ls%ls",
               what, detail ? L": " : L"", detail ? detail : L"", (unsigned)status,
               hostfxr_messages[0] ? L"\n\n" : L"", hostfxr_messages);
    wchar_t line[8300];
    swprintf_s(line, _countof(line), L"[OniMoono.exe] %ls\n", message);
    OutputDebugStringW(line);

    HANDLE err = redirected_stderr();
    if (err)
    {
        write_utf8(err, line);
        return status != 0 ? status : 1;
    }
    /* Test runs (ONI_HOST_NO_DIALOG=1): never a message box nor the user's Player.log; the line
     * goes to stderr whatever it is, and to ONI_HOST_MESSAGES' file when that names one. */
    wchar_t quiet[8], messages[MAX_PATH * 2];
    if (GetEnvironmentVariableW(L"ONI_HOST_NO_DIALOG", quiet, _countof(quiet)) && wcscmp(quiet, L"1") == 0)
    {
        HANDLE std_err = startup_stderr != INVALID_HANDLE_VALUE ? startup_stderr : GetStdHandle(STD_ERROR_HANDLE);
        if (std_err && std_err != INVALID_HANDLE_VALUE) write_utf8(std_err, line);
        if (GetEnvironmentVariableW(L"ONI_HOST_MESSAGES", messages, _countof(messages)))
        {
            HANDLE file = CreateFileW(messages, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
            if (file != INVALID_HANDLE_VALUE)
            {
                write_utf8(file, line);
                CloseHandle(file);
            }
        }
        return status != 0 ? status : 1;
    }
    PWSTR low = NULL;
    static wchar_t log[MAX_PATH * 2];
    if (SUCCEEDED(SHGetKnownFolderPath(&FOLDERID_LocalAppDataLow, 0, NULL, &low)))
    {
        swprintf_s(log, _countof(log), L"%ls\\Klei\\Oxygen Not Included\\Player.log", low);
        HANDLE file = CreateFileW(log, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
        if (file != INVALID_HANDLE_VALUE)
        {
            write_utf8(file, line);
            CloseHandle(file);
        }
        CoTaskMemFree(low);
    }

    if (!show_blocked(status, what, detail, log[0] ? log : NULL)) MessageBoxW(NULL, message, L"Moono", MB_OK | MB_ICONERROR);
    return status != 0 ? status : 1;
}

/* Whether the CPU is hybrid (Intel's P and E cores and the like): its cores report more than one
 * efficiency class (GetLogicalProcessorInformationEx, RelationProcessorCore). `what` gets a note
 * for the log either way. */
static int cpu_is_hybrid(wchar_t *what, size_t most)
{
    DWORD size = 0;
    GetLogicalProcessorInformationEx(RelationProcessorCore, NULL, &size);
    BYTE *buffer = size ? (BYTE *)HeapAlloc(GetProcessHeap(), 0, size) : NULL;
    if (buffer == NULL || !GetLogicalProcessorInformationEx(RelationProcessorCore, (PSYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX)buffer, &size))
    {
        swprintf_s(what, most, L"cores unknown (error %lu)", GetLastError());
        if (buffer) HeapFree(GetProcessHeap(), 0, buffer);
        return 0;
    }
    unsigned classes = 0; /* a bit per efficiency class seen */
    int cores = 0;
    for (DWORD at = 0; at < size;)
    {
        PSYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX info = (PSYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX)(buffer + at);
        if (info->Size == 0) break;
        if (info->Relationship == RelationProcessorCore)
        {
            classes |= 1u << (info->Processor.EfficiencyClass & 31);
            cores++;
        }
        at += info->Size;
    }
    HeapFree(GetProcessHeap(), 0, buffer);
    int count = 0;
    for (unsigned c = classes; c; c &= c - 1) count++;
    swprintf_s(what, most, L"%d cores in %d efficiency class%ls", cores, count, count == 1 ? L"" : L"es");
    return count > 1;
}

/* The settings file's text, read once, for the options OniMoono.exe applies before the runtime
 * starts (wants_workstation_gc, gc_pinning); NULL when there is none. As the player reads it:
 * `<persistent data path>\oni-moono\settings.json` (PlayerSettings.cs), the persistent data path
 * being Unity's, LocalLow\Klei\Oxygen Not Included (`--run-home DIR`: DIR\AppData\LocalLow). */
static const char *settings_text(int argc, wchar_t **argv)
{
    static int read_once;
    static char text[65536];
    static const char *result;
    if (read_once) return result;
    read_once = 1;
    const wchar_t *run_home = NULL;
    for (int i = 1; i + 1 < argc; i++)
        if (wcscmp(argv[i], L"--run-home") == 0) run_home = argv[i + 1];

    static wchar_t path[LONG_PATH];
    static wchar_t sandbox_low[LONG_PATH];
    if (run_home)
    {
        static wchar_t full[LONG_PATH];
        if (_wfullpath(full, run_home, LONG_PATH) == NULL) return NULL;
        swprintf_s(path, LONG_PATH, L"%ls\\AppData\\LocalLow", full);
    }
    /* The game in the sandbox (Sandbox/SandboxLauncher.cs) can't look up LocalLow; its launcher
     * passes the folder. */
    else if (GetEnvironmentVariableW(L"ONI_MOONO_LOCALLOW", sandbox_low, LONG_PATH))
        swprintf_s(path, LONG_PATH, L"%ls", sandbox_low);
    else
    {
        PWSTR low = NULL;
        if (FAILED(SHGetKnownFolderPath(&FOLDERID_LocalAppDataLow, 0, NULL, &low))) return NULL;
        swprintf_s(path, LONG_PATH, L"%ls", low);
        CoTaskMemFree(low);
    }
    wcscat_s(path, LONG_PATH, L"\\Klei\\Oxygen Not Included\\oni-moono\\settings.json");

    HANDLE file = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
    if (file == INVALID_HANDLE_VALUE) return NULL;
    DWORD read = 0;
    BOOL ok = ReadFile(file, text, sizeof text - 1, &read, NULL);
    CloseHandle(file);
    if (!ok) return NULL;
    text[read] = 0;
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
static const wchar_t *last_option(int argc, wchar_t **argv, const wchar_t *name)
{
    const wchar_t *value = NULL;
    for (int i = 1; i + 1 < argc; i++)
        if (wcscmp(argv[i], name) == 0) value = argv[i + 1];
    return value;
}

/* The garbage collection option (GcMode.cs, docs/TWEAKS.md): true for low-memory (Workstation GC).
 * As the player reads it: the last `--gc VALUE` on the command line, else the settings file's
 * "gc"; when the two read differently, the log's `gc:` line shows it. */
static int wants_workstation_gc(int argc, wchar_t **argv)
{
    const wchar_t *gc = last_option(argc, argv, L"--gc");
    if (gc) return wcscmp(gc, L"low-memory") == 0;
    const char *value = settings_value(settings_text(argc, argv), "\"gc\"");
    return value != NULL && strncmp(value, "low-memory\"", 11) == 0;
}

/* The GC thread pinning option (GcMode.cs, docs/TWEAKS.md): L"auto", L"on" or L"off". As the
 * player reads it: the last `--gc-pinning VALUE` on the command line, else the settings file's
 * "gcPinning", else auto; the log's `gc config:` line names it. */
static const wchar_t *gc_pinning(int argc, wchar_t **argv)
{
    const wchar_t *pin = last_option(argc, argv, L"--gc-pinning");
    if (pin) return wcscmp(pin, L"on") == 0 ? L"on" : wcscmp(pin, L"off") == 0 ? L"off" : L"auto";
    const char *value = settings_value(settings_text(argc, argv), "\"gcPinning\"");
    if (value != NULL && strncmp(value, "on\"", 3) == 0) return L"on";
    if (value != NULL && strncmp(value, "off\"", 4) == 0) return L"off";
    return L"auto";
}

/* The versioned install (docs/INSTALL-MODES.md, src/OniMoono.Host/Install): ROOT\OniMoono.exe is
 * the entry point, with ROOT\OniMoonoHost.dll (this) and ROOT\player\VERSION\ folders beside it;
 * it starts the version ROOT\state\current names (else the newest), with ONI_MOONO_INSTALL_ROOT
 * set. Started from a source folder (a Workshop item: moono.json and windows-x64\player beside
 * it), it copies that player to ROOT\player\.bootstrap-PID and starts the copy with
 * ONI_MOONO_INSTALL_SOURCE set, which installs the version for the game and asks for it; the
 * source folder itself never runs.
 * The player's exit code SWITCH_EXIT, with ROOT\state\switch written, asks for the version
 * state\current names now: this starts ROOT\OniMoono.exe again with the same arguments. */
#define SWITCH_EXIT 77

static int is_dir(const wchar_t *path)
{
    DWORD a = GetFileAttributesW(path);
    return a != INVALID_FILE_ATTRIBUTES && (a & FILE_ATTRIBUTE_DIRECTORY) != 0;
}

static int is_file(const wchar_t *path)
{
    DWORD a = GetFileAttributesW(path);
    return a != INVALID_FILE_ATTRIBUTES && (a & FILE_ATTRIBUTE_DIRECTORY) == 0;
}

/* A version folder's name: letters, digits, dots and dashes, not starting with a dot. */
static int is_version_name(const wchar_t *name)
{
    if (name[0] == 0 || name[0] == L'.' || wcslen(name) > 64) return 0;
    for (const wchar_t *c = name; *c; c++)
        if (!((*c >= L'0' && *c <= L'9') || (*c >= L'a' && *c <= L'z') || (*c >= L'A' && *c <= L'Z') || *c == L'.' || *c == L'-')) return 0;
    return 1;
}

/* ROOT\state\current's version, else the newest version folder by name; 0 when none. */
static int pick_version(const wchar_t *root, wchar_t *version, size_t size)
{
    wchar_t path[MAX_PATH * 2];
    version[0] = 0;
    swprintf_s(path, _countof(path), L"%ls\\state\\current", root);
    HANDLE file = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
    if (file != INVALID_HANDLE_VALUE)
    {
        char text[80];
        DWORD read = 0;
        if (ReadFile(file, text, sizeof text - 1, &read, NULL))
        {
            text[read] = 0;
            size_t n = 0;
            for (DWORD i = 0; i < read && n + 1 < size && text[i] != '\r' && text[i] != '\n'; i++) version[n++] = (wchar_t)(unsigned char)text[i];
            version[n] = 0;
        }
        CloseHandle(file);
        swprintf_s(path, _countof(path), L"%ls\\player\\%ls\\OniMoono.dll", root, version);
        if (is_version_name(version) && is_file(path)) return 1;
        version[0] = 0;
    }
    swprintf_s(path, _countof(path), L"%ls\\player\\*", root);
    WIN32_FIND_DATAW found;
    HANDLE find = FindFirstFileW(path, &found);
    if (find == INVALID_HANDLE_VALUE) return 0;
    do
    {
        if ((found.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) && is_version_name(found.cFileName) && wcscmp(found.cFileName, version) > 0)
            wcscpy_s(version, size, found.cFileName);
    } while (FindNextFileW(find, &found));
    FindClose(find);
    return version[0] != 0;
}

/* Copies the folder `from` into `to` (made), every file and folder in it; 0 on a failure. */
static int copy_tree(const wchar_t *from, const wchar_t *to)
{
    if (!CreateDirectoryW(to, NULL) && GetLastError() != ERROR_ALREADY_EXISTS) return 0;
    wchar_t *a = (wchar_t *)HeapAlloc(GetProcessHeap(), 0, sizeof(wchar_t) * LONG_PATH * 2);
    if (a == NULL) return 0;
    wchar_t *b = a + LONG_PATH;
    swprintf_s(a, LONG_PATH, L"%ls\\*", from);
    WIN32_FIND_DATAW found;
    HANDLE find = FindFirstFileW(a, &found);
    int ok = find != INVALID_HANDLE_VALUE;
    if (ok)
    {
        do
        {
            if (wcscmp(found.cFileName, L".") == 0 || wcscmp(found.cFileName, L"..") == 0) continue;
            swprintf_s(a, LONG_PATH, L"%ls\\%ls", from, found.cFileName);
            swprintf_s(b, LONG_PATH, L"%ls\\%ls", to, found.cFileName);
            ok = (found.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) ? copy_tree(a, b) : CopyFileW(a, b, FALSE) != 0;
        } while (ok && FindNextFileW(find, &found));
        FindClose(find);
    }
    HeapFree(GetProcessHeap(), 0, a);
    return ok;
}

/* ROOT\state\switch, deleted when there: the player asked for another version. */
static int take_switch(const wchar_t *root)
{
    wchar_t path[MAX_PATH * 2];
    swprintf_s(path, _countof(path), L"%ls\\state\\switch", root);
    if (!is_file(path)) return 0;
    DeleteFileW(path);
    return 1;
}

/* ROOT\OniMoono.exe started with this process's arguments; waited for, its exit code, when
 * `wait` (Steam or a shortcut started this, and waits on this process), else 0 at once (a start
 * from the Workshop folder: its bootstrap copy is then free to be removed). */
static int start_entry(const wchar_t *root, int wait)
{
    wchar_t count[16];
    int switches = GetEnvironmentVariableW(L"ONI_MOONO_SWITCHES", count, _countof(count)) ? _wtoi(count) : 0;
    if (switches >= 3) return fail(1, L"the installed versions keep asking for each other", root);
    swprintf_s(count, _countof(count), L"%d", switches + 1);
    SetEnvironmentVariableW(L"ONI_MOONO_SWITCHES", count);

    /* The arguments: the command line after its first word, the executable, as Windows
     * splits it (quoted, or up to the first space or tab). */
    const wchar_t *rest = GetCommandLineW();
    if (*rest == L'"') { rest++; while (*rest && *rest != L'"') rest++; if (*rest) rest++; }
    else while (*rest && *rest != L' ' && *rest != L'\t') rest++;
    size_t length = wcslen(root) + wcslen(rest) + 32;
    wchar_t *line = (wchar_t *)HeapAlloc(GetProcessHeap(), 0, sizeof(wchar_t) * length);
    if (line == NULL) return fail(1, L"out of memory", NULL);
    swprintf_s(line, length, L"\"%ls\\OniMoono.exe\"%ls", root, rest);
    /* It inherits only the stdout and stderr this process was started with, when they are a
     * pipe or a file (scripts, test runs): stderr is the crash watcher's pipe by now, which must
     * see this process's end, not the child's. */
    HANDLE handles[2];
    int n = 0;
    HANDLE out = GetStdHandle(STD_OUTPUT_HANDLE), err = redirected_stderr();
    HANDLE out_copy = NULL, err_copy = NULL;
    if (out && out != INVALID_HANDLE_VALUE && (GetFileType(out) == FILE_TYPE_PIPE || GetFileType(out) == FILE_TYPE_DISK)
        && DuplicateHandle(GetCurrentProcess(), out, GetCurrentProcess(), &out_copy, 0, TRUE, DUPLICATE_SAME_ACCESS)) handles[n++] = out_copy;
    if (err && DuplicateHandle(GetCurrentProcess(), err, GetCurrentProcess(), &err_copy, 0, TRUE, DUPLICATE_SAME_ACCESS)) handles[n++] = err_copy;
    static BYTE attributes[256];
    SIZE_T size = 0;
    InitializeProcThreadAttributeList(NULL, 1, 0, &size);
    STARTUPINFOEXW startup = { 0 };
    startup.StartupInfo.cb = sizeof startup;
    BOOL listed = FALSE;
    if (n > 0 && size <= sizeof attributes)
    {
        startup.lpAttributeList = (LPPROC_THREAD_ATTRIBUTE_LIST)attributes;
        listed = InitializeProcThreadAttributeList(startup.lpAttributeList, 1, 0, &size)
            && UpdateProcThreadAttribute(startup.lpAttributeList, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handles, n * sizeof(HANDLE), NULL, NULL);
        if (listed)
        {
            startup.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
            startup.StartupInfo.hStdOutput = out_copy;
            startup.StartupInfo.hStdError = err_copy;
        }
    }
    PROCESS_INFORMATION process;
    BOOL started = CreateProcessW(NULL, line, NULL, NULL, listed, listed ? EXTENDED_STARTUPINFO_PRESENT : 0, NULL, NULL, &startup.StartupInfo, &process);
    DWORD error = GetLastError();
    if (listed) DeleteProcThreadAttributeList(startup.lpAttributeList);
    if (out_copy) CloseHandle(out_copy);
    if (err_copy) CloseHandle(err_copy);
    if (!started) return fail((int)error, L"the installed entry point could not be started", line);
    DWORD code = 0;
    if (wait)
    {
        WaitForSingleObject(process.hProcess, INFINITE);
        code = 1;
        GetExitCodeProcess(process.hProcess, &code);
    }
    CloseHandle(process.hThread);
    CloseHandle(process.hProcess);
    HeapFree(GetProcessHeap(), 0, line);
    return (int)code;
}

/* OniMoono.exe's call (stub.c): `exe_module` its module, `argc` and `argv` its arguments as its C runtime
 * split them; the process's exit code. Its signature is the stub's contract: never changed. */
__declspec(dllexport) int moono_host_main(HINSTANCE exe_module, int argc, wchar_t **argv)
{
    (void)exe_module;
    if (argc >= 2 && wcscmp(argv[1], L"--crash-watch") == 0) return crash_watch(argc, argv);
    if (argc >= 2 && wcscmp(argv[1], L"--crash-dialog-render") == 0) return crash_dialog_render(argc, argv);
    /* ONI_AFFINITY=HEXMASK (tests of small machines): the logical processors this process may
       run on, set before the runtime starts so that it counts only those (its processor
       count, the GC's heaps, every pool sized by them). */
    wchar_t affinity[32];
    if (GetEnvironmentVariableW(L"ONI_AFFINITY", affinity, _countof(affinity)))
    {
        DWORD_PTR mask = (DWORD_PTR)_wcstoui64(affinity, NULL, 16);
        if (mask) SetProcessAffinityMask(GetCurrentProcess(), mask);
    }
    static wchar_t exe[LONG_PATH], dir[LONG_PATH], app[LONG_PATH], fxr[LONG_PATH];
    DWORD length = GetModuleFileNameW(NULL, exe, LONG_PATH);
    if (length == 0 || length >= LONG_PATH) return fail((int)GetLastError(), L"the executable's own path is unknown", NULL);
    /* ROOT\Restarter.exe beside the versioned install's entry point is a copy of OniMoono.exe
     * (Entry.cs): the game's App.Restart starts Restarter.exe from the folder of the process's
     * executable, which for a player started through the entry point is ROOT. It runs the
     * Restarter of the version ROOT\state\current names (player\VERSION\Restarter.dll) with
     * this process's arguments, as that version's Restarter.exe would, without crash records. */
    const wchar_t *name = wcsrchr(exe, L'\\');
    int restarter = name != NULL && _wcsicmp(name + 1, L"Restarter.exe") == 0;
    if (!restarter) startup_stderr = crash_start(exe);
    wcscpy_s(dir, LONG_PATH, exe);
    wchar_t *slash = wcsrchr(dir, L'\\');
    if (slash == NULL) return fail(1, L"the executable's own path is unknown", exe);
    *slash = 0;
    swprintf_s(app, LONG_PATH, L"%ls\\%ls", dir, APP_DLL);
    /* The versioned install's entry point, or a start from a source folder (see SWITCH_EXIT). */
    static wchar_t root[LONG_PATH];
    int versioned = 0, bootstrap = 0;
    if (restarter)
    {
        static wchar_t probe[LONG_PATH];
        wchar_t version[80];
        swprintf_s(probe, LONG_PATH, L"%ls\\player", dir);
        if (!is_dir(probe) || !pick_version(dir, version, _countof(version))) return fail(1, L"no version of Moono is installed beside this Restarter", dir);
        swprintf_s(probe, LONG_PATH, L"%ls\\player\\%ls", dir, version);
        wcscpy_s(dir, LONG_PATH, probe);
        swprintf_s(app, LONG_PATH, L"%ls\\Restarter.dll", dir);
    }
    else if (!is_file(app))
    {
        static wchar_t probe[LONG_PATH], source[LONG_PATH];
        swprintf_s(probe, LONG_PATH, L"%ls\\player", dir);
        if (is_dir(probe))
        {
            wcscpy_s(root, LONG_PATH, dir);
            swprintf_s(probe, LONG_PATH, L"%ls\\OniMoono.exe.old", root);
            DeleteFileW(probe);
            swprintf_s(probe, LONG_PATH, L"%ls\\Restarter.exe.old", root);
            DeleteFileW(probe);
            swprintf_s(probe, LONG_PATH, L"%ls\\OniMoonoHost.dll.old", root);
            DeleteFileW(probe);
            wchar_t version[80];
            if (!pick_version(root, version, _countof(version))) return fail(1, L"no version of Moono is installed here; start it once from its Workshop folder", root);
            swprintf_s(dir, LONG_PATH, L"%ls\\player\\%ls", root, version);
            /* Its source folder is state\\source from now on, not a bootstrap's. */
            SetEnvironmentVariableW(L"ONI_MOONO_INSTALL_SOURCE", NULL);
            versioned = 1;
        }
        else
        {
            swprintf_s(probe, LONG_PATH, L"%ls\\windows-x64\\player\\%ls", dir, APP_DLL);
            swprintf_s(source, LONG_PATH, L"%ls\\moono.json", dir);
            if (is_file(probe) && is_file(source))
            {
                wcscpy_s(source, LONG_PATH, dir);
                if (!GetEnvironmentVariableW(L"ONI_MOONO_INSTALL_ROOT", root, LONG_PATH))
                {
                    PWSTR local = NULL;
                    if (FAILED(SHGetKnownFolderPath(&FOLDERID_LocalAppData, 0, NULL, &local))) return fail(1, L"the local application data folder is unknown", NULL);
                    swprintf_s(root, LONG_PATH, L"%ls\\oni-moono\\versioned", local);
                    CoTaskMemFree(local);
                }
                SHCreateDirectoryExW(NULL, root, NULL);
                swprintf_s(probe, LONG_PATH, L"%ls\\player", root);
                CreateDirectoryW(probe, NULL);
                swprintf_s(dir, LONG_PATH, L"%ls\\player\\.bootstrap-%lu", root, GetCurrentProcessId());
                swprintf_s(probe, LONG_PATH, L"%ls\\windows-x64\\player", source);
                if (!copy_tree(probe, dir)) return fail((int)GetLastError(), L"the player could not be copied from its Workshop folder", probe);
                SetEnvironmentVariableW(L"ONI_MOONO_INSTALL_SOURCE", source);
                versioned = bootstrap = 1;
            }
        }
        if (versioned)
        {
            SetEnvironmentVariableW(L"ONI_MOONO_INSTALL_ROOT", root);
            swprintf_s(app, LONG_PATH, L"%ls\\%ls", dir, APP_DLL);
        }
    }
    if (GetFileAttributesW(app) == INVALID_FILE_ATTRIBUTES) return fail(1, L"the player is incomplete; reinstall it (run setup again)", app);

    /* hostfxr: the app's own (self-contained), else the installed .NET's. */
    const wchar_t *dotnet_root = NULL;
    swprintf_s(fxr, LONG_PATH, L"%ls\\hostfxr.dll", dir);
    if (GetFileAttributesW(fxr) != INVALID_FILE_ATTRIBUTES) dotnet_root = dir;
    else
    {
        struct get_hostfxr_parameters where = { sizeof where, app, NULL };
        size_t size = LONG_PATH;
        int rc = get_hostfxr_path(fxr, &size, &where);
        if (rc != 0) return fail(rc, L"no .NET runtime was found (hostfxr.dll is neither beside OniMoono.exe nor in an installed .NET 10)", NULL);
    }
    HMODULE lib = LoadLibraryExW(fxr, NULL, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
    if (lib == NULL) return fail((int)GetLastError(), L"hostfxr.dll could not be loaded", fxr);
    hostfxr_set_error_writer_fn set_error_writer = (hostfxr_set_error_writer_fn)GetProcAddress(lib, "hostfxr_set_error_writer");
    hostfxr_initialize_for_dotnet_command_line_fn initialize =
        (hostfxr_initialize_for_dotnet_command_line_fn)GetProcAddress(lib, "hostfxr_initialize_for_dotnet_command_line");
    hostfxr_run_app_fn run_app = (hostfxr_run_app_fn)GetProcAddress(lib, "hostfxr_run_app");
    hostfxr_close_fn close = (hostfxr_close_fn)GetProcAddress(lib, "hostfxr_close");
    hostfxr_set_runtime_property_value_fn set_property =
        (hostfxr_set_runtime_property_value_fn)GetProcAddress(lib, "hostfxr_set_runtime_property_value");
    if (!set_error_writer || !initialize || !run_app || !close || !set_property) return fail(1, L"hostfxr.dll is too old (no hostfxr_initialize_for_dotnet_command_line)", fxr);

    /* The app's command line: the dll, then this process's arguments as the C runtime split
     * them (as the apphost has them), unchanged. */
    const wchar_t **args = (const wchar_t **)HeapAlloc(GetProcessHeap(), 0, sizeof(wchar_t *) * (argc + 1));
    if (args == NULL) return fail(1, L"out of memory", NULL);
    args[0] = app;
    for (int i = 1; i < argc; i++) args[i] = argv[i];
    args[argc > 0 ? argc : 1] = NULL;

    set_error_writer(collect_error);
    struct hostfxr_initialize_parameters parameters = { sizeof parameters, exe, dotnet_root };
    hostfxr_handle context = NULL;
    int rc = initialize(argc > 0 ? argc : 1, args, &parameters, &context);
    if (rc < 0 || context == NULL)
    {
        if (context) close(context);
        return fail(rc, L"the .NET runtime could not be initialized", app);
    }
    /* Low memory: Workstation GC over the runtimeconfig's Server GC (a DOTNET_gcServer in the
     * environment still wins, as the runtime reads it first). */
    int workstation = !restarter && wants_workstation_gc(argc, argv);
    if (workstation)
    {
        rc = set_property(context, L"System.GC.Server", L"false");
        if (rc < 0)
        {
            close(context);
            return fail(rc, L"the garbage collection option could not be set", NULL);
        }
    }
    /* Server GC's threads pinned one to each logical processor, or not (System.GC.NoAffinitize),
     * as the GC thread pinning option says (GcMode.Unpins): auto pins except on a hybrid CPU, on
     * always pins, off never does. Pinned, a collection waits for its slowest thread, and one whose
     * processor is busy, or an E core, holds up every pause (#183, crash-repo #2;
     * docs/research/gc-modes.md, "Pinned GC threads"); elsewhere pinning measured a little
     * faster. A DOTNET_GCNoAffinitize in the environment still wins. The choice and the CPU's
     * note go to the log's gc config line (GcMode.PinningNote). */
    if (!restarter && !workstation)
    {
        static wchar_t what[96];
        int hybrid = cpu_is_hybrid(what, _countof(what));
        const wchar_t *pin = gc_pinning(argc, argv);
        set_property(context, L"OniMoono.GcCpu", what);
        set_property(context, L"OniMoono.GcPinning", pin);
        int unpin = wcscmp(pin, L"off") == 0 || (wcscmp(pin, L"auto") == 0 && hybrid);
        set_property(context, L"System.GC.NoAffinitize", unpin ? L"true" : L"false");
    }
    /* The app's exit code; or a hosting status (0x8000808x) with hostfxr's reasons when the
     * runtime itself could not start (the app writes its own errors to Player.log). */
    rc = run_app(context);
    sandbox_blocks_stop();
    crash_exiting((DWORD)rc);
    close(context);
    if (versioned && rc == SWITCH_EXIT && take_switch(root)) return start_entry(root, !bootstrap);
    if (((unsigned)rc & 0xFFFFFF00u) == 0x80008000u && hostfxr_messages[0]) return fail(rc, L"the .NET runtime could not start", app);
    return rc;
}
