/* The async camera's motion between game frames: ONI's own per-frame camera rule
 * (CameraController.NormalCamUpdate and ConstrainToWorld, U60 766861), stepped at the game's
 * frame time from the pose the game rendered and interpolated between steps. At the next game
 * frame's time it lands on the pose that frame renders, given the same input and frame time.
 * C and C++ (async-camera.cpp, async_camera_model.h); the managed copy is CameraTrajectory in
 * AsyncCamera.cs, which also computes `duration` (camera_law_settle). Keep the three in step. */
#ifndef ASYNC_CAMERA_LAW_H
#define ASYNC_CAMERA_LAW_H

#include <math.h>

typedef struct { float x, y, size; } CameraPose;

/* A trajectory on the display clock (QueryPerformanceCounter seconds on Windows,
 * CLOCK_MONOTONIC on Linux: the managed Stopwatch's). frameTime > 0: ONI's rule from `from`, the
 * pose the game rendered at `start`, until `duration` (it settles); frameTime 0: from `from` to
 * `to` in a straight line over `duration` (a released drag, a still camera). */
typedef struct CameraTrajectory {
    double start, duration;
    CameraPose from, to;          /* to: the flight's target position and the target zoom */
    float frameTime, smoothDt;    /* the game's frame time and its smoothDt after `from` */
    float zoomRate, flight;       /* zoomSpeed (or its override); 1: isTargetPosSet */
    float anchorX, anchorY;       /* the zoom's point under the cursor: (u - .5) * 2 * aspect, (v - .5) * 2 */
    float panX, panY;             /* keyPanDelta */
    float driveX, driveY;         /* held pan keys, -1, 0 or 1 */
    float panSpeed, easing;       /* keyPanningSpeed / 20, keyPanningEasing */
    float driveFrames;            /* frames the held keys are assumed held for (INFINITY: until the next frame) */
    float left, bottom, width, height, aspect; /* ConstrainToWorld's limits (width 0: none) */
    float wallClock;              /* 1: the drive's steps are wall-clock (camera_law_step) though driveFrames ends */
    CameraPose velocity;          /* the view's speed at `start` (world units a second), the curve's (camera_law_between) */
    float hasVelocity;            /* 1: `velocity` is known (a rebase or an advance); 0: the first step's own speed */
} CameraTrajectory;

/* freeX, freeY: the step's position before ConstrainToWorld (camera_law_between). */
typedef struct { float x, y, size, smooth, panX, panY; int flight; float freeX, freeY; } CameraLawState;

/* Enough for a minute at 60 Hz; later the pose holds. */
#define CAMERA_LAW_MAX_FRAMES 3600

static inline float camera_law_clamp01(float t) { return t < 0 ? 0 : t > 1 ? 1 : t; }
static inline float camera_law_clampf(float v, float lo, float hi) { return v < lo ? lo : v > hi ? hi : v; }

/* ConstrainToWorld: the inner 34% of the view stays in the world, whose top admits ten percent
 * more; a view wider or taller than the world is not moved. */
static inline CameraPose camera_law_constrain(const CameraTrajectory *t, CameraPose v)
{
    float my = .34f * v.size, mx = my * t->aspect;
    if (t->width > 0 && t->height > 0 && 2 * mx <= t->width && 2 * my <= t->height) {
        v.x = camera_law_clampf(v.x, t->left + mx, t->left + t->width - mx);
        v.y = camera_law_clampf(v.y, t->bottom + my, (t->bottom + t->height) * 1.1f - my);
    }
    return v;
}

/* The share of step `i` (from 1) the keys are held for: 1 through driveFrames, the fraction left
 * of a step camera_law_rebase split, then 0. Whole: a released step's drive was cut there. */
static inline float camera_law_drive(const CameraTrajectory *t, int i)
{
    return t->driveFrames >= i ? 1.f : t->driveFrames > i - 1 ? t->driveFrames - (float)(i - 1) : 0.f;
}

/* Steps that move by the held time: a wall-clock pan's (camera_law_step's rest). */
static inline int camera_law_wall_clock_steps(const CameraTrajectory *t)
{
    return (isinf(t->driveFrames) || t->wallClock != 0) && t->frameTime > 10 * 0.016666666f;
}

/* One NormalCamUpdate with the frame time, then ConstrainToWorld. `drive`: the share of the step
 * the keys are held for (camera_law_drive). */
static inline void camera_law_step(const CameraTrajectory *t, CameraLawState *s, float drive)
{
    float dt = t->frameTime;
    s->smooth = s->smooth * 2.f / 3.f + dt / 3.f;
    float key = t->panSpeed * s->size * fminf(dt / 0.016666666f, 10.f);
    float size = s->size + (t->to.size - s->size) * camera_law_clamp01(t->zoomRate * fminf(s->smooth, .3f));
    float dx, dy;
    if (s->flight) {
        float k = camera_law_clamp01(t->zoomRate * s->smooth);
        dx = (s->x + (t->to.x - s->x) * k) - s->x;
        dy = (s->y + (t->to.y - s->y) * k) - s->y;
        if (sqrtf(dx * dx + dy * dy) < .001f) {
            s->flight = 0;
            dx = t->to.x - s->x;
            dy = t->to.y - s->y;
        }
    } else {
        /* The point under the cursor stays put as the size changes. */
        dx = t->anchorX * (s->size - size);
        dy = t->anchorY * (s->size - size);
    }
    float x = s->x + dx, y = s->y + dy;
    if (drive > 0 && (t->driveX != 0 || t->driveY != 0)) {
        s->panX += t->driveX * key * drive;
        s->panY += t->driveY * key * drive;
        s->flight = 0;
    }
    float e = camera_law_clamp01(s->smooth * t->easing);
    float px = s->panX * e, py = s->panY * e;
    s->panX -= px;
    s->panY -= py;
    x += px;
    y += py;
    float before = s->size;
    s->size = size;
    if (sqrtf((x - s->x) * (x - s->x) + (y - s->y) * (y - s->y)) > .001f) {
        s->x = x;
        s->y = y;
    }
    /* Wall-clock pan (driveFrames infinite, AsyncCameraView.AccountForHeldPan): a frame over ten
     * 60 Hz steps also moves the camera by the last frame's pan speed over the frame time, less
     * the ten steps ONI added at the new size. A release (camera_law_wall_clock_released) keeps
     * that for the steps the keys drove: ending it at the release dropped it from every step
     * since the trajectory's start, and at 1 to 3 fps the view stepped back 600 to 1100 px. */
    if (drive > 0 && camera_law_wall_clock_steps(t)) {
        float rest = drive * t->panSpeed * (before * dt / 0.016666666f - size * 10.f);
        s->x += t->driveX * rest;
        s->y += t->driveY * rest;
    }
    s->freeX = s->x;
    s->freeY = s->y;
    CameraPose p = { s->x, s->y, s->size };
    p = camera_law_constrain(t, p);
    s->x = p.x;
    s->y = p.y;
}

static inline CameraLawState camera_law_begin(const CameraTrajectory *t)
{
    CameraLawState s = { t->from.x, t->from.y, t->from.size, t->smoothDt, t->panX, t->panY, t->flight != 0, t->from.x, t->from.y };
    return s;
}

/* The steps around the one under way: `a` (step n) to `b` (n + 1), with `before` (n - 1, when
 * n > 0) and `after` (n + 2) for the curve's speed at both ends (camera_law_between). Where the
 * keys' drive ends at `a` or `b` (a key let go: camera_law_releasing), `aHeld` and `bHeld` are
 * the step after it with the keys still held: the curve keeps the held pan's speed to the step
 * the drive ends at, so a release leaves the part of the step the display showed as it was. */
typedef struct { CameraLawState before, a, b, after, aHeld, bHeld; int n; } CameraLawSpan;

static inline int camera_law_drive_ends(const CameraTrajectory *t, int i)
{
    return (t->driveX != 0 || t->driveY != 0) && i > 0 && camera_law_drive(t, i) > 0 && !(camera_law_drive(t, i + 1) > 0);
}

static inline void camera_law_span(const CameraTrajectory *t, int n, CameraLawSpan *w)
{
    CameraLawState s = camera_law_begin(t);
    w->before = s;
    for (int i = 1; i <= n; i++) {
        w->before = s;
        camera_law_step(t, &s, camera_law_drive(t, i));
    }
    w->a = s;
    w->aHeld = s;
    if (camera_law_drive_ends(t, n)) camera_law_step(t, &w->aHeld, 1);
    camera_law_step(t, &s, camera_law_drive(t, n + 1));
    w->b = s;
    w->bHeld = s;
    camera_law_step(t, &s, camera_law_drive(t, n + 2));
    w->after = s;
    if (camera_law_drive_ends(t, n + 1)) camera_law_step(t, &w->bHeld, 1);
    else w->bHeld = s;
    w->n = n;
}

/* The curve's speed at a step between the moves into and out of it (a step's worth each):
 * their harmonic mean (Fritsch-Butland), none where the motion turns or stops. */
static inline float camera_law_tangent(float into, float outOf)
{
    return into * outOf > 0 ? 2 * into * outOf / (into + outOf) : 0;
}

/* A step's speed at its start, `speed`, at most twice its move and none against it: the view
 * never goes back, and its speed within the step does not dip and rise again. With
 * Fritsch-Carlson's bound, three times, the step after a pan key's release at 15 fps slowed from
 * 54 to 10 px a refresh and sped up to 11. */
static inline float camera_law_start_tangent(float speed, float move)
{
    if (!(speed * move > 0)) return 0;
    float limit = 2 * fabsf(move);
    return speed > limit ? limit : speed < -limit ? -limit : speed;
}

static inline float camera_law_hermite(float a, float b, float ma, float mb, float r)
{
    float u = 1 - r;
    return a + (b - a) * (r * r * (3 - 2 * r)) + ma * (r * u * u) - mb * (r * r * u);
}

static inline float camera_law_hermite_slope(float a, float b, float ma, float mb, float r)
{
    float u = 1 - r;
    return (b - a) * (6 * r * u) + ma * (u * (1 - 3 * r)) + mb * (r * (3 * r - 2));
}

/* The curve's speeds at the span's two steps, a step's worth each: the move each step makes
 * is to the next step's pose before ConstrainToWorld. At the start, the speed the view had
 * there (`velocity`) when known; else, and from rest, the speed that changes evenly over the
 * first step to the next one's (its move twice, less that speed), so a key or a wheel turn from
 * rest answers about as soon as on straight lines. The first step's own speed there made ONI's
 * ease-in of a pan key slow in the middle of the first step (37 to 32 to 34 px a refresh). */
static inline void camera_law_tangents(const CameraTrajectory *t, const CameraLawSpan *w, CameraPose *ma, CameraPose *mb)
{
    CameraPose d = { w->b.freeX - w->a.x, w->b.freeY - w->a.y, w->b.size - w->a.size };
    CameraPose e = { w->bHeld.freeX - w->b.x, w->bHeld.freeY - w->b.y, w->bHeld.size - w->b.size };
    mb->x = camera_law_tangent(d.x, e.x);
    mb->y = camera_law_tangent(d.y, e.y);
    mb->size = camera_law_tangent(d.size, e.size);
    if (w->n > 0) {
        CameraPose o = { w->aHeld.freeX - w->a.x, w->aHeld.freeY - w->a.y, w->aHeld.size - w->a.size };
        int held = camera_law_drive_ends(t, w->n);
        if (!held) o = d;
        ma->x = camera_law_start_tangent(camera_law_tangent(w->a.freeX - w->before.x, o.x), d.x);
        ma->y = camera_law_start_tangent(camera_law_tangent(w->a.freeY - w->before.y, o.y), d.y);
        ma->size = camera_law_start_tangent(camera_law_tangent(w->a.size - w->before.size, o.size), d.size);
    } else if (t->hasVelocity != 0 && (t->velocity.x != 0 || t->velocity.y != 0 || t->velocity.size != 0)) {
        ma->x = camera_law_start_tangent(t->velocity.x * t->frameTime, d.x);
        ma->y = camera_law_start_tangent(t->velocity.y * t->frameTime, d.y);
        ma->size = camera_law_start_tangent(t->velocity.size * t->frameTime, d.size);
    } else {
        ma->x = camera_law_start_tangent(2 * d.x - mb->x, d.x);
        ma->y = camera_law_start_tangent(2 * d.y - mb->y, d.y);
        ma->size = camera_law_start_tangent(2 * d.size - mb->size, d.size);
    }
}

/* The pose `r` of the way from the span's step `a` to the next one, `b`: a curve (cubic Hermite)
 * through the steps' poses rather than a straight line, so the speed changes smoothly from one
 * step to the next. At 15 fps a pan key's release slowed in stairs, 36 to 13 to 4 to 1 px a
 * refresh for four refreshes each, where ONI at 60 fps slows 36, 30, 25. The curve goes to where
 * `b` was before ConstrainToWorld, then is constrained: at a world edge the view goes on at the
 * step's speed and stops there, as the game's frames do, rather than crawling the step's last
 * stretch (30 px a refresh slowed to 2 to 5 over the last frame's refreshes). At r 0 and 1 it is
 * the steps' own poses. `free`: the pose before ConstrainToWorld, and `line` the straight line's
 * (the pan left between steps goes with it: camera_law_rebase). */
static inline CameraPose camera_law_curve(const CameraTrajectory *t, const CameraLawSpan *w, float r, CameraPose *free, CameraPose *line)
{
    CameraPose ma, mb;
    camera_law_tangents(t, w, &ma, &mb);
    CameraPose p = { camera_law_hermite(w->a.x, w->b.freeX, ma.x, mb.x, r), camera_law_hermite(w->a.y, w->b.freeY, ma.y, mb.y, r),
                     camera_law_hermite(w->a.size, w->b.size, ma.size, mb.size, r) };
    if (free) *free = p;
    if (line) {
        line->x = w->a.x + (w->b.freeX - w->a.x) * r;
        line->y = w->a.y + (w->b.freeY - w->a.y) * r;
        line->size = w->a.size + (w->b.size - w->a.size) * r;
    }
    return camera_law_constrain(t, p);
}

static inline CameraPose camera_law_between(const CameraTrajectory *t, const CameraLawSpan *w, float r)
{
    return camera_law_curve(t, w, r, 0, 0);
}

/* The view's speed `r` of the way through the span (world units a second); none along an axis
 * ConstrainToWorld holds. */
static inline CameraPose camera_law_velocity(const CameraTrajectory *t, const CameraLawSpan *w, float r)
{
    CameraPose ma, mb, free;
    camera_law_tangents(t, w, &ma, &mb);
    CameraPose held = camera_law_curve(t, w, r, &free, 0);
    float k = t->frameTime > 0 ? 1 / t->frameTime : 0;
    CameraPose v = { held.x != free.x ? 0 : camera_law_hermite_slope(w->a.x, w->b.freeX, ma.x, mb.x, r) * k,
                     held.y != free.y ? 0 : camera_law_hermite_slope(w->a.y, w->b.freeY, ma.y, mb.y, r) * k,
                     camera_law_hermite_slope(w->a.size, w->b.size, ma.size, mb.size, r) * k };
    return v;
}

static inline CameraPose camera_law_at(const CameraTrajectory *t, double now)
{
    double age = now - t->start;
    if (age < 0) age = 0;
    if (!(t->frameTime > 0)) {
        CameraPose p = t->to;
        if (t->duration > 0 && age < t->duration) {
            float r = (float)(age / t->duration);
            p.x = t->from.x + (t->to.x - t->from.x) * r;
            p.y = t->from.y + (t->to.y - t->from.y) * r;
            p.size = t->from.size + (t->to.size - t->from.size) * r;
        }
        return camera_law_constrain(t, p);
    }
    if (age > t->duration) age = t->duration;
    double frames = age / t->frameTime;
    if (frames > CAMERA_LAW_MAX_FRAMES) frames = CAMERA_LAW_MAX_FRAMES;
    int n = (int)frames;
    float r = (float)(frames - n);
    if (r <= 0) {
        CameraLawState s = camera_law_begin(t);
        for (int i = 1; i <= n; i++) camera_law_step(t, &s, camera_law_drive(t, i));
        CameraPose a = { s.x, s.y, s.size };
        return a;
    }
    CameraLawSpan w;
    camera_law_span(t, n, &w);
    return camera_law_between(t, &w, r);
}

/* Seconds after `start` until the rule moves the view less than `epsilon` (world units) a
 * frame with no key held; INFINITY while keys are held for good. */
static inline double camera_law_settle(const CameraTrajectory *t, float epsilon)
{
    if (!(t->frameTime > 0)) return t->duration;
    if (isinf(t->driveFrames) && (t->driveX != 0 || t->driveY != 0)) return INFINITY;
    CameraLawState s = camera_law_begin(t);
    for (int i = 1; i <= CAMERA_LAW_MAX_FRAMES; i++) {
        float drive = camera_law_drive(t, i);
        CameraLawState was = s;
        camera_law_step(t, &s, drive);
        /* A flight or pan held at the world's edge goes on in the game's state but not on screen. */
        int still = fabsf(s.x - was.x) < epsilon && fabsf(s.y - was.y) < epsilon && fabsf(s.size - was.size) < epsilon;
        if (still && !(drive > 0 && (t->driveX != 0 || t->driveY != 0))) return (i - 1) * (double)t->frameTime;
    }
    return CAMERA_LAW_MAX_FRAMES * (double)t->frameTime;
}

/* The keys let go at `now` (the window lost the focus, which releases them): the frames up to
 * now, and the one being shown on the way to, keep them (the view does not jump back); the rest
 * ease out what they added. `epsilon` as camera_law_settle's. */
static inline void camera_law_release(CameraTrajectory *t, double now, float epsilon)
{
    if (!(t->frameTime > 0) || !isinf(t->driveFrames)) return;
    t->wallClock = 1;
    double age = now - t->start;
    t->driveFrames = age > 0 ? (float)ceil(age / t->frameTime) : 0;
    t->duration = camera_law_settle(t, epsilon);
}

/* camera_law_settle's epsilon: 1/256 of a screen pixel, so what it leaves out stays far below one. */
static inline float camera_law_epsilon(float size, int height) { return 2 * size / (256.f * (height > 0 ? height : 1440)); }

/* A game frame whose trajectory lands away from the view shown (the game moved its camera
 * itself: an Automated Notifier's or a message's camera focus, a frame after a long stall the
 * trajectory could not foresee) cuts the picture there. The display eases that difference out
 * instead, over the game's frame time (until the next frame, which lands on its own pose):
 * the view is the trajectory's pose plus the difference left, falling from all of it to none. */
typedef struct { double start, duration; float dx, dy, dsize; } CameraGlide;

/* What the next display tick is for. During motion keep the refresh deadline across
 * handovers. At rest the timer only polls the pointer: a new frame can go first. */
typedef enum { CAMERA_WAIT_FRAME, CAMERA_POLL_POINTER, CAMERA_WAIT_REFRESH } CameraWait;

static inline CameraWait camera_wait(const CameraTrajectory *path, const CameraGlide *glide, double now, int drag, int pointer)
{
    if (drag || now < path->start + path->duration || (glide->duration > 0 && now < glide->start + glide->duration))
        return CAMERA_WAIT_REFRESH;
    return pointer ? CAMERA_POLL_POINTER : CAMERA_WAIT_FRAME;
}

/* During a drag the live pointer replaces the trajectory's center, so the trajectory is not
 * what was shown. Easing between two such trajectories can reveal a hidden offset on the first
 * refresh after the up: a handover into a drag or within one glides nothing, the grip supplies
 * its own continuous handover (CAMERA_HANDOVER_GRIP). At the drag's end (a game frame without
 * the button, or the launcher's steer of the up) the picture drawn last is where the view was:
 * the handover measures its jump from that picture and eases from it
 * (CAMERA_HANDOVER_FROM_DRAWN), so a gap between the held view and the game's release pose (an
 * up the launcher did not steer, raw input off, Wayland) neither cuts nor goes uncounted.
 * Without a drag either side, the trajectories meet as usual (CAMERA_HANDOVER_PATH). Any glide
 * left from before is dropped but the path's. */
enum { CAMERA_HANDOVER_GRIP, CAMERA_HANDOVER_PATH, CAMERA_HANDOVER_FROM_DRAWN };

static inline int camera_glide_tracks_path(CameraGlide *g, int previousButton, int nextButton)
{
    if (!previousButton && !nextButton) return CAMERA_HANDOVER_PATH;
    g->duration = 0;
    return previousButton && !nextButton ? CAMERA_HANDOVER_FROM_DRAWN : CAMERA_HANDOVER_GRIP;
}

/* The pose the display draws while pan buttons going down have their grip read and not yet
 * steered (`holds` of them; camera_grip): the picture drawn last (`drawn`, for `drawnFor`), which
 * the grip was read from, while it shows the same game view (`sameView`); else `next`, the pose
 * the display was going to draw. A picture drawn past the grip in between stepped back up to a
 * refresh's motion once the grip's steer came. */
static inline CameraPose camera_grip_hold(int holds, double drawnFor, int sameView, CameraPose drawn, CameraPose next)
{
    return holds > 0 && drawnFor > 0 && sameView ? drawn : next;
}

/* Glides shorter than this many screen pixels cut. */
#define CAMERA_GLIDE_MIN_PIXELS 2.0
#define CAMERA_GLIDE_SHORTEST (1 / 120.0)
#define CAMERA_GLIDE_LONGEST 0.1

static inline CameraPose camera_glided(const CameraGlide *g, CameraPose p, double now)
{
    if (!(g->duration > 0) || !(now < g->start + g->duration)) return p;
    double r = now <= g->start ? 0 : (now - g->start) / g->duration;
    /* 1 - smoothstep: no jump in speed where it starts or ends. */
    float left = (float)(1 - r * r * (3 - 2 * r));
    p.x += g->dx * left;
    p.y += g->dy * left;
    p.size += g->dsize * left;
    return p;
}

/* A frame handed over at `now`: from `was` (the view shown then, with any glide left) to `is`
 * (the new trajectory's pose then), `pixels` apart on the screen. Returns 1 when it glides. */
static inline int camera_glide_start(CameraGlide *g, CameraPose was, CameraPose is, double pixels, const CameraTrajectory *next, double now)
{
    g->duration = 0;
    if (!(pixels > CAMERA_GLIDE_MIN_PIXELS) || !(was.size > 0) || !isfinite(was.x) || !isfinite(was.y)) return 0;
    double time = next->frameTime > 0 ? next->frameTime : next->duration;
    g->start = now;
    g->duration = time < CAMERA_GLIDE_SHORTEST || !(time == time) ? CAMERA_GLIDE_SHORTEST : time > CAMERA_GLIDE_LONGEST ? CAMERA_GLIDE_LONGEST : time;
    g->dx = was.x - is.x;
    g->dy = was.y - is.y;
    g->dsize = was.size - is.size;
    return 1;
}

#define CAMERA_STEER_GLIDE_MIN_PIXELS (1 / 16.0)

/* A zoom moves the edge of the picture even when the center stands still. */
static inline double camera_pose_gap(CameraPose a, CameraPose b, int height)
{
    if (!(b.size > 0)) return 0;
    double x = a.x - b.x, y = a.y - b.y;
    return (sqrt(x * x + y * y) + fabs(a.size - b.size)) * height / (2.0 * b.size);
}

/* A game frame this many screen pixels away from the view shown starts a camera flight the
 * display could not foresee (a message's or a Duplicant portrait's camera focus, the Home key):
 * ONI took the flight's first step at once (a third to a half of it at 15 fps),
 * and the frame reached the display a frame later still. Eased out over a frame time (at most
 * CAMERA_GLIDE_LONGEST) that came out as 4-6 refreshes of 1,000-1,400 px each and then the
 * flight's own 150 px. Over CAMERA_FLIGHT_GLIDE its fastest refresh moves about as far as ONI's
 * flight at 60 fps (a lerp at zoomSpeed 5, time constant 0.2 s) in its first and fastest frame:
 * the glide's smoothstep peaks at 1.5 times its mean speed, mid-way, where the zoom in has made a
 * world unit more pixels. Over 0.25 s that peak was 1.5 to 1.8 times ONI's at 60 fps. */
#define CAMERA_FLIGHT_GLIDE_PIXELS 500.0
#define CAMERA_FLIGHT_GLIDE 0.4

/* The next frames of such a flight land a little away from the last one's trajectory (ONI's
 * smoothDt moves), and a pan key pressed during it is steered onto another. Restarting the
 * flight's glide from each (over a frame time) stopped its motion and sped it up again: the
 * difference joins the glide under way instead, which keeps its schedule. `shown`: the view shown
 * at `now`, the glide's difference left in it. Not when little of the glide is left or the
 * difference is large beside it (it would come out fast): then it restarts as usual. */
static inline int camera_glide_fold(CameraGlide *g, CameraPose shown, CameraPose is, int height, double now)
{
    if (!(g->duration > CAMERA_GLIDE_LONGEST) || !(now < g->start + g->duration)) return 0;
    double r = now <= g->start ? 0 : (now - g->start) / g->duration;
    float left = (float)(1 - r * r * (3 - 2 * r));
    if (!(left >= 0.25f)) return 0;
    CameraPose under = { shown.x - g->dx * left, shown.y - g->dy * left, shown.size - g->dsize * left };
    if (!(camera_pose_gap(under, is, height) <= 0.25 * camera_pose_gap(shown, under, height))) return 0;
    g->dx = (shown.x - is.x) / left;
    g->dy = (shown.y - is.y) / left;
    g->dsize = (shown.size - is.size) / left;
    return 1;
}

/* A pan button gripped during such a flight's glide (camera_glide_tracks_path drops the glide:
 * `kept` is the one before), or a flight's first frame coming while one is held: the drag pins the
 * view's center to the pointer, but the flight's zoom goes on (ONI's drag cancels the flight, not
 * its zoom), from the size drawn last (`drawn`, for `drawnFor`), on the glide's schedule or over
 * a new CAMERA_FLIGHT_GLIDE when it jumps CAMERA_FLIGHT_GLIDE_PIXELS or more. Cut, the zoom
 * left jumped in one picture: 800 to 2,300 px. Each handover during the drag takes it on. */
static inline void camera_glide_grip_zoom(CameraGlide *g, CameraGlide kept, CameraPose drawn, double drawnFor, int height, const CameraTrajectory *next)
{
    if (!(drawnFor > 0) || !(drawn.size > 0)) return;
    float is = camera_law_at(next, drawnFor).size;
    if (kept.duration > CAMERA_GLIDE_LONGEST && drawnFor < kept.start + kept.duration) {
        double r = drawnFor <= kept.start ? 0 : (drawnFor - kept.start) / kept.duration;
        float left = (float)(1 - r * r * (3 - 2 * r));
        if (left > 0.05f) {
            *g = kept;
            g->dx = g->dy = 0;
            g->dsize = (drawn.size - is) / left;
            return;
        }
    }
    if (is > 0 && fabs(drawn.size - is) * height / (2.0 * is) >= CAMERA_FLIGHT_GLIDE_PIXELS) {
        g->start = drawnFor;
        g->duration = CAMERA_FLIGHT_GLIDE;
        g->dx = g->dy = 0;
        g->dsize = drawn.size - is;
    }
}

/* A new frame on the same path must not restart a correction already in flight.
 * In particular, when a wheel turn first arrives with a frame (no raw steering)
 * we have to catch up with the zoom it already rendered, over several refreshes. */
static inline int camera_glide_handover(CameraGlide *g, const CameraTrajectory *last, const CameraTrajectory *next,
                                        const CameraPose *released, double drawnFor, int height, double now, double *jump)
{
    /* A picture already drawn for the next refresh is ahead of the CPU clock. Starting
     * the correction behind it can show two steps in the first refresh of a zoom. At a
     * drag's end the pointer supplied that picture's center instead of the trajectory. */
    now = fmax(now, drawnFor);
    CameraPose previous = released ? *released : camera_law_at(last, now);
    CameraPose is = camera_law_at(next, now);
    if (g->duration > 0 && now < g->start + g->duration) {
        *jump = camera_pose_gap(previous, is, height);
        if (*jump <= CAMERA_STEER_GLIDE_MIN_PIXELS) return 0;
        if (camera_glide_fold(g, camera_glided(g, previous, now), is, height, now)) return 1;
    }
    CameraPose was = camera_glided(g, previous, now);
    *jump = camera_pose_gap(was, is, height);
    if (!camera_glide_start(g, was, is, *jump, next, now)) return 0;
    if (*jump >= CAMERA_FLIGHT_GLIDE_PIXELS) {
        g->duration = CAMERA_FLIGHT_GLIDE;
        return 1;
    }
    if (next->frameTime > 0 && !next->flight && (is.size - was.size) * (next->to.size - is.size) > 0) {
        /* Smoothstep's peak slope is 1.5. Allow a quarter of the zoom's initial
         * speed for the correction, still subject to the normal upper bound. */
        double speed = next->zoomRate * fabs(next->to.size - was.size);
        if (speed > 0) g->duration = fmin(CAMERA_GLIDE_LONGEST, fmax(g->duration, 6 * fabs(g->dsize) / speed));
    }
    return 1;
}

/* An input event steered from its own time (a pan key let go, CameraSteer) changes the
 * trajectory under the picture already drawn for a later refresh: drawn with the key still held,
 * that picture showed the view past where the new trajectory has it then, and the next one
 * stepped back (10 px at 15 fps). The display eases that difference out from the drawn picture
 * (`drawn`, for `drawnFor`) instead, over the game's frame time, as a game frame's glide; it
 * never jumps back. `pixels`: the two poses apart on the screen. Returns 1 when it glides. */
static inline int camera_glide_steer(CameraGlide *g, CameraPose drawn, double drawnFor, double pixels, const CameraTrajectory *next)
{
    CameraPose is = camera_law_at(next, drawnFor);
    if (!(pixels > CAMERA_STEER_GLIDE_MIN_PIXELS) || !(drawn.size > 0) || !isfinite(drawn.x) || !isfinite(drawn.y)) return 0;
    /* The fold compares two gaps on one screen: any height does. */
    if (camera_glide_fold(g, drawn, is, 1440, drawnFor)) return 1;
    double time = next->frameTime > 0 ? next->frameTime : next->duration;
    g->start = drawnFor;
    g->duration = time < CAMERA_GLIDE_SHORTEST || !(time == time) ? CAMERA_GLIDE_SHORTEST : time > CAMERA_GLIDE_LONGEST ? CAMERA_GLIDE_LONGEST : time;
    g->dx = drawn.x - is.x;
    g->dy = drawn.y - is.y;
    g->dsize = drawn.size - is.size;
    return 1;
}

#endif
