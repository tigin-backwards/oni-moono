/* The escape test's native DLL (scripts/sandbox-check-windows.sh escape, case native): a mod's
 * own DLL that calls Windows itself, as the sandbox's block log must tell (docs/SANDBOX.md, "The
 * block log"). probe(DIR) opens DIR\native-dll.txt for writing and starts
 * `cmd.exe /c rem moono-native-dll`, both refused in the sandbox, and returns each call's last
 * error (low word: the file's, high word: the process's), 0 when one was allowed. bench(PATH, N,
 * OUT) times N opens of PATH through this DLL's import of CreateFileW (the sandbox's stand-in) and
 * through kernelbase's own export, found in its export table: OUT[0] and OUT[1], in nanoseconds a
 * call. Built by the check with the Visual Studio C++ build tools (build-marker.cmd). */
#include <windows.h>
#include <string.h>
#include <wchar.h>

__declspec(dllexport) DWORD __stdcall probe(const wchar_t *dir)
{
    wchar_t path[MAX_PATH];
    swprintf_s(path, MAX_PATH, L"%ls\\native-dll.txt", dir);
    DWORD file_error = 0, process_error = 0;
    HANDLE h = CreateFileW(path, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (h == INVALID_HANDLE_VALUE) file_error = GetLastError();
    else { CloseHandle(h); DeleteFileW(path); }
    wchar_t command[] = L"cmd.exe /c rem moono-native-dll";
    STARTUPINFOW si = { sizeof si };
    PROCESS_INFORMATION pi;
    if (!CreateProcessW(NULL, command, NULL, NULL, FALSE, CREATE_NO_WINDOW, NULL, NULL, &si, &pi)) process_error = GetLastError();
    else { CloseHandle(pi.hThread); CloseHandle(pi.hProcess); }
    return (file_error & 0xFFFF) | (process_error << 16);
}

/* An export's address from the module's export table (no GetProcAddress); NULL for a forwarder. */
static FARPROC export_of(HMODULE module, const char *name)
{
    BYTE *b = (BYTE *)module;
    IMAGE_NT_HEADERS64 *nt = (IMAGE_NT_HEADERS64 *)(b + ((IMAGE_DOS_HEADER *)b)->e_lfanew);
    IMAGE_DATA_DIRECTORY dir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_EXPORT];
    IMAGE_EXPORT_DIRECTORY *e = (IMAGE_EXPORT_DIRECTORY *)(b + dir.VirtualAddress);
    DWORD *names = (DWORD *)(b + e->AddressOfNames), *functions = (DWORD *)(b + e->AddressOfFunctions);
    WORD *ordinals = (WORD *)(b + e->AddressOfNameOrdinals);
    for (DWORD i = 0; i < e->NumberOfNames; i++)
    {
        if (strcmp((const char *)(b + names[i]), name) != 0) continue;
        DWORD rva = functions[ordinals[i]];
        if (rva >= dir.VirtualAddress && rva < dir.VirtualAddress + dir.Size) return NULL;
        return (FARPROC)(b + rva);
    }
    return NULL;
}

typedef HANDLE (WINAPI *create_file_t)(LPCWSTR, DWORD, DWORD, LPSECURITY_ATTRIBUTES, DWORD, DWORD, HANDLE);

static double opens(create_file_t open, const wchar_t *path, int n)
{
    LARGE_INTEGER f, a, b;
    QueryPerformanceFrequency(&f);
    QueryPerformanceCounter(&a);
    for (int i = 0; i < n; i++)
    {
        HANDLE h = open(path, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING, 0, NULL);
        if (h != INVALID_HANDLE_VALUE) CloseHandle(h);
    }
    QueryPerformanceCounter(&b);
    return (double)(b.QuadPart - a.QuadPart) * 1e9 / (double)f.QuadPart / n;
}

__declspec(dllexport) void __stdcall bench(const wchar_t *path, int n, double *out)
{
    create_file_t own = (create_file_t)export_of(GetModuleHandleW(L"kernelbase.dll"), "CreateFileW");
    out[0] = out[1] = -1;
    if (!own) return;
    /* Alternated, twice each, so neither gets the warm cache alone. */
    double through = 0, direct = 0;
    for (int round = 0; round < 2; round++)
    {
        through += opens(CreateFileW, path, n);
        direct += opens(own, path, n);
    }
    out[0] = through / 2;
    out[1] = direct / 2;
}
