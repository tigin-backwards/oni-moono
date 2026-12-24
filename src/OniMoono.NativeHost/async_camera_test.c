/* Tests of the async camera's display model and motion metrics (async_camera_model.h,
 * async_camera_metrics.h, async_camera_law.h, async_camera_input.h), built and run by build-linux.sh: a failure fails the build. */
#include <stdio.h>
#include <stdlib.h>
#include "async_camera_model.h"
#include "async_camera_metrics.h"
#include "async_camera_input.h"

static int failures;
#define CHECK(cond) do { if (!(cond)) { fprintf(stderr, "async_camera_test:%d: %s\n", __LINE__, #cond); failures++; } } while (0)
#define NEAR(a, b, eps) CHECK(fabs((double)(a) - (double)(b)) <= (eps))

/* A flight as SetTargetPos starts it: zoomSpeed 5 at 60 Hz, from (0, 0, 8) toward (10, 20, 16). */
static CameraTrajectory flight(void)
{
    CameraTrajectory t = { 0 };
    t.start = 10;
    t.duration = INFINITY;
    t.from = (CameraPose) { 0, 0, 8 };
    t.to = (CameraPose) { 10, 20, 16 };
    t.frameTime = 1 / 60.f;
    t.smoothDt = 1 / 60.f;
    t.zoomRate = 5;
    t.flight = 1;
    t.aspect = 1.5f;
    return t;
}

static void trajectory(void)
{
    CameraTrajectory t = flight();
    CameraPose p = camera_at(&t, 9);
    CHECK(p.x == 0 && p.y == 0 && p.size == 8); /* before the start: where it started */
    /* At each frame's time, the game's step: Lerp(pos, target, zoomSpeed * smoothDt). */
    CameraLawState s = camera_law_begin(&t);
    for (int i = 1; i <= 30; i++) {
        float smooth = s.smooth * 2.f / 3.f + t.frameTime / 3.f;
        float k = t.zoomRate * smooth;
        float x = s.x + (t.to.x - s.x) * k, size = s.size + (t.to.size - s.size) * t.zoomRate * smooth;
        camera_law_step(&t, &s, 1);
        NEAR(s.x, x, 1e-5);
        NEAR(s.size, size, 1e-5);
        p = camera_at(&t, t.start + i * (double)t.frameTime);
        NEAR(p.x, s.x, 1e-4);
    }
    /* Between frames: a curve from one frame's pose to the next that never goes past either,
     * whose speed is the same on both sides of each frame's pose. */
    CameraPose a = camera_at(&t, t.start + t.frameTime), b = camera_at(&t, t.start + 2 * t.frameTime);
    p = camera_at(&t, t.start + 1.25 * t.frameTime);
    CHECK((p.x - a.x) * (b.x - p.x) > 0 && p.x != a.x + (b.x - a.x) * .25f);
    {
        double knot = t.start + 2 * t.frameTime, h = .02 * t.frameTime;
        float into = b.x - camera_at(&t, knot - h).x, outOf = camera_at(&t, knot + h).x - b.x;
        NEAR(outOf / into, 1, .05);
    }
    /* It settles, and holds there. */
    t.duration = camera_law_settle(&t, camera_law_epsilon(8, 1080));
    CHECK(t.duration > .1 && t.duration < 5);
    p = camera_at(&t, t.start + 100);
    NEAR(p.x, 10, .01);
    NEAR(p.size, 16, .01);
    /* Linear without a frame time. */
    CameraTrajectory linear = { 0 };
    linear.duration = 2;
    linear.from = (CameraPose) { 0, 0, 8 };
    linear.to = (CameraPose) { 4, 0, 8 };
    NEAR(camera_at(&linear, 1).x, 2, 1e-6);
    /* A held key pans on until released; then the rest eases out. */
    CameraTrajectory drive = { 0 };
    drive.duration = INFINITY;
    drive.from = drive.to = (CameraPose) { 0, 0, 8 };
    drive.frameTime = drive.smoothDt = 1 / 60.f;
    drive.zoomRate = 5;
    drive.driveX = 1;
    drive.panSpeed = 2;
    drive.easing = 9;
    drive.driveFrames = INFINITY;
    drive.aspect = 1;
    CHECK(isinf(camera_law_settle(&drive, .001f)));
    CHECK(camera_at(&drive, .5).x > 0 && camera_at(&drive, .9).x > camera_at(&drive, .5).x);
    float held = camera_at(&drive, .5).x;
    camera_law_release(&drive, .5, .001f);
    CHECK(drive.driveFrames == 30 && isfinite(drive.duration));
    NEAR(camera_at(&drive, .5).x, held, 1e-5);
    CHECK(camera_at(&drive, 5).x > held);
    /* ONI's world limits: x within the bounds less the margin, y up to 1.1 x the top. */
    CameraTrajectory bounded = { 0 };
    bounded.width = bounded.height = 100;
    bounded.aspect = 1;
    CameraPose clamped = camera_constrained(&bounded, (CameraPose) { -50, 500, 10 });
    NEAR(clamped.x, 3.4, 1e-5);
    NEAR(clamped.y, 110 - 3.4, 1e-4);
    /* No limits when the view is wider than the world. */
    clamped = camera_constrained(&bounded, (CameraPose) { -50, 500, 1000 });
    CHECK(clamped.x == -50 && clamped.y == 500);
}

/* A held pan into the world's edge: the view keeps the pan's speed up to the edge and stops
 * there, between two of the game's frames as at one, instead of slowing over the last frame
 * (ConstrainToWorld clamps the step, not the straight line to it). Rebasing there (a key event)
 * starts from the same pose. */
static void edge_stop(void)
{
    CameraTrajectory t = { 0 };
    t.duration = INFINITY;
    t.from = t.to = (CameraPose) { 50, 80, 8 };
    t.frameTime = t.smoothDt = 1 / 15.f;
    t.zoomRate = 5;
    t.driveY = 1;
    t.panSpeed = .02f;
    t.easing = 9;
    t.driveFrames = INFINITY;
    t.width = 200;
    t.height = 90;
    t.aspect = 1;
    float top = 99 - .34f * 8;
    double refresh = 1 / 60.0, speed = 0;
    CameraPose last = camera_at(&t, 0);
    int stopped = 0;
    for (int i = 1; i < 600 && !stopped; i++) {
        double now = i * refresh;
        CameraPose p = camera_at(&t, now);
        CHECK(p.y <= top);
        double step = p.y - last.y;
        if (p.y < top) {
            /* Short of the edge the view moves as without it: no slower than the frame before. */
            if (i > 60) CHECK(step >= speed * .97);
            speed = step;
        } else {
            stopped = i;
            NEAR(camera_at(&t, now + .5).y, top, 1e-4);
        }
        CameraTrajectory q = camera_law_rebase(&t, now);
        NEAR(camera_at(&q, now).y, p.y, 1e-4);
        last = p;
    }
    CHECK(stopped > 60 && speed > 0);
}

static void drag_and_history(void)
{
    CameraFrame f = { 0 };
    f.anchorX = 100;
    f.anchorY = 50;
    CameraPose p = camera_dragged(&f, .5f, .5f, 8, 1.5f);
    CHECK(p.x == 100 && p.y == 50); /* the grip under the pointer's center */
    p = camera_dragged(&f, 1, .5f, 8, 1.5f);
    NEAR(p.x, 100 - 12, 1e-5); /* half a view's width to the left */
    CHECK(camera_past_history_anchor((CameraPose) { 0, 0, 8 }, (CameraPose) { 0, 0, 0 }));
    CHECK(!camera_past_history_anchor((CameraPose) { 2, 0, 8 }, (CameraPose) { 0, 0, 8 }));
    CHECK(camera_past_history_anchor((CameraPose) { 3, 0, 8 }, (CameraPose) { 0, 0, 8 }));
    CHECK(camera_past_history_anchor((CameraPose) { 0, 0, 11 }, (CameraPose) { 0, 0, 8 }));
}

static void photographs(void)
{
    CameraPhotos p = { { 0 }, { 0, 1, 2, 3 } };
    camera_photographed(&p, 0, 0, 10, 10);
    camera_photographed(&p, 1, 1, 12, 12);
    CHECK(p.order[0] == 1 && p.order[1] == 0 && p.order[2] == CAMERA_GUARD_SLOT);
    camera_photographed(&p, 1, CAMERA_GUARD_SLOT, 13, 13); /* a newer guard goes first */
    CHECK(p.order[0] == CAMERA_GUARD_SLOT && p.order[1] == 1 && p.order[2] == 0);
    camera_photographed(&p, 1, CAMERA_GUARD_SLOT, 5, 14); /* an old guard sent again goes last */
    CHECK(p.order[2] == CAMERA_GUARD_SLOT && p.order[3] == CAMERA_LEAD_SLOT); /* behind it the lead never taken */
    camera_photographed(&p, 0, CAMERA_LEAD_SLOT, 15, 15); /* the lead of the latest frame is bound first */
    CHECK(p.order[0] == CAMERA_LEAD_SLOT && p.order[3] == CAMERA_GUARD_SLOT);
}

static void ticks(void)
{
    double period = camera_period(60);
    NEAR(period, 1 / 60.0, 1e-12);
    NEAR(camera_period(5), 1 / 24.0, 1e-12);
    /* The display's own cycle when it fits the mode's whole rate; else the mode's. */
    NEAR(camera_period_of(59, 16683350ull), 0.01668335, 1e-12);
    NEAR(camera_period_of(59, 0), 1 / 59.0, 1e-12);
    NEAR(camera_period_of(144, 16683350ull), 1 / 144.0, 1e-12);
    CHECK(camera_tick(5, 0, period) == 5); /* the first tick is now */
    CHECK(camera_tick(5, 4, period) == 5); /* after a pause, too */
    /* Woken a little late: motion advances by a whole refresh, the phase by 1/32 of the error. */
    double t = camera_tick(1 + period + .002, 1, period);
    NEAR(t, 1 + period + .002 / 32, 1e-9);
    /* Woken again soon after a present (an input event, a present that came late): the picture
     * shows after the last one, so it is for the next refresh, not the same one again. */
    NEAR(camera_tick(1.001, 1, period), 1 + period - period / 64, 1e-9);
    NEAR(camera_tick(1 + .45 * period, 1, period), 1 + period - period / 64, 1e-9);
    CHECK(camera_tick(1 + .6 * period, 1, period) > 1 + .9 * period);
}

static void display_wait(void)
{
    CameraTrajectory path = { 0 };
    CameraGlide glide = { 0 };
    path.start = 10;
    /* A stationary view sleeps until the next handover. With a visible pointer it
     * must still wake on that handover, even just after an unchanged pointer poll. */
    CHECK(camera_wait(&path, &glide, 10, 0, 0) == CAMERA_WAIT_FRAME);
    CHECK(camera_wait(&path, &glide, 10, 0, 1) == CAMERA_POLL_POINTER);
    CHECK(camera_wait(&path, &glide, 10, 1, 1) == CAMERA_WAIT_REFRESH);
    path.duration = .25;
    CHECK(camera_wait(&path, &glide, 10.1, 0, 0) == CAMERA_WAIT_REFRESH);
    CHECK(camera_wait(&path, &glide, 10.1, 0, 1) == CAMERA_WAIT_REFRESH);
    CHECK(camera_wait(&path, &glide, 10.25, 0, 1) == CAMERA_POLL_POINTER);
    /* The path can be over while a correction from the last handover still moves. */
    glide.start = 10.25;
    glide.duration = .05;
    CHECK(camera_wait(&path, &glide, 10.26, 0, 1) == CAMERA_WAIT_REFRESH);
    CHECK(camera_wait(&path, &glide, 10.31, 0, 1) == CAMERA_POLL_POINTER);
    CHECK(camera_wait(&path, &glide, 10.31, 0, 0) == CAMERA_WAIT_FRAME);
    /* A grip can cancel a glide whose start is the next picture's display time. */
    glide.start = 10.32;
    camera_glide_tracks_path(&glide, 0, 1);
    CHECK(camera_wait(&path, &glide, 10.31, 0, 1) == CAMERA_POLL_POINTER);
}

static void constants(void)
{
    CameraFrame f = { 0 };
    f.width = 1600;
    f.height = 900;
    f.camera = (CameraPose) { 10, 20, 8 };
    f.mapWidth = f.mapHeight = 100;
    f.hasSky = 1;
    CameraPose none[3] = { { 0 } };
    CameraConstants cb;
    camera_display_constants(&f, f.camera, 0, 0, none, 1, 1, 0, cb);
    CHECK(cb[0] == 0 && cb[1] == 0 && cb[2] == 1 && cb[11] == 1); /* unmoved: the game's picture as it is */
    CHECK(cb[24] == -2 && cb[28] == -2 && cb[36] == -2);           /* no photographs */
    CHECK(cb[19] == 3);
    camera_display_constants(&f, (CameraPose) { 11, 20, 8 }, 3, -2, none, 0, 0, 0, cb);
    NEAR(cb[0], 900 / 16.0, 1e-4); /* a cell is 900 / 16 pixels at size 8 */
    CHECK(cb[11] == 0 && cb[16] == 3 && cb[17] == -2);
    CameraView v = camera_shown(&f, (CameraPose) { 10, 20, 8 });
    NEAR(v.width, 16 * 1600 / 900.0, 1e-3);
    NEAR(v.bottom, 12, 1e-6);

    /* A 16:9 game picture stretched to a 4:3 output: the projection is the game camera's. */
    f.path.aspect = 16 / 9.f;
    f.width = 1200;
    v = camera_shown(&f, (CameraPose) { 10, 20, 8 });
    NEAR(v.width, 16 * 16 / 9.0, 1e-3);
    NEAR(v.sourceWidth, v.width, 1e-6);
    camera_display_constants(&f, (CameraPose) { 11, 20, 8 }, 0, 0, none, 0, 0, 0, cb);
    NEAR(cb[0], 1200 / (16 * 16 / 9.0), 1e-3); /* a cell is the output's width over the view's */
    NEAR(cb[1], 0, 1e-6);
    NEAR(cb[22] * f.width * f.mapWidth, 16 * 16 / 9.0, 1e-3); /* the map's u across the picture: the view's width */
}

/* The display's period from its refresh times (within 0.2 ms of the refreshes), whatever its
 * refresh count says: a 59.94 Hz display whose mode says 59, with pictures every refresh while
 * the view moves and every fourth (a 15 fps game) at rest, and a long pause. */
static void refresh_clock(void)
{
    CameraRefreshClock c = { 0 };
    double real = 1001 / 60000.0, nominal = 1 / 59.0;
    NEAR(camera_clock_period(&c, nominal), nominal, 1e-12);
    unsigned seed = 1;
    unsigned r = 1000;
    for (int i = 0; i < 1200; i++) {
        r += (i / 100) % 2 ? 4 : 1;
        if (i == 700) r += 5 * 60;
        seed = seed * 1103515245u + 12345u;
        double off = ((int)((seed >> 16) % 400) - 200) / 1e6;
        camera_clock_sync(&c, 50 + r * real + off, nominal);
        if (i < 50) NEAR(camera_clock_period(&c, nominal), nominal, 1e-12);
    }
    NEAR(1 / camera_clock_period(&c, nominal), 59.94, .005);
    /* A time off the refreshes starts the count again and keeps the period. */
    camera_clock_sync(&c, 50 + (r + 1) * real + real / 2, nominal);
    NEAR(1 / camera_clock_period(&c, nominal), 59.94, .005);
    /* A mode change: the old period no longer fits, and the new one is measured again. */
    double nominal2 = 1 / 144.0;
    NEAR(camera_clock_period(&c, nominal2), nominal2, 1e-12);
    for (unsigned k = 9000; k < 9000 + 2 * CAMERA_CLOCK_SPAN; k++) camera_clock_sync(&c, 200 + k / 143.9, nominal2);
    NEAR(1 / camera_clock_period(&c, nominal2), 143.9, .01);
}

static void counters(void)
{
    CameraCounters c = { 0 };
    camera_count_handover(&c, 1);
    camera_count_present(&c, 1);
    camera_count_present(&c, 0);
    camera_count_handover(&c, 1.5); /* a 500 ms gap with one moved picture */
    camera_count_present(&c, 1);
    camera_count_handover(&c, 1.6);
    CameraStats s = camera_take_stats(&c);
    CHECK(s.presents == 3 && s.moved == 2 && s.movedInLongestGap == 1);
    NEAR(s.longestGap, .5, 1e-9);
    s = camera_take_stats(&c);
    CHECK(s.presents == 0 && s.longestGap == 0);
    CHECK(camera_history_rows(900, 16384) == 900 && camera_history_rows(5000, 16384) == 1384 && camera_history_rows(6000, 16384) == 0);
}

static void motion(void)
{
    double period = 1 / 60.0;
    CameraMotionTracker t;
    memset(&t, 0, sizeof t);
    /* A burst: 61 moved pictures, one per refresh but for one that took three. */
    double time = 1;
    for (int i = 0; i <= 60; i++) {
        camera_motion_picture(&t, time, 1, period);
        time += i == 30 ? 3 * period : period;
    }
    camera_motion_snap(&t, 4, 1, 0);
    camera_motion_snap(&t, 2, 1, 0);
    camera_motion_snap(&t, 9, 0, 0); /* in a burst: counted */
    CameraMotionReport r;
    camera_motion_take(&t, time - period, &r); /* still moving: the burst goes on */
    CHECK(r.bursts == 0);
    CHECK(r.window.pictures == 61);
    CHECK(r.window.refreshes == 62 && r.window.missed == 2);
    NEAR(r.window.longestInterval, 3 * period, 1e-9);
    NEAR(r.window.meanInterval, 62 * period / 60, 1e-9);
    /* 59 intervals of one refresh and one of three: the 99th percentile is the long one. */
    NEAR(r.window.p99Interval, 3 * period, CAMERA_MOTION_BUCKET); /* to the histogram's resolution */
    CHECK(r.window.snaps == 3);
    NEAR(r.window.snapMean, 5, 1e-9);
    CHECK(r.window.snapMax == 9);
    /* Idle for more than four periods: the burst ends and is reported once. */
    camera_motion_take(&t, time + 1, &r);
    CHECK(r.bursts == 1 && r.burst[0].pictures == 61 && r.burst[0].missed == 2 && r.burst[0].snaps == 3);
    CHECK(r.window.pictures == 0 && r.window.refreshes == 0);
    camera_motion_take(&t, time + 2, &r);
    CHECK(r.bursts == 0);
    /* Unmoved pictures neither count nor start a burst; snaps outside motion don't count. */
    camera_motion_picture(&t, 10, 0, period);
    camera_motion_snap(&t, 3, 0, 0);
    camera_motion_take(&t, 11, &r);
    CHECK(r.window.pictures == 0 && r.window.snaps == 0 && r.bursts == 0);
    /* A lone moved picture is counted in the window but is no burst. */
    camera_motion_picture(&t, 12, 1, period);
    camera_motion_take(&t, 13, &r);
    CHECK(r.window.pictures == 1 && r.bursts == 0);
    /* The display's own counts replace the CPU estimate where they cover the moved pictures
     * (the first picture of a burst has no interval: two counted of three is enough). */
    camera_motion_picture(&t, 20, 1, period);
    camera_motion_picture(&t, 20 + period, 1, period);
    camera_motion_displayed(&t, 1, 2);
    camera_motion_picture(&t, 20 + 2 * period, 1, period);
    camera_motion_displayed(&t, 1, 1);
    camera_motion_take(&t, 30, &r);
    CHECK(r.window.refreshes == 3 && r.window.missed == 1);
    CHECK(r.bursts == 1 && r.burst[0].refreshes == 3 && r.burst[0].missed == 1);
    /* Counts that stop coming: the CPU's estimate stays (a long stretch without DXGI's). */
    camera_motion_picture(&t, 40, 1, period);
    camera_motion_picture(&t, 40 + period, 1, period);
    camera_motion_displayed(&t, 1, 1);
    for (int i = 2; i < 20; i++) camera_motion_picture(&t, 40 + i * period + (i == 10 ? period : 0), 1, period);
    camera_motion_take(&t, 50, &r);
    CHECK(r.window.refreshes == 20 && r.window.missed == 1);
    /* More bursts than the report holds: the oldest go. */
    for (int b = 0; b < CAMERA_MOTION_BURSTS + 3; b++) {
        camera_motion_picture(&t, 100 + b, 1, period);
        camera_motion_picture(&t, 100 + b + period, 1, period);
    }
    camera_motion_take(&t, 200, &r);
    CHECK(r.bursts == CAMERA_MOTION_BURSTS && r.droppedBursts == 3);
    /* A steer: timed to the first moved picture after it, once; a second steer before that
     * picture keeps the first one's time. */
    camera_motion_steer(&t, 300, 299.8); /* 200 ms after a frame: stalled */
    camera_motion_steer(&t, 300.002, 300.001);
    camera_motion_picture(&t, 300.010, 0, period);
    camera_motion_picture(&t, 300.020, 1, period);
    camera_motion_picture(&t, 300.020 + period, 1, period);
    camera_motion_take(&t, 300.2, &r);
    CHECK(r.window.steers == 1);
    NEAR(r.window.steerMean, .020, 1e-9);
    NEAR(r.window.steerMax, .020, 1e-9);
    CHECK(r.window.stalledSteers == 1 && r.bursts == 1 && r.burst[0].steers == 1);
    NEAR(r.window.stalledSteerMax, .020, 1e-9);
    /* A steer that moved nothing (a pan against the world's edge): the next motion a second
     * later is no latency. */
    camera_motion_steer(&t, 350, 349.99);
    camera_motion_picture(&t, 351, 1, period);
    camera_motion_take(&t, 352, &r);
    CHECK(r.window.steers == 0);
    camera_motion_steer(&t, 400, 399.95);
    camera_motion_picture(&t, 400.005, 1, period);
    camera_motion_take(&t, 401, &r);
    CHECK(r.window.steers == 1 && r.window.stalledSteers == 0);
    /* A glide: a snap of none, its jump among the glides. */
    camera_motion_picture(&t, 500, 1, period);
    camera_motion_picture(&t, 500 + period, 1, period);
    camera_motion_snap(&t, 1, 1, 0);
    camera_motion_glide(&t, 600, 1, 0);
    camera_motion_take(&t, 500 + 2 * period, &r);
    CHECK(r.window.snaps == 2 && r.window.snapMax == 1 && r.window.glides == 1 && r.window.glideMax == 600);
    NEAR(r.window.snapMean, .5, 1e-9);
    /* Speed steps: a pan at 10 px a refresh with one picture 6 px ahead of its time, then a
     * turn back; 720 lines showing a half height of 36 world units: 10 px per world unit. */
    memset(&t, 0, sizeof t);
    for (int i = 0; i < 6; i++) {
        double at = 600 + i * period;
        float x = (float)(i + (i == 3 ? .6 : 0));
        camera_motion_picture(&t, at, 1, period);
        camera_motion_path(&t, 1, at, x, 0, 36, 720);
    }
    camera_motion_picture(&t, 600 + 6 * period, 1, period);
    camera_motion_path(&t, 1, 600 + 6 * period, 4, 0, 36, 720);
    camera_motion_take(&t, 601, &r);
    /* Velocities 10, 10, 16, 4, 10, -10 px a refresh: steps 0, 6, 12, 6, 20. */
    CHECK(r.window.speedSteps == 5 && r.window.jolts == 4 && r.window.reversals == 1);
    NEAR(r.window.speedStepMax, 20, 1e-3);
    NEAR(r.window.speedStepMean, 44 / 5.0, 1e-3);
    CHECK(r.bursts == 1 && r.burst[0].speedSteps == 5);
    NEAR(r.burst[0].start, 600, 1e-9);
    /* A zoom about the center: the edges' speed, not a pan. */
    memset(&t, 0, sizeof t);
    for (int i = 0; i < 4; i++) {
        double at = 700 + i * period;
        camera_motion_picture(&t, at, 1, period);
        camera_motion_path(&t, 1, at, 5, 5, (float)(36 * exp(-.01 * i)), 720);
    }
    camera_motion_take(&t, 701, &r);
    CHECK(r.window.speedSteps == 2 && r.window.jolts == 0 && r.window.reversals == 0);
    NEAR(r.window.speedStepMax, 0, 1e-3);
    /* Two pictures drawn for nearly the same moment: a refresh apart, not a speed of thousands. */
    memset(&t, 0, sizeof t);
    double ats[4] = { 800, 800 + period, 800 + period + .0001, 800 + 2 * period + .0001 };
    for (int i = 0; i < 4; i++) {
        camera_motion_picture(&t, ats[i], 1, period);
        camera_motion_path(&t, 1, ats[i], (float)i, 0, 36, 720);
    }
    camera_motion_take(&t, 801, &r);
    CHECK(r.window.speedSteps == 2 && r.window.jolts == 0);
    NEAR(camera_motion_jump(0, 0, 3, 4, 8, 900), 5 * 900 / 16.0, 1e-9);
    /* Moved: a sixteenth of a pixel or more, by a shift or a zoom (8 world units over 1440 lines:
     * 90 pixels a unit). */
    CHECK(!camera_motion_moved(100, 50, 8, 100, 50, 8, 1440));
    CHECK(!camera_motion_moved(100, 50, 8, 100.0005f, 50, 8, 1440)); /* 0.045 px: the end of a tail */
    CHECK(camera_motion_moved(100, 50, 8, 100.001f, 50, 8, 1440));   /* 0.09 px */
    CHECK(!camera_motion_moved(100, 50, 8, 100, 50, 8.0003f, 1440)); /* the edges 0.027 px */
    CHECK(camera_motion_moved(100, 50, 8, 100, 50, 8.001f, 1440));   /* 0.09 px */
    CHECK(camera_motion_moved(0, 0, 0, 0, 0, 8, 1440));              /* no pose before: any change */
    CHECK(camera_motion_refreshes(period * .4, period) == 1 && camera_motion_refreshes(period * 2.4, period) == 2);
    /* A period near zero or unknown counts one refresh, not millions missed. */
    CHECK(camera_motion_refreshes(.016, 1e-9) == 1 && camera_motion_refreshes(.016, 0) == 1 && camera_motion_refreshes(.016, NAN) == 1);
    /* A window whose period estimate fell near zero counts by the last usable one; with none,
     * its pictures are left out (before: 1,739,493 refreshes, coverage 0 %). */
    memset(&t, 0, sizeof t);
    for (int i = 0; i < 10; i++) camera_motion_picture(&t, 900 + i * period, 1, i < 5 ? period : 1e-9);
    camera_motion_take(&t, 900 + 9 * period, &r);
    CHECK(r.window.refreshes <= 10 && r.window.missed == 0);
    memset(&t, 0, sizeof t);
    for (int i = 0; i < 10; i++) camera_motion_picture(&t, 950 + i * period, 1, 1e-9);
    camera_motion_take(&t, 950 + 9 * period, &r);
    CHECK(r.window.pictures == 0 && r.window.missed == 0);
}

/* When only the zoom changed, the center stays still while the edges jump.
 * The following frames keep that zoom. Let its correction finish exactly once. */
static void centered_zoom(void)
{
    CameraTrajectory z = flight();
    z.flight = 0;
    z.frameTime = z.smoothDt = 1.f / 180;
    z.from = (CameraPose) { 50, 40, 16 };
    z.to = (CameraPose) { 50, 40, 12.8f };
    CameraTrajectory still = z;
    still.to = still.from;
    /* Same zoom at every phase of the refresh interval, even if the game hands
     * it over just as the presenter finishes the previous picture. */
    for (int phase = 0; phase <= 8; phase++) {
        CameraGlide g = { 0 };
        CameraPose last = z.from;
        double start = z.start + 4.0 / 180, jump;
        double delivery = start - phase / (8.0 * 180);
        CHECK(camera_glide_handover(&g, &still, &z, NULL, start, 1440, delivery, &jump));
        CHECK(jump > 10);
        for (int i = 1; i <= 20; i++) {
            double now = start + i / 180.0;
            CameraPose p = camera_at(&z, now);
            CHECK(!camera_glide_handover(&g, &z, &z, NULL, now, 1440, now, &jump));
            CameraPose shown = camera_glided(&g, p, now);
            double step = (last.size - shown.size) * 720 / shown.size;
            CHECK(step > 0 && step < 6);
            if (i == 20) CHECK(camera_same_pose(shown, p));
            last = shown;
        }
    }
}

/* A game frame that lands away from the view shown (an Automated Notifier's camera focus while a
 * pan key is held, a frame after a long stall): the display eases the difference out over the
 * frame time instead of cutting; at the end it is on the new trajectory. */
static void glide(void)
{
    CameraTrajectory next = flight();
    next.frameTime = 1 / 15.f;
    CameraGlide g = { 0 };
    CameraPose was = { -20, 5, 20 }, is = camera_at(&next, 10);
    double jump = camera_motion_jump(was.x, was.y, is.x, is.y, is.size, 1440);
    CHECK(jump > 600);
    CHECK(camera_glide_start(&g, was, is, jump, &next, 10));
    NEAR(g.duration, 1 / 15.0, 1e-6);
    /* At the handover the view stays where it was shown: no jump on the screen. */
    CameraPose at = camera_glided(&g, camera_at(&next, 10), 10);
    NEAR(at.x, was.x, 1e-5);
    NEAR(at.y, was.y, 1e-5);
    NEAR(at.size, was.size, 1e-5);
    /* Each refresh moves less than the whole jump; the steps shrink toward the end. */
    double before = 10, worst = 0;
    CameraPose last = at;
    for (int i = 1; i <= 8; i++) {
        double now = before + i / 120.0;
        CameraPose p = camera_glided(&g, camera_at(&next, now), now);
        double step = camera_motion_jump(last.x, last.y, p.x, p.y, p.size, 1440);
        if (step > worst) worst = step;
        last = p;
    }
    CHECK(worst < jump / 4);
    /* After the frame time: the trajectory's own pose. */
    CameraPose end = camera_glided(&g, camera_at(&next, 10.1), 10.1), own = camera_at(&next, 10.1);
    CHECK(camera_same_pose(end, own));
    /* A step of two pixels or less cuts; a new frame replaces a glide still running. */
    CameraPose near = { is.x + .001f, is.y, is.size };
    CHECK(!camera_glide_start(&g, near, is, camera_motion_jump(near.x, near.y, is.x, is.y, is.size, 1440), &next, 10.05));
    CHECK(camera_same_pose(camera_glided(&g, is, 10.05), is));
    /* A still frame (no rule): over its straight line's duration, within the bounds. */
    CameraTrajectory still = next;
    still.frameTime = 0;
    still.duration = 0;
    CHECK(camera_glide_start(&g, was, is, jump, &still, 20));
    NEAR(g.duration, CAMERA_GLIDE_SHORTEST, 1e-9);
    still.duration = 5;
    CHECK(camera_glide_start(&g, was, is, jump, &still, 20));
    NEAR(g.duration, CAMERA_GLIDE_LONGEST, 1e-9);
    /* A key let go at 15 fps, steered from its time after the picture for the next refresh was
     * drawn with the key held: the view eases from that picture and never steps back. The curve
     * keeps the held pan's speed to the end of the driven step and slows within the next
     * (camera_law_between), so the picture after the drawn one is ahead of it even without the
     * glide (on straight lines it was behind). */
    CameraTrajectory held = { 0 };
    held.duration = INFINITY;
    held.from = held.to = (CameraPose) { 100, 50, 20 };
    held.frameTime = held.smoothDt = 1 / 15.f;
    held.zoomRate = 5;
    held.driveX = 1;
    held.panSpeed = 1.5f / 20;
    held.easing = 9;
    held.driveFrames = INFINITY;
    held.aspect = 16 / 9.f;
    double period = 1 / 60.0, drawnFor = 1 + period;
    CameraPose drawn = camera_at(&held, drawnFor);
    CameraTrajectory let = held;
    camera_law_release(&let, 1 - .3 * period, camera_law_epsilon(20, 1440));
    CameraPose back = camera_at(&let, drawnFor + period);
    CHECK(back.x > drawn.x);
    CameraGlide steer = { 0 };
    CHECK(camera_glide_steer(&steer, drawn, drawnFor, (drawn.x - camera_at(&let, drawnFor).x) * 1440 / 40, &let));
    NEAR(camera_glided(&steer, camera_at(&let, drawnFor), drawnFor).x, drawn.x, 1e-4);
    float shownX = drawn.x;
    for (int k = 1; k < 12; k++) {
        float x = camera_glided(&steer, camera_at(&let, drawnFor + k * period), drawnFor + k * period).x;
        CHECK(x >= shownX);
        shownX = x;
    }
    NEAR(shownX, camera_at(&let, drawnFor + 11 * period).x, 1e-5);
    /* Unchanged under the picture: no glide. */
    CHECK(!camera_glide_steer(&steer, drawn, drawnFor, 0, &held));

    /* A correction from the last keyboard trajectory must never reappear
     * when the pointer releases a stationary view. Test both handover orders. */
    for (int button = 2; button <= 4; button += 2) {
        for (int i = 0; i < 3; i++) {
            CameraGlide old = { 10, .1, 5, -4, .3f };
            CHECK(camera_glide_tracks_path(&old, i == 0 ? 0 : button, i == 2 ? 0 : button) ==
                (i == 2 ? CAMERA_HANDOVER_FROM_DRAWN : CAMERA_HANDOVER_GRIP));
            for (int k = 0; k < 12; k++)
                CHECK(camera_same_pose(camera_glided(&old, drawn, 10 + k / 144.), drawn));
        }
    }
    CHECK(camera_glide_tracks_path(&steer, 0, 0) == CAMERA_HANDOVER_PATH);

    /* An up the launcher did not steer (raw input off, Wayland): the display held the view where
     * the pointer left it, and the game's release frame puts it 30 px away. The handover is
     * measured from the picture drawn last and eases from it, never cutting to the new pose. */
    CameraTrajectory released = { 0 };
    released.from = released.to = (CameraPose) { 100 + 30 * 40 / 1440.f, 50, 20 };
    released.frameTime = 1 / 15.f;
    released.aspect = 16 / 9.f;
    CameraPose heldView = { 100, 50, 20 };
    double heldFor = 2 + period, handedAt = 2;
    CameraGlide up = { 0 };
    CHECK(camera_glide_tracks_path(&up, 2, 0) == CAMERA_HANDOVER_FROM_DRAWN);
    double upAt = fmax(heldFor, handedAt);
    CameraPose landed = camera_at(&released, upAt);
    double gap = camera_motion_jump(heldView.x, heldView.y, landed.x, landed.y, landed.size, 1440);
    NEAR(gap, 30, 1e-3);
    CHECK(camera_glide_start(&up, heldView, landed, gap, &released, upAt));
    NEAR(camera_glided(&up, camera_at(&released, heldFor), heldFor).x, heldView.x, 1e-5);
    float lastX = heldView.x;
    for (int k = 1; k <= 8; k++) {
        double t = heldFor + k * period;
        float x = camera_glided(&up, camera_at(&released, t), t).x;
        CHECK(x >= lastX && x - lastX < .5f * 30 * 40 / 1440.f); /* no step takes the whole gap */
        lastX = x;
    }
    NEAR(lastX, landed.x, 1e-5);
}


/* ---- Raw input steering (async_camera_input.h) ---- */

static void input_setup(CameraInput *in)
{
    camera_input_init(in);
    /* Unity's W pans up, A left; the wheel zooms. */
    int data[1 + 3 * 4 + 4] = { 4, STEER_PAN_UP, 119, 0, STEER_PAN_LEFT, 97, 0, STEER_ZOOM_IN, STEER_SCROLL_UP, 0, STEER_ZOOM_OUT, STEER_SCROLL_DOWN, 0 };
    float limits[4] = { 1.2f, 4, 20, 10 };
    memcpy(data + 13, limits, sizeof limits);
    CHECK(camera_steer_bindings(&in->steer, data, 17) == 0);
}

/* A still camera at the game's frame (time 10, 60 fps), keys and the wheel free. */
static SteerFrame input_frame(int taken)
{
    SteerFrame f;
    memset(&f, 0, sizeof f);
    f.width = 1600;
    f.height = 900;
    f.cameraKeys = 3;
    f.inputSequence = (unsigned short)taken;
    f.path.start = 10;
    f.path.from = f.path.to = (CameraPose) { 100, 100, 10 };
    f.path.frameTime = f.path.smoothDt = 1 / 60.f;
    f.path.zoomRate = 10;
    f.path.panSpeed = 1 / 20.f;
    f.path.easing = 6;
    f.path.aspect = 16 / 9.f;
    return f;
}

/* The pointer stops after a zoomed drag. The point under it must stay there
 * through the button up, even while the game still sends held frames. */
static void drag_release(void)
{
    const float sizes[] = { 8, 10, 14 };
    const int rates[] = { 15, 30, 60, 120 };
    const float aspect = 16 / 9.f;
    for (int b = 1; b <= 2; b++) for (int taken = 0; taken <= 1; taken++)
    for (int i = 0; i < 3; i++) for (int j = 0; j < 4; j++) {
        CameraInput in;
        input_setup(&in);
        camera_steer_pointer(&in.steer, .25, .375);
        CHECK(camera_input_button(&in, b, 1, 10, (SteerArea){ 20, 30, 20 * aspect, 20, 0 }));
        float x = 20 + 5 * aspect, y = 42.5f, size = sizes[i];
        float cx = x - .5f * size * aspect, cy = y + .25f * size;
        SteerFrame f = input_frame(taken ? in.steer.number : 0), out;
        f.width = 1200;
        f.path.from = f.path.to = (CameraPose){ x, y, size };
        f.path.frameTime = 1.f / rates[j];
        if (taken) {
            f.dragButton = b == 1 ? 2 : 4;
            f.renderHeight = 720;
            f.anchorX = x - 3; f.anchorY = y + 2;
            cx -= 3; cy += 2 + 2 * size / f.renderHeight;
        }
        camera_steer_pointer(&in.steer, .75, .625);
        CHECK(camera_steer_apply(&in.steer, &f, &out));
        NEAR(camera_law_at(&out.path, 10.4).x, cx, 1e-4);
        NEAR(camera_law_at(&out.path, 10.4).y, cy, 1e-4);
        CHECK(camera_input_button(&in, b, 0, 10.5, (SteerArea){ cx - size * aspect, cy - size, 2 * size * aspect, 2 * size, 0 }));
        CHECK(camera_steer_apply(&in.steer, &f, &out));
        CHECK(!out.dragButton);
        for (int k = 0; k <= 12; k++) {
            CameraPose p = camera_law_at(&out.path, 10.5 + k / 144.);
            NEAR(p.x, cx, 1e-4);
            NEAR(p.y, cy, 1e-4);
        }
    }
}

/* Replay through a game-thread stall. A turn, its reversal and the up all
 * precede the next frame. Check the world coordinate at each refresh. */
static void zoom_while_dragging(void)
{
    CameraInput in;
    input_setup(&in);
    camera_steer_pointer(&in.steer, .5, .5);
    SteerArea view = { 100 - 10 * 16 / 9.f, 90, 20 * 16 / 9.f, 20, 0 };
    CHECK(camera_input_button(&in, 1, 1, 10, view));
    SteerFrame f = input_frame(in.steer.number), out;
    f.dragButton = 2;
    f.anchorX = f.anchorY = 100;
    f.path.smoothDt = f.path.frameTime = 1 / 30.f;
    CHECK(camera_input_scroll(&in, 1, 10.01));
    for (int k = 1; k <= 36; k++) {
        double t = 10.01 + k / 144.;
        float u = .5f + (k < 14 ? k : 14) / 64.f, v = .5f - (k < 14 ? k : 14) / 96.f;
        if (k <= 14) camera_steer_pointer(&in.steer, u, 1 - v);
        if (k == 10) CHECK(camera_input_scroll(&in, -2, t));
        if (k == 14) CHECK(camera_input_button(&in, 1, 0, t, view));
        CHECK(camera_steer_apply(&in.steer, &f, &out));
        CameraPose p = camera_law_at(&out.path, t);
        if (k == 9) CHECK(p.size < 10);
        if (k == 36) CHECK(p.size > 10);
        NEAR(p.x + (u - .5f) * 2 * p.size * out.path.aspect, 100, .002f);
        NEAR(p.y + (v - .5f) * 2 * p.size, 100, .002f);
    }
}

static float input_y(CameraInput *in, int taken, double t)
{
    SteerFrame f = input_frame(taken), out;
    camera_steer_apply(&in->steer, &f, &out);
    return camera_law_at(&out.path, t).y;
}

/* Both buttons can arrive at the game's next poll after the display has
 * already moved. Its next frame must use the original grip, even if the
 * pointer has moved again, and the up must end the display's hold. */
static void delayed_drag(void)
{
    for (int b = 1; b <= 2; b++) for (int taken = 0; taken <= 1; taken++) {
        CameraInput in;
        input_setup(&in);
        SteerFrame f = input_frame(0), out;
        f.generation = 45;
        f.releaseSequence = 3;
        f.renderHeight = 720;
        SteerArea view = { 80, 90, 40, 20, f.generation };
        camera_steer_pointer(&in.steer, .5, .5);
        CHECK(camera_input_button(&in, b, 1, 10.01, view));
        CHECK(camera_steer_apply(&in.steer, &f, &out));
        CameraGrab press, up;
        if (taken) {
            CHECK(camera_input_match_grab(&in, b, 1, 10.012, &press));
            f.inputSequence = in.taken;
            f.dragButton = out.dragButton;
            f.anchorX = out.anchorX;
            f.anchorY = out.anchorY;
        }
        camera_steer_pointer(&in.steer, .5, .35);
        CHECK(camera_steer_apply(&in.steer, &f, &out));
        NEAR(out.path.from.y, 97, 1e-4);
        view.bottom -= 3;
        camera_steer_pointer(&in.steer, .5, .6);
        CHECK(camera_input_button(&in, b, 0, 10.025, view));
        camera_steer_pointer(&in.steer, .5, .1);
        CHECK(camera_steer_apply(&in.steer, &f, &out));
        CHECK(!out.dragButton && out.releaseSequence == f.releaseSequence + 1);
        NEAR(out.path.from.y, 102, 1e-4);
        if (!taken) CHECK(camera_input_match_grab(&in, b, 1, 10.055, &press));
        CHECK(camera_input_match_grab(&in, b, 0, 10.056, &up));
        CHECK(press.generation == f.generation && up.generation == f.generation);
        CHECK(press.time == 10.01 && up.time == 10.025);
        NEAR(press.y, 100, 1e-4);
        NEAR(press.y - (up.v - .5f) * press.viewHeight, out.path.from.y, 1e-4);
        CHECK(!camera_input_match_grab(&in, b, 0, 10.065, &up) && up.time == 10.065);
        /* A view from a different world cannot move the new one. */
        f.generation++;
        f.dragButton = 0;
        CHECK(!camera_steer_apply(&in.steer, &f, &out));
    }
}

static void input(void)
{
    CameraInput in;
    double time;
    /* A key from the source steers from its time until a frame takes it. */
    input_setup(&in);
    CHECK(camera_input_key(&in, 87, 119, 1, 10.2));
    NEAR(input_y(&in, 0, 10.2), 100, 1e-3);
    CHECK(input_y(&in, 0, 10.4) > 100.5f);
    camera_input_polled(&in, 10.25);
    CHECK(camera_input_match(&in, INPUT_KEY, 87, 1, 10.25, &time) && time == 10.2);
    CHECK(input_y(&in, in.taken, 10.4) == 100); /* the frame has it */

    /* The window's event first: the source's is taken when it comes, not steered. */
    input_setup(&in);
    camera_input_polled(&in, 10.2);
    CHECK(!camera_input_match(&in, INPUT_KEY, 87, 1, 10.21, &time) && time == 10.21);
    CHECK(!camera_input_key(&in, 87, 119, 1, 10.215));
    CHECK(in.taken != 0 && in.raced == 1);
    CHECK(input_y(&in, in.taken, 10.4) == 100);
    CHECK(camera_input_key(&in, 87, 119, 0, 10.3)); /* its up is the source's again */

    /* An event the game never gets goes a whole poll after it came. */
    input_setup(&in);
    camera_input_key(&in, 87, 119, 1, 10.2);
    camera_input_polled(&in, 10.25);
    CHECK(in.taken == 0);
    camera_input_polled(&in, 10.3);
    CHECK(in.taken != 0 && in.dropped == 1);
    CHECK(input_y(&in, in.taken, 10.4) == 100);

    /* The layout changed while W was held (the key types Z now): it goes up as the W it went
     * down as, also after another key's up moved it in the list. */
    input_setup(&in);
    CHECK(!camera_input_key(&in, 81, 113, 1, 10.1));
    CHECK(camera_input_key(&in, 87, 119, 1, 10.2));
    CHECK(in.steer.up == 1);
    camera_input_key(&in, 81, 97, 0, 10.25);
    CHECK(camera_input_key(&in, 87, 122, 0, 10.3));
    CHECK(in.steer.up == 0 && in.heldKeyCount == 0);
    CHECK(!camera_input_key(&in, 87, 122, 1, 10.4)); /* and down again as Z, which pans nothing */

    /* A repeat does not steer; the window's repeat matches the source's. */
    input_setup(&in);
    CHECK(camera_input_key(&in, 87, 119, 1, 10.2));
    CHECK(!camera_input_key(&in, 87, 119, 1, 10.23));
    CHECK(camera_input_key(&in, 65, 97, 1, 10.24));
    CHECK(camera_input_match(&in, INPUT_KEY, 87, 1, 10.25, &time) && time == 10.2);
    CHECK(camera_input_match(&in, INPUT_KEY, 87, 2, 10.25, &time) && time == 10.23);
    CHECK(camera_input_match(&in, INPUT_KEY, 65, 1, 10.25, &time) && time == 10.24);
    CHECK(in.pendingCount == 0);

    /* A key let go: the view stops where it was and never comes back. */
    input_setup(&in);
    camera_input_key(&in, 87, 119, 1, 10.2);
    CHECK(camera_input_key(&in, 87, 119, 0, 10.4));
    float stopped = input_y(&in, 0, 10.6), later = input_y(&in, 0, 11.5);
    CHECK(later >= stopped && later - input_y(&in, 0, 11.4) < .01f);
    CHECK(input_y(&in, 0, 10.4) > 100.5f);

    /* A key let go mid-step: the step under way keeps its drive (CameraTrajectory.Releasing), so
     * the view goes on as it was shown to the step's end and eases from there. */
    {
        CameraInput held;
        input_setup(&held);
        input_setup(&in);
        camera_input_key(&held, 87, 119, 1, 10.2);
        camera_input_key(&in, 87, 119, 1, 10.2);
        CHECK(camera_input_key(&in, 87, 119, 0, 10.405));
        /* Steps at 60 fps from 10.2: the one under way at 10.405 ends at 10.2 + 13 / 60. */
        for (int k = 0; k <= 10; k++) {
            double t = 10.405 + k * (10.2 + 13 / 60. - 10.405) / 10;
            NEAR(input_y(&in, 0, t), input_y(&held, 0, t), 1e-4);
        }
        float last = input_y(&in, 0, 10.405);
        for (int k = 1; k < 240; k++) {
            float y = input_y(&in, 0, 10.405 + k / 240.);
            CHECK(y >= last - 1e-4f);
            last = y;
        }
    }

    /* A released pan rebased in its last driven step (a wheel turn in the key up's tail): the
     * part of the step left keeps its share of the drive, so the pan comes to rest where it
     * would have. Dropping it stopped the pan short by that share of a step's drive. */
    {
        CameraTrajectory t = { 0 };
        t.start = 10;
        t.duration = INFINITY;
        t.from = t.to = (CameraPose) { 0, 0, 8 };
        t.frameTime = t.smoothDt = 1 / 15.f;
        t.zoomRate = 5;
        t.driveX = 1;
        t.panSpeed = .02f;
        t.easing = 9;
        t.driveFrames = 5;
        t.aspect = 1;
        t.duration = camera_law_settle(&t, 1e-6f);
        double split = 10 + 4.8 / 15;
        CameraTrajectory q = camera_law_rebase(&t, split);
        NEAR(q.driveFrames, .2f, 1e-4);
        NEAR(camera_at(&q, split).x, camera_at(&t, split).x, 1e-5);
        q.duration = camera_law_settle(&q, 1e-6f);
        float rest = camera_at(&t, 20).x, rebased = camera_at(&q, 20).x;
        CHECK(rest > 1);
        NEAR(rebased, rest, 1e-3);
        /* A whole count drives whole steps, as before. */
        NEAR(camera_law_drive(&t, 5), 1, 0);
        NEAR(camera_law_drive(&t, 6), 0, 0);
        NEAR(camera_law_drive(&q, 1), .2, 1e-4);
        NEAR(camera_law_drive(&q, 2), 0, 0);
    }

    /* A high-resolution wheel can turn back more often than forward yet still zoom in. */
    input_setup(&in);
    camera_steer_pointer(&in.steer, .5, .5);
    camera_input_scroll(&in, 1, 10.1);
    camera_input_scroll(&in, -.25, 10.11);
    camera_input_scroll(&in, -.25, 10.12);
    {
        SteerFrame f = input_frame(0), out;
        CHECK(camera_steer_apply(&in.steer, &f, &out));
        NEAR(out.path.to.size, 10 / 1.2f, 1e-4);
        camera_input_scroll(&in, -.5, 10.13);
        CHECK(camera_steer_apply(&in.steer, &f, &out));
        NEAR(out.path.to.size, 10, 1e-4);
    }

    /* A wheel turn zooms at the pointer; without one in the window, not. */
    input_setup(&in);
    CHECK(!camera_input_scroll(&in, 1, 10.1));
    camera_steer_pointer(&in.steer, .5, .5);
    CHECK(camera_input_scroll(&in, 1, 10.2));
    {
        SteerFrame f = input_frame(0), out;
        CHECK(camera_steer_apply(&in.steer, &f, &out));
        CHECK(camera_law_at(&out.path, 10.5).size < 9.5f);
        NEAR(camera_law_at(&out.path, 10.5).x, 100, 1e-3);
    }
    /* The window brings both turns: the first is the one without a pointer. */
    CHECK(camera_input_match(&in, INPUT_SCROLL, 0, 1, 10.25, &time) && time == 10.1);
    CHECK(camera_input_match(&in, INPUT_SCROLL, 0, 1, 10.25, &time) && time == 10.2);

    /* A pan button during a key pan holds the view from its time (CameraSteerTests'). */
    input_setup(&in);
    camera_steer_pointer(&in.steer, .5, .5);
    camera_input_key(&in, 87, 119, 1, 10.2);
    float at = input_y(&in, 0, 10.4);
    SteerArea view = { 100 - 10 * 16 / 9.f, at - 10, 20 * 16 / 9.f, 20, 0 };
    CHECK(camera_input_button(&in, 1, 1, 10.4, view));
    {
        SteerFrame f = input_frame(0), out;
        camera_steer_apply(&in.steer, &f, &out);
        CHECK(out.dragButton == 2);
        NEAR(camera_law_at(&out.path, 10.59).y, at, 1e-3);
        NEAR(out.anchorY, at, 1e-3);
    }
    CHECK(camera_input_button(&in, 1, 0, 10.6, view));
    {
        SteerFrame f = input_frame(0), out;
        camera_steer_apply(&in.steer, &f, &out);
        CHECK(out.dragButton == 0);
        NEAR(camera_law_at(&out.path, 10.6).y, at, 1e-3);
        CHECK(camera_law_at(&out.path, 10.8).y > at);
    }
    /* The left button is numbered and matched, but steers nothing. */
    CHECK(!camera_input_button(&in, 0, 1, 10.7, view));
    CHECK(camera_input_match(&in, INPUT_BUTTON, 0, 1, 10.75, &time) && time == 10.7);

    /* Keys and the wheel off in the frame (a text field has the focus): not steered. */
    input_setup(&in);
    camera_input_key(&in, 87, 119, 1, 10.2);
    {
        SteerFrame f = input_frame(0), out;
        f.cameraKeys = 0;
        camera_steer_apply(&in.steer, &f, &out);
        CHECK(camera_law_at(&out.path, 10.4).y == 100);
    }

    /* Windows' raw events, read as GLFW reads the window's messages. */
    int code, down;
    CHECK(camera_raw_keyboard(0x11, 0, 0x57, &code, &down) && code == 0x11 && down);      /* W */
    CHECK(camera_raw_keyboard(0x11, 1, 0x57, &code, &down) && code == 0x11 && !down);     /* W up */
    CHECK(camera_raw_keyboard(0x48, 2, 0x26, &code, &down) && code == 0x148);             /* Up (E0) */
    CHECK(camera_raw_keyboard(0x36, 0, 0xA1, &code, &down) && code == 0x36);              /* right Shift */
    CHECK(camera_raw_keyboard(0x45, 0, 0x90, &code, &down) && code == 0x145);             /* NumLock */
    CHECK(camera_raw_keyboard(0x1D, 4, 0x13, &code, &down) && code == 0x45);              /* Pause (E1 1D) */
    CHECK(camera_raw_keyboard(0x1D, 2, 0xA3, &code, &down) && code == 0x11D);             /* right Ctrl */
    CHECK(!camera_raw_keyboard(0x2A, 2, 0xFF, &code, &down));                             /* a fake Shift */
    CHECK(!camera_raw_keyboard(0x45, 0, 0xFF, &code, &down));                             /* Pause's second half */
    CameraRawMouse m = camera_raw_mouse(0x4 | 0x400, (unsigned short)(short)-120);
    CHECK(m.downs == 2 && m.ups == 0 && m.wheel == -1);
    m = camera_raw_mouse(0x2 | 0x20, 0);
    CHECK(m.downs == 0 && m.ups == 5 && m.wheel == 0);
}

/* A pan button going down during a key pan (camera_grip): the grip is read from the picture drawn
 * last, and a picture drawn before its steer comes holds there, so the view never steps back. */
static void grip_hold(void)
{
    CameraTrajectory pan = { 0 };
    pan.start = 10;
    pan.duration = INFINITY;
    pan.from = pan.to = (CameraPose) { 50, 70, 8 };
    pan.frameTime = pan.smoothDt = 1 / 15.f;
    pan.driveX = 1;
    pan.driveFrames = INFINITY;
    pan.panSpeed = .5f;
    pan.easing = 3;
    pan.aspect = 1.5f;
    const double period = 1 / 60.0;
    for (int holding = 0; holding < 2; holding++) {
        CameraPose drawn = { 0 }, grip = { 0 };
        double drawnFor = 0;
        float last = -INFINITY, back = 0;
        CameraTrajectory shown = pan;
        for (int i = 0; i < 12; i++) {
            double tick = 10.2 + i * period;
            /* The grip is read after picture 4; picture 5 is drawn before its steer, 6 on after it. */
            int holds = holding && i == 5;
            if (i == 6) {
                shown.frameTime = 0;
                shown.duration = 0;
                shown.from = shown.to = grip;
            }
            CameraPose next = camera_grip_hold(holds, drawnFor, 1, drawn, camera_law_at(&shown, tick + period));
            drawn = next;
            drawnFor = tick + period;
            if (i == 4) grip = drawn;
            if (next.x < last) back = fmaxf(back, last - next.x);
            last = next.x;
        }
        if (holding) CHECK(back == 0);
        else CHECK(back > .1f); /* without the hold: a refresh's motion back */
    }
    /* No hold before a picture was drawn, or once the game's view changed. */
    CameraPose a = { 1, 2, 3 }, b = { 4, 5, 6 };
    CHECK(camera_same_pose(camera_grip_hold(1, 0, 1, a, b), b));
    CHECK(camera_same_pose(camera_grip_hold(1, 5, 0, a, b), b));
    CHECK(camera_same_pose(camera_grip_hold(0, 5, 1, a, b), b));
    CHECK(camera_same_pose(camera_grip_hold(2, 5, 1, a, b), a));
}

/* A wall-clock pan (driveFrames infinite) below 6 fps let go: the steps the keys drove keep the
 * rest of the frame over ten 60 Hz steps, so the view does not step back at the release. */
static void wall_clock_release(void)
{
    CameraTrajectory pan = { 0 };
    pan.start = 10;
    pan.duration = INFINITY;
    pan.from = pan.to = (CameraPose) { 50, 70, 20 };
    pan.frameTime = pan.smoothDt = .6f;
    pan.driveY = 1;
    pan.driveFrames = INFINITY;
    pan.panSpeed = .5f;
    pan.easing = 3;
    pan.aspect = 1.5f;
    double now = 10.9;
    CameraPose held = camera_law_at(&pan, now);
    CameraTrajectory let = pan;
    camera_law_release(&let, now, camera_law_epsilon(20, 1440));
    CHECK(let.wallClock == 1);
    NEAR(camera_law_at(&let, now).y, held.y, 1e-4);
    /* Without the flag the release drops the rest of each step since the start. */
    let.wallClock = 0;
    CHECK(camera_law_at(&let, now).y < held.y - 1);
}

/* A key let go during a wall-clock pan's step: no step to keep (the game lands by the time held,
 * AsyncCameraView.HeldByTime), so the steer rebases at the up and the view stops from there. */
static void wall_clock_key_up(void)
{
    CameraTrajectory pan = { 0 };
    pan.start = 10;
    pan.duration = INFINITY;
    pan.from = pan.to = (CameraPose) { 50, 70, 20 };
    pan.frameTime = pan.smoothDt = .6f;
    pan.driveY = 1;
    pan.driveFrames = INFINITY;
    pan.panSpeed = .5f;
    pan.easing = 3;
    pan.aspect = 1.5f;
    float through;
    CHECK(!camera_law_releasing(&pan, 10.9, &through));
    /* At 15 fps the step under way keeps its drive. */
    CameraTrajectory steady = pan;
    steady.frameTime = steady.smoothDt = 1 / 15.f;
    CHECK(camera_law_releasing(&steady, 10.1, &through));
    NEAR(through, 2, 1e-6);
    CameraPose up = camera_law_at(&pan, 10.9);
    CameraTrajectory let = camera_law_rebase(&pan, 10.9);
    let.driveX = let.driveY = let.driveFrames = 0;
    let.duration = camera_law_settle(&let, camera_law_epsilon(20, 1440));
    NEAR(camera_law_at(&let, 10.9).y, up.y, 1e-4);
    /* Short of the step's end the drive would have reached, and never back. */
    CHECK(camera_law_at(&let, 13).y < camera_law_at(&pan, 11.2).y - 1);
    CHECK(camera_law_at(&let, 13).y >= up.y - 1e-4);
}

/* A camera flight the game started (a message's camera focus at 15 fps): its first frame lands
 * thousands of pixels from the view shown. The display eases it out over CAMERA_FLIGHT_GLIDE, no
 * refresh moving more than a smoothstep's peak share of it beside the flight's own motion, and
 * the flight's next frame, a little off the last one's trajectory, joins that glide instead of
 * restarting it from a standstill. */
static void flight_start_glide(void)
{
    CameraTrajectory last = flight();
    last.flight = 0;
    last.duration = 0;
    last.from = last.to = (CameraPose) { 0, 0, 20 };
    CameraTrajectory next = flight();
    next.frameTime = next.smoothDt = 1 / 15.f;
    next.from = (CameraPose) { 12, 20, 14 };
    next.to = (CameraPose) { 40, 60, 8 };
    double period = 1 / 60.0, now = 10.07, jump;
    CameraGlide g = { 0 };
    CHECK(camera_glide_handover(&g, &last, &next, NULL, 0, 1440, now, &jump));
    CHECK(jump >= CAMERA_FLIGHT_GLIDE_PIXELS);
    NEAR(g.duration, CAMERA_FLIGHT_GLIDE, 1e-9);
    CameraPose shown = camera_glided(&g, camera_at(&next, now), now);
    CHECK(camera_same_pose(shown, last.from));
    double total = jump, worst = 0;
    CameraTrajectory later = next;
    later.start = next.start + next.frameTime;
    later.smoothDt = 1 / 14.f;
    later.from = camera_at(&next, later.start);
    later.from.x += .05f;
    int folded = 0;
    for (int i = 1; i * period <= CAMERA_FLIGHT_GLIDE + 2 * period; i++) {
        double t = now + i * period;
        CameraTrajectory *path = t >= later.start + .01 ? &later : &next;
        if (path == &later && !folded) {
            double start = g.start;
            CameraPose before = camera_glided(&g, camera_at(&next, t), t);
            CHECK(camera_glide_handover(&g, &next, &later, NULL, 0, 1440, t, &jump));
            NEAR(g.start, start, 1e-9);
            NEAR(g.duration, CAMERA_FLIGHT_GLIDE, 1e-9);
            CameraPose after = camera_glided(&g, camera_at(&later, t), t);
            NEAR(after.x, before.x, 1e-3);
            NEAR(after.y, before.y, 1e-3);
            NEAR(after.size, before.size, 1e-4);
            folded = 1;
        }
        CameraPose p = camera_glided(&g, camera_at(path, t), t);
        double own = camera_pose_gap(camera_at(path, t - period), camera_at(path, t), 1440);
        double step = camera_pose_gap(shown, p, 1440) - own;
        if (step > worst) worst = step;
        shown = p;
    }
    CHECK(folded);
    CHECK(worst < 1.6 * total * period / CAMERA_FLIGHT_GLIDE);
    CHECK(camera_same_pose(shown, camera_at(&later, now + (int)((CAMERA_FLIGHT_GLIDE + 2 * period) / period) * period)));
    /* A pan key pressed during that glide, steered onto a trajectory near the flight's, joins it
     * too: from the picture drawn, on the glide's schedule. */
    g = (CameraGlide) { 0 };
    CHECK(camera_glide_handover(&g, &last, &next, NULL, 0, 1440, now, &jump));
    double t = now + 4 * period;
    CameraPose drawn = camera_glided(&g, camera_at(&next, t), t);
    CameraTrajectory keyed = next;
    keyed.from.x += .2f;
    CHECK(camera_glide_steer(&g, drawn, t, 10, &keyed));
    NEAR(g.start, now, 1e-9);
    NEAR(g.duration, CAMERA_FLIGHT_GLIDE, 1e-9);
    CameraPose after = camera_glided(&g, camera_at(&keyed, t), t);
    NEAR(after.x, drawn.x, 1e-3);
    NEAR(after.y, drawn.y, 1e-3);
    NEAR(after.size, drawn.size, 1e-4);
    /* A pan button gripped during it: the grip drops the glide, the zoom goes on from the size
     * drawn on the same schedule, the center left to the pointer. */
    CameraGlide kept = g;
    CHECK(camera_glide_tracks_path(&g, 0, 2) == CAMERA_HANDOVER_GRIP);
    CHECK(!(g.duration > 0));
    camera_glide_grip_zoom(&g, kept, drawn, t, 1440, &keyed);
    NEAR(g.start, now, 1e-9);
    NEAR(g.duration, CAMERA_FLIGHT_GLIDE, 1e-9);
    CHECK(g.dx == 0 && g.dy == 0);
    NEAR(camera_glided(&g, camera_at(&keyed, t), t).size, drawn.size, 1e-4);
    /* A flight's first frame coming while the button is held: its zoom eases in from the size drawn. */
    CameraGlide none = { 0 };
    CameraPose held = { 0, 0, 20 };
    camera_glide_grip_zoom(&g, none, held, now, 1440, &next);
    NEAR(g.start, now, 1e-9);
    NEAR(g.duration, CAMERA_FLIGHT_GLIDE, 1e-9);
    NEAR(camera_glided(&g, camera_at(&next, now), now).size, 20, 1e-4);
    /* A small zoom step does not glide. */
    g = none;
    held.size = camera_at(&next, now).size + .01f;
    camera_glide_grip_zoom(&g, none, held, now, 1440, &next);
    CHECK(!(g.duration > 0));
}

/* A pan key let go at 15 and 30 fps (CameraTrajectory.WithKeys, AsyncCameraLawTests'
 * AReleasedPanSlowsWithoutStairs: the same numbers): the curve between steps slows without
 * stairs, never faster again, and carries on at the speed shown across an advance (a frame that
 * landed on the view hands the display its trajectory from the last step) and a rebase. */
static void release_curve(void)
{
    for (int fps = 15; fps <= 30; fps += 15) {
        CameraTrajectory held = { 0 };
        held.start = 10;
        held.duration = INFINITY;
        held.from = held.to = (CameraPose) { 100, 50, 20 };
        held.frameTime = held.smoothDt = 1.f / fps;
        held.zoomRate = 5;
        held.driveX = 1;
        held.panSpeed = 1.5f / 20;
        held.easing = 9;
        held.driveFrames = INFINITY;
        held.aspect = 16 / 9.f;
        double up = 13 + .37 / fps, refresh = 1 / 60.0;
        float through = 0;
        CHECK(camera_law_releasing(&held, up, &through));
        CameraTrajectory let = held;
        let.driveFrames = through;
        let.duration = camera_law_settle(&let, camera_law_epsilon(20, 1440));
        NEAR(camera_law_at(&let, up + .5 / fps).x, camera_law_at(&held, up + .5 / fps).x, 1e-4);
        float steps[43], jerk = 0;
        for (int k = 0; k < 43; k++)
            steps[k] = (camera_law_at(&let, up + (k - 2) * refresh).x - camera_law_at(&let, up + (k - 3) * refresh).x) * 1440 / 40;
        for (int k = 1; k < 43; k++) {
            CHECK(steps[k] <= steps[k - 1] + .01f);
            if (k < 42) jerk += fabsf(steps[k + 1] - 2 * steps[k] + steps[k - 1]);
        }
        CHECK(jerk / steps[0] < .8f);
        /* A rebase where the view slows: the same pose, the same speed, the same rest. */
        double at = up + 2.5 / fps;
        CameraTrajectory q = camera_law_rebase(&let, at);
        q.duration = camera_law_settle(&q, camera_law_epsilon(20, 1440));
        NEAR(camera_law_at(&q, at).x, camera_law_at(&let, at).x, 1e-4);
        float before = camera_law_at(&let, at).x - camera_law_at(&let, at - .002).x;
        float after = camera_law_at(&q, at + .002).x - camera_law_at(&q, at).x;
        NEAR(after / before, 1, .1);
        NEAR(camera_law_at(&q, 20).x, camera_law_at(&let, 20).x, 1e-3);
    }
}

int main(void)
{
    trajectory();
    edge_stop();
    drag_and_history();
    photographs();
    ticks();
    display_wait();
    constants();
    refresh_clock();
    counters();
    motion();
    glide();
    centered_zoom();
    flight_start_glide();
    input();
    drag_release();
    delayed_drag();
    zoom_while_dragging();
    grip_hold();
    wall_clock_release();
    wall_clock_key_up();
    release_curve();
    if (failures) {
        fprintf(stderr, "async_camera_test: %d failed\n", failures);
        return 1;
    }
    printf("async_camera_test: ok\n");
    return 0;
}
