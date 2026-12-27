/* The crash window's platform-independent part (crash_window.c; ARCHITECTURE §7, "The crash
 * window"): its strings, palette, layout and drawing, the details, the zip and the issue link.
 * Each platform draws through a canvas of its own (cw_canvas) and has its own window and
 * controls: Windows Direct2D/DirectWrite with standard controls (crash_dialog.cpp), Linux an
 * SDL3 window surface with SDL3_ttf text and drawn controls (crash_window_linux.c). Plain C,
 * UTF-8, no platform types. */
#ifndef MOONO_CRASH_WINDOW_H
#define MOONO_CRASH_WINDOW_H

#include <stdint.h>
#include <stddef.h>
#include <stdio.h>
#include "crash_upload.h"

#ifdef __cplusplus
extern "C" {
#endif

/* The window's languages: English, the game's own others (Localization.PreinstalledLanguages),
 * then those of the most-used translation mods (Brazilian Portuguese for any Portuguese). */
enum { CW_ENGLISH, CW_CHINESE, CW_KOREAN, CW_RUSSIAN, CW_GERMAN, CW_PORTUGUESE, CW_JAPANESE, CW_FRENCH, CW_SPANISH, CW_LANGUAGES };

/* The language for a language code: the game's ("zh", "ko_klei", ...) or a locale's ("ru_RU.UTF-8"),
 * by its first two letters; English for any other. */
int cw_language_of(const char *code);

/* The hang dumps a session can have (the watcher writes 3 at most); the report takes more,
 * for cw_pick_hang_dumps to cap. */
#define CW_HANG_DUMPS_MOST 3
#define CW_SESSION_DUMPS_MOST 8

typedef struct
{
    char path[1024];
    uint64_t size;               /* 0: gone */
} cw_dump;

/* A failure Moono saw itself and reports in this window, with no crash (moono_crash_failure): the
 * sandbox or the graphics didn't start, a write was refused. NativeCrashes.Failure's numbers. */
enum { CW_FAIL_NONE, CW_FAIL_SANDBOX, CW_FAIL_GRAPHICS, CW_FAIL_WRITE, CW_FAIL_COUNT };

/* What the watcher knows of a crash, for the window. */
typedef struct
{
    int language;                /* CW_ENGLISH, ...: the game's language */
    char error[1024];            /* the error line, from the record; empty: exit_code alone */
    int failure;                 /* CW_FAIL_*: `error` is why, in English */
    uint32_t exit_code;
    char version[64];            /* OniMoono's release (or commit), as the game gave it */
    char game_build[32];
    char gpu[128];               /* the renderer the game used, or empty */
    char hardware[128];          /* the memory's type and speed ("DDR4-3600 (XMP/EXPO or OC)"), or empty */
    int32_t mods;                /* enabled mods, -1 unknown */
    uint64_t play_seconds;       /* the session's length, ~0 unknown */
    char log_path[1024];
    char dump_path[1024];        /* empty: no dump */
    uint64_t dump_size;
    /* The hang dumps the watcher wrote this session, oldest first; after cw_prepare
     * (cw_pick_hang_dumps) those the report takes, newest first. Never another session's. */
    cw_dump hang_dumps[CW_SESSION_DUMPS_MOST];
    int hang_dump_count;
    char save_path[1024];        /* the save last loaded or written (NativeCrashes.Describe "save"); empty: none */
    int year, month, day, hour, minute, second;   /* local time */
    int monitor[4];              /* the game window's monitor: x, y, width, height; width 0: unknown */
    int activate;                /* 0: shown without taking the focus (test runs) */
} cw_report;

enum
{
    S_HEADLINE, S_SHOW_DETAILS, S_HIDE_DETAILS, S_NOTE, S_INCLUDE_DUMP, S_CLOSE, S_REPORT, S_REPORTED,
    S_DRAG, S_EXIT_CODE, S_GAME_BUILD, S_PLAYED, S_MODS, S_FILES, S_LIST, S_HOURS, S_MINUTES, S_SECONDS,
    /* Linux: no drag and drop; the zip is shown in its folder, its path copied, a copy put in
     * Downloads. Gaming Mode on a Steam Deck has neither a file manager nor a desktop browser. */
    S_ATTACH, S_SHOW_FOLDER, S_COPY_PATH, S_COPIED, S_DECK,
    /* Windows' application control blocked a file (cw_blocked_file): the headline, what to do, the link. */
    S_BLOCKED_HEADLINE, S_BLOCKED_TEXT, S_BLOCKED_LINK,
    /* The upload (crash_upload.h) for Report on GitHub: the button while it runs, the line over
     * the zip when it didn't work. */
    S_UPLOADING, S_UPLOAD_FAILED,
    /* The issue filed without a GitHub account (the upload, then crash-report): the link under
     * Report, while both run, once sent, when either didn't work (the link again). */
    S_SEND, S_SENDING, S_SENT, S_SEND_FAILED,
    /* A failure Moono saw itself (cw_report.failure): each one's headline and what to do, in
     * CW_FAIL_*'s order. */
    S_FAIL_SANDBOX, S_FAIL_SANDBOX_TEXT, S_FAIL_GRAPHICS, S_FAIL_GRAPHICS_TEXT, S_FAIL_WRITE, S_FAIL_WRITE_TEXT,
    S_COUNT
};

/* Every string the window shows, in each language (the game's). */
extern const char *const cw_strings[CW_LANGUAGES][S_COUNT];
extern const char *const cw_title;
extern const char *const cw_issue_base;
/* The README's "Unsigned releases" section, which the blocked window's button opens. */
extern const char *const cw_blocked_url;

/* Whether the error line is a file Windows' application control refused (#135): it holds HRESULT
 * 0x800711C7 (ERROR_SYSTEM_INTEGRITY_POLICY_VIOLATION, 4551: Smart App Control on a consumer
 * machine, or a WDAC policy), as .NET's FileLoadException, BadImageFormatException and
 * DllNotFoundException, hostfxr's reasons and the host's failures (LoadLibrary,
 * CreateProcess) give it. The file's name (the last .dll or .exe named before the code) in
 * `file`, empty when none is named. Read after a crash: nothing is checked on a normal
 * start. */
int cw_blocked_file(const char *error, char *file, size_t most);

/* Colors as Direct2D has them: 0 to 1 per channel. */
typedef struct { float r, g, b, a; } cw_color;
cw_color cw_rgb(uint32_t v, float a);
cw_color cw_mix(cw_color a, cw_color b, float t);

typedef struct
{
    int dark, contrast;
    cw_color bg, caption, fg, fg2, mut, panel, border, footer, pri, prifg, secbd, secfg, hover, ring;
} cw_palette;

/* The onimaxxing site's tokens in its light or dark palette (high contrast is each platform's). */
cw_palette cw_palette_for(int dark);

/* Pixel rectangles, from DIPs. */
typedef struct { float l, t, r, b; } cw_box;
static inline float cw_w(cw_box b) { return b.r - b.l; }
static inline float cw_h(cw_box b) { return b.b - b.t; }
float cw_snap(float v);
cw_box cw_pixel_box(float l, float t, float r, float b);

/* The GitHub mark (Octicons mark-github, MIT) in a 16 x 16 box, as SVG path commands. */
extern const char cw_github_mark[];
/* The SVG path's commands (M m C c L l H h V v A a Z z) as absolute segments. */
typedef struct
{
    void (*begin)(void *context, float x, float y);
    void (*line)(void *context, float x, float y);
    void (*cubic)(void *context, float x1, float y1, float x2, float y2, float x, float y);
    void (*arc)(void *context, float rx, float ry, float rotation, int large, int sweep, float x, float y);
    void (*end)(void *context, int closed);
} cw_path_sink;
void cw_svg_path(const char *text, const cw_path_sink *sink, void *context);

/* The texts the layout makes, by the font each is set in. */
enum { CW_F_HEAD, CW_F_BODY, CW_F_SMALL, CW_F_MONO, CW_F_BUTTON, CW_F_CHIP, CW_F_ZIP, CW_F_CAPTION, CW_F_COUNT };
enum { CW_REGULAR, CW_MEDIUM, CW_SEMIBOLD };
/* Each font's family (0 sans, 1 mono, 2 the caption's), weight and size in px. */
typedef struct { int family, weight; float size; } cw_font;
cw_font cw_font_of(int which);

typedef struct cw_text cw_text;   /* a text laid out by the canvas */
typedef struct { float height, width; int lines; } cw_metrics;   /* width with trailing white space */

enum { CW_ALIGN_LEADING, CW_ALIGN_CENTER };

/* What a platform draws with. Boxes and points in px. */
typedef struct
{
    void *context;
    /* A text in `font` (CW_F_*), wrapped to `width` (unless !wrap) in lines `line_height` px
     * apart, the font's ascent and descent centered in each, as CSS lays out line-height. */
    cw_text *(*make_text)(void *context, const char *text, int font, float width, float line_height, int wrap);
    void (*set_spacing)(void *context, cw_text *t, float spacing);    /* letter-spacing, px */
    void (*set_align)(void *context, cw_text *t, int align);
    cw_metrics (*metrics)(void *context, cw_text *t);
    void (*free_text)(void *context, cw_text *t);
    /* Everything drawn after is moved down by `y` (the PNG's drawn title bar). */
    void (*set_offset)(void *context, float y);
    void (*fill)(void *context, cw_box b, cw_color c);
    void (*fill_round)(void *context, cw_box b, float radius, cw_color c);
    /* Direct2D's DrawRoundedRectangle: a line `width` wide centered on the rounded box's edge;
     * `dashed`: 4 on, 3 off, times the width. */
    void (*stroke_round)(void *context, cw_box b, float radius, float width, cw_color c, int dashed);
    void (*draw_text)(void *context, cw_text *t, float x, float y, cw_color c);
    void (*line)(void *context, float x0, float y0, float x1, float y1, float width, cw_color c);
    void (*dot)(void *context, float x, float y, float radius, cw_color c);
    /* The GitHub mark, its 16 x 16 box scaled by k with its top left at x, y. */
    void (*mark)(void *context, float x, float y, float k, cw_color c);
    /* The application's icon, size x size px at x, y (the PNG's title bar). */
    void (*icon)(void *context, float x, float y, int size);
    /* The window's picture (a sad Gassy Moo), fitted into the box and centered; null: none. */
    void (*picture)(void *context, cw_box b);
} cw_canvas;

/* The parts of the window, in the order Tab goes through them. */
enum { C_HEAD, C_CAUSE, C_TOGGLE, C_DETAILS, C_NOTE, C_CHECK, C_CHIP, C_FOLDER, C_COPY, C_CLOSE, C_REPORT, C_SEND, C_COUNT };

/* What the drawing depends on besides the layout: each control's state. */
typedef struct
{
    int hot[C_COUNT], pressed[C_COUNT], focus[C_COUNT];
    int cues, checked, note_empty;
} cw_look;

typedef struct
{
    int width, height;            /* the client area, px */
    float line;                   /* a 1-DIP line in whole pixels */
    cw_box head, cause, toggle, details, note, check, chip, links, folder, copy, footer, close, report;
    cw_box picture;               /* the Gassy Moo; empty: none */
    cw_box upload;                /* the line over the zip when Report's upload didn't work */
    cw_box send;                  /* "Send without a GitHub account" in the footer, under Report; empty: none */
    cw_box file;                  /* the blocked window's */
    cw_text *t_head, *t_cause, *t_toggle, *t_details, *t_note, *t_check, *t_chip_name, *t_chip_hint, *t_zip,
        *t_folder, *t_copy, *t_close, *t_report, *t_caption, *t_file, *t_upload, *t_send;
} cw_layout;

/* Facts of this machine the platform finds itself: the system, the GPU's driver, the memory. */
typedef struct
{
    char os[128];
    char gpu[192];
    uint64_t ram_gb;
} cw_system;

/* The window's state, shared by the platform's code (one window per process). */
typedef struct
{
    cw_report report;
    cw_system system;
    const char *const *t;         /* cw_strings[language] */
    char error[1024], details[2048];
    char cause[2048];             /* cw_cause_text of a failure: the error, then what to do */
    float scale;
    float text;                   /* the system's text size, 1 to 2.25 */
    float extra_cause, extra_details;   /* px the selectable text needs beyond the drawn lines */
    cw_palette pal;
    int details_open, reported, include_dump, can_include_dump, render_only;
    uint64_t dumps_size;          /* the dump's and the hang dumps' sizes together (the check box's) */
    /* Windows blocked a file (cw_blocked_file): no report, the note or the dump; what to do and a
     * link to the README instead. */
    int blocked;
    char blocked_file[260];
    int links;                    /* Linux: Show in folder and Copy path below the zip */
    int copied;                   /* Linux: the path was copied */
    int chip_hint;                /* the zip's hint (S_DRAG, S_ATTACH or S_DECK) */
    char chip_path[1024];
    uint64_t chip_size;
    /* The upload: whether there can be one (cw_prepare: cu_target_for), where, how it went and
     * which choice started it (CW_ROUTE_*); the crash ID the endpoint gave; whether Report's
     * upload didn't work (the line over the zip). */
    int can_upload, upload, upload_route, report_failed;
    cu_target upload_target;
    char upload_why[200], crash_id[32];
    /* Report's zip: with the dump (the player's tick), with the save (cw_report_zip). */
    int zip_dump, zip_save;
    /* The report without a GitHub account (CW_SEND_*), the issue it filed, why it didn't work. */
    int send, send_issue;
    char send_why[200];
    cw_layout lay;
} cw_state;

extern cw_state cw;

/* Two choices, and nothing is sent before one: Report on GitHub (the upload, then the issue form
 * with the crash ID, or the zip to drag in) and Send without a GitHub account (the upload, then
 * crash-report). One upload serves both: after it, the other choice reuses its crash ID. */
enum { CW_UPLOAD_NONE, CW_UPLOADING, CW_UPLOADED, CW_UPLOAD_FAILED };
enum { CW_ROUTE_REPORT, CW_ROUTE_SEND };
/* The upload's end: CW_UPLOADED with the crash ID, else CW_UPLOAD_FAILED: for Report the
 * drag-and-drop flow, with the line saying so; for Send, CW_SEND_FAILED. */
void cw_upload_done(int uploaded, const char *id, const char *why);
/* Report's upload of cw.chip_path on its thread (CW_UPLOADING); when it can't start, its end as a
 * failure, and 0. */
int cw_report_upload(void);
/* Whether Report takes a click: not reported, and neither choice running. */
int cw_report_live(void);
/* Whether the zip is shown: reported and not uploaded (the manual flow). */
int cw_chip_shown(void);

enum { CW_SEND_NONE, CW_SENDING, CW_SENT, CW_SEND_FAILED };
/* "Send without a GitHub account": shown when there can be an upload; takes a click when neither
 * choice runs and it isn't sent. */
int cw_send_shown(void);
int cw_send_live(void);
/* Its click: the upload when there is none yet (the zip written for it first, with the dump if
 * `with_dump`; after Report, its zip as it is), then crash-report for the crash ID with the
 * title, the details (the error, the facts, the crash lines of the log), the note and the
 * signature, each on its thread (CW_SENDING; cw_poll). 0 when it can't start (CW_SEND_FAILED). */
int cw_send_click(const char *note, int with_dump);
void cw_send_done(int sent, int issue, const char *why);
/* The threads' ends, polled (Windows every 100 ms, Linux each pass of its loop): 0 nothing new,
 * CW_POLL_CHANGED a new state to draw, CW_POLL_REPORTED Report's upload ended (the platform
 * opens the issue). */
enum { CW_POLL_CHANGED = 1, CW_POLL_REPORTED = 2 };
int cw_poll(void);
/* The report's fields as cw_send_click sends them (cut to the endpoint's caps there). */
void cw_report_fields(const char *note, char *title, size_t title_most, char *details, size_t details_most, char *signature, size_t signature_most);

/* Sizes in DIPs, and those that follow the text (times the system's text size). */
static inline float cw_dip(float v) { return v * cw.scale; }
static inline float cw_tdip(float v) { return v * cw.scale * cw.text; }

/* The report's own parts: the strings, the error line (the record's, else the exit code), the
 * dump's check box, whether Windows blocked a file. */
void cw_prepare(const cw_report *r);
/* The headline: a crash's, a blocked file's, a failure's (cw_report.failure). */
const char *cw_headline(void);
/* The text under the headline: the error line (a failure's with what to do after it), or for a
 * blocked file what to do. */
const char *cw_cause_text(void);

/* The session's hang dumps for the report (`dumps`, `n` of them, oldest first, as the watcher
 * wrote them), in place: those gone (size 0) and the report's own dump (`primary`, its size
 * `primary_size`) left out, newest first, at most CW_HANG_DUMPS_MOST, each only while the dump
 * and they stay within cw_dump_most together. Their count. */
int cw_pick_hang_dumps(cw_dump *dumps, int n, const char *primary, uint64_t primary_size);
/* Whether the report has a dump to include: its own or a hang dump. */
int cw_has_dump(void);

void cw_format_size(uint64_t bytes, char *out, size_t most);
const char *cw_file_name(const char *path);
/* The details, one fact a line, in `language`. */
void cw_details_text(const cw_report *r, const cw_system *sys, int language, char *out, size_t most);

/* The layout at cw.scale and cw.text (the texts made through the canvas, earlier ones freed),
 * and the drawing of it with `look`, `offset` px down. */
void cw_lay_out(const cw_canvas *c);
void cw_release_layout(const cw_canvas *c);
void cw_draw(const cw_canvas *c, const cw_look *look, float offset);
/* A platform's own drawing over a part, after it is drawn (Linux: the selection, the note's text
 * and caret over C_CAUSE, C_DETAILS and C_NOTE); null for none. */
extern void (*cw_overlay)(int part, cw_box b);
/* The title bar a window manager draws, for the PNG: the icon, the title, the close glyph. */
void cw_draw_caption(const cw_canvas *c, float height);
/* The keyboard focus: 2 DIPs in the ink color, 2 DIPs out from the control. */
void cw_focus_ring(const cw_canvas *c, cw_box b, float radius);

/* ---- the zip and the issue ------------------------------------------------------------------- */

/* Files by UTF-8 path, each platform's (Windows: wide paths). */
FILE *cw_open(const char *path, const char *mode);
int cw_seek(FILE *f, uint64_t at);
uint64_t cw_file_size(FILE *f);

extern const uint64_t cw_zip_most;    /* GitHub takes attachments up to 25 MB */
extern const uint64_t cw_dump_most;   /* a larger dump (--crash-dumps full) can't fit */
extern const uint64_t cw_save_most;   /* the endpoint takes zips up to 1 GiB */

/* The save's name in the zip, as the endpoint takes it (printable ASCII: letters, digits, space
 * and ._()'+,- after a letter, digit or _, ending .sav), else "save.sav"; 0 when the file is no
 * ONI save (its header as SaveGame.GetHeader reads it) or too large. Its size in `size`. */
int cw_save_entry(const char *path, char *name, size_t most, uint64_t *size);

/* The zip at `path`: Player.log (a log over 32 MB cut to its first 4 MB and last 28 MB), the dump
 * and the session's hang dumps (newest first) if `with_dump`, the save (stored, as it is
 * compressed already) if `with_save`. With `most`, the zip for GitHub: each dump only if it fits
 * under `most` with what is in already, then the save only if it fits too. Its size in `written`, whether it holds the save in `saved` (may be null). */
int cw_write_zip(const char *path, int with_dump, int with_save, uint64_t most, uint64_t *written, int *saved);
/* Report's zip at `path` (cw.chip_path, cw.chip_size, cw.zip_save): everything for the upload,
 * the zip for GitHub otherwise; with the dump when cw.zip_dump. */
int cw_report_zip(const char *path, int for_upload);
/* OniMoono-crash-YYYYMMDD-hhmm.zip beside the log. */
void cw_zip_path(char *out, size_t most);

/* The new-issue URL on the crash form (.github/ISSUE_TEMPLATE/crash.yml), under 7,500
 * characters: the note cut short with "…". After an upload (cw.crash_id) its "zip" field says
 * so, with the crash ID; never a URL. */
void cw_issue_url(const char *note, char *url, size_t most);

/* ---- --crash-dialog-render ------------------------------------------------------------------- */

typedef struct
{
    const char *out, *zip_out, *log, *dump, *url_out, *note;
    int dark, details, reported;
    /* The clicks, in order (the test override only): 'u' --upload (Report on GitHub's upload),
     * 's' --send (Send without a GitHub account: the upload if none yet, then crash-report). */
    char clicks[8];
    int upload, send;             /* any --upload, any --send */
    int upload_state;             /* --upload-state: CW_UPLOADING, ... of Report, drawn from a sample ID */
    const char *save;             /* --save FILE: the report's save */
    const char *hang_dumps[CW_SESSION_DUMPS_MOST];   /* --hang-dump FILE...: the session's, oldest first */
    int hang_count;
    int send_state;               /* --send-state: CW_SENDING, ... drawn from a sample ID */
    float scale, text;
} cw_render_options;

/* `--crash-dialog-render OUT.png [--theme light|dark] [--scale S] [--sample gpu|managed|fastfail|blocked|sandbox|graphics|write]
 * [--language en|zh|ko|ru|de|pt|ja|fr|es] [--text-size 1-2.25] [--details-open] [--reported] [--zip OUT.zip --log FILE
 * [--dump FILE|none] [--hang-dump FILE]... [--save FILE] [--upload|--send]...] [--upload-state uploading|uploaded|failed]
 * [--send-state sending|sent|failed] [--url OUT.txt --note TEXT]` (UTF-8 arguments):
 * the options and the sample report (paths as `windows`' or Linux's), 0 when they are wrong.
 * --hang-dump: the session's hang dumps as the watcher gives them, oldest first. */
int cw_render_args(int argc, char **argv, int windows, cw_render_options *o, cw_report *r);
/* The state for a render: the sample's facts, the theme, scale and the rest set. */
void cw_render_state(const cw_render_options *o, const cw_report *r, int windows);
/* The clicks, after the zip is written, each waited for, and the state after them: --upload as
 * Report's (the crash ID reused after a send), --send as the link's. 0 when the upload isn't to
 * this machine (ONI_MOONO_CRASH_UPLOAD_URL): a render never posts elsewhere. */
int cw_render_clicks(const cw_render_options *o);

/* PNG of 8-bit RGBA rows (stride bytes apart) with our deflate; 0 on a failure. */
int cw_write_png(const char *path, const unsigned char *rgba, int width, int height, int stride);

#ifdef __cplusplus
}
#endif

#endif
