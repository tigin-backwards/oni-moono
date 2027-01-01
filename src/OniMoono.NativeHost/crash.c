/* Native crash records of the Windows player (ARCHITECTURE §7, "Native crashes").
 *
 * A crash in native code (the GPU driver, Klei's SimDLL, a mod's library, the runtime) has no
 * managed exception, so the player's log just stops. This leaves a record of it in Player.log: the
 * exception and the module and offset it happened at, the thread, a short native stack, how the
 * process ended, and a small minidump beside the log.
 *
 * What sees what (measured with .NET 10; ARCHITECTURE has the table):
 *  - A fault in native code called from managed code (a P/Invoke: the GL driver on the main or GL
 *    thread, SimDLL) reaches no unhandled-exception filter: the runtime's personality routine finds
 *    a corrupting exception reaching a managed frame, prints "Fatal error." to standard error and
 *    calls TerminateProcess. Only a vectored handler sees it, at first chance, where native code
 *    may still handle it. So the vectored handler, added after the runtime's, only notes it in the
 *    shared record; the runtime's own vectored handler comes first and ends the search for faults
 *    in managed code (null references, the mods' stack probes), so those never reach it.
 *  - A fault on a thread with no managed frames reaches the unhandled-exception filter, which is
 *    the runtime's, set at its start; ours replaces it once the runtime is up and calls it after.
 *  - __fastfail, a /GS check, abort() of the static C runtime and TerminateProcess skip every
 *    handler: only the exit code tells, and for a fast fail Windows Error Reporting's event
 *    (wer_record). Windows Error Reporting itself sees a fast fail while the game still exists,
 *    and calls our helper in WerFault.exe (wer_helper.c, moono_crash_wer), which asks the watcher
 *    for the dump as the game's filter does.
 * So the record is written by a watcher, a second OniMoono.exe started before the runtime, which
 * waits for the game to end. When it ends without the player's own exit, the watcher appends what
 * the game noted (a fault noted at first chance when its exit code is that fault's, else as an
 * earlier fault before the end's own record), the runtime's
 * "Fatal error." text from standard error (which passes through the watcher on its way to where it
 * went before), and the exit code. Writing after the end also keeps the lines from being written
 * over: the log's own writer writes at its own offset. The watcher writes the minidump from outside
 * while the game is suspended, when the game (or the helper) asks, or when the runtime starts its
 * "Fatal error." text, so a fault the native code handles never costs a dump. It also writes a
 * small dump when Windows calls the game's window hung (hang_tick, #136).
 *
 * In the crashing process nothing allocates: the fault is copied into the shared record and a
 * thread made at start formats it there (the faulting thread may have no stack left), behind a
 * structured exception handler of its own. */

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <dbghelp.h>
#include <intrin.h>
#include <stdio.h>
#include <stdlib.h>
#include <wchar.h>
#include <winevt.h>
#include <werapi.h>
#include <psapi.h>
#include "crash.h"
#include "crash_common.h"
#include "crash_dialog.h"
#include "crash_wer.h"
#include "crash_window.h"

#define TEXT_MOST 12288
#define RUNTIME_TEXT_MOST CRASH_RUNTIME_TEXT_MOST
#define PATH_MOST 1024
#define PREFIX_MOST CRASH_HIDE_MOST
#define FRAMES_MOST 24   /* frames (or runs of one) in the stack line */
#define WALK_MOST 96

#define CLR_EXCEPTION 0xE0434352u
#define STATUS_HEAP_CORRUPTION_CODE 0xC0000374u
#define STATUS_STACK_BUFFER_OVERRUN_CODE 0xC0000409u

enum { SEEN_NONE, SEEN_FIRST_CHANCE, SEEN_UNHANDLED };
enum { HANG_NONE, HANG_HUNG, HANG_RECOVERED };

/* Hangs (ARCHITECTURE §7, "Hangs"): the watcher's record of the game's window not answering
 * Windows, shared with the player (NativeCrashes.Frame), which logs `line` once `episodes` moves. */
typedef struct
{
    volatile LONG episodes;          /* hang episodes over; moved after `line` is written */
    volatile LONG state;             /* HANG_*: HANG_HUNG once the episode's dump is written or refused */
    volatile LONG frame;             /* the player's: the last frame it started, -1 before the first */
    LONG reserved;
    char line[1536];                 /* the last episode's log line, UTF-8, without "[engine] " */
} hang_slot_t;

/* The record the game and the watcher share (a page-aligned view, so the CONTEXT is aligned). */
typedef struct
{
    CONTEXT context;
    EXCEPTION_RECORD record;
    EXCEPTION_POINTERS pointers;     /* the two above, at the game's addresses */
    ULONG64 pointers_in_game;        /* &pointers in the game, for MINIDUMP_EXCEPTION_INFORMATION */
    volatile LONG installed;         /* the player gave the log's path */
    volatile LONG clean;             /* the player exits on purpose, with clean_code */
    DWORD clean_code;
    volatile LONG seen;              /* SEEN_*: what text holds */
    DWORD seen_code, seen_thread;
    ULONGLONG seen_tick;
    DWORD dumps;                     /* 0: no dump, 1: a minidump, 2: one with the process's memory */
    DWORD text_length;
    char text[TEXT_MOST];            /* the fault's lines, UTF-8 */
    wchar_t log_path[PATH_MOST];
    wchar_t prefix[PREFIX_MOST][PATH_MOST / 2];   /* personal paths, as the log hides them */
    wchar_t replacement[PREFIX_MOST][32];
    wchar_t fault_module[64];        /* the noted fault's module, for the crash window */
    /* For the crash window (moono_crash_describe), as the game gives them. */
    wchar_t version[64], game_build[32], language[16], gpu[128];
    wchar_t hardware[128];           /* the memory's type and speed for the details: "DDR4-3600 (XMP/EXPO or OC)" */
    volatile LONG mods;              /* enabled mods; -1 unknown */
    volatile LONG dialog_off;        /* --crash-dialog off (or a run with --run-home) */
    /* A failure the game saw itself (moono_crash_failure): CW_FAIL_*, and why, in English. */
    volatile LONG failure;
    wchar_t failure_text[1024];
    volatile ULONG64 window;         /* the game's window (HWND), 0 before it opens */
    DWORD main_thread;               /* the game's main thread, for the hang record */
    hang_slot_t hang;                /* what the watcher saw of hangs (moono_crash_hang_slot) */
    crash_wer_slot wer;              /* the helper's crash (wer_helper.c) */
    volatile LONG wer_added;         /* the game added the helper's registry value (moono_crash_wer) */
    volatile LONG wer_test;          /* and, a test run, the watcher removes it at the end */
    wchar_t wer_dll[PATH_MOST];      /* the helper's path, the value's name */
    wchar_t save_path[PATH_MOST];    /* the save the game last loaded or wrote, for the crash zip */
    /* The last fault the runtime may end the process for itself (first_of_all), as the game saw
     * it before the runtime's vectored handler: the dump's exception when the runtime's
     * "Fatal error." or "Stack overflow." text follows (oni-moono-crashes#4). */
    CONTEXT fatal_context;
    EXCEPTION_RECORD fatal_record;
    EXCEPTION_POINTERS fatal_pointers;   /* the two above, at the game's addresses */
    ULONG64 fatal_pointers_in_game;
    volatile LONG fatal_writing;     /* a thread copies one in */
    DWORD fatal_thread;
    volatile ULONGLONG fatal_tick;   /* 0: none yet; moved after the copy */
    volatile LONG fatal_low;         /* it is an access in the first 64 KB, in the runtime's own code */
    /* The sandbox (moono_crash_child_watch): the watcher process as a handle in the game, set by
     * the launcher that started both before the game runs; 0 otherwise. */
    volatile ULONG64 watcher_in_game;
    /* The sandbox's game, which the watcher ends once its fatal error (a dump for it written) is
     * DYING_GRACE old and it still runs: from the sandbox, Windows Error Reporting kept such a
     * game alive for minutes. Set by the launcher. */
    volatile LONG sandboxed;
    /* The sandbox's game asks for the dump from the runtime's RaiseFailFastException (fail_fast):
     * the dump is of the runtime's fault (runtime_fault), not of a noted one. */
    volatile LONG fail_fast;
    /* The game's window is hidden on purpose: the sandbox's launcher shows the game in a window
     * of its own (PROTOTYPE, docs/research/sandbox-overlay.md), and the game's thread still takes
     * its hidden window's messages, which is what IsHungAppWindow asks. */
    volatile LONG window_hidden;
    /* The game ended through ExitProcess (DllMain's detach at the process's end): an exit from
     * inside, which TerminateProcess (taskkill /F, Process.Kill) never makes. */
    volatile LONG exit_process;
    volatile ULONG64 error_pipe;     /* the game's standard error to the watcher (stderr_to), as its handle there; 0: none */
    /* What the main thread and the device thread are in (crash_common.h, Breadcrumbs.cs). */
    crash_crumbs crumbs;
} shared_t;

/* The sandbox's launcher's own values for the watcher (moono_crash_child_trust): in the sandbox
 * the record above is the game's to write, so the watcher takes the paths it writes, deletes,
 * zips or shows from here and never from the record (docs/SANDBOX.md, "The crash watcher"). A
 * mapping the launcher makes and gives the watcher alone; the watcher keeps a copy. */
typedef struct
{
    wchar_t log_path[PATH_MOST];     /* Player.log; the dumps go beside it */
    wchar_t save_folder[PATH_MOST];  /* a save the crash zip may take is a .sav under it */
    wchar_t prefix[PREFIX_MOST][PATH_MOST / 2];
    wchar_t replacement[PREFIX_MOST][32];
} trusted_t;

/* ---- text into preallocated buffers ------------------------------------------------------- */

typedef struct { char *at; DWORD length, most; } out_t;

static void put(out_t *o, const char *s)
{
    while (*s && o->length + 1 < o->most) o->at[o->length++] = *s++;
    o->at[o->length] = 0;
}

static void put_hex(out_t *o, ULONG64 v, int digits)
{
    char b[20];
    int n = 0;
    do { b[n++] = "0123456789ABCDEF"[v & 15]; v >>= 4; } while (v || n < digits);
    put(o, "0x");
    char s[2] = { 0, 0 };
    while (n) { s[0] = b[--n]; put(o, s); }
}

static void put_dec(out_t *o, ULONG64 v)
{
    char b[24];
    int n = 0;
    do { b[n++] = (char)('0' + v % 10); v /= 10; } while (v);
    char s[2] = { 0, 0 };
    while (n) { s[0] = b[--n]; put(o, s); }
}

static void put_wide(out_t *o, const wchar_t *s)
{
    if (o->length + 1 >= o->most) return;
    int n = WideCharToMultiByte(CP_UTF8, 0, s, -1, o->at + o->length, (int)(o->most - o->length - 1), NULL, NULL);
    if (n > 0) o->length += (DWORD)n - 1;
    o->at[o->length] = 0;
}

static int same_char(wchar_t a, wchar_t b)
{
    if (a == L'/') a = L'\\';
    if (b == L'/') b = L'\\';
    if (a >= L'A' && a <= L'Z') a = (wchar_t)(a + 32);
    if (b >= L'A' && b <= L'Z') b = (wchar_t)(b + 32);
    return a == b;
}

/* The watcher's copy of the launcher's values (trusted_t), in the sandbox; NULL otherwise, when
 * the record's own are used (the game outside the sandbox can write anything the watcher can). */
static const trusted_t *trusted;
static trusted_t trusted_copy;
static shared_t *shared;   /* the record (defined with the game's state below) */

/* Player.log's path: the launcher's in the sandbox, the record's otherwise. */
static const wchar_t *log_path_of(void) { return trusted ? trusted->log_path : shared->log_path; }

/* The personal folders to hide and their replacements: the launcher's in the sandbox. */
static const wchar_t (*hide_prefix(const shared_t *s))[PATH_MOST / 2] { return trusted ? trusted->prefix : s->prefix; }
static const wchar_t (*hide_replacement(const shared_t *s))[32] { return trusted ? trusted->replacement : s->replacement; }

/* A path with the personal folders replaced, as the log's own lines have them. */
static void put_path(out_t *o, const shared_t *s, const wchar_t *path)
{
    const wchar_t (*prefixes)[PATH_MOST / 2] = hide_prefix(s);
    const wchar_t (*replacements)[32] = hide_replacement(s);
    for (int i = 0; i < PREFIX_MOST; i++)
    {
        const wchar_t *prefix = prefixes[i];
        if (!prefix[0] || wmemchr(prefix, 0, PATH_MOST / 2) == NULL) continue;
        size_t n = 0;
        while (prefix[n] && path[n] && same_char(prefix[n], path[n])) n++;
        if (prefix[n] == 0 && (path[n] == 0 || path[n] == L'\\' || path[n] == L'/'))
        {
            if (wmemchr(replacements[i], 0, 32)) put_wide(o, replacements[i]);
            put_wide(o, path + n);
            return;
        }
    }
    put_wide(o, path);
}

static const char *exception_name(DWORD code)
{
    switch (code)
    {
    case 0xC0000005: return "access violation";
    case 0xC0000006: return "in-page error";
    case 0xC000001D: return "illegal instruction";
    case 0xC0000096: return "privileged instruction";
    case 0xC0000094: return "integer division by zero";
    case 0xC0000095: return "integer overflow";
    case 0xC00000FD: return "stack overflow";
    case 0x80000002: return "misaligned data";
    case 0xC000008C: return "array bounds exceeded";
    case 0xC000008D: case 0xC000008E: case 0xC000008F: case 0xC0000090: case 0xC0000091: case 0xC0000092: case 0xC0000093:
    case 0xC00002B4: case 0xC00002B5: return "floating-point exception";
    case 0xC0000374: return "heap corruption";
    case 0xC0000409: return "fast fail: __fastfail, a /GS check, abort() or an invalid parameter";
    case 0xC0000420: return "assertion failure";
    case 0xC0000602: return "fail fast";
    case 0x80000003: return "breakpoint";
    case 0xE06D7363: return "C++ exception nothing caught";
    case 0xE0434352: return ".NET exception";
    case 0x80131623: return ".NET Environment.FailFast";
    case 0x800703E9: return ".NET stack overflow";
    case 0x80131506: return ".NET internal error";
    case 0xC000013A: return "Ctrl+C";
    case 0x40010004: return "ended by Windows (log off or shut down)";
    case 0xFFFFFFFF: return "ended from outside (Task Manager or another program)";
    case 0xCFFFFFFF: return "ended by Windows as not responding (a hang)";
    default: return NULL;
    }
}

/* Faults that end the process unless something handles them. */
static int is_fault(DWORD code)
{
    switch (code)
    {
    case 0xC0000005: case 0xC0000006: case 0xC000001D: case 0xC0000096: case 0xC0000094: case 0xC0000095:
    case 0xC00000FD: case 0x80000002: case 0xC000008C: case 0xC000008D: case 0xC000008E: case 0xC000008F:
    case 0xC0000090: case 0xC0000091: case 0xC0000092: case 0xC0000093: case 0xC00002B4: case 0xC00002B5:
    case 0xC0000374: case 0xC0000409:
        return 1;
    default:
        return 0;
    }
}

/* ---- the game's side ---------------------------------------------------------------------- */

static shared_t *shared;
static int is_game;                         /* this process is the game (not its watcher) */
static HANDLE dump_wanted, dump_written;   /* events: game to watcher, watcher to game */
static HANDLE watcher;                      /* the watcher process, once started */
static HANDLE shared_map;                   /* the shared record's mapping */
static DWORD main_thread;
static HANDLE format_wanted, format_done;
static DWORD formatter_thread;
static volatile LONG noting;
static LPTOP_LEVEL_EXCEPTION_FILTER runtime_filter;
typedef HRESULT (WINAPI *get_thread_description_fn)(HANDLE, PWSTR *);
static get_thread_description_fn get_thread_description;

/* `n` bytes of the record appended to the log, the personal paths hidden in every line as the
 * log's own lines have them: the runtime's text, the driver's events and paths put_path did not
 * see (a profile named by the user name elsewhere, /mnt/c/Users/NAME). No allocation: the game's
 * crash handler writes with it when no watcher runs. */
static void write_log(const char *text, DWORD n)
{
    static char folders[PREFIX_MOST][PATH_MOST * 3 / 2], replacements_8[PREFIX_MOST][96];
    static char scrubbed[64 * 1024];   /* the watcher's record (crash_watch) and room to grow */
    crash_hide hide = { 1, 0, { 0 }, { 0 } };
    const wchar_t (*prefixes)[PATH_MOST / 2] = hide_prefix(shared);
    const wchar_t (*replacements)[32] = hide_replacement(shared);
    for (int i = 0; i < PREFIX_MOST && prefixes[i][0]; i++, hide.count++)
    {
        if (!wmemchr(prefixes[i], 0, PATH_MOST / 2) || WideCharToMultiByte(CP_UTF8, 0, prefixes[i], -1, folders[i], (int)sizeof folders[i], NULL, NULL) <= 0) folders[i][0] = 0;
        if (!wmemchr(replacements[i], 0, 32) || WideCharToMultiByte(CP_UTF8, 0, replacements[i], -1, replacements_8[i], (int)sizeof replacements_8[i], NULL, NULL) <= 0) replacements_8[i][0] = 0;
        hide.path[i] = folders[i];
        hide.replacement[i] = replacements_8[i];
    }
    size_t length = crash_scrub(&hide, text, n, scrubbed, sizeof scrubbed);
    /* Not through a reparse point at the log itself (the watcher's own process also follows no
     * junction the sandbox could have made: watcher_protect). */
    HANDLE log = CreateFileW(log_path_of(), FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, NULL, OPEN_EXISTING,
                             FILE_ATTRIBUTE_NORMAL | (trusted ? FILE_FLAG_OPEN_REPARSE_POINT : 0), NULL);
    if (log == INVALID_HANDLE_VALUE) return;
    DWORD done;
    WriteFile(log, scrubbed, (DWORD)length, &done, NULL);
    FlushFileBuffers(log);
    CloseHandle(log);
}

static wchar_t module_path[PATH_MOST];
static CONTEXT walk;
static ULONG64 frames[WALK_MOST];   /* 0: outside any module */

/* The loaded module holding an address, its file name and its offset there. */
static ULONG64 module_of(ULONG64 address, const wchar_t **name)
{
    PVOID base = NULL;
    if (!RtlPcToFileHeader((PVOID)address, &base) || base == NULL) return 0;
    DWORD n = GetModuleFileNameW((HMODULE)base, module_path, PATH_MOST);
    if (n == 0 || n >= PATH_MOST) { module_path[0] = 0; *name = L"?"; return (ULONG64)base; }
    const wchar_t *slash = wcsrchr(module_path, L'\\');
    *name = slash ? slash + 1 : module_path;
    return (ULONG64)base;
}

/* The file version from a loaded module's own version resource (no file read, no allocation). */
static int module_version(ULONG64 base, WORD version[4])
{
    HRSRC resource = FindResourceW((HMODULE)base, MAKEINTRESOURCEW(1), MAKEINTRESOURCEW(16) /* RT_VERSION */);
    if (!resource) return 0;
    DWORD size = SizeofResource((HMODULE)base, resource);
    HGLOBAL loaded = LoadResource((HMODULE)base, resource);
    const BYTE *data = loaded ? (const BYTE *)LockResource(loaded) : NULL;
    if (!data) return 0;
    for (DWORD i = 0; i + sizeof(VS_FIXEDFILEINFO) <= size; i += 4)
    {
        const VS_FIXEDFILEINFO *info = (const VS_FIXEDFILEINFO *)(data + i);
        if (info->dwSignature != 0xFEEF04BD) continue;
        version[0] = HIWORD(info->dwFileVersionMS); version[1] = LOWORD(info->dwFileVersionMS);
        version[2] = HIWORD(info->dwFileVersionLS); version[3] = LOWORD(info->dwFileVersionLS);
        return 1;
    }
    return 0;
}

static void put_frame(out_t *o, ULONG64 ip)
{
    const wchar_t *name;
    ULONG64 base = module_of(ip, &name);
    put_wide(o, name);
    put(o, "+");
    put_hex(o, ip - base, 1);
}

/* The fault in shared->record and ->context as two lines: what, where, which thread; the stack. */
static void format_fault(void)
{
    out_t o = { shared->text, 0, TEXT_MOST };
    const EXCEPTION_RECORD *r = &shared->record;
    DWORD code = r->ExceptionCode;
    ULONG64 ip = (ULONG64)r->ExceptionAddress;
    put(&o, "[engine] native crash: ");
    put_hex(&o, code, 8);
    const char *name = exception_name(code);
    if (name) { put(&o, " "); put(&o, name); }
    if ((code == 0xC0000005 || code == 0xC0000006) && r->NumberParameters >= 2)
    {
        ULONG_PTR how = r->ExceptionInformation[0];
        put(&o, how == 1 ? " (writing " : how == 8 ? " (executing " : " (reading ");
        put_hex(&o, r->ExceptionInformation[1], 1);
        put(&o, ")");
    }
    put(&o, " in ");
    const wchar_t *module;
    ULONG64 base = module_of(ip, &module);
    shared->fault_module[0] = 0;
    if (base)
    {
        wcsncpy_s(shared->fault_module, 64, module, _TRUNCATE);
        put_wide(&o, module);
        put(&o, "+");
        put_hex(&o, ip - base, 1);
        WORD v[4];
        put(&o, " (");
        if (module_version(base, v))
        {
            for (int i = 0; i < 4; i++) { if (i) put(&o, "."); put_dec(&o, v[i]); }
            put(&o, ", ");
        }
        put_path(&o, shared, module_path);
        put(&o, ")");
    }
    else
    {
        put_hex(&o, ip, 1);
        put(&o, " (no module: generated code)");
    }
    DWORD thread = shared->seen_thread;
    put(&o, " on thread ");
    put_dec(&o, thread);
    if (thread == main_thread) put(&o, " (main)");
    /* The thread's name (.NET names its threads' descriptions); the heap may be the broken thing. */
    if (get_thread_description && code != STATUS_HEAP_CORRUPTION_CODE)
    {
        HANDLE handle = OpenThread(THREAD_QUERY_LIMITED_INFORMATION, FALSE, thread);
        PWSTR description = NULL;
        if (handle && SUCCEEDED(get_thread_description(handle, &description)) && description)
        {
            if (description[0]) { put(&o, " \""); put_wide(&o, description); put(&o, "\""); }
            LocalFree(description);
        }
        if (handle) CloseHandle(handle);
    }
    put(&o, "\r\n");

    /* The native stack: module+offset per frame, through the unwind data (the runtime registers
     * its generated code's). Runs of frames outside any module (managed code) are counted. */
    put(&o, "[engine] native crash stack: ");
    walk = shared->context;
    int count = 0;
    while (count < WALK_MOST && walk.Rip)
    {
        ULONG64 at = walk.Rip, sp = walk.Rsp;
        PVOID image_base = NULL;
        frames[count++] = RtlPcToFileHeader((PVOID)at, &image_base) && image_base ? at : 0;
        DWORD64 image = 0;
        PRUNTIME_FUNCTION function = RtlLookupFunctionEntry(at, &image, NULL);
        if (function)
        {
            PVOID handler_data;
            DWORD64 frame;
            RtlVirtualUnwind(UNW_FLAG_NHANDLER, image, at, function, &walk, &handler_data, &frame, NULL);
        }
        else
        {
            walk.Rip = *(ULONG64 *)walk.Rsp;
            walk.Rsp += 8;
        }
        if (walk.Rsp <= sp) break;
    }
    /* Runs of one frame (recursion) and of frames outside any module (generated code) as one. */
    for (int i = 0, groups = 0; i < count && groups < FRAMES_MOST; groups++)
    {
        int run = 1;
        while (i + run < count && frames[i + run] == frames[i]) run++;
        if (groups) put(&o, ", ");
        if (frames[i]) put_frame(&o, frames[i]);
        else { put_dec(&o, (ULONG64)run); put(&o, run == 1 ? " frame of generated code" : " frames of generated code"); }
        if (frames[i] && run > 1) { put(&o, " (x"); put_dec(&o, (ULONG64)run); put(&o, ")"); }
        i += run;
    }
    if (count == WALK_MOST && walk.Rip) put(&o, ", ...");
    put(&o, "\r\n");
    shared->text_length = o.length;
}

static DWORD WINAPI formatter(void *unused)
{
    (void)unused;
    while (WaitForSingleObject(format_wanted, INFINITE) == WAIT_OBJECT_0)
    {
        __try
        {
            format_fault();
        }
        __except (EXCEPTION_EXECUTE_HANDLER)
        {
            /* Keep what was written; the stack is the likely part to fail (a broken stack). */
            out_t o = { shared->text, shared->text_length ? shared->text_length : (DWORD)strlen(shared->text), TEXT_MOST };
            put(&o, " (the rest could not be read)\r\n");
            shared->text_length = o.length;
        }
        SetEvent(format_done);
    }
    return 0;
}

/* KERNELBASE.dll, where RaiseException raises. */
static void *raise_base;

/* The noted fault raised again by native code that caught it: a C++ `throw;` in a `catch (...)`, as
 * SimDLL's around a part of its messages, calls RaiseException with the fault's code and
 * parameters. Its place is RaiseException's, which says nothing of the fault. */
static int raised_again(const EXCEPTION_RECORD *r)
{
    void *base = NULL;
    return shared->seen_thread == GetCurrentThreadId() && shared->text_length
           && shared->record.ExceptionCode == r->ExceptionCode && shared->record.ExceptionAddress != r->ExceptionAddress
           && shared->record.NumberParameters == r->NumberParameters
           && memcmp(shared->record.ExceptionInformation, r->ExceptionInformation, r->NumberParameters * sizeof r->ExceptionInformation[0]) == 0
           && raise_base && RtlPcToFileHeader(r->ExceptionAddress, &base) && base == raise_base;
}

/* Copies the fault into the shared record and has the formatter write it out (one raised again
 * keeps the first's); with `how` SEEN_UNHANDLED (it ends the process), the watcher then writes the
 * minidump. */
static void note(EXCEPTION_POINTERS *e, LONG how)
{
    if (GetCurrentThreadId() == formatter_thread) return;
    if (InterlockedCompareExchange(&noting, 1, 0) != 0) return; /* another thread's fault is being noted */
    if (raised_again(e->ExceptionRecord)) shared->seen_tick = GetTickCount64();
    else
    {
        shared->record = *e->ExceptionRecord;
        shared->record.ExceptionRecord = NULL;
        shared->context = *e->ContextRecord;
        shared->seen_code = e->ExceptionRecord->ExceptionCode;
        shared->seen_thread = GetCurrentThreadId();
        shared->seen_tick = GetTickCount64();
        shared->text_length = 0;
        shared->text[0] = 0;
        SetEvent(format_wanted);
        WaitForSingleObject(format_done, how == SEEN_UNHANDLED ? 10000 : 2000);
    }
    InterlockedExchange(&shared->seen, how);
    if (how == SEEN_UNHANDLED && watcher && shared->dumps)
    {
        HANDLE waits[2] = { dump_written, watcher };
        SetEvent(dump_wanted);
        WaitForMultipleObjects(2, waits, FALSE, 60000);
    }
    else if (how == SEEN_UNHANDLED && !watcher)
    {
        /* No watcher to write it after the end: written now, as the log's last lines. */
        write_log(shared->text, shared->text_length);
    }
    InterlockedExchange(&noting, 0);
}

/* coreclr.dll's image, [runtime_low, runtime_low + runtime_size), as the player's install found
 * it (the runtime is up by then): first_of_all's test for a fault in the runtime's own code. */
static ULONG_PTR runtime_low, runtime_size;

/* Before the runtime's vectored handler: a fault it may turn into the end of the process itself,
 * in managed code where it formats no record of ours ("Fatal error." with an
 * AccessViolationException, oni-moono-crashes#4; "Stack overflow."), or in its own code (the GC's
 * "Internal CLR error. (0x80131506)" on a GC thread), kept for the dump's exception. Its record and
 * context are gone by then: the runtime's handler moves the thread on to its own throw, or ends the
 * process from inside the handler, so no handler after it sees the fault. A null reference in
 * managed code (an access in the first 64 KB, the runtime's NullReferenceException, which code may
 * catch) and every other exception cost two compares; one in the runtime's code, as its fatal
 * errors and its helpers' null references are, costs two more and the copy (marked
 * fatal_low: the watcher trusts it for less time); managed throws never come here. No formatting
 * and no waiting: the watcher takes it only when the runtime's text follows. */
static LONG CALLBACK first_of_all(EXCEPTION_POINTERS *e)
{
    const EXCEPTION_RECORD *r = e->ExceptionRecord;
    DWORD code = r->ExceptionCode;
    LONG low = 0;
    if (code == 0xC0000005)
    {
        if (r->NumberParameters < 2) return EXCEPTION_CONTINUE_SEARCH;
        if (r->ExceptionInformation[1] < 0x10000)
        {
            if ((ULONG_PTR)r->ExceptionAddress - runtime_low >= runtime_size) return EXCEPTION_CONTINUE_SEARCH;
            low = 1;
        }
    }
    else if (code != 0xC00000FD) return EXCEPTION_CONTINUE_SEARCH;
    if (InterlockedCompareExchange(&shared->fatal_writing, 1, 0) != 0) return EXCEPTION_CONTINUE_SEARCH;
    shared->fatal_tick = 0;
    shared->fatal_record = *r;
    shared->fatal_record.ExceptionRecord = NULL;
    shared->fatal_context = *e->ContextRecord;
    shared->fatal_thread = GetCurrentThreadId();
    shared->fatal_low = low;
    InterlockedExchange64((volatile LONG64 *)&shared->fatal_tick, (LONG64)GetTickCount64());
    InterlockedExchange(&shared->fatal_writing, 0);
    return EXCEPTION_CONTINUE_SEARCH;
}

/* After the runtime's vectored handler: a fault it left alone, so not in managed code. */
static LONG CALLBACK first_chance(EXCEPTION_POINTERS *e)
{
    DWORD code = e->ExceptionRecord->ExceptionCode;
    if (!is_fault(code)) return EXCEPTION_CONTINUE_SEARCH;
    /* Heap corruption is raised just before the heap ends the process; nothing handles it. */
    note(e, code == STATUS_HEAP_CORRUPTION_CODE || code == STATUS_STACK_BUFFER_OVERRUN_CODE ? SEEN_UNHANDLED : SEEN_FIRST_CHANCE);
    return EXCEPTION_CONTINUE_SEARCH;
}

/* Nothing handled it: noted, then the runtime's filter (which passes it on to Windows). A managed
 * exception is the player's to log. */
static LONG WINAPI unhandled(EXCEPTION_POINTERS *e)
{
    if (e->ExceptionRecord->ExceptionCode != CLR_EXCEPTION) note(e, SEEN_UNHANDLED);
    return runtime_filter ? runtime_filter(e) : EXCEPTION_CONTINUE_SEARCH;
}

/* The runtime's fatal errors in the sandbox (its "Fatal error." for a fault reaching managed code,
 * Environment.FailFast, a stack overflow) end in RaiseFailFastException. From an LPAC process
 * Windows Error Reporting can't take it, and Windows shows its hard-error box instead ("Exception
 * Processing Message 0xc0000005"), whatever the error mode, with the game waiting behind it. So
 * the runtime's import of it is ours there: the watcher writes the dump first (the game would end
 * at once without the box), then the real one with FAIL_FAST_NO_HARD_ERROR_DLG. */
typedef VOID (WINAPI *raise_fail_fast_fn)(PEXCEPTION_RECORD, PCONTEXT, DWORD);
static raise_fail_fast_fn real_fail_fast;

static VOID WINAPI fail_fast(PEXCEPTION_RECORD record, PCONTEXT context, DWORD flags)
{
    if (watcher && shared->dumps)
    {
        HANDLE waits[2] = { dump_written, watcher };
        InterlockedExchange(&shared->fail_fast, 1);
        SetEvent(dump_wanted);
        WaitForMultipleObjects(2, waits, FALSE, 60000);
    }
    real_fail_fast(record, context, flags | FAIL_FAST_NO_HARD_ERROR_DLG);
}

/* `module`'s import of `name` (from any library) pointed at `to`; the old target, or NULL. */
static void *patch_import(HMODULE module, const char *name, void *to)
{
    BYTE *base = (BYTE *)module;
    IMAGE_NT_HEADERS *nt = (IMAGE_NT_HEADERS *)(base + ((IMAGE_DOS_HEADER *)base)->e_lfanew);
    IMAGE_DATA_DIRECTORY dir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (!dir.VirtualAddress) return NULL;
    for (IMAGE_IMPORT_DESCRIPTOR *d = (IMAGE_IMPORT_DESCRIPTOR *)(base + dir.VirtualAddress); d->Name; d++)
    {
        if (!d->OriginalFirstThunk) continue;
        IMAGE_THUNK_DATA *names = (IMAGE_THUNK_DATA *)(base + d->OriginalFirstThunk);
        IMAGE_THUNK_DATA *slots = (IMAGE_THUNK_DATA *)(base + d->FirstThunk);
        for (; names->u1.AddressOfData; names++, slots++)
        {
            if (IMAGE_SNAP_BY_ORDINAL(names->u1.Ordinal)) continue;
            if (strcmp((const char *)((IMAGE_IMPORT_BY_NAME *)(base + names->u1.AddressOfData))->Name, name) != 0) continue;
            DWORD old;
            if (!VirtualProtect(&slots->u1.Function, sizeof slots->u1.Function, PAGE_READWRITE, &old)) return NULL;
            void *was = (void *)(ULONG_PTR)slots->u1.Function;
            slots->u1.Function = (ULONG_PTR)to;
            VirtualProtect(&slots->u1.Function, sizeof slots->u1.Function, old, &old);
            return was;
        }
    }
    return NULL;
}

/* ---- our filter stays first (ARCHITECTURE §7, "Native crashes") ---------------------------------
 * SimDLL's own crash handling (crashdump.cpp in its PDB) makes SimDLLUnhandledExceptionFilter the
 * top-level filter on every SIM_Initialize, without chaining to the one before. It writes
 * SimDLL_CRASH_*.dmp to the working folder, hands the game's handler (Sim.DLL_MessageHandler) the
 * stack, which opens Klei's crash screen on a later frame, and then yields on the faulting thread
 * forever: the game ends only when the player quits from that screen, and never when the fault
 * was on the main thread, which then can't draw it. Replacements of SimDLL (Multithreaded
 * Simulation's Rust SimDLL, loaded by its mod from its own folder as a .sim file) do the same.
 *
 * So, once ours is installed, every module's import of SetUnhandledExceptionFilter (kernel32's or
 * an api-ms-win-core-errorhandling set's) points here: the modules loaded then, and each one
 * loaded later (LdrRegisterDllNotification, whatever loads it and whatever its extension). A
 * module's filter is recorded, never installed or called, and ours stays the top-level one for
 * every native fault, with our record, dump and crash window. The runtime's own calls (coreclr.dll)
 * still change the filter ours passes on to (runtime_filter). kernel32's export calls through its
 * own import, so a caller that found the function with GetProcAddress comes here too; one that
 * calls KERNELBASE's directly does not. */
#define SET_ASIDE_MOST 16
typedef struct { void *base; LONG count; } set_aside_t;
static set_aside_t set_aside[SET_ASIDE_MOST];
static volatile LONG set_aside_count;
static LPTOP_LEVEL_EXCEPTION_FILTER asked_filter;
/* What keep_ours and the load hook go by, in a page of its own, read-only once filled
 * (keep_ours_first): our own bases (OniMoonoHost.dll's, which installs our filter, and OniMoono.exe's),
 * the runtime's, and Windows' SetUnhandledExceptionFilter (kernel32's and KERNELBASE's). */
typedef struct { void *own_base, *exe_base, *runtime_base; FARPROC real[2]; } keep_t;
static const keep_t *keep;

static LPTOP_LEVEL_EXCEPTION_FILTER WINAPI keep_ours(LPTOP_LEVEL_EXCEPTION_FILTER filter)
{
    void *base = NULL;
    RtlPcToFileHeader(_ReturnAddress(), &base);
    if (base && base == keep->runtime_base)
        return (LPTOP_LEVEL_EXCEPTION_FILTER)InterlockedExchangePointer((PVOID volatile *)&runtime_filter, (PVOID)filter);
    LONG n = set_aside_count < SET_ASIDE_MOST ? set_aside_count : SET_ASIDE_MOST, i = 0;
    while (i < n && set_aside[i].base != base) i++;
    if (i == n && n < SET_ASIDE_MOST)
    {
        /* A new caller: its slot claimed, then filled. */
        i = InterlockedIncrement(&set_aside_count) - 1;
        if (i < SET_ASIDE_MOST) set_aside[i].base = base;
    }
    if (i < SET_ASIDE_MOST) InterlockedIncrement(&set_aside[i].count);
    /* What the caller set before, as SetUnhandledExceptionFilter answers. */
    return (LPTOP_LEVEL_EXCEPTION_FILTER)InterlockedExchangePointer((PVOID volatile *)&asked_filter, (PVOID)filter);
}

/* `base`'s import table entries of SetUnhandledExceptionFilter, by name (any DLL's: kernel32 or
 * an API set's), pointed at keep_ours. A table already bound by address (no names) is matched by
 * the function's address. The image is trusted to be well formed only within `size`. */
static int keep_ours_in(BYTE *base, SIZE_T size)
{
    const FARPROC *real = keep->real;
    if (!base || base == keep->own_base || base == keep->exe_base || size < sizeof(IMAGE_DOS_HEADER)) return 0;
    IMAGE_DOS_HEADER *dos = (IMAGE_DOS_HEADER *)base;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE || dos->e_lfanew <= 0 || (SIZE_T)dos->e_lfanew + sizeof(IMAGE_NT_HEADERS64) > size) return 0;
    IMAGE_NT_HEADERS64 *nt = (IMAGE_NT_HEADERS64 *)(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE || nt->OptionalHeader.Magic != IMAGE_NT_OPTIONAL_HDR64_MAGIC) return 0;
    IMAGE_DATA_DIRECTORY dir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (!dir.VirtualAddress || (SIZE_T)dir.VirtualAddress + sizeof(IMAGE_IMPORT_DESCRIPTOR) > size) return 0;
    int count = 0;
    for (IMAGE_IMPORT_DESCRIPTOR *d = (IMAGE_IMPORT_DESCRIPTOR *)(base + dir.VirtualAddress); (BYTE *)(d + 1) <= base + size && d->Name; d++)
    {
        if (!d->FirstThunk || d->FirstThunk >= size) continue;
        IMAGE_THUNK_DATA64 *names = d->OriginalFirstThunk && d->OriginalFirstThunk < size ? (IMAGE_THUNK_DATA64 *)(base + d->OriginalFirstThunk) : NULL;
        IMAGE_THUNK_DATA64 *slots = (IMAGE_THUNK_DATA64 *)(base + d->FirstThunk);
        for (SIZE_T k = 0; (BYTE *)(slots + k + 1) <= base + size && slots[k].u1.Function; k++)
        {
            int ours;
            if (names)
            {
                if ((BYTE *)(names + k + 1) > base + size || !names[k].u1.AddressOfData) break;
                ULONGLONG at = names[k].u1.AddressOfData;
                ours = !IMAGE_SNAP_BY_ORDINAL64(at) && at + 2 + sizeof "SetUnhandledExceptionFilter" <= size
                       && strcmp((const char *)((IMAGE_IMPORT_BY_NAME *)(base + at))->Name, "SetUnhandledExceptionFilter") == 0;
            }
            else ours = (FARPROC)(ULONG_PTR)slots[k].u1.Function == real[0] || (real[1] && (FARPROC)(ULONG_PTR)slots[k].u1.Function == real[1]);
            if (!ours || slots[k].u1.Function == (ULONGLONG)(ULONG_PTR)keep_ours) continue;
            DWORD old;
            if (!VirtualProtect(&slots[k].u1.Function, sizeof slots[k].u1.Function, PAGE_READWRITE, &old)) continue;
            slots[k].u1.Function = (ULONGLONG)(ULONG_PTR)keep_ours;
            VirtualProtect(&slots[k].u1.Function, sizeof slots[k].u1.Function, old, &old);
            count++;
        }
    }
    return count;
}

typedef struct { ULONG flags; const void *full_name, *base_name; void *base; ULONG size; } dll_loaded_t;   /* LDR_DLL_LOADED_NOTIFICATION_DATA */
typedef VOID (CALLBACK *dll_notification_fn)(ULONG reason, const dll_loaded_t *data, void *context);
typedef LONG (NTAPI *ldr_register_fn)(ULONG flags, dll_notification_fn callback, void *context, void **cookie);

/* Each module as it loads (under the loader lock, its imports bound, before its DllMain runs). */
static VOID CALLBACK module_loaded(ULONG reason, const dll_loaded_t *data, void *context)
{
    (void)context;
    if (reason == 1 /* LDR_DLL_NOTIFICATION_REASON_LOADED */ && data) keep_ours_in((BYTE *)data->base, data->size);
}

/* Once our filter is installed: the modules loaded now, then each one loaded later. The number of
 * import entries pointed at keep_ours now. */
static int keep_ours_first(void)
{
    keep_t *k = (keep_t *)VirtualAlloc(NULL, sizeof(keep_t), MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    if (!k) return 0;
    k->own_base = &__ImageBase;
    k->exe_base = GetModuleHandleW(NULL);
    k->runtime_base = GetModuleHandleW(L"coreclr.dll");
    HMODULE k32 = GetModuleHandleW(L"kernel32.dll"), kb = GetModuleHandleW(L"kernelbase.dll");
    k->real[0] = k32 ? GetProcAddress(k32, "SetUnhandledExceptionFilter") : NULL;
    k->real[1] = kb ? GetProcAddress(kb, "SetUnhandledExceptionFilter") : NULL;
    DWORD old;
    if (!VirtualProtect(k, sizeof *k, PAGE_READONLY, &old)) return 0;
    keep = k;
    ldr_register_fn reg = (ldr_register_fn)(void *)GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "LdrRegisterDllNotification");
    void *cookie;
    if (reg) reg(0, module_loaded, NULL, &cookie);
    HMODULE modules[1024];
    DWORD bytes = 0;
    if (!K32EnumProcessModules(GetCurrentProcess(), modules, sizeof modules, &bytes)) return 0;
    int count = 0;
    for (DWORD i = 0; i < bytes / sizeof(HMODULE) && i < _countof(modules); i++)
    {
        MODULEINFO info;
        if (K32GetModuleInformation(GetCurrentProcess(), modules[i], &info, sizeof info)) count += keep_ours_in((BYTE *)info.lpBaseOfDll, info.SizeOfImage);
    }
    return count;
}

/* The modules whose filter was set aside, "NAME COUNT" each, comma-separated (for the log). */
__declspec(dllexport) int moono_crash_set_aside(wchar_t *out, int most)
{
    if (!out || most <= 0) return 0;
    out[0] = 0;
    LONG n = set_aside_count < SET_ASIDE_MOST ? set_aside_count : SET_ASIDE_MOST;
    size_t used = 0;
    for (LONG i = 0; i < n; i++)
    {
        wchar_t path[PATH_MOST] = L"?";
        if (set_aside[i].base) GetModuleFileNameW((HMODULE)set_aside[i].base, path, PATH_MOST);
        const wchar_t *name = wcsrchr(path, L'\\');
        name = name ? name + 1 : path;
        int w = swprintf_s(out + used, (size_t)most - used, L"%ls%ls %ld", used ? L", " : L"", name, set_aside[i].count);
        if (w < 0) break;
        used += (size_t)w;
    }
    return (int)n;
}

/* ONI_MOONO_CRASH_WATCH=off: no watcher (for debugging the host). */
static int watcher_refused(void)
{
    wchar_t value[8];
    return GetEnvironmentVariableW(L"ONI_MOONO_CRASH_WATCH", value, 8) && wcscmp(value, L"off") == 0;
}

/* Standard error to `pipe_write` (the watcher's pipe), for the C runtime's descriptor too. */
static void stderr_to(HANDLE pipe_write)
{
    SetStdHandle(STD_ERROR_HANDLE, pipe_write);
    shared->error_pipe = (ULONG64)(ULONG_PTR)pipe_write;
    /* The runtime writes "Fatal error." with the shared C runtime's _write to stderr's
     * descriptor, which took its handle when ucrtbase.dll loaded (the system libraries
     * this executable links load it first); started without one, stderr has none, so it
     * is opened (on NUL) to have a descriptor to put the pipe in. */
    HMODULE ucrt = GetModuleHandleW(L"ucrtbase.dll");
    typedef FILE *(__cdecl *iob_fn)(unsigned);
    typedef int (__cdecl *fileno_fn)(FILE *);
    typedef errno_t (__cdecl *wfreopen_s_fn)(FILE **, const wchar_t *, const wchar_t *, FILE *);
    typedef int (__cdecl *open_osfhandle_fn)(intptr_t, int);
    typedef int (__cdecl *dup2_fn)(int, int);
    iob_fn iob = ucrt ? (iob_fn)GetProcAddress(ucrt, "__acrt_iob_func") : NULL;
    fileno_fn file_number = ucrt ? (fileno_fn)GetProcAddress(ucrt, "_fileno") : NULL;
    wfreopen_s_fn reopen = ucrt ? (wfreopen_s_fn)GetProcAddress(ucrt, "_wfreopen_s") : NULL;
    open_osfhandle_fn open_handle = ucrt ? (open_osfhandle_fn)GetProcAddress(ucrt, "_open_osfhandle") : NULL;
    dup2_fn dup2 = ucrt ? (dup2_fn)GetProcAddress(ucrt, "_dup2") : NULL;
    if (iob && file_number && reopen && open_handle && dup2)
    {
        FILE *ucrt_stderr = iob(2), *reopened = NULL;
        int target = file_number(ucrt_stderr);
        if (target < 0 && reopen(&reopened, L"NUL", L"w", ucrt_stderr) == 0) target = file_number(ucrt_stderr);
        int fd = target >= 0 ? open_handle((intptr_t)pipe_write, 0x0001 /* _O_WRONLY */ | 0x8000 /* _O_BINARY */) : -1;
        if (fd >= 0) dup2(fd, target);
    }
}

/* The sandbox's game (Sandbox/SandboxLauncher.cs): its launcher, outside the sandbox, made the
 * shared record, the dump events and the standard error pipe, started the watcher for this
 * process, and passed the four handles in ONI_MOONO_CRASH_CHILD ("MAP WANTED WRITTEN PIPE", hex):
 * the sandbox lets this process start none. The watcher's handle is in the record. */
static int crash_adopt(void)
{
    wchar_t value[160];
    if (!GetEnvironmentVariableW(L"ONI_MOONO_CRASH_CHILD", value, _countof(value))) return 0;
    SetEnvironmentVariableW(L"ONI_MOONO_CRASH_CHILD", NULL);
    /* No Windows Error Reporting dialog or report: from the sandbox it can't start WerFault and
     * the process stayed alive for minutes after a crash. The watcher outside records it. */
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX);
    ULONG64 h[4] = { 0, 0, 0, 0 };
    wchar_t *at = value, *end;
    for (int i = 0; i < 4; i++)
    {
        h[i] = _wcstoui64(at, &end, 16);
        if (end == at) return 1;
        at = end;
    }
    HANDLE map = (HANDLE)(ULONG_PTR)h[0];
    shared = (shared_t *)MapViewOfFile(map, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, sizeof(shared_t));
    if (!shared) return 1;
    is_game = 1;
    shared_map = map;
    shared->pointers.ExceptionRecord = &shared->record;
    shared->pointers.ContextRecord = &shared->context;
    shared->pointers_in_game = (ULONG64)&shared->pointers;
    shared->fatal_pointers.ExceptionRecord = &shared->fatal_record;
    shared->fatal_pointers.ContextRecord = &shared->fatal_context;
    shared->fatal_pointers_in_game = (ULONG64)&shared->fatal_pointers;
    shared->mods = -1;
    shared->hang.frame = -1;
    dump_wanted = (HANDLE)(ULONG_PTR)h[1];
    dump_written = (HANDLE)(ULONG_PTR)h[2];
    watcher = (HANDLE)(ULONG_PTR)shared->watcher_in_game;
    SetHandleInformation(map, HANDLE_FLAG_INHERIT, 0);
    SetHandleInformation(dump_wanted, HANDLE_FLAG_INHERIT, 0);
    SetHandleInformation(dump_written, HANDLE_FLAG_INHERIT, 0);
    HANDLE pipe_write = (HANDLE)(ULONG_PTR)h[3];
    if (pipe_write)
    {
        SetHandleInformation(pipe_write, HANDLE_FLAG_INHERIT, 0);
        stderr_to(pipe_write);
    }
    return 1;
}

HANDLE crash_start(const wchar_t *exe)
{
    HANDLE err = GetStdHandle(STD_ERROR_HANDLE);
    if (err == INVALID_HANDLE_VALUE) err = NULL;
    /* A player App.Restart started through the Restarter has the first one's pipe as its
     * standard error, which went nowhere before it. */
    wchar_t marker[8];
    if (GetEnvironmentVariableW(L"ONI_MOONO_STDERR", marker, 8) && wcscmp(marker, L"none") == 0 && err && GetFileType(err) == FILE_TYPE_PIPE)
    {
        SetStdHandle(STD_ERROR_HANDLE, NULL);
        err = NULL;
    }
    /* The host's copy of it: stderr_to's _dup2 closes `err` itself (the C runtime's descriptor 2
     * held it), and Windows may give its value to the next handle made. Not inherited. */
    HANDLE kept = NULL;
    if (err && !DuplicateHandle(GetCurrentProcess(), err, GetCurrentProcess(), &kept, 0, FALSE, DUPLICATE_SAME_ACCESS)) kept = NULL;
    if (crash_adopt()) return kept;
    if (watcher_refused()) return kept;

    SECURITY_ATTRIBUTES inherit = { sizeof inherit, NULL, TRUE };
    HANDLE map = CreateFileMappingW(INVALID_HANDLE_VALUE, &inherit, PAGE_READWRITE, 0, sizeof(shared_t), NULL);
    if (!map) return kept;
    shared_map = map;
    shared = (shared_t *)MapViewOfFile(map, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, sizeof(shared_t));
    if (!shared) { CloseHandle(map); return kept; }
    is_game = 1;
    shared->pointers.ExceptionRecord = &shared->record;
    shared->pointers.ContextRecord = &shared->context;
    shared->pointers_in_game = (ULONG64)&shared->pointers;
    shared->fatal_pointers.ExceptionRecord = &shared->fatal_record;
    shared->fatal_pointers.ContextRecord = &shared->fatal_context;
    shared->fatal_pointers_in_game = (ULONG64)&shared->fatal_pointers;
    shared->mods = -1;
    shared->hang.frame = -1;
    dump_wanted = CreateEventW(&inherit, FALSE, FALSE, NULL);
    dump_written = CreateEventW(&inherit, FALSE, FALSE, NULL);
    HANDLE self = NULL;
    DuplicateHandle(GetCurrentProcess(), GetCurrentProcess(), GetCurrentProcess(), &self,
                    SYNCHRONIZE | PROCESS_QUERY_INFORMATION | PROCESS_VM_READ | PROCESS_SUSPEND_RESUME | PROCESS_DUP_HANDLE, TRUE, 0);

    /* Standard error through the watcher (to where it went, if anywhere), for the runtime's
     * "Fatal error." text. Not a console's: a player started from a terminal keeps writing there. */
    /* A pipe with no buffer: a write returns once the watcher has read it, so the runtime, which
     * ends the process right after its text, waits at its second write while the watcher, which
     * reads on only after the minidump, writes it. */
    HANDLE pipe_read = NULL, pipe_write = NULL, err_copy = NULL;
    DWORD type = err ? GetFileType(err) : FILE_TYPE_UNKNOWN;
    if (!err || type == FILE_TYPE_PIPE || type == FILE_TYPE_DISK)
    {
        wchar_t name[96];
        swprintf_s(name, _countof(name), L"\\\\.\\pipe\\oni-moono-stderr-%lu-%llu", GetCurrentProcessId(), GetTickCount64());
        pipe_read = CreateNamedPipeW(name, PIPE_ACCESS_INBOUND | FILE_FLAG_FIRST_PIPE_INSTANCE, PIPE_TYPE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
                                     1, 0, 0, 0, &inherit);
        if (pipe_read == INVALID_HANDLE_VALUE) pipe_read = NULL;
        if (pipe_read)
        {
            pipe_write = CreateFileW(name, GENERIC_WRITE, 0, &inherit, OPEN_EXISTING, 0, NULL);
            if (pipe_write == INVALID_HANDLE_VALUE) { pipe_write = NULL; CloseHandle(pipe_read); pipe_read = NULL; }
        }
        if (pipe_read && err) DuplicateHandle(GetCurrentProcess(), err, GetCurrentProcess(), &err_copy, 0, TRUE, DUPLICATE_SAME_ACCESS);
    }

    HANDLE list[6];
    int n = 0;
    list[n++] = map; list[n++] = self; list[n++] = dump_wanted; list[n++] = dump_written;
    if (pipe_read) list[n++] = pipe_read;
    if (err_copy) list[n++] = err_copy;
    static wchar_t command[PATH_MOST * 2];
    swprintf_s(command, _countof(command), L"\"%ls\" --crash-watch %llx %llx %llx %llx %llx %llx", exe,
               (ULONG64)(ULONG_PTR)map, (ULONG64)(ULONG_PTR)self, (ULONG64)(ULONG_PTR)dump_wanted, (ULONG64)(ULONG_PTR)dump_written,
               (ULONG64)(ULONG_PTR)pipe_read, (ULONG64)(ULONG_PTR)err_copy);
    SIZE_T size = 0;
    InitializeProcThreadAttributeList(NULL, 1, 0, &size);
    static BYTE attributes[256];
    STARTUPINFOEXW start = { 0 };
    start.StartupInfo.cb = sizeof start;
    start.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
    start.lpAttributeList = (LPPROC_THREAD_ATTRIBUTE_LIST)attributes;
    PROCESS_INFORMATION process;
    if (size <= sizeof attributes && InitializeProcThreadAttributeList(start.lpAttributeList, 1, 0, &size)
        && UpdateProcThreadAttribute(start.lpAttributeList, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, list, n * sizeof(HANDLE), NULL, NULL)
        && CreateProcessW(exe, command, NULL, NULL, TRUE, EXTENDED_STARTUPINFO_PRESENT, NULL, NULL, &start.StartupInfo, &process))
    {
        watcher = process.hProcess;
        CloseHandle(process.hThread);
        if (pipe_write)
        {
            stderr_to(pipe_write);
            if (!err) SetEnvironmentVariableW(L"ONI_MOONO_STDERR", L"none");
        }
    }
    else if (pipe_write) CloseHandle(pipe_write);
    if (size <= sizeof attributes) DeleteProcThreadAttributeList(start.lpAttributeList);
    /* The watcher's own copies are all it needs; the game's later children inherit none of them. */
    if (pipe_read) CloseHandle(pipe_read);
    if (err_copy) CloseHandle(err_copy);
    if (self) CloseHandle(self);
    SetHandleInformation(map, HANDLE_FLAG_INHERIT, 0);
    SetHandleInformation(dump_wanted, HANDLE_FLAG_INHERIT, 0);
    SetHandleInformation(dump_written, HANDLE_FLAG_INHERIT, 0);
    return kept;
}

/* ---- the sandbox's launcher (Sandbox/SandboxLauncher.cs) ------------------------------------
 * The game in the sandbox may start no process, so its launcher, outside, does crash_start's work
 * for it: moono_crash_child_prepare before it starts the game (suspended) makes the record, the
 * dump events and the standard error pipe, and gives the four handles the game inherits with the
 * value of ONI_MOONO_CRASH_CHILD for it (crash_adopt); moono_crash_child_watch, with the game's
 * process, starts the watcher and puts its handle in the record, before the game runs. */
static HANDLE child_map, child_wanted, child_written, child_pipe_read, child_pipe_write;

__declspec(dllexport) int moono_crash_child_prepare(HANDLE *inherit, wchar_t *env, int env_most)
{
    SECURITY_ATTRIBUTES inheritable = { sizeof inheritable, NULL, TRUE };
    child_map = CreateFileMappingW(INVALID_HANDLE_VALUE, &inheritable, PAGE_READWRITE, 0, sizeof(shared_t), NULL);
    child_wanted = CreateEventW(&inheritable, FALSE, FALSE, NULL);
    child_written = CreateEventW(&inheritable, FALSE, FALSE, NULL);
    if (!child_map || !child_wanted || !child_written) return 0;
    wchar_t name[96];
    swprintf_s(name, _countof(name), L"\\\\.\\pipe\\oni-moono-stderr-%lu-%llu-sandbox", GetCurrentProcessId(), GetTickCount64());
    child_pipe_read = CreateNamedPipeW(name, PIPE_ACCESS_INBOUND | FILE_FLAG_FIRST_PIPE_INSTANCE, PIPE_TYPE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
                                       1, 0, 0, 0, &inheritable);
    if (child_pipe_read == INVALID_HANDLE_VALUE) child_pipe_read = NULL;
    if (child_pipe_read)
    {
        child_pipe_write = CreateFileW(name, GENERIC_WRITE, 0, &inheritable, OPEN_EXISTING, 0, NULL);
        if (child_pipe_write == INVALID_HANDLE_VALUE) { child_pipe_write = NULL; CloseHandle(child_pipe_read); child_pipe_read = NULL; }
    }
    inherit[0] = child_map; inherit[1] = child_wanted; inherit[2] = child_written; inherit[3] = child_pipe_write;
    swprintf_s(env, (size_t)env_most, L"%llx %llx %llx %llx", (ULONG64)(ULONG_PTR)child_map, (ULONG64)(ULONG_PTR)child_wanted,
               (ULONG64)(ULONG_PTR)child_written, (ULONG64)(ULONG_PTR)child_pipe_write);
    return child_pipe_write ? 4 : 3;
}

/* The launcher's own values for the watcher (trusted_t): Player.log's path, the folder a save
 * the crash zip takes must be under, and the personal folders to hide as moono_crash_install
 * takes them ("PATH\0REPLACEMENT\0...\0"). The watcher started next (moono_crash_child_watch)
 * uses these, never the record's. */
static trusted_t child_trusted;
static int child_trusted_set;

__declspec(dllexport) void moono_crash_child_trust(const wchar_t *log_path, const wchar_t *save_folder, const wchar_t *prefixes)
{
    memset(&child_trusted, 0, sizeof child_trusted);
    wcsncpy_s(child_trusted.log_path, PATH_MOST, log_path, _TRUNCATE);
    wcsncpy_s(child_trusted.save_folder, PATH_MOST, save_folder, _TRUNCATE);
    for (int i = 0; prefixes && *prefixes && i < PREFIX_MOST; i++)
    {
        wcsncpy_s(child_trusted.prefix[i], PATH_MOST / 2, prefixes, _TRUNCATE);
        prefixes += wcslen(prefixes) + 1;
        wcsncpy_s(child_trusted.replacement[i], 32, prefixes, _TRUNCATE);
        prefixes += wcslen(prefixes) + 1;
    }
    child_trusted_set = 1;
}

/* 1 when the watcher runs for `child`. Closes this process's copies whatever happens; call once
 * the child (suspended) exists, before it runs. */
__declspec(dllexport) int moono_crash_child_watch(HANDLE child, const wchar_t *exe)
{
    int ok = 0;
    HANDLE game = NULL, err_copy = NULL, trust = NULL;
    /* The launcher's values in a mapping only the watcher gets (the game has no handle to it). */
    if (child_trusted_set)
    {
        SECURITY_ATTRIBUTES inheritable = { sizeof inheritable, NULL, TRUE };
        trust = CreateFileMappingW(INVALID_HANDLE_VALUE, &inheritable, PAGE_READWRITE, 0, sizeof(trusted_t), NULL);
        trusted_t *view = trust ? (trusted_t *)MapViewOfFile(trust, FILE_MAP_WRITE, 0, 0, sizeof(trusted_t)) : NULL;
        if (!view)
        {
            if (trust) CloseHandle(trust);
            trust = NULL;
        }
        else
        {
            *view = child_trusted;
            UnmapViewOfFile(view);
        }
    }
    DuplicateHandle(GetCurrentProcess(), child, GetCurrentProcess(), &game,
                    SYNCHRONIZE | PROCESS_QUERY_INFORMATION | PROCESS_VM_READ | PROCESS_SUSPEND_RESUME | PROCESS_DUP_HANDLE | PROCESS_TERMINATE, TRUE, 0);
    HANDLE err = GetStdHandle(STD_ERROR_HANDLE);
    DWORD type = err && err != INVALID_HANDLE_VALUE ? GetFileType(err) : FILE_TYPE_UNKNOWN;
    if (child_pipe_read && (type == FILE_TYPE_PIPE || type == FILE_TYPE_DISK))
        DuplicateHandle(GetCurrentProcess(), err, GetCurrentProcess(), &err_copy, 0, TRUE, DUPLICATE_SAME_ACCESS);
    /* Asked for the launcher's values and they could not be passed: no watcher rather than one
     * that trusts the record. */
    if (game && child_map && (trust || !child_trusted_set))
    {
        HANDLE list[7];
        int n = 0;
        list[n++] = child_map; list[n++] = game; list[n++] = child_wanted; list[n++] = child_written;
        if (child_pipe_read) list[n++] = child_pipe_read;
        if (err_copy) list[n++] = err_copy;
        if (trust) list[n++] = trust;
        static wchar_t command[PATH_MOST * 2];
        swprintf_s(command, _countof(command), L"\"%ls\" --crash-watch %llx %llx %llx %llx %llx %llx %llx", exe,
                   (ULONG64)(ULONG_PTR)child_map, (ULONG64)(ULONG_PTR)game, (ULONG64)(ULONG_PTR)child_wanted, (ULONG64)(ULONG_PTR)child_written,
                   (ULONG64)(ULONG_PTR)child_pipe_read, (ULONG64)(ULONG_PTR)err_copy, (ULONG64)(ULONG_PTR)trust);
        SIZE_T size = 0;
        InitializeProcThreadAttributeList(NULL, 1, 0, &size);
        static BYTE attributes[256];
        STARTUPINFOEXW start = { 0 };
        start.StartupInfo.cb = sizeof start;
        start.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
        start.lpAttributeList = (LPPROC_THREAD_ATTRIBUTE_LIST)attributes;
        PROCESS_INFORMATION process;
        if (size <= sizeof attributes && InitializeProcThreadAttributeList(start.lpAttributeList, 1, 0, &size))
        {
            if (UpdateProcThreadAttribute(start.lpAttributeList, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, list, n * sizeof(HANDLE), NULL, NULL)
                && CreateProcessW(exe, command, NULL, NULL, TRUE, EXTENDED_STARTUPINFO_PRESENT, NULL, NULL, &start.StartupInfo, &process))
            {
                CloseHandle(process.hThread);
                shared_t *record = (shared_t *)MapViewOfFile(child_map, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, sizeof(shared_t));
                HANDLE in_game = NULL;
                if (record && DuplicateHandle(GetCurrentProcess(), process.hProcess, child, &in_game, SYNCHRONIZE, FALSE, 0))
                {
                    record->watcher_in_game = (ULONG64)(ULONG_PTR)in_game;
                    record->sandboxed = 1;
                    ok = 1;
                }
                if (record) UnmapViewOfFile(record);
                CloseHandle(process.hProcess);
            }
            DeleteProcThreadAttributeList(start.lpAttributeList);
        }
    }
    if (game) CloseHandle(game);
    if (err_copy) CloseHandle(err_copy);
    if (trust) CloseHandle(trust);
    HANDLE *mine[5] = { &child_map, &child_wanted, &child_written, &child_pipe_read, &child_pipe_write };
    for (int i = 0; i < 5; i++)
        if (*mine[i]) { CloseHandle(*mine[i]); *mine[i] = NULL; }
    return ok;
}

/* ExitProcess (the C runtimes' exit(), a library's own call, Environment.Exit after its handlers)
 * detaches every DLL, this one with `reserved` set, on the exiting thread once the others have
 * ended; TerminateProcess detaches none. So the record tells an end from inside the game from one
 * from outside (taskkill /F ends a process with 1, measured, as a native exit(1) would). One store,
 * under the loader lock. */
BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID reserved)
{
    (void)instance;
    if (reason == DLL_PROCESS_DETACH && reserved && is_game && shared) InterlockedExchange(&shared->exit_process, 1);
    return TRUE;
}

void crash_exiting(DWORD code)
{
    if (!shared) return;
    shared->clean_code = code;
    InterlockedExchange(&shared->clean, 1);
}

/* Called by the player (NativeCrashes.cs) once Player.log is open, with the runtime up: the log's
 * path, the main thread, the dump to write (0 none, 1 a minidump, 2 with memory: --crash-dumps
 * full), and the personal folders to hide as
 * "PATH\0REPLACEMENT\0...\0" (empty with --log-paths full). 1 when the watcher runs. */
__declspec(dllexport) int moono_crash_install(const wchar_t *log_path, DWORD main, int dumps, const wchar_t *prefixes)
{
    static int installed;
    if (!shared || installed) return 0;
    installed = 1;
    main_thread = main;
    shared->main_thread = main;
    wcsncpy_s(shared->log_path, PATH_MOST, log_path, _TRUNCATE);
    for (int i = 0; prefixes && *prefixes && i < PREFIX_MOST; i++)
    {
        wcsncpy_s(shared->prefix[i], PATH_MOST / 2, prefixes, _TRUNCATE);
        prefixes += wcslen(prefixes) + 1;
        wcsncpy_s(shared->replacement[i], 32, prefixes, _TRUNCATE);
        prefixes += wcslen(prefixes) + 1;
    }
    shared->dumps = dumps == 2 ? 2 : dumps ? 1 : 0;
    get_thread_description = (get_thread_description_fn)GetProcAddress(GetModuleHandleW(L"kernel32.dll"), "GetThreadDescription");
    format_wanted = CreateEventW(NULL, FALSE, FALSE, NULL);
    format_done = CreateEventW(NULL, FALSE, FALSE, NULL);
    HANDLE thread = CreateThread(NULL, 256 * 1024, formatter, NULL, 0, &formatter_thread);
    if (!thread) return 0;
    CloseHandle(thread);
    /* After the runtime's: its vectored handler runs first, and its filter is called from ours.
     * first_of_all goes before it, for the dump of a fault the runtime ends the process for. */
    if (shared->dumps)
    {
        MODULEINFO runtime_image;
        HMODULE runtime = GetModuleHandleW(L"coreclr.dll");
        if (runtime && K32GetModuleInformation(GetCurrentProcess(), runtime, &runtime_image, sizeof runtime_image))
        {
            runtime_low = (ULONG_PTR)runtime_image.lpBaseOfDll;
            runtime_size = runtime_image.SizeOfImage;
        }
        AddVectoredExceptionHandler(1, first_of_all);
    }
    raise_base = GetModuleHandleW(L"kernelbase.dll");
    AddVectoredExceptionHandler(0, first_chance);
    runtime_filter = SetUnhandledExceptionFilter(unhandled);
    keep_ours_first();
    if (shared->sandboxed && !real_fail_fast)
    {
        HMODULE runtime = GetModuleHandleW(L"coreclr.dll");
        if (runtime) real_fail_fast = (raise_fail_fast_fn)patch_import(runtime, "RaiseFailFastException", (void *)fail_fast);
    }
    InterlockedExchange(&shared->installed, 1);
    return watcher != NULL;
}

/* ---- the Windows Error Reporting helper (wer_helper.c, crash_wer.h) ------------------------- */

#define WER_HELPERS_KEY L"Software\\Microsoft\\Windows\\Windows Error Reporting\\RuntimeExceptionHelperModules"

static crash_wer_registration wer_registration;

/* A value of the helpers' key that names our helper (any folder): its file name is ours. */
static int is_our_helper(const wchar_t *name)
{
    const wchar_t *slash = wcsrchr(name, L'\\'), *other = wcsrchr(name, L'/');
    if (other > slash) slash = other;
    return slash && _wcsicmp(slash + 1, CRASH_WER_DLL) == 0;
}

/* The helper's value (its full path, DWORD 0) in HKCU's helpers key, which Windows Error
 * Reporting reads as HKLM's (each Workshop version is a new folder): written when missing or
 * different; values naming our helper in a folder that no longer has it removed; nothing else
 * in the key touched. 0, or the registry's error. `added`: 1 when this wrote the value. */
static LSTATUS wer_value(const wchar_t *path, int *added)
{
    *added = 0;
    HKEY key;
    LSTATUS status = RegCreateKeyExW(HKEY_CURRENT_USER, WER_HELPERS_KEY, 0, NULL, 0, KEY_QUERY_VALUE | KEY_SET_VALUE, NULL, &key, NULL);
    if (status != ERROR_SUCCESS) return status;
    DWORD type = 0, data = 1, size = sizeof data;
    if (RegQueryValueExW(key, path, NULL, &type, (BYTE *)&data, &size) != ERROR_SUCCESS || type != REG_DWORD || size != sizeof data || data != 0)
    {
        data = 0;
        status = RegSetValueExW(key, path, 0, REG_DWORD, (const BYTE *)&data, sizeof data);
        *added = status == ERROR_SUCCESS;
    }
    /* From the last value down, so a removal leaves the indexes still to come as they were. */
    DWORD count = 0;
    if (status == ERROR_SUCCESS && RegQueryInfoKeyW(key, NULL, NULL, NULL, NULL, NULL, NULL, &count, NULL, NULL, NULL, NULL) == ERROR_SUCCESS)
    {
        static wchar_t name[16384];
        for (DWORD i = count; i-- > 0;)
        {
            DWORD length = _countof(name);
            if (RegEnumValueW(key, i, name, &length, NULL, NULL, NULL, NULL) != ERROR_SUCCESS) continue;
            if (!is_our_helper(name) || _wcsicmp(name, path) == 0 || GetFileAttributesW(name) != INVALID_FILE_ATTRIBUTES) continue;
            DWORD error = GetLastError();
            if (error == ERROR_FILE_NOT_FOUND || error == ERROR_PATH_NOT_FOUND) RegDeleteValueW(key, name);
        }
    }
    RegCloseKey(key);
    return status;
}

/* Removes the value `path` (a test run's, at its end). */
static void wer_value_remove(const wchar_t *path)
{
    HKEY key;
    if (RegOpenKeyExW(HKEY_CURRENT_USER, WER_HELPERS_KEY, 0, KEY_SET_VALUE, &key) != ERROR_SUCCESS) return;
    RegDeleteValueW(key, path);
    RegCloseKey(key);
}

/* Called by the player (NativeCrashes.cs) after moono_crash_install: registers the helper,
 * OniMoonoWer.dll in `folder` (the player's), with Windows Error Reporting, so a crash past
 * every handler of the game's still gets the watcher's dump. `test_run`: a run with a run home
 * of its own, whose watcher removes the value at the end when this added it. 1 when registered;
 * else 0 and why in `line` (`most` characters). ONI_MOONO_WER_HELPER=off: not registered. */
__declspec(dllexport) int moono_crash_wer(const wchar_t *folder, int test_run, wchar_t *line, int most)
{
    static int done;
    if (!line || most < 1) return 0;
    line[0] = 0;
    if (done) return 0;
    done = 1;
    wchar_t value[8];
    if (GetEnvironmentVariableW(L"ONI_MOONO_WER_HELPER", value, 8) && wcscmp(value, L"off") == 0)
    {
        swprintf_s(line, (size_t)most, L"ONI_MOONO_WER_HELPER=off");
        return 0;
    }
    if (!shared || !shared->installed || !watcher || !shared_map || !folder) { swprintf_s(line, (size_t)most, L"no watcher"); return 0; }
    if (!shared->dumps) { swprintf_s(line, (size_t)most, L"--crash-dumps off"); return 0; }
    static wchar_t joined[PATH_MOST], path[PATH_MOST];
    size_t n = wcslen(folder);
    swprintf_s(joined, PATH_MOST, L"%ls%ls%ls", folder, n && (folder[n - 1] == L'\\' || folder[n - 1] == L'/') ? L"" : L"\\", CRASH_WER_DLL);
    DWORD length = GetFullPathNameW(joined, PATH_MOST, path, NULL);
    DWORD attributes = length && length < PATH_MOST ? GetFileAttributesW(path) : INVALID_FILE_ATTRIBUTES;
    if (attributes == INVALID_FILE_ATTRIBUTES || (attributes & FILE_ATTRIBUTE_DIRECTORY))
    {
        swprintf_s(line, (size_t)most, L"no %ls beside the player", CRASH_WER_DLL);
        return 0;
    }
    int added = 0;
    LSTATUS status = wer_value(path, &added);
    if (status != ERROR_SUCCESS)
    {
        swprintf_s(line, (size_t)most, L"its registry value could not be written (error %ld)", (long)status);
        return 0;
    }
    wcscpy_s(shared->wer_dll, PATH_MOST, path);
    shared->wer_test = test_run != 0;
    InterlockedExchange(&shared->wer_added, added);
    wer_registration.magic = CRASH_WER_MAGIC;
    wer_registration.version = CRASH_WER_VERSION;
    wer_registration.pid = GetCurrentProcessId();
    wer_registration.map = (ULONG64)(ULONG_PTR)shared_map;
    wer_registration.map_size = sizeof(shared_t);
    wer_registration.wanted = (ULONG64)(ULONG_PTR)dump_wanted;
    wer_registration.written = (ULONG64)(ULONG_PTR)dump_written;
    wer_registration.watcher = (ULONG64)(ULONG_PTR)watcher;
    /* A full dump is GBs and takes its time. */
    wer_registration.wait_ms = shared->dumps == 2 ? 60000 : 10000;
    wer_registration.context_at = (DWORD)offsetof(shared_t, context);
    wer_registration.record_at = (DWORD)offsetof(shared_t, record);
    wer_registration.slot_at = (DWORD)offsetof(shared_t, wer);
    HRESULT hr = WerRegisterRuntimeExceptionModule(path, &wer_registration);
    if (FAILED(hr))
    {
        if (added && test_run) wer_value_remove(path);
        InterlockedExchange(&shared->wer_added, 0);
        swprintf_s(line, (size_t)most, L"WerRegisterRuntimeExceptionModule failed (0x%08lX)", (unsigned long)hr);
        return 0;
    }
    return 1;
}

/* What the crash window shows, from the player (NativeCrashes.Describe) as it learns it: `version`
 * (the release or commit), `build` (the game's), `language` (its code), `mods` (enabled), `gpu`
 * (GL_RENDERER), `hardware` (the memory's type and speed, after the RAM size; HardwareFacts),
 * `window` (the HWND, hexadecimal), `dialog` (`off`: no window) and `save` (the
 * save last loaded or written, its full path, for the zip). */
__declspec(dllexport) void moono_crash_describe(const wchar_t *key, const wchar_t *value)
{
    if (!shared || !key || !value) return;
    if (wcscmp(key, L"version") == 0) wcsncpy_s(shared->version, 64, value, _TRUNCATE);
    else if (wcscmp(key, L"build") == 0) wcsncpy_s(shared->game_build, 32, value, _TRUNCATE);
    else if (wcscmp(key, L"language") == 0) wcsncpy_s(shared->language, 16, value, _TRUNCATE);
    else if (wcscmp(key, L"gpu") == 0) wcsncpy_s(shared->gpu, 128, value, _TRUNCATE);
    else if (wcscmp(key, L"hardware") == 0) wcsncpy_s(shared->hardware, 128, value, _TRUNCATE);
    else if (wcscmp(key, L"mods") == 0) shared->mods = _wtoi(value);
    else if (wcscmp(key, L"window") == 0) shared->window = _wcstoui64(value, NULL, 16);
    else if (wcscmp(key, L"window-hidden") == 0) shared->window_hidden = _wtoi(value);
    else if (wcscmp(key, L"dialog") == 0) shared->dialog_off = wcscmp(value, L"off") == 0;
    else if (wcscmp(key, L"save") == 0) wcsncpy_s(shared->save_path, PATH_MOST, value, _TRUNCATE);
}

static int dialog_wanted(DWORD code, int hang_dumped, int outside);

/* A failure the player saw itself (NativeCrashes.Failure): it ends the process with its own exit
 * code next, and the watcher then shows the crash window for it. `kind`: crash_window.h's
 * CW_FAIL_*; `text`: why, in English. 0 when no window will show: the player tells it otherwise. */
__declspec(dllexport) int moono_crash_failure(int kind, const wchar_t *text)
{
    if (!shared || !shared->installed || !watcher || !text || dialog_wanted(1, 0, 0) < 0) return 0;
    wcsncpy_s(shared->failure_text, _countof(shared->failure_text), text, _TRUNCATE);
    InterlockedExchange(&shared->failure, kind);
    return 1;
}

/* The hang record (hang_slot_t), for the player's per-frame check (NativeCrashes.Frame); NULL
 * without the watcher. */
__declspec(dllexport) hang_slot_t *moono_crash_hang_slot(void)
{
    return shared ? &shared->hang : NULL;
}

/* The breadcrumbs (crash_crumbs), for the player's Breadcrumbs; NULL without the watcher. */
__declspec(dllexport) crash_crumbs *moono_crash_crumbs(void)
{
    return shared ? &shared->crumbs : NULL;
}

/* The player's own exit (Player.ProcessExit, AppDomain.ProcessExit), with its exit code. */
__declspec(dllexport) void moono_crash_exiting(DWORD code)
{
    crash_exiting(code);
}

/* ---- the test hook (--test-native-crash) ---------------------------------------------------- */

/* Release builds leave it out (MOONO_NO_TEST_HOOKS: scripts/release.sh, docs/DEVELOPMENT.md
 * "Test hooks"); the player's test hooks find no moono_crash_test then. */
#ifndef MOONO_NO_TEST_HOOKS

static volatile int *volatile nowhere;

#pragma warning(push)
#pragma warning(disable: 4717)  /* recursive on all control paths: the point */
static int __declspec(noinline) recurse(volatile int depth)
{
    volatile char frame[1024];
    frame[0] = (char)depth;
    return recurse(depth + 1) + frame[0];
}
#pragma warning(pop)

static void __declspec(noinline) overrun(int n)
{
    char buffer[16];
    for (volatile int i = 0; i < n; i++) buffer[i] = 'x';
    OutputDebugStringA(buffer);
}

static DWORD WINAPI faulting_thread(void *what)
{
    if (what) recurse(0);
    else *nowhere = 1;
    return 0;
}

/* A stack overflow this thread handles itself (its stack's guard page then gone). */
static DWORD WINAPI handled_overflow(void *unused)
{
    (void)unused;
    __try { recurse(0); }
    __except (GetExceptionCode() == EXCEPTION_STACK_OVERFLOW ? EXCEPTION_EXECUTE_HANDLER : EXCEPTION_CONTINUE_SEARCH) {}
    return 0;
}

/* The hang cases' window: a top-level one off every screen (-32000,-32000), never activated and
 * not on the taskbar, so it never shows on the desktop or takes the focus; the watcher asks
 * Windows about it as about the game's. */
static LRESULT CALLBACK test_window_proc(HWND window, UINT message, WPARAM w, LPARAM l)
{
    return DefWindowProcW(window, message, w, l);
}

static HWND test_window(void)
{
    WNDCLASSW c = { 0 };
    c.lpfnWndProc = test_window_proc;
    c.hInstance = GetModuleHandleW(NULL);
    c.lpszClassName = L"OniMoonoHangTest";
    RegisterClassW(&c);
    HWND window = CreateWindowExW(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, c.lpszClassName, L"Moono hang test", WS_POPUP,
                                  -32000, -32000, 64, 64, NULL, NULL, c.hInstance, NULL);
    if (!window) return NULL;
    ShowWindow(window, SW_SHOWNOACTIVATE);
    shared->window = (ULONG64)(ULONG_PTR)window;
    return window;
}

/* Takes the window's messages for `ms`, or until the watcher ends a hang episode (`until_episode`). */
static void pump(DWORD ms, int until_episode)
{
    LONG episodes = shared->hang.episodes;
    ULONGLONG until = GetTickCount64() + ms;
    while (GetTickCount64() < until && !(until_episode && shared->hang.episodes != episodes))
    {
        MSG message;
        while (PeekMessageW(&message, NULL, 0, 0, PM_REMOVE)) { TranslateMessage(&message); DispatchMessageW(&message); }
        MsgWaitForMultipleObjects(0, NULL, FALSE, 50, QS_ALLINPUT);
    }
}

/* `hang-file`: the thread waits for a file's lock another handle holds, as for a write that does
 * not end (both keep the file object busy); never returns. */
static void wait_for_file(void)
{
    wchar_t path[PATH_MOST];
    DWORD n = GetTempPathW(PATH_MOST - 32, path);
    if (n == 0 || n > PATH_MOST - 32) return;
    wcscat_s(path, PATH_MOST, L"moono-hang-file.txt");
    DWORD share = FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE;
    HANDLE holder = CreateFileW(path, GENERIC_WRITE, share, NULL, CREATE_ALWAYS, FILE_FLAG_DELETE_ON_CLOSE, NULL);
    HANDLE file = CreateFileW(path, GENERIC_WRITE, share, NULL, OPEN_EXISTING, 0, NULL);
    OVERLAPPED whole = { 0 };
    if (LockFileEx(holder, LOCKFILE_EXCLUSIVE_LOCK, 0, 16, 0, &whole)) LockFileEx(file, LOCKFILE_EXCLUSIVE_LOCK, 0, 16, 0, &whole);
}

/* `hang`: as Windows ends a hung game once the player chooses "Close the program", once the
 * watcher has seen the hang and written its dump (40 s at most). */
static DWORD WINAPI hang_ender(void *unused)
{
    (void)unused;
    for (int i = 0; i < 400 && shared->hang.state != HANG_HUNG; i++) Sleep(100);
    TerminateProcess(GetCurrentProcess(), 0xCFFFFFFF);
    return 0;
}

/* The colony load's progress moves, as Breadcrumbs.LoadProgressed moves it. */
static void load_tick(void)
{
    LONG v = shared->crumbs.load + 1;
    shared->crumbs.load = v ? v : 1;
}

/* `raised-again`: as a C++ `catch (...) { throw; }` around a fault. */
static void catch_and_raise(void)
{
    EXCEPTION_RECORD r = { 0 };
    __try
    {
        *nowhere = 1;
    }
    __except (r = *GetExceptionInformation()->ExceptionRecord, EXCEPTION_EXECUTE_HANDLER)
    {
        RaiseException(r.ExceptionCode, r.ExceptionFlags, r.NumberParameters, r.ExceptionInformation);
    }
}

/* Faults on purpose, in native code: `access-violation` and `recursion` (a stack overflow) on the
 * calling thread, `thread` on a new native thread, `thread-async` there without waiting for it (the
 * main thread goes on, as for a crash on a worker thread of the game's), `stack-overflow` there too, `fastfail`, `heap`,
 * `gs`, `abort`, `terminate` (as taskkill /F ends a process), `exit` (ExitProcess(3), as a native
 * exit(3)); `fastfail-reported` is `fastfail` with Windows Error Reporting on,
 * as in play (SEM_NOGPFAULTERRORBOX turns it off, and with it the helper), as are `gs` and
 * `abort`; `earlier-fault` a stack overflow a native thread handles (noted at first chance),
 * then TerminateProcess with 0xC0000005, an end with
 * another code than the noted fault's that no handler saw (#117); `raised-again` an access
 * violation caught and raised again (raised_again); `hang` a window (test_window)
 * whose thread stops taking its messages until it is ended with 0xCFFFFFFF, `hang-file` the same
 * while it waits for a file (wait_for_file), `hang-recover` one
 * that stops for 9 s and goes on (returning once the watcher has ended the episode, 25 s at most),
 * `hang-later` that, then answering for 12 s (past HANG_LATE_MS) before an end with 0xCFFFFFFF
 * (#136's: a session's hang dumps, and an end no episode explains); during a colony load (the
 * breadcrumbs' `load`, as Breadcrumbs.LoadBegin sets it), `hang-load-moving` one that stops for
 * 9 s while the load's progress moves and goes on (no dump: the load went on), `hang-load` one
 * whose load stops moving too, ended with 0xCFFFFFFF once the watcher's dump is written.
 * Returns 0 for an unknown name (or a hang case without the watcher). No error dialog either way. */
__declspec(dllexport) int moono_crash_test(const wchar_t *what)
{
    /* Windows Error Reporting on, as in play: its event, and the helper's dump. */
    if (wcscmp(what, L"fastfail-reported") == 0) __fastfail(7 /* FAST_FAIL_FATAL_APP_EXIT */);
    if (wcscmp(what, L"gs") == 0) { overrun(64); return 1; }
    if (wcscmp(what, L"abort") == 0) abort();
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX);
    if (wcscmp(what, L"access-violation") == 0) *nowhere = 1;
    else if (wcscmp(what, L"raised-again") == 0) catch_and_raise();
    else if (wcscmp(what, L"thread") == 0 || wcscmp(what, L"stack-overflow") == 0)
    {
        HANDLE thread = CreateThread(NULL, 0, faulting_thread, (void *)(ULONG_PTR)(what[0] == L's'), 0, NULL);
        if (thread) WaitForSingleObject(thread, INFINITE);
    }
    else if (wcscmp(what, L"thread-async") == 0)
    {
        /* As a crash on a worker thread of the game's (SimDLL's): the main thread goes on. */
        HANDLE thread = CreateThread(NULL, 0, faulting_thread, NULL, 0, NULL);
        if (thread) CloseHandle(thread);
    }
    else if (wcscmp(what, L"recursion") == 0) recurse(0);
    else if (wcscmp(what, L"fastfail") == 0) __fastfail(7 /* FAST_FAIL_FATAL_APP_EXIT */);
    else if (wcscmp(what, L"heap") == 0)
    {
        HANDLE heap = GetProcessHeap();
        void *block = HeapAlloc(heap, 0, 64);
        HeapFree(heap, 0, block);
        HeapFree(heap, 0, block);
        HeapFree(heap, 0, block);
    }
    else if (wcscmp(what, L"terminate") == 0) TerminateProcess(GetCurrentProcess(), 1);
    else if (wcscmp(what, L"exit") == 0) ExitProcess(3);
    else if (wcscmp(what, L"hang") == 0 || wcscmp(what, L"hang-recover") == 0 || wcscmp(what, L"hang-later") == 0
             || wcscmp(what, L"hang-file") == 0)
    {
        if (!shared) return 0;
        HWND window = test_window();
        if (!window) return 0;
        pump(1000, 0);
        if (what[4] == 0 || what[5] == L'f')
        {
            HANDLE ender = CreateThread(NULL, 0, hang_ender, NULL, 0, NULL);
            if (ender) CloseHandle(ender);
            if (what[4]) wait_for_file();
            Sleep(INFINITE);
        }
        Sleep(9000);
        pump(25000, 1);
        if (what[5] == L'l')
        {
            pump(12000, 0);
            TerminateProcess(GetCurrentProcess(), 0xCFFFFFFF);
        }
        shared->window = 0;
        DestroyWindow(window);
    }
    else if (wcscmp(what, L"hang-load-moving") == 0 || wcscmp(what, L"hang-load") == 0)
    {
        if (!shared) return 0;
        HWND window = test_window();
        if (!window) return 0;
        load_tick();
        pump(1000, 0);
        if (what[9] == 0)
        {
            load_tick();
            HANDLE ender = CreateThread(NULL, 0, hang_ender, NULL, 0, NULL);
            if (ender) CloseHandle(ender);
            Sleep(INFINITE);
        }
        for (int i = 0; i < 90; i++) { Sleep(100); load_tick(); }
        pump(25000, 1);
        shared->window = 0;
        DestroyWindow(window);
    }
    else if (wcscmp(what, L"earlier-fault") == 0)
    {
        HANDLE thread = CreateThread(NULL, 0, handled_overflow, NULL, 0, NULL);
        if (thread) WaitForSingleObject(thread, INFINITE);
        TerminateProcess(GetCurrentProcess(), 0xC0000005);
    }
    else return 0;
    return 1;
}

#endif

/* ---- the watcher ---------------------------------------------------------------------------- */

typedef BOOL (WINAPI *mini_dump_write_dump_fn)(HANDLE, DWORD, HANDLE, MINIDUMP_TYPE, PMINIDUMP_EXCEPTION_INFORMATION,
                                               PMINIDUMP_USER_STREAM_INFORMATION, PMINIDUMP_CALLBACK_INFORMATION);
typedef LONG (NTAPI *process_fn)(HANDLE);

static HANDLE game;
/* When the dump of the game's fatal error was written (GetTickCount64), 0 before. */
static volatile ULONGLONG dying_since;
static int ended_dying;
#define DYING_GRACE 20000
static HANDLE stderr_copy;
static CRITICAL_SECTION dump_lock;
static int dumped;
static DWORD dump_thread;   /* the dump's faulting thread while one is written, for the runtime's data */
static wchar_t dump_path[PATH_MOST];
static ULONG64 dump_size;
/* The last dump_file's write: the reads of the game's memory dbghelp reported failed (it leaves
 * that memory out and goes on) and the first one's status; and the error of our own read of the
 * main thread's stack after it (0: read), as dbghelp reports no failure reading the stacks, which
 * it leaves out without a word (oni-moono-crashes#2's dump had none of them). ONI_TEST_DUMP_NO_READ
 * (test builds: MOONO_NO_TEST_HOOKS leaves it out) writes and reads through a handle without
 * PROCESS_VM_READ, as security software that strips that right would leave us. */
static ULONG dump_read_failures;
static HRESULT dump_read_status;
static DWORD dump_stack_error;
/* A hang dump's limit on what it adds to dbghelp's own (the runtime's data, its regions): the
 * game stays suspended all the while, and a quit to the main menu in a large colony had it
 * paused 18.7 s, 115,171 reads failing (#192). Past DUMP_HANG_ADD_MS since the suspend, or once
 * DUMP_FAILURES_MOST reads have failed, the data library's reads fail, it is given no more
 * regions, and dbghelp none either: the dump keeps the threads, their stacks and registers, the
 * handles and what was added by then. dump_deadline: that tick (GetTickCount64), 0 for no limit
 * (a crash's dump, the game ending anyway); dump_cut: the last dump_file stopped adding at it. */
#define DUMP_HANG_ADD_MS 3000
#define DUMP_FAILURES_MOST 1024
static ULONGLONG dump_deadline;
static int dump_cut;

/* Whether the dump being written is past its limit (dump_deadline, DUMP_FAILURES_MOST); notes
 * dump_cut when it is. */
static int dump_overdue(void)
{
    if (!dump_deadline) return 0;
    if (dump_read_failures < DUMP_FAILURES_MOST && GetTickCount64() < dump_deadline) return 0;
    dump_cut = 1;
    return 1;
}
/* The hang dumps this watcher wrote (this session's), oldest first: pruning keeps them, and the
 * crash window's zip takes them (crash_dialog.h's CRASH_HANG_DUMPS_MOST, HANG_DUMPS_MOST below). */
static wchar_t session_hangs[CRASH_HANG_DUMPS_MOST][PATH_MOST];
static int session_hang_count;
static crash_runtime_text runtime;   /* the runtime's text on standard error (crash_common.c) */

/* A heap failure (0xC0000374): the exception's first parameter points at ntdll's record of it
 * (the heap, the damaged block, the blocks before and after it, the stack that found it), which
 * the minidump otherwise leaves out with the rest of ntdll's data. The dump gets the record and
 * 1 KB around each address in it that points into the game's private read-write memory. */
static struct { ULONG64 at; ULONG size; } extra[16];
static int extra_count, extra_next;

static void heap_failure_memory(void)
{
    if (shared->record.ExceptionCode != STATUS_HEAP_CORRUPTION_CODE || shared->record.NumberParameters < 1) return;
    ULONG64 info = shared->record.ExceptionInformation[0], words[12];
    SIZE_T got = 0;
    if (!info || !ReadProcessMemory(game, (void *)info, words, sizeof words, &got) || got != sizeof words) return;
    extra[extra_count].at = info;
    extra[extra_count++].size = 0x200;
    for (int i = 0; i < 12 && extra_count < 16; i++)
    {
        MEMORY_BASIC_INFORMATION m;
        if (words[i] < 0x10000 || !VirtualQueryEx(game, (void *)words[i], &m, sizeof m)) continue;
        if (m.State != MEM_COMMIT || m.Type != MEM_PRIVATE || (m.Protect & PAGE_GUARD)
            || !(m.Protect & (PAGE_READWRITE | PAGE_WRITECOPY | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY))) continue;
        ULONG64 base = (ULONG64)m.BaseAddress, end = base + m.RegionSize;
        ULONG64 from = words[i] - base > 512 ? words[i] - 512 : base, to = end - words[i] > 512 ? words[i] + 512 : end;
        extra[extra_count].at = from;
        extra[extra_count++].size = (ULONG)(to - from);
    }
}

/* ---- the runtime's data for SOS (the managed stacks) ---------------------------------------- */

/* A small dump holds the threads' stacks, not the runtime's records of them (its thread store,
 * the methods' descriptions, the generated code's headers), so SOS (dotnet-dump's clrstack) could
 * read no managed stack from it. The runtime's own data access library (mscordaccore.dll, beside
 * coreclr.dll) names the memory a minidump needs for that (ICLRDataEnumMemoryRegions, as
 * dbghelp asks it when the runtime is registered in MiniDumpAuxiliaryDlls, which an installed
 * .NET's is and a self-contained player's is not): asked here through a data target over
 * ReadProcessMemory, its regions go to the dump through dump_callback. Interfaces from the
 * runtime's clrdata.idl. ONI_MOONO_DUMP_DAC=off leaves it out, =system leaves it to dbghelp (for
 * comparing). */
typedef ULONG64 CLRDATA_ADDRESS;
#define same_guid(a, b) (memcmp((a), (b), sizeof(GUID)) == 0)
typedef struct dac_target dac_target;
typedef struct
{
    HRESULT (STDMETHODCALLTYPE *QueryInterface)(dac_target *, const GUID *, void **);
    ULONG (STDMETHODCALLTYPE *AddRef)(dac_target *);
    ULONG (STDMETHODCALLTYPE *Release)(dac_target *);
    HRESULT (STDMETHODCALLTYPE *GetMachineType)(dac_target *, ULONG32 *);
    HRESULT (STDMETHODCALLTYPE *GetPointerSize)(dac_target *, ULONG32 *);
    HRESULT (STDMETHODCALLTYPE *GetImageBase)(dac_target *, LPCWSTR, CLRDATA_ADDRESS *);
    HRESULT (STDMETHODCALLTYPE *ReadVirtual)(dac_target *, CLRDATA_ADDRESS, BYTE *, ULONG32, ULONG32 *);
    HRESULT (STDMETHODCALLTYPE *WriteVirtual)(dac_target *, CLRDATA_ADDRESS, BYTE *, ULONG32, ULONG32 *);
    HRESULT (STDMETHODCALLTYPE *GetTLSValue)(dac_target *, ULONG32, ULONG32, CLRDATA_ADDRESS *);
    HRESULT (STDMETHODCALLTYPE *SetTLSValue)(dac_target *, ULONG32, ULONG32, CLRDATA_ADDRESS);
    HRESULT (STDMETHODCALLTYPE *GetCurrentThreadID)(dac_target *, ULONG32 *);
    HRESULT (STDMETHODCALLTYPE *GetThreadContext)(dac_target *, ULONG32, ULONG32, ULONG32, BYTE *);
    HRESULT (STDMETHODCALLTYPE *SetThreadContext)(dac_target *, ULONG32, ULONG32, BYTE *);
    HRESULT (STDMETHODCALLTYPE *Request)(dac_target *, ULONG32, ULONG32, BYTE *, ULONG32, BYTE *);
} dac_target_vtbl;
struct dac_target { const dac_target_vtbl *v; };

typedef struct dac_locator dac_locator;
typedef struct
{
    HRESULT (STDMETHODCALLTYPE *QueryInterface)(dac_locator *, const GUID *, void **);
    ULONG (STDMETHODCALLTYPE *AddRef)(dac_locator *);
    ULONG (STDMETHODCALLTYPE *Release)(dac_locator *);
    HRESULT (STDMETHODCALLTYPE *GetRuntimeBase)(dac_locator *, CLRDATA_ADDRESS *);
} dac_locator_vtbl;
struct dac_locator { const dac_locator_vtbl *v; };

typedef struct dac_regions dac_regions;
typedef struct
{
    HRESULT (STDMETHODCALLTYPE *QueryInterface)(dac_regions *, const GUID *, void **);
    ULONG (STDMETHODCALLTYPE *AddRef)(dac_regions *);
    ULONG (STDMETHODCALLTYPE *Release)(dac_regions *);
    HRESULT (STDMETHODCALLTYPE *EnumMemoryRegion)(dac_regions *, CLRDATA_ADDRESS, ULONG32);
} dac_regions_vtbl;
struct dac_regions { const dac_regions_vtbl *v; };

typedef struct dac_enum dac_enum;
typedef struct
{
    HRESULT (STDMETHODCALLTYPE *QueryInterface)(dac_enum *, const GUID *, void **);
    ULONG (STDMETHODCALLTYPE *AddRef)(dac_enum *);
    ULONG (STDMETHODCALLTYPE *Release)(dac_enum *);
    HRESULT (STDMETHODCALLTYPE *EnumMemoryRegions)(dac_enum *, dac_regions *, ULONG32, ULONG32);
} dac_enum_vtbl;
struct dac_enum { const dac_enum_vtbl *v; };

typedef HRESULT (STDAPICALLTYPE *clr_data_create_instance_fn)(const GUID *, dac_target *, void **);

static const GUID iid_unknown = { 0x00000000, 0x0000, 0x0000, { 0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46 } };
static const GUID iid_data_target = { 0x3E11CCEE, 0xD08B, 0x43e5, { 0xAF, 0x01, 0x32, 0x71, 0x7A, 0x64, 0xDA, 0x03 } };
static const GUID iid_runtime_locator = { 0xb760bf44, 0x9377, 0x4597, { 0x8b, 0xe7, 0x58, 0x08, 0x3b, 0xdc, 0x51, 0x46 } };
static const GUID iid_regions_callback = { 0xBCDD6908, 0xBA2D, 0x4ec5, { 0x96, 0xCF, 0xDF, 0x4D, 0x5C, 0xDC, 0xB4, 0xA4 } };
static const GUID iid_enum_memory_regions = { 0x471c35b4, 0x7c2f, 0x4ef0, { 0xa9, 0x45, 0x00, 0xf8, 0xc3, 0x80, 0x56, 0xf1 } };

#define DAC_REGIONS_MOST (1 << 20)
#define DAC_BYTES_MOST (256ull << 20)
#define CLRDATA_ENUM_MEM_MINI 0
#define CLRDATA_ENUM_MEM_TRIAGE 2

typedef struct { ULONG64 at; ULONG size; } dac_range;
static dac_range *dac_found;
static int dac_count, dac_next, dac_most;
static ULONG64 dac_bytes;
static ULONG64 dac_runtime_base;
static wchar_t dac_runtime_path[PATH_MOST];

/* The game's loaded module named `name` (a path, or a file name alone: matched on the file part),
 * its base, and its path into `path` when given; 0 when none. */
static ULONG64 game_module(const wchar_t *name, wchar_t *path)
{
    static HMODULE modules[1024];
    static wchar_t file[PATH_MOST];
    DWORD needed = 0;
    if (!K32EnumProcessModulesEx(game, modules, sizeof modules, &needed, LIST_MODULES_ALL)) return 0;
    int whole = wcschr(name, L'\\') != NULL || wcschr(name, L'/') != NULL;
    for (DWORD i = 0; i < needed / sizeof(HMODULE) && i < _countof(modules); i++)
    {
        if (!K32GetModuleFileNameExW(game, modules[i], file, PATH_MOST)) continue;
        const wchar_t *part = wcsrchr(file, L'\\');
        part = part ? part + 1 : file;
        if (_wcsicmp(whole ? file : part, name) == 0)
        {
            if (path) wcscpy_s(path, PATH_MOST, file);
            return (ULONG64)(ULONG_PTR)modules[i];
        }
    }
    return 0;
}

/* `name` in this process's own folder (the player's, as the executable's path names it) into
 * `path`; 0 when it doesn't fit. */
static int own_file(const wchar_t *name, wchar_t *path)
{
    DWORD n = GetModuleFileNameW(NULL, path, PATH_MOST);
    if (!n || n >= PATH_MOST) return 0;
    wchar_t *slash = wcsrchr(path, L'\\');
    if (!slash || (size_t)(slash + 1 - path) + wcslen(name) + 1 >= PATH_MOST) return 0;
    wcscpy_s(slash + 1, PATH_MOST - (slash + 1 - path), name);
    return 1;
}

/* The file's identity (volume and file id), opened without following a reparse point at it. */
static int file_identity(const wchar_t *path, FILE_ID_INFO *id)
{
    HANDLE h = CreateFileW(path, FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, NULL, OPEN_EXISTING,
                           FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, NULL);
    if (h == INVALID_HANDLE_VALUE) return 0;
    int ok = GetFileInformationByHandleEx(h, FileIdInfo, id, sizeof *id);
    CloseHandle(h);
    return ok;
}

/* Whether the image the kernel has mapped at `base` in the game is the file at `path` (the
 * mapping's own file, which the game can't rename, compared by volume and file id). */
static int mapped_is(ULONG64 base, const wchar_t *path)
{
    static wchar_t device[PATH_MOST], global[PATH_MOST + 32];
    if (!K32GetMappedFileNameW(game, (LPVOID)(ULONG_PTR)base, device, PATH_MOST)) return 0;
    swprintf_s(global, _countof(global), L"\\\\?\\GLOBALROOT%ls", device);
    FILE_ID_INFO mapped, own;
    return file_identity(global, &mapped) && file_identity(path, &own)
        && mapped.VolumeSerialNumber == own.VolumeSerialNumber && memcmp(&mapped.FileId, &own.FileId, sizeof own.FileId) == 0;
}

/* The game's runtime among this watcher's own files: its coreclr.dll is the image mapped in the
 * game at `base` (mapped_is). The watcher's own folder holds it when the player was started from
 * its folder; in the versioned install (host.c, docs/INSTALL-MODES.md) the watcher is the entry
 * point ROOT\OniMoono.exe and the runtime is in one of ROOT\player\VERSION\ (or a bootstrap's
 * copy, .bootstrap-PID). Never a folder the game names. The coreclr.dll's path into `path`; 0
 * when none is the mapped one. */
#define RUNTIME_FOLDERS_MOST 64
static int own_runtime(ULONG64 base, wchar_t *path)
{
    if (!own_file(L"coreclr.dll", path)) return 0;
    if (mapped_is(base, path)) return 1;
    static wchar_t root[PATH_MOST], pattern[PATH_MOST];
    wcscpy_s(root, PATH_MOST, path);
    wchar_t *slash = wcsrchr(root, L'\\');
    if (!slash) return 0;
    *slash = 0;
    size_t length = wcslen(root);
    /* ROOT\player\NAME\coreclr.dll, NAME at most MAX_PATH. */
    if (length + 32 + MAX_PATH >= PATH_MOST) return 0;
    swprintf_s(pattern, PATH_MOST, L"%ls\\player\\*", root);
    WIN32_FIND_DATAW found;
    HANDLE find = FindFirstFileExW(pattern, FindExInfoBasic, &found, FindExSearchLimitToDirectories, NULL, 0);
    if (find == INVALID_HANDLE_VALUE) return 0;
    int ok = 0, seen = 0;
    do
    {
        if (!(found.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) || (found.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT)
            || !wcscmp(found.cFileName, L".") || !wcscmp(found.cFileName, L".."))
            continue;
        swprintf_s(path, PATH_MOST, L"%ls\\player\\%ls\\coreclr.dll", root, found.cFileName);
        ok = mapped_is(base, path);
    } while (!ok && ++seen < RUNTIME_FOLDERS_MOST && FindNextFileW(find, &found));
    FindClose(find);
    return ok;
}

static HRESULT STDMETHODCALLTYPE dac_locator_query(dac_locator *self, const GUID *iid, void **out)
{
    if (same_guid(iid, &iid_unknown) || same_guid(iid, &iid_runtime_locator)) { *out = self; return S_OK; }
    *out = NULL;
    return E_NOINTERFACE;
}
static ULONG STDMETHODCALLTYPE dac_locator_ref(dac_locator *self) { (void)self; return 1; }
static HRESULT STDMETHODCALLTYPE dac_locator_base(dac_locator *self, CLRDATA_ADDRESS *base)
{
    (void)self;
    *base = dac_runtime_base;
    return S_OK;
}
static const dac_locator_vtbl dac_locator_v = { dac_locator_query, dac_locator_ref, dac_locator_ref, dac_locator_base };
static dac_locator dac_locator_object = { &dac_locator_v };

static HRESULT STDMETHODCALLTYPE dac_target_query(dac_target *self, const GUID *iid, void **out)
{
    if (same_guid(iid, &iid_unknown) || same_guid(iid, &iid_data_target)) { *out = self; return S_OK; }
    if (same_guid(iid, &iid_runtime_locator)) { *out = &dac_locator_object; return S_OK; }
    *out = NULL;
    return E_NOINTERFACE;
}
static ULONG STDMETHODCALLTYPE dac_target_ref(dac_target *self) { (void)self; return 1; }
static HRESULT STDMETHODCALLTYPE dac_machine(dac_target *self, ULONG32 *machine) { (void)self; *machine = IMAGE_FILE_MACHINE_AMD64; return S_OK; }
static HRESULT STDMETHODCALLTYPE dac_pointer_size(dac_target *self, ULONG32 *size) { (void)self; *size = 8; return S_OK; }
static HRESULT STDMETHODCALLTYPE dac_image_base(dac_target *self, LPCWSTR name, CLRDATA_ADDRESS *base)
{
    (void)self;
    *base = name ? game_module(name, NULL) : 0;
    return *base ? S_OK : E_FAIL;
}
/* What can be read of [address, address + size): whole, else page by page up to the first page
 * that cannot be. */
static HRESULT STDMETHODCALLTYPE dac_read(dac_target *self, CLRDATA_ADDRESS address, BYTE *buffer, ULONG32 size, ULONG32 *read)
{
    (void)self;
    SIZE_T got = 0;
    *read = 0;
    if (dump_overdue()) return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
    if (ReadProcessMemory(game, (void *)(ULONG_PTR)address, buffer, size, &got)) { *read = (ULONG32)got; return S_OK; }
    ULONG32 done = 0;
    while (done < size)
    {
        ULONG32 page = 0x1000 - (ULONG32)((address + done) & 0xFFF);
        if (page > size - done) page = size - done;
        if (!ReadProcessMemory(game, (void *)(ULONG_PTR)(address + done), buffer + done, page, &got) || got != page) break;
        done += page;
    }
    *read = done;
    return done ? S_OK : HRESULT_FROM_WIN32(ERROR_PARTIAL_COPY);
}
static HRESULT STDMETHODCALLTYPE dac_write(dac_target *self, CLRDATA_ADDRESS a, BYTE *b, ULONG32 s, ULONG32 *w)
{
    (void)self; (void)a; (void)b; (void)s; *w = 0;
    return E_NOTIMPL;
}
static HRESULT STDMETHODCALLTYPE dac_get_tls(dac_target *self, ULONG32 t, ULONG32 i, CLRDATA_ADDRESS *v)
{
    (void)self; (void)t; (void)i; *v = 0;
    return E_NOTIMPL;
}
static HRESULT STDMETHODCALLTYPE dac_set_tls(dac_target *self, ULONG32 t, ULONG32 i, CLRDATA_ADDRESS v)
{
    (void)self; (void)t; (void)i; (void)v;
    return E_NOTIMPL;
}
static HRESULT STDMETHODCALLTYPE dac_current_thread(dac_target *self, ULONG32 *thread)
{
    (void)self;
    *thread = shared->wer.state == CRASH_WER_ASKED ? shared->wer.thread
            : dump_thread ? dump_thread
            : shared->seen == SEEN_UNHANDLED ? shared->seen_thread : shared->main_thread;
    return *thread ? S_OK : E_FAIL;
}
/* A thread of the game's (suspended meanwhile) only. */
static HRESULT STDMETHODCALLTYPE dac_get_context(dac_target *self, ULONG32 thread, ULONG32 flags, ULONG32 size, BYTE *context)
{
    (void)self;
    static __declspec(align(16)) CONTEXT c;
    HANDLE handle = OpenThread(THREAD_GET_CONTEXT | THREAD_QUERY_LIMITED_INFORMATION, FALSE, thread);
    if (!handle) return HRESULT_FROM_WIN32(GetLastError());
    HRESULT result = E_FAIL;
    memset(&c, 0, sizeof c);
    c.ContextFlags = flags;
    if (GetProcessIdOfThread(handle) == GetProcessId(game) && GetThreadContext(handle, &c))
    {
        memcpy(context, &c, size < sizeof c ? size : sizeof c);
        result = S_OK;
    }
    CloseHandle(handle);
    return result;
}
static HRESULT STDMETHODCALLTYPE dac_set_context(dac_target *self, ULONG32 t, ULONG32 s, BYTE *c)
{
    (void)self; (void)t; (void)s; (void)c;
    return E_NOTIMPL;
}
static HRESULT STDMETHODCALLTYPE dac_request(dac_target *self, ULONG32 code, ULONG32 in_size, BYTE *in, ULONG32 out_size, BYTE *out)
{
    (void)self; (void)code; (void)in_size; (void)in; (void)out_size; (void)out;
    return E_NOTIMPL;
}
static const dac_target_vtbl dac_target_v = {
    dac_target_query, dac_target_ref, dac_target_ref, dac_machine, dac_pointer_size, dac_image_base, dac_read, dac_write,
    dac_get_tls, dac_set_tls, dac_current_thread, dac_get_context, dac_set_context, dac_request,
};
static dac_target dac_target_object = { &dac_target_v };

/* Appends a region to dac_found (the dump's added memory, the runtime's); 0 when it is full. */
static int add_region(ULONG64 at, ULONG size)
{
    if (dac_count == dac_most)
    {
        int most = dac_most ? dac_most * 2 : 4096;
        if (most > DAC_REGIONS_MOST) return 0;
        void *grown = realloc(dac_found, (size_t)most * sizeof *dac_found);
        if (!grown) return 0;
        dac_found = grown;
        dac_most = most;
    }
    dac_found[dac_count].at = at;
    dac_found[dac_count++].size = size;
    return 1;
}

static HRESULT STDMETHODCALLTYPE dac_regions_query(dac_regions *self, const GUID *iid, void **out)
{
    if (same_guid(iid, &iid_unknown) || same_guid(iid, &iid_regions_callback)) { *out = self; return S_OK; }
    *out = NULL;
    return E_NOINTERFACE;
}
static ULONG STDMETHODCALLTYPE dac_regions_ref(dac_regions *self) { (void)self; return 1; }
static HRESULT STDMETHODCALLTYPE dac_region(dac_regions *self, CLRDATA_ADDRESS at, ULONG32 size)
{
    (void)self;
    if (!size || dac_bytes + size > DAC_BYTES_MOST || dump_overdue()) return E_FAIL;
    if (!add_region(at, size)) return E_OUTOFMEMORY;
    dac_bytes += size;
    return S_OK;
}
static const dac_regions_vtbl dac_regions_v = { dac_regions_query, dac_regions_ref, dac_regions_ref, dac_region };
static dac_regions dac_regions_object = { &dac_regions_v };

static int region_order(const void *a, const void *b)
{
    ULONG64 x = ((const ULONG64 *)a)[0], y = ((const ULONG64 *)b)[0];
    return x < y ? -1 : x > y;
}

/* "off", "system" or "" (ours), from ONI_MOONO_DUMP_DAC. */
static const wchar_t *dac_mode(void)
{
    static wchar_t value[16];
    if (!GetEnvironmentVariableW(L"ONI_MOONO_DUMP_DAC", value, 16)) value[0] = 0;
    return value;
}

/* The runtime's regions for a minidump of type `type` into dac_found (merge_regions sorts and
 * merges them), the game suspended; nothing when the game has no runtime yet or its library will not load. */
static void dac_memory(MINIDUMP_TYPE type, ULONG32 flags)
{
    dac_count = dac_next = 0;
    dac_bytes = 0;
    /* The runtime's data library is loaded from beside the runtime among this watcher's own
     * files alone (own_runtime), never from a path the game names (its loader list, which the
     * game can rewrite), and only when that coreclr.dll is the runtime mapped in the game. */
    dac_runtime_base = game_module(L"coreclr.dll", NULL);
    if (!dac_runtime_base) return;
    if (!own_runtime(dac_runtime_base, dac_runtime_path)) return;
    static wchar_t dac_path[PATH_MOST];
    wcscpy_s(dac_path, PATH_MOST, dac_runtime_path);
    wchar_t *name = wcsrchr(dac_path, L'\\') + 1;
    if ((size_t)(name - dac_path) + 17 > PATH_MOST) return;
    wcscpy_s(name, PATH_MOST - (name - dac_path), L"mscordaccore.dll");
    HMODULE dac = LoadLibraryExW(dac_path, NULL, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!dac) return;
    clr_data_create_instance_fn create = (clr_data_create_instance_fn)GetProcAddress(dac, "CLRDataCreateInstance");
    dac_enum *regions = NULL;
    __try
    {
        if (create && SUCCEEDED(create(&iid_enum_memory_regions, &dac_target_object, (void **)&regions)) && regions)
        {
            regions->v->EnumMemoryRegions(regions, &dac_regions_object, (ULONG32)type, flags);
            regions->v->Release(regions);
        }
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        /* Keep what it named before it failed. */
    }
    FreeLibrary(dac);
}

/* coreclr.dll's writable sections in the game (.data with its zero-filled tail, which holds what
 * a .bss would): the runtime's statics, the server GC's among them (its joins' state, the heap
 * count's data and history, which #174's dump of a deadlock in change_heap_count lacked). From
 * the image's headers as mapped in the game, read defensively: nothing when they do not add up,
 * at most RUNTIME_DATA_MOST bytes. The game suspended. */
#define RUNTIME_DATA_MOST (8u << 20)
static void runtime_data_memory(void)
{
    ULONG64 base = game_module(L"coreclr.dll", NULL);
    if (!base) return;
    IMAGE_DOS_HEADER dos;
    IMAGE_NT_HEADERS64 nt;
    static IMAGE_SECTION_HEADER sections[96];
    SIZE_T got = 0;
    if (!ReadProcessMemory(game, (void *)(ULONG_PTR)base, &dos, sizeof dos, &got) || got != sizeof dos
        || dos.e_magic != IMAGE_DOS_SIGNATURE || dos.e_lfanew < (LONG)sizeof dos || dos.e_lfanew > 0x10000) return;
    if (!ReadProcessMemory(game, (void *)(ULONG_PTR)(base + (ULONG)dos.e_lfanew), &nt, sizeof nt, &got) || got != sizeof nt
        || nt.Signature != IMAGE_NT_SIGNATURE || nt.OptionalHeader.Magic != IMAGE_NT_OPTIONAL_HDR64_MAGIC) return;
    ULONG count = nt.FileHeader.NumberOfSections, image = nt.OptionalHeader.SizeOfImage;
    if (!count || count > _countof(sections) || nt.FileHeader.SizeOfOptionalHeader < sizeof nt.OptionalHeader) return;
    ULONG64 table = (ULONG)dos.e_lfanew + offsetof(IMAGE_NT_HEADERS64, OptionalHeader) + nt.FileHeader.SizeOfOptionalHeader;
    if (table + count * sizeof *sections > image) return;
    if (!ReadProcessMemory(game, (void *)(ULONG_PTR)(base + table), sections, count * sizeof *sections, &got)
        || got != count * sizeof *sections) return;
    ULONG64 added = 0;
    for (ULONG i = 0; i < count; i++)
    {
        const IMAGE_SECTION_HEADER *s = &sections[i];
        if (!(s->Characteristics & IMAGE_SCN_MEM_WRITE)) continue;
        ULONG64 at = s->VirtualAddress, size = s->Misc.VirtualSize ? s->Misc.VirtualSize : s->SizeOfRawData;
        if (!size || at >= image || size > image - at) continue;
        if (size > RUNTIME_DATA_MOST - added) size = RUNTIME_DATA_MOST - added;
        if (!size || !add_region(base + at, (ULONG)size)) break;
        added += size;
    }
}

/* dac_found sorted, overlaps merged. */
static void merge_regions(void)
{
    if (!dac_count) return;
    qsort(dac_found, (size_t)dac_count, sizeof *dac_found, region_order);
    int kept = 0;
    for (int i = 1; i < dac_count; i++)
    {
        ULONG64 end = dac_found[kept].at + dac_found[kept].size;
        if (dac_found[i].at <= end)
        {
            ULONG64 to = dac_found[i].at + dac_found[i].size;
            if (to > end && to - dac_found[kept].at < 0x80000000ull) dac_found[kept].size = (ULONG)(to - dac_found[kept].at);
            else if (to > end) dac_found[++kept] = dac_found[i];
        }
        else dac_found[++kept] = dac_found[i];
    }
    dac_count = kept + 1;
}

/* dac_found (sorted, merged) cut to the game's committed memory that can be read, so a region
 * the data library names in memory the runtime only reserved (the GC reserves its tables and
 * regions far ahead) is not a read that fails in dbghelp. The game suspended. */
static void readable_regions(void)
{
    if (!dac_count) return;
    int most = dac_count + 1024, kept = 0;
    if (most > DAC_REGIONS_MOST) most = DAC_REGIONS_MOST;
    dac_range *readable = malloc((size_t)most * sizeof *readable);
    if (!readable) return;
    for (int i = 0; i < dac_count; i++)
    {
        ULONG64 at = dac_found[i].at, end = at + dac_found[i].size;
        while (at < end)
        {
            MEMORY_BASIC_INFORMATION m;
            if (dump_overdue() || !VirtualQueryEx(game, (void *)(ULONG_PTR)at, &m, sizeof m)) break;
            ULONG64 to = (ULONG64)m.BaseAddress + m.RegionSize;
            if (to <= at) break;
            if (to > end) to = end;
            if (m.State == MEM_COMMIT && m.Protect && !(m.Protect & (PAGE_NOACCESS | PAGE_GUARD)))
            {
                /* A region split in pieces adds to the count: grow, up to DAC_REGIONS_MOST. */
                if (kept == most)
                {
                    int more = most * 2 < DAC_REGIONS_MOST ? most * 2 : DAC_REGIONS_MOST;
                    dac_range *grown = more > most ? realloc(readable, (size_t)more * sizeof *readable) : NULL;
                    if (!grown) { i = dac_count; break; }
                    readable = grown;
                    most = more;
                }
                readable[kept].at = at;
                readable[kept++].size = (ULONG)(to - at);
            }
            at = to;
        }
    }
    free(dac_found);
    dac_found = readable;
    dac_most = most;
    dac_count = kept;
}

/* Adds the memory above to the dump; the rest as without a callback. */
static BOOL CALLBACK dump_callback(void *context, PMINIDUMP_CALLBACK_INPUT in, PMINIDUMP_CALLBACK_OUTPUT out)
{
    (void)context;
    switch (in->CallbackType)
    {
    case IncludeModuleCallback: case IncludeThreadCallback: case ModuleCallback: case ThreadCallback: case ThreadExCallback:
        return TRUE;
    case ReadMemoryFailureCallback:
        if (!dump_read_failures++) dump_read_status = in->ReadMemoryFailure.FailureStatus;
        out->Status = S_OK;
        return TRUE;
    case MemoryCallback:
        if (dump_overdue()) return FALSE;
        if (extra_next < extra_count)
        {
            out->MemoryBase = extra[extra_next].at;
            out->MemorySize = extra[extra_next++].size;
            return TRUE;
        }
        if (dac_next >= dac_count) return FALSE;
        out->MemoryBase = dac_found[dac_next].at;
        out->MemorySize = dac_found[dac_next++].size;
        return TRUE;
    default:
        return FALSE;
    }
}

/* Our dump's name, PREFIX-YYYYMMDD-hhmmss.dmp (crash-, hang-), and nothing else. */
static int is_dump_name(const wchar_t *name, const wchar_t *prefix)
{
    static const wchar_t shape[] = L"-########-######.dmp";
    size_t n = wcslen(prefix);
    if (wcsncmp(name, prefix, n)) return 0;
    name += n;
    for (int i = 0; shape[i]; i++, name++)
        if (shape[i] == L'#' ? *name < L'0' || *name > L'9' : *name != shape[i]) return 0;
    return *name == 0;
}

/* Whether `name` is one of this session's hang dumps. */
static int session_hang(const wchar_t *name)
{
    for (int i = 0; i < session_hang_count; i++)
    {
        const wchar_t *slash = wcsrchr(session_hangs[i], L'\\'), *other = wcsrchr(session_hangs[i], L'/');
        if (other > slash) slash = other;
        if (!_wcsicmp(slash ? slash + 1 : session_hangs[i], name)) return 1;
    }
    return 0;
}

/* Before the dump `name` is written (`folder` its folder, with the separator): our older dumps
 * of its kind (`prefix`) there deleted but the newest (last written; the name breaks a tie), so
 * two remain with the new one; a hang dump never deletes a crash dump, nor the other way round,
 * nor one of this session's hang dumps (session_hangs, kept besides), which the crash's zip
 * takes.
 * Before, not after: a full dump is GBs, and the space comes back first; a write that fails
 * still leaves the newest older dump. Plain files only (no directories, links or other reparse
 * points); one in use or read-only stays. */
static void prune_dumps(const wchar_t *folder, const wchar_t *name, const wchar_t *prefix)
{
    static wchar_t path[PATH_MOST], newest[64];
    size_t length = wcslen(folder);
    if (length + 64 >= PATH_MOST) return;
    for (int pass = 0; pass < 2; pass++)
    {
        FILETIME newest_time = { 0, 0 };
        if (pass == 0) newest[0] = 0;
        swprintf_s(path, PATH_MOST, L"%ls%ls-*.dmp", folder, prefix);
        WIN32_FIND_DATAW found;
        HANDLE find = FindFirstFileExW(path, FindExInfoBasic, &found, FindExSearchNameMatch, NULL, 0);
        if (find == INVALID_HANDLE_VALUE) return;
        do
        {
            if ((found.dwFileAttributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT))
                || !is_dump_name(found.cFileName, prefix) || !wcscmp(found.cFileName, name) || session_hang(found.cFileName)) continue;
            if (pass == 0)
            {
                LONG later = CompareFileTime(&found.ftLastWriteTime, &newest_time);
                if (!newest[0] || later > 0 || (later == 0 && wcscmp(found.cFileName, newest) > 0))
                {
                    newest_time = found.ftLastWriteTime;
                    wcscpy_s(newest, 64, found.cFileName);
                }
            }
            else if (wcscmp(found.cFileName, newest))
            {
                swprintf_s(path, PATH_MOST, L"%ls%ls", folder, found.cFileName);
                DeleteFileW(path);
            }
        } while (FindNextFileW(find, &found));
        FindClose(find);
        if (!newest[0]) return;
    }
}

/* A minidump beside the log, PREFIX-YYYYMMDD-hhmmss.dmp, the game suspended meanwhile, into `path`
 * (empty when none was written) and `size`; `paused` the time the game was suspended, in ms.
 * `fault`: the EXCEPTION_POINTERS in the game of a fault in the shared page (pointers_in_game:
 * the game's noted one, or the helper's; fatal_pointers_in_game: first_of_all's), on `thread`, as
 * the dump's exception; 0 for none. `full`: with the process's
 * memory (--crash-dumps full). `comment`: a comment stream (what the dump is of), or NULL. Under
 * dump_lock. */
/* The kinds of dump_file's dumps. */
enum { DUMP_SMALL, DUMP_FULL, DUMP_TRIAGE };
#ifndef MiniDumpFilterTriage
#define MiniDumpFilterTriage ((MINIDUMP_TYPE)0x00100000)
#endif

static void dump_file(const wchar_t *prefix, ULONG64 fault_at, DWORD thread, int kind, const wchar_t *comment,
                      ULONG budget_ms, wchar_t *path, ULONG64 *size_out, double *paused)
{
    HMODULE ntdll = GetModuleHandleW(L"ntdll.dll");
    process_fn suspend = (process_fn)GetProcAddress(ntdll, "NtSuspendProcess");
    process_fn resume = (process_fn)GetProcAddress(ntdll, "NtResumeProcess");
    wchar_t system[MAX_PATH], dll[MAX_PATH];
    HMODULE dbghelp = NULL;
    if (GetSystemDirectoryW(system, MAX_PATH))
    {
        swprintf_s(dll, MAX_PATH, L"%ls\\dbghelp.dll", system);
        dbghelp = LoadLibraryW(dll);
    }
    mini_dump_write_dump_fn write = dbghelp ? (mini_dump_write_dump_fn)GetProcAddress(dbghelp, "MiniDumpWriteDump") : NULL;
    wcsncpy_s(path, PATH_MOST, log_path_of(), _TRUNCATE);
    wchar_t *slash = wcsrchr(path, L'\\'), *other = wcsrchr(path, L'/');
    if (other > slash) slash = other;
    SYSTEMTIME now;
    GetLocalTime(&now);
    if (paused) *paused = 0;
    if (!slash || !write) { path[0] = 0; return; }
    static wchar_t folder[PATH_MOST];
    slash[1] = 0;
    wcscpy_s(folder, PATH_MOST, path);
    swprintf_s(slash + 1, PATH_MOST - (slash + 1 - path), L"%ls-%04u%02u%02u-%02u%02u%02u.dmp", prefix,
               now.wYear, now.wMonth, now.wDay, now.wHour, now.wMinute, now.wSecond);
    prune_dumps(folder, slash + 1, prefix);
    HANDLE file = CreateFileW(path, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL | (trusted ? FILE_FLAG_OPEN_REPARSE_POINT : 0), NULL);
    if (file == INVALID_HANDLE_VALUE) { path[0] = 0; return; }
    LARGE_INTEGER frequency, from, to;
    QueryPerformanceFrequency(&frequency);
    QueryPerformanceCounter(&from);
#ifndef MOONO_NO_TEST_HOOKS
    /* ONI_TEST_DUMP_ADD_MS (test builds): a hang dump's limit in place of DUMP_HANG_ADD_MS. */
    wchar_t budget_text[16];
    if (budget_ms && GetEnvironmentVariableW(L"ONI_TEST_DUMP_ADD_MS", budget_text, 16))
    {
        ULONG value = wcstoul(budget_text, NULL, 10);
        if (value) budget_ms = value;
    }
#endif
    if (suspend) suspend(game);
    dump_read_failures = 0;
    dump_read_status = S_OK;
    dump_cut = 0;
    dump_deadline = budget_ms ? GetTickCount64() + budget_ms : 0;
    MINIDUMP_EXCEPTION_INFORMATION fault = { thread, (PEXCEPTION_POINTERS)fault_at, TRUE };
    /* The threads' registers and stacks, 1 KB around each value on them that points into
     * readable memory (a heap block, an object: MiniDumpWithIndirectlyReferencedMemory) and a
     * heap failure's record with the blocks it names (heap_failure_memory). The game's handles
     * with their types, names and state (an event's kind and whether it is set: !handle), so a
     * thread's wait in a hang names what it waits on: a GC join that never woke (#174,
     * oni-moono-crashes#23) shows whether its event's handle still is an event. --crash-dumps
     * full: the process's private read-write memory (every heap, the runtime's included; not the
     * mapped images and files, which the debugger reads from disk) with the modules' data
     * sections (ntdll's heap globals and its record of a heap failure, which !heap needs to
     * decode the heaps), and the layout of all memory (!address). */
    int full = kind == DUMP_FULL;
    MINIDUMP_TYPE type = MiniDumpNormal | MiniDumpWithThreadInfo | MiniDumpWithUnloadedModules
                       | MiniDumpWithIndirectlyReferencedMemory | MiniDumpWithHandleData;
    /* A triage dump (a hang's): createdump's --triage set, as the runtime's own triage dumps
     * are made: the threads' stacks only as far as walking them needs (MiniDumpFilterMemory),
     * no memory they point to, the modules' names without their folders, and the runtime's
     * data for its triage (CLRDATA_ENUM_MEM_TRIAGE: its threads' managed stacks, without the
     * heap's objects). With the handles and coreclr.dll's statics as a small dump has them. */
    if (kind == DUMP_TRIAGE)
        type = MiniDumpFilterTriage | MiniDumpFilterMemory | MiniDumpFilterModulePaths | MiniDumpWithoutOptionalData
             | MiniDumpWithProcessThreadData | MiniDumpWithThreadInfo | MiniDumpWithUnloadedModules | MiniDumpWithHandleData
             | MiniDumpIgnoreInaccessibleMemory;
    if (full)
        type |= MiniDumpWithPrivateReadWriteMemory | MiniDumpWithDataSegs | MiniDumpWithFullMemoryInfo
                | MiniDumpIgnoreInaccessibleMemory;
    extra_count = extra_next = 0;
    dac_count = dac_next = 0;
    if (fault_at && fault_at == shared->pointers_in_game) heap_failure_memory();
    dump_thread = fault_at ? thread : 0;
    /* The runtime's data (dac_memory) in place of dbghelp's own asking (MiniDumpAuxiliaryDlls),
     * so the dump is the same whether the runtime is registered there or not. A full dump has
     * it already. */
    const wchar_t *dac = dac_mode();
    if (!full && wcscmp(dac, L"system"))
    {
        type |= MiniDumpWithoutAuxiliaryState;
        if (wcscmp(dac, L"off")) dac_memory(type, kind == DUMP_TRIAGE ? CLRDATA_ENUM_MEM_TRIAGE : CLRDATA_ENUM_MEM_MINI);
    }
    /* A full dump has the modules' data sections (MiniDumpWithDataSegs); a small one gets the
     * runtime's. */
    if (!full) runtime_data_memory();
    merge_regions();
    readable_regions();
    MINIDUMP_CALLBACK_INFORMATION callback = { dump_callback, NULL };
    MINIDUMP_USER_STREAM stream = { CommentStreamW, 0, (PVOID)comment };
    MINIDUMP_USER_STREAM_INFORMATION streams = { 1, &stream };
    if (comment) stream.BufferSize = (ULONG)((wcslen(comment) + 1) * sizeof(wchar_t));
    HANDLE target = game, unreadable = NULL;
#ifndef MOONO_NO_TEST_HOOKS
    if (GetEnvironmentVariableW(L"ONI_TEST_DUMP_NO_READ", NULL, 0)
        && DuplicateHandle(GetCurrentProcess(), game, GetCurrentProcess(), &unreadable,
                           SYNCHRONIZE | PROCESS_QUERY_INFORMATION | PROCESS_SUSPEND_RESUME, FALSE, 0))
        target = unreadable;
#endif
    BOOL ok = write(target, GetProcessId(game), file, type, fault_at ? &fault : NULL, comment ? &streams : NULL, &callback);
    dump_stack_error = 0;
#if defined(_M_X64)
    HANDLE main = shared->main_thread ? OpenThread(THREAD_GET_CONTEXT, FALSE, shared->main_thread) : NULL;
    if (main)
    {
        CONTEXT context = { 0 };
        context.ContextFlags = CONTEXT_CONTROL;
        BYTE top[64];
        SIZE_T read = 0;
        if (GetThreadContext(main, &context) && !ReadProcessMemory(target, (void *)context.Rsp, top, sizeof top, &read))
            dump_stack_error = GetLastError() ? GetLastError() : ERROR_PARTIAL_COPY;
        CloseHandle(main);
    }
#endif
    if (unreadable) CloseHandle(unreadable);
    dump_thread = 0;
    dump_deadline = 0;
    if (resume) resume(game);
    QueryPerformanceCounter(&to);
    if (paused) *paused = (double)(to.QuadPart - from.QuadPart) * 1000.0 / (double)frequency.QuadPart;
    LARGE_INTEGER size;
    if (ok && GetFileSizeEx(file, &size)) *size_out = (ULONG64)size.QuadPart;
    CloseHandle(file);
    if (!ok) { DeleteFileW(path); path[0] = 0; }
}

static int dump_via_wer;   /* the dump was asked for by the helper (wer_helper.c) */

/* The crash's minidump, once; 1 when this call wrote it. */
static int write_dump(ULONG64 fault_at, DWORD thread)
{
    int wrote = 0;
    EnterCriticalSection(&dump_lock);
    if (!dumped && shared->installed && shared->dumps)
    {
        dumped = wrote = 1;
        dump_file(L"crash", fault_at, thread, shared->dumps == 2 ? DUMP_FULL : DUMP_SMALL, NULL, 0, dump_path, &dump_size, NULL);
    }
    LeaveCriticalSection(&dump_lock);
    return wrote;
}

/* The fault the runtime's fatal-error text is about, for its dump: the newer of the one noted
 * after the runtime's vectored handler (a fault in native code) and first_of_all's (one in
 * managed code, a stack overflow, or one in the runtime's own code, which the runtime's handler
 * ends the process for), seen in the last 10 s; 0 when neither was. A null reference in the
 * runtime's code counts for 5 s only: its helpers' (a write barrier's store through a null
 * object) become NullReferenceExceptions code catches, while a fatal one's text follows at once,
 * from the faulting thread itself. */
static ULONG64 runtime_fault(DWORD *thread)
{
    ULONGLONG now = GetTickCount64(), fatal = shared->fatal_tick;
    int noted = shared->seen != SEEN_NONE && now - shared->seen_tick < 10000;
    if (fatal && now - fatal < (shared->fatal_low ? 5000u : 10000u) && (!noted || fatal > shared->seen_tick))
    {
        *thread = shared->fatal_thread;
        return shared->fatal_pointers_in_game;
    }
    *thread = shared->seen_thread;
    return noted ? shared->pointers_in_game : 0;
}

/* The game's standard error: passed on as it comes; the runtime's fatal-error text kept (up to
 * 40 lines) and, as it starts, the minidump (before the runtime ends the process). */
static DWORD WINAPI pass_on(void *pipe)
{
    static char chunk[4096], line[1024];
    DWORD line_length = 0;
    for (int open = 1; open;)
    {
        DWORD read = 0;
        if (!ReadFile((HANDLE)pipe, chunk, sizeof chunk, &read, NULL) || read == 0)
        {
            /* The end: a last line without its line break still counts. */
            if (!line_length) break;
            chunk[0] = '\n';
            read = 1;
            open = 0;
        }
        else if (stderr_copy)
        {
            DWORD written;
            WriteFile(stderr_copy, chunk, read, &written, NULL);
        }
        for (DWORD i = 0; i < read; i++)
        {
            char c = chunk[i];
            if (c != '\n' && line_length + 1 < sizeof line) { if (c != '\r') line[line_length++] = c; continue; }
            line[line_length] = 0;
            /* As the runtime's fatal-error text starts, the minidump (before it ends the process). */
            if (crash_runtime_line(&runtime, line, NULL))
            {
                DWORD thread;
                ULONG64 fault_at = runtime_fault(&thread);
                write_dump(fault_at, thread);
                if (!dying_since) dying_since = GetTickCount64();
            }
            line_length = 0;
        }
    }
    return 0;
}

/* Where the game's window is, while it is there: the crash window opens on that monitor. */
static void game_monitor(RECT *monitor)
{
    HWND window = (HWND)(ULONG_PTR)shared->window;
    if (!window || !IsWindow(window)) return;
    MONITORINFO info = { sizeof info };
    if (GetMonitorInfoW(MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST), &info)) *monitor = info.rcMonitor;
}

/* ---- hangs ---------------------------------------------------------------------------------- */

/* Windows calls a window hung once its thread has not taken its messages for 5 s ("has not
 * called PeekMessage within the internal timeout period of 5 seconds", IsHungAppWindow); it then
 * ghosts the window, and the player's "Close the program" ends the game with 0xCFFFFFFF (#136).
 * The watcher asks Windows that question once a second (IsHungAppWindow sends the game nothing)
 * and, on the first tick that sees it, writes one small dump: what the main thread was doing. An
 * episode ends after two ticks not hung in a row. */
#define HANG_RULE_MS 5000
#define HANG_DUMPS_MOST CRASH_HANG_DUMPS_MOST
/* The hang dumps a session writes. The game stays suspended for each, and on a machine that
 * had paged the game out (#222) one took 7 to 15 s: every 5 s stall became an 18 s one, and the
 * player closed the game on the third. Later hangs are logged without a dump. */
#define HANG_DUMPS_WRITTEN 1
#define HANG_LATE_MS 10000   /* an end this soon after an episode counts as during it */
/* During a colony load the dump waits while the load moves (crash_load_waits): the game's own
 * deserialization of a large save keeps the window from its messages for seconds (a late-game
 * colony's 17,000 days of reports, 6 s), and a dump then only pauses the load further. */

static struct
{
    int active, quiet, dumps;
    int decided;                     /* the episode's dump is written or refused (HANG_HUNG) */
    int in_load;                     /* a colony load was under way at one of its hung ticks */
    ULONGLONG first, last, ended;    /* ticks: the episode's first and last hung ticks, its end */
    SYSTEMTIME started;              /* local time, HANG_RULE_MS before the first hung tick */
    LONG frame;                      /* the last frame the game started then */
    ULONGLONG dump_at;               /* the dump's tick; 0: none */
    const char *no_dump;             /* why none */
    char file[768];                  /* the file the main thread was stuck on (stuck_file), or "" */
    wchar_t path[PATH_MOST];
    ULONG64 size;
    double paused;                   /* ms the game was suspended for the dump */
    ULONG read_failures;             /* the dump's failed reads of the game's memory */
    HRESULT read_status;             /* the first one's */
    DWORD stack_error;               /* our read of the main thread's stack after it: its error */
    int cut;                         /* it stopped adding memory at its limit (dump_cut) */
    char crumb[512];                 /* the main thread's breadcrumb at the last hung tick, or "" */
    ULONG64 small_size;              /* ONI_TEST_HANG_DUMP=both: the small dump's size, */
    double small_paused;             /* its pause, */
    int small_cut;                   /* and whether it was cut */
} hang;

/* The main thread's breadcrumb as the watcher last looked (crumb_look, 4 times a second). */
static crash_crumb_sample crumb_seen;

static void crumb_look(void)
{
    crash_crumb_take(&crumb_seen, &shared->crumbs, shared->hang.frame, GetTickCount64());
}

/* "the main thread was in Type.Message for at least N ms (phase)" into `to`, or ""; "... when
 * the game crashed (phase)" when `crashed`: the time would count on while the crashed process is
 * held, and read as a stall. */
static void crumb_text(char *to, DWORD most, int crashed)
{
    crumb_look();
    crash_out c = { to, 0, most };
    to[0] = 0;
    crash_put_main_crumb(&c, &shared->crumbs, &crumb_seen, crashed ? CRASH_CRUMB_CRASHED : GetTickCount64());
}

/* The game's window is there, its own, shown, not being debugged, and Windows calls it hung. */
static int window_hung(void)
{
    if (shared->clean || shared->seen == SEEN_UNHANDLED) return 0;
    HWND window = (HWND)(ULONG_PTR)shared->window;
    if (!window || !IsWindow(window) || (!IsWindowVisible(window) && !shared->window_hidden)) return 0;
    DWORD pid = 0;
    GetWindowThreadProcessId(window, &pid);
    if (pid != GetProcessId(game)) return 0;
    BOOL debugged = FALSE;
    if (CheckRemoteDebuggerPresent(game, &debugged) && debugged) return 0;
    return IsHungAppWindow(window) != 0;
}

static void put_two(out_t *o, unsigned v)
{
    char s[3] = { (char)('0' + v / 10 % 10), (char)('0' + v % 10), 0 };
    put(o, s);
}

/* ---- the file a hung main thread is stuck on (#241) -----------------------------------------
 * A thread that waits for a file is in one of ntdll's system calls below, with the file's handle
 * (the call's first argument) in its context's Rcx. Asking that handle for its name
 * (GetFinalPathNameByHandle, NtQueryObject) waits too, for as long as the stuck call: a
 * synchronous file object takes one call at a time. Opening the file again through the handle (an
 * empty name relative to it) makes a new file object, whose name comes at once (measured on
 * Windows 11 with a stuck NtLockFile); a pipe cannot be opened so, but its type comes at once. All
 * of it runs on a thread of its own, waited for 1 s, in case a file system waits anyway. */
#if defined(_M_X64)
#define STUCK_NAME_MS 1000

static struct
{
    volatile LONG busy;              /* a query is under way, perhaps one the watcher gave up on */
    HANDLE file;                     /* the watcher's copy of the handle */
    DWORD type;
    wchar_t path[PATH_MOST];
} stuck;

static DWORD WINAPI stuck_query(void *unused)
{
    (void)unused;
    typedef struct { ULONG length; HANDLE root; void *name; ULONG attributes; void *security, *quality; } object_attributes;
    typedef struct { USHORT length, most; wchar_t *text; } unicode_string;
    typedef struct { void *status; ULONG_PTR information; } io_status;
    typedef LONG (NTAPI *create_fn)(HANDLE *, ACCESS_MASK, object_attributes *, io_status *, LARGE_INTEGER *, ULONG, ULONG, ULONG, ULONG, void *, ULONG);
    stuck.type = GetFileType(stuck.file);
    create_fn create = (create_fn)(void *)GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "NtCreateFile");
    if (stuck.type == FILE_TYPE_DISK && create)
    {
        unicode_string none = { 0, 0, NULL };
        object_attributes same = { sizeof same, stuck.file, &none, 0, NULL, NULL };
        io_status status;
        HANDLE again = NULL;
        if (create(&again, FILE_READ_ATTRIBUTES, &same, &status, NULL, 0, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, 1 /* FILE_OPEN */, 0, NULL, 0) >= 0)
        {
            DWORD n = GetFinalPathNameByHandleW(again, stuck.path, PATH_MOST, 0);
            if (n >= PATH_MOST) stuck.path[0] = 0;
            CloseHandle(again);
        }
    }
    CloseHandle(stuck.file);
    MemoryBarrier();
    InterlockedExchange(&stuck.busy, 0);
    return 0;
}

/* "the main thread was stuck writing 4120 bytes to PATH" into `to`, or "" when it is in none of
 * these calls. The game's main thread is suspended only to read its registers. */
static void stuck_file(char *to, DWORD most)
{
    static const struct { const char *name; int length_at; const char *what, *link; } calls[] =
    {
        { "NtWriteFile", 0x38, "writing", " to " },
        { "NtReadFile", 0x38, "reading", " from " },
        { "NtFlushBuffersFile", 0, "flushing", " " },
        { "NtLockFile", 0, "locking", " " },
    };
    out_t o = { to, 0, most };
    to[0] = 0;
    if (InterlockedCompareExchange(&stuck.busy, 1, 0) != 0) return;
    int asked = 0;
    HANDLE thread = shared->main_thread ? OpenThread(THREAD_GET_CONTEXT | THREAD_SUSPEND_RESUME | THREAD_QUERY_LIMITED_INFORMATION, FALSE, shared->main_thread) : NULL;
    if (thread && GetProcessIdOfThread(thread) != GetProcessId(game)) { CloseHandle(thread); thread = NULL; }
    if (thread)
    {
        CONTEXT context = { 0 };
        context.ContextFlags = CONTEXT_CONTROL | CONTEXT_INTEGER;
        BOOL read = FALSE;
        if (SuspendThread(thread) != (DWORD)-1)
        {
            read = GetThreadContext(thread, &context);
            ResumeThread(thread);
        }
        CloseHandle(thread);
        /* ntdll.dll is at the same address in every process of a boot. */
        for (int i = 0; read && i < _countof(calls); i++)
        {
            ULONG64 at = (ULONG64)(ULONG_PTR)GetProcAddress(GetModuleHandleW(L"ntdll.dll"), calls[i].name);
            if (!at || context.Rip <= at || context.Rip >= at + 0x20) continue;
            put(&o, "the main thread was stuck ");
            put(&o, calls[i].what);
            ULONG length = 0;
            SIZE_T got = 0;
            if (calls[i].length_at && ReadProcessMemory(game, (void *)(ULONG_PTR)(context.Rsp + calls[i].length_at), &length, sizeof length, &got) && got == sizeof length)
            {
                put(&o, " ");
                put_dec(&o, length);
                put(&o, " bytes");
            }
            put(&o, calls[i].link);
            stuck.type = FILE_TYPE_UNKNOWN;
            stuck.path[0] = 0;
            stuck.file = NULL;
            if (!DuplicateHandle(game, (HANDLE)(ULONG_PTR)context.Rcx, GetCurrentProcess(), &stuck.file, 0, FALSE, DUPLICATE_SAME_ACCESS))
            {
                put(&o, "a file whose name could not be asked");
                break;
            }
            /* The game's standard error, which this process reads: pass_on is behind then. */
            typedef BOOL (WINAPI *same_fn)(HANDLE, HANDLE);
            same_fn same = (same_fn)(void *)GetProcAddress(GetModuleHandleW(L"kernelbase.dll"), "CompareObjectHandles");
            HANDLE error = NULL;
            int own = 0;
            if (same && shared->error_pipe && DuplicateHandle(game, (HANDLE)(ULONG_PTR)shared->error_pipe, GetCurrentProcess(), &error, 0, FALSE, DUPLICATE_SAME_ACCESS))
            {
                own = same(stuck.file, error);
                CloseHandle(error);
            }
            if (own)
            {
                CloseHandle(stuck.file);
                put(&o, "its standard error (the crash watcher's pipe)");
                break;
            }
            HANDLE query = CreateThread(NULL, 0, stuck_query, NULL, 0, NULL);
            if (!query) { CloseHandle(stuck.file); put(&o, "a file whose name could not be asked"); break; }
            asked = 1;
            DWORD waited = WaitForSingleObject(query, STUCK_NAME_MS);
            CloseHandle(query);
            if (waited != WAIT_OBJECT_0) put(&o, "a file whose name did not come within 1 s");
            else if (stuck.type == FILE_TYPE_PIPE) put(&o, "a pipe");
            else if (stuck.type == FILE_TYPE_CHAR) put(&o, "a console or device");
            else if (!stuck.path[0]) put(&o, "a file without a name");
            else if (!wcsncmp(stuck.path, L"\\\\?\\UNC\\", 8)) { put(&o, "\\"); put_path(&o, shared, stuck.path + 7); }
            else put_path(&o, shared, wcsncmp(stuck.path, L"\\\\?\\", 4) ? stuck.path : stuck.path + 4);
            break;
        }
    }
    /* The query's thread clears it itself, however late. */
    if (!asked) InterlockedExchange(&stuck.busy, 0);
}
#else
static void stuck_file(char *to, DWORD most) { (void)most; to[0] = 0; }
#endif

/* "(main thread T, after frame F)" */
static void put_hang_where(out_t *o)
{
    put(o, " (main thread ");
    put_dec(o, shared->main_thread);
    if (hang.frame >= 0) { put(o, ", after frame "); put_dec(o, (ULONG64)hang.frame); }
    else put(o, ", before the first frame");
    put(o, hang.in_load ? ") during a colony load" : ")");
}

/* "; the main thread was stuck writing ...", and
 * "; a dump was written N s in: PATH (K KB; the game paused M ms for it)", or why there is none. */
static void put_hang_dump(out_t *o, int with_path)
{
    if (hang.file[0]) { put(o, "; "); put(o, hang.file); }
    if (hang.dump_at)
    {
        put(o, "; a dump was written ");
        put_dec(o, (hang.dump_at - (hang.first - HANG_RULE_MS)) / 1000);
        put(o, " s in");
        if (with_path) { put(o, ": "); put_path(o, shared, hang.path); }
        put(o, " (");
        put_dec(o, (hang.size + 1023) / 1024);
        put(o, " KB; the game paused ");
        put_dec(o, (ULONG64)(hang.paused + 0.5));
        put(o, " ms for it)");
        if (hang.stack_error)
        {
            put(o, "; the game's memory could not be read (the main thread's stack: error ");
            put_dec(o, hang.stack_error);
            put(o, "), so it holds no stacks");
        }
        else if (hang.read_failures)
        {
            put(o, "; reading the game's memory failed ");
            put_dec(o, hang.read_failures);
            put(o, hang.read_failures == 1 ? " time (" : " times (first ");
            put_hex(o, (ULONG)hang.read_status, 8);
            put(o, "), so it holds less of it");
        }
        if (hang.small_size)
        {
            put(o, "; a small dump beside it too: ");
            put_dec(o, (hang.small_size + 1023) / 1024);
            put(o, " KB, the game paused ");
            put_dec(o, (ULONG64)(hang.small_paused + 0.5));
            put(o, hang.small_cut ? " ms, cut" : " ms");
        }
        if (hang.cut && !hang.stack_error)
        {
            put(o, "; it stopped adding the runtime's memory after ");
            put_dec(o, DUMP_HANG_ADD_MS / 1000);
            put(o, " s or ");
            put_dec(o, DUMP_FAILURES_MOST);
            put(o, " failed reads, to keep the pause short");
        }
    }
    else if (hang.no_dump)
    {
        put(o, "; no dump (");
        put(o, hang.no_dump);
        put(o, ")");
    }
}

/* A new episode, its first hung tick at `now`. */
static void hang_begin(ULONGLONG now)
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
    hang.read_failures = 0;
    hang.stack_error = 0;
    hang.cut = 0;
    hang.no_dump = NULL;
    hang.file[0] = 0;
    SYSTEMTIME local;
    FILETIME at;
    GetLocalTime(&local);
    SystemTimeToFileTime(&local, &at);
    ULARGE_INTEGER t = { { at.dwLowDateTime, at.dwHighDateTime } };
    t.QuadPart -= (ULONG64)HANG_RULE_MS * 10000;
    at.dwLowDateTime = t.LowPart;
    at.dwHighDateTime = t.HighPart;
    if (!FileTimeToSystemTime(&at, &hang.started)) hang.started = local;
}

/* Once a second: a new episode's dump (during a colony load, once the load stops moving), or
 * its end (the line for the game to log). */
static void hang_tick(void)
{
    ULONGLONG now = GetTickCount64();
    if (window_hung())
    {
        hang.quiet = 0;
        hang.last = now;
        crumb_text(hang.crumb, sizeof hang.crumb, 0);
        if (!hang.active) hang_begin(now);
        if (hang.decided) return;
        int loading = shared->crumbs.load != 0;
        if (loading) hang.in_load = 1;
        if (crash_load_waits(&shared->crumbs, &crumb_seen, now - (hang.first - HANG_RULE_MS), now)) return;
        hang.decided = 1;
        stuck_file(hang.file, sizeof hang.file);   /* before the dump: the call may end meanwhile */
        ULONGLONG still = now >= crumb_seen.moved_ms ? now - crumb_seen.moved_ms : 0;
        if (!shared->installed || !shared->dumps) hang.no_dump = "--crash-dumps off";
        else if (hang.dumps >= HANG_DUMPS_WRITTEN) hang.no_dump = "one already this session";
        else if (dumped) hang.no_dump = "the crash's dump came first";
        else
        {
            /* A triage dump even with --crash-dumps full: a full one is GBs in a colony, the
             * game suspended all the while. */
            hang.dumps++;
            wchar_t comment[800], crumb[512];
            if (!MultiByteToWideChar(CP_UTF8, 0, hang.crumb, -1, crumb, _countof(crumb))) crumb[0] = 0;
            if (loading)
                swprintf_s(comment, _countof(comment),
                           L"hang: the window has not answered Windows for %u s, during a colony load that made no progress for %u s; main thread %lu; %ls %ld%ls%ls",
                           (unsigned)((now - (hang.first - HANG_RULE_MS)) / 1000), (unsigned)(still / 1000), shared->main_thread,
                           hang.frame >= 0 ? L"after frame" : L"frame", hang.frame, crumb[0] ? L"; " : L"", crumb);
            else
                swprintf_s(comment, _countof(comment), L"hang: the window has not answered Windows for %u s; main thread %lu; %ls %ld%ls%ls",
                           (unsigned)((now - (hang.first - HANG_RULE_MS)) / 1000), shared->main_thread, hang.frame >= 0 ? L"after frame" : L"frame",
                           hang.frame, crumb[0] ? L"; " : L"", crumb);
            EnterCriticalSection(&dump_lock);
            int kind = DUMP_TRIAGE;
#ifndef MOONO_NO_TEST_HOOKS
            /* ONI_TEST_HANG_DUMP (test builds): "small", the small dump in place of the triage
             * dump (as before); "both", a small one after it too (hangsmall-...), to compare. */
            wchar_t which[16];
            if (!GetEnvironmentVariableW(L"ONI_TEST_HANG_DUMP", which, 16)) which[0] = 0;
            if (!wcscmp(which, L"small")) kind = DUMP_SMALL;
#endif
            if (!dumped) dump_file(L"hang", 0, 0, kind, comment, DUMP_HANG_ADD_MS, hang.path, &hang.size, &hang.paused);
            hang.read_failures = dump_read_failures;
            hang.read_status = dump_read_status;
            hang.stack_error = dump_stack_error;
            hang.cut = dump_cut;
#ifndef MOONO_NO_TEST_HOOKS
            hang.small_size = 0;
            hang.small_paused = 0;
            if (!dumped && !wcscmp(which, L"both"))
            {
                static wchar_t small[PATH_MOST];
                dump_file(L"hangsmall", 0, 0, DUMP_SMALL, comment, DUMP_HANG_ADD_MS, small, &hang.small_size, &hang.small_paused);
                hang.small_cut = dump_cut;
            }
#endif
            LeaveCriticalSection(&dump_lock);
            if (hang.path[0])
            {
                hang.dump_at = GetTickCount64();
                if (session_hang_count < CRASH_HANG_DUMPS_MOST) wcscpy_s(session_hangs[session_hang_count++], PATH_MOST, hang.path);
            }
            else hang.no_dump = "it could not be written";
        }
        InterlockedExchange(&shared->hang.state, HANG_HUNG);
    }
    else if (hang.active && ++hang.quiet >= 2)
    {
        hang.active = 0;
        hang.ended = now;
        if (!hang.decided) hang.no_dump = "the load went on";
        out_t o = { shared->hang.line, 0, sizeof shared->hang.line };
        put(&o, "hang: the window did not answer Windows for ");
        put_dec(&o, (hang.last + 500 - hang.first + HANG_RULE_MS) / 1000);
        put(&o, " s (from ");
        put_two(&o, hang.started.wHour); put(&o, ":"); put_two(&o, hang.started.wMinute); put(&o, ":"); put_two(&o, hang.started.wSecond);
        if (hang.frame >= 0) { put(&o, ", after frame "); put_dec(&o, (ULONG64)hang.frame); }
        else put(&o, ", before the first frame");
        put(&o, hang.in_load ? ") during a colony load" : ")");
        if (hang.crumb[0]) { put(&o, "; "); put(&o, hang.crumb); }
        put_hang_dump(&o, 1);
        InterlockedExchange(&shared->hang.state, HANG_RECOVERED);
        InterlockedIncrement(&shared->hang.episodes);
    }
}

/* The end came during a hang episode or just after one: its lines (before the end's), and its
 * dump as the crash's when the crash has none. 1 when there was such an episode with a dump. */
static int hang_record(out_t *o, ULONGLONG end)
{
    if (!hang.active && (!hang.ended || end - hang.ended > HANG_LATE_MS)) return 0;
    ULONGLONG from = hang.first - HANG_RULE_MS;
    put(o, "[engine] native crash: the window ");
    if (hang.active)
    {
        put(o, "stopped answering Windows ");
        put_dec(o, (end - from) / 1000);
        put(o, " s before the end");
    }
    else
    {
        put(o, "did not answer Windows for ");
        put_dec(o, (hang.last + 500 - hang.first + HANG_RULE_MS) / 1000);
        put(o, " s, until ");
        put_dec(o, (end - hang.ended) / 1000);
        put(o, " s before the end");
    }
    put_hang_where(o);
    if (hang.active && !hang.decided) put(o, "; no dump yet (the load was still going)");
    else put_hang_dump(o, 0);
    put(o, "\r\n");
    if (hang.crumb[0])
    {
        put(o, "[engine] native crash: hang: ");
        put(o, hang.crumb);
        put(o, "\r\n");
    }
    if (!hang.dump_at) return 0;
    if (!dump_path[0])
    {
        wcscpy_s(dump_path, PATH_MOST, hang.path);
        dump_size = hang.size;
    }
    else
    {
        put(o, "[engine] native crash: hang dump: ");
        put_path(o, shared, hang.path);
        put(o, " (");
        put_dec(o, (hang.size + 1023) / 1024);
        put(o, " KB)\r\n");
    }
    return 1;
}

/* The breadcrumbs at the end: "[engine] native crash: breadcrumbs: the main thread was in ...;
 * the device thread's last operation started: ..."; the main thread's part left to the hang's
 * own line when `in_hang`. Nothing when neither was recorded. */
static void crumb_record(out_t *o, int in_hang, int crashed)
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
    put(o, "[engine] native crash: breadcrumbs: ");
    put(o, line);
    put(o, "\r\n");
}

/* This session's hang dump `i` (session_hangs): its size now, 0 when it is gone. */
static ULONG64 session_hang_size(int i)
{
    WIN32_FILE_ATTRIBUTE_DATA data;
    if (!GetFileAttributesExW(session_hangs[i], GetFileExInfoStandard, &data) || (data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)) return 0;
    return ((ULONG64)data.nFileSizeHigh << 32) | data.nFileSizeLow;
}

/* The system's memory as the game ended, for the record's "system commit" line (#21 in the crash
 * reports: commit climbing to the limit while the game's own stayed flat). GetPerformanceInfo,
 * ~25 µs; when it fails (it may allocate, and the system can be at its commit limit),
 * NtQuerySystemInformation's SystemPerformanceInformation into the stack, without the handles.
 * Nothing here allocates or starts a process. */
static void system_memory(crash_system_memory *m)
{
    m->committed = m->commit_limit = m->paged_pool = m->nonpaged_pool = m->handles = CRASH_UNKNOWN;
    PERFORMANCE_INFORMATION info = { sizeof info };
    if (K32GetPerformanceInfo(&info, sizeof info))
    {
        ULONG64 page = info.PageSize;
        m->committed = info.CommitTotal * page;
        m->commit_limit = info.CommitLimit * page;
        m->paged_pool = info.KernelPaged * page;
        m->nonpaged_pool = info.KernelNonpaged * page;
        m->handles = info.HandleCount;
        return;
    }
    /* SYSTEM_PERFORMANCE_INFORMATION: 32 bytes of times and transfer counts, then 32-bit counts:
     * CommittedPages at 48, CommitLimit at 52, PagedPoolPages at 112, NonPagedPoolPages at 116. */
    typedef LONG (NTAPI *query_fn)(int, void *, ULONG, ULONG *);
    query_fn query = (query_fn)(void *)GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "NtQuerySystemInformation");
    __declspec(align(8)) BYTE buffer[1024];
    ULONG length = 0;
    SYSTEM_INFO system;
    GetSystemInfo(&system);
    if (!query || query(2, buffer, sizeof buffer, &length) != 0 || length < 120) return;
    ULONG64 page = system.dwPageSize;
    m->committed = *(ULONG *)(buffer + 48) * page;
    m->commit_limit = *(ULONG *)(buffer + 52) * page;
    m->paged_pool = *(ULONG *)(buffer + 112) * page;
    m->nonpaged_pool = *(ULONG *)(buffer + 116) * page;
}

/* The crash window: -1 none (ONI_MOONO_CRASH_DIALOG=off, --crash-dialog off, a run with
 * --run-home, a test run's ONI_HOST_NO_DIALOG=1, an end by Ctrl+C, by Windows or from outside
 * with -1, or `outside`, an end with a small code nothing explains and no ExitProcess made
 * (taskkill /F: oni-moono-crashes#14), unless either came during a hang with a dump:
 * `hang_dumped`, something to report), 1 shown and activated, 0 shown without taking the focus
 * (ONI_MOONO_CRASH_DIALOG=inactive, for test runs). ONI_MOONO_CRASH_DIALOG wins over
 * ONI_HOST_NO_DIALOG and the option. */
static int dialog_wanted(DWORD code, int hang_dumped, int outside)
{
    if (code == 0xC000013A || code == 0x40010004 || ((code == 0xFFFFFFFF || outside) && !hang_dumped)) return -1;
    wchar_t value[16];
    if (GetEnvironmentVariableW(L"ONI_MOONO_CRASH_DIALOG", value, 16))
    {
        if (wcscmp(value, L"off") == 0) return -1;
        if (wcscmp(value, L"inactive") == 0) return 0;
        if (wcscmp(value, L"on") == 0) return 1;
    }
    if (GetEnvironmentVariableW(L"ONI_HOST_NO_DIALOG", value, 16) && wcscmp(value, L"1") == 0) return -1;
    return shared->dialog_off ? -1 : 1;
}

/* ---- Windows Error Reporting's record of a crash nothing in the game saw -------------------- */

/* A fast fail (0xC0000409) skips every handler of the game's, and the process is gone once the
 * watcher wakes, too late for a dump; but Windows Error Reporting has seen it: its "Application
 * Error" event 1000 in the Application log, written before the process ends, names the module
 * and offset (as Event Viewer shows it). Read with wevtapi.dll, loaded here only. The fast fail's
 * code (FAST_FAIL_*) is read from the module's file, mapped as an image, when the instruction at
 * the offset is __fastfail's int 0x29 after mov ecx, CODE. */
typedef EVT_HANDLE (WINAPI *evt_query_fn)(EVT_HANDLE, LPCWSTR, LPCWSTR, DWORD);
typedef BOOL (WINAPI *evt_next_fn)(EVT_HANDLE, DWORD, EVT_HANDLE *, DWORD, DWORD, PDWORD);
typedef EVT_HANDLE (WINAPI *evt_create_render_context_fn)(DWORD, LPCWSTR *, DWORD);
typedef BOOL (WINAPI *evt_render_fn)(EVT_HANDLE, EVT_HANDLE, DWORD, DWORD, PVOID, PDWORD, PDWORD);
typedef BOOL (WINAPI *evt_close_fn)(EVT_HANDLE);

typedef struct
{
    HMODULE module;
    evt_query_fn query;
    evt_next_fn next;
    evt_create_render_context_fn context_of;
    evt_render_fn render;
    evt_close_fn close;
} evt_t;

/* wevtapi.dll from the system folder, and its functions; 0 when any is missing (none loaded). */
static int evt_load(evt_t *evt)
{
    wchar_t system[MAX_PATH], dll[MAX_PATH];
    if (!GetSystemDirectoryW(system, MAX_PATH)) return 0;
    swprintf_s(dll, MAX_PATH, L"%ls\\wevtapi.dll", system);
    evt->module = LoadLibraryW(dll);
    if (!evt->module) return 0;
    evt->query = (evt_query_fn)GetProcAddress(evt->module, "EvtQuery");
    evt->next = (evt_next_fn)GetProcAddress(evt->module, "EvtNext");
    evt->context_of = (evt_create_render_context_fn)GetProcAddress(evt->module, "EvtCreateRenderContext");
    evt->render = (evt_render_fn)GetProcAddress(evt->module, "EvtRender");
    evt->close = (evt_close_fn)GetProcAddress(evt->module, "EvtClose");
    if (evt->query && evt->next && evt->context_of && evt->render && evt->close) return 1;
    FreeLibrary(evt->module);
    return 0;
}

static wchar_t wer_module[64], wer_version[32], wer_path[PATH_MOST];
static ULONG64 wer_offset;
static LONG wer_fast_fail = -1;

static const char *fast_fail_name(DWORD code)
{
    switch (code)
    {
    case 2: return "a /GS stack cookie check";
    case 3: return "a corrupt list entry";
    case 5: return "an invalid parameter to the C runtime";
    case 7: return "abort() or a fatal app exit";
    case 8: return "a range check";
    case 10: return "a Control Flow Guard check";
    case 14: return "an invalid reference count";
    default: return NULL;
    }
}

static const wchar_t *evt_string(const EVT_VARIANT *v)
{
    return v->Type == EvtVarTypeString && v->StringVal ? v->StringVal : L"";
}

/* A number as the event has it: ProcessId and ProcessCreationTime typed (hex), the exception's
 * code and the offset as hex strings. */
static ULONG64 evt_number(const EVT_VARIANT *v)
{
    switch (v->Type)
    {
    case EvtVarTypeUInt32: case EvtVarTypeHexInt32: return v->UInt32Val;
    case EvtVarTypeUInt64: case EvtVarTypeHexInt64: return v->UInt64Val;
    case EvtVarTypeString: return v->StringVal ? _wcstoui64(v->StringVal, NULL, 16) : 0;
    default: return 0;
    }
}

/* The code of the __fastfail at `offset` in the module at `path`, or -1. */
static LONG fast_fail_code(const wchar_t *path, ULONG64 offset)
{
    /* The module's path is as the game's process had it: only a plain path on a local drive
     * (no share, which would reach the network, nor a device or \\?\ path). */
    if (!((path[0] >= L'A' && path[0] <= L'Z') || (path[0] >= L'a' && path[0] <= L'z')) || path[1] != L':' || path[2] != L'\\') return -1;
    wchar_t drive[4];
    drive[0] = path[0]; drive[1] = L':'; drive[2] = L'\\'; drive[3] = 0;
    if (GetDriveTypeW(drive) != DRIVE_FIXED) return -1;
    HMODULE image = LoadLibraryExW(path, NULL, LOAD_LIBRARY_AS_IMAGE_RESOURCE);
    if (!image) return -1;
    LONG code = -1;
    const BYTE *base = (const BYTE *)((ULONG_PTR)image & ~(ULONG_PTR)3);
    __try
    {
        const IMAGE_DOS_HEADER *dos = (const IMAGE_DOS_HEADER *)base;
        const IMAGE_NT_HEADERS64 *nt = (const IMAGE_NT_HEADERS64 *)(base + dos->e_lfanew);
        if (dos->e_magic == IMAGE_DOS_SIGNATURE && nt->Signature == IMAGE_NT_SIGNATURE
            && nt->OptionalHeader.Magic == IMAGE_NT_OPTIONAL_HDR64_MAGIC
            && offset >= 5 && offset + 2 <= nt->OptionalHeader.SizeOfImage)
        {
            const BYTE *at = base + offset;
            if (at[0] == 0xCD && at[1] == 0x29 && at[-5] == 0xB9) code = (LONG)*(const DWORD UNALIGNED *)(at - 4);
        }
    }
    __except (EXCEPTION_EXECUTE_HANDLER) { code = -1; }
    FreeLibrary(image);
    return code;
}

/* Finds the game's event 1000 (its process id, creation time and exit code), waiting up to 4 s
 * for it; 1 when found (wer_*). */
static int wer_record(DWORD code)
{
    FILETIME created, ended, kernel, user;
    if (!GetProcessTimes(game, &created, &ended, &kernel, &user)) return 0;
    ULONG64 created_at = ((ULONG64)created.dwHighDateTime << 32) | created.dwLowDateTime;
    DWORD pid = GetProcessId(game);
    evt_t evt;
    if (!evt_load(&evt)) return 0;
    int found = 0;
    enum { PID, CREATED, CODE, MODULE, VERSION, OFFSET, PATH, VALUES };
    LPCWSTR paths[VALUES] = {
        L"Event/EventData/Data[@Name='ProcessId']", L"Event/EventData/Data[@Name='ProcessCreationTime']",
        L"Event/EventData/Data[@Name='ExceptionCode']", L"Event/EventData/Data[@Name='ModuleName']",
        L"Event/EventData/Data[@Name='ModuleVersion']", L"Event/EventData/Data[@Name='FaultingOffset']",
        L"Event/EventData/Data[@Name='ModulePath']",
    };
    EVT_HANDLE context = evt.context_of(VALUES, paths, EvtRenderContextValues);
    /* Windows 10's event leaves its values unnamed (<Data>...</Data>, the message's %1 to %15 in
     * order: ExceptionCode the 7th, ProcessId the 9th), so the names above find nothing there
     * (EvtVarTypeNull, #139); Windows 11 names the same values in the same order. The user
     * context gives them by position. ONI_TEST_WER_POSITIONAL skips the names, as Windows 10's
     * event would (scripts/check-native-crash.sh). */
    static const DWORD positions[VALUES] = { 8, 9, 6, 3, 4, 7, 11 };
    EVT_HANDLE ordered = evt.context_of(0, NULL, EvtRenderContextUser);
#ifndef MOONO_NO_TEST_HOOKS
    int named = GetEnvironmentVariableW(L"ONI_TEST_WER_POSITIONAL", NULL, 0) == 0;
#else
    int named = 1;
#endif
    static BYTE buffer[16384];
    for (int attempt = 0; context && !found && attempt < 16; attempt++)
    {
        if (attempt) Sleep(250);
        EVT_HANDLE results = evt.query(NULL, L"Application",
            L"*[System[Provider[@Name='Application Error'] and EventID=1000 and TimeCreated[timediff(@SystemTime) <= 600000]]]",
            EvtQueryChannelPath | EvtQueryReverseDirection);
        if (!results) break;
        EVT_HANDLE events[16];
        DWORD count = 0;
        while (!found && evt.next(results, 16, events, 0, 0, &count))
        {
            for (DWORD i = 0; i < count; i++)
            {
                DWORD used = 0, values = 0;
                const EVT_VARIANT *v[VALUES] = { 0 };
                if (!found && named && evt.render(context, events[i], EvtRenderEventValues, sizeof buffer, buffer, &used, &values) && values == VALUES
                         && ((const EVT_VARIANT *)buffer)[PID].Type != EvtVarTypeNull)
                    for (int k = 0; k < VALUES; k++) v[k] = (const EVT_VARIANT *)buffer + k;
                else if (!found && ordered && evt.render(ordered, events[i], EvtRenderEventValues, sizeof buffer, buffer, &used, &values) && values > positions[PATH])
                    for (int k = 0; k < VALUES; k++) v[k] = (const EVT_VARIANT *)buffer + positions[k];
                if (v[PID])
                {
                    ULONG64 at = evt_number(v[CREATED]);
                    if (evt_number(v[PID]) == pid && (at == created_at || at == 0)
                        && evt_number(v[CODE]) == code && evt_string(v[MODULE])[0])
                    {
                        wcsncpy_s(wer_module, _countof(wer_module), evt_string(v[MODULE]), _TRUNCATE);
                        wcsncpy_s(wer_version, _countof(wer_version), evt_string(v[VERSION]), _TRUNCATE);
                        wcsncpy_s(wer_path, _countof(wer_path), evt_string(v[PATH]), _TRUNCATE);
                        wer_offset = evt_number(v[OFFSET]);
                        found = 1;
                    }
                }
                evt.close(events[i]);
            }
        }
        evt.close(results);
    }
    if (context) evt.close(context);
    if (ordered) evt.close(ordered);
    FreeLibrary(evt.module);
    /* The fast fail's code: the exception's first parameter when the helper copied it in, else
     * from the instruction. */
    if (found && code == STATUS_STACK_BUFFER_OVERRUN_CODE && shared->wer.state == CRASH_WER_ASKED && shared->wer.code == code
        && shared->record.NumberParameters >= 1 && shared->record.ExceptionInformation[0] < 0x10000)
        wer_fast_fail = (LONG)shared->record.ExceptionInformation[0];
    else if (found && code == STATUS_STACK_BUFFER_OVERRUN_CODE && wer_path[0]) wer_fast_fail = fast_fail_code(wer_path, wer_offset);
    return found;
}

/* ---- NVIDIA's OpenGL driver's own record ------------------------------------------------------ */

/* NVIDIA's OpenGL driver ends a process it cannot go on with (a TDR, more GPU memory asked for
 * than there is, a kernel exception, a lost display driver) with abort(): a fast fail 7 in
 * nvoglv64.dll, which says nothing of why (#77). Before that it writes the reason, with its
 * "Error code: N", to the Application log as an "NVIDIA OpenGL Driver" event, as it does its
 * warnings (out of GPU memory, residency limits overflowed); the text ends with the process id,
 * "(pid=N ...)". Read from the 512.72 driver (nvoglv64.dll's table of reasons and its
 * ReportEventA call) and from its events on this machine. */
#define GL_DRIVER_EVENTS_MOST 4
#define GL_DRIVER_TEXT_MOST 400

/* The event's text as one line, up to its "(pid=" (0 when it names no pid or another one). */
static int gl_driver_text(const wchar_t *text, DWORD pid, wchar_t *out, size_t most)
{
    const wchar_t *at = wcsstr(text, L"(pid=");
    if (!at || wcstoul(at + 5, NULL, 10) != pid) return 0;
    size_t n = 0;
    for (const wchar_t *c = text; c < at && n + 1 < most; c++)
    {
        wchar_t ch = *c == L'\r' || *c == L'\n' || *c == L'\t' ? L' ' : *c;
        if (ch == L' ' && (n == 0 || out[n - 1] == L' ')) continue;
        out[n++] = ch;
    }
    while (n && out[n - 1] == L' ') n--;
    out[n] = 0;
    return n > 0;
}

/* The driver's last events for the game (process `pid`, which ended at `ended`) from the last
 * `age_ms`, oldest first, a line each: "NVIDIA's OpenGL driver, S s before the end: TEXT". */
static void gl_driver_events(out_t *o, DWORD pid, ULONG64 ended, DWORD age_ms)
{
    evt_t evt;
    if (!evt_load(&evt)) return;
    enum { TEXT, TIME, VALUES };
    LPCWSTR paths[VALUES] = { L"Event/EventData/Data", L"Event/System/TimeCreated/@SystemTime" };
    EVT_HANDLE context = evt.context_of(VALUES, paths, EvtRenderContextValues);
    wchar_t query[200];
    swprintf_s(query, _countof(query),
        L"*[System[Provider[@Name='NVIDIA OpenGL Driver'] and TimeCreated[timediff(@SystemTime) <= %lu]]]", age_ms);
    EVT_HANDLE results = context ? evt.query(NULL, L"Application", query, EvtQueryChannelPath | EvtQueryReverseDirection) : NULL;
    static wchar_t texts[GL_DRIVER_EVENTS_MOST][GL_DRIVER_TEXT_MOST];
    static ULONG64 times[GL_DRIVER_EVENTS_MOST];
    static BYTE buffer[16384];
    int count = 0;
    if (results)
    {
        EVT_HANDLE events[16];
        DWORD got = 0;
        while (count < GL_DRIVER_EVENTS_MOST && evt.next(results, 16, events, 0, 0, &got))
        {
            for (DWORD i = 0; i < got; i++)
            {
                DWORD used = 0, values = 0;
                if (count < GL_DRIVER_EVENTS_MOST
                    && evt.render(context, events[i], EvtRenderEventValues, sizeof buffer, buffer, &used, &values) && values == VALUES)
                {
                    const EVT_VARIANT *v = (const EVT_VARIANT *)buffer;
                    /* A classic event's Data comes as an array of its strings (one here). */
                    const wchar_t *text = v[TEXT].Type == (EvtVarTypeString | EVT_VARIANT_TYPE_ARRAY) && v[TEXT].Count && v[TEXT].StringArr[0]
                        ? v[TEXT].StringArr[0] : evt_string(&v[TEXT]);
                    if (gl_driver_text(text, pid, texts[count], GL_DRIVER_TEXT_MOST))
                        times[count++] = v[TIME].Type == EvtVarTypeFileTime ? v[TIME].FileTimeVal : 0;
                }
                evt.close(events[i]);
            }
        }
        evt.close(results);
    }
    if (context) evt.close(context);
    FreeLibrary(evt.module);
    while (count--)
    {
        put(o, "[engine] native crash: NVIDIA's OpenGL driver");
        if (times[count] && ended >= times[count])
        {
            put(o, ", ");
            put_dec(o, (ended - times[count]) / 10000000);
            put(o, " s before the end");
        }
        put(o, ": ");
        put_wide(o, texts[count]);
        put(o, "\r\n");
    }
}

/* ---- what the watcher takes from the record ------------------------------------------------- */

/* The record's strings as the watcher uses them, read once at the game's end: each cut to its
 * field (the game may leave out the terminating NUL) and without control characters. */
static wchar_t taken_version[64], taken_build[32], taken_language[16], taken_gpu[128], taken_hardware[128], taken_module[64], taken_failure[1024];
/* The record's fault lines as the log gets them (take_text). */
static char taken_text[TEXT_MOST + TEXT_MOST / 2];

static void take_field(wchar_t *to, const wchar_t *from, size_t most)
{
    size_t i = 0;
    for (; i + 1 < most; i++)
    {
        wchar_t c = from[i];
        if (!c) break;
        to[i] = c < 0x20 || (c >= 0x7F && c <= 0x9F) || c == 0x2028 || c == 0x2029 ? L' ' : c;
    }
    to[i] = 0;
}

/* The fault lines: at most TEXT_MOST bytes whatever text_length says, up to the first NUL; each
 * line one of the watcher's own kind ("[engine] native crash"), with no control character in it
 * (crash_put_line), so the game's text can't start a line of another kind in the log. */
static void take_text(void)
{
    static const char mark[] = "[engine] native crash";
    static char raw[TEXT_MOST];
    memcpy(raw, shared->text, TEXT_MOST);
    size_t n = strnlen(raw, TEXT_MOST);
    DWORD said = shared->text_length;
    if (said && said < n) n = said;
    crash_out o = { taken_text, 0, (uint32_t)sizeof taken_text };
    taken_text[0] = 0;
    for (size_t at = 0; at < n;)
    {
        const char *end = memchr(raw + at, '\n', n - at);
        size_t length = end ? (size_t)(end - (raw + at)) : n - at;
        size_t used = length;
        while (used && raw[at + used - 1] == '\r') used--;
        if (used)
        {
            if (used < sizeof mark - 1 || memcmp(raw + at, mark, sizeof mark - 1)) crash_put(&o, "[engine] native crash: ");
            crash_put_line(&o, raw + at, used);
            crash_put(&o, "\r\n");
        }
        at += length + 1;
    }
}

static void take_strings(void)
{
    take_field(taken_version, shared->version, _countof(taken_version));
    take_field(taken_build, shared->game_build, _countof(taken_build));
    take_field(taken_language, shared->language, _countof(taken_language));
    take_field(taken_gpu, shared->gpu, _countof(taken_gpu));
    take_field(taken_hardware, shared->hardware, _countof(taken_hardware));
    take_field(taken_module, shared->fault_module, _countof(taken_module));
    take_field(taken_failure, shared->failure_text, _countof(taken_failure));
    take_text();
}

/* Whether `path` is plain: a full path on a drive letter, without `..`, a stream, a device or
 * \\?\ prefix, or a short (8.3) name. */
static int plain_path(const wchar_t *path)
{
    if (!((path[0] >= L'A' && path[0] <= L'Z') || (path[0] >= L'a' && path[0] <= L'z')) || path[1] != L':' || path[2] != L'\\') return 0;
    for (const wchar_t *c = path + 2; *c; c++)
    {
        if (*c == L':' || *c == L'~' || *c == L'/' || *c < 0x20) return 0;
        if (*c == L'.' && c[-1] == L'\\' && c[1] == L'.' && (c[2] == L'\\' || c[2] == 0)) return 0;
    }
    return 1;
}

/* The final path of `path` (opened without following a reparse point at it) into `out`, without
 * its \\?\ prefix; 0 when it can't be opened, is a reparse point, or `directory` doesn't match. */
static int final_path(const wchar_t *path, int directory, wchar_t *out, DWORD most)
{
    HANDLE h = CreateFileW(path, FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, NULL, OPEN_EXISTING,
                           FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, NULL);
    if (h == INVALID_HANDLE_VALUE) return 0;
    FILE_ATTRIBUTE_TAG_INFO tag;
    DWORD n = 0;
    if (GetFileInformationByHandleEx(h, FileAttributeTagInfo, &tag, sizeof tag)
        && !(tag.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) && ((tag.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) == (directory != 0))
        n = GetFinalPathNameByHandleW(h, out, most, FILE_NAME_NORMALIZED | VOLUME_NAME_DOS);
    CloseHandle(h);
    if (!n || n >= most) return 0;
    if (wcsncmp(out, L"\\\\?\\UNC\\", 8) == 0) return 0;
    if (wcsncmp(out, L"\\\\?\\", 4) == 0) memmove(out, out + 4, (n - 4 + 1) * sizeof(wchar_t));
    return 1;
}

/* The save the crash zip may take, into `out` (empty: none). In the sandbox the record's path is
 * the game's to write: only a plain path to a .sav file under the launcher's save folder, where
 * it really is (its final path), is taken. */
static void take_save(wchar_t *out, size_t most)
{
    static wchar_t asked[PATH_MOST], file[PATH_MOST], folder[PATH_MOST];
    take_field(asked, shared->save_path, PATH_MOST);
    out[0] = 0;
    if (!asked[0]) return;
    if (!trusted) { wcscpy_s(out, most, asked); return; }
    size_t n = wcslen(asked);
    if (!plain_path(asked) || n < 5 || _wcsicmp(asked + n - 4, L".sav") != 0 || !trusted->save_folder[0]) return;
    if (!final_path(asked, 0, file, PATH_MOST) || !final_path(trusted->save_folder, 1, folder, PATH_MOST)) return;
    size_t f = wcslen(folder);
    while (f && folder[f - 1] == L'\\') folder[--f] = 0;
    if (_wcsnicmp(file, folder, f) != 0 || file[f] != L'\\') return;
    wcscpy_s(out, most, file);
}

/* The error line from the record: the fault and its module, the managed exception's type, method
 * and message, else the exit code with its name (an exit code alone: the window says so). */
static void error_line(DWORD code, int used_fault, wchar_t *out, size_t most)
{
    char text[1600];
    out_t o = { text, 0, sizeof text };
    char name[96] = "";
    const char *full = exception_name(code);
    if (full)
    {
        strncpy_s(name, sizeof name, full, _TRUNCATE);
        char *colon = strchr(name, ':');
        if (colon) *colon = 0;
    }
    if (used_fault && is_fault(shared->seen_code))
    {
        const char *fault = exception_name(shared->seen_code);
        char fault_name[96] = "";
        if (fault) { strncpy_s(fault_name, sizeof fault_name, fault, _TRUNCATE); char *c = strchr(fault_name, ':'); if (c) *c = 0; }
        put_hex(&o, shared->seen_code, 8);
        if (fault_name[0]) { put(&o, " ("); put(&o, fault_name); put(&o, ")"); }
        if (taken_module[0]) { put(&o, " in "); put_wide(&o, taken_module); }
    }
    else if (wer_module[0])
    {
        put_hex(&o, code, 8);
        if (name[0]) { put(&o, " ("); put(&o, name); put(&o, ")"); }
        put(&o, " in ");
        put_wide(&o, wer_module);
    }
    else if (runtime.managed_line[0])
    {
        crash_out managed = { o.at, o.length, o.most };
        crash_managed_error(&runtime, &managed);
        o.length = managed.length;
    }
    else if (code < 0x10000)
    {
        out[0] = 0;
        return;
    }
    else
    {
        put_hex(&o, code, 8);
        if (name[0]) { put(&o, " ("); put(&o, name); put(&o, ")"); }
    }
    if (!MultiByteToWideChar(CP_UTF8, 0, text, -1, out, (int)most)) out[0] = 0;
}

/* `failure`: the game's own report of one (moono_crash_failure), not a crash; else 0. */
static void show_dialog(DWORD code, int used_fault, int failure, const RECT *monitor, int activate)
{
    static crash_report_t r;
    r.language = crash_language(taken_language);
    r.failure = failure;
    if (failure) wcscpy_s(r.error, _countof(r.error), taken_failure);
    else error_line(code, used_fault, r.error, _countof(r.error));
    r.exit_code = code;
    wcscpy_s(r.version, _countof(r.version), taken_version);
    wcscpy_s(r.game_build, _countof(r.game_build), taken_build);
    wcscpy_s(r.gpu, _countof(r.gpu), taken_gpu);
    wcscpy_s(r.hardware, _countof(r.hardware), taken_hardware);
    r.mods = shared->mods;
    FILETIME created, ended, kernel, user;
    r.play_seconds = ~0ull;
    if (GetProcessTimes(game, &created, &ended, &kernel, &user))
    {
        ULONG64 from = ((ULONG64)created.dwHighDateTime << 32) | created.dwLowDateTime, to = ((ULONG64)ended.dwHighDateTime << 32) | ended.dwLowDateTime;
        if (to > from) r.play_seconds = (to - from) / 10000000;
    }
    wcsncpy_s(r.log_path, _countof(r.log_path), log_path_of(), _TRUNCATE);
    wcscpy_s(r.dump_path, _countof(r.dump_path), dump_path);
    r.dump_size = dump_path[0] ? dump_size : 0;
    r.hang_dump_count = session_hang_count;
    for (int i = 0; i < session_hang_count; i++)
    {
        wcscpy_s(r.hang_dumps[i], _countof(r.hang_dumps[i]), session_hangs[i]);
        r.hang_dump_sizes[i] = session_hang_size(i);
    }
    take_save(r.save_path, _countof(r.save_path));
    GetLocalTime(&r.crashed);
    r.monitor = *monitor;
    r.activate = activate;
    crash_dialog_show(&r);
}

/* In the sandbox: this process follows no junction or other redirection a process that isn't
 * an administrator made (Windows' redirection trust, ProcessRedirectionTrustPolicy, where
 * Windows has it), so a folder of the game's swapped for a junction can't send the watcher's
 * writes, deletes or reads elsewhere. */
static void watcher_protect(void)
{
    typedef BOOL (WINAPI *set_policy_fn)(int, PVOID, SIZE_T);
    set_policy_fn set = (set_policy_fn)GetProcAddress(GetModuleHandleW(L"kernel32.dll"), "SetProcessMitigationPolicy");
    DWORD enforce = 1;   /* PROCESS_MITIGATION_REDIRECTION_TRUST_POLICY.EnforceRedirectionTrust */
    if (set) set(16 /* ProcessRedirectionTrustPolicy */, &enforce, sizeof enforce);
}

static ULONG64 parse_handle(const wchar_t *text)
{
    return _wcstoui64(text, NULL, 16);
}

int crash_watch(int argc, wchar_t **argv)
{
    if (argc < 8) return 2;
    HANDLE map = (HANDLE)(ULONG_PTR)parse_handle(argv[2]);
    game = (HANDLE)(ULONG_PTR)parse_handle(argv[3]);
    HANDLE wanted = (HANDLE)(ULONG_PTR)parse_handle(argv[4]), written = (HANDLE)(ULONG_PTR)parse_handle(argv[5]);
    HANDLE pipe = (HANDLE)(ULONG_PTR)parse_handle(argv[6]);
    stderr_copy = (HANDLE)(ULONG_PTR)parse_handle(argv[7]);
    shared = (shared_t *)MapViewOfFile(map, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, sizeof(shared_t));
    if (!shared) return 1;
    /* The sandbox's: the launcher's own values (moono_crash_child_trust), a copy kept. */
    if (argc >= 9 && parse_handle(argv[8]))
    {
        HANDLE given = (HANDLE)(ULONG_PTR)parse_handle(argv[8]);
        const trusted_t *view = (const trusted_t *)MapViewOfFile(given, FILE_MAP_READ, 0, 0, sizeof(trusted_t));
        if (!view) return 1;
        trusted_copy = *view;
        UnmapViewOfFile(view);
        CloseHandle(given);
        trusted_copy.log_path[PATH_MOST - 1] = trusted_copy.save_folder[PATH_MOST - 1] = 0;
        for (int i = 0; i < PREFIX_MOST; i++) trusted_copy.prefix[i][PATH_MOST / 2 - 1] = trusted_copy.replacement[i][31] = 0;
        trusted = &trusted_copy;
        watcher_protect();
    }
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX);
    InitializeCriticalSection(&dump_lock);
    HANDLE reader = pipe ? CreateThread(NULL, 64 * 1024, pass_on, pipe, 0, NULL) : NULL;

    HANDLE waits[2] = { game, wanted };
    RECT monitor = { 0, 0, 0, 0 };
    ULONGLONG ticked = GetTickCount64();
    for (;;)
    {
        /* The breadcrumbs looked at 4 times a second (crumb_look), the rest once a second. */
        DWORD woke = WaitForMultipleObjects(2, waits, FALSE, 250);
        if (woke == WAIT_TIMEOUT)
        {
            crumb_look();
            if (GetTickCount64() - ticked < 1000) continue;
            ticked = GetTickCount64();
        }
        if (woke == WAIT_OBJECT_0 + 1)
        {
            /* The helper's crash (wer_helper.c), its exception in the shared record, or the game's. */
            if (shared->wer.state == CRASH_WER_ASKED)
            {
                if (write_dump(shared->pointers_in_game, shared->wer.thread) && dump_path[0]) dump_via_wer = 1;
            }
            else if (shared->fail_fast)
            {
                DWORD thread;
                ULONG64 fault_at = runtime_fault(&thread);
                write_dump(fault_at, thread);
            }
            else write_dump(shared->pointers_in_game, shared->seen_thread);
            if ((shared->seen == SEEN_UNHANDLED || shared->fail_fast) && !dying_since) dying_since = GetTickCount64();
            SetEvent(written);
        }
        else if (woke == WAIT_TIMEOUT)
        {
            game_monitor(&monitor);
            hang_tick();
            if (shared->sandboxed && dying_since && GetTickCount64() - dying_since > DYING_GRACE)
            {
                DWORD with = shared->seen ? shared->seen_code : shared->fatal_tick ? shared->fatal_record.ExceptionCode : 0xE0434352u;
                if (TerminateProcess(game, with)) ended_dying = 1;
                dying_since = 0;
            }
        }
        else break;
    }
    ULONGLONG end = GetTickCount64();
    DWORD code = 0;
    GetExitCodeProcess(game, &code);
    /* A test run's helper value, when its game added it (moono_crash_wer); never in the sandbox,
     * whose game can't add one (and could name any value in the record). */
    if (!trusted && shared->wer_added && shared->wer_test && shared->wer_dll[0] && wmemchr(shared->wer_dll, 0, PATH_MOST))
        wer_value_remove(shared->wer_dll);
    if (!shared->installed) return 0;
    take_strings();
    if (shared->clean && shared->clean_code == code)
    {
        /* The player's own end: a window only for a failure it reports. */
        LONG failure = shared->failure;
        int show = failure ? dialog_wanted(code, 0, 0) : -1;
        if (show >= 0) show_dialog(code, 0, failure, &monitor, show);
        return 0;
    }
    /* The rest of the game's standard error (its children may still hold the pipe). */
    if (reader) WaitForSingleObject(reader, 2000);

    /* ~23 KB: write_log's 64 KB holds it with its paths replaced */
    static char text[TEXT_MOST + RUNTIME_TEXT_MOST + 2048 + GL_DRIVER_EVENTS_MOST * GL_DRIVER_TEXT_MOST * 3];
    out_t o = { text, 0, sizeof text };
    LONG seen = shared->seen;
    ULONGLONG ago = GetTickCount64() - shared->seen_tick;
    /* The noted fault explains the end when nothing handled it, or when the game ended with its
     * code. A fault noted at first chance with another code came earlier (native code handled
     * it, or the game went on to a second fault no handler saw, as a stack overflow's thread can):
     * kept, as an earlier fault, but the end is still unexplained. */
    int explained = seen == SEEN_UNHANDLED || (seen == SEEN_FIRST_CHANCE && shared->seen_code == code);
    if (explained)
    {
        put(&o, taken_text);
        if (seen == SEEN_FIRST_CHANCE && ago > 10000)
        {
            put(&o, "[engine] native crash: (seen ");
            put_dec(&o, ago / 1000);
            put(&o, " s before the end; native code may have handled it)\r\n");
        }
    }
    else if (seen == SEEN_FIRST_CHANCE && taken_text[0])
    {
        put(&o, "[engine] native crash: an earlier fault, ");
        put_dec(&o, ago / 1000);
        put(&o, ".");
        put_dec(&o, ago % 1000 / 100);
        put(&o, " s before the end (native code may have handled it):\r\n");
        put(&o, taken_text);
    }
    if (runtime.length) put(&o, runtime.text);
    int unexplained = !explained && !runtime.length && !shared->clean;
    int reported = unexplained && is_fault(code) && wer_record(code);
    if (reported)
    {
        /* As the fault line, from Windows Error Reporting's record. */
        put(&o, "[engine] native crash: ");
        put_hex(&o, code, 8);
        if (code == STATUS_STACK_BUFFER_OVERRUN_CODE)
        {
            put(&o, " fast fail");
            if (wer_fast_fail >= 0)
            {
                const char *kind = fast_fail_name((DWORD)wer_fast_fail);
                put(&o, " ");
                put_dec(&o, (ULONG64)wer_fast_fail);
                if (kind) { put(&o, " ("); put(&o, kind); put(&o, ")"); }
            }
        }
        else if (exception_name(code)) { put(&o, " "); put(&o, exception_name(code)); }
        put(&o, " in ");
        put_wide(&o, wer_module);
        put(&o, "+");
        put_hex(&o, wer_offset, 1);
        put(&o, " (");
        if (wer_version[0]) { put_wide(&o, wer_version); put(&o, ", "); }
        put_path(&o, shared, wer_path);
        put(&o, "), as Windows Error Reporting recorded it\r\n");
    }
    {
        FILETIME created, ended, kernel, user;
        if (GetProcessTimes(game, &created, &ended, &kernel, &user))
            gl_driver_events(&o, GetProcessId(game), ((ULONG64)ended.dwHighDateTime << 32) | ended.dwLowDateTime, 600000);
    }
    int hang_dumped = hang_record(&o, end);
    /* A crash, not a kill or an exit: the breadcrumb without its time (crumb_text). */
    int crashed = explained || runtime.length || shared->fail_fast || (shared->fatal_tick && !shared->fatal_low) || is_fault(code) || code == 0xE0434352u;
    crumb_record(&o, hang_dumped || hang.active || (hang.ended && end - hang.ended <= HANG_LATE_MS), crashed);
    put(&o, "[engine] native crash: the process ended with ");
    if (code < 0x10000) put_dec(&o, code); else put_hex(&o, code, 8);
    const char *name = exception_name(code);
    if (name) { put(&o, " ("); put(&o, name); put(&o, ")"); }
    if (shared->clean)
    {
        put(&o, " while exiting with ");
        put_dec(&o, shared->clean_code);
    }
    else if (reported)
        put(&o, code != STATUS_STACK_BUFFER_OVERRUN_CODE ? "; no handler saw it"
                : dump_via_wer ? "; a fast fail skips every handler, so its dump came through Windows Error Reporting"
                : "; a fast fail skips every handler and leaves no dump");
    else if (unexplained)
        put(&o, code == STATUS_STACK_BUFFER_OVERRUN_CODE ? "; a fast fail skips every handler, so nothing more is known"
                : code < 0x10000 && shared->exit_process ? " without the player's own exit: ExitProcess from native code (a C runtime's exit())"
                : code < 0x10000 ? " without the player's own exit, by TerminateProcess: from outside (taskkill /F ends with 1) or from native code"
                : is_fault(code) ? "; no handler saw it" : "");
    if (ended_dying) put(&o, "; the watcher ended it, still running 20 s after its fatal error (in the sandbox, Windows Error Reporting keeps it waiting)");
    put(&o, "\r\n");
    {
        crash_system_memory memory;
        system_memory(&memory);
        crash_out m = { o.at, o.length, o.most };
        crash_put_system_memory(&m, &memory, "\r\n");
        o.length = m.length;
    }
    {
        /* Windows' application control refused a file (#135): said plainly, as the window does. */
        static char managed[1600], file[260];
        crash_out m = { managed, 0, (uint32_t)sizeof managed };
        if (crash_managed_error(&runtime, &m) && cw_blocked_file(managed, file, sizeof file))
        {
            put(&o, "[engine] native crash: Windows blocked ");
            put(&o, file[0] ? file : "a file");
            put(&o, " (an application control policy, such as Smart App Control, blocks unsigned files)\r\n");
        }
    }
    if (dump_path[0])
    {
        put(&o, "[engine] native crash dump: ");
        put_path(&o, shared, dump_path);
        put(&o, " (");
        put_dec(&o, (dump_size + 1023) / 1024);
        put(&o, dump_via_wer ? " KB; through Windows Error Reporting)\r\n" : " KB)\r\n");
    }
    /* This session's other hang dumps, newest first, which the crash window's zip takes too. */
    {
        int listed = 0;
        for (int i = session_hang_count - 1; i >= 0; i--)
        {
            ULONG64 size = session_hang_size(i);
            if (!size || !_wcsicmp(session_hangs[i], dump_path)) continue;
            put(&o, listed++ ? ", " : "[engine] native crash: earlier hang dumps this session: ");
            put_path(&o, shared, session_hangs[i]);
            put(&o, " (");
            put_dec(&o, (size + 1023) / 1024);
            put(&o, " KB)");
        }
        if (listed) put(&o, "\r\n");
    }
    write_log(text, o.length);
    int activate = dialog_wanted(code, hang_dumped, unexplained && !reported && code < 0x10000 && !shared->exit_process);
    if (activate >= 0) show_dialog(code, explained, 0, &monitor, activate);
    return 0;
}
