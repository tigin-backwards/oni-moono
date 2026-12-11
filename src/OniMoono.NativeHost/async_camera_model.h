/* The async camera's display model in C (async_camera_linux.c; the test in
 * async_camera_test.c): the camera trajectory, the frame handed over each game frame, and the
 * display pass's constants. A port of async-camera.cpp's (the Windows display thread's), whose
 * structures and arithmetic it keeps; NativeAsyncCamera.Frame and CameraTrajectory are the
 * managed side of the same layout. Nothing here touches Vulkan, the window or the clock. */
#ifndef ASYNC_CAMERA_MODEL_H
#define ASYNC_CAMERA_MODEL_H

#include <math.h>
#include <stdint.h>

typedef struct { float x, y, size; } CameraPose;

/* A trajectory in CLOCK_MONOTONIC seconds (the managed Stopwatch's clock on Linux). */
typedef struct {
    double start, duration;
    CameraPose from, to;
    float panRate, zoomRate, driveX, driveY, driveTime, zoomAnchorX, zoomAnchorY;
    float left, bottom, width, height, aspect, zoomBias;
} CameraTrajectory;

typedef struct {
    int generation, overlay, width, height, dragButton, hz;
    CameraPose camera;
    float anchorX, anchorY, mapLeft, mapBottom, mapWidth, mapHeight;
    int hasPointer;
    float mouseX, mouseY;
    int pointerLeft, pointerTop, pointerRight, pointerBottom;
    int hasSky, newGuard;
    CameraPose guard;
    float borderLeft, borderBottom, borderRight, borderTop, borderStrength;
    int releaseSequence, worldAnnotations, historyReady, cleanHeight;
    int gameFrame, guardFrame;
    CameraTrajectory path;
} CameraFrame;

typedef struct {
    int generation;
    float left, bottom, width, height;
    float sourceLeft, sourceBottom, sourceWidth, sourceHeight;
} CameraView;

typedef struct {
    long long presents, moved, movedInLongestGap;
    double longestGap;
} CameraStats;

static inline float camera_clampf(float v, float lo, float hi) { return v < lo ? lo : v > hi ? hi : v; }
static inline double camera_clampd(double v, double lo, double hi) { return v < lo ? lo : v > hi ? hi : v; }
static inline int camera_clampi(int v, int lo, int hi) { return v < lo ? lo : v > hi ? hi : v; }

/* ONI's world limits (ConstrainToWorld) as the trajectory carries them. */
static inline CameraPose camera_constrained(const CameraTrajectory *t, CameraPose view)
{
    float my = .34f * view.size, mx = my * t->aspect;
    if (t->width > 0 && t->height > 0 && 2 * mx <= t->width && 2 * my <= t->height) {
        view.x = camera_clampf(view.x, t->left + mx, t->left + t->width - mx);
        view.y = camera_clampf(view.y, t->bottom + my, (t->bottom + t->height) * 1.1f - my);
    }
    return view;
}

static inline CameraPose camera_at(const CameraTrajectory *t, double now)
{
    double age = now - t->start;
    if (age < 0) age = 0;
    if (age <= 0 && t->duration > 0) return t->from;
    double pan = 1, zoom = 1, travel = t->driveTime;
    if (age < t->duration) {
        double linear = age / t->duration;
        zoom = t->zoomRate > 0 ? -expm1(-t->zoomRate * age) : linear;
        pan = t->panRate == t->zoomRate ? zoom : t->panRate > 0 ? -expm1(-t->panRate * age) : linear;
        if (t->driveTime > 0)
            travel = age <= t->driveTime ? age - pan / t->panRate :
                t->driveTime - (exp(-t->panRate * (age - t->driveTime)) - (1 - pan)) / t->panRate;
    }
    double size = t->from.size + (t->to.size - t->from.size) * zoom;
    if (t->zoomBias != 0 && age < t->duration)
        size += t->zoomBias * (1 - zoom) * -expm1(-50 * age) / 50;
    double anchored = (t->from.size - size) - (t->from.size - t->to.size) * pan;
    CameraPose p = {
        (float)(t->from.x + (t->to.x - t->from.x) * pan + t->driveX * travel + t->zoomAnchorX * anchored),
        (float)(t->from.y + (t->to.y - t->from.y) * pan + t->driveY * travel + t->zoomAnchorY * anchored),
        (float)size,
    };
    return camera_constrained(t, p);
}

/* The pose under a held drag: the pointer (u, v in 0..1, v up) is newer than the game frame. */
static inline CameraPose camera_dragged(const CameraFrame *f, float u, float v, float size, float aspect)
{
    CameraPose p = { f->anchorX - (u - .5f) * 2 * size * aspect, f->anchorY - (v - .5f) * 2 * size, size };
    return camera_constrained(&f->path, p);
}

static inline int camera_same_pose(CameraPose a, CameraPose b) { return a.x == b.x && a.y == b.y && a.size == b.size; }

static inline int camera_past_history_anchor(CameraPose camera, CameraPose anchor)
{
    return !anchor.size || fabsf(camera.x - anchor.x) > .35f * anchor.size ||
        fabsf(camera.y - anchor.y) > .35f * anchor.size ||
        camera.size > 1.3f * anchor.size || anchor.size > 1.3f * camera.size;
}

/* The photographs' order, newest observation first (async-camera.cpp's photographed): slots 0
 * and 1 are the two detail views, 2 the guard. */
enum { CAMERA_GUARD_SLOT = 2 };
typedef struct {
    unsigned frames[3];
    int order[3];
} CameraPhotos;

static inline void camera_photographed(CameraPhotos *p, int newest, int slot, int taken, int now)
{
    p->frames[slot] = (unsigned)taken;
    p->order[0] = newest;
    p->order[1] = newest ^ 1;
    p->order[2] = CAMERA_GUARD_SLOT;
    for (int i = 1; i < 3; ++i)
        for (int j = i; j > 0 && (unsigned)now - p->frames[p->order[j]] < (unsigned)now - p->frames[p->order[j - 1]]; --j) {
            int s = p->order[j];
            p->order[j] = p->order[j - 1];
            p->order[j - 1] = s;
        }
}

/* The display tick a picture is drawn for (async-camera.cpp's draw): motion advances by whole
 * refreshes from the last tick, with its phase corrected slowly toward the wake-up time. */
static inline double camera_tick(double now, double lastTick, double period)
{
    if (!(lastTick > 0) || now - lastTick >= 4 * period) return now;
    double slots = floor((now - lastTick) / period + .5);
    if (slots < 0) slots = 0;
    double nominal = lastTick + slots * period;
    double tick = nominal + camera_clampd(now - nominal, -.5 * period, .5 * period) / 32;
    return tick > lastTick ? tick : lastTick;
}

static inline double camera_period(int hz) { return 1.0 / camera_clampi(hz, 24, 1000); }

/* The display pass's constants (the HLSL cbuffer, 40 floats): `next` the pose shown, `delta`
 * the pointer's movement since the game frame in pixels, `photos` the photographs' poses in
 * the shader's order (size 0: none), `sky` the cached sky mode, `colony`: a colony picture is
 * bound, `warning`: the border artwork is. */
typedef float CameraConstants[40];
static inline void camera_display_constants(const CameraFrame *f, CameraPose next, int dx, int dy,
    const CameraPose photos[3], int colony, int sky, int warning, CameraConstants cb)
{
    float aspect = (float)f->width / f->height;
    float scale = next.size / f->camera.size, pixels = f->height / (2 * f->camera.size);
    for (int i = 0; i < 40; i++) cb[i] = 0;
    cb[0] = (next.x - f->camera.x) * pixels + (1 - scale) * f->width * .5f;
    cb[1] = -(next.y - f->camera.y) * pixels + (1 - scale) * f->height * .5f;
    cb[2] = scale;
    cb[3] = scale;
    cb[4] = (float)f->width;
    cb[5] = (float)f->height;
    cb[8] = (float)f->width;
    cb[9] = (float)f->height;
    cb[10] = warning && f->hasSky == 1 ? f->borderStrength : 0;
    cb[11] = f->hasSky && next.x == f->camera.x && next.y == f->camera.y && next.size == f->camera.size;
    cb[12] = (f->borderLeft - next.x + next.size * aspect) * f->height / (2 * next.size);
    cb[13] = (next.y + next.size - f->borderTop) * f->height / (2 * next.size);
    cb[14] = (f->borderRight - next.x + next.size * aspect) * f->height / (2 * next.size);
    cb[15] = (next.y + next.size - f->borderBottom) * f->height / (2 * next.size);
    cb[16] = (float)dx;
    cb[17] = (float)dy;
    cb[18] = (float)f->hasPointer;
    cb[19] = (float)((colony ? 1 : 0) | (sky * 2));
    cb[20] = (next.x - next.size * aspect - f->mapLeft) / f->mapWidth;
    cb[21] = (next.y + next.size - f->mapBottom) / f->mapHeight;
    cb[22] = 2 * next.size / (f->height * f->mapWidth);
    cb[23] = -2 * next.size / (f->height * f->mapHeight);
    float *uv[3] = { cb + 24, cb + 28, cb + 36 };
    for (int i = 0; i < 3; ++i) {
        CameraPose pose = photos[i];
        if (!pose.size) { uv[i][0] = -2; continue; }
        uv[i][0] = .5f + (next.x - pose.x - next.size * aspect) / (2 * pose.size * aspect);
        uv[i][1] = .5f + (pose.y - next.y - next.size) / (2 * pose.size);
        uv[i][2] = next.size / (pose.size * f->width);
        uv[i][3] = next.size / (pose.size * f->height);
    }
    cb[32] = (float)f->pointerLeft;
    cb[33] = (float)f->pointerTop;
    cb[34] = (float)f->pointerRight;
    cb[35] = (float)f->pointerBottom;
}

/* What the display shows for a pose (camera_read). */
static inline CameraView camera_shown(const CameraFrame *f, CameraPose next)
{
    float aspect = (float)f->width / f->height;
    CameraView v = { f->generation, next.x - next.size * aspect, next.y - next.size, 2 * next.size * aspect, 2 * next.size,
        f->camera.x - f->camera.size * aspect, f->camera.y - f->camera.size, 2 * f->camera.size * aspect, 2 * f->camera.size };
    return v;
}

/* The handovers' diagnostics (camera_stats): the longest wait between two game pictures, and
 * the moved pictures presented during it. */
typedef struct {
    long long presents, moved, movedSinceHandover, movedInLongestGap;
    double lastHandover, longestGap;
} CameraCounters;

static inline void camera_count_handover(CameraCounters *c, double now)
{
    if (c->lastHandover > 0 && now - c->lastHandover > c->longestGap) {
        c->longestGap = now - c->lastHandover;
        c->movedInLongestGap = c->movedSinceHandover;
    }
    c->lastHandover = now;
    c->movedSinceHandover = 0;
}

static inline void camera_count_present(CameraCounters *c, int moved)
{
    c->presents++;
    if (moved) { c->moved++; c->movedSinceHandover++; }
}

static inline CameraStats camera_take_stats(CameraCounters *c)
{
    CameraStats s = { c->presents, c->moved, c->movedInLongestGap, c->longestGap };
    c->presents = c->moved = c->movedInLongestGap = 0;
    c->longestGap = 0;
    return s;
}

/* The handover image's size for a w x h picture (VkDxgiTarget.Prepare's shared texture): two
 * columns, three rows, and the clean history strip when the frame carries one. */
static inline int camera_history_rows(int height, int limit)
{
    return camera_clampi(limit - 3 * height, 0, height);
}

#endif
