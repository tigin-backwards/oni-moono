/* The runtime's crash report (createdump's .crashreport.json, DOTNET_EnableCrashReport), read by
 * the Linux and the macOS watchers (crash_linux.c, crash_mac.c; ARCHITECTURE §7, "Native
 * crashes"): the crashed thread's frames, for the record's stack line and managed frames. */
#ifndef MOONO_CRASH_REPORT_H
#define MOONO_CRASH_REPORT_H

#include <stdint.h>
#include "crash_common.h"

/* Reads the report at `path`; 1 when it has a crashed thread with frames. */
int crash_report_read(const char *path);

/* "[engine] native crash stack: ..." from the report read: native frames as module+offset, runs
 * of managed ones counted, from the frame at `fault_ip` on when it is one (the frames above it
 * are the runtime's signal handler writing the dump), then up to 12
 * "[engine] native crash: managed:    at METHOD" lines. */
void crash_report_put_stack(crash_out *o, uint64_t fault_ip);

#endif
