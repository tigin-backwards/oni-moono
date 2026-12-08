/* OniMoono.exe, the Windows player's executable: a stub that stays the same between releases
 * (ARCHITECTURE §2, "The Windows executable").
 *
 * Windows and antivirus software judge an executable by its hash: SmartScreen's and antivirus
 * reputation, and the settings Windows keeps per executable (the graphics preference, firewall
 * rules, antivirus exceptions) start afresh with each new one. So the executable holds only what
 * must be in it, and the native host itself (host.c and the rest: hosting the runtime, the crash
 * records and window, the sandbox's hooks) is OniMoonoHost.dll beside it, which may change in
 * every release. What stays here:
 *
 * - the two exported variables the GPU drivers of hybrid-graphics laptops read from the process's
 *   main executable only (the original OxygenNotIncluded.exe exports both with the value 1, so the
 *   game runs on the discrete GPU; GpuChoice.cs writes them before the OpenGL driver loads: 1 for
 *   the discrete GPU, 0 for the integrated one);
 * - the manifest, the icon and fixed version information (stub.rc);
 * - loading OniMoonoHost.dll by its full path in this executable's own folder (in a Workshop
 *   item's folder: windows-x64\player\ under it; in a versioned install's ROOT without one:
 *   player\VERSION\ under it, the version state\current names), never through the DLL search
 *   path, and calling its moono_host_main with this process's arguments.
 *
 * moono_host_main's signature is this stub's contract with every later OniMoonoHost.dll: change
 * it only with a new export name and a new stub (stub.lock, scripts/stub-lock.py). The same
 * sources built by the same compiler give the same bytes (build-stub.cmd: /Brepro, no paths). */

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdlib.h>
#include <wchar.h>

/* NVIDIA Optimus and AMD PowerXpress: nonzero asks for the high-performance GPU, as the original
 * game's exe exports them. GpuChoice may write them before the driver loads. */
__declspec(dllexport) DWORD NvOptimusEnablement = 1;
__declspec(dllexport) DWORD AmdPowerXpressRequestHighPerformance = 1;

/* host.c: the native host's main, with this executable's module and its arguments as the C
 * runtime split them. */
typedef int (*host_main_fn)(HINSTANCE exe, int argc, wchar_t **argv);

#define HOST_DLL L"OniMoonoHost.dll"
#define LONG_PATH 32768

static wchar_t path[LONG_PATH];
static wchar_t message[LONG_PATH + 512];

/* The failure: on standard error when it is a pipe or a file (scripts, test runs) or with
 * ONI_HOST_NO_DIALOG=1 (test runs: no box on the desktop); else a message box. Exit code 1. */
static int fail(const wchar_t *what, DWORD error)
{
    const wchar_t *why = error == 4551 /* ERROR_SYSTEM_INTEGRITY_POLICY_VIOLATION */ ? L": Windows' application control (Smart App Control) blocked it"
                       : error == 225 /* ERROR_VIRUS_INFECTED */ || error == 226 /* ERROR_VIRUS_DELETED */ ? L": an antivirus blocked it"
                       : L"; reinstall Moono (run setup again)";
    swprintf_s(message, _countof(message), L"Moono could not start: %ls %ls (error %lu)%ls", HOST_DLL, what, error, why);
    wchar_t quiet[8];
    int no_dialog = GetEnvironmentVariableW(L"ONI_HOST_NO_DIALOG", quiet, _countof(quiet)) && wcscmp(quiet, L"1") == 0;
    HANDLE err = GetStdHandle(STD_ERROR_HANDLE);
    DWORD type = err && err != INVALID_HANDLE_VALUE ? GetFileType(err) : FILE_TYPE_UNKNOWN;
    if (no_dialog || type == FILE_TYPE_PIPE || type == FILE_TYPE_DISK)
    {
        static char line[sizeof message];
        int length = WideCharToMultiByte(CP_UTF8, 0, message, -1, line, (int)sizeof line - 2, NULL, NULL);
        if (length > 1 && err && err != INVALID_HANDLE_VALUE)
        {
            DWORD written;
            line[length - 1] = '\n';
            WriteFile(err, "[OniMoono.exe] ", 15, &written, NULL);
            WriteFile(err, line, (DWORD)length, &written, NULL);
        }
    }
    else MessageBoxW(NULL, message, L"Moono", MB_OK | MB_ICONERROR);
    return 1;
}

/* `name` in this executable's folder, loaded by that full path: NULL, and the error, when it is
 * not there or does not load. Its own imports come from System32 alone. */
static HMODULE load(wchar_t *folder_end, const wchar_t *name, DWORD *error)
{
    if (wcscpy_s(folder_end, LONG_PATH - (size_t)(folder_end - path), name) != 0)
    {
        *error = ERROR_FILENAME_EXCED_RANGE;
        return NULL;
    }
    if (GetFileAttributesW(path) == INVALID_FILE_ATTRIBUTES)
    {
        *error = GetLastError();
        return NULL;
    }
    HMODULE module = LoadLibraryExW(path, NULL, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!module) *error = GetLastError();
    return module;
}

/* ROOT\state\current's version (ROOT: this executable's folder, `folder_end` in `path`), as
 * host.c's pick_version reads it: its first line, letters, digits, dots and dashes, not starting
 * with a dot, at most 64 characters; 0 when there is none such. */
static int current_version(wchar_t *folder_end, wchar_t *version, size_t size)
{
    if (wcscpy_s(folder_end, LONG_PATH - (size_t)(folder_end - path), L"state\\current") != 0) return 0;
    HANDLE file = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
    if (file == INVALID_HANDLE_VALUE) return 0;
    char text[80];
    DWORD read = 0;
    BOOL ok = ReadFile(file, text, sizeof text - 1, &read, NULL);
    CloseHandle(file);
    if (!ok) return 0;
    size_t n = 0;
    for (DWORD i = 0; i < read && text[i] != '\r' && text[i] != '\n'; i++)
    {
        char c = text[i];
        if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '.' || c == '-')) return 0;
        if (n + 1 >= size || n >= 64) return 0;
        version[n++] = (wchar_t)c;
    }
    version[n] = 0;
    return n > 0 && version[0] != L'.';
}

int wmain(int argc, wchar_t **argv)
{
    DWORD length = GetModuleFileNameW(NULL, path, LONG_PATH);
    if (length == 0 || length >= LONG_PATH) return fail(L"could not be found (the executable's own path is unknown)", GetLastError());
    wchar_t *slash = wcsrchr(path, L'\\');
    if (!slash) return fail(L"could not be found (the executable's own path is unknown)", ERROR_BAD_PATHNAME);
    DWORD error = 0;
    HMODULE host = load(slash + 1, HOST_DLL, &error);
    /* A Workshop item's folder: its OniMoono.exe at the top, the player in windows-x64\player
     * (no DLL may be at an item's top, which the original game would load as a mod's). */
    if (!host && (error == ERROR_FILE_NOT_FOUND || error == ERROR_PATH_NOT_FOUND))
    {
        DWORD again = 0;
        host = load(slash + 1, L"windows-x64\\player\\" HOST_DLL, &again);
        if (!host && again != ERROR_FILE_NOT_FOUND && again != ERROR_PATH_NOT_FOUND) error = again;
    }
    /* A versioned install's ROOT with no DLL of its own: an entry point from before the stub
     * copies only the new version's OniMoono.exe in. The host of the version state\current
     * names, which puts its DLL in ROOT at its start (Entry.cs). */
    if (!host && (error == ERROR_FILE_NOT_FOUND || error == ERROR_PATH_NOT_FOUND))
    {
        wchar_t version[80];
        if (current_version(slash + 1, version, _countof(version)))
        {
            static wchar_t name[128];
            DWORD again = 0;
            swprintf_s(name, _countof(name), L"player\\%ls\\" HOST_DLL, version);
            host = load(slash + 1, name, &again);
            if (!host && again != ERROR_FILE_NOT_FOUND && again != ERROR_PATH_NOT_FOUND) error = again;
        }
    }
    if (!host) return fail(error == ERROR_FILE_NOT_FOUND || error == ERROR_PATH_NOT_FOUND ? L"is missing beside OniMoono.exe" : L"could not be loaded", error);
    host_main_fn host_main = (host_main_fn)(void *)GetProcAddress(host, "moono_host_main");
    if (!host_main) return fail(L"has no moono_host_main (a damaged or mismatched file)", GetLastError());
    return host_main(GetModuleHandleW(NULL), argc, argv);
}
