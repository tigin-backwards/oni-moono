/* OniMoonoWer.dll: the game's Windows Error Reporting helper (crash_wer.h; ARCHITECTURE §7,
 * "Native crashes"). WerFault.exe loads it when the game crashes past every handler of its own
 * (a fast fail, heap corruption), while the game still exists, and calls
 * OutOfProcessExceptionEventCallback. The game's watcher writes the dump, as for any other crash:
 * this copies the exception into the shared record, signals the watcher and waits for its dump
 * (wait_ms at most). It never claims the crash, so Windows Error Reporting goes on as without
 * it (its Application Error event, which the watcher's record reads). Nothing is allocated but
 * the handles and the mapping's view, all closed before it returns. */

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <werapi.h>
#include <stddef.h>
#include "crash_wer.h"

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID reserved)
{
    (void)instance; (void)reason; (void)reserved;
    return TRUE;
}

static HANDLE from_game(HANDLE game, ULONG64 handle)
{
    HANDLE ours = NULL;
    if (!handle || !DuplicateHandle(game, (HANDLE)(ULONG_PTR)handle, GetCurrentProcess(), &ours, 0, FALSE, DUPLICATE_SAME_ACCESS)) return NULL;
    return ours;
}

static void dump(const PVOID context, const PWER_RUNTIME_EXCEPTION_INFORMATION e)
{
    /* Fatal only (bIsFatal from SDK 19041; an older Windows gives a shorter structure). */
    if (!context || e->dwSize <= offsetof(WER_RUNTIME_EXCEPTION_INFORMATION, bIsFatal) || !e->bIsFatal) return;
    crash_wer_registration r;
    SIZE_T got = 0;
    if (!ReadProcessMemory(e->hProcess, context, &r, sizeof r, &got) || got != sizeof r) return;
    if (r.magic != CRASH_WER_MAGIC || r.version != CRASH_WER_VERSION || r.pid != GetProcessId(e->hProcess)) return;
    if (r.context_at + sizeof(CONTEXT) > r.map_size || r.record_at + sizeof(EXCEPTION_RECORD) > r.map_size
        || r.slot_at + sizeof(crash_wer_slot) > r.map_size) return;
    HANDLE map = from_game(e->hProcess, r.map), wanted = from_game(e->hProcess, r.wanted);
    HANDLE written = from_game(e->hProcess, r.written), watcher = from_game(e->hProcess, r.watcher);
    BYTE *view = map ? (BYTE *)MapViewOfFile(map, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, (SIZE_T)r.map_size) : NULL;
    if (view && wanted && written && watcher && WaitForSingleObject(watcher, 0) == WAIT_TIMEOUT)
    {
        crash_wer_slot *slot = (crash_wer_slot *)(view + r.slot_at);
        EXCEPTION_RECORD record = e->exceptionRecord;
        record.ExceptionRecord = NULL;
        CopyMemory(view + r.context_at, &e->context, sizeof(CONTEXT));
        CopyMemory(view + r.record_at, &record, sizeof record);
        slot->thread = GetThreadId(e->hThread);
        slot->code = record.ExceptionCode;
        InterlockedExchange(&slot->state, CRASH_WER_ASKED);
        HANDLE waits[2] = { written, watcher };
        if (SetEvent(wanted)) WaitForMultipleObjects(2, waits, FALSE, r.wait_ms);
    }
    if (view) UnmapViewOfFile(view);
    if (map) CloseHandle(map);
    if (wanted) CloseHandle(wanted);
    if (written) CloseHandle(written);
    if (watcher) CloseHandle(watcher);
}

/* Never claims the crash: Windows Error Reporting reports it as it would have. */
__declspec(dllexport) HRESULT WINAPI OutOfProcessExceptionEventCallback(PVOID context, const PWER_RUNTIME_EXCEPTION_INFORMATION e,
    BOOL *claimed, PWSTR event_name, PDWORD event_name_size, PDWORD signatures)
{
    (void)event_name; (void)event_name_size; (void)signatures;
    *claimed = FALSE;
    __try { dump(context, e); }
    __except (EXCEPTION_EXECUTE_HANDLER) {}
    return S_OK;
}

/* Called only for a claimed crash, which this never claims. */
__declspec(dllexport) HRESULT WINAPI OutOfProcessExceptionEventSignatureCallback(PVOID context, const PWER_RUNTIME_EXCEPTION_INFORMATION e,
    DWORD index, PWSTR name, PDWORD name_size, PWSTR value, PDWORD value_size)
{
    (void)context; (void)e; (void)index; (void)name; (void)name_size; (void)value; (void)value_size;
    return E_FAIL;
}

__declspec(dllexport) HRESULT WINAPI OutOfProcessExceptionEventDebuggerLaunchCallback(PVOID context, const PWER_RUNTIME_EXCEPTION_INFORMATION e,
    PBOOL custom, PWSTR launch, PDWORD launch_size, PBOOL auto_launch)
{
    (void)context; (void)e; (void)launch; (void)launch_size;
    *custom = FALSE;
    *auto_launch = FALSE;
    return S_OK;
}
