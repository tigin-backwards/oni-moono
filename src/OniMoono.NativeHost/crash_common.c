/* What the native crash records of both players share (crash_common.h). */
#include "crash_common.h"
#include <string.h>

void crash_put(crash_out *o, const char *s)
{
    while (*s && o->length + 1 < o->most) o->at[o->length++] = *s++;
    if (o->most) o->at[o->length] = 0;
}

void crash_put_n(crash_out *o, const char *s, size_t n)
{
    while (n-- && *s && o->length + 1 < o->most) o->at[o->length++] = *s++;
    if (o->most) o->at[o->length] = 0;
}

void crash_put_line(crash_out *o, const char *s, size_t n)
{
    for (size_t i = 0; i < n && s[i] && o->length + 1 < o->most; i++)
    {
        unsigned char c = (unsigned char)s[i];
        size_t skip = 0;
        if (c < 0x20 || c == 0x7F) skip = 1;
        /* U+0080..U+009F (C1, NEL among them): C2 80..C2 9F; U+2028, U+2029: E2 80 A8, E2 80 A9. */
        else if (c == 0xC2 && i + 1 < n && (unsigned char)s[i + 1] >= 0x80 && (unsigned char)s[i + 1] <= 0x9F) skip = 2;
        else if (c == 0xE2 && i + 2 < n && (unsigned char)s[i + 1] == 0x80 && ((unsigned char)s[i + 2] == 0xA8 || (unsigned char)s[i + 2] == 0xA9)) skip = 3;
        if (skip) { o->at[o->length++] = ' '; i += skip - 1; }
        else o->at[o->length++] = (char)c;
    }
    if (o->most) o->at[o->length] = 0;
}

void crash_put_hex(crash_out *o, uint64_t v, int digits)
{
    char b[20];
    int n = 0;
    do { b[n++] = "0123456789ABCDEF"[v & 15]; v >>= 4; } while (v || n < digits);
    crash_put(o, "0x");
    char s[2] = { 0, 0 };
    while (n) { s[0] = b[--n]; crash_put(o, s); }
}

void crash_put_dec(crash_out *o, uint64_t v)
{
    char b[24];
    int n = 0;
    do { b[n++] = (char)('0' + v % 10); v /= 10; } while (v);
    char s[2] = { 0, 0 };
    while (n) { s[0] = b[--n]; crash_put(o, s); }
}

/* `bytes` in GB with one decimal, rounded, without the unit. */
static void put_gb_number(crash_out *o, uint64_t bytes)
{
    uint64_t tenths = bytes / 100000000u + (bytes % 100000000u >= 50000000u);
    crash_put_dec(o, tenths / 10);
    crash_put(o, ".");
    crash_put_dec(o, tenths % 10);
}

static void put_gb(crash_out *o, uint64_t bytes)
{
    put_gb_number(o, bytes);
    crash_put(o, " GB");
}

/* `v` with a comma between each three digits. */
static void put_grouped(crash_out *o, uint64_t v)
{
    char b[32];
    int n = 0, digits = 0;
    do
    {
        if (digits && digits % 3 == 0) b[n++] = ',';
        b[n++] = (char)('0' + v % 10);
        v /= 10;
        digits++;
    } while (v);
    char s[2] = { 0, 0 };
    while (n) { s[0] = b[--n]; crash_put(o, s); }
}

void crash_put_system_memory(crash_out *o, const crash_system_memory *m, const char *eol)
{
    if (m->committed == CRASH_UNKNOWN || m->commit_limit == CRASH_UNKNOWN || !m->commit_limit) return;
    crash_put(o, "[engine] native crash: system commit ");
    /* "85.7 of 85.7 GB": the unit once. */
    put_gb_number(o, m->committed);
    crash_put(o, " of ");
    put_gb(o, m->commit_limit);
    if (m->paged_pool != CRASH_UNKNOWN && m->nonpaged_pool != CRASH_UNKNOWN)
    {
        crash_put(o, ", kernel pool ");
        put_gb(o, m->paged_pool);
        crash_put(o, " paged / ");
        put_gb(o, m->nonpaged_pool);
        crash_put(o, " nonpaged");
    }
    if (m->handles != CRASH_UNKNOWN)
    {
        crash_put(o, ", ");
        put_grouped(o, m->handles);
        crash_put(o, " handles");
    }
    crash_put(o, " at the end");
    crash_put(o, eol);
}

int crash_starts_with(const char *line, const char *prefix)
{
    while (*prefix) if (*line++ != *prefix++) return 0;
    return 1;
}

static void copy_cut(char *to, size_t most, const char *from)
{
    size_t n = strlen(from);
    if (n >= most) n = most - 1;
    memcpy(to, from, n);
    to[n] = 0;
}

int crash_runtime_line(crash_runtime_text *r, const char *line, const char *const *extra)
{
    int fatal = 0;
    if (!r->keeping && (crash_starts_with(line, "Fatal error.") || crash_starts_with(line, "Process terminated.") || crash_starts_with(line, "Stack overflow.")))
    {
        r->keeping = 1;
        fatal = 1;
    }
    /* A managed exception nothing caught: the player logs it; this says it ended the process. */
    else if (!r->keeping && crash_starts_with(line, "Unhandled exception."))
    {
        r->keeping = 1;
        copy_cut(r->managed_line, sizeof r->managed_line, line);
    }
    else if (r->keeping && r->managed_line[0] && !r->managed_at[0] && crash_starts_with(line, "   at "))
        copy_cut(r->managed_at, sizeof r->managed_at, line + 6);
    else if (!r->keeping && extra)
        for (const char *const *p = extra; *p; p++)
            if ((*p)[0] == '~' ? strstr(line, *p + 1) != NULL : crash_starts_with(line, *p)) { r->keeping = 1; break; }
    size_t line_length = strlen(line);
    if (r->keeping && r->kept_lines < 40 && r->length + line_length + 32 < CRASH_RUNTIME_TEXT_MOST)
    {
        crash_out o = { r->text, r->length, CRASH_RUNTIME_TEXT_MOST };
        crash_put(&o, "[engine] native crash: runtime: ");
        crash_put_line(&o, line, line_length);
        crash_put(&o, r->eol ? r->eol : "\r\n");
        r->length = o.length;
        r->kept_lines++;
    }
    return fatal;
}

int crash_managed_error(const crash_runtime_text *r, crash_out *o)
{
    if (!r->managed_line[0]) return 0;
    /* "Unhandled exception. System.X: message" and "   at Namespace.Type.Method(arguments)" */
    const char *what = r->managed_line + strlen("Unhandled exception.");
    while (*what == ' ') what++;
    const char *colon = strstr(what, ": ");
    crash_put_n(o, what, colon ? (size_t)(colon - what) : strlen(what));
    if (r->managed_at[0])
    {
        const char *paren = strchr(r->managed_at, '(');
        crash_put(o, " in ");
        crash_put_n(o, r->managed_at, paren ? (size_t)(paren - r->managed_at) : strlen(r->managed_at));
    }
    if (colon) { crash_put(o, ": "); crash_put(o, colon + 2); }
    return 1;
}

/* ---- the hidden paths (LogScrubber.cs's path rules) ---------------------------------------- */

static int hide_separator(const crash_hide *h, char c) { return c == '/' || (h->windows && c == '\\'); }

static int hide_word_char(unsigned char c)
{
    return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_' || c >= 0x80;
}

/* A character a file or folder name continues with. */
static int hide_name_char(unsigned char c) { return hide_word_char(c) || c == '.' || c == '-' || c == '~' || c == '$'; }

static int hide_same(const crash_hide *h, char a, char b)
{
    if (h->windows)
    {
        if (a >= 'A' && a <= 'Z') a = (char)(a + 32);
        if (b >= 'A' && b <= 'Z') b = (char)(b + 32);
    }
    return a == b;
}

/* A name ends at `at`: the end, a slash, or a character no name continues with. */
static int hide_ends_name(const crash_hide *h, const char *text, size_t n, size_t at)
{
    return at == n || hide_separator(h, text[at]) || !hide_name_char((unsigned char)text[at]);
}

/* Where `folder` ends if it starts at `at` (its folders with any run of slashes between them,
 * not inside a longer name), else 0. */
static size_t hide_folder(const crash_hide *h, const char *text, size_t n, size_t at, const char *folder)
{
    if (at > 0 && (h->windows ? hide_word_char((unsigned char)text[at - 1]) : hide_name_char((unsigned char)text[at - 1]))) return 0;
    size_t i = at;
    const char *f = folder;
    if (hide_separator(h, *f))
    {
        if (i >= n || !hide_separator(h, text[i])) return 0;
        while (i < n && hide_separator(h, text[i])) i++;
    }
    for (int first = 1;; first = 0)
    {
        while (*f && hide_separator(h, *f)) f++;
        if (!*f) break;
        if (!first)
        {
            size_t from = i;
            while (i < n && hide_separator(h, text[i])) i++;
            if (i == from) return 0;
        }
        for (; *f && !hide_separator(h, *f); f++, i++)
            if (i >= n || !hide_same(h, text[i], *f)) return 0;
    }
    return i > at && hide_ends_name(h, text, n, i) ? i : 0;
}

/* Where the user name as a path segment ends if it starts at `at`, else 0. */
static size_t hide_segment(const crash_hide *h, const char *text, size_t n, size_t at, const char *name)
{
    if (at == 0 || !hide_separator(h, text[at - 1])) return 0;
    size_t i = at;
    for (; *name; name++, i++)
        if (i >= n || !hide_same(h, text[i], *name)) return 0;
    return i > at && hide_ends_name(h, text, n, i) ? i : 0;
}

static int hide_is_name(const char *path)
{
    for (; *path; path++) if (*path == '/' || *path == '\\') return 0;
    return 1;
}

size_t crash_scrub(const crash_hide *h, const char *text, size_t n, char *out, size_t most)
{
    crash_out o = { out, 0, (uint32_t)most };
    if (most) out[0] = 0;
    for (size_t at = 0; at < n;)
    {
        /* At one position, the longest match wins (the more specific folder). */
        size_t end = 0;
        int rule = -1;
        for (int i = 0; h && i < h->count; i++)
        {
            if (!h->path[i] || !h->path[i][0]) continue;
            size_t e = hide_is_name(h->path[i]) ? hide_segment(h, text, n, at, h->path[i]) : hide_folder(h, text, n, at, h->path[i]);
            if (e > end) { end = e; rule = i; }
        }
        if (rule >= 0)
        {
            crash_put(&o, h->replacement[rule]);
            at = end;
        }
        else crash_put_n(&o, text + at++, 1);
    }
    return o.length;
}

/* ---- breadcrumbs ---------------------------------------------------------------------------- */

void crash_crumb_take(crash_crumb_sample *s, const crash_crumbs *c, int32_t frame, uint64_t now_ms)
{
    int32_t main = c->main, seq = c->main_seq, phase = c->phase, load = c->load;
    if (!s->seen || s->main != main || s->main_seq != seq || s->phase != phase || s->frame != frame)
    {
        s->seen = 1;
        s->main = main;
        s->main_seq = seq;
        s->phase = phase;
        s->frame = frame;
        s->since_ms = now_ms;
        s->load = load;
        s->moved_ms = now_ms;
    }
    else if (s->load != load)
    {
        s->load = load;
        s->moved_ms = now_ms;
    }
}

int crash_load_waits(const crash_crumbs *c, const crash_crumb_sample *s, uint64_t hung_ms, uint64_t now_ms)
{
    if (!c->load || !s->seen || hung_ms >= CRASH_LOAD_HANG_MOST_MS) return 0;
    return now_ms < s->moved_ms || now_ms - s->moved_ms < CRASH_LOAD_STALL_MS;
}

void crash_put_crumb_name(crash_out *o, const crash_crumbs *c, int32_t id)
{
    int32_t names = c->names;
    if (names > CRASH_CRUMB_NAMES_MOST - 1) names = CRASH_CRUMB_NAMES_MOST - 1;
    uint32_t at = id > 0 && id <= names ? c->name_at[id] : CRASH_CRUMB_POOL;
    if (at >= CRASH_CRUMB_POOL)
    {
        crash_put(o, "#");
        crash_put_dec(o, id < 0 ? 0 : (uint64_t)id);
        return;
    }
    size_t n = 0, most = CRASH_CRUMB_POOL - at < CRASH_CRUMB_NAME_MOST ? CRASH_CRUMB_POOL - at : CRASH_CRUMB_NAME_MOST;
    while (n < most && c->pool[at + n]) n++;
    if (!n) { crash_put(o, "#"); crash_put_dec(o, (uint64_t)id); return; }
    crash_put_line(o, c->pool + at, n);
}

/* `ms` with a comma between each three digits. */
static void put_ms(crash_out *o, uint64_t ms)
{
    put_grouped(o, ms);
    crash_put(o, " ms");
}

int crash_put_main_crumb(crash_out *o, const crash_crumbs *c, const crash_crumb_sample *s, uint64_t now_ms)
{
    if (!s->seen || (!s->main && !s->phase)) return 0;
    crash_put(o, "the main thread was in ");
    if (s->main > 0)
    {
        crash_put_crumb_name(o, c, s->main >> CRASH_CRUMB_MESSAGE_BITS);
        crash_put(o, ".");
        crash_put_crumb_name(o, c, s->main & ((1 << CRASH_CRUMB_MESSAGE_BITS) - 1));
    }
    else crash_put(o, "no script's callback");
    if (now_ms == CRASH_CRUMB_CRASHED) crash_put(o, " when the game crashed");
    else if (now_ms != CRASH_CRUMB_UNTIMED)
    {
        crash_put(o, " for at least ");
        put_ms(o, now_ms >= s->since_ms ? now_ms - s->since_ms : 0);
    }
    if (s->phase)
    {
        crash_put(o, " (");
        crash_put_crumb_name(o, c, s->phase);
        crash_put(o, ")");
    }
    return 1;
}

int crash_put_device_crumb(crash_out *o, const crash_crumbs *c)
{
    int32_t device = c->device;
    if (device <= 0) return 0;
    crash_put(o, "the device thread's last operation started: ");
    crash_put_crumb_name(o, c, device);
    crash_put(o, " (");
    uint32_t thread = c->device_thread;
    if (thread) { crash_put(o, "thread "); crash_put_dec(o, thread); crash_put(o, ", "); }
    crash_put(o, "operation ");
    crash_put_dec(o, (uint32_t)c->device_seq);
    crash_put(o, ")");
    return 1;
}
