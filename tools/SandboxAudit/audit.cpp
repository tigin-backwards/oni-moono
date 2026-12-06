// TEST INFRASTRUCTURE (docs/SANDBOX.md, "Preferences and integrations"): the sandbox's
// preference and integration audit. Loaded into the game by the host when
// ONI_TEST_SANDBOX_AUDIT=DLL|OUT is set (TestSandboxAudit.cs), in the sandbox and outside it, so
// the two runs compare. It:
//   - traces ntdll's opens (registry, files, named sections, events, mutexes, semaphores, object
//     folders' links are left out: patching NtOpenSymbolicLinkObject crashed the sandboxed game
//     at once, as the AppContainer's object lookups call it; ALPC ports) by patching their system-call stubs: every access-denied
//     registry or file open, and every named-object open or create with its status, each with
//     the modules on the caller's stack ("trace ..." lines), and with
//     ONI_TEST_SANDBOX_AUDIT_WATCH=MODULE every open from that module ("trace-watch ...");
//   - lists the modules loaded (overlays and capture hooks show there: "module ...");
//   - once the game's window exists, reads what the preferences and integrations need, each
//     harmless and read-only ("probe ..." lines): the GPU preference, DXGI's adapters and
//     outputs, compatibility layers and DPI awareness, the preference keys, accessibility and
//     the cursor, per-user fonts, IME and TSF, controllers, audio, color profiles, the NVIDIA
//     driver's profiles through NVAPI, and named objects a program outside made (a stand-in).
// Nothing is written but OUT.
#define WIN32_LEAN_AND_MEAN
#define DIRECTINPUT_VERSION 0x0800
#define INITGUID
#include <windows.h>
#include <winternl.h>
#include <intrin.h>
#include <stdio.h>
#include <stdarg.h>
#include <wchar.h>
#include <dxgi1_6.h>
#include <dwrite.h>
#include <imm.h>
#include <msctf.h>
#include <xinput.h>
#include <dinput.h>
#include <setupapi.h>
#include <hidsdi.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <spatialaudioclient.h>
#include <functiondiscoverykeys_devpkey.h>
#include <shellscalingapi.h>
#include <psapi.h>

#pragma comment(lib, "ntdll.lib")
#pragma comment(lib, "user32.lib")
#pragma comment(lib, "gdi32.lib")
#pragma comment(lib, "advapi32.lib")
#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "dxgi.lib")
#pragma comment(lib, "dwrite.lib")
#pragma comment(lib, "imm32.lib")
#pragma comment(lib, "xinput.lib")
#pragma comment(lib, "dinput8.lib")
#pragma comment(lib, "dxguid.lib")
#pragma comment(lib, "setupapi.lib")
#pragma comment(lib, "hid.lib")
#pragma comment(lib, "uuid.lib")

// ----- output ------------------------------------------------------------------------------

static HANDLE g_out = INVALID_HANDLE_VALUE;
static CRITICAL_SECTION g_outLock;
static ULONGLONG g_t0;
static __declspec(thread) int t_guard;

static void Line(const char* fmt, ...)
{
    char buf[4096];
    int n = sprintf_s(buf, sizeof buf, "%7.1f ", (GetTickCount64() - g_t0) / 1000.0);
    va_list ap;
    va_start(ap, fmt);
    int m = vsnprintf(buf + n, sizeof buf - n - 2, fmt, ap);
    va_end(ap);
    if (m < 0) m = (int)strlen(buf + n);
    n += min(m, (int)(sizeof buf - n - 2));
    buf[n++] = '\n';
    EnterCriticalSection(&g_outLock);
    DWORD w;
    WriteFile(g_out, buf, n, &w, NULL);
    LeaveCriticalSection(&g_outLock);
}

static void Utf8(const wchar_t* w, char* out, int size)
{
    if (!w) { strcpy_s(out, size, "(null)"); return; }
    if (!WideCharToMultiByte(CP_UTF8, 0, w, -1, out, size, NULL, NULL)) strcpy_s(out, size, "(?)");
}

// ----- the trace ---------------------------------------------------------------------------

enum Kind { KReg, KFile, KObj, KAlpc };
struct HookDef { const char* name; Kind kind; int nameArg; /* 1-based: OBJECT_ATTRIBUTES, or UNICODE_STRING for ALPC */ int accessArg; };
static const HookDef g_defs[] = {
    { "NtOpenKey", KReg, 3, 2 },          { "NtOpenKeyEx", KReg, 3, 2 },         { "NtCreateKey", KReg, 3, 2 },
    { "NtCreateFile", KFile, 3, 2 },      { "NtOpenFile", KFile, 3, 2 },         { "NtQueryAttributesFile", KFile, 1, 0 },
    { "NtQueryFullAttributesFile", KFile, 1, 0 },
    { "NtOpenSection", KObj, 3, 2 },      { "NtCreateSection", KObj, 3, 2 },     { "NtOpenEvent", KObj, 3, 2 },
    { "NtCreateEvent", KObj, 3, 2 },      { "NtOpenMutant", KObj, 3, 2 },        { "NtCreateMutant", KObj, 3, 2 },
    { "NtOpenSemaphore", KObj, 3, 2 },    { "NtCreateSemaphore", KObj, 3, 2 },
    { "NtAlpcConnectPort", KAlpc, 2, 0 }, { "NtAlpcConnectPortEx", KObj, 2, 0 },
};
#define NHOOKS (sizeof g_defs / sizeof g_defs[0])
typedef NTSTATUS (NTAPI* Nt11)(ULONG_PTR, ULONG_PTR, ULONG_PTR, ULONG_PTR, ULONG_PTR, ULONG_PTR, ULONG_PTR, ULONG_PTR, ULONG_PTR, ULONG_PTR, ULONG_PTR);
static Nt11 g_tramp[NHOOKS];

struct Rec
{
    volatile LONG ready;
    int hook;
    bool watched;
    ULONG status, access;
    ULONGLONG t;
    void* mods[4];
    wchar_t name[300];
};
#define NRECS 40000
static Rec* g_recs;
static volatile LONG g_next, g_dropped;
static void* g_skip[8];

typedef NTSTATUS (NTAPI* QueryObjectFn)(HANDLE, int, PVOID, ULONG, PULONG);
static QueryObjectFn g_queryObject;

static void NameOf(const UNICODE_STRING* us, HANDLE root, wchar_t* out, size_t size)
{
    out[0] = 0;
    __try
    {
        if (root)
        {
            BYTE buf[1200];
            ULONG got = 0;
            if (g_queryObject(root, 1 /* ObjectNameInformation */, buf, sizeof buf - 2, &got) == 0)
            {
                UNICODE_STRING* r = (UNICODE_STRING*)buf;
                size_t n = min((size_t)r->Length / 2, size - 2);
                wmemcpy(out, r->Buffer, n);
                out[n] = 0;
            }
            else wcscpy_s(out, size, L"<root>");
            wcscat_s(out, size, L"\\");
        }
        if (us && us->Buffer)
        {
            size_t have = wcslen(out), n = min((size_t)us->Length / 2, size - have - 1);
            wmemcpy(out + have, us->Buffer, n);
            out[have + n] = 0;
        }
    }
    __except (EXCEPTION_EXECUTE_HANDLER) { wcscpy_s(out, size, L"<unreadable>"); }
}

// ONI_TEST_SANDBOX_AUDIT_WATCH=MODULE.dll: also every registry or file open, whatever its
// status, with that module on the caller's stack ("trace-watch ..." lines), such as DirectInput's
// device list (dinput8.dll). The Writer finds the module's base once it is loaded: a lookup here,
// inside the loader's own opens, could take the loader's lock again.
static wchar_t g_watchName[64];
static void* volatile g_watch;
static bool OnStack(void* module)
{
    void* frames[48];
    USHORT n = RtlCaptureStackBackTrace(2, 48, frames, NULL);
    for (USHORT f = 0; f < n; f++)
    {
        void* base = NULL;
        RtlPcToFileHeader(frames[f], &base);
        if (base == module) return true;
    }
    return false;
}

static void After(int i, NTSTATUS s, ULONG_PTR* args)
{
    if (t_guard || !g_recs) return;
    const HookDef& d = g_defs[i];
    bool denied = s == (NTSTATUS)0xC0000022;
    bool watched = false;
    if ((d.kind == KReg || d.kind == KFile) && !denied)
    {
        void* w = g_watch;
        if (!w) return;
        t_guard = 1;
        watched = OnStack(w);
        t_guard = 0;
        if (!watched) return;
    }
    const UNICODE_STRING* us = NULL;
    HANDLE root = NULL;
    __try
    {
        if (d.kind == KAlpc) us = (const UNICODE_STRING*)args[d.nameArg - 1];
        else if (const OBJECT_ATTRIBUTES* oa = (const OBJECT_ATTRIBUTES*)args[d.nameArg - 1]) { us = oa->ObjectName; root = oa->RootDirectory; }
        if (!us || !us->Buffer || !us->Length) return;
    }
    __except (EXCEPTION_EXECUTE_HANDLER) { return; }
    t_guard = 1;
    LONG at = InterlockedIncrement(&g_next) - 1;
    if (at >= NRECS) { InterlockedIncrement(&g_dropped); t_guard = 0; return; }
    Rec* r = &g_recs[at];
    r->hook = i;
    r->watched = watched;
    r->status = (ULONG)s;
    r->access = d.accessArg ? (ULONG)args[d.accessArg - 1] : 0;
    r->t = GetTickCount64() - g_t0;
    NameOf(us, root, r->name, 300);
    void* frames[24];
    USHORT n = RtlCaptureStackBackTrace(2, 24, frames, NULL);
    int m = 0;
    for (USHORT f = 0; f < n && m < 4; f++)
    {
        void* base = NULL;
        RtlPcToFileHeader(frames[f], &base);
        bool skip = false;
        for (void* s2 : g_skip) if (s2 && s2 == base) skip = true;
        for (int k = 0; k < m; k++) if (r->mods[k] == base) skip = true;
        if (!skip) r->mods[m++] = base;
    }
    InterlockedExchange(&r->ready, 1);
    t_guard = 0;
}

#define ARGS ULONG_PTR a1, ULONG_PTR a2, ULONG_PTR a3, ULONG_PTR a4, ULONG_PTR a5, ULONG_PTR a6, ULONG_PTR a7, ULONG_PTR a8, ULONG_PTR a9, ULONG_PTR a10, ULONG_PTR a11
#define HOOK(i) static NTSTATUS NTAPI Hook##i(ARGS) { NTSTATUS s = g_tramp[i](a1, a2, a3, a4, a5, a6, a7, a8, a9, a10, a11); ULONG_PTR a[3] = { a1, a2, a3 }; After(i, s, a); return s; }
HOOK(0) HOOK(1) HOOK(2) HOOK(3) HOOK(4) HOOK(5) HOOK(6) HOOK(7) HOOK(8) HOOK(9) HOOK(10) HOOK(11) HOOK(12) HOOK(13) HOOK(14) HOOK(15) HOOK(16)
static void* const g_hookFns[] = { (void*)Hook0, (void*)Hook1, (void*)Hook2, (void*)Hook3, (void*)Hook4, (void*)Hook5, (void*)Hook6, (void*)Hook7, (void*)Hook8, (void*)Hook9,
    (void*)Hook10, (void*)Hook11, (void*)Hook12, (void*)Hook13, (void*)Hook14, (void*)Hook15, (void*)Hook16 };
static_assert(sizeof g_hookFns / sizeof g_hookFns[0] == NHOOKS, "one hook a definition");

// The stub: mov r10,rcx; mov eax,SSN; test byte [7FFE0308h],1; jne +3; syscall; ret; int 2Eh; ret
// (0x18 bytes, position-independent). Copied whole as the trampoline; the original gets a jump.
static void Install()
{
    HMODULE nt = GetModuleHandleW(L"ntdll.dll");
    BYTE* page = (BYTE*)VirtualAlloc(NULL, 4096, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE);
    if (!page) { Line("trace-setup no executable page (%lu): not traced", GetLastError()); return; }
    for (size_t i = 0; i < NHOOKS; i++)
    {
        BYTE* p = (BYTE*)GetProcAddress(nt, g_defs[i].name);
        if (!p || p[0] != 0x4C || p[1] != 0x8B || p[2] != 0xD1 || p[3] != 0xB8) { Line("trace-setup %s: not a plain stub, not traced", g_defs[i].name); continue; }
        BYTE* t = page + i * 32;
        memcpy(t, p, 32);
        g_tramp[i] = (Nt11)t;
        DWORD old;
        VirtualProtect(p, 16, PAGE_EXECUTE_READWRITE, &old);
        BYTE jump[12] = { 0x48, 0xB8 };
        *(void**)(jump + 2) = g_hookFns[i];
        jump[10] = 0xFF; jump[11] = 0xE0;
        memcpy(p, jump, 12);
        VirtualProtect(p, 16, old, &old);
        FlushInstructionCache(GetCurrentProcess(), p, 16);
        if (getenv("ONI_TEST_SANDBOX_AUDIT_STEPS")) Line("trace-setup %s hooked", g_defs[i].name);
    }
}

static void ModName(void* base, char* out, int size)
{
    if (!base) { strcpy_s(out, size, "?"); return; }
    wchar_t path[MAX_PATH];
    if (!GetModuleFileNameW((HMODULE)base, path, MAX_PATH)) { strcpy_s(out, size, "?"); return; }
    const wchar_t* slash = wcsrchr(path, L'\\');
    Utf8(slash ? slash + 1 : path, out, size);
}

static const char* KindName(int hook)
{
    switch (g_defs[hook].kind) { case KReg: return "registry"; case KFile: return "file"; case KAlpc: return "alpc"; default: return "object"; }
}

// Unique (call, status, name, first module) once each; the module list as it grows.
static ULONGLONG g_seen[1 << 16];
static void* g_modsSeen[1024];
static int g_nModsSeen;

static DWORD WINAPI Writer(void*)
{
    t_guard = 1;
    LONG done = 0;
    for (;;)
    {
        Sleep(1000);
        LONG end = min(g_next, (LONG)NRECS);
        for (; done < end; done++)
        {
            Rec* r = &g_recs[done];
            while (!r->ready) Sleep(1);
            ULONGLONG h = 1469598103934665603ull;
            auto mix = [&](ULONGLONG v) { h ^= v; h *= 1099511628211ull; };
            mix(r->hook); mix(r->status); mix((ULONGLONG)r->mods[0]);
            for (const wchar_t* c = r->name; *c; c++) mix(towlower(*c));
            if (!h) h = 1;
            size_t slot = h & 0xFFFF;
            bool dup = false;
            while (g_seen[slot]) { if (g_seen[slot] == h) { dup = true; break; } slot = (slot + 1) & 0xFFFF; }
            if (dup && !r->watched) continue; // watched opens each time: a list made again shows
            g_seen[slot] = h;
            char name[1200], m0[128], m1[128], m2[128], m3[128];
            Utf8(r->name, name, sizeof name);
            ModName(r->mods[0], m0, 128); ModName(r->mods[1], m1, 128); ModName(r->mods[2], m2, 128); ModName(r->mods[3], m3, 128);
            Line("%s %s %s 0x%08lx access 0x%lx t=%.1f %s | %s < %s < %s < %s", r->watched ? "trace-watch" : "trace", KindName(r->hook), g_defs[r->hook].name, r->status, r->access, r->t / 1000.0, name, m0, m1, m2, m3);
        }
        if (g_watchName[0] && !g_watch)
            if (HMODULE w = GetModuleHandleW(g_watchName)) { g_watch = w; Line("trace-watch %S loaded: its opens are traced", g_watchName); }
        HMODULE mods[1024];
        DWORD need = 0;
        if (K32EnumProcessModules(GetCurrentProcess(), mods, sizeof mods, &need))
            for (DWORD i = 0; i < need / sizeof(HMODULE) && i < 1024; i++)
            {
                bool known = false;
                for (int k = 0; k < g_nModsSeen; k++) if (g_modsSeen[k] == mods[i]) { known = true; break; }
                if (known || g_nModsSeen >= 1024) continue;
                g_modsSeen[g_nModsSeen++] = mods[i];
                wchar_t path[MAX_PATH];
                char u[MAX_PATH * 3];
                if (GetModuleFileNameW(mods[i], path, MAX_PATH)) { Utf8(path, u, sizeof u); Line("module %s", u); }
            }
        if (g_dropped) { Line("trace-dropped %ld", g_dropped); g_dropped = 0; }
    }
}

// ----- the probe ---------------------------------------------------------------------------

static HWND g_window;
static BOOL CALLBACK FindWindowProc(HWND h, LPARAM)
{
    DWORD pid;
    GetWindowThreadProcessId(h, &pid);
    if (pid != GetCurrentProcessId() || !IsWindowVisible(h)) return TRUE;
    g_window = h;
    return FALSE;
}

static void Reg(HKEY root, const wchar_t* rootName, const wchar_t* key, const wchar_t* value)
{
    BYTE data[2048];
    DWORD type = 0, size = sizeof data - 2;
    HKEY k;
    char ku[600], vu[300], out[1600];
    Utf8(key, ku, sizeof ku);
    Utf8(value ? value : L"(default)", vu, sizeof vu);
    LONG rc = RegOpenKeyExW(root, key, 0, KEY_READ, &k);
    if (rc != 0) { Line("probe reg %S\\%s [%s]: open %s (%ld)", rootName, ku, vu, rc == 5 ? "DENIED" : rc == 2 ? "missing" : "failed", rc); return; }
    rc = RegQueryValueExW(k, value, NULL, &type, data, &size);
    RegCloseKey(k);
    if (rc != 0) { Line("probe reg %S\\%s [%s]: opened, value %s (%ld)", rootName, ku, vu, rc == 2 ? "missing" : "failed", rc); return; }
    if (type == REG_DWORD) sprintf_s(out, sizeof out, "dword %lu", *(DWORD*)data);
    else if (type == REG_SZ || type == REG_EXPAND_SZ) { data[size] = 0; data[size + 1] = 0; char t[1200]; Utf8((wchar_t*)data, t, sizeof t); sprintf_s(out, sizeof out, "\"%s\"", t); }
    else sprintf_s(out, sizeof out, "type %lu, %lu bytes", type, size);
    Line("probe reg %S\\%s [%s]: ok %s", rootName, ku, vu, out);
}

static void OpenFileProbe(const char* what, const wchar_t* path)
{
    char u[1200];
    Utf8(path, u, sizeof u);
    HANDLE h = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, NULL, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, NULL);
    if (h == INVALID_HANDLE_VALUE) { DWORD e = GetLastError(); Line("probe file %s %s: %s (%lu)", what, u, e == 5 ? "DENIED" : e == 2 || e == 3 ? "missing" : "failed", e); return; }
    LARGE_INTEGER size = {};
    GetFileSizeEx(h, &size);
    CloseHandle(h);
    Line("probe file %s %s: ok (%lld bytes)", what, u, size.QuadPart);
}

static void Gpu(const wchar_t* exe)
{
    Reg(HKEY_CURRENT_USER, L"HKCU", L"Software\\Microsoft\\DirectX\\UserGpuPreferences", exe);
    Reg(HKEY_CURRENT_USER, L"HKCU", L"Software\\Microsoft\\DirectX\\UserGpuPreferences", L"DirectXUserGlobalSettings");
    const wchar_t* base = wcsrchr(exe, L'\\');
    wchar_t d3d[300];
    swprintf_s(d3d, L"Software\\Microsoft\\Direct3D\\%s", base ? base + 1 : exe);
    if (wchar_t* dot = wcsrchr(d3d, L'.')) *dot = 0;
    Reg(HKEY_CURRENT_USER, L"HKCU", d3d, L"D3DBehaviors");
    IDXGIFactory6* f = NULL;
    HRESULT hr = CreateDXGIFactory1(__uuidof(IDXGIFactory6), (void**)&f);
    if (FAILED(hr)) { Line("probe gpu CreateDXGIFactory1: 0x%08lx", hr); return; }
    IDXGIAdapter1* a;
    for (UINT i = 0; f->EnumAdapters1(i, &a) == S_OK; i++)
    {
        DXGI_ADAPTER_DESC1 d;
        a->GetDesc1(&d);
        char n[256];
        Utf8(d.Description, n, sizeof n);
        Line("probe gpu adapter %u: %s (luid %08lx:%08lx)", i, n, d.AdapterLuid.HighPart, d.AdapterLuid.LowPart);
        IDXGIOutput* o;
        for (UINT j = 0; a->EnumOutputs(j, &o) == S_OK; j++)
        {
            IDXGIOutput6* o6;
            if (SUCCEEDED(o->QueryInterface(__uuidof(IDXGIOutput6), (void**)&o6)))
            {
                DXGI_OUTPUT_DESC1 od;
                o6->GetDesc1(&od);
                char dn[64];
                Utf8(od.DeviceName, dn, sizeof dn);
                Line("probe color output %u.%u %s: color space %d, %u bits, luminance %.1f-%.1f (full frame %.1f)", i, j, dn, (int)od.ColorSpace, od.BitsPerColor, od.MinLuminance, od.MaxLuminance, od.MaxFullFrameLuminance);
                o6->Release();
            }
            o->Release();
        }
        a->Release();
    }
    const char* prefs[] = { "unspecified", "minimum power", "high performance" };
    for (int p = 0; p < 3; p++)
        if (SUCCEEDED(f->EnumAdapterByGpuPreference(0, (DXGI_GPU_PREFERENCE)p, __uuidof(IDXGIAdapter1), (void**)&a)))
        {
            DXGI_ADAPTER_DESC1 d;
            a->GetDesc1(&d);
            char n[256];
            Utf8(d.Description, n, sizeof n);
            Line("probe gpu by preference %s: %s", prefs[p], n);
            a->Release();
        }
    f->Release();
}

static void Compat()
{
    wchar_t layer[512];
    char u[1100];
    DWORD n = GetEnvironmentVariableW(L"__COMPAT_LAYER", layer, 512);
    Utf8(n ? layer : L"(none)", u, sizeof u);
    Line("probe compat __COMPAT_LAYER: %s", u);
    DPI_AWARENESS_CONTEXT c = GetThreadDpiAwarenessContext();
    Line("probe compat thread DPI awareness %d, window DPI awareness %d, window DPI %u", (int)GetAwarenessFromDpiAwarenessContext(c),
        g_window ? (int)GetAwarenessFromDpiAwarenessContext(GetWindowDpiAwarenessContext(g_window)) : -1, g_window ? GetDpiForWindow(g_window) : 0);
    PROCESS_DPI_AWARENESS pa = PROCESS_DPI_UNAWARE;
    typedef HRESULT (WINAPI * GetPda)(HANDLE, PROCESS_DPI_AWARENESS*);
    if (HMODULE sh = LoadLibraryW(L"shcore.dll"))
        if (GetPda g = (GetPda)GetProcAddress(sh, "GetProcessDpiAwareness")) { g(NULL, &pa); Line("probe compat process DPI awareness %d", (int)pa); }
}

static void Accessibility()
{
    HIGHCONTRASTW hc = { sizeof hc };
    SystemParametersInfoW(SPI_GETHIGHCONTRAST, sizeof hc, &hc, 0);
    BOOL shadow = FALSE;
    SystemParametersInfoW(SPI_GETCURSORSHADOW, 0, &shadow, 0);
    DWORD cursorSize = 0;
    Line("probe a11y high contrast flags 0x%lx, cursor %dx%d, cursor shadow %d, system DPI %u, caret width %d", hc.dwFlags, GetSystemMetrics(SM_CXCURSOR), GetSystemMetrics(SM_CYCURSOR),
        shadow, GetDpiForSystem(), [] { DWORD w = 0; SystemParametersInfoW(SPI_GETCARETWIDTH, 0, &w, 0); return (int)w; }());
    (void)cursorSize;
    HCURSOR arrow = LoadCursorW(NULL, IDC_ARROW);
    ICONINFOEXW ii = { sizeof ii };
    if (arrow && GetIconInfoExW(arrow, &ii))
    {
        BITMAP bm = {};
        GetObjectW(ii.hbmColor ? ii.hbmColor : ii.hbmMask, sizeof bm, &bm);
        char mod[600], res[600];
        Utf8(ii.szModName, mod, sizeof mod);
        Utf8(ii.szResName, res, sizeof res);
        // A hash of the color bitmap: the same cursor reads the same outside and inside.
        ULONG hash = 0;
        if (ii.hbmColor)
        {
            BYTE bits[256 * 256 * 4];
            LONG got = GetBitmapBits(ii.hbmColor, sizeof bits, bits);
            for (LONG i = 0; i < got; i++) hash = hash * 31 + bits[i];
        }
        Line("probe a11y arrow cursor %ldx%ld, %s color, res id %u, module \"%s\", res \"%s\", bits hash %08lx", bm.bmWidth, bm.bmHeight, ii.hbmColor ? "with" : "no", ii.wResID, mod, res, hash);
        if (ii.hbmColor) DeleteObject(ii.hbmColor);
        if (ii.hbmMask) DeleteObject(ii.hbmMask);
    }
}

static int CALLBACK FontEnum(const LOGFONTW*, const TEXTMETRICW*, DWORD, LPARAM p) { ++*(int*)p; return 1; }

static void Fonts(const wchar_t* profile)
{
    wchar_t dir[MAX_PATH], pattern[MAX_PATH];
    swprintf_s(dir, L"%s\\AppData\\Local\\Microsoft\\Windows\\Fonts", profile);
    swprintf_s(pattern, L"%s\\*", dir);
    WIN32_FIND_DATAW fd;
    HANDLE find = FindFirstFileW(pattern, &fd);
    wchar_t first[MAX_PATH] = L"";
    if (find == INVALID_HANDLE_VALUE) { DWORD e = GetLastError(); Line("probe fonts per-user folder list: %s (%lu)", e == 5 ? "DENIED" : "failed", e); }
    else
    {
        int n = 0;
        do if (!(fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)) { if (!n) wcscpy_s(first, fd.cFileName); n++; } while (FindNextFileW(find, &fd));
        FindClose(find);
        Line("probe fonts per-user folder list: ok, %d files", n);
    }
    // The file itself, by the name the user's font key gives (works even when listing is refused).
    wchar_t file[MAX_PATH];
    swprintf_s(file, L"%s\\%s", dir, first[0] ? first : L"UbuntuMono[wght].ttf");
    OpenFileProbe("per-user font", file);
    HDC dc = GetDC(NULL);
    LOGFONTW lf = {};
    lf.lfCharSet = DEFAULT_CHARSET;
    wcscpy_s(lf.lfFaceName, L"Ubuntu Mono");
    int found = 0;
    EnumFontFamiliesExW(dc, &lf, (FONTENUMPROCW)FontEnum, (LPARAM)&found, 0);
    HFONT font = CreateFontIndirectW(&lf);
    HGDIOBJ old = SelectObject(dc, font);
    wchar_t face[64] = L"";
    GetTextFaceW(dc, 64, face);
    DWORD bytes = GetFontData(dc, 0, 0, NULL, 0);
    SelectObject(dc, old);
    DeleteObject(font);
    ReleaseDC(NULL, dc);
    char fu[200];
    Utf8(face, fu, sizeof fu);
    Line("probe fonts GDI \"Ubuntu Mono\" (a per-user font here): enumerated %d, selected face \"%s\", data %ld bytes", found, fu, (long)bytes);
    IDWriteFactory* dw;
    if (SUCCEEDED(DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED, __uuidof(IDWriteFactory), (IUnknown**)&dw)))
    {
        IDWriteFontCollection* c;
        if (SUCCEEDED(dw->GetSystemFontCollection(&c, FALSE)))
        {
            UINT32 index = 0;
            BOOL exists = FALSE;
            c->FindFamilyName(L"Ubuntu Mono", &index, &exists);
            Line("probe fonts DirectWrite system collection: %u families, \"Ubuntu Mono\" %s", c->GetFontFamilyCount(), exists ? "found" : "NOT found");
            c->Release();
        }
        dw->Release();
    }
}

static void Ime()
{
    HKL layouts[32];
    int n = GetKeyboardLayoutList(32, layouts);
    char list[512] = "";
    for (int i = 0; i < n; i++) { char one[24]; sprintf_s(one, "%s%p", i ? "," : "", layouts[i]); strcat_s(list, one); }
    Line("probe ime keyboard layouts: %d (%s), this thread's %p", n, list, GetKeyboardLayout(0));
    if (g_window)
    {
        HWND imeWnd = ImmGetDefaultIMEWnd(g_window);
        DWORD tid = GetWindowThreadProcessId(g_window, NULL);
        HKL gameHkl = GetKeyboardLayout(tid);
        Line("probe ime the game window's default IME window %p, its thread's layout %p, ImmIsIME %d", imeWnd, gameHkl, ImmIsIME(gameHkl));
    }
    ITfThreadMgr* tm = NULL;
    HRESULT hr = CoCreateInstance(CLSID_TF_ThreadMgr, NULL, CLSCTX_INPROC_SERVER, IID_ITfThreadMgr, (void**)&tm);
    TfClientId id = 0;
    HRESULT act = tm ? tm->Activate(&id) : E_FAIL;
    Line("probe ime TSF thread manager: create 0x%08lx, activate 0x%08lx", hr, act);
    ITfInputProcessorProfileMgr* pm = NULL;
    hr = CoCreateInstance(CLSID_TF_InputProcessorProfiles, NULL, CLSCTX_INPROC_SERVER, IID_ITfInputProcessorProfileMgr, (void**)&pm);
    if (pm)
    {
        IEnumTfInputProcessorProfiles* e = NULL;
        int count = 0, tips = 0;
        if (SUCCEEDED(pm->EnumProfiles(0, &e)) && e)
        {
            TF_INPUTPROCESSORPROFILE p;
            ULONG got;
            while (e->Next(1, &p, &got) == S_OK && got) { count++; if (p.dwProfileType == TF_PROFILETYPE_INPUTPROCESSOR) tips++; }
            e->Release();
        }
        TF_INPUTPROCESSORPROFILE active = {};
        HRESULT ah = pm->GetActiveProfile(GUID_TFCAT_TIP_KEYBOARD, &active);
        Line("probe ime TSF profiles: %d enabled (%d text services), active 0x%08lx langid %04x type %lu", count, tips, ah, active.langid, active.dwProfileType);
        // Microsoft Pinyin for this probe thread only (not the session, not the game's thread).
        static const GUID pinyinClsid = { 0x81D4E9C9, 0x1D3B, 0x41BC, { 0x9E, 0x6C, 0x4B, 0x40, 0xBF, 0x79, 0xE3, 0x5E } };
        static const GUID pinyinProfile = { 0xFA550B04, 0x5AD7, 0x411F, { 0xA5, 0xAC, 0xCA, 0x03, 0x8E, 0xC5, 0x15, 0xD7 } };
        HRESULT ph = pm->ActivateProfile(TF_PROFILETYPE_INPUTPROCESSOR, 0x0804, pinyinClsid, pinyinProfile, NULL, TF_IPPMF_DONTCARECURRENTINPUTLANGUAGE);
        TF_INPUTPROCESSORPROFILE now = {};
        pm->GetActiveProfile(GUID_TFCAT_TIP_KEYBOARD, &now);
        Line("probe ime TSF activate Microsoft Pinyin (this thread): 0x%08lx, active now langid %04x %s", ph, now.langid, now.clsid == pinyinClsid ? "(Pinyin)" : "");
        if (ph == S_OK)
        {
            // A composition through the input context of a window of this thread.
            HWND w = CreateWindowExW(0, L"EDIT", L"", WS_POPUP, 0, 0, 10, 10, NULL, NULL, NULL, NULL);
            HIMC imc = ImmGetContext(w);
            BOOL open = imc ? ImmGetOpenStatus(imc) : FALSE;
            BOOL set = imc ? ImmSetCompositionStringW(imc, SCS_SETSTR, (void*)L"ni", 4, NULL, 0) : FALSE;
            wchar_t comp[64] = L"";
            LONG got = imc ? ImmGetCompositionStringW(imc, GCS_COMPSTR, comp, sizeof comp - 2) : -1;
            Line("probe ime IMM composition on a hidden window: context %p, open %d, set %d, read back %ld bytes", imc, open, set, got);
            if (imc) { ImmNotifyIME(imc, NI_COMPOSITIONSTR, CPS_CANCEL, 0); ImmReleaseContext(w, imc); }
            DestroyWindow(w);
            pm->ActivateProfile(TF_PROFILETYPE_KEYBOARDLAYOUT, 0x0409, GUID_NULL, GUID_NULL, (HKL)(ULONG_PTR)0x04090409, TF_IPPMF_DONTCARECURRENTINPUTLANGUAGE);
        }
        pm->Release();
    }
    else Line("probe ime TSF profile manager: 0x%08lx", hr);
    if (tm) { if (act == S_OK) tm->Deactivate(); tm->Release(); }
}

static void Controllers()
{
    char states[128] = "";
    for (DWORD i = 0; i < 4; i++) { XINPUT_STATE s; char one[24]; sprintf_s(one, "%s%lu", i ? "," : "", XInputGetState(i, &s)); strcat_s(states, one); }
    Line("probe input XInputGetState 0-3: %s (1167 = not connected)", states);
    GUID hid;
    HidD_GetHidGuid(&hid);
    static const GUID xusb = { 0xEC87F1E3, 0xC13B, 0x4100, { 0xB5, 0xF7, 0x8B, 0x84, 0xD5, 0x42, 0x60, 0xCB } };
    const GUID* classes[] = { &hid, &xusb };
    const char* names[] = { "HID", "XUSB (XInput)" };
    for (int c = 0; c < 2; c++)
    {
        HDEVINFO set = SetupDiGetClassDevsW(classes[c], NULL, NULL, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == INVALID_HANDLE_VALUE) { Line("probe input %s interfaces: SetupDi failed (%lu)", names[c], GetLastError()); continue; }
        int total = 0, ok = 0, denied = 0, other = 0;
        char firstDenied[600] = "";
        SP_DEVICE_INTERFACE_DATA d = { sizeof d };
        for (DWORD i = 0; SetupDiEnumDeviceInterfaces(set, NULL, classes[c], i, &d); i++)
        {
            BYTE buf[2048];
            SP_DEVICE_INTERFACE_DETAIL_DATA_W* det = (SP_DEVICE_INTERFACE_DETAIL_DATA_W*)buf;
            det->cbSize = sizeof *det;
            if (!SetupDiGetDeviceInterfaceDetailW(set, &d, det, sizeof buf, NULL, NULL)) continue;
            total++;
            HANDLE h = CreateFileW(det->DevicePath, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING, 0, NULL);
            if (h != INVALID_HANDLE_VALUE) { ok++; CloseHandle(h); }
            else if (GetLastError() == 5) { if (!denied++) Utf8(det->DevicePath, firstDenied, sizeof firstDenied); }
            else other++;
        }
        SetupDiDestroyDeviceInfoList(set);
        Line("probe input %s interfaces: %d, opened %d, DENIED %d, other %d%s%s", names[c], total, ok, denied, other, denied ? "; first denied " : "", firstDenied);
    }
    IDirectInput8W* di = NULL;
    HRESULT hr = DirectInput8Create(GetModuleHandleW(NULL), DIRECTINPUT_VERSION, IID_IDirectInput8W, (void**)&di, NULL);
    if (di)
    {
        int all = 0, games = 0;
        di->EnumDevices(DI8DEVCLASS_ALL, [](LPCDIDEVICEINSTANCEW, LPVOID p) -> BOOL { ++*(int*)p; return DIENUM_CONTINUE; }, &all, DIEDFL_ATTACHEDONLY);
        di->EnumDevices(DI8DEVCLASS_GAMECTRL, [](LPCDIDEVICEINSTANCEW, LPVOID p) -> BOOL { ++*(int*)p; return DIENUM_CONTINUE; }, &games, DIEDFL_ATTACHEDONLY);
        Line("probe input DirectInput8: %d devices, %d game controllers", all, games);
        di->Release();
    }
    else Line("probe input DirectInput8Create: 0x%08lx", hr);
}

struct Notify : IMMNotificationClient
{
    LONG refs = 1;
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** p) override
    {
        if (iid == __uuidof(IUnknown) || iid == __uuidof(IMMNotificationClient)) { *p = this; AddRef(); return S_OK; }
        *p = NULL;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&refs); }
    ULONG STDMETHODCALLTYPE Release() override { return InterlockedDecrement(&refs); }
    HRESULT STDMETHODCALLTYPE OnDeviceStateChanged(LPCWSTR, DWORD) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE OnDeviceAdded(LPCWSTR) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE OnDeviceRemoved(LPCWSTR) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE OnDefaultDeviceChanged(EDataFlow, ERole, LPCWSTR) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE OnPropertyValueChanged(LPCWSTR, const PROPERTYKEY) override { return S_OK; }
};

static void Audio()
{
    IMMDeviceEnumerator* en = NULL;
    HRESULT hr = CoCreateInstance(__uuidof(MMDeviceEnumerator), NULL, CLSCTX_ALL, __uuidof(IMMDeviceEnumerator), (void**)&en);
    if (!en) { Line("probe audio enumerator: 0x%08lx", hr); return; }
    IMMDeviceCollection* col = NULL;
    UINT count = 0;
    if (SUCCEEDED(en->EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, &col))) { col->GetCount(&count); col->Release(); }
    static Notify notify;
    HRESULT reg = en->RegisterEndpointNotificationCallback(&notify);
    Line("probe audio %u active outputs; device-change notices register 0x%08lx", count, reg);
    if (SUCCEEDED(reg)) en->UnregisterEndpointNotificationCallback(&notify);
    ERole roles[] = { eConsole, eCommunications };
    for (ERole role : roles)
    {
        IMMDevice* dev = NULL;
        if (FAILED(en->GetDefaultAudioEndpoint(eRender, role, &dev))) { Line("probe audio default %s: none", role == eConsole ? "output" : "communications output"); continue; }
        LPWSTR id = NULL;
        dev->GetId(&id);
        char u[300];
        Utf8(id, u, sizeof u);
        CoTaskMemFree(id);
        if (role == eConsole)
        {
            IAudioClient* ac = NULL;
            HRESULT ah = dev->Activate(__uuidof(IAudioClient), CLSCTX_ALL, NULL, (void**)&ac);
            WAVEFORMATEX* mix = NULL;
            HRESULT ex = E_FAIL;
            if (ac && SUCCEEDED(ac->GetMixFormat(&mix))) { ex = ac->IsFormatSupported(AUDCLNT_SHAREMODE_EXCLUSIVE, mix, NULL); }
            ISpatialAudioClient* sp = NULL;
            HRESULT sh = dev->Activate(__uuidof(ISpatialAudioClient), CLSCTX_INPROC_SERVER, NULL, (void**)&sp);
            UINT32 objects = 0;
            if (sp) sp->GetMaxDynamicObjectCount(&objects);
            Line("probe audio default output %s: client 0x%08lx, mix %lu Hz %u ch, exclusive mode with the mix format 0x%08lx, spatial sound 0x%08lx (%u dynamic objects)", u, ah,
                mix ? mix->nSamplesPerSec : 0, mix ? mix->nChannels : 0, ex, sh, objects);
            if (mix) CoTaskMemFree(mix);
            if (sp) sp->Release();
            if (ac) ac->Release();
        }
        else Line("probe audio default communications output %s", u);
        dev->Release();
    }
    en->Release();
}

static void Color()
{
    if (!g_window) return;
    HDC dc = GetDC(g_window);
    wchar_t path[MAX_PATH];
    DWORD size = MAX_PATH;
    BOOL ok = GetICMProfileW(dc, &size, path);
    ReleaseDC(g_window, dc);
    if (!ok) { Line("probe color GetICMProfile: failed (%lu)", GetLastError()); return; }
    char u[600];
    Utf8(path, u, sizeof u);
    Line("probe color the window's monitor profile: %s", u);
    OpenFileProbe("color profile", path);
}

static void Nvapi()
{
    HMODULE nv = LoadLibraryW(L"nvapi64.dll");
    if (!nv) { Line("probe nvidia nvapi64.dll: not loaded (%lu)", GetLastError()); return; }
    typedef void* (__cdecl * Qi)(unsigned);
    Qi q = (Qi)GetProcAddress(nv, "nvapi_QueryInterface");
    if (!q) return;
    typedef int (__cdecl * Init)();
    typedef int (__cdecl * Create)(void**);
    typedef int (__cdecl * Load)(void*);
    typedef int (__cdecl * Find)(void*, const wchar_t*, void**, void*);
    typedef int (__cdecl * Destroy)(void*);
    Init init = (Init)q(0x0150E828);
    Create create = (Create)q(0x0694D52E);
    Load load = (Load)q(0x375DBD6B);
    Find find = (Find)q(0xEEE566B2);
    Destroy destroy = (Destroy)q(0xDAD9CFF8);
    if (!init || !create || !load || !find || !destroy) { Line("probe nvidia NVAPI: functions missing"); return; }
    int si = init();
    void* session = NULL;
    int sc = si == 0 ? create(&session) : -1;
    int sl = sc == 0 ? load(session) : -1;
    // NVDRS_APPLICATION_V1: version, isPredefined, appName, userFriendlyName, launcher (2048 wchar each).
    static BYTE app[4 + 4 + 3 * 4096];
    *(unsigned*)app = (unsigned)sizeof app | (1u << 16);
    void* profile = NULL;
    int sf = sl == 0 ? find(session, L"oxygennotincluded.exe", &profile, app) : -1;
    Line("probe nvidia NVAPI initialize %d, DRS session %d, load the profiles %d, find oxygennotincluded.exe's profile %d (0 = found, -163 = none)", si, sc, sl, sf);
    if (session) destroy(session);
}

static void Standin()
{
    // A program outside (sandbox-audit-windows.sh) made these in the session's namespace: one
    // with its default access list, one open to every AppContainer (WD, AC, S-1-15-2-2). Unqualified, Global\ and the full path.
    DWORD session = 0;
    ProcessIdToSessionId(GetCurrentProcessId(), &session);
    const wchar_t* names[] = { L"OniMoonoAuditStandin", L"OniMoonoAuditStandinOpen" };
    for (const wchar_t* n : names)
    {
        wchar_t full[200];
        swprintf_s(full, L"Global\\%s", n);
        HANDLE a = OpenFileMappingW(FILE_MAP_READ, FALSE, n);
        DWORD ea = a ? 0 : GetLastError();
        HANDLE b = OpenFileMappingW(FILE_MAP_READ, FALSE, full);
        DWORD eb = b ? 0 : GetLastError();
        swprintf_s(full, L"\\Sessions\\%lu\\BaseNamedObjects\\%s", session, n);
        UNICODE_STRING us;
        RtlInitUnicodeString(&us, full);
        OBJECT_ATTRIBUTES oa;
        InitializeObjectAttributes(&oa, &us, OBJ_CASE_INSENSITIVE, NULL, NULL);
        typedef NTSTATUS (NTAPI * OpenSection)(PHANDLE, ACCESS_MASK, POBJECT_ATTRIBUTES);
        HANDLE c = NULL;
        NTSTATUS sc = ((OpenSection)GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "NtOpenSection"))(&c, SECTION_MAP_READ, &oa);
        char u[100];
        Utf8(n, u, sizeof u);
        Line("probe standin section %s: unqualified %s (%lu), Global\\ %s (%lu), \\Sessions\\%lu\\BaseNamedObjects\\ 0x%08lx", u, a ? "ok" : "failed", ea, b ? "ok" : "failed", eb, session, (ULONG)sc);
        if (a) CloseHandle(a);
        if (b) CloseHandle(b);
        if (c) CloseHandle(c);
    }
}

static DWORD WINAPI Probe(void* delay)
{
    t_guard = 1;
    for (int i = 0; i < 600 && !g_window; i++) { EnumWindows(FindWindowProc, 0); if (!g_window) Sleep(500); }
    Sleep((DWORD)(ULONG_PTR)delay * 1000);
    CoInitializeEx(NULL, COINIT_APARTMENTTHREADED);
    BOOL container = FALSE;
    DWORD len;
    HANDLE token;
    OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token);
    GetTokenInformation(token, TokenIsAppContainer, &container, sizeof container, &len);
    CloseHandle(token);
    wchar_t exe[MAX_PATH], profile[MAX_PATH] = L"";
    GetModuleFileNameW(NULL, exe, MAX_PATH);
    GetEnvironmentVariableW(L"USERPROFILE", profile, MAX_PATH);
    char eu[600];
    Utf8(exe, eu, sizeof eu);
    Line("probe begin: %s, %s, window %p", container ? "AppContainer" : "not sandboxed", eu, g_window);
    Gpu(exe);
    Reg(HKEY_CURRENT_USER, L"HKCU", L"Software\\Microsoft\\Windows NT\\CurrentVersion\\AppCompatFlags\\Layers", exe);
    Compat();
    struct { const wchar_t* key; const wchar_t* value; } keys[] = {
        { L"Control Panel\\Cursors", L"Arrow" }, { L"Control Panel\\Cursors", L"CursorBaseSize" }, { L"Control Panel\\Desktop", L"LogPixels" },
        { L"Control Panel\\Desktop", L"WheelScrollLines" }, { L"Control Panel\\Accessibility\\HighContrast", L"Flags" }, { L"Software\\Microsoft\\Accessibility", L"TextScaleFactor" },
        { L"Control Panel\\Mouse", L"MouseSpeed" }, { L"Control Panel\\Keyboard", L"KeyboardDelay" }, { L"Control Panel\\International", L"LocaleName" },
        { L"Keyboard Layout\\Preload", L"1" }, { L"Software\\Microsoft\\CTF\\TIP", NULL }, { L"Software\\Microsoft\\Input\\Settings", NULL }, { L"Software\\Microsoft\\IME", NULL },
        { L"Software\\Microsoft\\Windows NT\\CurrentVersion\\Fonts", L"Ubuntu Mono (TrueType)" },
        { L"Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize", L"AppsUseLightTheme" }, { L"Software\\Microsoft\\Windows\\DWM", L"ColorPrevalence" },
        { L"System\\GameConfigStore", L"GameDVR_Enabled" }, { L"Software\\Microsoft\\GameBar", L"AutoGameModeEnabled" },
        { L"Software\\Microsoft\\Windows\\CurrentVersion\\GameDVR", L"AppCaptureEnabled" }, { L"Software\\Microsoft\\Multimedia\\Audio", L"UserDuckingPreference" },
        { L"Software\\Microsoft\\Windows NT\\CurrentVersion\\ICM", NULL }, { L"Software\\Microsoft\\Avalon.Graphics", NULL }, { L"Software\\Unwinder\\RTSS", NULL },
        { L"Software\\NVIDIA Corporation\\Global", NULL }, { L"Software\\Khronos\\Vulkan\\ImplicitLayers", NULL },
    };
    for (auto& k : keys) Reg(HKEY_CURRENT_USER, L"HKCU", k.key, k.value);
    Reg(HKEY_LOCAL_MACHINE, L"HKLM", L"SOFTWARE\\Khronos\\Vulkan\\ImplicitLayers", NULL);
    Reg(HKEY_LOCAL_MACHINE, L"HKLM", L"SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\AppCompatFlags\\Layers", exe);
    Accessibility();
    Fonts(profile);
    Ime();
    Controllers();
    Audio();
    Color();
    OpenFileProbe("NVIDIA profiles", L"C:\\ProgramData\\NVIDIA Corporation\\Drs\\nvdrsdb0.bin");
    Nvapi();
    Standin();
    Line("probe done");
    CoUninitialize();
    return 0;
}

// ----- the start ---------------------------------------------------------------------------

extern "C" __declspec(dllexport) void AuditStart(const wchar_t* out, int probeDelaySeconds)
{
    g_t0 = GetTickCount64();
    InitializeCriticalSection(&g_outLock);
    g_out = CreateFileW(out, FILE_APPEND_DATA, FILE_SHARE_READ, NULL, OPEN_ALWAYS, 0, NULL);
    if (g_out == INVALID_HANDLE_VALUE) return;
    BOOL container = FALSE;
    DWORD len;
    HANDLE token;
    OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token);
    GetTokenInformation(token, TokenIsAppContainer, &container, sizeof container, &len);
    CloseHandle(token);
    Line("audit pid %lu, %s", GetCurrentProcessId(), container ? "AppContainer" : "not sandboxed");
    g_queryObject = (QueryObjectFn)GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "NtQueryObject");
    g_recs = (Rec*)VirtualAlloc(NULL, sizeof(Rec) * NRECS, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    HMODULE self = NULL;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCWSTR)&AuditStart, &self);
    const wchar_t* skip[] = { L"ntdll.dll", L"kernelbase.dll", L"kernel32.dll", L"advapi32.dll", L"sechost.dll", L"win32u.dll" };
    for (int i = 0; i < 6; i++) g_skip[i] = GetModuleHandleW(skip[i]);
    g_skip[6] = self;
    if (const char* watch = getenv("ONI_TEST_SANDBOX_AUDIT_WATCH")) MultiByteToWideChar(CP_UTF8, 0, watch, -1, g_watchName, 63);
    if (!getenv("ONI_TEST_SANDBOX_AUDIT_NOHOOK")) Install();
    Line("audit hooks installed");
    CloseHandle(CreateThread(NULL, 0, Writer, NULL, 0, NULL));
    if (probeDelaySeconds >= 0) CloseHandle(CreateThread(NULL, 0, Probe, (void*)(ULONG_PTR)probeDelaySeconds, 0, NULL));
}
