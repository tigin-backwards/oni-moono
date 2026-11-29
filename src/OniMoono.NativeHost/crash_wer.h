/* What the game shares with its Windows Error Reporting helper (wer_helper.c, OniMoonoWer.dll;
 * ARCHITECTURE §7, "Native crashes"). The game registers the helper with
 * WerRegisterRuntimeExceptionModule and a pointer to a crash_wer_registration in its own memory;
 * Windows hands that pointer to the helper, loaded in WerFault.exe, when the game crashes past
 * its own handlers (a fast fail: __fastfail, a /GS check, abort() of the static C runtime, an
 * invalid parameter; heap corruption). The helper reads the registration from the game, copies
 * the exception into the shared record (the watcher's mapping, by the offsets below), asks the
 * watcher for the dump with the game's dump_wanted event and waits for dump_written. */
#pragma once
#include <windows.h>

#define CRASH_WER_MAGIC 0x52455720454E4F4Dull   /* "MONE WER" */
#define CRASH_WER_VERSION 1
#define CRASH_WER_DLL L"OniMoonoWer.dll"

enum { CRASH_WER_IDLE, CRASH_WER_ASKED };

typedef struct
{
    volatile LONG state;     /* CRASH_WER_*: ASKED once the helper has copied the exception in */
    DWORD thread;            /* the exception's thread */
    DWORD code;              /* its code */
    DWORD reserved;
} crash_wer_slot;

typedef struct
{
    ULONG64 magic;           /* CRASH_WER_MAGIC */
    DWORD version;           /* CRASH_WER_VERSION */
    DWORD pid;               /* the game's */
    ULONG64 map, map_size;   /* the shared record's mapping: a handle in the game, and its size */
    ULONG64 wanted, written; /* the dump's events, handles in the game */
    ULONG64 watcher;         /* the watcher process, a handle in the game (SYNCHRONIZE) */
    DWORD wait_ms;           /* how long the helper waits for the dump */
    DWORD context_at;        /* offsets in the mapping: the CONTEXT, */
    DWORD record_at;         /* the EXCEPTION_RECORD */
    DWORD slot_at;           /* and the crash_wer_slot */
} crash_wer_registration;
