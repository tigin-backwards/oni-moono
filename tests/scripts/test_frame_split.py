"""scripts/frame-split.py: a frame's parts from the frame stats lines of each renderer's device."""

import os, tempfile, unittest

import helpers

fs = helpers.script('frame-split.py')

MAIN = '[engine] frame stats (ms/frame over 60): early+fixed 1.00, update {u:.2f}, late 2.00, post-late 1.00, particles 0.00, render 3.00, gui 0.10, end of frame 0.20, present 4.00, gpu 2.50\n'
METAL = (
    '[engine] frame counts (per frame over 60): metal thread busy 3.20: draws 1.20 (pipelines made 0.10, GL.Begin 0.05), texture uploads 0.30, '
    'mesh uploads 0.40, targets 0.20, present 0.50, read-backs 0.00, program compiles 0.00; waits: drawable 1.10, frames in flight 2.20; '
    'buffers made 33.5 (120 KB); metal: draws 900, render passes 20\n'
)
VULKAN = (
    '[engine] frame counts (per frame over 60): vulkan thread busy 2.00: draws 1.00, texture uploads 0.20, mesh uploads 0.30, targets 0.10, '
    'present 0.40; draws 900, pipeline binds 80\n'
)
WAITS = (
    '[engine] main thread waits (ms/frame over 600): device frame 1.20, queued frames 0.00 (on for 0%), device calls 0.10 (2 a frame), '
    'texel copies 0.00; device thread waiting for the presenter 0.00; GC paused 0.50 (gen0 1, gen1 0, gen2 0 in the window; longest pause '
    '30.0 ms, most in a frame 30.0 ms), allocated 10.0 MiB/s; JIT 0.01 on all threads (3 methods); lock contentions 0 a frame\n'
)


class FrameSplitTests(unittest.TestCase):
    def log(self, device, updates):
        path = os.path.join(self.dir, f'{len(os.listdir(self.dir))}.log')
        with open(path, 'w') as f:
            for u in updates:
                f.write(MAIN.format(u=u))
                f.write(device)
            f.write(WAITS)
            f.write(WAITS.replace('GC paused 0.50', 'GC paused 0.70'))
        return path

    def setUp(self):
        self.dir = tempfile.mkdtemp()

    def test_metal_parts_and_waits(self):
        m = fs.medians(fs.parse(self.log(METAL, [9.0, 5.0, 6.0, 7.0])), skip=1)
        self.assertEqual(m['main']['update'], 6.0)  # the first window left out
        self.assertEqual(m['main']['end of frame'], 0.2)
        d = m['device']
        self.assertEqual((d['busy'], d['draws'], d['pipelines made'], d['GL.Begin']), (3.2, 1.2, 0.1, 0.05))
        self.assertEqual((d['drawable'], d['frames in flight'], d['buffers made']), (1.1, 2.2, 33.5))
        self.assertNotIn('render passes', d)
        self.assertEqual(m['waits']['GC paused'], 0.7)  # the first 600-frame line left out
        self.assertEqual(m['waits']['device thread waiting for the presenter'], 0.0)

    def test_columns_side_by_side(self):
        metal = fs.medians(fs.parse(self.log(METAL, [5.0])), skip=0)
        vulkan = fs.medians(fs.parse(self.log(VULKAN, [5.0])), skip=0)
        self.assertEqual(vulkan['device']['present'], 0.4)
        text = fs.table([metal, vulkan], ['metal', 'vulkan'])
        self.assertIn('| **frame (sum of phases)** | **16.30** | **16.30** |', text)
        self.assertIn('| device: drawable | 1.10 |  |', text)
        self.assertIn('| main: update | 5.00 (31%) | 5.00 (31%) |', text)

    def test_async_camera_motion(self):
        path = os.path.join(self.dir, 'camera.log')
        with open(path, 'w') as f:
            f.write(MAIN.format(u=5.0))
            f.write(
                '[engine] smooth camera: motion, last 5.0 s: moving 2.00 s, refreshes 120, missed 6, coverage 95.0 %, interval mean 17.5 ms, '
                'p99 33.3 ms, longest 50.0 ms, snaps 10, snap mean 1.0 px, snap max 4.0 px\n'
            )
            f.write(
                '[engine] smooth camera: motion burst: moving 0.50 s, refreshes 30, missed 3, coverage 90.0 %, interval mean 18.3 ms, '
                'p99 33.3 ms, longest 66.7 ms, snaps 2, snap mean 0.5 px, snap max 1.0 px\n'
            )
            f.write(
                '[engine] smooth camera: motion, last 5.0 s: moving 1.00 s, refreshes 60, missed 0, coverage 100.0 %, interval mean 16.7 ms, '
                'p99 16.8 ms, longest 17.0 ms, snaps 10, snap mean 3.0 px, snap max 9.0 px\n'
            )
        parsed = fs.parse(path)
        self.assertNotIn('camera windows', fs.medians(parsed, skip=0))
        c = fs.camera(parsed)
        self.assertEqual((c['moving s'], c['refreshes'], c['missed'], c['bursts']), (3.0, 180, 6, 1))
        self.assertAlmostEqual(c['coverage %'], 100 * 174 / 180)
        self.assertAlmostEqual(c['interval mean ms'], (17.5 * 2 + 16.7) / 3)
        self.assertEqual((c['p99 ms (worst window)'], c['longest ms'], c['snap max px']), (33.3, 66.7, 9.0))
        self.assertAlmostEqual(c['snap mean px'], 2.0)
        self.assertAlmostEqual(c['worst burst coverage %'], 90.0)
        text = fs.camera_table([c, None], ['on', 'off'])
        self.assertIn('| refreshes | 180 |  |', text)
        self.assertIsNone(fs.camera(fs.parse(self.log(VULKAN, [5.0]))))


if __name__ == '__main__':
    unittest.main()
