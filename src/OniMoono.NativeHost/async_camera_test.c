/* Tests of the async camera's display model and motion metrics (async_camera_model.h,
 * async_camera_metrics.h), built and run by build-linux.sh: a failure fails the build. */
#include <stdio.h>
#include <stdlib.h>
#include "async_camera_model.h"
#include "async_camera_metrics.h"

static int failures;
#define CHECK(cond) do { if (!(cond)) { fprintf(stderr, "async_camera_test:%d: %s\n", __LINE__, #cond); failures++; } } while (0)
#define NEAR(a, b, eps) CHECK(fabs((double)(a) - (double)(b)) <= (eps))

static void trajectory(void)
{
    CameraTrajectory t = { 10, 1, { 0, 0, 8 }, { 10, 20, 16 }, 5, 5, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1.5f, 0 };
    CameraPose p = camera_at(&t, 9);
    CHECK(p.x == 0 && p.y == 0 && p.size == 8); /* before the start: where it started */
    p = camera_at(&t, 11.5);
    CHECK(p.x == 10 && p.y == 20 && p.size == 16); /* after the end: the destination */
    /* Exponential approach: 1 - e^(-rate * age). */
    p = camera_at(&t, 10.2);
    double k = 1 - exp(-5 * .2);
    NEAR(p.x, 10 * k, 1e-4);
    NEAR(p.size, 8 + 8 * k, 1e-4);
    /* Linear without rates. */
    CameraTrajectory linear = { 0, 2, { 0, 0, 8 }, { 4, 0, 8 }, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0 };
    NEAR(camera_at(&linear, 1).x, 2, 1e-6);
    /* A held key drives on past the easing. */
    CameraTrajectory drive = { 0, 1, { 0, 0, 8 }, { 0, 0, 8 }, 4, 0, 3, 0, 1, 0, 0, 0, 0, 0, 0, 1, 0 };
    CHECK(camera_at(&drive, .5).x > 0 && camera_at(&drive, .9).x > camera_at(&drive, .5).x);
    /* ONI's world limits: x within the bounds less the margin, y up to 1.1 x the top. */
    CameraTrajectory bounded = { 0, 0, { 0, 0, 10 }, { 0, 0, 10 }, 0, 0, 0, 0, 0, 0, 0, 0, 0, 100, 100, 1, 0 };
    CameraPose clamped = camera_constrained(&bounded, (CameraPose) { -50, 500, 10 });
    NEAR(clamped.x, 3.4, 1e-5);
    NEAR(clamped.y, 110 - 3.4, 1e-4);
    /* No limits when the view is wider than the world. */
    clamped = camera_constrained(&bounded, (CameraPose) { -50, 500, 1000 });
    CHECK(clamped.x == -50 && clamped.y == 500);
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
    CameraPhotos p = { { 0 }, { 0, 1, 2 } };
    camera_photographed(&p, 0, 0, 10, 10);
    camera_photographed(&p, 1, 1, 12, 12);
    CHECK(p.order[0] == 1 && p.order[1] == 0 && p.order[2] == CAMERA_GUARD_SLOT);
    camera_photographed(&p, 1, CAMERA_GUARD_SLOT, 13, 13); /* a newer guard goes first */
    CHECK(p.order[0] == CAMERA_GUARD_SLOT && p.order[1] == 1 && p.order[2] == 0);
    camera_photographed(&p, 1, CAMERA_GUARD_SLOT, 5, 14); /* an old guard sent again goes last */
    CHECK(p.order[2] == CAMERA_GUARD_SLOT);
}

static void ticks(void)
{
    double period = camera_period(60);
    NEAR(period, 1 / 60.0, 1e-12);
    NEAR(camera_period(5), 1 / 24.0, 1e-12);
    CHECK(camera_tick(5, 0, period) == 5); /* the first tick is now */
    CHECK(camera_tick(5, 4, period) == 5); /* after a pause, too */
    /* Woken a little late: motion advances by a whole refresh, the phase by 1/32 of the error. */
    double t = camera_tick(1 + period + .002, 1, period);
    NEAR(t, 1 + period + .002 / 32, 1e-9);
    CHECK(camera_tick(1.001, 1, period) >= 1);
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
    camera_motion_snap(&t, 4, 1);
    camera_motion_snap(&t, 2, 1);
    camera_motion_snap(&t, 9, 0); /* in a burst: counted */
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
    camera_motion_snap(&t, 3, 0);
    camera_motion_take(&t, 11, &r);
    CHECK(r.window.pictures == 0 && r.window.snaps == 0 && r.bursts == 0);
    /* A lone moved picture is counted in the window but is no burst. */
    camera_motion_picture(&t, 12, 1, period);
    camera_motion_take(&t, 13, &r);
    CHECK(r.window.pictures == 1 && r.bursts == 0);
    /* The display's own counts replace the CPU estimate from the first one on. */
    camera_motion_picture(&t, 20, 1, period);
    camera_motion_picture(&t, 20 + period, 1, period);
    camera_motion_displayed(&t, 1, 2);
    camera_motion_picture(&t, 20 + 2 * period, 1, period);
    camera_motion_displayed(&t, 1, 1);
    camera_motion_take(&t, 30, &r);
    CHECK(r.window.refreshes == 4 && r.window.missed == 1); /* the first interval's estimate, then 2 + 1 counted */
    CHECK(r.bursts == 1);
    /* More bursts than the report holds: the oldest go. */
    for (int b = 0; b < CAMERA_MOTION_BURSTS + 3; b++) {
        camera_motion_picture(&t, 100 + b, 1, period);
        camera_motion_picture(&t, 100 + b + period, 1, period);
    }
    camera_motion_take(&t, 200, &r);
    CHECK(r.bursts == CAMERA_MOTION_BURSTS && r.droppedBursts == 3);
    NEAR(camera_motion_jump(0, 0, 3, 4, 8, 900), 5 * 900 / 16.0, 1e-9);
    CHECK(camera_motion_refreshes(period * .4, period) == 1 && camera_motion_refreshes(period * 2.4, period) == 2);
}

int main(void)
{
    trajectory();
    drag_and_history();
    photographs();
    ticks();
    constants();
    counters();
    motion();
    if (failures) {
        fprintf(stderr, "async_camera_test: %d failed\n", failures);
        return 1;
    }
    printf("async_camera_test: ok\n");
    return 0;
}
