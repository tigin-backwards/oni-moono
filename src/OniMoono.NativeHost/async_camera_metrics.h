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
 *   itself): from the input event to the first moved picture presented after it, within
 *   CAMERA_MOTION_STEER_LONGEST (later, it moved nothing: a pan against the world's edge); of
 *   them, those that came while the game sent no frame for CAMERA_MOTION_STALL (a collection, a
 *   long frame).
 * - Speed steps: how much the view's velocity on screen changes from one moved picture to the next
 *   (the poses each was drawn for, at the refresh each was drawn for; zoom as the edges' speed),
 *   in screen pixels per refresh per refresh. An eased pan changes by a pixel or two; a step out
 *   of line (a frame's correction, a picture drawn for the wrong time) by more. Jolts: the steps
 *   over CAMERA_MOTION_JOLT. Reversals: moved pictures whose motion turned back against the last
 *   one's (a view that springs back), both at least half a pixel a refresh.
 *
 * A motion burst runs from the first moved picture until four refresh periods pass without one;
 * each completed burst is reported with its own summary, with its start on the display thread's
 * clock (QueryPerformanceCounter on Windows, CLOCK_MONOTONIC on Linux). */
#ifndef ASYNC_CAMERA_METRICS_H
#define ASYNC_CAMERA_METRICS_H

#include <math.h>
#include <string.h>
#ifndef MOONO_NO_TEST_HOOKS
#include <stdio.h>
#include <stdlib.h>
#ifdef _WIN32
#include <windows.h>
#else
#include <time.h>
#endif
#endif

/* Interval histogram: quarter-millisecond buckets up to 100 ms, then one for longer. */
#define CAMERA_MOTION_BUCKETS 401
#define CAMERA_MOTION_BUCKET 0.00025
#define CAMERA_MOTION_BURSTS 8
#define CAMERA_MOTION_STALL 0.1
/* A speed step a player sees as a jolt, in screen pixels per refresh per refresh. */
#define CAMERA_MOTION_JOLT 4.0
/* A steer with no moved picture for this long moved nothing: not counted. */
#define CAMERA_MOTION_STEER_LONGEST 0.5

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
    /* Speed steps (camera_motion_path): their count, mean and largest, the jolts among them and
     * the reversals; the burst's first moved picture (0 in a window's summary). */
    long long speedSteps, jolts, reversals;
    double speedStepMean, speedStepMax, start;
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
    long long speedSteps, jolts, reversals;
    double speedStepSum, speedStepMax, start;
    unsigned histogram[CAMERA_MOTION_BUCKETS];
} CameraMotionAccumulator;

typedef struct {
    CameraMotionAccumulator window, burst;
    int inBurst;
    double lastMoved, period;
    double steeredAt; /* the oldest input event not yet shown moving (0: none) */
    int steeredStalled; /* it came while the game sent no frame */
    CameraMotionReport pending;
    /* The last moved picture's pose (screen pixels, zoom as the edges' offset), the time it was
     * drawn for and its velocity (pixels a second); `path`: how many of those are set. */
    double pathX, pathY, pathZoom, pathAt, velocityX, velocityY, velocityZoom;
    int path;
    /* The last picture's present time, for the trace's line (camera_motion_path). */
    double traceShown;
    /* The world's limits the trace's last L line gave (camera_motion_limits). */
    float traceLimits[5];
} CameraMotionTracker;

/* The trace (the test hooks; scripts/camera-smoothness.py): with ONI_TEST_CAMERA_TRACE=PATH the
 * display thread appends a line to PATH for each picture presented, game frame handed over during
 * motion, input event steered and display count, with times on the display thread's clock:
 *   P shown at moved x y size height period   a picture presented at `shown`, drawn for the
 *                                             refresh at `at`: the view's center and half height
 *                                             in world units, the picture's height in pixels
 *   H time jump glided moving flight          a game frame handed over: the view's jump in pixels;
 *                                             flight 1 when the frame's path is the game's own
 *                                             flight (isTargetPosSet: a message focusing it, Home)
 *   I time                                    an input event that steered the view
 *   D pictures refreshes                      the display's count for a run of moved pictures
 *   L time left bottom width height aspect    the limits ConstrainToWorld keeps the view in from
 *                                             the game frame handed over then on (when changed;
 *                                             width 0: none): where the view stops at an edge
 *   Q id                                      the last P line's present (its present count)
 *   R present refresh sync time               the display's statistics (DXGI's frame statistics):
 *                                             present `present` reached the screen at refresh
 *                                             `refresh`; refresh `sync` began at `time`
 *   X time drawnFor kind jump buttons | ...   (Windows) a handover that glided: the last
 *                                             trajectory's pose at the new one's start, both
 *                                             trajectories' poses at the handover, and each
 *                                             trajectory (start, frame time, smoothDt, pose, pan,
 *                                             duration, keys held, drive frames, flight)
 *   Y time event drawnFor button pixels | ... (Windows) the launcher's steer of a key or pan
 *                                             button that glided from the picture drawn last: that
 *                                             picture's pose, the steered trajectory's then, and
 *                                             its start, frame time, pan and keys held
 * Buffered; flushed with each report (camera_motion_take). Release builds leave it out. */
#ifndef MOONO_NO_TEST_HOOKS
static FILE *camera_trace_file;
static int camera_trace_state; /* 0 not looked at, 1 open, -1 off */

/* The trace's file once the display thread opened it (`open`: open it now if asked for). */
static inline FILE *camera_trace(int open)
{
    if (camera_trace_state == 0 && open) {
        const char *path = getenv("ONI_TEST_CAMERA_TRACE");
        camera_trace_file = path && *path ? fopen(path, "a") : NULL;
        camera_trace_state = camera_trace_file ? 1 : -1;
        if (camera_trace_file) {
            setvbuf(camera_trace_file, NULL, _IOFBF, 1 << 16);
            fputs("# moono camera trace 1\n", camera_trace_file);
        }
    }
    return camera_trace_state == 1 ? camera_trace_file : NULL;
}

static inline double camera_trace_now(void)
{
#ifdef _WIN32
    LARGE_INTEGER t, f;
    QueryPerformanceCounter(&t);
    QueryPerformanceFrequency(&f);
    return (double)t.QuadPart / (double)f.QuadPart;
#else
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return t.tv_sec + t.tv_nsec * 1e-9;
#endif
}
#define CAMERA_TRACE(open, ...) do { FILE *trace_ = camera_trace(open); if (trace_) fprintf(trace_, __VA_ARGS__); } while (0)
#define CAMERA_TRACE_FLUSH() do { FILE *trace_ = camera_trace(0); if (trace_) fflush(trace_); } while (0)
#else
#define CAMERA_TRACE(open, ...) do { } while (0)
#define CAMERA_TRACE_FLUSH() do { } while (0)
#endif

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
    s.speedSteps = a->speedSteps;
    s.jolts = a->jolts;
    s.reversals = a->reversals;
    s.speedStepMean = a->speedSteps > 0 ? a->speedStepSum / a->speedSteps : 0;
    s.speedStepMax = a->speedStepMax;
    s.start = a->start;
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

/* The display's refresh period, measured from its statistics' refresh times (DXGI's
 * SyncQPCTime): a mode's rate is a whole number (59 for a 59.94 Hz display), and pictures paced
 * by it miss a refresh about once a second. The times fall on the display's refreshes (within a
 * fraction of a millisecond), but its refresh count (SyncRefreshCount) is not to be trusted: in a
 * full-screen window it fell a refresh behind at each idle stretch, nearly 500 in a 40 s run,
 * and the period it gave drifted to 57 Hz, a missed refresh in every 30 to 40. The refreshes
 * between two times are counted from the times instead, by the period known so far; a gap too
 * long to count that way (or a time off the refreshes) starts the count again from there,
 * keeping the period. Taken over at least CAMERA_CLOCK_SPAN refreshes, and only within
 * CAMERA_CLOCK_SHARE of the mode's (else the mode changed: start again). */
#define CAMERA_CLOCK_SPAN 120
#define CAMERA_CLOCK_SHARE 0.03
/* Refreshes between two times counted by the mode's period at most: its error is up to
 * CAMERA_CLOCK_SHARE a refresh, a third of one over 12 of them. */
#define CAMERA_CLOCK_COUNT 12
typedef struct { double first, last, refreshes, period; } CameraRefreshClock;

static inline void camera_clock_restart(CameraRefreshClock *c, double time)
{
    c->first = c->last = time;
    c->refreshes = 0;
}

static inline void camera_clock_sync(CameraRefreshClock *c, double time, double nominal)
{
    if (!(time > 0)) return;
    if (!(c->last > 0) || time < c->last) { camera_clock_restart(c, time); return; }
    if (c->period > 0 && fabs(c->period / nominal - 1) > CAMERA_CLOCK_SHARE) c->period = 0;
    double known = c->period > 0 ? c->period : nominal, gap = time - c->last;
    double refreshes = floor(gap / known + .5);
    if (refreshes < 1) return;
    /* Measured over n refreshes, the period is off by well under a millisecond over n: a
     * tenth of them as one gap counts as surely. */
    double most = c->period > 0 && c->refreshes / 10 > CAMERA_CLOCK_COUNT ? c->refreshes / 10 : CAMERA_CLOCK_COUNT;
    if (refreshes > most || fabs(gap - refreshes * known) > .25 * known) { camera_clock_restart(c, time); return; }
    c->refreshes += refreshes;
    c->last = time;
    if (c->refreshes < CAMERA_CLOCK_SPAN) return;
    double period = (c->last - c->first) / c->refreshes;
    if (fabs(period / nominal - 1) <= CAMERA_CLOCK_SHARE) c->period = period;
    else { camera_clock_restart(c, time); c->period = 0; }
}

/* The period to pace and count by: the measured one when it fits the mode's, else the mode's. */
static inline double camera_clock_period(const CameraRefreshClock *c, double nominal)
{
    return c->period > 0 && fabs(c->period / nominal - 1) <= CAMERA_CLOCK_SHARE ? c->period : nominal;
}

/* Refreshes a CPU interval spans: at least one. */
/* A refresh period the metrics can count by: up to 1000 Hz and down to 1 Hz. Anything else (none
 * known yet, a near-zero estimate) would count millions of missed refreshes in one window. */
static inline int camera_motion_period_ok(double period) { return period >= 1 / 1000.0 && period <= 1; }

static inline long long camera_motion_refreshes(double interval, double period)
{
    long long n = camera_motion_period_ok(period) ? (long long)floor(interval / period + .5) : 1;
    return n < 1 ? 1 : n;
}

/* A picture presented at `time` (CPU seconds); `moved`: its pose differs from the last one's.
 * `period`: the display's refresh period. */
static inline void camera_motion_picture(CameraMotionTracker *t, double time, int moved, double period)
{
    t->traceShown = time;
    /* An unusable period: the last usable one, else the picture is left out. */
    if (!camera_motion_period_ok(period)) {
        if (!camera_motion_period_ok(t->period)) return;
        period = t->period;
    }
    t->period = period;
    if (t->inBurst && time - t->lastMoved > 4 * period) camera_motion_end_burst(t);
    if (!moved) return;
    if (!t->inBurst) {
        t->inBurst = 1;
        camera_motion_reset(&t->burst);
        t->burst.start = time;
        t->path = 0;
    }
    else {
        double interval = time - t->lastMoved;
        long long refreshes = camera_motion_refreshes(interval, period);
        camera_motion_interval(&t->window, interval, refreshes);
        camera_motion_interval(&t->burst, interval, refreshes);
    }
    /* A steer that moved nothing on screen (a pan held against the world's edge) is no latency:
     * the launcher moves the view within a refresh or two even while the game is stopped. */
    if (t->steeredAt > 0 && time - t->steeredAt > CAMERA_MOTION_STEER_LONGEST) t->steeredAt = 0;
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

/* The pose a picture presented just before (camera_motion_picture) was drawn for, at `at` (the
 * refresh it was drawn for): `x`, `y`, `size` the view's center and half height in world units,
 * `height` the picture's in pixels. Counts the velocity's change since the last moved picture of
 * the burst; unmoved pictures and those outside a burst count nothing. */
static inline void camera_motion_path(CameraMotionTracker *t, int moved, double at, float x, float y, float size, int height)
{
    CAMERA_TRACE(1, "P %.6f %.6f %d %.5f %.5f %.5f %d %.7f\n", t->traceShown, at, moved, x, y, size, height, t->period);
    if (!moved || !t->inBurst || !(size > 0) || height <= 0 || !(t->period > 0)) return;
    /* World units to the screen's pixels at this size; the zoom as the edges' offset from the center. */
    double scale = height / (2.0 * size), zoom = log(size) * height / 2.0;
    if (t->path > 0 && at > t->pathAt) {
        /* Both poses at this picture's scale: a zoom reads as the edges' motion, not as a pan.
         * The time between them in whole refreshes, as they are seen: a picture drawn for a
         * moment off its refresh shows as a step, and two drawn for nearly the same moment do
         * not make a speed out of nothing. */
        double refreshes = floor((at - t->pathAt) / t->period + .5);
        double dt = (refreshes < 1 ? 1 : refreshes) * t->period;
        double vx = (x - t->pathX) * scale / dt, vy = (y - t->pathY) * scale / dt, vz = (zoom - t->pathZoom) / dt;
        if (t->path > 1) {
            double ax = vx - t->velocityX, ay = vy - t->velocityY, az = vz - t->velocityZoom;
            double step = sqrt(ax * ax + ay * ay + az * az) * t->period;
            double half = .5 / t->period;
            double dot = vx * t->velocityX + vy * t->velocityY + vz * t->velocityZoom;
            int reversed = dot < 0 && sqrt(vx * vx + vy * vy + vz * vz) >= half &&
                sqrt(t->velocityX * t->velocityX + t->velocityY * t->velocityY + t->velocityZoom * t->velocityZoom) >= half;
            CameraMotionAccumulator *both[2] = { &t->window, &t->burst };
            for (int i = 0; i < 2; i++) {
                both[i]->speedSteps++;
                both[i]->speedStepSum += step;
                if (step > both[i]->speedStepMax) both[i]->speedStepMax = step;
                if (step > CAMERA_MOTION_JOLT) both[i]->jolts++;
                both[i]->reversals += reversed;
            }
        }
        t->velocityX = vx;
        t->velocityY = vy;
        t->velocityZoom = vz;
        if (t->path < 2) t->path++;
    }
    else if (t->path == 0) t->path = 1;
    /* Kept in world units: the next picture rescales them to its own size. */
    t->pathX = x;
    t->pathY = y;
    t->pathZoom = zoom;
    t->pathAt = at;
}

/* The display's own count for a run of moved pictures: `pictures` new ones went out over
 * `refreshes` refreshes. They replace the CPU's estimate where they cover the moved pictures. */
static inline void camera_motion_displayed(CameraMotionTracker *t, long long pictures, long long refreshes)
{
    if (pictures <= 0 || refreshes <= 0) return;
    CAMERA_TRACE(0, "D %lld %lld\n", pictures, refreshes);
    long long missed = refreshes > pictures ? refreshes - pictures : 0;
    CameraMotionAccumulator *both[2] = { &t->window, &t->burst };
    for (int i = 0; i < (t->inBurst ? 2 : 1); i++) {
        both[i]->displayedPictures += pictures;
        both[i]->displayedRefreshes += refreshes;
        both[i]->displayedMissed += missed;
    }
}

/* The trace's Q line: the present count of the picture just traced (camera_motion_path). */
static inline void camera_motion_trace_present(unsigned id)
{
    (void)id;
    CAMERA_TRACE(0, "Q %u\n", id);
}

/* The trace's R line: the display's latest statistics, `time` on the display thread's clock. */
static inline void camera_motion_trace_refresh(unsigned present, unsigned refresh, unsigned sync, double time)
{
    (void)present;
    (void)refresh;
    (void)sync;
    (void)time;
    CAMERA_TRACE(0, "R %u %u %u %.6f\n", present, refresh, sync, time);
}

/* A game frame handed over: the view's jump in screen pixels, counted while moving. `flight`: the
 * frame's path is a flight the game started (the trace's reader leaves those out). */
static inline void camera_motion_snap_traced(CameraMotionTracker *t, double pixels, int moving, double traced, int glided, int flight)
{
    (void)traced;
    (void)glided;
    (void)flight;
    if (moving || t->inBurst) CAMERA_TRACE(0, "H %.6f %.3f %d %d %d\n", camera_trace_now(), traced, glided, moving, flight != 0);
    if (!moving && !t->inBurst) return;
    CameraMotionAccumulator *both[2] = { &t->window, &t->burst };
    for (int i = 0; i < (t->inBurst ? 2 : 1); i++) {
        both[i]->snaps++;
        both[i]->snapSum += pixels;
        if (pixels > both[i]->snapMax) both[i]->snapMax = pixels;
    }
}

static inline void camera_motion_snap(CameraMotionTracker *t, double pixels, int moving, int flight)
{
    camera_motion_snap_traced(t, pixels, moving, pixels, 0, flight);
}

/* A game frame's jump the display eased out (camera_glide_start): `pixels` before it. The snap,
 * what the screen shows of it, is counted as none. */
static inline void camera_motion_glide(CameraMotionTracker *t, double pixels, int moving, int flight)
{
    camera_motion_snap_traced(t, 0, moving, pixels, 1, flight);
    if (!moving && !t->inBurst) return;
    CameraMotionAccumulator *both[2] = { &t->window, &t->burst };
    for (int i = 0; i < (t->inBurst ? 2 : 1); i++) {
        both[i]->glides++;
        both[i]->glideSum += pixels;
        if (pixels > both[i]->glideMax) both[i]->glideMax = pixels;
    }
}

/* A game frame's limits (the trajectory's ConstrainToWorld limits and aspect), for the trace's L
 * line when they changed: the trace's reader tells a stop at the world's edge, which ONI makes
 * from one frame to the next, from a hitch. */
static inline void camera_motion_limits(CameraMotionTracker *t, float left, float bottom, float width, float height, float aspect)
{
    float l[5] = { left, bottom, width, height, aspect };
    if (!memcmp(l, t->traceLimits, sizeof l)) return;
    memcpy(t->traceLimits, l, sizeof l);
    CAMERA_TRACE(0, "L %.6f %.5f %.5f %.5f %.5f %.6f\n", camera_trace_now(), left, bottom, width, height, aspect);
}

/* An input event at `time` that moves the view (camera_steer): timed to the next moved picture.
 * `lastHandover`: when the game's last frame came. */
static inline void camera_motion_steer(CameraMotionTracker *t, double time, double lastHandover)
{
    if (time > 0) CAMERA_TRACE(0, "I %.6f\n", time);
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
    CAMERA_TRACE_FLUSH();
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
