/* The async camera's smoothness while it moves (camera_motion; async-camera.cpp on Windows,
 * async_camera_linux.c on Linux): only pictures presented during motion count. Fixed counters,
 * no allocation; C and C++ alike.
 *
 * - Refresh coverage: moved pictures over the display refreshes that passed between them. A
 *   refresh with no new picture is a missed one. Refreshes come from the display's own counts
 *   where the platform gives them for (nearly) all the moved pictures of a window or burst
 *   (camera_motion_displayed: DXGI's frame statistics, Vulkan's past presentation timing), else
 *   from the CPU's present times over the refresh period. The display's counts can stop coming
 *   (DXGI gives none for long stretches on some setups), so the CPU's estimate is always kept.
 * - Present intervals during motion (CPU time from one moved picture to the next): mean, 99th
 *   percentile (the "1% low"), longest.
 * - Correction snap: at each game frame handed over during motion, how far the view jumps (the
 *   old trajectory's pose against the new one's at that moment), in screen pixels.
 * - Glides: of those snaps, the ones the display eased out over the game's frame time
 *   (async_camera_law.h, camera_glide_start), with their jump before it; they count as no snap.
 * - Steer latency (the sandbox's launcher, which moves the view on a pan key or the wheel
 *   itself): from the input event to the first moved picture presented after it; of them, those
 *   that came while the game sent no frame for CAMERA_MOTION_STALL (a collection, a long frame).
 *
 * A motion burst runs from the first moved picture until four refresh periods pass without one;
 * each completed burst is reported with its own summary. */
#ifndef ASYNC_CAMERA_METRICS_H
#define ASYNC_CAMERA_METRICS_H

#include <math.h>
#include <string.h>

/* Interval histogram: quarter-millisecond buckets up to 100 ms, then one for longer. */
#define CAMERA_MOTION_BUCKETS 401
#define CAMERA_MOTION_BUCKET 0.00025
#define CAMERA_MOTION_BURSTS 8
#define CAMERA_MOTION_STALL 0.1

typedef struct {
    long long pictures, refreshes, missed, snaps;
    double seconds, meanInterval, p99Interval, longestInterval, snapMean, snapMax;
    long long steers;
    double steerMean, steerMax;
    long long stalledSteers;
    double stalledSteerMean, stalledSteerMax;
    /* Of the snaps, those the display eased out (camera_glide_start) and their size before it. */
    long long glides;
    double glideMean, glideMax;
} CameraMotionSummary;

/* What camera_motion hands the presenter: the window since the last call, and the bursts that
 * ended in it (at most CAMERA_MOTION_BURSTS, the oldest dropped). */
typedef struct {
    CameraMotionSummary window;
    int bursts, droppedBursts;
    CameraMotionSummary burst[CAMERA_MOTION_BURSTS];
} CameraMotionReport;

typedef struct {
    long long pictures, refreshes, missed, snaps, intervals, steers, stalledSteers;
    /* The display's counts: the moved pictures they covered, their refreshes and missed ones. */
    long long displayedPictures, displayedRefreshes, displayedMissed;
    double seconds, intervalSum, longest, snapSum, snapMax, steerSum, steerMax, stalledSteerSum, stalledSteerMax;
    long long glides;
    double glideSum, glideMax;
    unsigned histogram[CAMERA_MOTION_BUCKETS];
} CameraMotionAccumulator;

typedef struct {
    CameraMotionAccumulator window, burst;
    int inBurst;
    double lastMoved, period;
    double steeredAt; /* the oldest input event not yet shown moving (0: none) */
    int steeredStalled; /* it came while the game sent no frame */
    CameraMotionReport pending;
} CameraMotionTracker;

static inline void camera_motion_reset(CameraMotionAccumulator *a) { memset(a, 0, sizeof *a); }

static inline double camera_motion_percentile(const CameraMotionAccumulator *a, double share)
{
    if (a->intervals <= 0) return 0;
    long long need = (long long)ceil(a->intervals * share), seen = 0;
    for (int i = 0; i < CAMERA_MOTION_BUCKETS; i++) {
        seen += a->histogram[i];
        if (seen >= need) {
            /* The bucket's upper edge, never past the longest seen. */
            double edge = (i + 1) * CAMERA_MOTION_BUCKET;
            return i == CAMERA_MOTION_BUCKETS - 1 || edge > a->longest ? a->longest : edge;
        }
    }
    return a->longest;
}

static inline CameraMotionSummary camera_motion_summary(const CameraMotionAccumulator *a)
{
    CameraMotionSummary s;
    s.pictures = a->pictures;
    /* The display's counts when they covered at least 90 % of the intervals between moved pictures. */
    int displayed = a->displayedPictures > 0 && a->displayedPictures * 10 >= a->intervals * 9;
    s.refreshes = displayed ? a->displayedRefreshes : a->refreshes;
    s.missed = displayed ? a->displayedMissed : a->missed;
    s.snaps = a->snaps;
    s.seconds = a->seconds;
    s.meanInterval = a->intervals > 0 ? a->intervalSum / a->intervals : 0;
    s.p99Interval = camera_motion_percentile(a, .99);
    s.longestInterval = a->longest;
    s.snapMean = a->snaps > 0 ? a->snapSum / a->snaps : 0;
    s.snapMax = a->snapMax;
    s.steers = a->steers;
    s.steerMean = a->steers > 0 ? a->steerSum / a->steers : 0;
    s.steerMax = a->steerMax;
    s.stalledSteers = a->stalledSteers;
    s.stalledSteerMean = a->stalledSteers > 0 ? a->stalledSteerSum / a->stalledSteers : 0;
    s.stalledSteerMax = a->stalledSteerMax;
    s.glides = a->glides;
    s.glideMean = a->glides > 0 ? a->glideSum / a->glides : 0;
    s.glideMax = a->glideMax;
    return s;
}

static inline void camera_motion_end_burst(CameraMotionTracker *t)
{
    if (!t->inBurst) return;
    t->inBurst = 0;
    /* A lone moved picture (a game frame's small step) has no interval: not a motion. */
    if (t->burst.pictures < 2) return;
    CameraMotionReport *r = &t->pending;
    if (r->bursts == CAMERA_MOTION_BURSTS) {
        memmove(r->burst, r->burst + 1, sizeof r->burst[0] * (CAMERA_MOTION_BURSTS - 1));
        r->bursts--;
        r->droppedBursts++;
    }
    r->burst[r->bursts++] = camera_motion_summary(&t->burst);
}

static inline void camera_motion_interval(CameraMotionAccumulator *a, double interval, long long refreshes)
{
    a->intervals++;
    a->intervalSum += interval;
    a->seconds += interval;
    if (interval > a->longest) a->longest = interval;
    int bucket = (int)(interval / CAMERA_MOTION_BUCKET);
    if (bucket < 0) bucket = 0;
    if (bucket >= CAMERA_MOTION_BUCKETS) bucket = CAMERA_MOTION_BUCKETS - 1;
    a->histogram[bucket]++;
    a->refreshes += refreshes;
    a->missed += refreshes - 1;
}

/* Refreshes a CPU interval spans: at least one. */
static inline long long camera_motion_refreshes(double interval, double period)
{
    long long n = period > 0 ? (long long)floor(interval / period + .5) : 1;
    return n < 1 ? 1 : n;
}

/* A picture presented at `time` (CPU seconds); `moved`: its pose differs from the last one's.
 * `period`: the display's refresh period. */
static inline void camera_motion_picture(CameraMotionTracker *t, double time, int moved, double period)
{
    t->period = period;
    if (t->inBurst && time - t->lastMoved > 4 * period) camera_motion_end_burst(t);
    if (!moved) return;
    if (!t->inBurst) {
        t->inBurst = 1;
        camera_motion_reset(&t->burst);
    }
    else {
        double interval = time - t->lastMoved;
        long long refreshes = camera_motion_refreshes(interval, period);
        camera_motion_interval(&t->window, interval, refreshes);
        camera_motion_interval(&t->burst, interval, refreshes);
    }
    if (t->steeredAt > 0) {
        double latency = time - t->steeredAt;
        CameraMotionAccumulator *both[2] = { &t->window, &t->burst };
        for (int i = 0; i < 2; i++) {
            both[i]->steers++;
            both[i]->steerSum += latency;
            if (latency > both[i]->steerMax) both[i]->steerMax = latency;
            if (!t->steeredStalled) continue;
            both[i]->stalledSteers++;
            both[i]->stalledSteerSum += latency;
            if (latency > both[i]->stalledSteerMax) both[i]->stalledSteerMax = latency;
        }
        t->steeredAt = 0;
    }
    t->window.pictures++;
    t->burst.pictures++;
    t->lastMoved = time;
}

/* The display's own count for a run of moved pictures: `pictures` new ones went out over
 * `refreshes` refreshes. They replace the CPU's estimate where they cover the moved pictures. */
static inline void camera_motion_displayed(CameraMotionTracker *t, long long pictures, long long refreshes)
{
    if (pictures <= 0 || refreshes <= 0) return;
    long long missed = refreshes > pictures ? refreshes - pictures : 0;
    CameraMotionAccumulator *both[2] = { &t->window, &t->burst };
    for (int i = 0; i < (t->inBurst ? 2 : 1); i++) {
        both[i]->displayedPictures += pictures;
        both[i]->displayedRefreshes += refreshes;
        both[i]->displayedMissed += missed;
    }
}

/* A game frame handed over: the view's jump in screen pixels, counted while moving. */
static inline void camera_motion_snap(CameraMotionTracker *t, double pixels, int moving)
{
    if (!moving && !t->inBurst) return;
    CameraMotionAccumulator *both[2] = { &t->window, &t->burst };
    for (int i = 0; i < (t->inBurst ? 2 : 1); i++) {
        both[i]->snaps++;
        both[i]->snapSum += pixels;
        if (pixels > both[i]->snapMax) both[i]->snapMax = pixels;
    }
}

/* A game frame's jump the display eased out (camera_glide_start): `pixels` before it. The snap,
 * what the screen shows of it, is counted as none. */
static inline void camera_motion_glide(CameraMotionTracker *t, double pixels, int moving)
{
    camera_motion_snap(t, 0, moving);
    if (!moving && !t->inBurst) return;
    CameraMotionAccumulator *both[2] = { &t->window, &t->burst };
    for (int i = 0; i < (t->inBurst ? 2 : 1); i++) {
        both[i]->glides++;
        both[i]->glideSum += pixels;
        if (pixels > both[i]->glideMax) both[i]->glideMax = pixels;
    }
}

/* An input event at `time` that moves the view (camera_steer): timed to the next moved picture.
 * `lastHandover`: when the game's last frame came. */
static inline void camera_motion_steer(CameraMotionTracker *t, double time, double lastHandover)
{
    if (!(time > 0) || t->steeredAt > 0) return;
    t->steeredAt = time;
    t->steeredStalled = lastHandover > 0 && time - lastHandover > CAMERA_MOTION_STALL;
}

/* The report since the last call (`now`: a burst idle for four periods has ended). */
static inline void camera_motion_take(CameraMotionTracker *t, double now, CameraMotionReport *out)
{
    if (t->inBurst && now - t->lastMoved > 4 * t->period) camera_motion_end_burst(t);
    t->pending.window = camera_motion_summary(&t->window);
    *out = t->pending;
    memset(&t->pending, 0, sizeof t->pending);
    camera_motion_reset(&t->window);
}

/* The view's jump between two poses, in pixels of a picture `height` high showing `size`. */
static inline double camera_motion_jump(float ax, float ay, float bx, float by, float size, int height)
{
    if (!(size > 0)) return 0;
    double dx = ax - bx, dy = ay - by;
    return sqrt(dx * dx + dy * dy) * height / (2.0 * size);
}

/* A picture moved when it shifts or scales the view by at least this many screen pixels from the
 * last one. Less is not visible, and the end of an eased tail, where float rounding leaves some
 * refreshes on the same pose and moves others by a thousandth of a pixel, is not counted as
 * missed refreshes. */
#define CAMERA_MOTION_VISIBLE_PIXELS (1.0 / 16)

static inline int camera_motion_moved(float ax, float ay, float asize, float bx, float by, float bsize, int height)
{
    if (!(asize > 0) || !(bsize > 0) || height <= 0) return ax != bx || ay != by || asize != bsize;
    /* A zoom moves the picture's edges by the size's change over the size, times half its height. */
    double zoom = fabs((double)asize - bsize) / bsize * height / 2.0;
    return camera_motion_jump(ax, ay, bx, by, bsize, height) >= CAMERA_MOTION_VISIBLE_PIXELS || zoom >= CAMERA_MOTION_VISIBLE_PIXELS;
}

#endif
