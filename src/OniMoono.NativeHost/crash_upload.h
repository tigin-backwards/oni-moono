/* The crash zip's private upload and the report without a GitHub account (crash_upload.c;
 * ARCHITECTURE §7, "The crash window", "Reporting"). On either of the window's choices it uploads
 * the zip to onimaxxing (POST crash-upload/start, PUT to the URL it gives, POST
 * crash-upload/finish), which keeps it where only Moono's maintainers can read it and answers
 * with a crash ID. "Report on GitHub" puts the ID in the issue form; any other answer, or none,
 * and it falls back to the zip to drag in. "Send without a GitHub account" then posts
 * crash-report, which files the issue itself.
 * Windows through WinHTTP (a system DLL, the system's TLS), Linux through libcurl when the system
 * has it (dlopen; without it, no upload). Plain C, UTF-8. */
#ifndef MOONO_CRASH_UPLOAD_H
#define MOONO_CRASH_UPLOAD_H

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* The API's root (its endpoints are below it). Tests stand in for it with
 * ONI_MOONO_CRASH_UPLOAD_URL: a server on this machine, or the staging deployment
 * (cu_staging_endpoint, onimaxxing's Preview build, which files into the staging crash
 * repository), the one remote root the override takes. */
extern const char *const cu_endpoint;
extern const char *const cu_staging_endpoint;

/* Where and what to send. */
typedef struct
{
    char base[512];               /* the API's root, no trailing slash */
    char version[16];             /* YYYY.MM.DD.NN */
    char build[8];                /* the game's build, 5 to 7 digits; empty: not known yet (null) */
    unsigned connect_ms;
    unsigned stage_most_ms;       /* ONI_MOONO_CRASH_UPLOAD_TIMEOUT: each request's bound at most; 0 none */
    int local;                    /* the test override: http to this machine, no proxy */
    int staging;                  /* the test override: the staging deployment over https */
} cu_target;

/* Whether to upload, and where. 0, with the reason in `why`, when:
 *   - ONI_MOONO_CRASH_UPLOAD=off;
 *   - ONI_MOONO_CRASH_UPLOAD_URL is set but not http://127.0.0.1[:PORT]/...,
 *     http://localhost[:PORT]/... or cu_staging_endpoint (tests only: a bad one turns the
 *     upload off, never on to the real endpoint);
 *   - `version` is no release (v?YYYY.MM.DD.NN, then nothing or "-...");
 *   - no HTTP library (Linux without libcurl).
 * A game build that is not 5 to 7 digits (a crash before the main menu) is sent as null.
 * With the override only: ONI_MOONO_CRASH_UPLOAD_VERSION stands in for `version`; with a local
 * one, ONI_MOONO_CRASH_UPLOAD_TIMEOUT=SECONDS (1 to 60) bounds each request. */
int cu_target_for(const char *version, const char *game_build, cu_target *t, char *why, size_t most);

/* An ID as the endpoint makes them: YYYY-MM-DD-xxxxxxxx (8 lower-case hex digits). */
int cu_valid_id(const char *id);

/* The time bounds, by the zip's size: the PUT 60 s plus 2 s per MB (a 4 Mbit/s uplink), finish
 * 30 s plus 0.5 s per MB (the server copies the zip into the release). start and crash-report:
 * 30 s. Connecting: 10 s. */
unsigned cu_put_ms(uint64_t size);
unsigned cu_finish_ms(uint64_t size);

/* start's 200: {"id", "putUrl", "expires"}: 1 with the id (32 bytes) and the URL when the id is
 * valid and the URL https:// (for the local override, http to this machine). */
int cu_parse_start(const char *body, size_t n, int local, char *id, char *put_url, size_t put_most);
/* finish's 200: {"id", "name", "parts"}: 1 when the id is `id`, the name its own and parts >= 1. */
int cu_parse_finish(const char *body, size_t n, const char *id, int *parts);
/* crash-report's 200: {"issue": N, "duplicate": bool}: 1 with N > 0. */
int cu_parse_report(const char *body, size_t n, int *issue);

/* The upload on a thread of its own, of the file at `zip_path` (streamed). The window polls: 0
 * while it runs, 1 uploaded (`id`), -1 failed (`why`), also once the bound has passed (the
 * thread is told to stop; its answer is dropped). One at a time; another only once the last
 * has failed and its thread has ended (cu_can_start), none after one went through. */
int cu_can_start(void);
int cu_start(const cu_target *t, const char *zip_path);
int cu_poll(char *id, char *why, size_t most);

/* The same, waiting (--crash-dialog-render's --upload). */
int cu_upload_now(const cu_target *t, const char *zip_path, char *id, char *why, size_t most);

/* The anonymous report's fields (UTF-8), cut to the endpoint's caps (in UTF-16 units, as it
 * counts): title 200, details 8,000, doing 4,000, signature 300. */
typedef struct
{
    const char *title, *details, *doing, *signature;
} cu_fields;

/* POST crash-report for the uploaded `id` on a thread of its own; polled as the upload is (1 with
 * the issue's number). Another may start once one has failed (a 503 frees the ID). */
int cu_report_start(const cu_target *t, const char *id, const cu_fields *f);
int cu_report_poll(int *issue, char *why, size_t most);
int cu_report_now(const cu_target *t, const char *id, const cu_fields *f, int *issue, char *why, size_t most);

/* `text` as a JSON string's contents into `out`, at most `units` UTF-16 units of it (CR dropped,
 * invalid UTF-8 as '?'): the bytes written. */
size_t cu_json_text(const char *text, size_t units, char *out, size_t most);

#ifdef __cplusplus
}
#endif

#endif
