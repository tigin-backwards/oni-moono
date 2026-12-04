/* The sandbox's refusals that native code meets (sandbox_blocks.c). */
#pragma once
#include <windows.h>

/* The player's report of one refused call (NativeBlocks.Seen): the function (NativeBlocks.Api),
 * its target, the error it returned, and the mods-folder DLL that called it with the call's
 * offset in it, or NULL when the caller was in no module (the player looks at the managed stack). */
typedef void (*moono_block_seen)(int api, const wchar_t *target, DWORD error, const wchar_t *module, size_t offset);

/* The runtime has ended: nothing more is told. */
void sandbox_blocks_stop(void);
