/* Raw input steering of the smooth camera outside the sandbox (docs/tweaks/smooth-camera.md, "Raw
 * input outside the sandbox"): pan keys, the wheel and the pan buttons move the display thread's
 * view as they come, by the game's bindings and ONI's camera rule, also while the game's threads
 * are stopped (a collection, an autosave). The steer is the C copy of CameraSteer.cs (the
 * sandbox's launcher's); keep the two in step. The matcher pairs each raw event with the game
 * window's message for the same event (GLFW's callback at the game's next poll), so each frame
 * says the last one it took (Frame.inputSequence).
 * C and C++ (async-camera.cpp; async_camera_test.c tests it). No allocation, no system calls. */
#ifndef ASYNC_CAMERA_INPUT_H
#define ASYNC_CAMERA_INPUT_H

#include <math.h>
#include <string.h>
#include "async_camera_law.h"

/* ---- The steer (CameraSteer.cs) ---- */

#define STEER_MOST_BINDINGS 64
#define STEER_MOST_EVENTS 128
#define STEER_MOST_KEYS 32
enum { STEER_PAN_UP, STEER_PAN_DOWN, STEER_PAN_LEFT, STEER_PAN_RIGHT, STEER_ZOOM_IN, STEER_ZOOM_OUT };
/* KKeyCode's wheel "keys"; ONI's Modifier flags and the keys behind them (Unity's KeyCode). */
enum { STEER_SCROLL_DOWN = 1001, STEER_SCROLL_UP = 1002 };
enum { STEER_ALT = 1, STEER_CTRL = 2, STEER_SHIFT = 4, STEER_CAPS = 8, STEER_BACKTICK = 16 };

typedef struct {
    unsigned short number;
    double time;
    int driveX, driveY;  /* the held pans after it (keys) */
    int pans;            /* it changed them */
    float zoom;          /* signed wheel delta in notches, +/-1 for a zoom key */
    float u, v;          /* the pointer, 0..1 from the left and the bottom (NAN: unknown) */
    int generation;      /* world the pan button gripped */
    int button, grab;    /* a pan button (GLFW's 1 right, 2 middle): +1 down, -1 up */
    float x, y, viewHeight; /* world point gripped on down, before the render-row adjustment */
} SteerEvent;

typedef struct {
    int bindings[STEER_MOST_BINDINGS][3]; /* action, key, modifier */
    int bindingCount;
    float zoomFactor, minSize, maxSize, zoomSpeed;
    int held[STEER_MOST_KEYS], heldCount;
    int down[STEER_MOST_KEYS][2], downCount; /* key, modifier */
    int left, right, up, downKey;
    unsigned short number;
    SteerEvent events[STEER_MOST_EVENTS];
    int eventCount;
    float pointerU, pointerV;
    int grabButton;
    int version;
} CameraSteer;

/* What the steer reads of a frame and changes in it. */
typedef struct {
    CameraTrajectory path;
    int width, height, dragButton, releaseSequence, renderHeight, generation;
    float anchorX, anchorY;
    unsigned char keysWithoutFocus, cameraKeys;
    unsigned short inputSequence;
} SteerFrame;

/* The view shown, for a pan button's grip. */
typedef struct { float left, bottom, width, height; int generation; } SteerArea;

static inline void camera_steer_init(CameraSteer *s)
{
    memset(s, 0, sizeof *s);
    s->pointerU = s->pointerV = NAN;
}

/* The game's bindings and zoom limits (CameraSteer.SetBindings): count, the count's (action, key,
 * modifier), then zoomFactor, the smallest and largest size and zoomSpeed as float bits. Null
 * when taken, else what was wrong. */
static inline const char *camera_steer_bindings(CameraSteer *s, const int *data, int length)
{
    if (length < 1 || data[0] < 0 || data[0] > STEER_MOST_BINDINGS || length != 1 + 3 * data[0] + 4) return "a binding list out of range";
    int n = data[0];
    for (int i = 0; i < n; i++) {
        int action = data[1 + 3 * i], key = data[2 + 3 * i], modifier = data[3 + 3 * i];
        if (action < STEER_PAN_UP || action > STEER_ZOOM_OUT || key < 0 || key > STEER_SCROLL_UP || modifier < 0 || modifier > 31) return "a binding out of range";
    }
    int z = 1 + 3 * n;
    float f[4];
    memcpy(f, data + z, sizeof f);
    if (!(f[0] >= 1 && f[0] <= 100) || !(f[1] > 0 && f[1] <= f[2] && f[2] < 1e6f) || !(f[3] >= 0 && f[3] < 1e6f)) return "zoom limits out of range";
    for (int i = 0; i < n; i++) {
        s->bindings[i][0] = data[1 + 3 * i];
        s->bindings[i][1] = data[2 + 3 * i];
        s->bindings[i][2] = data[3 + 3 * i];
    }
    s->bindingCount = n;
    s->zoomFactor = f[0]; s->minSize = f[1]; s->maxSize = f[2]; s->zoomSpeed = f[3];
    /* As RebindControls: the keys down are let go. */
    s->downCount = 0;
    s->left = s->right = s->up = s->downKey = 0;
    s->version++;
    return 0;
}

/* A new display thread: its frames count events from here on. */
static inline void camera_steer_reset(CameraSteer *s)
{
    s->eventCount = 0;
    s->grabButton = 0;
    s->version++;
}

static inline int steer_actions(const CameraSteer *s, int key, int modifier)
{
    int actions = 0;
    for (int i = 0; i < s->bindingCount; i++)
        if (s->bindings[i][1] == key && s->bindings[i][2] == modifier) actions |= 1 << s->bindings[i][0];
    return actions;
}

static inline int steer_held(const CameraSteer *s, int key)
{
    for (int i = 0; i < s->heldCount; i++) if (s->held[i] == key) return 1;
    return 0;
}

static inline int steer_modifiers(const CameraSteer *s)
{
    int m = 0;
    if (steer_held(s, 308) || steer_held(s, 307)) m |= STEER_ALT;
    if (steer_held(s, 306) || steer_held(s, 305)) m |= STEER_CTRL;
    if (steer_held(s, 304) || steer_held(s, 303)) m |= STEER_SHIFT;
    if (steer_held(s, 301)) m |= STEER_CAPS;
    if (steer_held(s, 96)) m |= STEER_BACKTICK;
    return m;
}

static inline int steer_drive(const CameraSteer *s) { return (s->right - s->left + 1) * 3 + (s->up - s->downKey + 1); }

static inline void steer_add(CameraSteer *s, const SteerEvent *e)
{
    if (s->eventCount == STEER_MOST_EVENTS) {
        memmove(s->events, s->events + 1, sizeof(SteerEvent) * (STEER_MOST_EVENTS - 1));
        s->eventCount--;
    }
    s->events[s->eventCount++] = *e;
}

/* The pointer in the window (0..1 from the left and the top). 1: a pan button is held, so the
 * view follows it. */
static inline int camera_steer_pointer(CameraSteer *s, double u, double v)
{
    s->pointerU = (float)u;
    s->pointerV = (float)(1 - v);
    if (s->grabButton == 0) return 0;
    s->version++;
    return 1;
}

/* A key (`key`: Unity's KeyCode; `action`: GLFW's, 0 up, 1 down, 2 repeat), numbered in
 * `*numbered`. 1: it changed what the view does. `taken`: the game took it already, so only the
 * keys held change. */
static inline int camera_steer_key(CameraSteer *s, int key, int action, double time, unsigned short *numbered, int taken)
{
    *numbered = ++s->number;
    if (action == 2) return 0;
    int press = action == 1;
    if (press) {
        if (!steer_held(s, key) && s->heldCount < STEER_MOST_KEYS) s->held[s->heldCount++] = key;
    } else {
        for (int i = 0; i < s->heldCount; i++) if (s->held[i] == key) { s->held[i] = s->held[--s->heldCount]; break; }
    }
    SteerEvent e;
    memset(&e, 0, sizeof e);
    e.number = *numbered; e.time = time; e.u = s->pointerU; e.v = s->pointerV;
    int before = steer_drive(s);
    if (press) {
        int mods = steer_modifiers(s);
        for (int i = 0; i < s->downCount; i++) if (s->down[i][0] == key && s->down[i][1] == mods) return 0;
        if (s->downCount < STEER_MOST_KEYS) { s->down[s->downCount][0] = key; s->down[s->downCount][1] = mods; s->downCount++; }
        int actions = steer_actions(s, key, mods);
        /* CameraController.OnKeyDown: the zooms, then the pans, the first one taken. */
        if (actions & (1 << STEER_ZOOM_IN)) e.zoom = 1;
        else if (actions & (1 << STEER_ZOOM_OUT)) e.zoom = -1;
        else if (actions & (1 << STEER_PAN_LEFT)) s->left = 1;
        else if (actions & (1 << STEER_PAN_RIGHT)) s->right = 1;
        else if (actions & (1 << STEER_PAN_UP)) s->up = 1;
        else if (actions & (1 << STEER_PAN_DOWN)) s->downKey = 1;
    } else {
        /* KInputController: every key definition of the key that is down goes up. */
        int actions = 0;
        for (int i = 0; i < s->downCount;) {
            if (s->down[i][0] == key) {
                actions |= steer_actions(s, key, s->down[i][1]);
                s->down[i][0] = s->down[s->downCount - 1][0];
                s->down[i][1] = s->down[s->downCount - 1][1];
                s->downCount--;
            } else i++;
        }
        /* CameraController.OnKeyUp: the first pan taken. */
        if (actions & (1 << STEER_PAN_LEFT)) s->left = 0;
        else if (actions & (1 << STEER_PAN_RIGHT)) s->right = 0;
        else if (actions & (1 << STEER_PAN_UP)) s->up = 0;
        else if (actions & (1 << STEER_PAN_DOWN)) s->downKey = 0;
    }
    e.pans = steer_drive(s) != before;
    e.driveX = s->right - s->left;
    e.driveY = s->up - s->downKey;
    if (taken || (!e.pans && e.zoom == 0)) return 0;
    steer_add(s, &e);
    s->version++;
    return 1;
}

/* A wheel turn (`dy` > 0: up), numbered. 1: it changed what the view does. */
static inline int camera_steer_scroll(CameraSteer *s, double dy, double time, unsigned short *numbered, int taken)
{
    *numbered = ++s->number;
    if (taken || dy == 0 || !(s->pointerU >= 0 && s->pointerU <= 1 && s->pointerV >= 0 && s->pointerV <= 1)) return 0;
    int zoom = dy > 0 ? 1 : -1;
    if (!(steer_actions(s, zoom > 0 ? STEER_SCROLL_UP : STEER_SCROLL_DOWN, steer_modifiers(s)) & (1 << (zoom > 0 ? STEER_ZOOM_IN : STEER_ZOOM_OUT)))) return 0;
    SteerEvent e;
    memset(&e, 0, sizeof e);
    e.number = *numbered; e.time = time; e.zoom = (float)dy; e.u = s->pointerU; e.v = s->pointerV;
    e.driveX = s->right - s->left; e.driveY = s->up - s->downKey;
    steer_add(s, &e);
    s->version++;
    return 1;
}

/* A pointer button (GLFW's: 1 right, 2 middle; `action` 1 down, 0 up), numbered, with the view
 * shown then: a pan button grips the world under the pointer from its time. `taken`: the game
 * took it already, so only the grip changes. */
static inline int camera_steer_button(CameraSteer *s, int button, int action, double time, SteerArea view, unsigned short *numbered, int taken)
{
    *numbered = ++s->number;
    if ((button != 1 && button != 2) || (action != 0 && action != 1)) return 0;
    SteerEvent e;
    memset(&e, 0, sizeof e);
    e.number = *numbered; e.time = time; e.u = s->pointerU; e.v = s->pointerV;
    e.generation = view.generation;
    if (action == 1) {
        if (s->grabButton != 0 || !(view.width > 0 && view.height > 0) ||
            !(s->pointerU >= 0 && s->pointerU <= 1 && s->pointerV >= 0 && s->pointerV <= 1)) return 0;
        s->grabButton = button;
        e.x = view.left + s->pointerU * view.width;
        e.y = view.bottom + s->pointerV * view.height;
        e.viewHeight = view.height;
        e.grab = 1; e.button = button;
    } else {
        if (s->grabButton != button) return 0;
        s->grabButton = 0;
        e.grab = -1; e.button = button;
    }
    if (taken) return 0;
    e.driveX = s->right - s->left; e.driveY = s->up - s->downKey;
    steer_add(s, &e);
    s->version++;
    return 1;
}

/* CameraTrajectory.Rebase before its change: the trajectory from its state at `time`. The caller
 * changes it, then camera_steer_settle. */
static inline CameraTrajectory camera_law_rebase(const CameraTrajectory *p, double time)
{
    double frames = (time - p->start > 0 ? time - p->start : 0) / p->frameTime;
    double whole = floor(frames);
    int n = (int)(whole < CAMERA_LAW_MAX_FRAMES ? whole : CAMERA_LAW_MAX_FRAMES);
    float t = frames >= CAMERA_LAW_MAX_FRAMES ? 0 : (float)(frames - n);
    CameraLawSpan w;
    camera_law_span(p, n, &w);
    CameraLawState a = w.a, s = w.b;
    CameraTrajectory q = *p;
    q.start = time;
    CameraPose from = { a.x, a.y, a.size }, free = from, line = from;
    if (t > 0) from = camera_law_curve(p, &w, t, &free, &line);
    q.from = from;
    /* The curve goes on at the speed shown there (camera_law_between). */
    q.velocity = camera_law_velocity(p, &w, t);
    q.hasVelocity = 1;
    q.smoothDt = a.smooth + (s.smooth - a.smooth) * t;
    /* The pan left as the straight line has it, less the curve's lead on that line: the view
     * comes to rest where the steps do. */
    q.panX = a.panX + (s.panX - a.panX) * t + (line.x - free.x);
    q.panY = a.panY + (s.panY - a.panY) * t + (line.y - free.y);
    q.flight = (t > 0 ? s.flight : a.flight) ? 1.f : 0.f;
    double left = p->driveFrames - n - t;
    q.driveFrames = (float)(left > 0 ? left : 0);
    return q;
}

/* CameraTrajectory.Releasing: the keys let go while they drive end the drive at the end of the
 * step under way, which the display has partly shown; 0 when there is no drive to end, or for a
 * wall-clock pan's steps, which move by the time held: the game lands where the view was at the
 * release, and the release rebases there. */
static inline int camera_law_releasing(const CameraTrajectory *p, double time, float *through)
{
    if (!(p->frameTime > 0) || !(p->driveFrames > 0) || (p->driveX == 0 && p->driveY == 0) || !(time > p->start)) return 0;
    if (camera_law_wall_clock_steps(p)) return 0;
    double frames = (time - p->start) / p->frameTime;
    if (!(frames < CAMERA_LAW_MAX_FRAMES)) return 0;
    double n = floor(frames) + 1;
    *through = (float)(n < p->driveFrames ? n : p->driveFrames);
    return 1;
}

static inline void camera_steer_settle(CameraTrajectory *q, int height)
{
    q->duration = camera_law_settle(q, camera_law_epsilon(q->from.size, height));
}

/* Project the grip at the trajectory's current zoom. Its remaining zoom must
 * continue about the same pointer, including after the button goes up. */
static inline void camera_steer_grip(CameraTrajectory *p, float x, float y, float u, float v, float aspect)
{
    p->anchorX = isfinite(u) ? (u - .5f) * 2 * aspect : 0;
    p->anchorY = isfinite(v) ? (v - .5f) * 2 : 0;
    p->from.x = x - p->anchorX * p->from.size;
    p->from.y = y - p->anchorY * p->from.size;
    p->from = camera_law_constrain(p, p->from);
    /* Another point under the cursor: the speed shown zoomed about the old one. */
    p->hasVelocity = 0;
}

/* The frame with the events it did not take applied to its trajectory, from each one's time
 * (CameraSteer.Steer); the events it took are let go. Returns 1 when they moved it. */
static inline int camera_steer_apply(CameraSteer *s, const SteerFrame *f, SteerFrame *out)
{
    *out = *f;
    int changed = 0;
    unsigned short taken = f->inputSequence;
    int kept = 0;
    for (int i = 0; i < s->eventCount; i++)
        if ((unsigned short)(taken - s->events[i].number) >= 32768) s->events[kept++] = s->events[i];
    s->eventCount = kept;
    CameraTrajectory p = f->path;
    int keys = (f->cameraKeys & 1) != 0, wheel = (f->cameraKeys & 2) != 0 && s->zoomFactor >= 1;
    int panning = keys && (s->right != s->left || s->up != s->downKey);
    if (panning) out->keysWithoutFocus = 1;
    int grab = -1, released = 0;
    float grabX = f->anchorX, grabY = f->anchorY;
    if ((s->eventCount == 0 && (f->dragButton == 0 || s->grabButton == 0)) || !(p.frameTime > 0) || f->height < 1) return 0;
    int gripped = f->dragButton != 0;
    /* The frame owns a down it has taken, including any correction at the
     * world bounds. Match the display's bottom pixel row (PointerPixels). */
    float row = f->renderHeight > 0 ? 1.f / f->renderHeight : 0;
    float target = p.to.size, aspect = p.aspect > 0 ? p.aspect : (float)f->width / f->height;
    int notch = 0;
    float turns = 0;
    for (int i = 0; i < s->eventCount; i++) {
        const SteerEvent *e = &s->events[i];
        if (e->grab && e->generation != f->generation) continue;
        if (keys && e->grab > 0 && !gripped) {
            /* CameraController: panning drops the key pan and what it had left. */
            p = camera_law_rebase(&p, e->time);
            p.driveX = p.driveY = p.driveFrames = p.panX = p.panY = p.flight = 0;
            camera_steer_settle(&p, f->height);
            gripped = changed = 1;
            /* The display thread's drag button: Windows' VK_RBUTTON or VK_MBUTTON. */
            grab = e->button == 1 ? 2 : 4; grabX = e->x; grabY = e->y - row * e->viewHeight; released = 0;
            continue;
        }
        if (e->grab < 0 && gripped) {
            float dx = keys ? (float)e->driveX : 0, dy = keys ? (float)e->driveY : 0;
            p = camera_law_rebase(&p, e->time);
            camera_steer_grip(&p, grabX, grabY, e->u, e->v - row, aspect);
            p.panX = p.panY = p.flight = 0;
            p.driveX = dx; p.driveY = dy;
            p.driveFrames = dx == 0 && dy == 0 ? 0 : INFINITY;
            camera_steer_settle(&p, f->height);
            gripped = 0;
            changed = 1;
            /* Even a down and up between game frames must end the display's hold. */
            grab = 0; grabX = grabY = 0; released = 1;
            continue;
        }
        if (!gripped && keys && e->pans) {
            float through;
            if (e->driveX == 0 && e->driveY == 0 && camera_law_releasing(&p, e->time, &through)) {
                /* The drive's steps stay wall-clock (camera_law_step). */
                if (isinf(p.driveFrames)) p.wallClock = 1;
                p.driveFrames = through;
            } else {
                p = camera_law_rebase(&p, e->time);
                p.driveX = (float)e->driveX; p.driveY = (float)e->driveY;
                p.driveFrames = e->driveX == 0 && e->driveY == 0 ? 0 : INFINITY;
            }
            camera_steer_settle(&p, f->height);
            changed = 1;
        }
        if (wheel && e->zoom != 0) {
            /* KInputController takes the wheel once a frame: the turns until the next frame are
             * one ZoomIn or ZoomOut, by their sum's sign. */
            turns += e->zoom;
            int now = turns > 0 ? 1 : turns < 0 ? -1 : 0;
            if (now == notch) continue;
            notch = now;
            float size = now > 0 ? fmaxf(target / s->zoomFactor, s->minSize) : now < 0 ? fminf(target * s->zoomFactor, s->maxSize) : target;
            float ax = isfinite(e->u) ? (e->u - .5f) * 2 * aspect : 0, ay = isfinite(e->v) ? (e->v - .5f) * 2 : 0;
            p = camera_law_rebase(&p, e->time);
            /* Another point under the cursor: the speed shown zoomed about the old one. */
            if (ax != p.anchorX || ay != p.anchorY) p.hasVelocity = 0;
            p.to.size = size; p.flight = 0; p.zoomRate = s->zoomSpeed; p.anchorX = ax; p.anchorY = ay;
            camera_steer_settle(&p, f->height);
            changed = 1;
        }
    }
    if (gripped && s->grabButton != 0 && isfinite(s->pointerU) && isfinite(s->pointerV)) {
        camera_steer_grip(&p, grabX, grabY, s->pointerU, s->pointerV - row, aspect);
        p.panX = p.panY = p.driveX = p.driveY = p.driveFrames = p.flight = 0;
        camera_steer_settle(&p, f->height);
        changed = 1;
    }
    out->path = p;
    if (grab >= 0) {
        out->dragButton = grab;
        out->anchorX = grabX;
        out->anchorY = grabY;
        if (released) out->releaseSequence = f->releaseSequence + 1;
    }
    return changed;
}

/* ---- The matcher (CameraInput) ---- */

enum { INPUT_KEY, INPUT_BUTTON, INPUT_SCROLL };
#define INPUT_MOST_PENDING 128
#define INPUT_MOST_AHEAD 64

typedef struct { unsigned short number; int kind, code, action; double time; } InputPending;

typedef struct {
    CameraSteer steer;
    InputPending pending[INPUT_MOST_PENDING], ahead[INPUT_MOST_AHEAD];
    int pendingCount, aheadCount;
    unsigned short taken;
    double lastPoll;
    int heldKeys[STEER_MOST_KEYS], heldKeyCount; /* GLFW's keys held, by the source */
    int heldAs[STEER_MOST_KEYS];                 /* Unity's KeyCode each went down as: it goes up as the same */
    int heldButtons;
    long long sourced, steered, raced, dropped;
} CameraInput;

static inline void camera_input_init(CameraInput *in)
{
    memset(in, 0, sizeof *in);
    camera_steer_init(&in->steer);
}

/* The display thread started: the events so far are not its frames'. */
static inline void camera_input_restart(CameraInput *in)
{
    in->pendingCount = in->aheadCount = 0;
    camera_steer_reset(&in->steer);
}

static inline int input_matches(const InputPending *p, int kind, int code, int action)
{
    return p->kind == kind && p->code == code &&
        (kind == INPUT_SCROLL ? p->action == action : p->action == action || (p->action > 0 && action > 0));
}

static inline void input_drop(InputPending *list, int *count, int n)
{
    memmove(list, list + n, sizeof(InputPending) * (size_t)(*count - n));
    *count -= n;
}

/* A source event numbered `number` (the steer's), the game's window may have brought already.
 * Returns 1 when the game took it already (the steer only notes it). */
static inline int camera_input_ahead(CameraInput *in, int kind, int code, int action)
{
    for (int i = 0; i < in->aheadCount; i++)
        if (input_matches(&in->ahead[i], kind, code, action)) {
            input_drop(in->ahead, &in->aheadCount, i + 1);
            in->raced++;
            return 1;
        }
    return 0;
}

static inline void camera_input_note(CameraInput *in, int already, unsigned short number, int kind, int code, int action, double time)
{
    in->sourced++;
    if (already) { in->taken = number; return; }
    if (in->pendingCount == INPUT_MOST_PENDING) { input_drop(in->pending, &in->pendingCount, 1); in->dropped++; }
    InputPending p = { number, kind, code, action, time };
    in->pending[in->pendingCount++] = p;
}

/* A key from the source (`glfw`: GLFW's key, `unity`: Unity's KeyCode) at `time`; a down while
 * held is a repeat. Returns 1 when the view changed. */
static inline int camera_input_key(CameraInput *in, int glfw, int unity, int down, double time)
{
    int at = -1;
    for (int i = 0; i < in->heldKeyCount; i++) if (in->heldKeys[i] == glfw) at = i;
    int action;
    if (down) {
        action = at >= 0 ? 2 : 1;
        if (at < 0 && in->heldKeyCount < STEER_MOST_KEYS) {
            in->heldAs[in->heldKeyCount] = unity;
            in->heldKeys[in->heldKeyCount++] = glfw;
        }
    } else {
        if (at < 0) return 0;
        unity = in->heldAs[at];
        in->heldKeys[at] = in->heldKeys[--in->heldKeyCount];
        in->heldAs[at] = in->heldAs[in->heldKeyCount];
        action = 0;
    }
    int already = camera_input_ahead(in, INPUT_KEY, glfw, action);
    unsigned short n;
    int steers = camera_steer_key(&in->steer, unity, action, time, &n, already);
    camera_input_note(in, already, n, INPUT_KEY, glfw, action, time);
    if (steers) in->steered++;
    return steers;
}

/* A pointer button (GLFW's: 0 left, 1 right, 2 middle) at `time`, with the view shown then. */
static inline int camera_input_button(CameraInput *in, int button, int down, double time, SteerArea view)
{
    if (button < 0 || button > 7) return 0;
    int bit = 1 << button;
    if (down == ((in->heldButtons & bit) != 0)) return 0;
    in->heldButtons ^= bit;
    int already = camera_input_ahead(in, INPUT_BUTTON, button, down ? 1 : 0);
    unsigned short n;
    int steers = camera_steer_button(&in->steer, button, down ? 1 : 0, time, view, &n, already);
    camera_input_note(in, already, n, INPUT_BUTTON, button, down ? 1 : 0, time);
    if (steers) in->steered++;
    return steers;
}

/* A wheel turn (`dy` detents, > 0 up) at `time`. */
static inline int camera_input_scroll(CameraInput *in, double dy, double time)
{
    if (dy == 0 || !isfinite(dy)) return 0;
    int sign = dy > 0 ? 1 : -1;
    int already = camera_input_ahead(in, INPUT_SCROLL, 0, sign);
    unsigned short n;
    int steers = camera_steer_scroll(&in->steer, dy, time, &n, already);
    camera_input_note(in, already, n, INPUT_SCROLL, 0, sign, time);
    if (steers) in->steered++;
    return steers;
}

/* The game's poll starts (`now`): what came before the last poll started and was not taken by
 * it, the game never got (no focus, Steam's overlay took it). */
static inline void camera_input_polled(CameraInput *in, double now)
{
    int stale = 0;
    while (stale < in->pendingCount && in->pending[stale].time < in->lastPoll) stale++;
    if (stale > 0) {
        in->taken = in->pending[stale - 1].number;
        input_drop(in->pending, &in->pendingCount, stale);
        in->dropped += stale;
    }
    /* The window's events the source never gave (its registration was taken over). */
    int kept = 0;
    for (int i = 0; i < in->aheadCount; i++) if (!(in->ahead[i].time < in->lastPoll)) in->ahead[kept++] = in->ahead[i];
    in->aheadCount = kept;
    in->lastPoll = now;
}

/* The game's window brought an event (GLFW's callback; `action` GLFW's, a scroll's sign): the
 * source's time of it in `*time`, or `now` when the source's has not come. Returns 1 if matched. */
static inline int camera_input_match(CameraInput *in, int kind, int code, int action, double now, double *time)
{
    for (int i = 0; i < in->pendingCount; i++)
        if (input_matches(&in->pending[i], kind, code, action)) {
            *time = in->pending[i].time;
            in->taken = in->pending[i].number;
            in->dropped += i;
            input_drop(in->pending, &in->pendingCount, i + 1);
            return 1;
        }
    if (in->aheadCount < INPUT_MOST_AHEAD) {
        InputPending p = { 0, kind, code, action, now };
        in->ahead[in->aheadCount++] = p;
    }
    *time = now;
    return 0;
}

/* A game-frame poll can see a view already moved by the very drag it is
 * taking. Return the original world grip and release pointer with the time.
 * The steer keeps these events until the frame acknowledges their numbers.
 * No extra queue, and only pan buttons need the lookup. CameraInput.Grab. */
typedef struct {
    double time;
    int generation;
    float x, y, viewHeight, u, v;
} CameraGrab;

static inline int camera_input_match_grab(CameraInput *in, int button, int action, double now, CameraGrab *out)
{
    memset(out, 0, sizeof *out);
    if (!camera_input_match(in, INPUT_BUTTON, button, action, now, &out->time)) return 0;
    for (int i = in->steer.eventCount - 1; i >= 0; --i) {
        const SteerEvent *e = &in->steer.events[i];
        if (e->number != in->taken || e->button != button || e->grab != (action ? 1 : -1) || e->time != out->time) continue;
        out->generation = e->generation;
        out->x = e->x;
        out->y = e->y;
        out->viewHeight = e->viewHeight;
        out->u = e->u;
        out->v = e->v;
        return 1;
    }
    return 0;
}

/* ---- Windows' raw input events, read (RawInputListener in async-camera.cpp) ---- */

/* A keyboard event's scancode as GLFW reads it from the window's message (HIWORD(lParam) & 0x1ff,
 * with _glfwWindowProc's fixes) in `*scancode`, and whether it went down. 0 for the keyboard's fake
 * keys (VKey 0xFF: the shifts around an extended key, Pause's second half). `flags`: RI_KEY_BREAK
 * 1, RI_KEY_E0 2, RI_KEY_E1 4. */
static inline int camera_raw_keyboard(unsigned short makeCode, unsigned short flags, unsigned short vkey, int *scancode, int *down)
{
    if (vkey == 0xFF || makeCode == 0 || makeCode > 0xFF) return 0;
    *down = (flags & 1) == 0;
    /* Pause comes as E1 1D (then a fake 45): the window's message has 0x45, NumLock's 0x145. */
    if (flags & 4) {
        if (makeCode != 0x1D) return 0;
        *scancode = 0x45;
        return 1;
    }
    int code = makeCode | ((flags & 2) ? 0x100 : 0);
    if (code == 0x45) code = 0x145;
    else if (code == 0x54) code = 0x137;  /* Alt+PrintScreen */
    else if (code == 0x146) code = 0x45;  /* Ctrl+Pause */
    else if (code == 0x136) code = 0x36;  /* the right Shift */
    *scancode = code;
    return 1;
}

/* A mouse event's buttons (GLFW's numbering, bit n for button n) that went down and up, and its
 * wheel turn in detents. */
typedef struct { int downs, ups; double wheel; } CameraRawMouse;

static inline CameraRawMouse camera_raw_mouse(unsigned short flags, unsigned short data)
{
    CameraRawMouse m = { 0, 0, 0 };
    /* RI_MOUSE_LEFT_BUTTON_DOWN 1, UP 2; RIGHT 4, 8; MIDDLE 0x10, 0x20; BUTTON_4 0x40, 0x80; BUTTON_5 0x100, 0x200. */
    for (int b = 0; b < 5; b++) {
        /* GLFW's 0 left, 1 right, 2 middle: raw input's left, right, middle are bits 0, 2, 4. */
        if (flags & (1 << (2 * b))) m.downs |= 1 << b;
        if (flags & (2 << (2 * b))) m.ups |= 1 << b;
    }
    if (flags & 0x400) m.wheel = (short)data / 120.0;
    return m;
}

#endif
