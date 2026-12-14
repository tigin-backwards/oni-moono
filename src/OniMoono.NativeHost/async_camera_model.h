/* The async camera's display model in C (async_camera_linux.c; the test in
 * async_camera_test.c): the camera trajectory (async_camera_law.h), the frame handed over each game frame, and the
 * display pass's constants. A port of async-camera.cpp's (the Windows display thread's), whose
 * structures and arithmetic it keeps; NativeAsyncCamera.Frame and CameraTrajectory are the
 * managed side of the same layout. Nothing here touches Vulkan, the window or the clock. */
#ifndef ASYNC_CAMERA_MODEL_H
#define ASYNC_CAMERA_MODEL_H

#include <math.h>
#include <stdint.h>

#include "async_camera_law.h"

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
    int newLead, leadRow;           /* the lead (AsyncCamera.LeadCapture): its two references at leadRow */
    CameraPose lead;
    int cache;                      /* keep a world cache of the frames (storeCache): 0 or 1 */
    unsigned char keysWithoutFocus; /* held keys the window's focus does not let go (the e2e driver's) */
    unsigned char cameraKeys;       /* CAMERA_KEYS_*: what held pan keys and the wheel do now (the sandbox's launcher) */
    unsigned short inputSequence;   /* key and wheel events the game took before this frame, mod 65536 */
    CameraTrajectory path;
    int renderHeight;               /* the game's render target's rows (the pointer counts them); height is the picture's */
} CameraFrame;

/* ONI's world projection is the game camera's (the trajectory's aspect): the picture can be
 * stretched to another aspect ratio (async-camera.cpp's Frame::aspect). */
static inline float camera_frame_aspect(const CameraFrame *f)
{
    return f->path.aspect > 0 ? f->path.aspect : (float)f->width / f->height;
}

/* CameraFrame.cameraKeys: held pan keys move the camera; the wheel zooms it (the pointer is
 * over the map, no panel takes the wheel). */
enum { CAMERA_KEYS_PAN = 1, CAMERA_KEYS_WHEEL = 2 };

typedef struct {
    int generation;
    float left, bottom, width, height;
    float sourceLeft, sourceBottom, sourceWidth, sourceHeight;
} CameraView;

typedef struct {
    long long presents, moved, movedInLongestGap;
    double longestGap;
    /* Windows only (async-camera.cpp's Stats): how long handovers held the display, the draws
     * that waited for them, and DXGI's raw frame statistics. Zero here. */
    long long heldHandovers;
    double handoverHeldMean, handoverHeldMax;
    long long blockedDraws;
    double blockedMax;
    long long dxgiPresents, dxgiRefreshes, dxgiSkipped, dxgiFailed;
    long long latePictures, lateAfterHandover;
    long long fillPictures;
    double fillFrame, fillLead, fillWorst, fillReal, fillRealWorst;
    /* Windows only (async-camera.cpp): DXGI's presentation mode (IDXGISwapChainMedia) of the
     * latest present at each frame statistics read: composed by DWM, on a hardware overlay
     * plane, none of them, composition failed. Zero here. */
    long long modeComposed, modeOverlay, modeNone, modeFailed;
} CameraStats;

static inline float camera_clampf(float v, float lo, float hi) { return v < lo ? lo : v > hi ? hi : v; }
static inline double camera_clampd(double v, double lo, double hi) { return v < lo ? lo : v > hi ? hi : v; }
static inline int camera_clampi(int v, int lo, int hi) { return v < lo ? lo : v > hi ? hi : v; }

static inline CameraPose camera_constrained(const CameraTrajectory *t, CameraPose view) { return camera_law_constrain(t, view); }
static inline CameraPose camera_at(const CameraTrajectory *t, double now) { return camera_law_at(t, now); }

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
/* Four photographs (the two detailed views, the guard, the lead), the three youngest bound. On
 * the same game frame the detailed view first (inside it the frame's own picture is drawn), then
 * the guard, then the lead. One never taken counts as taken at frame 0. */
enum { CAMERA_GUARD_SLOT = 2, CAMERA_LEAD_SLOT = 3 };
typedef struct {
    unsigned frames[4];
    int order[4];
} CameraPhotos;

static inline void camera_photographed(CameraPhotos *p, int newest, int slot, int taken, int now)
{
    p->frames[slot] = (unsigned)taken;
    p->order[0] = newest;
    p->order[1] = newest ^ 1;
    p->order[2] = CAMERA_GUARD_SLOT;
    p->order[3] = CAMERA_LEAD_SLOT;
    for (int i = 1; i < 4; ++i)
        for (int j = i; j > 0 && (unsigned)now - p->frames[p->order[j]] < (unsigned)now - p->frames[p->order[j - 1]]; --j) {
            int s = p->order[j];
            p->order[j] = p->order[j - 1];
            p->order[j - 1] = s;
        }
}

/* The display tick a picture is drawn for (async-camera.cpp's draw): motion advances by whole
 * refreshes from the last tick, with its phase corrected slowly toward the wake-up time. A
 * picture presented less than half a refresh after the last one (an input event waking the
 * thread, a present that came late) still takes a refresh of its own: with a sync interval of 1
 * it shows after the last one, so it is drawn for the refresh after the last one's, not for the
 * same one, which showed the view a refresh behind (a 30 px speed step at a fast pan). */
static inline double camera_tick(double now, double lastTick, double period)
{
    if (!(lastTick > 0) || now - lastTick >= 4 * period) return now;
    double slots = floor((now - lastTick) / period + .5);
    if (slots < 1) slots = 1;
    double nominal = lastTick + slots * period;
    double tick = nominal + camera_clampd(now - nominal, -.5 * period, .5 * period) / 32;
    return tick > lastTick ? tick : lastTick;
}

static inline double camera_period(int hz) { return 1.0 / camera_clampi(hz, 24, 1000); }
/* The period to pace by: the display's own refresh cycle (VK_GOOGLE_display_timing, ns; 0 when
 * unknown) when it fits the mode's whole-Hz rate (59 for 59.94 Hz), else the mode's. */
static inline double camera_period_of(int hz, unsigned long long cycle)
{
    double nominal = camera_period(hz), measured = cycle * 1e-9;
    return cycle && fabs(measured / nominal - 1) <= 0.03 ? measured : nominal;
}

/* The display pass's constants (the HLSL cbuffer, 48 floats; the world cache's last 8 are the camera's own): `next` the pose shown, `delta`
 * the pointer's movement since the game frame in pixels, `photos` the photographs' poses in
 * the shader's order (size 0: none), `sky` the cached sky mode, `colony`: a colony picture is
 * bound, `warning`: the border artwork is. */
typedef float CameraConstants[48];
static inline void camera_display_constants(const CameraFrame *f, CameraPose next, int dx, int dy,
    const CameraPose photos[3], int colony, int sky, int warning, CameraConstants cb)
{
    float aspect = camera_frame_aspect(f);
    float scale = next.size / f->camera.size;
    float pixelsX = f->width / (2 * f->camera.size * aspect), pixelsY = f->height / (2 * f->camera.size);
    for (int i = 0; i < 48; i++) cb[i] = 0;
    cb[0] = (next.x - f->camera.x) * pixelsX + (1 - scale) * f->width * .5f;
    cb[1] = -(next.y - f->camera.y) * pixelsY + (1 - scale) * f->height * .5f;
    cb[2] = scale;
    cb[3] = scale;
    cb[4] = (float)f->width;
    cb[5] = (float)f->height;
    cb[8] = (float)f->width;
    cb[9] = (float)f->height;
    cb[10] = warning && f->hasSky == 1 ? f->borderStrength : 0;
    cb[11] = f->hasSky && next.x == f->camera.x && next.y == f->camera.y && next.size == f->camera.size;
    cb[12] = (f->borderLeft - next.x + next.size * aspect) * f->width / (2 * next.size * aspect);
    cb[13] = (next.y + next.size - f->borderTop) * f->height / (2 * next.size);
    cb[14] = (f->borderRight - next.x + next.size * aspect) * f->width / (2 * next.size * aspect);
    cb[15] = (next.y + next.size - f->borderBottom) * f->height / (2 * next.size);
    cb[16] = (float)dx;
    cb[17] = (float)dy;
    cb[18] = (float)f->hasPointer;
    cb[19] = (float)((colony ? 1 : 0) | (sky * 2));
    cb[20] = (next.x - next.size * aspect - f->mapLeft) / f->mapWidth;
    cb[21] = (next.y + next.size - f->mapBottom) / f->mapHeight;
    cb[22] = 2 * next.size * aspect / (f->width * f->mapWidth);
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
    float aspect = camera_frame_aspect(f);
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
    CameraStats s = { c->presents, c->moved, c->movedInLongestGap, c->longestGap, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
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
