/* The Linux crash window's accessibility: its parts (crash_a11y.h, described by
 * crash_window_linux.c) as AT-SPI objects on the accessibility bus, for Orca and other assistive
 * technology (docs/research/crash-window-a11y.md).
 *
 * The system's libdbus by dlopen, nothing else. A thread finds the bus (AT_SPI_BUS_ADDRESS, else
 * the session bus's org.a11y.Bus, never an autolaunched session bus), waits for org.a11y.Status
 * to say assistive technology is on, connects, embeds the application with the registry, then
 * hands the connection to the window's thread and wakes it (an SDL event) whenever the bus has
 * something to read. Every request is answered on the window's thread (cw_ax_poll), where the
 * window's state lives; every change it draws is compared with what the bus last got
 * (cw_ax_sync) and sent as AT-SPI events. Any failure leaves the window as it was: no bus, no
 * library, a bus that doesn't answer, assistive technology off. */

#define _GNU_SOURCE
#include <dlfcn.h>
#include <fcntl.h>
#include <poll.h>
#include <pthread.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <time.h>
#include <unistd.h>
#include "crash_a11y.h"
#include "crash_window.h"

/* ---- libdbus, loaded ------------------------------------------------------------------------- */

typedef struct DBusConnection DBusConnection;
typedef struct DBusMessage DBusMessage;
typedef uint32_t dbus_bool_t;
/* DBusMessageIter and DBusError are filled by libdbus; these are larger than its (72 and 32 bytes). */
typedef struct { void *opaque[16]; } DBusMessageIter;
typedef struct { const char *name, *message; void *opaque[4]; } DBusError;

#define DBUS_FUNCTIONS(X) \
    X(void, dbus_error_init, (DBusError *e)) \
    X(void, dbus_error_free, (DBusError *e)) \
    X(DBusConnection *, dbus_connection_open_private, (const char *address, DBusError *e)) \
    X(dbus_bool_t, dbus_bus_register, (DBusConnection *c, DBusError *e)) \
    X(const char *, dbus_bus_get_unique_name, (DBusConnection *c)) \
    X(void, dbus_bus_add_match, (DBusConnection *c, const char *rule, DBusError *e)) \
    X(void, dbus_connection_set_exit_on_disconnect, (DBusConnection *c, dbus_bool_t exit)) \
    X(DBusMessage *, dbus_connection_send_with_reply_and_block, (DBusConnection *c, DBusMessage *m, int timeout, DBusError *e)) \
    X(dbus_bool_t, dbus_connection_send, (DBusConnection *c, DBusMessage *m, uint32_t *serial)) \
    X(void, dbus_connection_flush, (DBusConnection *c)) \
    X(dbus_bool_t, dbus_connection_read_write, (DBusConnection *c, int timeout)) \
    X(DBusMessage *, dbus_connection_pop_message, (DBusConnection *c)) \
    X(dbus_bool_t, dbus_connection_get_unix_fd, (DBusConnection *c, int *fd)) \
    X(dbus_bool_t, dbus_connection_get_is_connected, (DBusConnection *c)) \
    X(void, dbus_connection_close, (DBusConnection *c)) \
    X(void, dbus_connection_unref, (DBusConnection *c)) \
    X(DBusMessage *, dbus_message_new_method_call, (const char *dest, const char *path, const char *iface, const char *method)) \
    X(DBusMessage *, dbus_message_new_method_return, (DBusMessage *call)) \
    X(DBusMessage *, dbus_message_new_error, (DBusMessage *call, const char *name, const char *text)) \
    X(DBusMessage *, dbus_message_new_signal, (const char *path, const char *iface, const char *name)) \
    X(void, dbus_message_unref, (DBusMessage *m)) \
    X(int, dbus_message_get_type, (DBusMessage *m)) \
    X(const char *, dbus_message_get_path, (DBusMessage *m)) \
    X(const char *, dbus_message_get_interface, (DBusMessage *m)) \
    X(const char *, dbus_message_get_member, (DBusMessage *m)) \
    X(dbus_bool_t, dbus_message_get_no_reply, (DBusMessage *m)) \
    X(void, dbus_message_set_auto_start, (DBusMessage *m, dbus_bool_t start)) \
    X(dbus_bool_t, dbus_message_iter_init, (DBusMessage *m, DBusMessageIter *i)) \
    X(void, dbus_message_iter_init_append, (DBusMessage *m, DBusMessageIter *i)) \
    X(int, dbus_message_iter_get_arg_type, (DBusMessageIter *i)) \
    X(void, dbus_message_iter_get_basic, (DBusMessageIter *i, void *value)) \
    X(void, dbus_message_iter_recurse, (DBusMessageIter *i, DBusMessageIter *sub)) \
    X(dbus_bool_t, dbus_message_iter_next, (DBusMessageIter *i)) \
    X(dbus_bool_t, dbus_message_iter_append_basic, (DBusMessageIter *i, int type, const void *value)) \
    X(dbus_bool_t, dbus_message_iter_open_container, (DBusMessageIter *i, int type, const char *signature, DBusMessageIter *sub)) \
    X(dbus_bool_t, dbus_message_iter_close_container, (DBusMessageIter *i, DBusMessageIter *sub))

#define DECLARE(ret, name, params) static ret (*name) params;
DBUS_FUNCTIONS(DECLARE)
#undef DECLARE

enum { MSG_CALL = 1, MSG_RETURN = 2, MSG_ERROR = 3, MSG_SIGNAL = 4 };
#define T_BOOL 'b'
#define T_INT16 'n'
#define T_INT32 'i'
#define T_UINT32 'u'
#define T_DOUBLE 'd'
#define T_STRING 's'
#define T_PATH 'o'
#define T_ARRAY 'a'
#define T_VARIANT 'v'
#define T_STRUCT 'r'
#define T_ENTRY 'e'

static int load_dbus(void)
{
    void *lib = dlopen("libdbus-1.so.3", RTLD_NOW | RTLD_LOCAL);
    if (!lib) return 0;
    int ok = 1;
#define LOAD(ret, name, params) if (!(*(void **)&name = dlsym(lib, #name))) ok = 0;
    DBUS_FUNCTIONS(LOAD)
#undef LOAD
    return ok;
}

/* SDL, loaded by the window already (RTLD_GLOBAL): its position and focus, and the event that
 * wakes its loop. */
static int (*sdl_push_event)(void *event);
static uint32_t (*sdl_register_events)(int count);
static int (*sdl_window_position)(void *window, int *x, int *y);
static uint64_t (*sdl_window_flags)(void *window);
static int (*sdl_window_size)(void *window, int *w, int *h);
#define SDL_WINDOW_INPUT_FOCUS 0x200u

/* ---- AT-SPI's values ------------------------------------------------------------------------- */

enum { ROLE_CHECK_BOX = 7, ROLE_FRAME = 23, ROLE_LABEL = 29, ROLE_PUSH_BUTTON = 43, ROLE_TEXT = 61, ROLE_APPLICATION = 75, ROLE_HEADING = 83 };
enum
{
    ST_ACTIVE = 1, ST_CHECKED = 4, ST_DEFUNCT = 6, ST_EDITABLE = 7, ST_ENABLED = 8, ST_FOCUSABLE = 11, ST_FOCUSED = 12,
    ST_MULTI_LINE = 17, ST_SENSITIVE = 24, ST_SHOWING = 25, ST_VISIBLE = 30, ST_SELECTABLE_TEXT = 38, ST_IS_DEFAULT = 39, ST_CHECKABLE = 41
};
enum { COORDS_SCREEN = 0, COORDS_WINDOW = 1, COORDS_PARENT = 2 };
enum { LAYER_WIDGET = 3, LAYER_WINDOW = 7 };

#define ATSPI "org.a11y.atspi."
#define ROOT_PATH "/org/a11y/atspi/accessible/root"
#define NULL_PATH "/org/a11y/atspi/null"
#define CACHE_PATH "/org/a11y/atspi/cache"
#define FRAME_PATH "/org/oni_moono/crash/frame"
#define PART_PATH "/org/oni_moono/crash/part"

/* ---- state ----------------------------------------------------------------------------------- */

#define PARTS_MOST 16
#define TEXT_MOST 12288

static const cw_ax_host *host;
static void *window;
static DBusConnection *bus;              /* the accessibility bus, the window's thread's once active */
static volatile int active;              /* set by the thread once registered */
static char unique[256];                 /* our name on it */
static char desktop_name[256] = "org.a11y.atspi.Registry", desktop_path[256] = ROOT_PATH;
static int32_t app_id;
static pthread_t thread;
static int thread_started;
static int stop_pipe[2] = { -1, -1 }, ack_pipe[2] = { -1, -1 };
static volatile int waiting;             /* the thread woke the window and waits for its answer */
static uint32_t wake_type;

/* What the bus was last told of each part, for the events. */
typedef struct
{
    int role, enabled, focused, checked, caret;
    char title[1300];
    char *value;
} sent_part;
static sent_part sent[PARTS_MOST];
static int sent_active_window = -1, synced;

/* Objects: the application, the frame (the window), each part. */
enum { OBJ_CACHE = -5, NO_REF = -4, OBJ_NONE = -3, OBJ_APP = -2, OBJ_FRAME = -1 };

static int part_count(void) { return host->count < PARTS_MOST ? host->count : PARTS_MOST; }

static void describe(int part, cw_ax_part *p)
{
    memset(p, 0, sizeof *p);
    host->describe(part, p);
    if (!p->title) p->title = "";
    if (!p->value) p->value = "";
}

static int shown(int part)
{
    cw_ax_part p;
    describe(part, &p);
    return p.role != CW_AX_NONE;
}

static int object_of(const char *path)
{
    if (!path) return OBJ_NONE;
    if (strcmp(path, CACHE_PATH) == 0) return OBJ_CACHE;
    if (strcmp(path, ROOT_PATH) == 0) return OBJ_APP;
    if (strcmp(path, FRAME_PATH) == 0) return OBJ_FRAME;
    size_t n = strlen(PART_PATH);
    if (strncmp(path, PART_PATH, n) == 0 && path[n] >= '0' && path[n] <= '9')
    {
        int part = atoi(path + n);
        if (part < part_count()) return part;
    }
    return OBJ_NONE;
}

static void path_of(int obj, char *out, size_t most)
{
    if (obj == OBJ_APP) snprintf(out, most, ROOT_PATH);
    else if (obj == OBJ_FRAME) snprintf(out, most, FRAME_PATH);
    else snprintf(out, most, PART_PATH "%d", obj);
}

/* ---- text ------------------------------------------------------------------------------------ */

/* Valid UTF-8 only (libdbus aborts on anything else): each bad byte as '?'. */
static void clean_utf8(const char *s, char *out, size_t most)
{
    size_t o = 0;
    const unsigned char *p = (const unsigned char *)s;
    while (*p && o + 5 < most)
    {
        int n = p[0] < 0x80 ? 1 : (p[0] & 0xE0) == 0xC0 && p[0] >= 0xC2 ? 2 : (p[0] & 0xF0) == 0xE0 ? 3 : (p[0] & 0xF8) == 0xF0 && p[0] <= 0xF4 ? 4 : 0;
        int ok = n > 0;
        for (int k = 1; k < n && ok; k++) ok = (p[k] & 0xC0) == 0x80;
        if (ok && n == 3)
        {
            uint32_t c = (uint32_t)(p[0] & 0x0F) << 12 | (uint32_t)(p[1] & 0x3F) << 6 | (p[2] & 0x3F);
            ok = c >= 0x800 && (c < 0xD800 || c > 0xDFFF);
        }
        if (ok && n == 4)
        {
            uint32_t c = (uint32_t)(p[0] & 0x07) << 18 | (uint32_t)(p[1] & 0x3F) << 12;
            ok = c >= 0x10000 && c <= 0x10FFFF;
        }
        if (!ok) { out[o++] = '?'; p++; continue; }
        memcpy(out + o, p, (size_t)n);
        o += (size_t)n;
        p += n;
    }
    out[o] = 0;
}

/* Characters (code points) in the first `bytes` bytes, and the byte offset of character `chars`. */
static int chars_in(const char *s, int bytes)
{
    int n = 0;
    for (int i = 0; i < bytes && s[i]; i++) n += ((unsigned char)s[i] & 0xC0) != 0x80;
    return n;
}

static int byte_at(const char *s, int chars)
{
    int i = 0, n = 0;
    if (chars <= 0) return 0;
    for (; s[i]; i++)
        if (((unsigned char)s[i] & 0xC0) != 0x80 && n++ == chars) return i;
    return i;
}

static int is_space(char c) { return c == ' ' || c == '\n' || c == '\t'; }

/* The unit of `granularity` (0 char, 1 word, 2 sentence, 3 line, 4 paragraph: lines and sentences
 * are the text's own lines here) around byte `at`, as byte offsets. */
static void unit_at(const char *s, int at, int granularity, int *start, int *end)
{
    int n = (int)strlen(s);
    if (at > n) at = n;
    if (at < 0) at = 0;
    if (granularity == 0)
    {
        *start = at;
        *end = at < n ? byte_at(s + at, 1) + at : n;
        return;
    }
    if (granularity == 1)
    {
        /* a word and the white space after it */
        int a = at;
        while (a > 0 && is_space(s[a]) && !is_space(s[a - 1])) a--;
        while (a > 0 && !is_space(s[a - 1])) a--;
        while (a > 0 && is_space(s[a]) && is_space(s[a - 1])) a--;
        int e = a;
        while (e < n && !is_space(s[e])) e++;
        while (e < n && is_space(s[e])) e++;
        *start = a;
        *end = e;
        return;
    }
    int a = at, e = at;
    while (a > 0 && s[a - 1] != '\n') a--;
    while (e < n && s[e] != '\n') e++;
    if (e < n) e++;
    *start = a;
    *end = e;
}

/* ---- messages -------------------------------------------------------------------------------- */

static void add_string(DBusMessageIter *i, const char *s)
{
    static char clean[TEXT_MOST + 8];
    clean_utf8(s ? s : "", clean, sizeof clean);
    const char *p = clean;
    dbus_message_iter_append_basic(i, T_STRING, &p);
}

static void add_path(DBusMessageIter *i, const char *path)
{
    dbus_message_iter_append_basic(i, T_PATH, &path);
}

static void add_int(DBusMessageIter *i, int32_t v) { dbus_message_iter_append_basic(i, T_INT32, &v); }
static void add_uint(DBusMessageIter *i, uint32_t v) { dbus_message_iter_append_basic(i, T_UINT32, &v); }
static void add_bool(DBusMessageIter *i, int v) { dbus_bool_t b = v != 0; dbus_message_iter_append_basic(i, T_BOOL, &b); }

/* (so): an object's reference; a null one for none. */
static void add_ref(DBusMessageIter *i, int obj)
{
    DBusMessageIter s;
    char path[64];
    dbus_message_iter_open_container(i, T_STRUCT, NULL, &s);
    if (obj == OBJ_NONE) { add_string(&s, ""); add_path(&s, NULL_PATH); }
    else { add_string(&s, unique); path_of(obj, path, sizeof path); add_path(&s, path); }
    dbus_message_iter_close_container(i, &s);
}

static void add_desktop_ref(DBusMessageIter *i)
{
    DBusMessageIter s;
    dbus_message_iter_open_container(i, T_STRUCT, NULL, &s);
    add_string(&s, desktop_name);
    add_path(&s, desktop_path);
    dbus_message_iter_close_container(i, &s);
}

static void add_box(DBusMessageIter *i, int x, int y, int w, int h)
{
    DBusMessageIter s;
    dbus_message_iter_open_container(i, T_STRUCT, NULL, &s);
    add_int(&s, x); add_int(&s, y); add_int(&s, w); add_int(&s, h);
    dbus_message_iter_close_container(i, &s);
}

static void add_empty_dict(DBusMessageIter *i, const char *entry)
{
    DBusMessageIter a;
    dbus_message_iter_open_container(i, T_ARRAY, entry, &a);
    dbus_message_iter_close_container(i, &a);
}

static int arg_int(DBusMessage *m, int index, int32_t *out)
{
    DBusMessageIter i;
    if (!dbus_message_iter_init(m, &i)) return 0;
    for (int k = 0; k < index; k++) if (!dbus_message_iter_next(&i)) return 0;
    int t = dbus_message_iter_get_arg_type(&i);
    if (t != T_INT32 && t != T_UINT32) return 0;
    dbus_message_iter_get_basic(&i, out);
    return 1;
}

static int arg_string(DBusMessage *m, int index, const char **out)
{
    DBusMessageIter i;
    if (!dbus_message_iter_init(m, &i)) return 0;
    for (int k = 0; k < index; k++) if (!dbus_message_iter_next(&i)) return 0;
    if (dbus_message_iter_get_arg_type(&i) != T_STRING) return 0;
    dbus_message_iter_get_basic(&i, out);
    return 1;
}

static void send_and_free(DBusMessage *m)
{
    if (!m) return;
    dbus_connection_send(bus, m, NULL);
    dbus_message_unref(m);
}

/* ---- objects --------------------------------------------------------------------------------- */

static int role_of(int obj, const cw_ax_part *p)
{
    if (obj == OBJ_APP) return ROLE_APPLICATION;
    if (obj == OBJ_FRAME) return ROLE_FRAME;
    switch (p->role)
    {
    case CW_AX_TEXT: return obj == C_HEAD ? ROLE_HEADING : ROLE_LABEL;
    case CW_AX_BUTTON: return ROLE_PUSH_BUTTON;
    case CW_AX_CHECK: return ROLE_CHECK_BOX;
    case CW_AX_AREA: return ROLE_TEXT;
    default: return ROLE_LABEL;
    }
}

static const char *role_name(int role)
{
    switch (role)
    {
    case ROLE_APPLICATION: return "application";
    case ROLE_FRAME: return "frame";
    case ROLE_HEADING: return "heading";
    case ROLE_PUSH_BUTTON: return "push button";
    case ROLE_CHECK_BOX: return "check box";
    case ROLE_TEXT: return "text";
    default: return "label";
    }
}

static const char *name_of(int obj, const cw_ax_part *p)
{
    if (obj == OBJ_APP) return "Moono";
    if (obj == OBJ_FRAME) return cw_title;
    return p->role == CW_AX_TEXT ? p->value : p->title;
}

/* The text of the Text interface: the static texts' and the note's. */
static int has_text(const cw_ax_part *p) { return p->role == CW_AX_TEXT || p->role == CW_AX_AREA; }
static int has_action(const cw_ax_part *p) { return p->role == CW_AX_BUTTON || p->role == CW_AX_CHECK; }

static void states_of(int obj, const cw_ax_part *p, uint32_t s[2])
{
    s[0] = s[1] = 0;
#define SET(b) (s[(b) / 32] |= 1u << ((b) % 32))
    if (obj == OBJ_APP) return;
    if (obj == OBJ_FRAME)
    {
        SET(ST_ENABLED); SET(ST_SENSITIVE); SET(ST_SHOWING); SET(ST_VISIBLE);
        if (sdl_window_flags && (sdl_window_flags(window) & SDL_WINDOW_INPUT_FOCUS)) SET(ST_ACTIVE);
        return;
    }
    if (p->role == CW_AX_NONE) { SET(ST_DEFUNCT); return; }
    SET(ST_SHOWING); SET(ST_VISIBLE);
    if (p->enabled) { SET(ST_ENABLED); SET(ST_SENSITIVE); }
    if (p->focusable) SET(ST_FOCUSABLE);
    if (p->focused) SET(ST_FOCUSED);
    if (p->role == CW_AX_CHECK) { SET(ST_CHECKABLE); if (p->checked) SET(ST_CHECKED); }
    if (p->role == CW_AX_AREA) { SET(ST_EDITABLE); SET(ST_MULTI_LINE); SET(ST_SELECTABLE_TEXT); }
    if (p->role == CW_AX_TEXT && p->focusable) SET(ST_SELECTABLE_TEXT);
    if (obj == C_REPORT) SET(ST_IS_DEFAULT);
#undef SET
}

/* The window's position on the screen, in SDL's (logical) coordinates. */
static void window_origin(int *x, int *y)
{
    *x = *y = 0;
    if (sdl_window_position) sdl_window_position(window, x, y);
}

/* An object's box in `coords`: the frame's the window's size. */
static void extents_of(int obj, const cw_ax_part *p, int coords, int *x, int *y, int *w, int *h)
{
    int ox = 0, oy = 0;
    if (coords == COORDS_SCREEN) window_origin(&ox, &oy);
    if (obj == OBJ_FRAME)
    {
        *x = ox;
        *y = oy;
        *w = *h = 0;
        if (sdl_window_size) sdl_window_size(window, w, h);
        return;
    }
    if (obj == OBJ_APP || p->role == CW_AX_NONE) { *x = *y = *w = *h = 0; return; }
    *x = (int)p->l + ox;
    *y = (int)p->t + oy;
    *w = (int)(p->r - p->l + 0.5f);
    *h = (int)(p->b - p->t + 0.5f);
}

/* The frame's children: the parts shown, in order. */
static int child_count(void)
{
    int n = 0;
    for (int i = 0; i < part_count(); i++) n += shown(i);
    return n;
}

static int child_at(int index)
{
    for (int i = 0; i < part_count(); i++)
        if (shown(i) && index-- == 0) return i;
    return OBJ_NONE;
}

static int index_of(int part)
{
    int n = 0;
    for (int i = 0; i < part && i < part_count(); i++) n += shown(i);
    return n;
}

/* ---- properties ------------------------------------------------------------------------------ */

/* Appends property `name` of `iface` as a variant; 0 when there is none. */
static int add_property(DBusMessageIter *i, int obj, const cw_ax_part *p, const char *iface, const char *name)
{
    DBusMessageIter v;
    const char *sig = NULL;
    if (strcmp(iface, ATSPI "Accessible") == 0)
    {
        if (!strcmp(name, "Name") || !strcmp(name, "Description") || !strcmp(name, "Locale") || !strcmp(name, "AccessibleId") || !strcmp(name, "HelpText")) sig = "s";
        else if (!strcmp(name, "Parent")) sig = "(so)";
        else if (!strcmp(name, "ChildCount")) sig = "i";
        if (!sig) return 0;
        dbus_message_iter_open_container(i, T_VARIANT, sig, &v);
        if (!strcmp(name, "Name")) add_string(&v, name_of(obj, p));
        else if (!strcmp(name, "Locale")) add_string(&v, "");
        else if (!strcmp(name, "AccessibleId"))
        {
            char id[32];
            snprintf(id, sizeof id, obj == OBJ_APP ? "app" : obj == OBJ_FRAME ? "window" : "part%d", obj);
            add_string(&v, id);
        }
        else if (sig[0] == 's') add_string(&v, "");
        else if (!strcmp(name, "Parent"))
        {
            if (obj == OBJ_APP) add_desktop_ref(&v);
            else add_ref(&v, obj == OBJ_FRAME ? OBJ_APP : OBJ_FRAME);
        }
        else add_int(&v, obj == OBJ_APP ? 1 : obj == OBJ_FRAME ? child_count() : 0);
    }
    else if (strcmp(iface, ATSPI "Application") == 0 && obj == OBJ_APP)
    {
        if (!strcmp(name, "ToolkitName") || !strcmp(name, "Version") || !strcmp(name, "AtspiVersion")) sig = "s";
        else if (!strcmp(name, "Id")) sig = "i";
        if (!sig) return 0;
        dbus_message_iter_open_container(i, T_VARIANT, sig, &v);
        if (!strcmp(name, "ToolkitName")) add_string(&v, "Moono");
        else if (!strcmp(name, "Version")) add_string(&v, "1");
        else if (!strcmp(name, "AtspiVersion")) add_string(&v, "2.1");
        else add_int(&v, app_id);
    }
    else if (strcmp(iface, ATSPI "Text") == 0 && obj >= 0 && has_text(p))
    {
        if (strcmp(name, "CharacterCount") && strcmp(name, "CaretOffset")) return 0;
        dbus_message_iter_open_container(i, T_VARIANT, "i", &v);
        if (!strcmp(name, "CharacterCount")) add_int(&v, chars_in(p->value, (int)strlen(p->value)));
        else add_int(&v, p->role == CW_AX_AREA && p->focused ? chars_in(p->value, p->caret) : 0);
    }
    else if (strcmp(iface, ATSPI "Action") == 0 && obj >= 0 && has_action(p))
    {
        if (strcmp(name, "NActions")) return 0;
        dbus_message_iter_open_container(i, T_VARIANT, "i", &v);
        add_int(&v, 1);
    }
    else return 0;
    dbus_message_iter_close_container(i, &v);
    return 1;
}

static const char *const all_properties[][2] = {
    { ATSPI "Accessible", "Name" }, { ATSPI "Accessible", "Description" }, { ATSPI "Accessible", "Parent" },
    { ATSPI "Accessible", "ChildCount" }, { ATSPI "Accessible", "Locale" }, { ATSPI "Accessible", "AccessibleId" },
    { ATSPI "Accessible", "HelpText" }, { ATSPI "Application", "ToolkitName" }, { ATSPI "Application", "Version" },
    { ATSPI "Application", "AtspiVersion" }, { ATSPI "Application", "Id" }, { ATSPI "Text", "CharacterCount" },
    { ATSPI "Text", "CaretOffset" }, { ATSPI "Action", "NActions" },
};

/* ---- requests -------------------------------------------------------------------------------- */

static int is(const char *a, const char *b) { return a && strcmp(a, b) == 0; }

static DBusMessage *error_reply(DBusMessage *m, const char *name)
{
    return dbus_message_new_error(m, name, "not supported");
}

/* After the reply is sent: what an action does (it may close the window). */
static int pending_press = -1, pending_focus = -1, pending_value_part = -1, pending_select = -1, pending_from, pending_to;
static char pending_value[TEXT_MOST];

static DBusMessage *answer(DBusMessage *m)
{
    const char *iface = dbus_message_get_interface(m), *member = dbus_message_get_member(m);
    int obj = object_of(dbus_message_get_path(m));
    if (obj == OBJ_NONE) return dbus_message_new_error(m, "org.freedesktop.DBus.Error.UnknownObject", "no such object");
    cw_ax_part p;
    memset(&p, 0, sizeof p);
    p.title = p.value = "";
    if (obj >= 0) describe(obj, &p);
    DBusMessage *r = dbus_message_new_method_return(m);
    if (!r) return NULL;
    DBusMessageIter i, a, s;
    dbus_message_iter_init_append(r, &i);
    /* libatspi's first look: the whole tree at once. None: it asks each object instead. */
    if (obj == OBJ_CACHE)
    {
        if (is(iface, ATSPI "Cache") && is(member, "GetItems"))
        {
            add_empty_dict(&i, "((so)(so)(so)iiassusau)");
            return r;
        }
        goto unknown;
    }
    int32_t n1 = 0, n2 = 0, n3 = 0;
    const char *str = NULL;

    if (is(iface, "org.freedesktop.DBus.Properties"))
    {
        const char *pi = NULL, *pn = NULL;
        if (is(member, "Get") && arg_string(m, 0, &pi) && arg_string(m, 1, &pn))
        {
            if (add_property(&i, obj, &p, pi, pn)) return r;
        }
        else if (is(member, "GetAll") && arg_string(m, 0, &pi))
        {
            dbus_message_iter_open_container(&i, T_ARRAY, "{sv}", &a);
            for (size_t k = 0; k < sizeof all_properties / sizeof all_properties[0]; k++)
            {
                if (strcmp(all_properties[k][0], pi)) continue;
                /* only those this object has */
                DBusMessage *probe = dbus_message_new_method_return(m);
                DBusMessageIter pi_iter;
                dbus_message_iter_init_append(probe, &pi_iter);
                int has = add_property(&pi_iter, obj, &p, pi, all_properties[k][1]);
                dbus_message_unref(probe);
                if (!has) continue;
                dbus_message_iter_open_container(&a, T_ENTRY, NULL, &s);
                add_string(&s, all_properties[k][1]);
                add_property(&s, obj, &p, pi, all_properties[k][1]);
                dbus_message_iter_close_container(&a, &s);
            }
            dbus_message_iter_close_container(&i, &a);
            return r;
        }
        else if (is(member, "Set"))
        {
            /* the registry sets the application's Id */
            DBusMessageIter it, v;
            if (obj == OBJ_APP && arg_string(m, 1, &pn) && is(pn, "Id") && dbus_message_iter_init(m, &it) && dbus_message_iter_next(&it) && dbus_message_iter_next(&it)
                && dbus_message_iter_get_arg_type(&it) == T_VARIANT)
            {
                dbus_message_iter_recurse(&it, &v);
                if (dbus_message_iter_get_arg_type(&v) == T_INT32) dbus_message_iter_get_basic(&v, &app_id);
            }
            return r;
        }
        dbus_message_unref(r);
        return dbus_message_new_error(m, "org.freedesktop.DBus.Error.UnknownProperty", "no such property");
    }
    if (is(iface, "org.freedesktop.DBus.Introspectable") && is(member, "Introspect"))
    {
        add_string(&i, "<node><interface name=\"org.a11y.atspi.Accessible\"/><interface name=\"org.a11y.atspi.Component\"/></node>");
        return r;
    }
    if (is(iface, "org.freedesktop.DBus.Peer") && is(member, "Ping")) return r;

    if (is(iface, ATSPI "Accessible"))
    {
        if (is(member, "GetChildAtIndex") && arg_int(m, 0, &n1))
            add_ref(&i, obj == OBJ_APP ? (n1 == 0 ? OBJ_FRAME : OBJ_NONE) : obj == OBJ_FRAME ? child_at(n1) : OBJ_NONE);
        else if (is(member, "GetChildren"))
        {
            dbus_message_iter_open_container(&i, T_ARRAY, "(so)", &a);
            if (obj == OBJ_APP) add_ref(&a, OBJ_FRAME);
            else if (obj == OBJ_FRAME)
                for (int k = 0; k < part_count(); k++) if (shown(k)) add_ref(&a, k);
            dbus_message_iter_close_container(&i, &a);
        }
        else if (is(member, "GetIndexInParent")) add_int(&i, obj == OBJ_APP ? -1 : obj == OBJ_FRAME ? 0 : index_of(obj));
        else if (is(member, "GetRelationSet")) add_empty_dict(&i, "(ua(so))");
        else if (is(member, "GetRole")) add_uint(&i, (uint32_t)role_of(obj, &p));
        else if (is(member, "GetRoleName") || is(member, "GetLocalizedRoleName")) add_string(&i, role_name(role_of(obj, &p)));
        else if (is(member, "GetState"))
        {
            uint32_t st[2];
            states_of(obj, &p, st);
            dbus_message_iter_open_container(&i, T_ARRAY, "u", &a);
            add_uint(&a, st[0]);
            add_uint(&a, st[1]);
            dbus_message_iter_close_container(&i, &a);
        }
        else if (is(member, "GetAttributes"))
        {
            dbus_message_iter_open_container(&i, T_ARRAY, "{ss}", &a);
            if (obj == C_HEAD)
            {
                dbus_message_iter_open_container(&a, T_ENTRY, NULL, &s);
                add_string(&s, "level");
                add_string(&s, "1");
                dbus_message_iter_close_container(&a, &s);
            }
            dbus_message_iter_close_container(&i, &a);
        }
        else if (is(member, "GetApplication")) add_ref(&i, OBJ_APP);
        else if (is(member, "GetInterfaces"))
        {
            dbus_message_iter_open_container(&i, T_ARRAY, "s", &a);
            add_string(&a, ATSPI "Accessible");
            if (obj == OBJ_APP) add_string(&a, ATSPI "Application");
            else add_string(&a, ATSPI "Component");
            if (obj >= 0 && has_text(&p)) add_string(&a, ATSPI "Text");
            if (obj >= 0 && p.role == CW_AX_AREA) add_string(&a, ATSPI "EditableText");
            if (obj >= 0 && has_action(&p)) add_string(&a, ATSPI "Action");
            dbus_message_iter_close_container(&i, &a);
        }
        else goto unknown;
        return r;
    }
    if (is(iface, ATSPI "Application") && obj == OBJ_APP)
    {
        if (is(member, "GetLocale")) add_string(&i, "");
        else if (is(member, "RegisterEventListener") || is(member, "DeregisterEventListener")) { }
        else goto unknown;
        return r;
    }
    if (is(iface, ATSPI "Component") && obj != OBJ_APP)
    {
        int x, y, w, h;
        if (is(member, "GetExtents") && arg_int(m, 0, &n1)) { extents_of(obj, &p, n1, &x, &y, &w, &h); add_box(&i, x, y, w, h); }
        else if (is(member, "GetPosition") && arg_int(m, 0, &n1)) { extents_of(obj, &p, n1, &x, &y, &w, &h); add_int(&i, x); add_int(&i, y); }
        else if (is(member, "GetSize")) { extents_of(obj, &p, COORDS_WINDOW, &x, &y, &w, &h); add_int(&i, w); add_int(&i, h); }
        else if ((is(member, "Contains") || is(member, "GetAccessibleAtPoint")) && arg_int(m, 0, &n1) && arg_int(m, 1, &n2) && arg_int(m, 2, &n3))
        {
            int found = OBJ_NONE;
            if (obj == OBJ_FRAME)
                for (int k = part_count() - 1; k >= 0 && found == OBJ_NONE; k--)
                {
                    cw_ax_part q;
                    describe(k, &q);
                    if (q.role == CW_AX_NONE) continue;
                    extents_of(k, &q, n3, &x, &y, &w, &h);
                    if (n1 >= x && n1 < x + w && n2 >= y && n2 < y + h) found = k;
                }
            extents_of(obj, &p, n3, &x, &y, &w, &h);
            int inside = n1 >= x && n1 < x + w && n2 >= y && n2 < y + h;
            if (is(member, "Contains")) add_bool(&i, inside);
            else add_ref(&i, found);
        }
        else if (is(member, "GetLayer")) add_uint(&i, obj == OBJ_FRAME ? LAYER_WINDOW : LAYER_WIDGET);
        else if (is(member, "GetMDIZOrder")) { int16_t z = 0; dbus_message_iter_append_basic(&i, T_INT16, &z); }
        else if (is(member, "GrabFocus"))
        {
            add_bool(&i, obj >= 0 && p.focusable);
            if (obj >= 0 && p.focusable) pending_focus = obj;
        }
        else if (is(member, "GetAlpha")) { double one = 1; dbus_message_iter_append_basic(&i, T_DOUBLE, &one); }
        else if (is(member, "ScrollTo") || is(member, "ScrollToPoint") || is(member, "SetExtents") || is(member, "SetPosition") || is(member, "SetSize")) add_bool(&i, 0);
        else goto unknown;
        return r;
    }
    if (is(iface, ATSPI "Action") && obj >= 0 && has_action(&p))
    {
        if (is(member, "GetName") || is(member, "GetLocalizedName")) add_string(&i, "click");
        else if (is(member, "GetDescription") || is(member, "GetKeyBinding")) add_string(&i, "");
        else if (is(member, "GetActions"))
        {
            dbus_message_iter_open_container(&i, T_ARRAY, "(sss)", &a);
            dbus_message_iter_open_container(&a, T_STRUCT, NULL, &s);
            add_string(&s, "click"); add_string(&s, ""); add_string(&s, "");
            dbus_message_iter_close_container(&a, &s);
            dbus_message_iter_close_container(&i, &a);
        }
        else if (is(member, "DoAction") && arg_int(m, 0, &n1))
        {
            int ok = n1 == 0 && p.enabled;
            add_bool(&i, ok);
            if (ok) pending_press = obj;
        }
        else goto unknown;
        return r;
    }
    if (is(iface, ATSPI "Text") && obj >= 0 && has_text(&p))
    {
        const char *t = p.value;
        int count = chars_in(t, (int)strlen(t));
        if (is(member, "GetText") && arg_int(m, 0, &n1) && arg_int(m, 1, &n2))
        {
            static char part[TEXT_MOST];
            if (n2 < 0 || n2 > count) n2 = count;
            if (n1 < 0) n1 = 0;
            if (n1 > n2) n1 = n2;
            int a0 = byte_at(t, n1), b0 = byte_at(t, n2);
            snprintf(part, sizeof part, "%.*s", b0 - a0, t + a0);
            add_string(&i, part);
        }
        else if ((is(member, "GetStringAtOffset") || is(member, "GetTextAtOffset") || is(member, "GetTextBeforeOffset") || is(member, "GetTextAfterOffset"))
                 && arg_int(m, 0, &n1) && arg_int(m, 1, &n2))
        {
            /* boundaries (0 char, 1-2 word, 3-4 sentence, 5-6 line) as granularities */
            int granularity = is(member, "GetStringAtOffset") ? n2 : n2 == 0 ? 0 : n2 <= 2 ? 1 : n2 <= 4 ? 2 : 3;
            int at = byte_at(t, n1 < 0 ? 0 : n1), s0, e0, len = (int)strlen(t);
            unit_at(t, at, granularity, &s0, &e0);
            if (is(member, "GetTextBeforeOffset")) { if (s0 > 0) unit_at(t, s0 - 1, granularity, &s0, &e0); else e0 = s0; }
            if (is(member, "GetTextAfterOffset")) { if (e0 < len) unit_at(t, e0, granularity, &s0, &e0); else s0 = e0; }
            static char part[TEXT_MOST];
            snprintf(part, sizeof part, "%.*s", e0 - s0, t + s0);
            add_string(&i, part);
            add_int(&i, chars_in(t, s0));
            add_int(&i, chars_in(t, e0));
        }
        else if (is(member, "GetCharacterAtOffset") && arg_int(m, 0, &n1))
        {
            int at = byte_at(t, n1);
            const unsigned char *c = (const unsigned char *)t + at;
            int32_t code = !c[0] ? 0 : c[0] < 0x80 ? c[0] : (c[0] & 0xE0) == 0xC0 ? (c[0] & 0x1F) << 6 | (c[1] & 0x3F)
                : (c[0] & 0xF0) == 0xE0 ? (c[0] & 0x0F) << 12 | (c[1] & 0x3F) << 6 | (c[2] & 0x3F)
                : (c[0] & 0x07) << 18 | (c[1] & 0x3F) << 12 | (c[2] & 0x3F) << 6 | (c[3] & 0x3F);
            add_int(&i, code);
        }
        else if (p.role == CW_AX_AREA && host->select && is(member, "SetCaretOffset") && arg_int(m, 0, &n1))
        {
            pending_from = pending_to = byte_at(t, n1);
            pending_select = obj;
            add_bool(&i, 1);
        }
        else if (p.role == CW_AX_AREA && host->select && (is(member, "AddSelection") || is(member, "SetSelection")) && arg_int(m, 0, &n1) && arg_int(m, 1, &n2)
                 && (is(member, "AddSelection") || arg_int(m, 2, &n3)))
        {
            int from = is(member, "AddSelection") ? n1 : n2, to = is(member, "AddSelection") ? n2 : n3;
            pending_from = byte_at(t, from);
            pending_to = byte_at(t, to);
            pending_select = obj;
            add_bool(&i, 1);
        }
        else if (p.role == CW_AX_AREA && host->select && is(member, "RemoveSelection"))
        {
            pending_from = pending_to = p.caret;
            pending_select = obj;
            add_bool(&i, 1);
        }
        else if (is(member, "SetCaretOffset") || is(member, "AddSelection") || is(member, "RemoveSelection") || is(member, "SetSelection")
                 || is(member, "ScrollSubstringTo") || is(member, "ScrollSubstringToPoint")) add_bool(&i, 0);
        else if (is(member, "GetNSelections")) add_int(&i, p.role == CW_AX_AREA && p.focused && p.sel_from != p.sel_to);
        else if (is(member, "GetSelection"))
        {
            int any = p.role == CW_AX_AREA && p.focused && p.sel_from != p.sel_to;
            add_int(&i, any ? chars_in(t, p.sel_from) : 0);
            add_int(&i, any ? chars_in(t, p.sel_to) : 0);
        }
        else if (is(member, "GetAttributeValue")) add_string(&i, "");
        else if (is(member, "GetAttributes") || is(member, "GetAttributeRun"))
        {
            add_empty_dict(&i, "{ss}");
            add_int(&i, 0);
            add_int(&i, count);
        }
        else if (is(member, "GetDefaultAttributes") || is(member, "GetDefaultAttributeSet")) add_empty_dict(&i, "{ss}");
        else if ((is(member, "GetCharacterExtents") && arg_int(m, 1, &n3)) || (is(member, "GetRangeExtents") && arg_int(m, 2, &n3)))
        {
            /* the text's box: the drawn lines are the window's own */
            int x, y, w, h;
            extents_of(obj, &p, n3, &x, &y, &w, &h);
            add_int(&i, x); add_int(&i, y); add_int(&i, w); add_int(&i, h);
        }
        else if (is(member, "GetOffsetAtPoint")) add_int(&i, -1);
        else if (is(member, "GetBoundedRanges")) add_empty_dict(&i, "(iisv)");
        else goto unknown;
        return r;
    }
    if (is(iface, ATSPI "EditableText") && obj >= 0 && p.role == CW_AX_AREA)
    {
        const char *t = p.value;
        int len = (int)strlen(t);
        if (is(member, "SetTextContents") && arg_string(m, 0, &str))
        {
            clean_utf8(str, pending_value, sizeof pending_value);
            pending_value_part = obj;
            add_bool(&i, 1);
        }
        else if (is(member, "InsertText") && arg_int(m, 0, &n1) && arg_string(m, 1, &str) && arg_int(m, 2, &n2))
        {
            int at = byte_at(t, n1), take = byte_at(str, n2 < 0 ? 0 : n2);
            if (at > len) at = len;
            static char joined[TEXT_MOST];
            snprintf(joined, sizeof joined, "%.*s%.*s%s", at, t, take, str, t + at);
            clean_utf8(joined, pending_value, sizeof pending_value);
            pending_value_part = obj;
            add_bool(&i, 1);
        }
        else if ((is(member, "DeleteText") || is(member, "CutText")) && arg_int(m, 0, &n1) && arg_int(m, 1, &n2))
        {
            int a0 = byte_at(t, n1), b0 = byte_at(t, n2);
            if (b0 < a0) b0 = a0;
            static char joined[TEXT_MOST];
            snprintf(joined, sizeof joined, "%.*s%s", a0, t, t + b0);
            snprintf(pending_value, sizeof pending_value, "%s", joined);
            pending_value_part = obj;
            add_bool(&i, 1);
        }
        else if (is(member, "CopyText")) { }
        else if (is(member, "PasteText")) add_bool(&i, 0);
        else goto unknown;
        return r;
    }
unknown:
    dbus_message_unref(r);
    return error_reply(m, "org.freedesktop.DBus.Error.UnknownMethod");
}

/* ---- events ---------------------------------------------------------------------------------- */

/* org.a11y.atspi.Event.KIND.MEMBER from `obj`: (minor, detail1, detail2, any_data, properties).
 * `ref` >= OBJ_APP: any_data is that object's reference, else `text` (a string) or 0. */
static void emit(int obj, const char *kind, const char *member, const char *minor, int d1, int d2, int ref, const char *text)
{
    char path[64], iface[64];
    path_of(obj, path, sizeof path);
    snprintf(iface, sizeof iface, ATSPI "Event.%s", kind);
    DBusMessage *m = dbus_message_new_signal(path, iface, member);
    if (!m) return;
    DBusMessageIter i, v;
    dbus_message_iter_init_append(m, &i);
    add_string(&i, minor);
    add_int(&i, d1);
    add_int(&i, d2);
    if (ref >= OBJ_APP)
    {
        dbus_message_iter_open_container(&i, T_VARIANT, "(so)", &v);
        add_ref(&v, ref);
    }
    else if (text)
    {
        dbus_message_iter_open_container(&i, T_VARIANT, "s", &v);
        add_string(&v, text);
    }
    else
    {
        dbus_message_iter_open_container(&i, T_VARIANT, "i", &v);
        add_int(&v, 0);
    }
    dbus_message_iter_close_container(&i, &v);
    add_empty_dict(&i, "{sv}");
    send_and_free(m);
}

static void state_event(int obj, const char *state, int on) { emit(obj, "Object", "StateChanged", state, on, 0, NO_REF, NULL); }

/* What changed in the note: one deletion, then one insertion, between the common start and end. */
static void text_events(int part, const char *was, const char *now)
{
    int a = (int)strlen(was), b = (int)strlen(now), s = 0;
    while (s < a && s < b && was[s] == now[s]) s++;
    while (s > 0 && ((unsigned char)was[s] & 0xC0) == 0x80) s--;
    int ea = a, eb = b;
    while (ea > s && eb > s && was[ea - 1] == now[eb - 1]) { ea--; eb--; }
    while (ea < a && ((unsigned char)was[ea] & 0xC0) == 0x80) { ea++; eb++; }
    static char piece[TEXT_MOST];
    int start = chars_in(was, s);
    if (ea > s)
    {
        snprintf(piece, sizeof piece, "%.*s", ea - s, was + s);
        emit(part, "Object", "TextChanged", "delete", start, chars_in(piece, ea - s), NO_REF, piece);
    }
    if (eb > s)
    {
        snprintf(piece, sizeof piece, "%.*s", eb - s, now + s);
        emit(part, "Object", "TextChanged", "insert", start, chars_in(piece, eb - s), NO_REF, piece);
    }
}

void cw_ax_sync(void)
{
    if (!active || !bus) return;
    int focused_window = sdl_window_flags && (sdl_window_flags(window) & SDL_WINDOW_INPUT_FOCUS) ? 1 : 0;
    if (focused_window != sent_active_window)
    {
        if (sent_active_window >= 0 || focused_window)
        {
            emit(OBJ_FRAME, "Window", focused_window ? "Activate" : "Deactivate", "", 0, 0, NO_REF, cw_title);
            state_event(OBJ_FRAME, "active", focused_window);
        }
        sent_active_window = focused_window;
    }
    for (int k = 0; k < part_count(); k++)
    {
        cw_ax_part p;
        describe(k, &p);
        sent_part *s = &sent[k];
        if (!s->value && !(s->value = calloc(1, TEXT_MOST))) return;
        const char *name = name_of(k, &p);
        if (synced)
        {
            if ((p.role == CW_AX_NONE) != (s->role == CW_AX_NONE))
                emit(OBJ_FRAME, "Object", "ChildrenChanged", p.role == CW_AX_NONE ? "remove" : "add", index_of(k), 0, k, NULL);
            if (p.role != CW_AX_NONE && s->role != CW_AX_NONE)
            {
                if (p.enabled != s->enabled) { state_event(k, "enabled", p.enabled); state_event(k, "sensitive", p.enabled); }
                if (p.checked != s->checked && p.role == CW_AX_CHECK) state_event(k, "checked", p.checked);
                if (p.role == CW_AX_TEXT ? strcmp(p.value, s->value) != 0 : strncmp(name, s->title, sizeof s->title - 1) != 0)
                    emit(k, "Object", "PropertyChange", "accessible-name", 0, 0, NO_REF, name);
                if (p.role == CW_AX_AREA && strcmp(p.value, s->value) != 0) text_events(k, s->value, p.value);
                if (p.role == CW_AX_AREA && p.focused && (p.caret != s->caret || strcmp(p.value, s->value) != 0))
                    emit(k, "Object", "TextCaretMoved", "", chars_in(p.value, p.caret), 0, NO_REF, NULL);
            }
            /* the focus last: lost, then gained */
            if (p.focused != s->focused && !p.focused) state_event(k, "focused", 0);
        }
        s->role = p.role;
        s->enabled = p.enabled;
        s->checked = p.checked;
        s->caret = p.caret;
        snprintf(s->title, sizeof s->title, "%s", name);
        snprintf(s->value, TEXT_MOST, "%s", p.value);
    }
    for (int k = 0; k < part_count(); k++)
    {
        cw_ax_part p;
        describe(k, &p);
        if (p.focused != sent[k].focused && p.focused && synced) state_event(k, "focused", 1);
        sent[k].focused = p.focused;
    }
    synced = 1;
    dbus_connection_flush(bus);
}

/* ---- the window's thread --------------------------------------------------------------------- */

void cw_ax_poll(void)
{
    if (!active || !bus) return;
    for (int rounds = 0; rounds < 64; rounds++)
    {
        if (!dbus_connection_read_write(bus, 0)) { active = 0; break; }   /* gone */
        DBusMessage *m = dbus_connection_pop_message(bus);
        if (!m) break;
        if (dbus_message_get_type(m) == MSG_CALL)
        {
            DBusMessage *r = answer(m);
            if (r && !dbus_message_get_no_reply(m)) dbus_connection_send(bus, r, NULL);
            if (r) dbus_message_unref(r);
            dbus_connection_flush(bus);
            /* what the request asked for, once answered: the window draws, sync tells the bus */
            int press = pending_press, focus = pending_focus, value = pending_value_part, select = pending_select;
            pending_press = pending_focus = pending_value_part = pending_select = -1;
            if (press >= 0) host->press(press);
            if (focus >= 0) host->focus(focus);
            if (value >= 0) host->set_value(value, pending_value);
            if (select >= 0) host->select(select, pending_from, pending_to);
        }
        dbus_message_unref(m);
    }
    if (waiting)
    {
        waiting = 0;
        char c = 1;
        if (write(ack_pipe[1], &c, 1) < 0) { }
    }
}

/* ---- the bus's thread ------------------------------------------------------------------------ */

/* The session bus's address, never one libdbus would autolaunch. */
static int session_address(char *out, size_t most)
{
    const char *env = getenv("DBUS_SESSION_BUS_ADDRESS");
    if (env && env[0]) { snprintf(out, most, "%s", env); return 1; }
    const char *runtime = getenv("XDG_RUNTIME_DIR");
    struct stat st;
    char path[512];
    if (!runtime || !runtime[0]) return 0;
    snprintf(path, sizeof path, "%s/bus", runtime);
    if (stat(path, &st) != 0 || !S_ISSOCK(st.st_mode)) return 0;
    snprintf(out, most, "unix:path=%s", path);
    return 1;
}

static DBusConnection *connect_to(const char *address)
{
    DBusError e;
    dbus_error_init(&e);
    DBusConnection *c = dbus_connection_open_private(address, &e);
    if (!c) { dbus_error_free(&e); return NULL; }
    dbus_connection_set_exit_on_disconnect(c, 0);
    if (!dbus_bus_register(c, &e))
    {
        dbus_error_free(&e);
        dbus_connection_close(c);
        dbus_connection_unref(c);
        return NULL;
    }
    return c;
}

static void drop(DBusConnection *c)
{
    if (!c) return;
    dbus_connection_close(c);
    dbus_connection_unref(c);
}

/* A call with a reply, `ms` at most; NULL on any error. */
static DBusMessage *call(DBusConnection *c, DBusMessage *m, int ms)
{
    if (!m) return NULL;
    DBusError e;
    dbus_error_init(&e);
    DBusMessage *r = dbus_connection_send_with_reply_and_block(c, m, ms, &e);
    dbus_message_unref(m);
    dbus_error_free(&e);
    return r;
}

/* org.a11y.Status's IsEnabled or ScreenReaderEnabled: 1 on, 0 off, -1 no answer. */
static int status_on(DBusConnection *session)
{
    int any = -1;
    static const char *const names[] = { "IsEnabled", "ScreenReaderEnabled" };
    for (int k = 0; k < 2; k++)
    {
        DBusMessage *m = dbus_message_new_method_call("org.a11y.Bus", "/org/a11y/bus", "org.freedesktop.DBus.Properties", "Get");
        if (!m) return any;
        /* never started for us: with no accessibility bus running there is no assistive technology */
        dbus_message_set_auto_start(m, 0);
        DBusMessageIter i, v;
        dbus_message_iter_init_append(m, &i);
        add_string(&i, "org.a11y.Status");
        add_string(&i, names[k]);
        DBusMessage *r = call(session, m, 2000);
        if (!r) continue;
        if (any < 0) any = 0;
        if (dbus_message_get_type(r) == MSG_RETURN && dbus_message_iter_init(r, &i) && dbus_message_iter_get_arg_type(&i) == T_VARIANT)
        {
            dbus_message_iter_recurse(&i, &v);
            dbus_bool_t b = 0;
            if (dbus_message_iter_get_arg_type(&v) == T_BOOL) dbus_message_iter_get_basic(&v, &b);
            if (b) any = 1;
        }
        dbus_message_unref(r);
    }
    return any;
}

static int stopped(int timeout_ms, int fd)
{
    struct pollfd p[2] = { { stop_pipe[0], POLLIN, 0 }, { fd, POLLIN, 0 } };
    int n = poll(p, fd >= 0 ? 2 : 1, timeout_ms);
    return n > 0 && (p[0].revents & (POLLIN | POLLHUP));
}

static void wake_window(void)
{
    if (!sdl_push_event) return;
    union { uint32_t type; unsigned char padding[128]; } event;
    memset(&event, 0, sizeof event);
    event.type = wake_type;
    sdl_push_event(&event);
}

static void *bus_thread(void *unused)
{
    (void)unused;
    char address[1024];
    DBusConnection *session = NULL, *a11y = NULL;
    const char *given = getenv("AT_SPI_BUS_ADDRESS");
    if (session_address(address, sizeof address)) session = connect_to(address);
    if (session)
    {
        /* Wait for assistive technology to be on (Orca turned on later sets ScreenReaderEnabled;
         * the accessibility bus may start later too). */
        DBusError e;
        dbus_error_init(&e);
        dbus_bus_add_match(session, "type='signal',interface='org.freedesktop.DBus.Properties',member='PropertiesChanged',path='/org/a11y/bus'", &e);
        dbus_error_free(&e);
        dbus_error_init(&e);
        dbus_bus_add_match(session, "type='signal',sender='org.freedesktop.DBus',interface='org.freedesktop.DBus',member='NameOwnerChanged',arg0='org.a11y.Bus'", &e);
        dbus_error_free(&e);
        int fd = -1;
        dbus_connection_get_unix_fd(session, &fd);
        for (;;)
        {
            int on = status_on(session);
            if (on > 0) break;
            if (on < 0 && given && given[0]) break;   /* none to ask, one given: use it */
            /* off, or no accessibility bus yet: until either changes */
            int changed = 0;
            while (!changed)
            {
                if (stopped(-1, fd)) goto done;
                if (!dbus_connection_read_write(session, 0)) goto done;
                DBusMessage *m;
                while ((m = dbus_connection_pop_message(session)))
                {
                    if (dbus_message_get_type(m) == MSG_SIGNAL) changed = 1;
                    dbus_message_unref(m);
                }
            }
        }
        if (!(given && given[0]))
        {
            DBusMessage *r = call(session, dbus_message_new_method_call("org.a11y.Bus", "/org/a11y/bus", "org.a11y.Bus", "GetAddress"), 3000);
            const char *got = NULL;
            DBusMessageIter i;
            address[0] = 0;
            if (r && dbus_message_get_type(r) == MSG_RETURN && dbus_message_iter_init(r, &i) && dbus_message_iter_get_arg_type(&i) == T_STRING)
            {
                dbus_message_iter_get_basic(&i, &got);
                snprintf(address, sizeof address, "%s", got ? got : "");
            }
            if (r) dbus_message_unref(r);
            if (!address[0]) goto done;
        }
    }
    else if (!(given && given[0])) goto done;
    if (given && given[0]) snprintf(address, sizeof address, "%s", given);
    if (stopped(0, -1)) goto done;
    if (!(a11y = connect_to(address))) goto done;
    snprintf(unique, sizeof unique, "%s", dbus_bus_get_unique_name(a11y) ? dbus_bus_get_unique_name(a11y) : "");

    /* The application into the registry's desktop: its reply names the desktop, our parent. */
    {
        DBusMessage *m = dbus_message_new_method_call("org.a11y.atspi.Registry", ROOT_PATH, ATSPI "Socket", "Embed");
        if (!m) goto done;
        DBusMessageIter i, s;
        dbus_message_iter_init_append(m, &i);
        add_ref(&i, OBJ_APP);
        DBusMessage *r = call(a11y, m, 3000);
        if (!r || dbus_message_get_type(r) != MSG_RETURN) { if (r) dbus_message_unref(r); goto done; }
        if (dbus_message_iter_init(r, &i) && dbus_message_iter_get_arg_type(&i) == T_STRUCT)
        {
            const char *name = NULL, *path = NULL;
            dbus_message_iter_recurse(&i, &s);
            if (dbus_message_iter_get_arg_type(&s) == T_STRING) dbus_message_iter_get_basic(&s, &name);
            dbus_message_iter_next(&s);
            if (dbus_message_iter_get_arg_type(&s) == T_PATH) dbus_message_iter_get_basic(&s, &path);
            if (name && name[0]) snprintf(desktop_name, sizeof desktop_name, "%s", name);
            if (path && path[0]) snprintf(desktop_path, sizeof desktop_path, "%s", path);
        }
        dbus_message_unref(r);
    }
    int fd = -1;
    dbus_connection_get_unix_fd(a11y, &fd);
    drop(session);
    session = NULL;
    bus = a11y;
    /* From here the connection is the window's thread's: this one only waits for it to be readable. */
    __atomic_store_n(&active, 1, __ATOMIC_RELEASE);
    fprintf(stderr, "[OniMoono] the crash window is on the accessibility bus as %s\n", unique);
    wake_window();
    for (;;)
    {
        struct pollfd p[2] = { { stop_pipe[0], POLLIN, 0 }, { fd, POLLIN, 0 } };
        if (poll(p, 2, -1) < 0) continue;
        if (p[0].revents) break;
        if (p[1].revents & (POLLHUP | POLLERR | POLLNVAL)) { waiting = 1; wake_window(); break; }
        if (!(p[1].revents & POLLIN)) continue;
        waiting = 1;
        wake_window();
        /* until the window has read what there was */
        struct pollfd q[2] = { { stop_pipe[0], POLLIN, 0 }, { ack_pipe[0], POLLIN, 0 } };
        if (poll(q, 2, 2000) > 0)
        {
            if (q[0].revents) break;
            char c;
            if (read(ack_pipe[0], &c, 1) < 0) { }
        }
    }
    return NULL;
done:
    drop(session);
    if (!active) drop(a11y);
    return NULL;
}

int cw_ax_open(void *sdl_window, const cw_ax_host *h)
{
    const char *off = getenv("ONI_MOONO_CRASH_A11Y");
    const char *bridge = getenv("NO_AT_BRIDGE");
    if ((off && strcmp(off, "off") == 0) || (bridge && strcmp(bridge, "1") == 0)) return 0;
    if (!getenv("AT_SPI_BUS_ADDRESS") && !getenv("DBUS_SESSION_BUS_ADDRESS") && !getenv("XDG_RUNTIME_DIR")) return 0;
    if (!load_dbus()) return 0;
    host = h;
    window = sdl_window;
    *(void **)&sdl_push_event = dlsym(RTLD_DEFAULT, "SDL_PushEvent");
    *(void **)&sdl_register_events = dlsym(RTLD_DEFAULT, "SDL_RegisterEvents");
    *(void **)&sdl_window_position = dlsym(RTLD_DEFAULT, "SDL_GetWindowPosition");
    *(void **)&sdl_window_flags = dlsym(RTLD_DEFAULT, "SDL_GetWindowFlags");
    *(void **)&sdl_window_size = dlsym(RTLD_DEFAULT, "SDL_GetWindowSize");
    wake_type = sdl_register_events ? sdl_register_events(1) : 0;
    if (!wake_type || wake_type == UINT32_MAX) wake_type = 0x8000;   /* SDL_EVENT_USER */
    if (pipe2(stop_pipe, O_CLOEXEC) != 0) return 0;
    if (pipe2(ack_pipe, O_CLOEXEC | O_NONBLOCK) != 0) return 0;
    pthread_attr_t attr;
    pthread_attr_init(&attr);
    pthread_attr_setstacksize(&attr, 256 * 1024);
    thread_started = pthread_create(&thread, &attr, bus_thread, NULL) == 0;
    pthread_attr_destroy(&attr);
    return thread_started;
}

void cw_ax_close(void)
{
    if (!thread_started) return;
    char c = 1;
    if (write(stop_pipe[1], &c, 1) < 0) { }
    /* A thread still in a bounded call ends with it; the process ends after the window anyway. */
    struct timespec limit;
    clock_gettime(CLOCK_REALTIME, &limit);
    limit.tv_sec += 1;
    if (pthread_timedjoin_np(thread, NULL, &limit) == 0 && active && bus)
    {
        drop(bus);
        bus = NULL;
        active = 0;
    }
    thread_started = 0;
}
