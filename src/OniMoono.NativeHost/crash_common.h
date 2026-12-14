/* What the native crash records of the Windows and the Linux player share (crash.c, crash_linux.c;
 * ARCHITECTURE §7, "Native crashes"): text into preallocated buffers, and the runtime's text on
 * standard error. Plain C, no platform types, nothing that allocates. */
#ifndef MOONO_CRASH_COMMON_H
#define MOONO_CRASH_COMMON_H

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* Text into a preallocated buffer, always NUL-terminated, cut at its end. */
typedef struct
{
    char *at;
    uint32_t length, most;
} crash_out;

void crash_put(crash_out *o, const char *s);
void crash_put_n(crash_out *o, const char *s, size_t n);
/* `n` bytes of `s` (up to a NUL) as part of one line: control characters (C0, DEL, C1) and
 * Unicode's line and paragraph separators become spaces, so text from the game can't start a
 * line of its own. */
void crash_put_line(crash_out *o, const char *s, size_t n);
void crash_put_hex(crash_out *o, uint64_t v, int digits);   /* 0x, upper case, at least `digits` */
void crash_put_dec(crash_out *o, uint64_t v);
int crash_starts_with(const char *line, const char *prefix);

/* The system's memory as the game ended (ARCHITECTURE §7, "Native crashes"), bytes and a count;
 * CRASH_UNKNOWN where unknown. Windows: GetPerformanceInfo; Linux: /proc/meminfo's Committed_AS
 * and CommitLimit only. */
#define CRASH_UNKNOWN UINT64_MAX
typedef struct
{
    uint64_t committed, commit_limit, paged_pool, nonpaged_pool, handles;
} crash_system_memory;

/* "[engine] native crash: system commit 85.7 of 85.7 GB, kernel pool 1.2 GB paged / 0.4 GB
 * nonpaged, 210,000 handles at the end" and `eol`; the parts that are known, nothing without the
 * commit. Sizes in GB (powers of 1,000) with one decimal. */
void crash_put_system_memory(crash_out *o, const crash_system_memory *m, const char *eol);

#define CRASH_RUNTIME_TEXT_MOST 4096

/* The runtime's text on the game's standard error, a line at a time: from "Fatal error.",
 * "Process terminated.", "Stack overflow." or "Unhandled exception." on, up to 40 lines, each as
 * "[engine] native crash: runtime: LINE"; and an unhandled managed exception's first two lines. */
typedef struct
{
    int keeping;
    uint32_t kept_lines;
    char text[CRASH_RUNTIME_TEXT_MOST];
    uint32_t length;
    char managed_line[1024], managed_at[512];
    const char *eol;              /* each kept line's end: "\r\n" (Windows' log) when null */
} crash_runtime_text;

/* One line (no line break). Returns 1 when it starts the kept text with one of the runtime's
 * fatal-error lines (not "Unhandled exception."), which on Windows asks for the dump. `extra`:
 * more prefixes that start the kept text (glibc's own lines on Linux; "~TEXT": TEXT anywhere in
 * the line), NULL-terminated, or NULL. */
int crash_runtime_line(crash_runtime_text *r, const char *line, const char *const *extra);

/* An unhandled managed exception as the error line: "System.X in Type.Method: message";
 * 0 (nothing written) when there was none. */
int crash_managed_error(const crash_runtime_text *r, crash_out *o);

#define CRASH_HIDE_MOST 6

/* The personal paths the log hides (LogScrubber.cs; empty with --log-paths full), UTF-8: each a
 * folder (the profile, Documents) or, with no slash in it, the user name, hidden as a path
 * segment; and what stands for it. `windows`: either slash, any case. */
typedef struct
{
    int windows, count;
    const char *path[CRASH_HIDE_MOST], *replacement[CRASH_HIDE_MOST];
} crash_hide;

/* `n` bytes of `text` with the hidden paths replaced, as LogScrubber replaces them in the log's
 * own lines, into `out` (always NUL-terminated, cut at its end); its length. */
size_t crash_scrub(const crash_hide *h, const char *text, size_t n, char *out, size_t most);


/* Breadcrumbs (ARCHITECTURE §7, "Breadcrumbs"): what the game's main thread and its renderer's
 * device thread are in, kept by the game in the page it shares with the watcher
 * (OniMoono.Engine.Breadcrumbs writes it; moono_crash_crumbs gives it to the game), read by the
 * watcher on a hang or crash. The hot path is a store or two: an id per callback, per phase, per
 * device operation. Names are written once, when an id is made: a type's or message's, a phase's,
 * an operation's. Ids start at 1; 0 is none. Message ids are below 64 (CRASH_CRUMB_MESSAGE_BITS),
 * so a callback is (type id << 6) | message id in one int. The game writes it, so the watcher
 * reads every field as untrusted: offsets and counts checked, text through crash_put_line. */
#define CRASH_CRUMB_MESSAGE_BITS 6
#define CRASH_CRUMB_NAMES_MOST 8192
#define CRASH_CRUMB_POOL (256 * 1024)
#define CRASH_CRUMB_NAME_MOST 200   /* bytes of a name the record takes */
typedef struct
{
    volatile int32_t main;           /* the main thread's callback: (type << 6) | message; 0 none */
    volatile int32_t main_seq;       /* callbacks the main thread has entered, wrapping */
    volatile int32_t phase;          /* a name: the main thread's coarse phase (frame part, load step) */
    volatile int32_t device;         /* a name: the device thread's operation started last */
    volatile int32_t device_seq;     /* operations the device thread has started, wrapping */
    volatile int32_t names;          /* names written: ids 1..names; moved after each is whole */
    volatile uint32_t device_thread; /* the device thread's id (as the dumps name threads); 0 none */
    volatile int32_t load;           /* 0: no colony load; else the load's progress count, wrapping past 0 */
    uint32_t name_at[CRASH_CRUMB_NAMES_MOST];   /* name id's offset in pool (UTF-8, NUL-ended) */
    char pool[CRASH_CRUMB_POOL];
} crash_crumbs;

/* The watcher's view of the main thread's breadcrumb over time: the callback, its sequence and
 * the frame as last seen, and since when (ms, the watcher's clock) they have stayed the same;
 * `moved_ms` also moves with the colony load's progress. */
typedef struct
{
    int seen;
    int32_t main, main_seq, phase, frame, load;
    uint64_t since_ms, moved_ms;
} crash_crumb_sample;

/* A look at the breadcrumbs at `now_ms`, the game's frame `frame`: `since_ms` moves when the
 * callback, its sequence, the phase or the frame changed; `moved_ms` then too, and when the
 * colony load's progress changed. */
void crash_crumb_take(crash_crumb_sample *s, const crash_crumbs *c, int32_t frame, uint64_t now_ms);

/* Name `id`, or "#ID" when the record has none for it. */
void crash_put_crumb_name(crash_out *o, const crash_crumbs *c, int32_t id);

/* crash_put_main_crumb's `now_ms` for an end that was a crash: "when the game crashed" in place
 * of the time, which would count on while the crashed process is held (Windows Error Reporting,
 * a crash reporter) and read as a stall; and for a line without a time. */
#define CRASH_CRUMB_CRASHED UINT64_MAX
#define CRASH_CRUMB_UNTIMED (UINT64_MAX - 1)

/* "the main thread was in Type.Message for at least N ms (P)", "the main thread was in no
 * script's callback for at least N ms (P)", P the phase; "... when the game crashed (P)" for
 * CRASH_CRUMB_CRASHED, "... (P)" for CRASH_CRUMB_UNTIMED; nothing when it has never been
 * anywhere (returns 0). */
int crash_put_main_crumb(crash_out *o, const crash_crumbs *c, const crash_crumb_sample *s, uint64_t now_ms);

/* A hang during a colony load (ARCHITECTURE §7, "Hangs"): the game's own deserialization of a
 * large save can keep the main thread from the window's messages for seconds while it makes
 * progress. While `c->load` is set the hang's dump waits as long as the load moves: until the
 * main thread's progress (its callback and their count, its phase, the frame, the load's
 * progress count) has stood still for CRASH_LOAD_STALL_MS, or the window has not answered for
 * CRASH_LOAD_HANG_MOST_MS whatever moves (a load that loops). `hung_ms`: since the window last
 * answered. 1 while the dump waits; 0 outside a load. */
#define CRASH_LOAD_STALL_MS 15000
#define CRASH_LOAD_HANG_MOST_MS 60000
int crash_load_waits(const crash_crumbs *c, const crash_crumb_sample *s, uint64_t hung_ms, uint64_t now_ms);

/* "the device thread's last operation started: NAME (thread T, operation N)", or nothing when
 * none was recorded (returns 0). */
int crash_put_device_crumb(crash_out *o, const crash_crumbs *c);

#ifdef __cplusplus
}
#endif

#endif
