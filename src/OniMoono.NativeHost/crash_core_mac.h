/* A Mach-O core of this process, written by itself (crash_core_mac.c), for crash_mac.c when
 * createdump may not read the game. */
#ifndef MOONO_CRASH_CORE_MAC_H
#define MOONO_CRASH_CORE_MAC_H

#include <stdint.h>

/* Writes the core to `fd` from a thread of the process's own, the others suspended meanwhile:
 * their registers (the thread `crashed_thread`, pthread_threadid_np's, with `crashed_state`, its
 * arm_thread_state64_t or x86_thread_state64_t at the fault, when given), stacks, the memory
 * their registers point at and the loaded images; with `heap`, all writable memory. Its size, 0 when it failed. */
uint64_t crash_core_write(int fd, uint64_t crashed_thread, const void *crashed_state, int heap);

#endif
