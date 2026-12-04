/* The sandbox's refusals that native code meets (docs/SANDBOX.md, "The block log";
 * Sandbox/NativeBlocks.cs). In the sandboxed game only, a mod that calls Windows itself (a P/Invoke
 * of its own, or a DLL it ships) is refused by Windows without an exception .NET could see. These
 * hooks see a few of those calls and tell the player (NativeBlocks.Seen) when one was refused and
 * the caller was a mod's.
 *
 * They only look: each calls the function it stands for, with the same arguments, and returns
 * its result unchanged, with the thread's last error (GetLastError, WSAGetLastError) as that
 * function left it. They allow nothing and refuse nothing: Windows' AppContainer decides, as
 * without them. Telling is best-effort: a mod's own code in the process can go around them.
 *
 * How the calls reach them (import address table entries, no code patched, no trampolines):
 *  - coreclr.dll's imports of GetProcAddress and LoadLibraryEx*: the runtime binds every P/Invoke
 *    and NativeLibrary export through them, so a function bound after the install (every mod's
 *    P/Invoke) is handed this file's stand-in instead of Windows' own.
 *  - the import tables of the DLLs loaded from the mods folder, once loaded (a mod's native DLL
 *    and the DLLs it brings beside it).
 * Who called: a return address in a DLL from the mods folder names that DLL; one in no module
 * (JIT-compiled code: a P/Invoke) leaves it to the player, which tells it only when the managed
 * caller is a mod's (frame 0 in a mod's assembly); one in any other module (Windows' own DLLs,
 * the runtime, the game's plugins) is never told: Windows' internal refusals are noise.
 *
 * Never told: on a thread that holds the loader lock (DllMain, a DLL's thread attach or detach),
 * or from inside a report (a call the report makes itself), or after the runtime has ended. The
 * table of Windows' functions is in a page of its own, read-only except while a DLL's functions
 * are looked up. */

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <psapi.h>
#include <intrin.h>
#include <stdlib.h>
#include <string.h>
#include <wchar.h>
#include "sandbox_blocks.h"

#define TARGET_MOST 1024
#define PATH_MOST 520
#define MOD_MODULES_MOST 64
#define HANDLES_MOST 64

/* The functions this file stands in for. The numbers are NativeBlocks.Api's. */
enum
{
    H_CREATE_PROCESS_W, H_CREATE_PROCESS_A, H_WIN_EXEC, H_SHELL_EXECUTE_EX_W, H_SHELL_EXECUTE_W,
    H_CREATE_FILE_W, H_CREATE_FILE_A, H_CONNECT, H_CO_CREATE_INSTANCE, H_REG_OPEN_KEY_EX_W,
    H_REG_CREATE_KEY_EX_W, H_WINHTTP_SEND_REQUEST, H_INTERNET_OPEN_URL_W, H_HTTP_SEND_REQUEST_W,
    H_SOCKET, H_WSA_SOCKET_W,
    /* The way in: no refusal of their own is told. */
    H_GET_PROC_ADDRESS, H_LOAD_LIBRARY_W, H_LOAD_LIBRARY_A, H_LOAD_LIBRARY_EX_W, H_LOAD_LIBRARY_EX_A,
    H_COUNT
};

#define ALIASES 3
typedef struct
{
    const char *name;
    const wchar_t *dlls[ALIASES];  /* where it is exported (a forwarder resolves to the same) */
    FARPROC hook;
    int way_in;                    /* GetProcAddress and LoadLibrary*: the runtime's import too */
} spec_t;

/* In its own page (VirtualAlloc), read-only but while a DLL's functions are looked up. */
typedef struct
{
    FARPROC real[H_COUNT];           /* the function called, the first export found */
    FARPROC alias[H_COUNT][ALIASES]; /* each address it has (kernel32's and kernelbase's) */
    moono_block_seen seen;
    int direct_network;              /* relaxed: a failed HTTP call is not a refusal */
    wchar_t mods[PATH_MOST];
    size_t mods_length;
} table_t;

static table_t *table;
static volatile LONG installed, stopped;
static volatile LONG unresolved = H_COUNT;
static SRWLOCK resolve_lock = SRWLOCK_INIT;

/* The modules GetProcAddress was asked about, each looked up once (resolve_new). */
static HMODULE asked[HANDLES_MOST];
static volatile LONG asked_count;

/* The DLLs from the mods folder whose imports point here. */
typedef struct { BYTE *base; SIZE_T size; wchar_t path[PATH_MOST]; } mod_module_t;
static mod_module_t mod_modules[MOD_MODULES_MOST];
static int mod_module_count;
static SRWLOCK mods_lock = SRWLOCK_INIT;

/* A report in progress on this thread: what it calls is not told again. */
static __declspec(thread) int busy;

typedef LONG (NTAPI *nt_query_key_t)(HANDLE, int, void *, ULONG, ULONG *);

#define REAL(id, type) ((type)table->real[id])

/* ---- who called ------------------------------------------------------------------------------ */

/* This thread holds the loader lock (PEB.LoaderLock, at 0x110 in the x64 PEB): DllMain or a
 * DLL's thread attach or detach. */
static int loader_lock_mine(void)
{
    BYTE *peb = (BYTE *)__readgsqword(0x60);
    RTL_CRITICAL_SECTION *lock = *(RTL_CRITICAL_SECTION **)(peb + 0x110);
    return lock && (DWORD)(ULONG_PTR)lock->OwningThread == GetCurrentThreadId();
}

static int under_mods(const wchar_t *path)
{
    size_t n = table->mods_length;
    if (n == 0 || wcslen(path) <= n) return 0;
    if (path[n] != L'\\' && path[n] != L'/') return 0;
    return CompareStringOrdinal(path, (int)n, table->mods, (int)n, TRUE) == CSTR_EQUAL;
}

/* The mods-folder DLL `at` is in: its path and the offset, or 0. The module there now must still
 * be that DLL (one freed and another loaded at its address is not the mod's). */
static int mod_module_of(void *at, wchar_t *path, size_t *offset)
{
    int found = 0;
    AcquireSRWLockShared(&mods_lock);
    for (int i = 0; i < mod_module_count; i++)
    {
        mod_module_t *m = &mod_modules[i];
        if ((BYTE *)at >= m->base && (BYTE *)at < m->base + m->size)
        {
            wcscpy_s(path, PATH_MOST, m->path);
            *offset = (size_t)((BYTE *)at - m->base);
            found = 1;
            break;
        }
    }
    ReleaseSRWLockShared(&mods_lock);
    if (!found) return 0;
    HMODULE now = NULL;
    wchar_t now_path[PATH_MOST];
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCWSTR)at, &now)) return 0;
    DWORD length = GetModuleFileNameW(now, now_path, PATH_MOST);
    return length > 0 && length < PATH_MOST && CompareStringOrdinal(now_path, -1, path, -1, TRUE) == CSTR_EQUAL;
}

/* One refused call: told to the player when a mod made it. `called_from` is the hook's return
 * address. The thread's last error is the caller's again afterwards. */
static void seen(int api, const wchar_t *target, DWORD error, void *called_from)
{
    if (busy || stopped || !table || !table->seen || loader_lock_mine()) return;
    DWORD last = GetLastError();
    busy = 1;
    wchar_t path[PATH_MOST];
    size_t offset = 0;
    void *base = NULL;
    if (mod_module_of(called_from, path, &offset)) table->seen(api, target, error, path, offset);
    /* In no module: JIT-compiled code, a P/Invoke; the player looks at its managed caller. In any
     * other module (Windows', the runtime's, the game's): never told. */
    else if (!RtlPcToFileHeader(called_from, &base)) table->seen(api, target, error, NULL, 0);
    busy = 0;
    SetLastError(last);
}

/* ---- the table ------------------------------------------------------------------------------- */

static int match(FARPROC p)
{
    if (!p) return -1;
    for (int i = 0; i < H_COUNT; i++)
        for (int k = 0; k < ALIASES; k++)
            if (table->alias[i][k] == p) return i;
    return -1;
}

static const spec_t *specs(void);

/* Looks up the functions of the DLLs loaded since: each DLL is looked up when it is loaded, as
 * GetModuleHandle finds it (it loads nothing). */
static void resolve_loaded(void)
{
    if (unresolved == 0) return;
    const spec_t *s = specs();
    /* Nothing new loaded: the page stays as it is. */
    int any = 0;
    for (int i = 0; i < H_COUNT && !any; i++)
        for (int d = 0; d < ALIASES && s[i].dlls[d] && !table->real[i]; d++)
            if (GetModuleHandleW(s[i].dlls[d])) { any = 1; break; }
    if (!any) return;
    AcquireSRWLockExclusive(&resolve_lock);
    DWORD old;
    if (VirtualProtect(table, sizeof *table, PAGE_READWRITE, &old))
    {
        for (int i = 0; i < H_COUNT; i++)
        {
            for (int d = 0; d < ALIASES && s[i].dlls[d]; d++)
            {
                HMODULE h = GetModuleHandleW(s[i].dlls[d]);
                FARPROC p = h ? GetProcAddress(h, s[i].name) : NULL;
                if (!p) continue;
                /* The function to call first, then the address that hands out its stand-in. */
                if (!table->real[i])
                {
                    table->real[i] = p;
                    InterlockedDecrement(&unresolved);
                }
                int k = 0;
                while (k < ALIASES && table->alias[i][k] && table->alias[i][k] != p) k++;
                if (k < ALIASES && !table->alias[i][k]) table->alias[i][k] = p;
            }
        }
        VirtualProtect(table, sizeof *table, PAGE_READONLY, &old);
    }
    ReleaseSRWLockExclusive(&resolve_lock);
}

/* GetProcAddress of a module not asked about before: its functions looked up, once. */
static void resolve_new(HMODULE module)
{
    LONG n = asked_count;
    /* Past HANDLES_MOST modules, a DLL loaded later is looked up when it loads (loaded) only. */
    if (n >= HANDLES_MOST) return;
    for (LONG i = 0; i < n; i++)
        if (asked[i] == module) return;
    resolve_loaded();
    LONG at = InterlockedIncrement(&asked_count) - 1;
    if (at < HANDLES_MOST) asked[at] = module;
}

/* Points the import table entries of `base` that hold one of Windows' functions here at this
 * file's stand-in (`way_in_only`: GetProcAddress and LoadLibrary* only). Each entry is made
 * writable for the write and put back as it was. */
static int patch_imports(BYTE *base, SIZE_T size, int way_in_only)
{
    if (size < sizeof(IMAGE_DOS_HEADER)) return 0;
    IMAGE_DOS_HEADER *dos = (IMAGE_DOS_HEADER *)base;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE || dos->e_lfanew <= 0 || (SIZE_T)dos->e_lfanew + sizeof(IMAGE_NT_HEADERS64) > size) return 0;
    IMAGE_NT_HEADERS64 *nt = (IMAGE_NT_HEADERS64 *)(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE || nt->OptionalHeader.Magic != IMAGE_NT_OPTIONAL_HDR64_MAGIC) return 0;
    IMAGE_DATA_DIRECTORY dir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (dir.VirtualAddress == 0 || (SIZE_T)dir.VirtualAddress + sizeof(IMAGE_IMPORT_DESCRIPTOR) > size) return 0;
    const spec_t *s = specs();
    int count = 0;
    for (IMAGE_IMPORT_DESCRIPTOR *d = (IMAGE_IMPORT_DESCRIPTOR *)(base + dir.VirtualAddress);
         (BYTE *)(d + 1) <= base + size && d->Name != 0; d++)
    {
        if (d->FirstThunk == 0 || d->FirstThunk >= size) continue;
        for (FARPROC *slot = (FARPROC *)(base + d->FirstThunk); (BYTE *)(slot + 1) <= base + size && *slot; slot++)
        {
            int i = match(*slot);
            if (i < 0 || !s[i].hook || (way_in_only && !s[i].way_in)) continue;
            DWORD old;
            if (!VirtualProtect(slot, sizeof *slot, PAGE_READWRITE, &old)) continue;
            *slot = s[i].hook;
            VirtualProtect(slot, sizeof *slot, old, &old);
            count++;
        }
    }
    return count;
}

/* After a DLL loaded from the mods folder: every DLL from there (it and those it brought) points
 * its imports here. Their names are read before mods_lock is taken (GetModuleFileName takes the
 * loader lock; nothing waits on the loader lock while holding mods_lock). */
typedef struct
{
    HMODULE modules[1024];
    MODULEINFO info[MOD_MODULES_MOST];
    wchar_t names[MOD_MODULES_MOST][PATH_MOST];
} scratch_t;

static void patch_mod_modules(void)
{
    scratch_t *x = (scratch_t *)HeapAlloc(GetProcessHeap(), 0, sizeof(scratch_t));
    if (!x) return;
    DWORD bytes = 0;
    if (!K32EnumProcessModules(GetCurrentProcess(), x->modules, sizeof x->modules, &bytes)) bytes = 0;
    DWORD n = bytes / sizeof(HMODULE);
    if (n > _countof(x->modules)) n = _countof(x->modules);
    int found = 0;
    for (DWORD i = 0; i < n && found < MOD_MODULES_MOST; i++)
    {
        DWORD length = GetModuleFileNameW(x->modules[i], x->names[found], PATH_MOST);
        if (length == 0 || length >= PATH_MOST || !under_mods(x->names[found])) continue;
        if (!K32GetModuleInformation(GetCurrentProcess(), x->modules[i], &x->info[found], sizeof x->info[0])) continue;
        found++;
    }
    AcquireSRWLockExclusive(&mods_lock);
    for (int i = 0; i < found; i++)
    {
        BYTE *base = (BYTE *)x->info[i].lpBaseOfDll;
        int at = 0;
        while (at < mod_module_count && mod_modules[at].base != base) at++;
        if (at == mod_module_count)
        {
            if (mod_module_count == MOD_MODULES_MOST) continue;
            mod_module_count++;
        }
        mod_modules[at].base = base;
        mod_modules[at].size = x->info[i].SizeOfImage;
        wcscpy_s(mod_modules[at].path, PATH_MOST, x->names[i]);
        patch_imports(base, x->info[i].SizeOfImage, 0);
    }
    ReleaseSRWLockExclusive(&mods_lock);
    HeapFree(GetProcessHeap(), 0, x);
}

static void loaded(HMODULE module, DWORD flags)
{
    if (!module || stopped || loader_lock_mine()) return;
    /* A data file or a resource is no code. */
    if (flags & (LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_DATAFILE_EXCLUSIVE | LOAD_LIBRARY_AS_IMAGE_RESOURCE)) return;
    if (((ULONG_PTR)module & 3) != 0) return;
    DWORD last = GetLastError();
    resolve_loaded();
    wchar_t path[PATH_MOST];
    DWORD length = GetModuleFileNameW(module, path, PATH_MOST);
    if (length > 0 && length < PATH_MOST && under_mods(path)) patch_mod_modules();
    SetLastError(last);
}

/* ---- targets --------------------------------------------------------------------------------- */

static void copy_wide(wchar_t *out, const wchar_t *text)
{
    out[0] = 0;
    if (!text) return;
    __try { wcsncpy_s(out, TARGET_MOST, text, _TRUNCATE); }
    __except (EXCEPTION_EXECUTE_HANDLER) { wcscpy_s(out, TARGET_MOST, L"(unreadable)"); }
}

static void copy_ansi(wchar_t *out, const char *text)
{
    out[0] = 0;
    if (!text) return;
    __try
    {
        int n = (int)strnlen(text, TARGET_MOST - 1);
        int w = MultiByteToWideChar(CP_ACP, 0, text, n, out, TARGET_MOST - 1);
        out[w > 0 ? w : 0] = 0;
    }
    __except (EXCEPTION_EXECUTE_HANDLER) { wcscpy_s(out, TARGET_MOST, L"(unreadable)"); }
}

static void append(wchar_t *out, const wchar_t *more)
{
    if (more && *more) wcsncat_s(out, TARGET_MOST, more, _TRUNCATE);
}

/* ---- the stand-ins --------------------------------------------------------------------------- */

typedef BOOL (WINAPI *create_process_w_t)(LPCWSTR, LPWSTR, LPSECURITY_ATTRIBUTES, LPSECURITY_ATTRIBUTES, BOOL, DWORD, LPVOID, LPCWSTR, LPSTARTUPINFOW, LPPROCESS_INFORMATION);
typedef BOOL (WINAPI *create_process_a_t)(LPCSTR, LPSTR, LPSECURITY_ATTRIBUTES, LPSECURITY_ATTRIBUTES, BOOL, DWORD, LPVOID, LPCSTR, LPSTARTUPINFOA, LPPROCESS_INFORMATION);
typedef UINT (WINAPI *win_exec_t)(LPCSTR, UINT);
typedef BOOL (WINAPI *shell_execute_ex_w_t)(SHELLEXECUTEINFOW *);
typedef HINSTANCE (WINAPI *shell_execute_w_t)(HWND, LPCWSTR, LPCWSTR, LPCWSTR, LPCWSTR, INT);
typedef HANDLE (WINAPI *create_file_w_t)(LPCWSTR, DWORD, DWORD, LPSECURITY_ATTRIBUTES, DWORD, DWORD, HANDLE);
typedef HANDLE (WINAPI *create_file_a_t)(LPCSTR, DWORD, DWORD, LPSECURITY_ATTRIBUTES, DWORD, DWORD, HANDLE);
typedef int (WINAPI *connect_t)(UINT_PTR, const void *, int);
typedef HRESULT (WINAPI *co_create_instance_t)(REFCLSID, void *, DWORD, REFIID, LPVOID *);
typedef LSTATUS (WINAPI *reg_open_key_ex_w_t)(HKEY, LPCWSTR, DWORD, REGSAM, PHKEY);
typedef LSTATUS (WINAPI *reg_create_key_ex_w_t)(HKEY, LPCWSTR, DWORD, LPWSTR, DWORD, REGSAM, const LPSECURITY_ATTRIBUTES, PHKEY, LPDWORD);
typedef BOOL (WINAPI *winhttp_send_request_t)(void *, LPCWSTR, DWORD, LPVOID, DWORD, DWORD, DWORD_PTR);
typedef BOOL (WINAPI *winhttp_query_option_t)(void *, DWORD, LPVOID, LPDWORD);
typedef void *(WINAPI *internet_open_url_w_t)(void *, LPCWSTR, LPCWSTR, DWORD, DWORD, DWORD_PTR);
typedef BOOL (WINAPI *http_send_request_w_t)(void *, LPCWSTR, DWORD, LPVOID, DWORD);
typedef BOOL (WINAPI *internet_query_option_w_t)(void *, DWORD, LPVOID, LPDWORD);

/* A refusal of a process start: access denied, or the sandbox's job and process attribute
 * (no child processes: ERROR_CHILD_PROCESS_BLOCKED, 367). */
static int process_refused(DWORD error) { return error == ERROR_ACCESS_DENIED || error == ERROR_ACCESS_DISABLED_BY_POLICY || error == 367; }

static BOOL WINAPI hook_CreateProcessW(LPCWSTR app, LPWSTR command, LPSECURITY_ATTRIBUTES pa, LPSECURITY_ATTRIBUTES ta, BOOL inherit, DWORD flags, LPVOID env, LPCWSTR dir, LPSTARTUPINFOW si, LPPROCESS_INFORMATION pi)
{
    BOOL ok = REAL(H_CREATE_PROCESS_W, create_process_w_t)(app, command, pa, ta, inherit, flags, env, dir, si, pi);
    if (!ok)
    {
        DWORD error = GetLastError();
        if (process_refused(error))
        {
            wchar_t target[TARGET_MOST];
            copy_wide(target, command ? command : app);
            seen(H_CREATE_PROCESS_W, target, error, _ReturnAddress());
        }
        SetLastError(error);
    }
    return ok;
}

static BOOL WINAPI hook_CreateProcessA(LPCSTR app, LPSTR command, LPSECURITY_ATTRIBUTES pa, LPSECURITY_ATTRIBUTES ta, BOOL inherit, DWORD flags, LPVOID env, LPCSTR dir, LPSTARTUPINFOA si, LPPROCESS_INFORMATION pi)
{
    BOOL ok = REAL(H_CREATE_PROCESS_A, create_process_a_t)(app, command, pa, ta, inherit, flags, env, dir, si, pi);
    if (!ok)
    {
        DWORD error = GetLastError();
        if (process_refused(error))
        {
            wchar_t target[TARGET_MOST];
            copy_ansi(target, command ? command : app);
            seen(H_CREATE_PROCESS_A, target, error, _ReturnAddress());
        }
        SetLastError(error);
    }
    return ok;
}

static UINT WINAPI hook_WinExec(LPCSTR command, UINT show)
{
    UINT r = REAL(H_WIN_EXEC, win_exec_t)(command, show);
    if (r <= 31)
    {
        DWORD error = GetLastError();
        if (r == ERROR_ACCESS_DENIED || process_refused(error))
        {
            wchar_t target[TARGET_MOST];
            copy_ansi(target, command);
            seen(H_WIN_EXEC, target, ERROR_ACCESS_DENIED, _ReturnAddress());
        }
        SetLastError(error);
    }
    return r;
}

static BOOL WINAPI hook_ShellExecuteExW(SHELLEXECUTEINFOW *info)
{
    BOOL ok = REAL(H_SHELL_EXECUTE_EX_W, shell_execute_ex_w_t)(info);
    if (!ok)
    {
        DWORD error = GetLastError();
        if (process_refused(error))
        {
            wchar_t target[TARGET_MOST] = L"";
            __try
            {
                if (info)
                {
                    copy_wide(target, info->lpFile);
                    if (info->lpParameters && *info->lpParameters)
                    {
                        append(target, L" ");
                        append(target, info->lpParameters);
                    }
                }
            }
            __except (EXCEPTION_EXECUTE_HANDLER) { wcscpy_s(target, TARGET_MOST, L"(unreadable)"); }
            seen(H_SHELL_EXECUTE_EX_W, target, error, _ReturnAddress());
        }
        SetLastError(error);
    }
    return ok;
}

static HINSTANCE WINAPI hook_ShellExecuteW(HWND window, LPCWSTR verb, LPCWSTR file, LPCWSTR parameters, LPCWSTR dir, INT show)
{
    HINSTANCE r = REAL(H_SHELL_EXECUTE_W, shell_execute_w_t)(window, verb, file, parameters, dir, show);
    if ((INT_PTR)r <= 32)
    {
        DWORD error = GetLastError();
        if ((INT_PTR)r == SE_ERR_ACCESSDENIED || process_refused(error))
        {
            wchar_t target[TARGET_MOST], more[TARGET_MOST];
            copy_wide(target, file);
            copy_wide(more, parameters);
            if (more[0])
            {
                append(target, L" ");
                append(target, more);
            }
            seen(H_SHELL_EXECUTE_W, target, ERROR_ACCESS_DENIED, _ReturnAddress());
        }
        SetLastError(error);
    }
    return r;
}

static HANDLE WINAPI hook_CreateFileW(LPCWSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES sa, DWORD disposition, DWORD flags, HANDLE template_file)
{
    HANDLE h = REAL(H_CREATE_FILE_W, create_file_w_t)(name, access, share, sa, disposition, flags, template_file);
    if (h == INVALID_HANDLE_VALUE)
    {
        DWORD error = GetLastError();
        if (error == ERROR_ACCESS_DENIED)
        {
            wchar_t target[TARGET_MOST];
            copy_wide(target, name);
            seen(H_CREATE_FILE_W, target, error, _ReturnAddress());
        }
        SetLastError(error);
    }
    return h;
}

static HANDLE WINAPI hook_CreateFileA(LPCSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES sa, DWORD disposition, DWORD flags, HANDLE template_file)
{
    HANDLE h = REAL(H_CREATE_FILE_A, create_file_a_t)(name, access, share, sa, disposition, flags, template_file);
    if (h == INVALID_HANDLE_VALUE)
    {
        DWORD error = GetLastError();
        if (error == ERROR_ACCESS_DENIED)
        {
            wchar_t target[TARGET_MOST];
            copy_ansi(target, name);
            seen(H_CREATE_FILE_A, target, error, _ReturnAddress());
        }
        SetLastError(error);
    }
    return h;
}

#define WSAEACCES_ 10013

/* An IPv4 or IPv6 address and port, as text. */
static void address_text(wchar_t *out, const BYTE *a, int length)
{
    wcscpy_s(out, TARGET_MOST, L"(an address)");
    if (!a || length < 2) return;
    USHORT family = *(const USHORT *)a;
    if (family == 2 /* AF_INET */ && length >= 8)
        swprintf_s(out, TARGET_MOST, L"%u.%u.%u.%u:%u", a[4], a[5], a[6], a[7], (a[2] << 8) | a[3]);
    else if (family == 23 /* AF_INET6 */ && length >= 24)
    {
        const BYTE *x = a + 8;
        swprintf_s(out, TARGET_MOST, L"[%x:%x:%x:%x:%x:%x:%x:%x]:%u",
            (x[0] << 8) | x[1], (x[2] << 8) | x[3], (x[4] << 8) | x[5], (x[6] << 8) | x[7],
            (x[8] << 8) | x[9], (x[10] << 8) | x[11], (x[12] << 8) | x[13], (x[14] << 8) | x[15], (a[2] << 8) | a[3]);
    }
    else swprintf_s(out, TARGET_MOST, L"(address family %u)", family);
}

static int WINAPI hook_connect(UINT_PTR s, const void *name, int length)
{
    int r = REAL(H_CONNECT, connect_t)(s, name, length);
    if (r != 0)
    {
        /* WSAGetLastError is the thread's last error. */
        DWORD error = GetLastError();
        if (error == WSAEACCES_)
        {
            wchar_t target[TARGET_MOST];
            __try { address_text(target, (const BYTE *)name, length); }
            __except (EXCEPTION_EXECUTE_HANDLER) { wcscpy_s(target, TARGET_MOST, L"(unreadable)"); }
            seen(H_CONNECT, target, error, _ReturnAddress());
        }
        SetLastError(error);
    }
    return r;
}

typedef UINT_PTR (WINAPI *socket_t)(int, int, int);
typedef UINT_PTR (WINAPI *wsa_socket_w_t)(int, int, int, void *, unsigned int, DWORD);

/* A socket the sandbox refuses to make (no network capability at this level). */
static void socket_text(wchar_t *out, int family, int type)
{
    swprintf_s(out, TARGET_MOST, L"a new socket (%ls, %ls)", family == 2 ? L"IPv4" : family == 23 ? L"IPv6" : L"another family",
        type == 1 ? L"TCP" : type == 2 ? L"UDP" : L"another type");
}

static UINT_PTR WINAPI hook_socket(int family, int type, int protocol)
{
    UINT_PTR r = REAL(H_SOCKET, socket_t)(family, type, protocol);
    if (r == (UINT_PTR)~0)
    {
        DWORD error = GetLastError();
        if (error == WSAEACCES_)
        {
            wchar_t target[TARGET_MOST];
            socket_text(target, family, type);
            seen(H_SOCKET, target, error, _ReturnAddress());
        }
        SetLastError(error);
    }
    return r;
}

static UINT_PTR WINAPI hook_WSASocketW(int family, int type, int protocol, void *info, unsigned int group, DWORD flags)
{
    UINT_PTR r = REAL(H_WSA_SOCKET_W, wsa_socket_w_t)(family, type, protocol, info, group, flags);
    if (r == (UINT_PTR)~0)
    {
        DWORD error = GetLastError();
        if (error == WSAEACCES_)
        {
            wchar_t target[TARGET_MOST];
            socket_text(target, family, type);
            seen(H_WSA_SOCKET_W, target, error, _ReturnAddress());
        }
        SetLastError(error);
    }
    return r;
}

static HRESULT WINAPI hook_CoCreateInstance(REFCLSID clsid, void * outer, DWORD context, REFIID iid, LPVOID *out)
{
    HRESULT hr = REAL(H_CO_CREATE_INSTANCE, co_create_instance_t)(clsid, outer, context, iid, out);
    if ((DWORD)hr == 0x80070005 || (DWORD)hr == 0x80004015)
    {
        DWORD last = GetLastError();
        wchar_t target[TARGET_MOST] = L"(a class)";
        __try
        {
            if (clsid)
            {
                const GUID *g = clsid;
                swprintf_s(target, TARGET_MOST, L"{%08lX-%04X-%04X-%02X%02X-%02X%02X%02X%02X%02X%02X}", g->Data1, g->Data2, g->Data3,
                    g->Data4[0], g->Data4[1], g->Data4[2], g->Data4[3], g->Data4[4], g->Data4[5], g->Data4[6], g->Data4[7]);
            }
        }
        __except (EXCEPTION_EXECUTE_HANDLER) { wcscpy_s(target, TARGET_MOST, L"(unreadable)"); }
        seen(H_CO_CREATE_INSTANCE, target, (DWORD)hr, _ReturnAddress());
        SetLastError(last);
    }
    return hr;
}

/* A key's name: a predefined root's, else the kernel's (\REGISTRY\...), then the subkey. */
static void key_text(wchar_t *out, HKEY key, LPCWSTR subkey)
{
    out[0] = 0;
    switch ((ULONG_PTR)key)
    {
        case (ULONG_PTR)HKEY_CLASSES_ROOT: wcscpy_s(out, TARGET_MOST, L"HKEY_CLASSES_ROOT"); break;
        case (ULONG_PTR)HKEY_CURRENT_USER: wcscpy_s(out, TARGET_MOST, L"HKEY_CURRENT_USER"); break;
        case (ULONG_PTR)HKEY_LOCAL_MACHINE: wcscpy_s(out, TARGET_MOST, L"HKEY_LOCAL_MACHINE"); break;
        case (ULONG_PTR)HKEY_USERS: wcscpy_s(out, TARGET_MOST, L"HKEY_USERS"); break;
        case (ULONG_PTR)HKEY_CURRENT_CONFIG: wcscpy_s(out, TARGET_MOST, L"HKEY_CURRENT_CONFIG"); break;
        default:
        {
            nt_query_key_t query = (nt_query_key_t)GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "NtQueryKey");
            /* KEY_NAME_INFORMATION: its length in bytes, then the name. */
            struct { ULONG length; wchar_t name[TARGET_MOST]; } name;
            ULONG got = 0;
            if (query && query(key, 3 /* KeyNameInformation */, &name, sizeof name, &got) >= 0 && name.length / 2 < TARGET_MOST)
            {
                name.name[name.length / 2] = 0;
                wcscpy_s(out, TARGET_MOST, name.name);
            }
            else wcscpy_s(out, TARGET_MOST, L"(a key)");
        }
    }
    wchar_t sub[TARGET_MOST];
    copy_wide(sub, subkey);
    if (sub[0])
    {
        append(out, L"\\");
        append(out, sub);
    }
}

static LSTATUS WINAPI hook_RegOpenKeyExW(HKEY key, LPCWSTR subkey, DWORD options, REGSAM sam, PHKEY result)
{
    LSTATUS r = REAL(H_REG_OPEN_KEY_EX_W, reg_open_key_ex_w_t)(key, subkey, options, sam, result);
    if (r == ERROR_ACCESS_DENIED)
    {
        DWORD last = GetLastError();
        wchar_t target[TARGET_MOST];
        key_text(target, key, subkey);
        seen(H_REG_OPEN_KEY_EX_W, target, (DWORD)r, _ReturnAddress());
        SetLastError(last);
    }
    return r;
}

static LSTATUS WINAPI hook_RegCreateKeyExW(HKEY key, LPCWSTR subkey, DWORD reserved, LPWSTR cls, DWORD options, REGSAM sam, const LPSECURITY_ATTRIBUTES sa, PHKEY result, LPDWORD disposition)
{
    LSTATUS r = REAL(H_REG_CREATE_KEY_EX_W, reg_create_key_ex_w_t)(key, subkey, reserved, cls, options, sam, sa, result, disposition);
    if (r == ERROR_ACCESS_DENIED)
    {
        DWORD last = GetLastError();
        wchar_t target[TARGET_MOST];
        key_text(target, key, subkey);
        seen(H_REG_CREATE_KEY_EX_W, target, (DWORD)r, _ReturnAddress());
        SetLastError(last);
    }
    return r;
}

/* An HTTP call that could not connect, at a level without the internet (no internetClient): the
 * sandbox's refusal (ERROR_WINHTTP_CANNOT_CONNECT and ERROR_INTERNET_CANNOT_CONNECT are both 12029;
 * 12007: the name not resolved). At relaxed the same errors are a host that didn't answer. */
static int http_refused(DWORD error) { return !table->direct_network && (error == 12029 || error == 12007 || error == ERROR_ACCESS_DENIED); }

/* The request's URL (option 34: WINHTTP_OPTION_URL, INTERNET_OPTION_URL). */
static void request_url(wchar_t *out, void *request, const wchar_t *dll, const char *query_name)
{
    wcscpy_s(out, TARGET_MOST, L"(a request)");
    HMODULE m = GetModuleHandleW(dll);
    winhttp_query_option_t query = m ? (winhttp_query_option_t)GetProcAddress(m, query_name) : NULL;
    DWORD bytes = (TARGET_MOST - 1) * sizeof(wchar_t);
    if (query && query(request, 34, out, &bytes)) out[min(bytes / sizeof(wchar_t), TARGET_MOST - 1)] = 0;
    else wcscpy_s(out, TARGET_MOST, L"(a request)");
}

static BOOL WINAPI hook_WinHttpSendRequest(void *request, LPCWSTR headers, DWORD header_length, LPVOID optional, DWORD optional_length, DWORD total, DWORD_PTR context)
{
    BOOL ok = REAL(H_WINHTTP_SEND_REQUEST, winhttp_send_request_t)(request, headers, header_length, optional, optional_length, total, context);
    if (!ok)
    {
        DWORD error = GetLastError();
        if (http_refused(error))
        {
            wchar_t target[TARGET_MOST];
            request_url(target, request, L"winhttp.dll", "WinHttpQueryOption");
            seen(H_WINHTTP_SEND_REQUEST, target, error, _ReturnAddress());
        }
        SetLastError(error);
    }
    return ok;
}

static void *WINAPI hook_InternetOpenUrlW(void *internet, LPCWSTR url, LPCWSTR headers, DWORD header_length, DWORD flags, DWORD_PTR context)
{
    void *h = REAL(H_INTERNET_OPEN_URL_W, internet_open_url_w_t)(internet, url, headers, header_length, flags, context);
    if (!h)
    {
        DWORD error = GetLastError();
        if (http_refused(error))
        {
            wchar_t target[TARGET_MOST];
            copy_wide(target, url);
            seen(H_INTERNET_OPEN_URL_W, target, error, _ReturnAddress());
        }
        SetLastError(error);
    }
    return h;
}

static BOOL WINAPI hook_HttpSendRequestW(void *request, LPCWSTR headers, DWORD header_length, LPVOID optional, DWORD optional_length)
{
    BOOL ok = REAL(H_HTTP_SEND_REQUEST_W, http_send_request_w_t)(request, headers, header_length, optional, optional_length);
    if (!ok)
    {
        DWORD error = GetLastError();
        if (http_refused(error))
        {
            wchar_t target[TARGET_MOST];
            request_url(target, request, L"wininet.dll", "InternetQueryOptionW");
            seen(H_HTTP_SEND_REQUEST_W, target, error, _ReturnAddress());
        }
        SetLastError(error);
    }
    return ok;
}

/* The way in: a function looked up gets its stand-in. These call Windows' GetProcAddress and
 * LoadLibrary* through this exe's own imports, never through a pointer: Control Flow Guard ends the
 * process on an indirect call of GetProcAddress (seen in the sandbox, 0xC0000409). */
static FARPROC WINAPI hook_GetProcAddress(HMODULE module, LPCSTR name)
{
    FARPROC p = GetProcAddress(module, name);
    if (!p || stopped) return p;
    DWORD last = GetLastError();
    if (unresolved > 0 && !loader_lock_mine()) resolve_new(module);
    int i = match(p);
    SetLastError(last);
    const spec_t *s = specs();
    return i >= 0 && s[i].hook ? s[i].hook : p;
}

static HMODULE WINAPI hook_LoadLibraryW(LPCWSTR name)
{
    HMODULE h = LoadLibraryW(name);
    loaded(h, 0);
    return h;
}

static HMODULE WINAPI hook_LoadLibraryA(LPCSTR name)
{
    HMODULE h = LoadLibraryA(name);
    loaded(h, 0);
    return h;
}

static HMODULE WINAPI hook_LoadLibraryExW(LPCWSTR name, HANDLE file, DWORD flags)
{
    HMODULE h = LoadLibraryExW(name, file, flags);
    loaded(h, flags);
    return h;
}

static HMODULE WINAPI hook_LoadLibraryExA(LPCSTR name, HANDLE file, DWORD flags)
{
    HMODULE h = LoadLibraryExA(name, file, flags);
    loaded(h, flags);
    return h;
}

#define K32 { L"kernel32.dll", L"kernelbase.dll" }
static const spec_t the_specs[H_COUNT] = {
    [H_CREATE_PROCESS_W] = { "CreateProcessW", K32, (FARPROC)hook_CreateProcessW },
    [H_CREATE_PROCESS_A] = { "CreateProcessA", K32, (FARPROC)hook_CreateProcessA },
    [H_WIN_EXEC] = { "WinExec", { L"kernel32.dll" }, (FARPROC)hook_WinExec },
    [H_SHELL_EXECUTE_EX_W] = { "ShellExecuteExW", { L"shell32.dll" }, (FARPROC)hook_ShellExecuteExW },
    [H_SHELL_EXECUTE_W] = { "ShellExecuteW", { L"shell32.dll" }, (FARPROC)hook_ShellExecuteW },
    [H_CREATE_FILE_W] = { "CreateFileW", K32, (FARPROC)hook_CreateFileW },
    [H_CREATE_FILE_A] = { "CreateFileA", K32, (FARPROC)hook_CreateFileA },
    [H_CONNECT] = { "connect", { L"ws2_32.dll" }, (FARPROC)hook_connect },
    [H_SOCKET] = { "socket", { L"ws2_32.dll" }, (FARPROC)hook_socket },
    [H_WSA_SOCKET_W] = { "WSASocketW", { L"ws2_32.dll" }, (FARPROC)hook_WSASocketW },
    [H_CO_CREATE_INSTANCE] = { "CoCreateInstance", { L"ole32.dll", L"combase.dll" }, (FARPROC)hook_CoCreateInstance },
    [H_REG_OPEN_KEY_EX_W] = { "RegOpenKeyExW", { L"advapi32.dll", L"kernelbase.dll" }, (FARPROC)hook_RegOpenKeyExW },
    [H_REG_CREATE_KEY_EX_W] = { "RegCreateKeyExW", { L"advapi32.dll", L"kernelbase.dll" }, (FARPROC)hook_RegCreateKeyExW },
    [H_WINHTTP_SEND_REQUEST] = { "WinHttpSendRequest", { L"winhttp.dll" }, (FARPROC)hook_WinHttpSendRequest },
    [H_INTERNET_OPEN_URL_W] = { "InternetOpenUrlW", { L"wininet.dll" }, (FARPROC)hook_InternetOpenUrlW },
    [H_HTTP_SEND_REQUEST_W] = { "HttpSendRequestW", { L"wininet.dll" }, (FARPROC)hook_HttpSendRequestW },
    [H_GET_PROC_ADDRESS] = { "GetProcAddress", K32, (FARPROC)hook_GetProcAddress, 1 },
    [H_LOAD_LIBRARY_W] = { "LoadLibraryW", K32, (FARPROC)hook_LoadLibraryW, 1 },
    [H_LOAD_LIBRARY_A] = { "LoadLibraryA", K32, (FARPROC)hook_LoadLibraryA, 1 },
    [H_LOAD_LIBRARY_EX_W] = { "LoadLibraryExW", K32, (FARPROC)hook_LoadLibraryExW, 1 },
    [H_LOAD_LIBRARY_EX_A] = { "LoadLibraryExA", K32, (FARPROC)hook_LoadLibraryExA, 1 },
};

static const spec_t *specs(void) { return the_specs; }

/* ---- the player's side ----------------------------------------------------------------------- */

/* Once, in the sandboxed game (NativeBlocks.Install), before any mod loads: `mods` the mods
 * folder (a full path), `direct_network` 1 at relaxed, `seen_callback` the player's. Returns the
 * number of coreclr.dll's import entries pointed here, or -1 when installed already (a second
 * call changes nothing) or the page could not be made. */
__declspec(dllexport) int moono_sandbox_blocks_install(const wchar_t *mods, int direct_network, moono_block_seen seen_callback)
{
    if (!mods || !seen_callback || InterlockedCompareExchange(&installed, 1, 0) != 0) return -1;
    table_t *t = (table_t *)VirtualAlloc(NULL, sizeof(table_t), MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    if (!t) return -1;
    t->seen = seen_callback;
    t->direct_network = direct_network != 0;
    wcsncpy_s(t->mods, PATH_MOST, mods, _TRUNCATE);
    t->mods_length = wcslen(t->mods);
    while (t->mods_length > 0 && (t->mods[t->mods_length - 1] == L'\\' || t->mods[t->mods_length - 1] == L'/')) t->mods[--t->mods_length] = 0;
    DWORD old;
    VirtualProtect(t, sizeof *t, PAGE_READONLY, &old);
    table = t;
    resolve_loaded();
    /* Every function the runtime binds from now on (each mod's P/Invoke when first called). */
    HMODULE coreclr = GetModuleHandleW(L"coreclr.dll");
    MODULEINFO info;
    int count = coreclr && K32GetModuleInformation(GetCurrentProcess(), coreclr, &info, sizeof info) ? patch_imports((BYTE *)coreclr, info.SizeOfImage, 1) : 0;
    /* A mod's DLL loaded already (none, as the game loads mods later). */
    patch_mod_modules();
    return count;
}

/* The runtime has ended (host.c, after hostfxr returns): nothing more is told. */
void sandbox_blocks_stop(void)
{
    InterlockedExchange(&stopped, 1);
}
