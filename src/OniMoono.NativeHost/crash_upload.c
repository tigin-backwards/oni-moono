/* The crash zip's private upload (crash_upload.h; ARCHITECTURE §7, "The crash window",
 * "Reporting"): which endpoint, the request, the answer, and a thread that posts it while the
 * window stays responsive.
 *
 * The request is the endpoint's contract (onimaxxing's functions/api/moono/crash-upload.ts):
 * POST, the zip as the body with Content-Type: application/zip and its Content-Length, and
 * X-Moono-Version and X-Moono-Game-Build. No Origin (the endpoint refuses browsers by it), no
 * cookies, no redirects followed. Its answer on 200 is {"id":..., "name":...}; anything else is a
 * failure, and the window falls back to the zip to drag in.
 *
 * Windows: WinHTTP, loaded from System32 (a winhttp.dll beside the game, as mod loaders put
 * there, is never the one), with the system's proxy settings and TLS. Linux: libcurl.so.4 (or
 * Debian's libcurl-gnutls.so.4) by dlopen, so the player needs nothing new; without it there is no
 * upload and the window offers the zip as before. */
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

const char *const cu_endpoint = "https://onimaxxing.com/api/moono/crash-upload";

#define REPLY_MOST 4096

static int is_digit(char c) { return c >= '0' && c <= '9'; }
static int is_hex(char c) { return is_digit(c) || (c >= 'a' && c <= 'f'); }
static int number_char(char c) { return is_digit(c) || c == '+' || c == '-' || c == '.' || c == 'e' || c == 'E'; }

/* ---- what to post, and where --------------------------------------------------------------------- */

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
static int local_url(const char *url)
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
    return strlen(url) < 500;
}

static int have_transport(void);

int cu_target_for(const char *version, const char *game_build, cu_target *t, char *why, size_t most)
{
    memset(t, 0, sizeof *t);
    const char *off = getenv("ONI_MOONO_CRASH_UPLOAD"), *url = getenv("ONI_MOONO_CRASH_UPLOAD_URL");
    if (off && strcmp(off, "off") == 0) { snprintf(why, most, "turned off (ONI_MOONO_CRASH_UPLOAD=off)"); return 0; }
    if (url && url[0])
    {
        if (!local_url(url)) { snprintf(why, most, "ONI_MOONO_CRASH_UPLOAD_URL is not http://127.0.0.1 or localhost: no upload"); return 0; }
        snprintf(t->url, sizeof t->url, "%s", url);
        t->local = 1;
    }
    else snprintf(t->url, sizeof t->url, "%s", cu_endpoint);
    if (!release_of(version, t->version, sizeof t->version)) { snprintf(why, most, "not a release (%s)", version && version[0] ? version : "no version"); return 0; }
    if (!valid_build(game_build)) { snprintf(why, most, "the game's build is not known yet"); return 0; }
    snprintf(t->build, sizeof t->build, "%s", game_build);
    t->connect_ms = 10000;
    t->total_ms = 60000;
    const char *timeout = t->local ? getenv("ONI_MOONO_CRASH_UPLOAD_TIMEOUT") : NULL;
    if (timeout && atoi(timeout) >= 1 && atoi(timeout) <= 60)
    {
        t->total_ms = (unsigned)atoi(timeout) * 1000;
        if (t->connect_ms > t->total_ms) t->connect_ms = t->total_ms;
    }
    if (!have_transport()) { snprintf(why, most, "no HTTP library (libcurl.so.4)"); return 0; }
    return 1;
}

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

/* ---- the answer ---------------------------------------------------------------------------------- */

typedef struct { const char *at, *end; } json;

static void ws(json *j) { while (j->at < j->end && (*j->at == ' ' || *j->at == '\t' || *j->at == '\n' || *j->at == '\r')) j->at++; }

/* A JSON string into `out` (escapes kept as they are; ours have none), or skipped (out null). */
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
            if (out) return 0;   /* the id and the name have no escapes */
            if (++j->at >= j->end) return 0;
            continue;
        }
        if (out) { if (n + 1 >= most) return 0; out[n++] = c; }
    }
    return 0;
}

/* A value other than a string, skipped: a number, true, false or null. No nesting. */
static int json_scalar(json *j)
{
    const char *start = j->at;
    while (j->at < j->end && (number_char(*j->at) || (*j->at >= 'a' && *j->at <= 'z'))) j->at++;
    size_t n = (size_t)(j->at - start);
    if (n == 0) return 0;
    if ((n == 4 && memcmp(start, "true", 4) == 0) || (n == 5 && memcmp(start, "false", 5) == 0) || (n == 4 && memcmp(start, "null", 4) == 0)) return 1;
    for (size_t i = 0; i < n; i++)
        if (!number_char(start[i])) return 0;
    return 1;
}

int cu_parse_reply(const char *body, size_t n, char *id)
{
    json j = { body, body + n };
    char key[32], got_id[64] = "", name[96] = "";
    int ids = 0, names = 0;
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
        if (strcmp(key, "id") == 0) { if (ids++ || !json_string(&j, got_id, sizeof got_id)) return 0; }
        else if (strcmp(key, "name") == 0) { if (names++ || !json_string(&j, name, sizeof name)) return 0; }
        else if (j.at < j.end && *j.at == '"') { if (!json_string(&j, NULL, 0)) return 0; }
        else if (!json_scalar(&j)) return 0;
        ws(&j);
        if (j.at >= j.end) return 0;
        if (*j.at == ',') { j.at++; continue; }
        if (*j.at++ != '}') return 0;
        break;
    }
    ws(&j);
    if (j.at != j.end || !ids || !names || !cu_valid_id(got_id)) return 0;
    char want[96];
    snprintf(want, sizeof want, "OniMoono-crash-%s.zip", got_id);
    if (strcmp(name, want) != 0) return 0;
    snprintf(id, 32, "%s", got_id);
    return 1;
}

/* ---- the transport ------------------------------------------------------------------------------- */

/* POST `body` to t->url: 1 with the status and the answer's first REPLY_MOST - 1 bytes when a
 * response came, else 0 and why. */
static int post(const cu_target *t, const unsigned char *body, size_t n, long *status, char *reply, size_t *got, char *why, size_t most);

#ifdef _WIN32

typedef HINTERNET(WINAPI *open_fn)(LPCWSTR, DWORD, LPCWSTR, LPCWSTR, DWORD);
typedef HINTERNET(WINAPI *connect_fn)(HINTERNET, LPCWSTR, INTERNET_PORT, DWORD);
typedef HINTERNET(WINAPI *request_fn)(HINTERNET, LPCWSTR, LPCWSTR, LPCWSTR, LPCWSTR, LPCWSTR *, DWORD);
typedef BOOL(WINAPI *timeouts_fn)(HINTERNET, int, int, int, int);
typedef BOOL(WINAPI *option_fn)(HINTERNET, DWORD, LPVOID, DWORD);
typedef BOOL(WINAPI *send_fn)(HINTERNET, LPCWSTR, DWORD, LPVOID, DWORD, DWORD, DWORD_PTR);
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
    receive_fn receive;
    query_fn query;
    read_fn read;
    close_fn close;
} http;

/* The declarations above against winhttp.h's (unevaluated: nothing is linked). */
static void check_types(void)
{
    (void)sizeof(http.open == &WinHttpOpen); (void)sizeof(http.connect == &WinHttpConnect);
    (void)sizeof(http.request == &WinHttpOpenRequest); (void)sizeof(http.timeouts == &WinHttpSetTimeouts);
    (void)sizeof(http.option == &WinHttpSetOption); (void)sizeof(http.send == &WinHttpSendRequest);
    (void)sizeof(http.receive == &WinHttpReceiveResponse); (void)sizeof(http.query == &WinHttpQueryHeaders);
    (void)sizeof(http.read == &WinHttpReadData); (void)sizeof(http.close == &WinHttpCloseHandle);
}

static int have_transport(void)
{
    if (http.dll) return 1;
    check_types();
    HMODULE dll = LoadLibraryExW(L"winhttp.dll", NULL, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!dll) return 0;
#define GET(field, name) *(FARPROC *)&http.field = GetProcAddress(dll, name)
    GET(open, "WinHttpOpen"); GET(connect, "WinHttpConnect"); GET(request, "WinHttpOpenRequest");
    GET(timeouts, "WinHttpSetTimeouts"); GET(option, "WinHttpSetOption"); GET(send, "WinHttpSendRequest");
    GET(receive, "WinHttpReceiveResponse"); GET(query, "WinHttpQueryHeaders"); GET(read, "WinHttpReadData");
    GET(close, "WinHttpCloseHandle");
#undef GET
    if (!http.open || !http.connect || !http.request || !http.timeouts || !http.option || !http.send || !http.receive || !http.query
        || !http.read || !http.close)
        return 0;
    http.dll = dll;
    return 1;
}

static void wide(const char *s, wchar_t *out, size_t most)
{
    if (!MultiByteToWideChar(CP_UTF8, 0, s, -1, out, (int)most)) out[0] = 0;
}

static int post(const cu_target *t, const unsigned char *body, size_t n, long *status, char *reply, size_t *got, char *why, size_t most)
{
    int secure;
    unsigned port;
    const char *path;
    char host[256];
    if (!split_url(t->url, &secure, host, sizeof host, &port, &path)) { snprintf(why, most, "bad URL"); return 0; }
    static wchar_t whost[256], wpath[512], headers[256];
    wide(host, whost, 256);
    wide(path, wpath, 512);
    swprintf(headers, 256, L"Content-Type: application/zip\r\nX-Moono-Version: %hs\r\nX-Moono-Game-Build: %hs", t->version, t->build);
    int ok = 0;
    const char *stage = "open";
    /* The system's proxy settings (WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY, Windows 8.1 on), else
     * the WinHTTP proxy; none for the test's own machine. */
    HINTERNET session = http.open(L"OniMoono", t->local ? WINHTTP_ACCESS_TYPE_NO_PROXY : 4, WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0);
    if (!session && !t->local) session = http.open(L"OniMoono", WINHTTP_ACCESS_TYPE_DEFAULT_PROXY, WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0);
    HINTERNET connection = NULL, request = NULL;
    if (session)
    {
        DWORD protocols = WINHTTP_FLAG_SECURE_PROTOCOL_TLS1_2 | 0x00002000 /* TLS 1.3 */;
        if (!http.option(session, WINHTTP_OPTION_SECURE_PROTOCOLS, &protocols, sizeof protocols))
        {
            protocols = WINHTTP_FLAG_SECURE_PROTOCOL_TLS1_2;
            http.option(session, WINHTTP_OPTION_SECURE_PROTOCOLS, &protocols, sizeof protocols);
        }
        http.timeouts(session, (int)t->connect_ms, (int)t->connect_ms, (int)t->total_ms, (int)t->total_ms);
        stage = "connect";
        connection = http.connect(session, whost, (INTERNET_PORT)port, 0);
    }
    if (connection)
    {
        stage = "request";
        request = http.request(connection, L"POST", wpath, NULL, WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES,
                               WINHTTP_FLAG_REFRESH | (secure ? WINHTTP_FLAG_SECURE : 0));
    }
    if (request)
    {
        DWORD v = WINHTTP_DISABLE_REDIRECTS;
        http.option(request, WINHTTP_OPTION_DISABLE_FEATURE, &v, sizeof v);
        v = WINHTTP_DISABLE_COOKIES;
        http.option(request, WINHTTP_OPTION_DISABLE_FEATURE, &v, sizeof v);
        stage = "send";
        if (http.send(request, headers, (DWORD)-1L, (LPVOID)body, (DWORD)n, (DWORD)n, 0) && (stage = "response", http.receive(request, NULL)))
        {
            DWORD code = 0, size = sizeof code;
            stage = "status";
            if (http.query(request, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER, WINHTTP_HEADER_NAME_BY_INDEX, &code, &size, WINHTTP_NO_HEADER_INDEX))
            {
                *status = (long)code;
                ok = 1;
                DWORD read = 0;
                *got = 0;
                while (*got < REPLY_MOST - 1 && http.read(request, reply + *got, (DWORD)(REPLY_MOST - 1 - *got), &read) && read > 0) *got += read;
                reply[*got] = 0;
            }
        }
    }
    if (!ok) snprintf(why, most, "WinHTTP %s: error %lu", stage, GetLastError());
    if (request) http.close(request);
    if (connection) http.close(connection);
    if (session) http.close(session);
    return ok;
}

static unsigned long long now_ms(void) { return GetTickCount64(); }
static void sleep_ms(unsigned ms) { Sleep(ms); }

#else

/* libcurl's values (curl.h; checked against the Steam Runtime SDK's by build-linux.sh, CURL_CHECK). */
enum
{
    CU_CURLOPT_WRITEDATA = 10001, CU_CURLOPT_URL = 10002, CU_CURLOPT_POSTFIELDS = 10015, CU_CURLOPT_USERAGENT = 10018,
    CU_CURLOPT_HTTPHEADER = 10023, CU_CURLOPT_NOPROXY = 10177, CU_CURLOPT_WRITEFUNCTION = 20011, CU_CURLOPT_POSTFIELDSIZE_LARGE = 30120,
    CU_CURLOPT_NOPROGRESS = 43, CU_CURLOPT_POST = 47, CU_CURLOPT_FOLLOWLOCATION = 52, CU_CURLOPT_NOSIGNAL = 99,
    CU_CURLOPT_TIMEOUT_MS = 155, CU_CURLOPT_CONNECTTIMEOUT_MS = 156, CU_CURLOPT_PROTOCOLS = 181, CU_CURLINFO_RESPONSE_CODE = 0x200002,
    CU_CURLPROTO_HTTP = 1, CU_CURLPROTO_HTTPS = 2, CU_CURL_GLOBAL_DEFAULT = 3,
};

#ifdef CURL_CHECK
#include <curl/curl.h>
#define SAME(name) _Static_assert((long)CU_##name == (long)name, #name);
SAME(CURLOPT_WRITEDATA) SAME(CURLOPT_URL) SAME(CURLOPT_POSTFIELDS) SAME(CURLOPT_USERAGENT) SAME(CURLOPT_HTTPHEADER)
SAME(CURLOPT_NOPROXY) SAME(CURLOPT_WRITEFUNCTION) SAME(CURLOPT_POSTFIELDSIZE_LARGE) SAME(CURLOPT_NOPROGRESS) SAME(CURLOPT_POST)
SAME(CURLOPT_FOLLOWLOCATION) SAME(CURLOPT_NOSIGNAL) SAME(CURLOPT_TIMEOUT_MS) SAME(CURLOPT_CONNECTTIMEOUT_MS) SAME(CURLOPT_PROTOCOLS)
SAME(CURLINFO_RESPONSE_CODE) SAME(CURLPROTO_HTTP) SAME(CURLPROTO_HTTPS) SAME(CURL_GLOBAL_DEFAULT)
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
    void *dll = dlopen("libcurl.so.4", RTLD_NOW | RTLD_LOCAL);
    if (!dll) dll = dlopen("libcurl-gnutls.so.4", RTLD_NOW | RTLD_LOCAL);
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

static int post(const cu_target *t, const unsigned char *body, size_t n, long *status, char *reply, size_t *got, char *why, size_t most)
{
    if (curl.global_init(CU_CURL_GLOBAL_DEFAULT) != 0) { snprintf(why, most, "curl_global_init failed"); return 0; }
    void *h = curl.init();
    if (!h) { snprintf(why, most, "curl_easy_init failed"); return 0; }
    char version[64], build[64];
    snprintf(version, sizeof version, "X-Moono-Version: %s", t->version);
    snprintf(build, sizeof build, "X-Moono-Game-Build: %s", t->build);
    curl_slist *headers = NULL, *next;
    /* "Expect:" leaves out curl's Expect: 100-continue for a large body. */
    const char *lines[] = { "Content-Type: application/zip", version, build, "Expect:" };
    for (size_t i = 0; i < sizeof lines / sizeof lines[0]; i++)
        if ((next = curl.slist_append(headers, lines[i]))) headers = next;
    sink s = { reply, 0 };
    curl.setopt(h, CU_CURLOPT_URL, t->url);
    curl.setopt(h, CU_CURLOPT_PROTOCOLS, (long)(t->local ? CU_CURLPROTO_HTTP : CU_CURLPROTO_HTTPS));
    curl.setopt(h, CU_CURLOPT_POST, 1L);
    curl.setopt(h, CU_CURLOPT_POSTFIELDS, (const void *)body);
    curl.setopt(h, CU_CURLOPT_POSTFIELDSIZE_LARGE, (int64_t)n);
    curl.setopt(h, CU_CURLOPT_HTTPHEADER, headers);
    curl.setopt(h, CU_CURLOPT_USERAGENT, "OniMoono");
    curl.setopt(h, CU_CURLOPT_FOLLOWLOCATION, 0L);
    curl.setopt(h, CU_CURLOPT_NOSIGNAL, 1L);
    curl.setopt(h, CU_CURLOPT_NOPROGRESS, 1L);
    curl.setopt(h, CU_CURLOPT_CONNECTTIMEOUT_MS, (long)t->connect_ms);
    curl.setopt(h, CU_CURLOPT_TIMEOUT_MS, (long)t->total_ms);
    if (t->local) curl.setopt(h, CU_CURLOPT_NOPROXY, "*");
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

/* ---- the upload's thread ------------------------------------------------------------------------- */

static struct
{
    cu_target t;
    char path[1100];
    char id[32], why[200];
    char final[200];              /* the window's thread's copy, once it has the result */
    unsigned long long deadline;
    int started, result;
#ifdef _WIN32
    volatile LONG state;          /* 0 running, 1 uploaded, -1 failed */
#else
    int state;
#endif
} job;

static void finish(int state)
{
#ifdef _WIN32
    InterlockedExchange(&job.state, state);
#else
    __atomic_store_n(&job.state, state, __ATOMIC_RELEASE);
#endif
}

static int state_now(void)
{
#ifdef _WIN32
    return (int)InterlockedCompareExchange(&job.state, 0, 0);
#else
    return __atomic_load_n(&job.state, __ATOMIC_ACQUIRE);
#endif
}

static void run(void)
{
    FILE *f = cw_open(job.path, "rb");
    uint64_t size = f ? cw_file_size(f) : 0;
    unsigned char *body = size > 0 && size <= cw_zip_most ? (unsigned char *)malloc((size_t)size) : NULL;
    int read_ok = f && body && cw_seek(f, 0) && fread(body, 1, (size_t)size, f) == (size_t)size;
    if (f) fclose(f);
    if (!read_ok)
    {
        free(body);
        snprintf(job.why, sizeof job.why, "the zip could not be read");
        finish(-1);
        return;
    }
    static char reply[REPLY_MOST];
    long status = 0;
    size_t got = 0;
    char why[160] = "";
    if (!post(&job.t, body, (size_t)size, &status, reply, &got, why, sizeof why)) snprintf(job.why, sizeof job.why, "%s", why);
    else if (status != 200) snprintf(job.why, sizeof job.why, "HTTP %ld", status);
    else if (!cu_parse_reply(reply, got, job.id)) snprintf(job.why, sizeof job.why, "HTTP 200 with an answer that is not a crash ID");
    free(body);
    finish(job.why[0] ? -1 : 1);
}

#ifdef _WIN32
static DWORD WINAPI thread_main(LPVOID unused) { (void)unused; run(); return 0; }
#else
static void *thread_main(void *unused) { (void)unused; run(); return NULL; }
#endif

int cu_start(const cu_target *t, const char *zip_path)
{
    if (job.started) return 0;
    job.started = 1;
    job.t = *t;
    snprintf(job.path, sizeof job.path, "%s", zip_path);
    job.deadline = now_ms() + t->total_ms + 2000;
#ifdef _WIN32
    HANDLE thread = CreateThread(NULL, 0, thread_main, NULL, 0, NULL);
    if (thread) { CloseHandle(thread); return 1; }
#else
    pthread_t thread;
    pthread_attr_t attr;
    pthread_attr_init(&attr);
    pthread_attr_setdetachstate(&attr, PTHREAD_CREATE_DETACHED);
    int ok = pthread_create(&thread, &attr, thread_main, NULL) == 0;
    pthread_attr_destroy(&attr);
    if (ok) return 1;
#endif
    snprintf(job.why, sizeof job.why, "no thread for the upload");
    finish(-1);
    return 1;
}

int cu_poll(char *id, char *why, size_t most)
{
    if (!job.started) { snprintf(why, most, "not started"); return -1; }
    if (!job.result)
    {
        int s = state_now();
        if (s == 0)
        {
            if (now_ms() <= job.deadline) return 0;
            snprintf(job.final, sizeof job.final, "no answer in %u s", job.t.total_ms / 1000);
            job.result = -1;
        }
        else
        {
            job.result = s;
            snprintf(job.final, sizeof job.final, "%s", s > 0 ? job.id : job.why);
        }
    }
    if (job.result > 0) snprintf(id, 32, "%s", job.final);
    else snprintf(why, most, "%s", job.final);
    return job.result;
}

int cu_upload_now(const cu_target *t, const char *zip_path, char *id, char *why, size_t most)
{
    why[0] = 0;
    cu_start(t, zip_path);
    int r;
    while ((r = cu_poll(id, why, most)) == 0) sleep_ms(20);
    return r;
}
