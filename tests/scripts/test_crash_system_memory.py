"""The crash record's system memory line (crash_common.c, crash_put_system_memory): built with
the machine's C compiler into a small driver that prints the line for given figures."""

import os
import shutil
import subprocess
import tempfile
import unittest

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
NATIVE = os.path.join(ROOT, "src", "OniMoono.NativeHost")
UNKNOWN = "U"

DRIVER = r"""
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "crash_common.h"
static uint64_t arg(const char *s) { return strcmp(s, "U") ? strtoull(s, NULL, 10) : CRASH_UNKNOWN; }
int main(int argc, char **argv)
{
    static char text[512];
    crash_out o = { text, 0, sizeof text };
    crash_system_memory m = { arg(argv[1]), arg(argv[2]), arg(argv[3]), arg(argv[4]), arg(argv[5]) };
    crash_put_system_memory(&o, &m, "|");
    fputs(text, stdout);
    return 0;
}
"""


@unittest.skipUnless(shutil.which("cc"), "no C compiler")
class CrashSystemMemoryLine(unittest.TestCase):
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

    def line(self, *figures):
        return subprocess.run([self.exe, *map(str, figures)], check=True, capture_output=True, text=True).stdout

    def test_every_part(self):
        self.assertEqual(
            self.line(85_700_000_000, 85_740_000_000, 1_249_000_000, 351_000_000, 210_000),
            "[engine] native crash: system commit 85.7 of 85.7 GB, kernel pool 1.2 GB paged / 0.4 GB nonpaged, 210,000 handles at the end|",
        )

    def test_rounding_and_grouping(self):
        self.assertEqual(
            self.line(49_999_999, 1_000_050_000_000, 0, 950_000_000, 1_234_567),
            "[engine] native crash: system commit 0.0 of 1000.1 GB, kernel pool 0.0 GB paged / 1.0 GB nonpaged, 1,234,567 handles at the end|",
        )
        self.assertIn(", 999 handles", self.line(1, 2, UNKNOWN, UNKNOWN, 999))

    def test_linux_has_the_commit_only(self):
        self.assertEqual(
            self.line(12_340_000_000, 40_100_000_000, UNKNOWN, UNKNOWN, UNKNOWN), "[engine] native crash: system commit 12.3 of 40.1 GB at the end|"
        )

    def test_nothing_without_the_commit(self):
        self.assertEqual(self.line(UNKNOWN, 40_100_000_000, 1, 1, 1), "")
        self.assertEqual(self.line(1, UNKNOWN, 1, 1, 1), "")
        self.assertEqual(self.line(1, 0, 1, 1, 1), "")


if __name__ == "__main__":
    unittest.main()
