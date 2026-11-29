/* The crash zip's private upload (crash_upload.c; ARCHITECTURE §7, "The crash window",
 * "Reporting"): on "Report on GitHub" the window posts the zip to onimaxxing's
 * /api/moono/crash-upload, which keeps it where only Moono's maintainers can read it and answers
 * with a crash ID for the issue form. Any other answer, or none, and the window falls back to the
 * zip to drag in. Windows through WinHTTP (a system DLL, the system's TLS), Linux through libcurl
 * when the system has it (dlopen; without it, no upload). Plain C, UTF-8. */
#ifndef MOONO_CRASH_UPLOAD_H
#define MOONO_CRASH_UPLOAD_H

#include <stddef.h>

#ifdef __cplusplus
extern "C" {
#endif

/* The endpoint, and its test-only stand-in (ONI_MOONO_CRASH_UPLOAD_URL). */
extern const char *const cu_endpoint;

/* Where and what to post. */
typedef struct
{
    char url[512];
    char version[16];             /* X-Moono-Version: YYYY.MM.DD.NN */
    char build[8];                /* X-Moono-Game-Build: 5 to 7 digits */
    unsigned connect_ms, total_ms;
    int local;                    /* the test override: http to this machine, no proxy */
} cu_target;

/* Whether to upload, and where. 0, with the reason in `why`, when:
 *   - ONI_MOONO_CRASH_UPLOAD=off;
 *   - ONI_MOONO_CRASH_UPLOAD_URL is set but not http://127.0.0.1[:PORT]/... or
 *     http://localhost[:PORT]/... (tests only: a bad one turns the upload off, never on to the
 *     real endpoint);
 *   - `version` is no release (v?YYYY.MM.DD.NN, then nothing or "-..."), or `game_build` is
 *     not 5 to 7 digits (a crash before the main menu: the game hasn't said);
 *   - no HTTP library (Linux without libcurl).
 * ONI_MOONO_CRASH_UPLOAD_TIMEOUT=SECONDS (1 to 60) shortens the bound, with the override only. */
int cu_target_for(const char *version, const char *game_build, cu_target *t, char *why, size_t most);

/* An ID as the endpoint makes them: YYYY-MM-DD-xxxxxxxx (8 lower-case hex digits). */
int cu_valid_id(const char *id);

/* The 200 answer, {"id":"<id>","name":"OniMoono-crash-<id>.zip"}: 1 and the id (32 bytes) when it
 * is a JSON object with both, the id valid and the name its own; other members are skipped. */
int cu_parse_reply(const char *body, size_t n, char *id);

/* The upload on a thread of its own, of the file at `zip_path` (read whole, under 24 MB). The
 * window polls: 0 while it runs, 1 uploaded (`id`), -1 failed (`why`), also once the bound has
 * passed (the thread is left to end on its own; its answer is dropped). One upload per process. */
int cu_start(const cu_target *t, const char *zip_path);
int cu_poll(char *id, char *why, size_t most);

/* The same, waiting (--crash-dialog-render's --upload). */
int cu_upload_now(const cu_target *t, const char *zip_path, char *id, char *why, size_t most);

#ifdef __cplusplus
}
#endif

#endif
