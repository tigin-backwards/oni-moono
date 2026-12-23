#!/usr/bin/env python3
"""check-workshop-install.py: Moono's Workshop install from start to finish, against a made-up
Steam (docs/DEVELOPMENT.md, "Testing").

    scripts/check-workshop-install.py [--from TAG|ZIP] [--menu] [--keep DIR] [CASE...]

The built host (ONI_CONFIG, default debug) is laid out as the Workshop item by
scripts/workshop-item.py, as a release's is, in a Steam library in a temporary folder, with the
item's files replaced as Steam's update does. The real programs run: the item's OniMoono.sh, the
entry point it installs, and the player up to the launcher (which quits by itself). Nothing of
the user's Steam, game data or installed Moono is read or written.

Cases (all by default):
  first     a first start from the item, then one from the entry point
  update    a new version in the item: installed, started, the old one deleted, the player's
            settings and mods untouched
  carry     an install with several versions and the older shell-script entry point
  pin       a pinned version stays, and unpinning returns to the newest
  broken    a new version that can't start leaves the old one; the item's own start repairs it
  damaged   an item with a damaged or missing file: the installed version plays on
  release   only with --from: a real release's install (its tag, downloaded with gh, or its
            linux-x64 zip) updates itself to this build
  menu      only with --menu: without the launcher, the old version goes at the main menu

Linux, with Xvfb; queues itself as a linux-player job. The game is ONI_GAME_DIR (scripts/env.sh).
"""

import argparse
import concurrent.futures
import hashlib
import json
import os
import random
import shutil
import subprocess
import sys
import tempfile
import time
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ITEM_ID = "3837112063"
V1, V2, V3, V4 = (f"2090.01.0{n}.01" for n in range(1, 5))
OLDER = "2089.12.31.01"
BUILD = "766861"
CASES = ("first", "update", "carry", "pin", "broken", "damaged", "release", "menu")


def queue(argv):
    """Runs again through runq (docs/RUNQ.md) unless already in a job."""
    if os.environ.get("RUNQ_JOB") or os.environ.get("RUNQ", "").lower() in ("off", "0", "no", "false"):
        return
    runq = os.path.join(ROOT, "scripts", "runq")
    if subprocess.run([sys.executable, runq, "ping", "--caller"], capture_output=True).returncode:
        return
    command = [sys.executable, os.path.abspath(__file__), *argv]
    os.execv(sys.executable, [sys.executable, runq, "run", "--kind", "linux-player", "--label", "check-workshop-install", "--", *command])


def write(path, text, mode=None):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)
    if mode:
        os.chmod(path, mode)


def read(path):
    try:
        with open(path, encoding="utf-8", errors="replace") as f:
            return f.read()
    except FileNotFoundError:
        return ""


class Items:
    """The item as each version, laid out once by scripts/workshop-item.py."""

    def __init__(self, tmp, host, loader):
        self.tmp, self.host, self.loader = tmp, host, loader
        self.steam = os.path.join(ROOT, "out", "steamstub", "libsteam_api.so")  # the menu case's Steam library

    def make(self, version, broken=False):
        assets = os.path.join(self.tmp, "assets", version)
        os.makedirs(assets)
        name = f"oni-moono-{version}-linux-x64"
        sums = []
        with zipfile.ZipFile(os.path.join(assets, name + ".zip"), "w", zipfile.ZIP_STORED) as z:
            for folder, _, files in os.walk(self.host):
                for file in files:
                    source = os.path.join(folder, file)
                    path = "player/" + os.path.relpath(source, self.host)
                    if file.endswith(".pdb"):
                        continue
                    with open(source, "rb") as f:
                        data = f.read()
                    if broken and file == "OniMoono.dll":
                        data = b"not a program"
                    info = zipfile.ZipInfo("oni-moono/" + path)
                    info.create_system = 3
                    info.external_attr = (0o100755 if os.access(source, os.X_OK) else 0o100644) << 16
                    z.writestr(info, data)
                    sums.append(f"{hashlib.sha256(data).hexdigest()}  {path}\n")
        write(os.path.join(assets, name + ".SHA256SUMS"), "".join(sorted(sums, key=lambda s: s[66:])))
        out = os.path.join(self.tmp, "items", version)
        os.makedirs(os.path.dirname(out), exist_ok=True)
        layout = [sys.executable, "-I", os.path.join(ROOT, "scripts", "workshop-item.py"), "--assets", assets, "--tag", "v" + version]
        subprocess.run([*layout, "--loader", self.loader, "--platforms", "linux-x64", out], check=True, stdout=subprocess.DEVNULL)
        shutil.rmtree(assets)

    def dir(self, version):
        return os.path.join(self.tmp, "items", version)


class Case:
    """One player's machine: a Steam library with the game and the item, and a home."""

    def __init__(self, name, items, game, display):
        self.name, self.items, self.display = name, items, display
        self.base = os.path.join(items.tmp, "case-" + name)
        steamapps = os.path.join(self.base, "Steam", "steamapps")
        self.item = os.path.join(steamapps, "workshop", "content", "457140", ITEM_ID)
        self.workshop_state = os.path.join(steamapps, "workshop", "appworkshop_457140.acf")
        write(os.path.join(steamapps, "libraryfolders.vdf"), f'"libraryfolders"\n{{\n  "0" {{ "path" "{self.base}/Steam" }}\n}}\n')
        manifest = '"AppState"\n{\n  "appid" "457140"\n  "StateFlags" "4"\n  "buildid" "1"\n  "installdir" "OxygenNotIncluded"\n}\n'
        write(os.path.join(steamapps, "appmanifest_457140.acf"), manifest)
        os.makedirs(os.path.join(steamapps, "common"))
        os.symlink(game, os.path.join(steamapps, "common", "OxygenNotIncluded"))
        self.exe = os.path.join(steamapps, "common", "OxygenNotIncluded", "OxygenNotIncluded")
        self.config = os.path.join(self.base, "config", "unity3d", "Klei", "Oxygen Not Included")
        self.root = os.path.join(self.base, "data", "oni-moono", "versioned")
        self.entry = os.path.join(self.root, "OniMoono")
        self.lines, self.failed, self.starts, self.output, self.log = [], False, 0, "", ""
        os.makedirs(self.config)

    def check(self, what, ok, seen=""):
        self.lines.append(f"{'ok  ' if ok else 'FAIL'} {self.name}: {what}{'' if ok or seen == '' else f' (saw {seen})'}")
        self.failed |= not ok

    def steam_has(self, version):
        """Steam's update of the item: its files replaced, its record saying it is done."""
        shutil.rmtree(self.item, ignore_errors=True)
        shutil.copytree(self.items.dir(version), self.item)
        number = version.replace(".", "")
        installed = f'"WorkshopItemsInstalled" {{ "{ITEM_ID}" {{ "manifest" "{number}" }} }}'
        details = f'"WorkshopItemDetails" {{ "{ITEM_ID}" {{ "manifest" "{number}" "latest_manifest" "{number}" }} }}'
        write(self.workshop_state, f'"AppWorkshop"\n{{\n  "appid" "457140"\n  {installed}\n  {details}\n}}\n')

    def start(self, *args, program=None, menu=False):
        """A start up to the launcher, which quits (or to the main menu); its exit code."""
        self.starts += 1
        launcher_log = os.path.join(self.config, "oni-moono", "launcher.log")
        for old in (launcher_log, os.path.join(self.config, "Player.log")):
            if os.path.exists(old):
                os.remove(old)
        env = {k: v for k, v in os.environ.items() if not k.startswith(("ONI_MOONO_", "ONI_LAUNCHER_"))}
        env.update(
            DISPLAY=self.display,
            HOME=self.base,
            XDG_CONFIG_HOME=os.path.join(self.base, "config"),
            XDG_DATA_HOME=os.path.join(self.base, "data"),
            XDG_CACHE_HOME=os.path.join(self.base, "cache"),
            ONI_MOONO_STEAM_ROOTS=os.path.join(self.base, "Steam"),
            ONI_LAUNCHER_STEAM="off",
            ONI_LAUNCHER_OFFLINE="1",
            ONI_LAUNCHER_SCRIPT="wait:10;quit",
            ONI_ONIMAXXING="off",
            ONI_UPDATE_RELEASES_URL="none",
            ONI_MOONO_ALLOW_MULTIPLE="1",
            ONI_MOONO_CRASH_DIALOG="off",
            ONI_HOST_NO_DIALOG="1",
        )
        mode = (
            ["--launcher", "off", "--headless", "--log-paths", "full", "--frames", "600", "--native-override", "steam_api=" + self.items.steam]
            if menu
            else ["--launcher", "on"]
        )
        command = [*(program or [self.entry]), *args, *mode, "--", self.exe]
        with tempfile.TemporaryFile() as out:
            run = ["timeout", "-k", "5", "300" if menu else "90", os.path.join(ROOT, "scripts", "contain.sh"), *command]
            code = subprocess.run(run, env=env, cwd=self.base, stdout=out, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL).returncode
            out.seek(0)
            self.output = out.read().decode("utf-8", "replace")
        self.log = read(launcher_log) + (read(os.path.join(self.config, "Player.log")) if menu else "")
        write(os.path.join(self.base, f"start-{self.starts}.txt"), f"$ {' '.join(command)}\nexit {code}\n{self.output}\n---- log\n{self.log}")
        return code

    def item_start(self, *args, **options):
        """A start from the item's folder, as the first one is."""
        return self.start(*args, program=["sh", os.path.join(self.item, "OniMoono.sh")], **options)

    def versions(self):
        player = os.path.join(self.root, "player")
        return sorted(d for d in (os.listdir(player) if os.path.isdir(player) else []) if not d.startswith("."))

    def state(self, name):
        return read(os.path.join(self.root, "state", name)).strip()

    def plays(self, what, code, version, installed):
        """The start showed `version`'s launcher and quit, and just `installed` are left."""
        self.check(f"{what}: started and quit", code == 0, f"exit {code}")
        self.check(f"{what}: plays {version}", self.played(version))
        self.check(f"{what}: state/current", self.state("current") == version, self.state("current"))
        self.check(f"{what}: installed: {', '.join(installed)}", self.versions() == sorted(installed), self.versions())

    def played(self, version):
        """The launcher's log (a build from before the line has none: its state), or Player.log."""
        if f"playing version {version} " in self.log:
            return True
        return f"launcher: player folder {version}\n" in self.log or ("launcher: window open" in self.log and "player folder" not in self.log)

    def older(self, version):
        """An older version beside the installed one, as an earlier Moono left it."""
        player = os.path.join(self.root, "player")
        shutil.copytree(os.path.join(player, self.state("current")), os.path.join(player, version))
        for name in ("moono.json", "mod_info.yaml"):
            path = os.path.join(player, version, name)
            write(path, read(path).replace(self.state("current"), version))


def first(c):
    c.steam_has(V1)
    c.plays("from the item", c.item_start(), V1, [V1])
    c.check("the entry point is in place", os.access(c.entry, os.X_OK))
    c.check("updates come from Steam's copy", c.state("source") == c.item, c.state("source"))
    before = os.stat(os.path.join(c.root, "player", V1)).st_mtime_ns
    c.plays("from the entry point", c.start(), V1, [V1])
    c.check("nothing installed twice", os.stat(os.path.join(c.root, "player", V1)).st_mtime_ns == before)


def update(c):
    c.steam_has(V1)
    c.item_start()
    settings = os.path.join(c.config, "oni-moono", "settings.json")
    mods = os.path.join(c.config, "mods", "mods.json")
    chosen = json.loads(read(settings) or "{}")
    chosen.setdefault("tweaks", {})["fast-jobs"] = False
    write(settings, json.dumps(chosen))
    write(mods, '{"version":1,"mods":[]}')
    c.steam_has(V2)
    c.plays("the update", c.start(), V2, [V2])
    c.check("the settings are kept", json.loads(read(settings))["tweaks"].get("fast-jobs") is False, read(settings))
    c.check("the mods list is kept", json.loads(read(mods)) == {"version": 1, "mods": []}, read(mods))
    c.plays("the next start", c.start(), V2, [V2])


def carry(c):
    c.steam_has(V2)
    c.item_start()
    c.older(V1)
    c.older(OLDER)
    script = f'#!/bin/sh\nroot="$(cd "$(dirname "$0")" && pwd)"\nONI_MOONO_INSTALL_ROOT="$root" exec "$root/player/{V2}/OniMoono" "$@"\n'
    os.remove(c.entry)
    write(c.entry, script, 0o755)
    c.plays("an earlier layout", c.start(), V2, [V2])
    c.check("the entry point is renewed", read(c.entry) != script)
    c.plays("the next start", c.start(), V2, [V2])


def pin(c):
    c.steam_has(V1)
    c.item_start()
    c.steam_has(V2)
    c.plays("a pinned version", c.start("--use-version", V1), V1, [V1, V2])
    c.plays("the next start", c.start(), V1, [V1, V2])
    c.plays("unpinned", c.start("--use-version", "latest"), V2, [V2])


def broken(c):
    c.steam_has(V1)
    c.item_start()
    c.steam_has(V3)
    code = c.start()
    c.check("a version that can't start: ends with an error", code not in (0, 124), f"exit {code}")
    c.check("a version that can't start: the old one is still there", c.versions() == [V1, V3], c.versions())
    c.steam_has(V4)
    c.plays("the fix, from the item", c.item_start(), V4, [V4])
    c.plays("the next start", c.start(), V4, [V4])


def damaged(c):
    c.steam_has(V1)
    c.item_start()
    c.steam_has(V2)
    dll = os.path.join(c.item, "linux-x64", "player", "OniMoono.UnityEngine.dll")
    with open(dll, "r+b") as f:
        f.seek(4096)
        f.write(b"damage")
    c.plays("a damaged file", c.start(), V1, [V1])
    os.remove(dll)
    c.plays("a missing file", c.start(), V1, [V1])
    c.steam_has(V2)
    c.plays("repaired by Steam", c.start(), V2, [V2])


def menu(c):
    c.steam_has(V1)
    c.item_start()
    c.steam_has(V2)
    c.plays("without the launcher", c.start(menu=True), V2, [V2])


def release(c, zip_path):
    version = os.path.basename(zip_path)[len("oni-moono-") : -len("-linux-x64.zip")]
    # Its item: as laid out now, with the release's own files.
    old_item = c.items.dir("release")
    assets = os.path.dirname(zip_path)
    layout = [sys.executable, "-I", os.path.join(ROOT, "scripts", "workshop-item.py"), "--assets", assets, "--tag", "v" + version]
    subprocess.run([*layout, "--loader", c.items.loader, "--platforms", "linux-x64", old_item], check=True, stdout=subprocess.DEVNULL)
    c.steam_has("release")
    c.plays(f"{version}'s own install", c.item_start(), version, [version])
    c.steam_has(V2)
    c.plays(f"{version} updates to this build", c.start(), V2, [V2])


def release_zip(source, tmp):
    """The release's linux-x64 zip with its manifest beside it."""
    if os.path.isfile(source):
        return os.path.abspath(source)
    folder = os.path.join(tmp, "release-assets")
    fetch = ["gh", "release", "download", source, "-R", "tigin-backwards/oni-moono", "-D", folder]
    subprocess.run([*fetch, "-p", "*-linux-x64.zip", "-p", "*-linux-x64.SHA256SUMS"], check=True)
    return next(os.path.join(folder, f) for f in os.listdir(folder) if f.endswith(".zip"))


def main(argv):
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("--from", dest="source", help="a release's tag or linux-x64 zip, for the release case")
    parser.add_argument("--menu", action="store_true", help="also the start without the launcher, to the main menu")
    parser.add_argument("--keep", help="a new folder for the cases' files and logs, kept")
    parser.add_argument("cases", nargs="*", help=f"some of: {', '.join(CASES)}")
    args = parser.parse_args(argv)
    unknown = [c for c in args.cases if c not in CASES]
    if unknown:
        parser.error(f"no case {', '.join(unknown)}")
    queue(argv)

    game = os.path.realpath(os.environ.get("ONI_GAME_DIR") or os.path.expanduser(f"~/projects/oni-linux-{BUILD}"))
    host = os.path.join(ROOT, "out", "bin", "OniMoono.Host", os.environ.get("ONI_CONFIG", "debug"))
    loader = os.path.join(ROOT, "out", "bin", "MoonoLoader", "debug", "MoonoLoader.dll")
    for needed in (game, os.path.join(host, "OniMoono.dll"), loader):
        if not os.path.exists(needed):
            sys.exit(f"check-workshop-install: no {needed}")
    if os.path.isdir(os.path.expanduser("~/.dotnet")):
        os.environ.setdefault("DOTNET_ROOT", os.path.expanduser("~/.dotnet"))

    chosen = args.cases or [c for c in CASES if (c != "release" or args.source) and (c != "menu" or args.menu)]
    if "release" in chosen and not args.source:
        parser.error("the release case needs --from")
    started = time.monotonic()
    if args.keep:
        os.makedirs(args.keep)
    tmp = os.path.abspath(args.keep) if args.keep else tempfile.mkdtemp(prefix="moono-workshop-")
    display = f":{300 + random.randrange(200)}"
    xvfb = subprocess.Popen(["Xvfb", display, "-screen", "0", "1400x900x24", "-nolisten", "tcp"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        time.sleep(1)
        items = Items(tmp, host, loader)
        for version in (V1, V2, V3, V4):
            items.make(version, broken=version == V3)
        if "menu" in chosen:
            subprocess.run([os.path.join(ROOT, "tools", "SteamStub", "build.sh")], check=True, stdout=subprocess.DEVNULL)
        archive = release_zip(args.source, tmp) if "release" in chosen else None
        print(f"items laid out: {time.monotonic() - started:.0f} s", flush=True)

        def run(name):
            began = time.monotonic()
            c = Case(name, items, game, display)
            try:
                release(c, archive) if name == "release" else globals()[name](c)
            except Exception as e:  # noqa: BLE001  (a case's failure, the others go on)
                c.check(f"{type(e).__name__}: {e}", False)
            if c.failed:
                c.lines += [f"---- {name}, start {n}\n" + read(os.path.join(c.base, f"start-{n}.txt"))[-3000:] for n in range(1, c.starts + 1)]
            c.lines.append(f"     {name}: {c.starts} starts, {time.monotonic() - began:.0f} s")
            return c

        with concurrent.futures.ThreadPoolExecutor(3) as pool:
            results = []
            for c in pool.map(run, chosen):
                print("\n".join(c.lines), flush=True)
                results.append(c)
    finally:
        xvfb.terminate()
        xvfb.wait()
        if not args.keep:
            shutil.rmtree(tmp, ignore_errors=True)
    failed = [c.name for c in results if c.failed]
    print(f"check-workshop-install: {'FAILED: ' + ', '.join(failed) if failed else 'all passed'}, {time.monotonic() - started:.0f} s")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
