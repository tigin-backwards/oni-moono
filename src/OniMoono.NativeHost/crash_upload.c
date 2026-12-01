/* The crash zip's private upload and the report without a GitHub account (crash_upload.h;
 * ARCHITECTURE §7, "The crash window", "Reporting"): which endpoint, the requests, the answers,
 * and threads that send them while the window stays responsive.
 *
 * The requests are the endpoints' contract (onimaxxing's functions/api/moono/README.md):
 *   - POST crash-upload/start {"size", "version", "gameBuild" (or null)} answers
 *     {"id", "putUrl", "expires"};
 *   - PUT putUrl, the zip as the body with exactly its Content-Length and Content-Type:
 *     application/zip (both signed into the URL);
 *   - POST crash-upload/finish {"id"} answers {"id", "name", "parts"};
 *   - later, on the player's word, POST crash-report {"id", "title", "details", "doing",
 *     "signature"} answers {"issue", "duplicate"}.
 * No Origin (the endpoints refuse browsers by it), no cookies, no redirects followed. Anything but
 * a 200 with the expected answer is a failure, and the window falls back to the zip to drag in.
 *
 * Windows: WinHTTP, loaded from System32 (a winhttp.dll beside the game, as mod loaders put
 * there, is never the one), with the system's proxy settings and TLS. Linux: libcurl.so.4 (or
 * Debian's libcurl-gnutls.so.4) by dlopen, so the player needs nothing new; without it there is no
 * upload and the window offers the zip as before. macOS: the system's /usr/lib/libcurl.4.dylib. The zip is streamed from its file. */
#ifdef _WIN32
#define _CRT_SECURE_NO_WARNINGS
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <winhttp.h>
#else
#define _GNU_SOURCE
#include <dlfcn.h>
#include <pthread.h>
#include <time.h>
#include <unistd.h>
#endif
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "crash_upload.h"
#include "crash_window.h"

const char *const cu_endpoint = "https://onimaxxing.com/api/moono";
const char *const cu_staging_endpoint = "https://staging.onimaxxing.pages.dev/api/moono";

#define REPLY_MOST 4096
#define PUT_URL_MOST 4096

static int is_digit(char c) { return c >= '0' && c <= '9'; }
static int is_hex(char c) { return is_digit(c) || (c >= 'a' && c <= 'f'); }
static int number_char(char c) { return is_digit(c) || c == '+' || c == '-' || c == '.' || c == 'e' || c == 'E'; }

/* ---- what to send, and where --------------------------------------------------------------------- */

int cu_valid_id(const char *id)
{
    /* YYYY-MM-DD-xxxxxxxx */
    static const char shape[] = "dddd-dd-dd-hhhhhhhh";
    if (!id || strlen(id) != sizeof shape - 1) return 0;
    for (size_t i = 0; shape[i]; i++)
    {
        if (shape[i] == 'd' && !is_digit(id[i])) return 0;
        if (shape[i] == 'h' && !is_hex(id[i])) return 0;
        if (shape[i] == '-' && id[i] != '-') return 0;
    }
    int month = (id[5] - '0') * 10 + (id[6] - '0'), day = (id[8] - '0') * 10 + (id[9] - '0');
    return month >= 1 && month <= 12 && day >= 1 && day <= 31;
}

/* Moono's release from the version the game gave the watcher: "v2026.11.28.01" or
 * "v2026.11.28.01-u60" as YYYY.MM.DD.NN; a commit build ("commit 1a2b3c4") has none. */
static int release_of(const char *version, char *out, size_t most)
{
    static const char shape[] = "dddd.dd.dd.dd";
    if (!version) return 0;
    if (*version == 'v') version++;
    size_t n = sizeof shape - 1;
    if (strlen(version) < n || (version[n] && version[n] != '-') || most <= n) return 0;
    for (size_t i = 0; i < n; i++)
        if (shape[i] == 'd' ? !is_digit(version[i]) : version[i] != '.') return 0;
    memcpy(out, version, n);
    out[n] = 0;
    return 1;
}

static int valid_build(const char *build)
{
    size_t n = build ? strlen(build) : 0;
    if (n < 5 || n > 7) return 0;
    for (size_t i = 0; i < n; i++)
        if (!is_digit(build[i])) return 0;
    return 1;
}

/* http://127.0.0.1[:PORT]/PATH or http://localhost[:PORT]/PATH, and nothing else: printable
 * ASCII, no spaces. */
static int local_url(const char *url, size_t longest)
{
    const char *at;
    if (strncmp(url, "http://127.0.0.1", 16) == 0) at = url + 16;
    else if (strncmp(url, "http://localhost", 16) == 0) at = url + 16;
    else return 0;
    if (*at == ':')
    {
        long port = 0;
        int digits = 0;
        for (at++; is_digit(*at) && digits < 6; at++, digits++) port = port * 10 + (*at - '0');
        if (digits == 0 || port < 1 || port > 65535) return 0;
    }
    if (*at != '/') return 0;
    for (; *at; at++)
        if (*at <= ' ' || *at > '~') return 0;
    return strlen(url) < longest;
}

/* https://HOST/..., printable ASCII, no spaces. */
static int https_url(const char *url)
{
    if (strncmp(url, "https://", 8) != 0 || url[8] == '/' || url[8] == 0) return 0;
    for (const char *at = url; *at; at++)
        if (*at <= ' ' || *at > '~') return 0;
    return 1;
}

static int have_transport(void);

int cu_target_for(const char *version, const char *game_build, cu_target *t, char *why, size_t most)
{
    memset(t, 0, sizeof *t);
    const char *off = getenv("ONI_MOONO_CRASH_UPLOAD"), *url = getenv("ONI_MOONO_CRASH_UPLOAD_URL");
    if (off && strcmp(off, "off") == 0) { snprintf(why, most, "turned off (ONI_MOONO_CRASH_UPLOAD=off)"); return 0; }
    if (url && url[0])
    {
        size_t staging = strlen(cu_staging_endpoint), given = strlen(url);
        while (given > staging && url[given - 1] == '/') given--;
        if (given == staging && strncmp(url, cu_staging_endpoint, staging) == 0) t->staging = 1;
        else if (local_url(url, 400)) t->local = 1;
        else { snprintf(why, most, "ONI_MOONO_CRASH_UPLOAD_URL is not http://127.0.0.1, localhost or the staging endpoint: no upload"); return 0; }
        snprintf(t->base, sizeof t->base, "%s", url);
    }
    else snprintf(t->base, sizeof t->base, "%s", cu_endpoint);
    size_t n = strlen(t->base);
    while (n > 0 && t->base[n - 1] == '/') t->base[--n] = 0;
    /* The test override may stand in for the release (the live test's commit build). */
    const char *forced = t->local || t->staging ? getenv("ONI_MOONO_CRASH_UPLOAD_VERSION") : NULL;
    if (forced && forced[0]) version = forced;
    if (!release_of(version, t->version, sizeof t->version)) { snprintf(why, most, "not a release (%s)", version && version[0] ? version : "no version"); return 0; }
    if (valid_build(game_build)) snprintf(t->build, sizeof t->build, "%s", game_build);
    t->connect_ms = 10000;
    const char *timeout = t->local ? getenv("ONI_MOONO_CRASH_UPLOAD_TIMEOUT") : NULL;
    if (timeout && atoi(timeout) >= 1 && atoi(timeout) <= 60)
    {
        t->stage_most_ms = (unsigned)atoi(timeout) * 1000;
        if (t->connect_ms > t->stage_most_ms) t->connect_ms = t->stage_most_ms;
    }
    if (!have_transport()) { snprintf(why, most, "no HTTP library (libcurl.so.4)"); return 0; }
    return 1;
}

unsigned cu_put_ms(uint64_t size) { return 60000u + (unsigned)(size / 1000000u) * 2000u; }
unsigned cu_finish_ms(uint64_t size) { return 30000u + (unsigned)(size / 1000000u) * 500u; }

static unsigned bound(const cu_target *t, unsigned rule) { return t->stage_most_ms && t->stage_most_ms < rule ? t->stage_most_ms : rule; }

#ifdef _WIN32
/* https://HOST[:PORT]/PATH or http://...: the parts (WinHTTP takes them apart). */
static int split_url(const char *url, int *secure, char *host, size_t host_most, unsigned *port, const char **path)
{
    const char *at;
    if (strncmp(url, "https://", 8) == 0) { *secure = 1; at = url + 8; *port = 443; }
    else if (strncmp(url, "http://", 7) == 0) { *secure = 0; at = url + 7; *port = 80; }
    else return 0;
    size_t n = strcspn(at, ":/");
    if (n == 0 || n >= host_most) return 0;
    memcpy(host, at, n);
    host[n] = 0;
    at += n;
    if (*at == ':') { *port = (unsigned)strtoul(at + 1, (char **)&at, 10); }
    if (*at != '/') return 0;
    *path = at;
    return 1;
}
#endif

/* ---- the answers --------------------------------------------------------------------------------- */

typedef struct { const char *at, *end; } json;

static void ws(json *j) { while (j->at < j->end && (*j->at == ' ' || *j->at == '\t' || *j->at == '\n' || *j->at == '\r')) j->at++; }

/* A JSON string into `out` (the simple escapes and \u00XX below 0x80 decoded; others refused),
 * or skipped (out null). */
static int json_string(json *j, char *out, size_t most)
{
    if (j->at >= j->end || *j->at != '"') return 0;
    size_t n = 0;
    for (j->at++; j->at < j->end; j->at++)
    {
        char c = *j->at;
        if (c == '"') { j->at++; if (out) out[n] = 0; return 1; }
        if ((unsigned char)c < 0x20) return 0;
        if (c == '\\')
        {
            if (++j->at >= j->end) return 0;
            char e = *j->at;
            if (e == 'u')
            {
                if (j->end - j->at < 5) return 0;
                unsigned v = 0;
                for (int k = 1; k <= 4; k++)
                {
                    char h = j->at[k];
                    v = v * 16 + (unsigned)(is_digit(h) ? h - '0' : h >= 'a' && h <= 'f' ? h - 'a' + 10 : h >= 'A' && h <= 'F' ? h - 'A' + 10 : 99);
                    if (v > 0xFFFF) return 0;
                }
                j->at += 4;
                if (out && (v < 0x20 || v >= 0x80)) return 0;
                c = (char)v;
            }
            else if (e == '"' || e == '\\' || e == '/') c = e;
            else if (e == 'n' || e == 't' || e == 'r' || e == 'b' || e == 'f') { if (out) return 0; c = ' '; }
            else return 0;
        }
        if (out) { if (n + 1 >= most) return 0; out[n++] = c; }
    }
    return 0;
}

/* A value other than a string: a number (its integer part in `number`, when asked), true, false
 * or null; `truth` 1 for true. No nesting. */
static int json_scalar(json *j, long long *number, int *truth)
{
    const char *start = j->at;
    while (j->at < j->end && (number_char(*j->at) || (*j->at >= 'a' && *j->at <= 'z'))) j->at++;
    size_t n = (size_t)(j->at - start);
    if (n == 0) return 0;
    if (truth) *truth = n == 4 && memcmp(start, "true", 4) == 0;
    if ((n == 4 && memcmp(start, "true", 4) == 0) || (n == 5 && memcmp(start, "false", 5) == 0) || (n == 4 && memcmp(start, "null", 4) == 0))
        return number == NULL;
    for (size_t i = 0; i < n; i++)
        if (!number_char(start[i])) return 0;
    if (number)
    {
        long long v = 0;
        size_t i = 0;
        if (!is_digit(start[0])) return 0;
        for (; i < n && is_digit(start[i]) && v < 1000000000000LL; i++) v = v * 10 + (start[i] - '0');
        if (i < n) return 0;   /* whole numbers only */
        *number = v;
    }
    return 1;
}

/* The members of a flat JSON object: each wanted one as a string or an integer; others skipped.
 * 0 unless every wanted member is there, once. */
typedef struct
{
    const char *key;
    char *text;                   /* a string into it */
    size_t most;
    long long *number;            /* or an integer */
    int seen;
} member;

static int json_object(const char *body, size_t n, member *m, int count)
{
    json j = { body, body + n };
    char key[32];
    ws(&j);
    if (j.at >= j.end || *j.at++ != '{') return 0;
    ws(&j);
    if (j.at < j.end && *j.at == '}') return 0;
    for (;;)
    {
        ws(&j);
        if (!json_string(&j, key, sizeof key)) return 0;
        ws(&j);
        if (j.at >= j.end || *j.at++ != ':') return 0;
        ws(&j);
        member *w = NULL;
        for (int i = 0; i < count; i++)
            if (strcmp(m[i].key, key) == 0) w = &m[i];
        if (w && w->seen++) return 0;
        if (w && w->text) { if (!json_string(&j, w->text, w->most)) return 0; }
        else if (w && w->number) { if (!json_scalar(&j, w->number, NULL)) return 0; }
        else if (j.at < j.end && *j.at == '"') { if (!json_string(&j, NULL, 0)) return 0; }
        else if (!json_scalar(&j, NULL, NULL)) return 0;
        ws(&j);
        if (j.at >= j.end) return 0;
        if (*j.at == ',') { j.at++; continue; }
        if (*j.at++ != '}') return 0;
        break;
    }
    ws(&j);
    if (j.at != j.end) return 0;
    for (int i = 0; i < count; i++)
        if (!m[i].seen) return 0;
    return 1;
}

int cu_parse_start(const char *body, size_t n, int local, char *id, char *put_url, size_t put_most)
{
    char got_id[64], expires[64];
    member m[] = { { "id", got_id, sizeof got_id, NULL, 0 }, { "putUrl", put_url, put_most, NULL, 0 }, { "expires", expires, sizeof expires, NULL, 0 } };
    if (!json_object(body, n, m, 3) || !cu_valid_id(got_id)) return 0;
    if (local ? !local_url(put_url, put_most) : !https_url(put_url)) return 0;
    snprintf(id, 32, "%s", got_id);
    return 1;
}

int cu_parse_finish(const char *body, size_t n, const char *id, int *parts)
{
    char got_id[64], name[96];
    long long count = 0;
    member m[] = { { "id", got_id, sizeof got_id, NULL, 0 }, { "name", name, sizeof name, NULL, 0 }, { "parts", NULL, 0, &count, 0 } };
    if (!json_object(body, n, m, 3) || strcmp(got_id, id) != 0 || count < 1 || count > 1000) return 0;
    char want[96];
    snprintf(want, sizeof want, "OniMoono-crash-%s.zip", id);
    if (strcmp(name, want) != 0) return 0;
    *parts = (int)count;
    return 1;
}

int cu_parse_report(const char *body, size_t n, int *issue)
{
    long long number = 0;
    member m[] = { { "issue", NULL, 0, &number, 0 } };
    if (!json_object(body, n, m, 1) || number < 1 || number > 100000000) return 0;
    *issue = (int)number;
    return 1;
}

/* ---- the report's body --------------------------------------------------------------------------- */

size_t cu_json_text(const char *text, size_t units, char *out, size_t most)
{
    size_t n = 0, used = 0;
    const unsigned char *s = (const unsigned char *)(text ? text : "");
    while (*s)
    {
        unsigned char c = *s;
        size_t len = c < 0x80 ? 1 : (c & 0xE0) == 0xC0 ? 2 : (c & 0xF0) == 0xE0 ? 3 : (c & 0xF8) == 0xF0 ? 4 : 0;
        for (size_t k = 1; k < len; k++)
            if ((s[k] & 0xC0) != 0x80) { len = 0; break; }
        if (len == 2 && c < 0xC2) len = 0;   /* overlong */
        if (c == '\r') { s++; continue; }
        size_t cost = len == 4 ? 2 : 1;
        if (used + cost > units) break;
        char piece[8];
        const char *p = piece;
        size_t pn;
        if (len == 0) { piece[0] = '?'; pn = 1; len = 1; }
        else if (c == '"' || c == '\\') { piece[0] = '\\'; piece[1] = (char)c; pn = 2; }
        else if (c == '\n') { memcpy(piece, "\\n", 2); pn = 2; }
        else if (c == '\t') { memcpy(piece, "\\t", 2); pn = 2; }
        else if (c < 0x20 || c == 0x7F) { snprintf(piece, sizeof piece, "\\u%04x", c); pn = 6; }
        else { p = (const char *)s; pn = len; }
        if (n + pn + 1 > most) break;
        memcpy(out + n, p, pn);
        n += pn;
        used += cost;
        s += len;
    }
    if (most) out[n] = 0;
    return n;
}

/* ---- the transport ------------------------------------------------------------------------------- */

/* One request: its body in memory, or `file_n` bytes streamed from `file`. */
typedef struct
{
    const char *method, *url, *type;
    const char *body;
    size_t body_n;
    FILE *file;
    uint64_t file_n;
    unsigned total_ms;
    int local;
    volatile int *stop;           /* set: the upload was given up on; end the stream */
} request_t;

/* 1 with the status and the answer's first REPLY_MOST - 1 bytes when a response came, else 0 and
 * why. */
static int http(const cu_target *t, const request_t *q, long *status, char *reply, size_t *got, char *why, size_t most);

static unsigned long long now_ms(void);
static void sleep_ms(unsigned ms);

#ifdef _WIN32

typedef HINTERNET(WINAPI *open_fn)(LPCWSTR, DWORD, LPCWSTR, LPCWSTR, DWORD);
typedef HINTERNET(WINAPI *connect_fn)(HINTERNET, LPCWSTR, INTERNET_PORT, DWORD);
typedef HINTERNET(WINAPI *request_fn)(HINTERNET, LPCWSTR, LPCWSTR, LPCWSTR, LPCWSTR, LPCWSTR *, DWORD);
typedef BOOL(WINAPI *timeouts_fn)(HINTERNET, int, int, int, int);
typedef BOOL(WINAPI *option_fn)(HINTERNET, DWORD, LPVOID, DWORD);
typedef BOOL(WINAPI *send_fn)(HINTERNET, LPCWSTR, DWORD, LPVOID, DWORD, DWORD, DWORD_PTR);
typedef BOOL(WINAPI *write_fn)(HINTERNET, LPCVOID, DWORD, LPDWORD);
typedef BOOL(WINAPI *receive_fn)(HINTERNET, LPVOID);
typedef BOOL(WINAPI *query_fn)(HINTERNET, DWORD, LPCWSTR, LPVOID, LPDWORD, LPDWORD);
typedef BOOL(WINAPI *read_fn)(HINTERNET, LPVOID, DWORD, LPDWORD);
typedef BOOL(WINAPI *close_fn)(HINTERNET);

static struct
{
    HMODULE dll;
    open_fn open;
    connect_fn connect;
    request_fn request;
    timeouts_fn timeouts;
    option_fn option;
    send_fn send;
    write_fn write;
    receive_fn receive;
    query_fn query;
    read_fn read;
    close_fn close;
} http_api;

/* The declarations above against winhttp.h's (unevaluated: nothing is linked). */
static void check_types(void)
{
    (void)sizeof(http_api.open == &WinHttpOpen); (void)sizeof(http_api.connect == &WinHttpConnect);
    (void)sizeof(http_api.request == &WinHttpOpenRequest); (void)sizeof(http_api.timeouts == &WinHttpSetTimeouts);
    (void)sizeof(http_api.option == &WinHttpSetOption); (void)sizeof(http_api.send == &WinHttpSendRequest);
    (void)sizeof(http_api.write == &WinHttpWriteData);
    (void)sizeof(http_api.receive == &WinHttpReceiveResponse); (void)sizeof(http_api.query == &WinHttpQueryHeaders);
    (void)sizeof(http_api.read == &WinHttpReadData); (void)sizeof(http_api.close == &WinHttpCloseHandle);
}

static int have_transport(void)
{
    if (http_api.dll) return 1;
    check_types();
    HMODULE dll = LoadLibraryExW(L"winhttp.dll", NULL, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!dll) return 0;
#define GET(field, name) *(FARPROC *)&http_api.field = GetProcAddress(dll, name)
    GET(open, "WinHttpOpen"); GET(connect, "WinHttpConnect"); GET(request, "WinHttpOpenRequest");
    GET(timeouts, "WinHttpSetTimeouts"); GET(option, "WinHttpSetOption"); GET(send, "WinHttpSendRequest");
    GET(write, "WinHttpWriteData");
    GET(receive, "WinHttpReceiveResponse"); GET(query, "WinHttpQueryHeaders"); GET(read, "WinHttpReadData");
    GET(close, "WinHttpCloseHandle");
#undef GET
    if (!http_api.open || !http_api.connect || !http_api.request || !http_api.timeouts || !http_api.option || !http_api.send || !http_api.write
        || !http_api.receive || !http_api.query || !http_api.read || !http_api.close)
        return 0;
    http_api.dll = dll;
    return 1;
}

static wchar_t *wide(const char *s)
{
    int n = MultiByteToWideChar(CP_UTF8, 0, s, -1, NULL, 0);
    wchar_t *out = n > 0 ? (wchar_t *)malloc((size_t)n * sizeof(wchar_t)) : NULL;
    if (out && !MultiByteToWideChar(CP_UTF8, 0, s, -1, out, n)) out[0] = 0;
    return out;
}

static int http(const cu_target *t, const request_t *q, long *status, char *reply, size_t *got, char *why, size_t most)
{
    int secure;
    unsigned port;
    const char *path;
    char host[256];
    if (!split_url(q->url, &secure, host, sizeof host, &port, &path)) { snprintf(why, most, "bad URL"); return 0; }
    wchar_t *whost = wide(host), *wpath = wide(path), *wmethod = wide(q->method), headers[128];
    swprintf(headers, 128, L"Content-Type: %hs", q->type);
    int ok = 0;
    const char *stage = "open";
    HINTERNET session = NULL, connection = NULL, request = NULL;
    unsigned long long deadline = now_ms() + q->total_ms;
    if (whost && wpath && wmethod)
    {
        /* The system's proxy settings (WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY, Windows 8.1 on), else
         * the WinHTTP proxy; none for the test's own machine. */
        session = http_api.open(L"OniMoono", q->local ? WINHTTP_ACCESS_TYPE_NO_PROXY : 4, WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0);
        if (!session && !q->local) session = http_api.open(L"OniMoono", WINHTTP_ACCESS_TYPE_DEFAULT_PROXY, WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0);
    }
    if (session)
    {
        DWORD protocols = WINHTTP_FLAG_SECURE_PROTOCOL_TLS1_2 | 0x00002000 /* TLS 1.3 */;
        if (!http_api.option(session, WINHTTP_OPTION_SECURE_PROTOCOLS, &protocols, sizeof protocols))
        {
            protocols = WINHTTP_FLAG_SECURE_PROTOCOL_TLS1_2;
            http_api.option(session, WINHTTP_OPTION_SECURE_PROTOCOLS, &protocols, sizeof protocols);
        }
        /* Send and receive bound each operation; the whole request is held to total_ms below. */
        http_api.timeouts(session, (int)t->connect_ms, (int)t->connect_ms, (int)q->total_ms, (int)q->total_ms);
        stage = "connect";
        connection = http_api.connect(session, whost, (INTERNET_PORT)port, 0);
    }
    if (connection)
    {
        stage = "request";
        /* The presigned URL as it is: no escaping of its path or query. */
        request = http_api.request(connection, wmethod, wpath, NULL, WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES,
                                   WINHTTP_FLAG_REFRESH | WINHTTP_FLAG_ESCAPE_DISABLE | WINHTTP_FLAG_ESCAPE_DISABLE_QUERY | (secure ? WINHTTP_FLAG_SECURE : 0));
    }
    if (request)
    {
        DWORD v = WINHTTP_DISABLE_REDIRECTS;
        http_api.option(request, WINHTTP_OPTION_DISABLE_FEATURE, &v, sizeof v);
        v = WINHTTP_DISABLE_COOKIES;
        http_api.option(request, WINHTTP_OPTION_DISABLE_FEATURE, &v, sizeof v);
        stage = "send";
        DWORD total = q->file ? (DWORD)q->file_n : (DWORD)q->body_n;
        int sent = http_api.send(request, headers, (DWORD)-1L, q->file ? WINHTTP_NO_REQUEST_DATA : (LPVOID)q->body, q->file ? 0 : (DWORD)q->body_n, total, 0);
        if (sent && q->file)
        {
            static unsigned char chunk[1 << 16];
            uint64_t left = q->file_n;
            stage = "write";
            while (sent && left > 0)
            {
                if (now_ms() > deadline || (q->stop && *q->stop)) { sent = 0; SetLastError(ERROR_TIMEOUT); break; }
                size_t n = left < sizeof chunk ? (size_t)left : sizeof chunk;
                DWORD written = 0;
                if (fread(chunk, 1, n, q->file) != n) { sent = 0; SetLastError(ERROR_READ_FAULT); break; }
                sent = http_api.write(request, chunk, (DWORD)n, &written) && written == n;
                left -= n;
            }
        }
        if (sent && (stage = "response", http_api.receive(request, NULL)))
        {
            DWORD code = 0, size = sizeof code;
            stage = "status";
            if (http_api.query(request, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER, WINHTTP_HEADER_NAME_BY_INDEX, &code, &size, WINHTTP_NO_HEADER_INDEX))
            {
                *status = (long)code;
                ok = 1;
                DWORD read = 0;
                *got = 0;
                while (*got < REPLY_MOST - 1 && http_api.read(request, reply + *got, (DWORD)(REPLY_MOST - 1 - *got), &read) && read > 0) *got += read;
                reply[*got] = 0;
            }
        }
    }
    if (!ok) snprintf(why, most, "WinHTTP %s: error %lu", stage, GetLastError());
    if (request) http_api.close(request);
    if (connection) http_api.close(connection);
    if (session) http_api.close(session);
    free(whost);
    free(wpath);
    free(wmethod);
    return ok;
}

static unsigned long long now_ms(void) { return GetTickCount64(); }
static void sleep_ms(unsigned ms) { Sleep(ms); }

#else

/* libcurl's values (curl.h; checked against the Steam Runtime SDK's by build-linux.sh, CURL_CHECK). */
enum
{
    CU_CURLOPT_WRITEDATA = 10001, CU_CURLOPT_URL = 10002, CU_CURLOPT_READDATA = 10009, CU_CURLOPT_POSTFIELDS = 10015,
    CU_CURLOPT_USERAGENT = 10018, CU_CURLOPT_HTTPHEADER = 10023, CU_CURLOPT_NOPROXY = 10177, CU_CURLOPT_WRITEFUNCTION = 20011,
    CU_CURLOPT_READFUNCTION = 20012, CU_CURLOPT_INFILESIZE_LARGE = 30115, CU_CURLOPT_POSTFIELDSIZE_LARGE = 30120,
    CU_CURLOPT_NOPROGRESS = 43, CU_CURLOPT_UPLOAD = 46, CU_CURLOPT_POST = 47, CU_CURLOPT_FOLLOWLOCATION = 52, CU_CURLOPT_NOSIGNAL = 99,
    CU_CURLOPT_TIMEOUT_MS = 155, CU_CURLOPT_CONNECTTIMEOUT_MS = 156, CU_CURLOPT_PROTOCOLS = 181, CU_CURLINFO_RESPONSE_CODE = 0x200002,
    CU_CURLPROTO_HTTP = 1, CU_CURLPROTO_HTTPS = 2, CU_CURL_GLOBAL_DEFAULT = 3, CU_CURL_READFUNC_ABORT = 0x10000000,
};

#ifdef CURL_CHECK
#include <curl/curl.h>
#define SAME(name) _Static_assert((long)CU_##name == (long)name, #name);
SAME(CURLOPT_WRITEDATA) SAME(CURLOPT_URL) SAME(CURLOPT_READDATA) SAME(CURLOPT_POSTFIELDS) SAME(CURLOPT_USERAGENT) SAME(CURLOPT_HTTPHEADER)
SAME(CURLOPT_NOPROXY) SAME(CURLOPT_WRITEFUNCTION) SAME(CURLOPT_READFUNCTION) SAME(CURLOPT_INFILESIZE_LARGE) SAME(CURLOPT_POSTFIELDSIZE_LARGE)
SAME(CURLOPT_NOPROGRESS) SAME(CURLOPT_UPLOAD) SAME(CURLOPT_POST) SAME(CURLOPT_FOLLOWLOCATION) SAME(CURLOPT_NOSIGNAL) SAME(CURLOPT_TIMEOUT_MS)
SAME(CURLOPT_CONNECTTIMEOUT_MS) SAME(CURLOPT_PROTOCOLS) SAME(CURLINFO_RESPONSE_CODE) SAME(CURLPROTO_HTTP) SAME(CURLPROTO_HTTPS)
SAME(CURL_GLOBAL_DEFAULT) SAME(CURL_READFUNC_ABORT)
_Static_assert(sizeof(curl_off_t) == sizeof(int64_t), "curl_off_t");
#endif

typedef struct curl_slist_s curl_slist;
static struct
{
    void *dll;
    int (*global_init)(long);
    void *(*init)(void);
    int (*setopt)(void *, int, ...);
    int (*perform)(void *);
    int (*getinfo)(void *, int, ...);
    void (*cleanup)(void *);
    curl_slist *(*slist_append)(curl_slist *, const char *);
    void (*slist_free_all)(curl_slist *);
    const char *(*strerror)(int);
} curl;

static int have_transport(void)
{
    if (curl.dll) return 1;
#ifdef __APPLE__
    void *dll = dlopen("/usr/lib/libcurl.4.dylib", RTLD_NOW | RTLD_LOCAL);
#else
    void *dll = dlopen("libcurl.so.4", RTLD_NOW | RTLD_LOCAL);
    if (!dll) dll = dlopen("libcurl-gnutls.so.4", RTLD_NOW | RTLD_LOCAL);
#endif
    if (!dll) return 0;
    *(void **)&curl.global_init = dlsym(dll, "curl_global_init");
    *(void **)&curl.init = dlsym(dll, "curl_easy_init");
    *(void **)&curl.setopt = dlsym(dll, "curl_easy_setopt");
    *(void **)&curl.perform = dlsym(dll, "curl_easy_perform");
    *(void **)&curl.getinfo = dlsym(dll, "curl_easy_getinfo");
    *(void **)&curl.cleanup = dlsym(dll, "curl_easy_cleanup");
    *(void **)&curl.slist_append = dlsym(dll, "curl_slist_append");
    *(void **)&curl.slist_free_all = dlsym(dll, "curl_slist_free_all");
    *(void **)&curl.strerror = dlsym(dll, "curl_easy_strerror");
    if (!curl.global_init || !curl.init || !curl.setopt || !curl.perform || !curl.getinfo || !curl.cleanup || !curl.slist_append
        || !curl.slist_free_all || !curl.strerror)
    {
        dlclose(dll);
        return 0;
    }
    curl.dll = dll;
    return 1;
}

typedef struct { char *at; size_t n; } sink;

static size_t take(char *data, size_t size, size_t count, void *user)
{
    sink *s = (sink *)user;
    size_t n = size * count, room = REPLY_MOST - 1 - s->n;
    memcpy(s->at + s->n, data, n < room ? n : room);
    s->n += n < room ? n : room;
    return n;
}

typedef struct { const request_t *q; uint64_t left; } source;

static size_t feed(char *data, size_t size, size_t count, void *user)
{
    source *s = (source *)user;
    if (s->q->stop && *s->q->stop) return CU_CURL_READFUNC_ABORT;
    size_t n = size * count;
    if (n > s->left) n = (size_t)s->left;
    if (n == 0) return 0;
    size_t got = fread(data, 1, n, s->q->file);
    if (got != n) return CU_CURL_READFUNC_ABORT;
    s->left -= n;
    return n;
}

static int http(const cu_target *t, const request_t *q, long *status, char *reply, size_t *got, char *why, size_t most)
{
    if (curl.global_init(CU_CURL_GLOBAL_DEFAULT) != 0) { snprintf(why, most, "curl_global_init failed"); return 0; }
    void *h = curl.init();
    if (!h) { snprintf(why, most, "curl_easy_init failed"); return 0; }
    char type[96];
    snprintf(type, sizeof type, "Content-Type: %s", q->type);
    curl_slist *headers = NULL, *next;
    /* "Expect:" leaves out curl's Expect: 100-continue for a large body. */
    const char *lines[] = { type, "Expect:" };
    for (size_t i = 0; i < sizeof lines / sizeof lines[0]; i++)
        if ((next = curl.slist_append(headers, lines[i]))) headers = next;
    sink s = { reply, 0 };
    source src = { q, q->file_n };
    curl.setopt(h, CU_CURLOPT_URL, q->url);
    curl.setopt(h, CU_CURLOPT_PROTOCOLS, (long)(q->local ? CU_CURLPROTO_HTTP : CU_CURLPROTO_HTTPS));
    if (q->file)
    {
        /* PUT */
        curl.setopt(h, CU_CURLOPT_UPLOAD, 1L);
        curl.setopt(h, CU_CURLOPT_READFUNCTION, feed);
        curl.setopt(h, CU_CURLOPT_READDATA, (void *)&src);
        curl.setopt(h, CU_CURLOPT_INFILESIZE_LARGE, (int64_t)q->file_n);
    }
    else
    {
        curl.setopt(h, CU_CURLOPT_POST, 1L);
        curl.setopt(h, CU_CURLOPT_POSTFIELDS, (const void *)q->body);
        curl.setopt(h, CU_CURLOPT_POSTFIELDSIZE_LARGE, (int64_t)q->body_n);
    }
    curl.setopt(h, CU_CURLOPT_HTTPHEADER, headers);
    curl.setopt(h, CU_CURLOPT_USERAGENT, "OniMoono");
    curl.setopt(h, CU_CURLOPT_FOLLOWLOCATION, 0L);
    curl.setopt(h, CU_CURLOPT_NOSIGNAL, 1L);
    curl.setopt(h, CU_CURLOPT_NOPROGRESS, 1L);
    curl.setopt(h, CU_CURLOPT_CONNECTTIMEOUT_MS, (long)t->connect_ms);
    curl.setopt(h, CU_CURLOPT_TIMEOUT_MS, (long)q->total_ms);
    if (q->local) curl.setopt(h, CU_CURLOPT_NOPROXY, "*");
    curl.setopt(h, CU_CURLOPT_WRITEFUNCTION, take);
    curl.setopt(h, CU_CURLOPT_WRITEDATA, (void *)&s);
    int code = curl.perform(h);
    int ok = 0;
    if (code == 0)
    {
        long http_status = 0;
        curl.getinfo(h, CU_CURLINFO_RESPONSE_CODE, &http_status);
        *status = http_status;
        *got = s.n;
        reply[s.n] = 0;
        ok = 1;
    }
    else snprintf(why, most, "curl: %s", curl.strerror(code));
    curl.cleanup(h);
    curl.slist_free_all(headers);
    return ok;
}

static unsigned long long now_ms(void)
{
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (unsigned long long)ts.tv_sec * 1000 + (unsigned long long)ts.tv_nsec / 1000000;
}
static void sleep_ms(unsigned ms) { usleep(ms * 1000); }

#endif

/* A JSON POST to base + `path`; 1 on a 200 (its answer in `reply`), else 0 with why. */
static int post_json(const cu_target *t, const char *path, const char *body, unsigned total_ms, volatile int *stop, char *reply, size_t *got,
                     char *why, size_t most)
{
    char url[600], err[160] = "";
    snprintf(url, sizeof url, "%s%s", t->base, path);
    request_t q = { "POST", url, "application/json", body, strlen(body), NULL, 0, total_ms, t->local, stop };
    long status = 0;
    if (!http(t, &q, &status, reply, got, err, sizeof err)) { snprintf(why, most, "%s: %s", path + 1, err); return 0; }
    if (status != 200) { snprintf(why, most, "%s: HTTP %ld", path + 1, status); return 0; }
    return 1;
}

/* ---- the threads --------------------------------------------------------------------------------- */

typedef struct
{
    int started, result;
#ifdef _WIN32
    volatile LONG state;          /* 0 running, 1 done, -1 failed */
#else
    int state;
#endif
    volatile int stop;            /* given up on: the thread ends what it can */
    unsigned long long deadline;
    unsigned bound_ms;
    void (*run)(void);
    char why[200], final[200];
} task_t;

static void task_end(task_t *k, int state)
{
#ifdef _WIN32
    InterlockedExchange(&k->state, state);
#else
    __atomic_store_n(&k->state, state, __ATOMIC_RELEASE);
#endif
}

static int task_state(task_t *k)
{
#ifdef _WIN32
    return (int)InterlockedCompareExchange(&k->state, 0, 0);
#else
    return __atomic_load_n(&k->state, __ATOMIC_ACQUIRE);
#endif
}

#ifdef _WIN32
static DWORD WINAPI thread_main(LPVOID k) { ((task_t *)k)->run(); return 0; }
#else
static void *thread_main(void *k) { ((task_t *)k)->run(); return NULL; }
#endif

static int task_launch(task_t *k, void (*run)(void))
{
    k->started = 1;
    k->result = 0;
    k->stop = 0;
    k->run = run;
    k->why[0] = k->final[0] = 0;
    task_end(k, 0);
    k->deadline = now_ms() + k->bound_ms + 2000;
#ifdef _WIN32
    HANDLE thread = CreateThread(NULL, 0, thread_main, k, 0, NULL);
    if (thread) { CloseHandle(thread); return 1; }
#else
    pthread_t thread;
    pthread_attr_t attr;
    pthread_attr_init(&attr);
    pthread_attr_setdetachstate(&attr, PTHREAD_CREATE_DETACHED);
    int ok = pthread_create(&thread, &attr, thread_main, k) == 0;
    pthread_attr_destroy(&attr);
    if (ok) return 1;
#endif
    snprintf(k->why, sizeof k->why, "no thread");
    task_end(k, -1);
    return 1;
}

/* 0 while it runs; else its end, kept: `out` the success's text or the failure's why. */
static int task_poll(task_t *k, const char *done_text, char *out, size_t most)
{
    if (!k->started) { snprintf(out, most, "not started"); return -1; }
    if (!k->result)
    {
        int s = task_state(k);
        if (s == 0)
        {
            if (now_ms() <= k->deadline) return 0;
            k->stop = 1;
            snprintf(k->final, sizeof k->final, "no answer in %u s", k->bound_ms / 1000);
            k->result = -1;
        }
        else
        {
            k->result = s;
            snprintf(k->final, sizeof k->final, "%s", s > 0 ? done_text : k->why);
        }
    }
    snprintf(out, most, "%s", k->final);
    return k->result;
}

/* The upload: start, PUT, finish. */
static struct
{
    task_t k;
    cu_target t;
    char path[1100];
    char id[32];
} up;

static void upload_run(void)
{
    static char reply[REPLY_MOST], put_url[PUT_URL_MOST];
    size_t got = 0;
    char body[256], err[200] = "";
    FILE *f = cw_open(up.path, "rb");
    uint64_t size = f ? cw_file_size(f) : 0;
    if (!f || size == 0) { if (f) fclose(f); snprintf(up.k.why, sizeof up.k.why, "the zip could not be read"); task_end(&up.k, -1); return; }
    char build[16];
    snprintf(build, sizeof build, up.t.build[0] ? "\"%s\"" : "null", up.t.build);
    snprintf(body, sizeof body, "{\"size\":%llu,\"version\":\"%s\",\"gameBuild\":%s}", (unsigned long long)size, up.t.version, build);
    char id[32] = "";
    int ok = post_json(&up.t, "/crash-upload/start", body, bound(&up.t, 30000), &up.k.stop, reply, &got, err, sizeof err);
    if (ok && !cu_parse_start(reply, got, up.t.local, id, put_url, sizeof put_url)) { ok = 0; snprintf(err, sizeof err, "crash-upload/start: an answer without an ID and upload URL"); }
    if (ok && up.k.stop) { ok = 0; snprintf(err, sizeof err, "given up on"); }
    if (ok)
    {
        request_t q = { "PUT", put_url, "application/zip", NULL, 0, f, size, bound(&up.t, cu_put_ms(size)), up.t.local, &up.k.stop };
        long status = 0;
        char why[160] = "";
        if (!cw_seek(f, 0) || !http(&up.t, &q, &status, reply, &got, why, sizeof why)) { ok = 0; snprintf(err, sizeof err, "PUT: %s", why[0] ? why : "the zip could not be read"); }
        else if (status != 200) { ok = 0; snprintf(err, sizeof err, "PUT: HTTP %ld", status); }
    }
    fclose(f);
    if (ok && up.k.stop) { ok = 0; snprintf(err, sizeof err, "given up on"); }
    if (ok)
    {
        int parts = 0;
        snprintf(body, sizeof body, "{\"id\":\"%s\"}", id);
        ok = post_json(&up.t, "/crash-upload/finish", body, bound(&up.t, cu_finish_ms(size)), &up.k.stop, reply, &got, err, sizeof err);
        if (ok && !cu_parse_finish(reply, got, id, &parts)) { ok = 0; snprintf(err, sizeof err, "crash-upload/finish: an answer that is not the crash ID's"); }
    }
    if (ok) snprintf(up.id, sizeof up.id, "%s", id);
    else snprintf(up.k.why, sizeof up.k.why, "%s", err);
    task_end(&up.k, ok ? 1 : -1);
}

int cu_can_start(void) { return !up.k.started || (task_state(&up.k) < 0 && up.k.result); }

int cu_start(const cu_target *t, const char *zip_path)
{
    /* One at a time, none after one went through; another once the last has ended in a failure. */
    if (!cu_can_start()) return 0;
    up.t = *t;
    snprintf(up.path, sizeof up.path, "%s", zip_path);
    /* The bound of the whole: the three requests' at the zip's size. */
    FILE *f = cw_open(zip_path, "rb");
    uint64_t size = f ? cw_file_size(f) : 0;
    if (f) fclose(f);
    up.k.bound_ms = bound(t, 30000) + bound(t, cu_put_ms(size)) + bound(t, cu_finish_ms(size)) + 3 * t->connect_ms;
    return task_launch(&up.k, upload_run);
}

int cu_poll(char *id, char *why, size_t most)
{
    char text[200];
    int r = task_poll(&up.k, up.id, text, sizeof text);
    if (r > 0) snprintf(id, 32, "%s", text);
    else if (r < 0) snprintf(why, most, "%s", text);
    return r;
}

int cu_upload_now(const cu_target *t, const char *zip_path, char *id, char *why, size_t most)
{
    why[0] = 0;
    cu_start(t, zip_path);
    int r;
    while ((r = cu_poll(id, why, most)) == 0) sleep_ms(20);
    return r;
}

/* The report: one POST. */
static struct
{
    task_t k;
    cu_target t;
    char *body;
    char issue[16];
} rep;

static void report_run(void)
{
    static char reply[REPLY_MOST];
    size_t got = 0;
    char err[200] = "";
    int issue = 0;
    int ok = post_json(&rep.t, "/crash-report", rep.body, bound(&rep.t, 30000), &rep.k.stop, reply, &got, err, sizeof err);
    if (ok && !cu_parse_report(reply, got, &issue)) { ok = 0; snprintf(err, sizeof err, "crash-report: an answer without an issue"); }
    if (ok) snprintf(rep.issue, sizeof rep.issue, "%d", issue);
    else snprintf(rep.k.why, sizeof rep.k.why, "%s", err);
    task_end(&rep.k, ok ? 1 : -1);
}

int cu_report_start(const cu_target *t, const char *id, const cu_fields *f)
{
    /* One at a time; another once the last has ended in a failure. */
    if (rep.k.started && (task_state(&rep.k) >= 0 || !rep.k.result)) return 0;
    if (!cu_valid_id(id)) return 0;
    rep.t = *t;
    free(rep.body);
    /* Each character escaped at most 6 bytes long, 4-byte characters 2 units: 4 bytes a unit at most. */
    size_t most = 64 + 6 * (200 + 8000 + 4000 + 300) + 256;
    rep.body = (char *)malloc(most);
    if (!rep.body) return 0;
    size_t n = (size_t)snprintf(rep.body, most, "{\"id\":\"%s\",\"title\":\"", id);
    n += cu_json_text(f->title, 200, rep.body + n, most - n);
    n += (size_t)snprintf(rep.body + n, most - n, "\",\"details\":\"");
    n += cu_json_text(f->details, 8000, rep.body + n, most - n);
    n += (size_t)snprintf(rep.body + n, most - n, "\",\"doing\":\"");
    n += cu_json_text(f->doing, 4000, rep.body + n, most - n);
    n += (size_t)snprintf(rep.body + n, most - n, "\",\"signature\":\"");
    n += cu_json_text(f->signature, 300, rep.body + n, most - n);
    snprintf(rep.body + n, most - n, "\"}");
    rep.k.bound_ms = bound(t, 30000) + t->connect_ms;
    rep.issue[0] = 0;
    return task_launch(&rep.k, report_run);
}

int cu_report_poll(int *issue, char *why, size_t most)
{
    char text[200];
    int r = task_poll(&rep.k, rep.issue, text, sizeof text);
    if (r > 0) *issue = atoi(text);
    else if (r < 0) snprintf(why, most, "%s", text);
    return r;
}

int cu_report_now(const cu_target *t, const char *id, const cu_fields *f, int *issue, char *why, size_t most)
{
    why[0] = 0;
    if (!cu_report_start(t, id, f)) { snprintf(why, most, "not started"); return -1; }
    int r;
    while ((r = cu_report_poll(issue, why, most)) == 0) sleep_ms(20);
    return r;
}
