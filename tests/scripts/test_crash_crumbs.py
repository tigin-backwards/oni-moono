"""The breadcrumbs' record and its lines (crash_common.c, crash_crumbs; Breadcrumbs.cs writes
the record): built with the machine's C compiler into a small driver that reads a record, laid
out here as the game lays it out, and prints the watcher's lines."""

import os
import shutil
import struct
import subprocess
import tempfile
import unittest

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
NATIVE = os.path.join(ROOT, "src", "OniMoono.NativeHost")
NAMES_MOST = 8192
POOL = 256 * 1024
HEADER = 32

DRIVER = r"""
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <stddef.h>
#include "crash_common.h"
static crash_crumbs c;
int main(int argc, char **argv)
{
    if (argc > 1 && !strcmp(argv[1], "layout"))
    {
        printf("%zu %zu %zu %zu %zu\n", sizeof c, offsetof(crash_crumbs, name_at), offsetof(crash_crumbs, pool), offsetof(crash_crumbs, device_thread), offsetof(crash_crumbs, load));
        return 0;
    }
    if (fread(&c, 1, sizeof c, stdin) != sizeof c) return 2;
    static char text[2048];
    crash_out o = { text, 0, sizeof text };
    crash_crumb_sample s = { 0 };
    /* argv: "take FRAME MS", "main MS", "crashed", "untimed", "device", "load N" and "waits HUNG NOW" steps */
    for (int i = 1; i < argc; i++)
    {
        if (!strcmp(argv[i], "take")) { crash_crumb_take(&s, &c, atoi(argv[i + 1]), strtoull(argv[i + 2], NULL, 10)); i += 2; }
        else if (!strcmp(argv[i], "set-main")) { c.main = atoi(argv[++i]); }
        else if (!strcmp(argv[i], "seq")) { c.main_seq++; }
        else if (!strcmp(argv[i], "crashed")) { crash_put_main_crumb(&o, &c, &s, CRASH_CRUMB_CRASHED); crash_put(&o, "|"); }
        else if (!strcmp(argv[i], "untimed")) { crash_put_main_crumb(&o, &c, &s, CRASH_CRUMB_UNTIMED); crash_put(&o, "|"); }
        else if (!strcmp(argv[i], "main")) { crash_put_main_crumb(&o, &c, &s, strtoull(argv[++i], NULL, 10)); crash_put(&o, "|"); }
        else if (!strcmp(argv[i], "device")) { crash_put_device_crumb(&o, &c); crash_put(&o, "|"); }
        else if (!strcmp(argv[i], "load")) { c.load = atoi(argv[++i]); }
        /* "waits HUNG NOW": crash_load_waits' answer */
        else if (!strcmp(argv[i], "waits")) { crash_put_dec(&o, (uint64_t)crash_load_waits(&c, &s, strtoull(argv[i + 1], NULL, 10), strtoull(argv[i + 2], NULL, 10))); crash_put(&o, "|"); i += 2; }
    }
    fputs(text, stdout);
    return 0;
}
"""


def record(names, main=0, seq=0, phase=0, device=0, device_seq=0, device_thread=0, published=None, offsets=None, load=0):
    """A record as Breadcrumbs.cs writes it: NAMES (ids 1..) in the pool, their offsets."""
    at, pool, offs = [0] * NAMES_MOST, bytearray(POOL), 0
    for i, name in enumerate(names, 1):
        b = name.encode()
        at[i] = offs
        pool[offs : offs + len(b)] = b
        offs += len(b) + 1
    for i, o in (offsets or {}).items():
        at[i] = o
    head = struct.pack("<iiiiiiIi", main, seq, phase, device, device_seq, len(names) if published is None else published, device_thread, load)
    return head + struct.pack(f"<{NAMES_MOST}I", *at) + bytes(pool)


def callback(type_id, message_id):
    return (type_id << 6) | message_id


@unittest.skipUnless(shutil.which("cc"), "no C compiler")
class CrashCrumbs(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.TemporaryDirectory()
        driver = os.path.join(cls.tmp.name, "driver.c")
        with open(driver, "w") as f:
            f.write(DRIVER)
        cls.exe = os.path.join(cls.tmp.name, "driver")
        subprocess.run(["cc", "-std=c11", "-Wall", "-Werror", "-I", NATIVE, "-o", cls.exe, driver, os.path.join(NATIVE, "crash_common.c")], check=True)

    @classmethod
    def tearDownClass(cls):
        cls.tmp.cleanup()

    def run_driver(self, rec, *steps):
        return subprocess.run([self.exe, *map(str, steps)], input=rec, check=True, capture_output=True).stdout.decode()

    def test_layout_is_breadcrumbs_cs(self):
        size, name_at, pool, device_thread, load = map(int, subprocess.run([self.exe, "layout"], check=True, capture_output=True, text=True).stdout.split())
        self.assertEqual((name_at, pool, device_thread, load), (HEADER, HEADER + 4 * NAMES_MOST, 24, 28))
        self.assertEqual(size, HEADER + 4 * NAMES_MOST + POOL)
        with open(os.path.join(ROOT, "src", "OniMoono.UnityEngine", "Engine", "Breadcrumbs.cs")) as f:
            cs = f.read()
        for text in ("HeaderBytes = 32", "MessageBits = 6", "NamesMost = 8192", "PoolBytes = 256 * 1024", "DeviceThreadAt = 6, LoadAt = 7"):
            self.assertIn(text, cs)

    def test_callback_and_phase(self):
        rec = record(["Awake", "Update", "frame: Update", "Game"], main=callback(4, 2), phase=3)
        self.assertEqual(self.run_driver(rec, "take", 7, 1000, "main", 6250), "the main thread was in Game.Update for at least 5,250 ms (frame: Update)|")

    def test_since_moves_with_the_callback_its_sequence_and_the_frame(self):
        rec = record(["Update", "Game", "Other"], main=callback(2, 1))
        # Same callback, sequence and frame: since stays at the first look.
        self.assertIn("for at least 3,000 ms", self.run_driver(rec, "take", 1, 1000, "take", 1, 2000, "main", 4000))
        # Another frame, another entry of the same callback, another callback: since moves.
        self.assertIn("for at least 2,000 ms", self.run_driver(rec, "take", 1, 1000, "take", 2, 2000, "main", 4000))
        self.assertIn("for at least 2,000 ms", self.run_driver(rec, "take", 1, 1000, "seq", "take", 1, 2000, "main", 4000))
        self.assertIn("Other.Update for at least 1,000 ms", self.run_driver(rec, "take", 1, 1000, "set-main", callback(3, 1), "take", 1, 3000, "main", 4000))

    def test_a_crash_has_no_time(self):
        # A crashed process can be held for seconds (Windows Error Reporting): its line names the
        # callback without a time that would read as a stall.
        rec = record(["LateUpdate", "frame: LateUpdate", "Game"], main=callback(3, 1), phase=2)
        self.assertEqual(self.run_driver(rec, "take", 1, 1000, "crashed"), "the main thread was in Game.LateUpdate when the game crashed (frame: LateUpdate)|")
        self.assertEqual(self.run_driver(rec, "take", 1, 1000, "untimed"), "the main thread was in Game.LateUpdate (frame: LateUpdate)|")
        rec = record(["between frames"], phase=1)
        self.assertEqual(self.run_driver(rec, "take", 1, 0, "crashed"), "the main thread was in no script's callback when the game crashed (between frames)|")
        self.assertEqual(self.run_driver(record([]), "take", 1, 0, "crashed"), "|")

    def test_no_callback_and_nothing(self):
        rec = record(["between frames"], phase=1)
        self.assertEqual(self.run_driver(rec, "take", 1, 0, "main", 10), "the main thread was in no script's callback for at least 10 ms (between frames)|")
        self.assertEqual(self.run_driver(record([]), "take", 1, 0, "main", 10, "device"), "||")
        # Never looked at: nothing.
        self.assertEqual(self.run_driver(rec, "main", 10), "|")

    def test_device(self):
        rec = record(["Metal: commit"], device=1, device_seq=41, device_thread=7788)
        self.assertEqual(self.run_driver(rec, "device"), "the device thread's last operation started: Metal: commit (thread 7788, operation 41)|")

    def test_untrusted_record(self):
        # Ids past the names published, offsets past the pool, a name without its end, and text
        # that would start a line of its own: never read out of bounds, never a line break.
        rec = record(["Update", "Bad\nType"], main=callback(2, 1), phase=99)
        self.assertEqual(self.run_driver(rec, "take", 1, 0, "main", 1), "the main thread was in Bad Type.Update for at least 1 ms (#99)|")
        rec = record(["Update", "Game"], main=callback(2, 1), published=1)
        self.assertIn("#2.Update", self.run_driver(rec, "take", 1, 0, "main", 1))
        rec = record(["Update", "Game"], main=callback(2, 1), offsets={2: POOL + 5})
        self.assertIn("#2.Update", self.run_driver(rec, "take", 1, 0, "main", 1))
        rec = record(["Update"], main=callback(1, 1), published=1_000_000)
        rec = rec[: HEADER + 4 * NAMES_MOST] + b"x" * POOL
        out = self.run_driver(rec, "take", 1, 0, "main", 1)
        self.assertLess(len(out), 600)
        self.assertEqual(self.run_driver(record(["x"], device=-5), "device"), "|")

    def test_a_load_holds_the_dump_while_it_moves(self):
        rec = record(["Update"], load=1)
        # No load: the dump never waits.
        self.assertEqual(self.run_driver(record([]), "take", 1, 0, "waits", 5000, 5000), "0|")
        # A load that moved 4 s ago waits; one still for 15 s does not; past 60 s hung nothing waits.
        self.assertEqual(self.run_driver(rec, "take", 1, 0, "load", 7, "take", 1, 1000, "waits", 5000, 5000), "1|")
        self.assertEqual(self.run_driver(rec, "take", 1, 0, "waits", 15000, 15000), "0|")
        self.assertEqual(self.run_driver(rec, "take", 1, 0, "waits", 14000, 14999), "1|")
        self.assertEqual(self.run_driver(rec, "take", 1, 0, "load", 9, "take", 1, 59000, "waits", 60000, 60000), "0|")
        # The load's progress, a callback entered and a frame each count as moving.
        self.assertEqual(self.run_driver(rec, "take", 1, 0, "seq", "take", 1, 10000, "waits", 20000, 20000), "1|")
        self.assertEqual(self.run_driver(rec, "take", 1, 0, "take", 2, 10000, "waits", 20000, 20000), "1|")
        self.assertEqual(self.run_driver(rec, "take", 1, 0, "take", 1, 10000, "waits", 20000, 20000), "0|")
        # The load's progress leaves the callback's own time alone.
        rec = record(["Update", "Game"], main=callback(2, 1), load=1)
        self.assertIn("for at least 3,000 ms", self.run_driver(rec, "take", 1, 1000, "load", 5, "take", 1, 2000, "main", 4000))
        # The load over (0): the normal rule.
        self.assertEqual(self.run_driver(rec, "take", 1, 0, "load", 0, "waits", 6000, 1000), "0|")


if __name__ == "__main__":
    unittest.main()
