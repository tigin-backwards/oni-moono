"""scripts/camera-smoothness.py: smoothness from the camera trace, ranking known-bad motion worse."""

import io, contextlib, json, math, os, re, tempfile, unittest

import helpers

cs = helpers.script('camera-smoothness.py')

PERIOD = 1 / 60
HEIGHT = 1440
SIZE = 36.0  # half height in world units: 20 px a world unit
START = 1000.0


def ease(t):
    """A pan of 600 px/s that starts and stops over 0.15 s, 2 s long, from t=0.2 s; x in world units."""

    def speed(s):
        if s < 0.2 or s > 2.35:
            return 0.0
        if s < 0.35:
            return (s - 0.2) / 0.15
        if s > 2.2:
            return (2.35 - s) / 0.15
        return 1.0

    x, out, s = 0.0, [], 0.0
    while s < 2.8:
        out.append(x)
        x += speed(s) * 30 * PERIOD
        s += PERIOD
    return out


def trace(xs, every=1, late=(), offsets=None, handovers=()):
    """A display trace: a picture each refresh (or each `every`th: a lower rate), presented on
    time except at the refreshes in `late` (shown 1.2 refreshes after it was drawn for, and the
    thread, held by it, draws none for the next refresh)."""
    lines = ['# moono camera trace 1']
    last = None
    for n, x in enumerate(xs):
        if n % every or n - 1 in late:
            continue
        at = START + n * PERIOD
        shown = at - 0.5 * PERIOD + (1.2 * PERIOD if n in late else 0)
        x += (offsets or {}).get(n, 0)
        lines.append(f'P {shown:.6f} {at:.6f} {int(last != x)} {x:.5f} 0 {SIZE} {HEIGHT} {PERIOD:.7f}')
        last = x
    for n in handovers:
        lines.append(f'H {START + n * PERIOD - 0.1 * PERIOD:.6f} 0 0 1')
    return '\n'.join(lines) + '\n'


def game_log(xs, every):
    lines = ['[engine] camera trace: refresh 60']
    for n in range(0, len(xs), every):
        lines.append(f'[engine] camera trace: G {START + n * PERIOD - 0.3 * PERIOD:.6f} {xs[n]:.5f} 0 {SIZE} {HEIGHT}')
    return '\n'.join(lines) + '\n'


class CameraSmoothnessTests(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp()
        self.xs = ease(0)

    def write(self, name, text):
        path = os.path.join(self.dir, name)
        with open(path, 'w') as f:
            f.write(text)
        return path

    def run_json(self, *args):
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(cs.main([*args, '--json']), 0)
        return json.loads(out.getvalue())

    def metrics(self, text, *extra):
        return self.run_json('--trace', self.write(f'{len(os.listdir(self.dir))}.txt', text), *extra)

    def test_a_steady_eased_pan_is_smooth(self):
        m = self.metrics(trace(self.xs))
        self.assertAlmostEqual(m['seconds'], 2.15, delta=0.1)
        self.assertLess(m['error_p99'], 1)
        self.assertLess(m['jitter'], 5)
        self.assertEqual(m['held'], 0)
        self.assertEqual(m['jank'], 0)

    def test_held_refreshes_rank_worse(self):
        good = self.metrics(trace(self.xs))
        # Every 10th picture late: shown a refresh later, the refresh before holds the last one.
        late = self.metrics(trace(self.xs, late=set(range(5, len(self.xs), 10))))
        dropped = self.run_json('--trace', self.write('d.txt', trace(self.xs)), '--drop-every', '10')
        for bad in (late, dropped):
            self.assertGreater(bad['held'], 5)
            self.assertGreater(bad['jitter'], good['jitter'] + 20)
            self.assertGreater(bad['jank'], 10)
            self.assertGreater(bad['error_p99'], good['error_p99'] + 2)

    def test_a_snap_shows_as_error_and_a_major_jank(self):
        # A game frame landing 1 world unit (20 px) off for a refresh.
        m = self.metrics(trace(self.xs, offsets={60: 1.0}))
        self.assertGreater(m['error_max'], 10)
        self.assertGreater(m['major'], 0)

    def test_a_snap_back_counts_once_as_a_back_step(self):
        # The view back by a refresh's motion (10 px) and held there, as a pan button's grip read
        # before a picture drawn past it: one back step; an even pan and held refreshes none.
        xs = self.xs[:60] + [self.xs[58]] * 3 + [x - (self.xs[60] - self.xs[58]) for x in self.xs[60:]]
        m = self.metrics(trace(xs))
        self.assertEqual(m['back_steps'], 1)
        self.assertAlmostEqual(m['back_max'], 10, delta=1)
        self.assertEqual(self.metrics(trace(self.xs))['back_steps'], 0)
        self.assertEqual(self.metrics(trace(self.xs, late=set(range(5, len(self.xs), 10))))['back_steps'], 0)

    def test_the_game_frames_at_15_fps_rank_worse_than_the_display_thread(self):
        good = self.metrics(trace(self.xs))
        off = self.run_json('--log', self.write('Player.log', game_log(self.xs, 4)))
        self.assertGreater(off['held'], 60)
        self.assertGreater(off['jitter'], 100)
        self.assertGreater(off['error_p99'], 5)
        self.assertGreater(off['jank'], 80)
        # 30 fps sits between.
        thirty = self.run_json('--log', self.write('Player30.log', game_log(self.xs, 2)))
        self.assertLess(thirty['jitter'], off['jitter'])
        self.assertGreater(thirty['jitter'], good['jitter'])

    def test_latency_from_a_key_press_to_motion_its_way(self):
        pans = self.write('pans.log', f'{START + 0.2 - 0.03:.4f} key d down\n{START + 0.2 - 0.03:.4f} key a down\n')
        m = self.metrics(trace(self.xs), '--pans', pans)
        # D: the pan starts 0.2 s in and moves 0.5 px by its second refresh; A never moves that way.
        self.assertGreater(m['latency_p50'], 30)
        self.assertLess(m['latency_p50'], 80)

    def test_a_far_frame_is_left_out_only_on_the_games_flight(self):
        # A 40-unit (800 px) jump glided out over 6 refreshes mid-pan, after a frame that far off.
        xs = list(self.xs)
        for n in range(60, len(xs)):
            xs[n] += 40 * max(0.0, 1 - (n - 60) / 6) if n < 66 else 0

        def far(flag):
            t = trace(xs)
            h = f'H {START + 60 * PERIOD - 0.1 * PERIOD:.6f} 800 1 1' + (f' {flag}' if flag is not None else '')
            return t + h + '\n'

        flight, ours, legacy = (self.metrics(far(f)) for f in (1, 0, None))
        self.assertGreater(flight['flights'], 0)
        self.assertEqual(flight['own_far'], 0)
        self.assertEqual(legacy['flights'], flight['flights'])
        self.assertEqual(ours['flights'], 0)
        self.assertEqual(ours['own_far'], 1)
        self.assertGreater(ours['error_max'], 100)
        self.assertLess(flight['error_max'], 5)
        # A target the game set just before (a pan key held cancelled its flight in that frame).
        log = self.write('Player.log', f'[engine] camera trace: T {START + 60 * PERIOD - 0.2:.6f} 1 2 8\n')
        targeted = self.metrics(far(0), '--log', log)
        self.assertEqual(targeted['own_far'], 0)
        self.assertEqual(targeted['flights'], flight['flights'])

    def test_cases_and_worst_jank_in_the_text_report(self):
        pans = self.write('pans.log', f'{START:.4f} case steady\n{START + 2.5:.4f} case end\n')
        path = self.write('t.txt', trace(self.xs, offsets={60: 1.0}, handovers=(60,)))
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            cs.main(['--trace', path, '--pans', pans])
        text = out.getvalue()
        self.assertIn('camera smoothness (the display thread, 60 Hz)', text)
        self.assertRegex(text, r'steady +\d')
        self.assertIn('(handover)', text)

    def test_a_stop_at_the_worlds_edge_is_no_jank(self):
        # A steady 600 px/s pan that ConstrainToWorld stops dead at x = 40 (its right limit:
        # left + width - 0.34 * size * aspect), as ONI does from one frame to the next.
        xs, x = [], 0.0
        for n in range(150):
            xs.append(x)
            x = min(x + (30 * PERIOD if n >= 12 else 0), 40.0)
        edge = 40.0 + 0.34 * SIZE * 16 / 9
        stop = trace(xs) + f'I {START + 11 * PERIOD:.6f}\n'  # the key that starts it
        unmarked = self.metrics(stop)
        self.assertGreater(unmarked['jank'], 0)
        # With the trace's L line the stop at the edge is the motion's end, not a hitch.
        limits = stop + f'L {START - 1:.6f} {edge - 400:.5f} -500 400 1000 {16 / 9:.6f}\n'
        marked = self.metrics(limits)
        self.assertEqual(marked['jank'], 0)
        self.assertLess(marked['error_p99'], 1)
        # The same stop short of the edge (the limit elsewhere) is still a hitch.
        elsewhere = stop + f'L {START - 1:.6f} {edge - 300:.5f} -500 400 1000 {16 / 9:.6f}\n'
        self.assertGreater(self.metrics(elsewhere)['jank'], 0)

    def test_stall_and_path_jank_apart(self):
        late = self.metrics(trace(self.xs, late=set(range(5, len(self.xs), 10))))
        self.assertGreater(late['jank_stall'], 10)
        self.assertEqual(late['jank_path'], 0)
        snap = self.metrics(trace(self.xs, offsets={60: 1.0, 90: 1.0}))
        self.assertGreater(snap['jank_path'], 0)
        self.assertGreater(snap['major_path'], 0)
        self.assertEqual(snap['jank_stall'], 0)

    def test_path_jank_by_the_input_it_came_after(self):
        # A snap 0.33 s after a key's up counts as the up's, one 0.83 s after it as none's.
        up = START + 40 * PERIOD
        pans = self.write('pans.log', f'{up:.4f} key d up\n')
        m = self.metrics(trace(self.xs, offsets={60: 1.0, 90: 1.0}), '--pans', pans)
        after = m['major_path_after']
        self.assertGreater(after['key up'], 0)
        self.assertGreater(after['none'], 0)
        self.assertEqual(after['key down'], 0)
        self.assertEqual(after['button up'], 0)

    def test_the_display_s_refreshes_from_its_statistics(self):
        # The display refreshes at 59.94 Hz; the display thread paces at a whole 59 Hz and draws each
        # picture for its own refresh on that grid. Every picture reaches the screen on the next
        # refresh after its present, so about once a second a refresh gets none.
        real, paced = 1 / 59.94, 1 / 59
        x, lines, refresh = 0.0, ['# moono camera trace 1'], 0
        start = START
        for n in range(int(2.5 / paced)):
            shown = start + n * paced
            refresh = max(refresh + 1, math.ceil((shown - start) / real))
            x += 30 * paced * max(0.0, min(1.0, (n - 10) / 9, (130 - n) / 9))
            lines.append(f'P {shown:.6f} {shown + paced:.6f} 1 {x:.5f} 0 {SIZE} {HEIGHT} {paced:.7f}')
            lines.append(f'Q {n + 1}')
            lines.append(f'R {n + 1} {refresh} {refresh} {start + refresh * real:.6f}')
        text = '\n'.join(lines) + '\n'
        m = self.metrics(text)
        self.assertAlmostEqual(1 / m['period'], 59.94, delta=0.01)
        # A composed window's count skips refreshes DWM composed nothing in; the times still give
        # the period and the pictures' refreshes.
        skipped = re.sub(r'^R (\d+) (\d+) (\d+) ', lambda g: f'R {g[1]} {int(g[2]) - int(g[2]) // 7} {int(g[3]) - int(g[3]) // 7} ', text, flags=re.M)
        s = self.metrics(skipped)
        self.assertAlmostEqual(1 / s['period'], 59.94, delta=0.01)
        self.assertAlmostEqual(s['held'], m['held'], delta=0.5)
        self.assertAlmostEqual(1 / m['paced_period'], 59, delta=0.01)
        self.assertGreater(m['jank_stall'], 1)
        self.assertGreater(m['held'], 1)
        # By the paced period alone the same pictures look perfect.
        paced_only = self.metrics(re.sub(r'^[QR] .*\n', '', text, flags=re.M))
        self.assertEqual(paced_only['jank'], 0)
        self.assertEqual(paced_only['held'], 0)

    def test_a_picture_lost_in_its_refresh_is_a_stall(self):
        # The display's statistics put picture 61 on the refresh after picture 59's: picture 60
        # (no statistics of its own) never showed, and the view skipped a step there, then held
        # at the next refresh. A pacing hitch, not the path.
        lines = ['# moono camera trace 1']
        for n in range(len(self.xs)):
            at = START + n * PERIOD
            refresh = n + 1 if n < 61 else n
            lines.append(f'P {at - 0.5 * PERIOD:.6f} {at:.6f} 1 {self.xs[n]:.5f} 0 {SIZE} {HEIGHT} {PERIOD:.7f}')
            lines.append(f'Q {n + 1}')
            if n != 60:
                lines.append(f'R {n + 1} {refresh} {refresh} {START + refresh * PERIOD:.6f}')
        m = self.metrics('\n'.join(lines) + '\n')
        self.assertGreater(m['jank_stall'], 0)
        self.assertEqual(m['jank_path'], 0)

    def test_a_picture_a_later_one_replaced_is_a_stall(self):
        # Each picture is drawn just after a refresh and shows at the next; each draw then reads the
        # statistics, which name the picture before it (on the screen since that refresh). Picture
        # 61 missed its refresh and picture 62 replaced it: the statistics never name 61, and the
        # read during the refresh 61 would have had still found 60. The counts alone (60 and 62 two
        # refreshes apart) would put 61 on that refresh; it held 60 there.
        def lines(lost):
            out = ['# moono camera trace 1']
            for n in range(len(self.xs)):
                at = START + n * PERIOD + 0.001
                out.append(f'P {at:.6f} {at + PERIOD:.6f} 1 {self.xs[n]:.5f} 0 {SIZE} {HEIGHT} {PERIOD:.7f}')
                out.append(f'Q {n + 1}')
                if n and n - 1 != lost:
                    out.append(f'R {n} {n} {n} {START + n * PERIOD:.6f}')
            return '\n'.join(out) + '\n'

        shown = self.metrics(lines(None))
        self.assertEqual(shown['never_shown'], 0)
        self.assertEqual(shown['screen_lag'], {'1': 1.0})
        self.assertEqual(shown['jank_stall'], 0)
        replaced = self.metrics(lines(61))
        self.assertEqual(replaced['never_shown'], 1)
        self.assertGreater(replaced['held'], 0)
        self.assertGreater(replaced['jank_stall'], 0)
        self.assertEqual(replaced['jank_path'], 0)

    def test_the_share_of_pictures_dwm_composed(self):
        # Player.log's native display lines say how DXGI presented the pictures: composed by DWM,
        # whose refresh times and missed refreshes differ from an overlay plane's.
        lines = ['# moono camera trace 1']
        for n in range(len(self.xs)):
            at = START + n * PERIOD
            lines.append(f'P {at - 0.5 * PERIOD:.6f} {at:.6f} 1 {self.xs[n]:.5f} 0 {SIZE} {HEIGHT} {PERIOD:.7f}')
        trace = self.write('composed.txt', '\n'.join(lines) + '\n')
        log = self.write(
            'Player.log',
            '[engine] smooth camera: native display, last 5.0 s: presented composed 30, on an overlay plane 0, neither 0, composition failed 0\n'
            '[engine] smooth camera: native display, last 5.0 s: presented composed 10, on an overlay plane 60, neither 0, composition failed 0\n',
        )
        self.assertAlmostEqual(self.run_json('--trace', trace, '--log', log)['composed'], 0.4)
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            cs.main(['--trace', trace, '--log', log])
        self.assertIn('40 % composed by DWM', out.getvalue())

    def test_the_launchers_statistics_place_the_game_frames(self):
        # The smooth camera off in the sandbox: the game runs at the display's 59.94 Hz, each frame
        # logged as the game's thread ends it, its present 3 ms later; the mode says 59 Hz. Every 30th frame reaches the screen a
        # refresh late, with the frame after it: a refresh repeats the picture before and the late
        # one never shows. By the mode's rate each frame takes the next refresh and nothing shows;
        # the launcher's O and R lines put each frame on the refresh it showed at.
        real = 1 / 59.94
        x, log, trace = 0.0, ['[engine] camera trace: refresh 59'], ['# moono camera trace 1']
        for n in range(int(2.5 / real)):
            x += 30 * real * max(0.0, min(1.0, (n - 10) / 9, (130 - n) / 9))
            presented = START + n * real + 0.2 * real
            refresh = n + 3 if n % 30 in (0, 1) and n else n + 2
            trace.append(f'O {n + 1} {presented:.6f} 2')
            trace.append(f'R {n + 1} {refresh} {refresh} {START + refresh * real:.6f}')
            log.append(f'[engine] camera trace: G {presented - 0.003:.6f} {x:.5f} 0 {SIZE} {HEIGHT}')
        log = self.write('Player.log', '\n'.join(log) + '\n')
        by_mode = self.run_json('--log', log)
        self.assertAlmostEqual(1 / by_mode['period'], 59, delta=0.01)
        self.assertEqual(by_mode['held'], 0)
        placed = self.run_json('--trace', self.write('o.txt', '\n'.join(trace) + '\n'), '--log', log)
        self.assertAlmostEqual(1 / placed['period'], 59.94, delta=0.01)
        self.assertGreater(placed['held'], 1)
        self.assertGreater(placed['jank_stall'], 1)
        self.assertEqual(placed['composed'], 0)

    def test_steady_pans_show_a_near_display_rate_judder(self):
        # A key held 2 s: at 60 fps each refresh steps the same; at 50 fps every sixth refresh
        # repeats the picture before it.
        pans = self.write('pans.log', f'{START + 0.2:.4f} key d down\n{START + 2.2:.4f} key d up\n')
        even = self.metrics(trace(self.xs), '--pans', pans)
        self.assertLess(even['steady_uneven'], 1)
        self.assertLess(even['steady_spread'], 5)
        fifty = [self.xs[n - n % 6 + (5 if n % 6 == 5 else 0)] if n % 6 != 5 else self.xs[n - 1] for n in range(len(self.xs))]
        judder = self.metrics(trace(fifty), '--pans', pans)
        self.assertGreater(judder['steady_uneven'], 10)
        self.assertGreater(judder['steady_spread'], 20)

    def test_no_trace(self):
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(cs.main(['--trace', os.path.join(self.dir, 'none')]), 1)


if __name__ == '__main__':
    unittest.main()
