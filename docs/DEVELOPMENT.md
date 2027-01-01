# Development

How to build, run and test Moono from source. If you just want to play, the
[README](../README.md) is all you need.

## Requirements

- Linux x64 with an OpenGL 4.5 driver. The Windows test player is built from WSL (its
  `OniMoono.exe` with the Visual Studio C++ build tools on the Windows side), and runs on
  Windows x64 with an OpenGL 4.5 driver and the .NET 10 runtime.
- The .NET SDK pinned in `global.json` (10.0.405, or a later patch release). The scripts use
  `~/.dotnet/dotnet` if it exists.
- The Linux build of Oxygen Not Included, U60 build 766861, expected at
  `~/projects/oni-linux-766861`. To use another location, set
  `ONI_GAME_DIR` for the scripts and tests, and pass `-p:OniGameDir=...` to `dotnet build`.
- `python3` and binutils (`as`, `ld`), for the offline Steam stub.
- Optionally `libvpx`, for the one test that compares our VP8 decoder against it. The test is
  skipped without it; the player decodes the game's videos itself.

## Build

```sh
dotnet build OniMoono.slnx              # debug: engine, host, tools, tests
dotnet build src/OniMoono.Host -c Release
```

Both write to `out/bin/<project>/<config>/`. The host's output has everything needed to run: the
engine, its native libraries, and the Unity module facades in `engine/`. The host carries
its own copy of the engine, so after changing the engine, rebuild the host too.

The Linux and macOS players' native libraries (GLFW, FreeType, SDL and the others) are built from
pinned sources by `scripts/build-native-libs-unix.sh`, which the builds run themselves: in Docker on
Linux, with Xcode's command line tools on a Mac. The
first build takes several minutes; the files are then kept in `~/.cache/oni-moono/native-libs` for every
checkout.

`scripts/build-engine.sh [debug|release]` also lays out `out/engine` (the engine and its facades
without the host), which the API conformance check reads. `scripts/build-packages.sh` builds our
uGUI, TextMeshPro and Timeline into `out/packages`.

Test players and builds run through `scripts/contain.sh CMD...`. It starts them in the
memory-capped systemd user slice `oni-tests.slice` (`scripts/oni-tests.slice`, installed into
`~/.config/systemd/user` when it changes) as preferred OOM victims, so a player that over-commits
is killed instead of your session or WSL. `run.sh`, `check.sh`, `qa.sh` and `e2e.py` use it
themselves. Use it for builds started by hand too: `scripts/contain.sh dotnet build …`.

## Run

```sh
scripts/run.sh                 # needs a running, logged-in Steam client
scripts/run-offline.sh         # no Steam: a stub stands in for libsteam_api
ONI_CONFIG=release scripts/run.sh
```

Both scripts keep saves, settings and mods in `out/run-home` (or `ONI_RUN_HOME`), away from your
real profile in `~/.config/unity3d`. Any other arguments go to the host:

- **Useful for testing:** `--log FILE`, `--headless --frames N`, `--capture FRAME:PATH` and
  `--max-frame-rate N`.
- **Unity's arguments that work:** `-screen-width`, `-screen-height`, `-screen-fullscreen`,
  `-window-mode`, `-monitor` and `-logFile`.
- **Unity's other player arguments** (`-popupwindow`, `-force-d3d11`…), and a malformed value
  for one of these, are noted in the log and ignored, as Unity's player ignores what it does not
  know.
- **An unknown `--` option,** such as `scripts/run.sh --help`, prints the host's usage line with
  every option.

The player's options come from three places, in this order:

1. Built-in defaults.
2. The settings file `<persistentDataPath>/oni-moono/settings.json`, which the main menu's Moono
   Tweaks screen writes.
3. The command line: `--game-tweak performance|exact|none|NAME|-NAME` (repeatable; any of them
   sets the whole set; `all` is `performance`'s older name), `--splash moo|none`, `--frame-stats` and `--log-paths hidden|full`.

`--no-tweaks-menu` leaves the Moono Tweaks button off the main menu, as in the original.

Moono runs one game at a time, as the original does: a second start brings the running game's
window to the front and ends ([ARCHITECTURE.md](ARCHITECTURE.md), "One game at a time"). Test
and tool runs skip the check: a run home, `scripts/contain.sh` and runq (so `scripts/run.sh`,
e2e and the Windows scripts), headless, checks and `--frames`. `--allow-multiple` or
`ONI_MOONO_ALLOW_MULTIPLE=1` skips it for any other start.
[TWEAKS.md](TWEAKS.md) lists the tweaks, and [tweaks/README.md](tweaks/README.md#how-exactly-the-same-is-checked)
describes their verify mode (`ONI_TWEAK_VERIFY=1`).

These runs have no game tweaks and no splash, and log full paths, unless they name otherwise.
The scripts pass `--game-tweak none --splash none --log-paths full` first, so neither the
player's defaults nor a settings file in the run home changes what a test measures.
`ONI_TWEAK_SETTINGS=1` leaves that out, to try the Moono Tweaks screen as a player has it.

Logs and diagnostics:

- `Player.log` keeps its first 20 MB and its last 20 MB or so, cut with a banner between them,
  and each line's first 64 KB. A run of the same message keeps its first copy and a line
  counting the rest: `(previous line repeated N more times since TIME)`. `ONI_LOG_FULL=1` keeps
  all of it.
- `ONI_LOG_ERRORS=FILE` also writes the first line of each logged error to FILE
  (`scripts/qa.sh` reads it: the log writes such errors as plain lines).
- More diagnostics (`--trace-exceptions`, `--dump-hierarchy`, `ONI_OBJECT_CENSUS`, …) are in
  [ARCHITECTURE.md](ARCHITECTURE.md) §7.

The offline stub says you own the base game, with no DLC and no Workshop items. It's for testing
on machines without Steam, not for playing.

## Setup

To play through Steam like a player does, run `./build.sh` (Linux, macOS) or `build.cmd`
(Windows, which runs `build.ps1`). They build a self-contained player from the clone into
`out/player`, then run the setup with the same arguments:

- The build uses a .NET SDK of `global.json`'s version (a later patch release works too), or
  installs one for the user (`~/.dotnet`, `%LOCALAPPDATA%\Microsoft\dotnet`; no root or
  administrator), showing what it downloads and from where.
- The native libraries are built from source too: on Linux with Docker, on a Mac with Xcode's
  command line tools, on Windows with Git's Bash, the Visual Studio C++ build
  tools and Python 3. Without those, set `ONI_NATIVE_LIBS` to the player folder of a release for
  the same system.
- Moono's own `OniMoono` is built where a C compiler is there (`cc`; clang from Xcode's command
  line tools; MSVC from the Visual Studio C++ build tools), else the SDK's apphost stays.

`./setup.sh` and `setup.cmd` (which runs `setup.ps1`) install a player that is already built and
download nothing:

- They take a release's `player/` beside them, else a clone's `out/player`. With neither (GitHub's
  "Source code" archive, a clone not yet built) they stop at once and say to download the
  release's archive or run the build.
- From a release they first delete the `OniBrutal` and `OniBrutal.*` files an older release
  extracted there may have left.
- `setup.ps1` installs the player into `%LOCALAPPDATA%\oni-moono\player`.
- Both print the launch options line (`OniMoono -- %command%`), or say that every Steam account
  already has it.
- On Linux, `ONI_STEAM_SANDBOX=flatpak|snap|none` overrides the guess of how Steam is sandboxed.
- `tests/scripts/test_setup_scripts.py` runs `setup.sh` and `build.sh` in a copy of the source
  tree with stubbed `dotnet`, `curl` and clipboard tools.
- The build scripts stay in the repository: `scripts/release.sh` stages only setup into the
  archives, and the Workshop item is laid out from those.

## Releases

Before a release, run the full gate, `scripts/check.sh --full` (a plain `check.sh` runs only
what the changes need). Its e2e run is the core list, both players on two lanes (about 40 minutes):
`scripts/e2e.py --player both --lanes 2 --list tests/e2e/release.txt`. The specs it leaves out,
in `tests/e2e/periodic.txt`, run periodically and do not block a release.
`scripts/periodic.py --run N` runs the N whose result is oldest and records them in
`tests/e2e/periodic-results.tsv`; `scripts/periodic.py --days 14` lists those with no newer one.

Releases are built by GitHub Actions, never on a workstation: run the **Release** workflow
(`.github/workflows/release.yml`) on `master` with the release's tag:

```sh
gh workflow run release.yml --ref master -f tag=vYYYY.MM.DD.NN -f dry_run=false
```

It builds both archives on GitHub's runners, signs their provenance and leaves a **draft**
release with them:

- The draft is titled `YYYY.MM.DD.NN`, a normal release for the game's current update (U60).
  Its notes start with where it was built and how to verify it.
- Write the notes in the draft on GitHub, then publish it there. Publishing creates the tag and
  makes the release immutable. The workflow never publishes.
- The tag adds a two-digit counter for the day (`.01` for its first release), so releases sort
  as text. The archives are named by the tag's date.
- Since the U60 cut-over (2026-11-19) there is no beta line: `u59` is frozen at the last U59
  release, and RELEASES.md says how a future beta would plug in.

[RELEASES.md](RELEASES.md) has how the pipeline works, how to verify a release, how to add a new
game build's reference assemblies and how reproducible the builds are.

`scripts/release.sh` still builds the same archives locally, against your game install:

```sh
MOONO_RELEASE=vYYYY.MM.DD.NN scripts/release.sh   # out/release: the Windows and Linux zips
```

- `release.sh [VERSION]` names the archives by VERSION, by default the date of HEAD's commit.
- `MOONO_RELEASE` is the tag the release will get. The player compares it with the releases on
  GitHub for the main menu's update badge ([TWEAKS.md](TWEAKS.md#update-check)). `release.sh`
  fails without it. `MOONO_RELEASE=none` builds a development player, which checks for no
  updates.
- `MOONO_PLATFORMS=linux` or `windows` builds one archive.
- Each archive holds an `oni-moono` folder with the setup script, the README, `NOTICE.txt` and
  the self-contained player in `player/`. The setups install a release's player without
  building. Nothing of the game goes into them.

## Windows

```sh
scripts/build-windows.sh       # out/win: OniMoono.exe, Restarter.exe and the Steam stub
scripts/run-windows.sh         # from WSL: a test run on the Windows install
```

`OniMoono.exe` is our native host (`src/OniMoono.NativeHost`, [ARCHITECTURE.md](ARCHITECTURE.md)
§2): a stub that stays the same between releases and `OniMoonoHost.dll` beside it, which it loads:

- **Build.** `scripts/build-native-host.sh` builds both with MSVC through `cmd.exe` (`VCVARS64`
  names `vcvars64.bat` when vswhere can't find it), or from Git Bash on Windows, as the release
  workflow's Windows runner does. `release.sh` builds them the same way.
- **The stub stays the same.** A change to the stub's sources (`stub.c`, `stub.rc`,
  `build-stub.cmd`, the manifest, `Moo.ico`) fails `check.sh` until it is recorded on purpose
  with `scripts/stub-lock.py --update`: a new `OniMoono.exe` starts its reputation and Windows'
  per-exe settings afresh for every player. Everything else goes in `OniMoonoHost.dll`.
  Releases ship the previous release's exe while the sources match, and CI builds with the MSVC
  toolset `stub.lock` pins ([RELEASES.md](RELEASES.md#reproducibility)). A local `release.sh`
  builds a new exe; `MOONO_STUB_EXE=EXE` ships EXE instead (`scripts/stub-reuse.py --repo
  tigin-backwards/oni-moono --out EXE` fetches and verifies the release's, with gh signed in).
- **PE check.** `scripts/check-windows-host.py EXE [--like OTHER.exe]` checks a built stub and
  the DLL beside it from their PE files (the two GPU exports present, writable and 1 and the
  stub's only exports; its icon, manifest, version, subsystem and imports; the DLL's exports and
  resources). `build-windows.sh` and `release.sh` run it, and `check.sh` runs it on
  `out/win/host` when there is one.
- **Native libraries.** `scripts/build-native-libs.sh DEST` builds GLFW, stb, FreeType, SDL 3,
  SDL3_ttf, VMA, shaderc and SPIRV-Tools the same way, from pinned source archives
  (`src/OniMoono.NativeLibs/sources.sh`, checked against their SHA-256), with the static C
  runtime (#126), and puts the DLLs in DEST. `dotnet build -r win-x64` alone has none of them. It needs the build tools' CMake and
  Ninja and Python 3 on the Windows PATH, and keeps the DLLs in `out/native-libs/NAME-KEY`, so only a
  change to the pins or build files builds them again (a few minutes).
  `scripts/check-windows-natives.py DIR` checks that no DLL in DIR imports MSVCP140.dll or
  VCRUNTIME140_1.dll that they are all there, and that they export their C API
  (`src/OniMoono.NativeLibs/*.exports`); `build-windows.sh` and
  `release.sh` run both.
- **Crash check.** `scripts/check-native-crash.sh` (also in `check.sh`) crashes the player on
  purpose with the test hooks' `--test-native-crash WHERE` ("Test hooks" below) and checks the crash lines and minidump in its log
  (ARCHITECTURE §7, "Native crashes"). It runs on Linux, and on Windows with `out/win/host`, in
  run homes under `%TEMP%`, before any window opens (`ONI_WIN_GAME_DIR` names the game, as for
  `run-windows.sh`). On Windows it also checks hangs: `hang`, `hang-recover` and `hang-later` make a
  window off every screen (never activated, not on the taskbar) whose thread stops taking its
  messages, and check the hang dump, the record of an end by Windows (0xCFFFFFFF) or the line
  the game logs once it answers again, an end 12 s after a hang naming the session's hang dump,
  `--crash-dumps off`, and that hang and crash dumps are pruned apart. `hang-load` marks a
  colony load: a hang while the load's progress moves writes no dump, and one whose load stands
  still gets its dump 15 s after the last move. `hang-file` waits for a file's lock, and the record
  must name the file. `hang-update`, in a
  resumed colony, spins in a script's Update: the hang line must name
  `HangingScript.Update` from the breadcrumbs, and `moono crash --symbols` must read the
  spinning method from the triage hang dump's managed stack. It checks the crash
  window offscreen (`--crash-dialog-render` PNGs, its zip and issue link, a hang's zip with its
  hang dump, a session's hang dumps picked into the zip (`--hang-dump`), the page for a file Windows blocked) and that no crash
  case leaves one open. `fastfail-reported`, `gs` and `abort` run with Windows Error Reporting
  on, so its helper (`OniMoonoWer.dll`) has the watcher write their dump; with
  `ONI_MOONO_WER_HELPER=off` or without the DLL a fast fail has none. These runs write the
  helper's HKCU value for the stage's player, and their watchers remove it; the check fails if
  one is left.
- **Restart check.** `scripts/check-restart.sh linux|windows` (not in `check.sh`: it starts the
  game four times) calls the game's `App.Restart` in a temporary versioned install and in a
  player folder made from the build output, and checks that the Restarter started the entry
  point (or the player) again with exactly the same arguments. Run it through runq (`--kind linux-player` or `--kind windows`).
- **Workshop install check.** `scripts/check-workshop-install.py` (Linux, about 20 s; not in
  `check.sh`) lays the built host out as the Workshop item in a made-up Steam library and runs
  the real programs up to the launcher: a first install, an update, an install from an earlier
  layout, a pinned version, a version that can't start, and a damaged item. `--from TAG` adds a
  real release updating itself to this build, and `--menu` a start without the launcher to the
  main menu. Run it with both when `src/OniMoono.Host/Install` changes, and before a release.
  `scripts/check-update-windows.sh` (after `scripts/build-windows.sh release`) does an update
  between two versions on Windows, where the older one's files are in use until the next start.

The Windows player uses the Windows build's data, whose shaders include OpenGL programs
alongside the Direct3D ones. `run-windows.sh` copies `out/win` to `%TEMP%\oni-brutal` and starts
it on the Steam install (`ONI_WIN_GAME_DIR` to change that). Test runs stay away from your game
data, Steam account and speakers:
- `--run-home` gives the game its own Documents, AppData and LocalLow under
  `%TEMP%\oni-brutal\run-home` (`ONI_RUN_HOME`), and PlayerPrefs a registry key of its own,
  `HKCU\Software\OniMoonoTests\<run home>` (runq removes its jobs' keys). One value is real: the
  Windows Error Reporting helper's, which Windows reads from one key only; the watcher removes
  it when the run's game added it (ARCHITECTURE §7, "Native crashes")
- the Steam stub replaces `steam_api64.dll` (`ONI_STEAM_STUB` names another one). It owns no
  DLC; for a run home whose save needs DLC (`windows-run-home.sh` reads the save's header)
  `run-windows.sh` takes the all-DLC one in `out/local-tools/steamstub-dlc-win`, and warns when
  there is none: without it a Spaced Out save loads in base-game mode, where SimDLL fast-fails
- `--audio-wav` (the test hooks') writes the game's sound to `fmodoutput.wav` there

To compare against the original Windows player under the same isolation:

```sh
scripts/windows-run-home.sh RUN_HOME SAVE out/bin/PerfProbe/release:-2037174645
ONI_RUN_HOME='C:\...' scripts/original-windows.sh -screen-width 1024 -screen-height 768 -screen-fullscreen 0
ONI_RUN_HOME='C:\...' scripts/run-windows.sh -screen-width 1024 -screen-height 768 -screen-fullscreen 0
```

Test windows open windowed on the second monitor without taking the focus (`-monitor 2`; our
player's `--no-focus`; `ONI_WIN_MONITOR` picks another). Focus one only through
`out/local-tools/win-run.ps1 -Match RUN_HOME -Action focus`, and act on Windows game processes
only through it, never by name.

`windows-run-home.sh` prepares a run home with a single colony, which the main menu resumes by
itself, and mods enabled (`tools/PerfProbe` holds speed 3 and logs frame rates).

The original runs from a renamed copy of the install (`ORIG_DIR`, default
`E:\Development\BrutalNotIncluded`; the frozen builds' copies are
`E:\oni-builds\BrutalNotIncluded-BUILD`), where Unity Doorstop starts `tools/OriginalIsolation`:

- **Isolation.** It gives the original the same separate data folders and audio file, and each
  run its own Unity registry key and LocalLow folder (a product name of its own, moved into the
  run home afterwards). The player ends when the isolation has not confirmed itself in
  `RUN_HOME\original-isolation.txt` 3 s after Unity's log appears.
- **No BepInEx.** Mods use the game's own Harmony, as for players. With BepInEx 6, its HarmonyX
  replaced it, and mods that call newer Harmony APIs (Bitshifter, Rocketry Expanded) failed. A
  copy set up with BepInEx before is converted on its next run (its `BepInEx` folder becomes
  `BepInEx.unused`).
- **First setup.** It copies Unity Doorstop 4's `winhttp.dll` from `ONI_DOORSTOP_SOURCE`, a
  folder that holds it (another copy, or a BepInEx 6 install).
- **One player at a time per copy.** runq's Windows slot holds it (outside runq, hold
  `windows-game.lock` for the whole run).

The script has the details.

## The moono command

`scripts/moono` turns the steps every crash report needs into one command each.
`scripts/moono --help` lists the subcommands, and `scripts/moono SUBCOMMAND --help` gives each
one's options. It runs under `python3 -I`; the code is in `scripts/moono_cli/`.

### moono crash

```sh
scripts/moono crash 2026-12-05-612f4a81      # a private upload, by its crash ID
scripts/moono crash crashes#23               # an oni-moono-crashes issue (or its URL)
scripts/moono crash 177                      # an oni-moono issue: its attachment or crash ID
scripts/moono crash path/to/crash.zip [--json] [--no-debugger] [--no-duplicates]
```

It downloads the zip into a new folder, `out/crash-zips/KEY/`: private uploads through
`scripts/crash-zip`, GitHub attachments directly. An earlier download there is reused. Then it
unpacks the zip into `unpacked/` beside it. The zip is untrusted data, so the unpack keeps only
plain files inside that folder, with no links, no `..` or absolute paths, and no execute bits.
Nothing from the zip is run. Then it prints:

- **The build and the machine.** Moono's version and commit, the game build, the OS, CPU,
  machine, GPU and driver, and RAM, from Player.log. When the zip came from an issue, the crash
  window's own lines are shown beside them.
- **The session.** The renderer and why it was chosen, the sandbox level, the GC mode, the
  mods (count, Workshop IDs and names), the language, how long the game ran, and the colony
  loads.
- **The memory trend.** From the `[engine] memory:` lines: the process's private bytes, the
  managed heap, other native memory, and the system's commit against its limit, each as its
  first, peak and last value.
- **The end of the log.** Its last 20 lines that are not start-up noise, then the crash
  record. Numbers in them that are SDBM hashes of the game's names (elements, tags, prefabs) are
  named; the names come from the frozen game build's assemblies and element files, indexed once
  into `out/moono-cache/sdbm/`.
- **The dumps.** For a Windows minidump, its own streams (system, comment, exception, threads)
  and then a cdb pass (`cdbX64.exe`, the WinDbg package). The pass loads the symbols of that
  release, taken from its `windows-x64.zip` asset and kept in `out/moono-cache/symbols/`, and
  Microsoft's symbol server for the rest. It runs `.ecxr`, `!analyze -v`, `!runaway`, `~*k` and
  `!handle 0 0`. For a hang dump, it also gets the main thread's stack and the GC's state
  (`SVR::gc_heap` and `gc_t_join`). SOS names the managed frames: `!clrstack` of the main
  thread (a hang) or the faulting thread (a crash), with the release's `mscordaccore.dll`, and
  `!clrthreads`. The summary's first dump line says what the main thread was doing in managed
  code ("busy hang in managed code: TOP FRAMES", or waiting in it when it is in a system
  call), or why SOS read no frames (a dump without the runtime's data). Dumps written before the
  host captured faults itself hold the runtime's fatal-error breakpoint instead of the fault:
  no exception context, and a `BREAKPOINT_80000003` bucket. When the faulting thread has a
  `FaultingExceptionFrame`, a second cdb pass takes the fault's context from it (`.cxr` at the
  frame + 0x20), and the summary gives that stack, the faulting instruction and a bucket of
  the exception code and top frame. Without that frame (a fault in the runtime's own code, as a
  background GC thread's), the dump's threads' stacks are searched for a fault still in
  KiUserExceptionDispatcher's frame (its CONTEXT at the frame, the record 0x4F0 above it), even
  without cdb, and the second pass takes the context from there. Game methods SOS cannot name get their names from the
  frozen game build's assemblies, by token, in the order the host's load-time rewrite gives
  them. SOS is the
  Windows `sos.dll` of a `dotnet-sos` install on the Windows side, else of a `dotnet-sos` or
  `dotnet-dump` global tool here, else of the `dotnet-sos` package, fetched from NuGet once into
  `out/moono-cache/sos/`. The raw output goes beside the zip as `cdb-DUMP.txt`. A
  Linux createdump core gets its signal, its thread count and the files it mapped, the
  graphics drivers among them, plus its `crashreport.json` when the zip has one. gdb or lldb
  runs on it when installed. A macOS Mach-O core (the game's own or createdump's) gets its
  threads, the crashed one first, each walked by its frame records and named by the core's
  `all image infos` note (image and offset; generated code as frames outside every image), and
  the graphics images it mapped. `--symbols DIR` takes a local player folder in place of the
  release's (a build of our own, `out/win/host`).
- **Likely duplicates.** Issues of oni-moono and oni-moono-crashes, open and closed, ranked by
  the same crash window signature or title, the same faulting module and offset, shared top
  managed frames and the same exception type.

`--json` prints the same record as JSON.

### moono compare

```sh
scripts/moono compare --save PATH [--mods ID,ID,... | --mods-from-zip ZIP] [--minutes N]
                      [--platform linux|windows] [--renderer R] [--sample memory] [--loads N]
```

It plays one save in the original and in ours, with the same mods, and prints the two runs side
by side. It reuses the e2e runners (`scripts/e2e.py` on Linux, `scripts/e2e-windows/run.py` on
Windows), so the runs go through runq. Windows runs are silent, on monitor 2 and never
focused, as every e2e Windows run is.

- **The build.** The original is the frozen build that wrote the save
  (`out/local-tools/u60orig-BUILD` on Linux, `E:\oni-builds\BrutalNotIncluded-BUILD` on
  Windows) when it is here with an OniMcp build for it, else the checkout's default build.
  `--build` picks another one. Ours is this checkout's Release build, on that build's data.
- **The save.** It is copied into a gitignored e2e fixture,
  `tests/e2e/fixtures/moono-compare-HASH.sav`, and the run's spec is written to
  `out/moono-compare/`. Never commit either.
- **Mods.** `--mods` takes Workshop IDs. `--mods-from-zip` takes a crash zip's mods (a path,
  crash ID or issue, as `moono crash` takes them) and also its game tweaks, unless `--tweaks`
  is given. Missing mods are downloaded with SteamCMD. Every mod passes the mod gate first
  (`scripts/mod-gate.py`), and the command prints which ones it left out and why.
- **The run.** Each player records its state (cycle, game time, frame count, Duplicants,
  pickupables, buildings), plays `--minutes` of game time at speed 3, then records its state
  again. `--loads N` then saves, loads that save N times and plays after each load. The players
  run one after the other under one run id, so a crash in the original does not stop ours.
- **Memory.** `--sample memory` samples each player every 15 seconds (`--interval`): private
  bytes, working set and handles (e2e's `E2E_SAMPLE_MEMORY`). On Windows the sampler is
  `scripts/e2e-windows/sampler.ps1`. Ours also writes its `[engine] memory` lines that often.

The table gives, for each player: whether the save loaded, the verdict, whether it crashed,
the frames, game seconds and cycles advanced, the frame rate in the run steps, the object
counts, private bytes and working set (steady and peak) and their growth a minute, and ours'
memory lines. The run folders stay in `out/e2e/moono-compare-NAME/RUN_ID/`.

**The mod gate's fallback.** onimaxxing publishes no data for some game builds (766087 has
none). When it has no data for a mod on the build, the gate takes the newest other build in
`REVIEWED_BUILDS` that reviewed the same upload, with the same DLL hashes and no flags. The
same upload handle means the same files, so its review holds on any build. A build that has
data for the mod decides alone. The rule is in the gate itself, so e2e, the sweeps and
`moono compare` all use it.

## Testing

```sh
scripts/check.sh               # before every commit: the steps the changes need
scripts/check.sh --full        # every step (also CHECK_FULL=1): before a release
scripts/qa.sh [STAGE...]       # the full harness: unit, dogfood, verify, perf
scripts/qa.sh --memory         # U57's peak memory alone, beside other runs
scripts/e2e.py SPEC...         # end-to-end specs: tests/e2e
scripts/e2e.py --player both --lanes 2 --list tests/e2e/release.txt   # release QA's e2e run
scripts/e2e.py --status        # what runs, holds and waits on the machine: look here first
scripts/runq status            # runq's jobs: what runs, what waits and why
```

On the shared test machine these scripts queue themselves through runq ([RUNQ.md](RUNQ.md)), as
do `run.sh`, `run-windows.sh`, `original-windows.sh` and `alloc-compare.py run`. runq starts
each when the machine has room for it and holds the locks below for it. Anything else that
loads the machine goes through `scripts/runq run --kind KIND -- CMD`. `RUNQ=off` runs them the
old way, directly with the locks.

`check.sh` builds the solution, runs the test suites and the scripts' tests
(`tests/scripts`), and cross-publishes the macOS host. Then it checks the game's assemblies
against the engine's API, and runs the host's type, asset, binding and native checks against the
installed game. Some tests read shaders and fonts from the game, so it needs to be installed.

**Only the steps the changes need.** `check.sh` runs the steps that the files changed since
`origin/master` need: committed, uncommitted, and untracked files in the tracked folders.
`scripts/check-plan.py` maps each file to its steps by the first rule it matches, and adds the
steps they build on. `--base REF` compares with another branch (`--base origin/u60` on
`u60`). It prints what changed and each step it skips, with why ("skipping
check-windows-host: no native host changes"). Some of the rules:

| Changed | Steps |
|---|---|
| `docs/**`, other `*.md` | none |
| `README*.md` | the README translations' check |
| `src/OniMoono.NativeHost/**` | the native builds, `stub-lock`, `check-windows-host`, `com-check`, `check-native-crash`, the build, lint and the script tests |
| `src/OniMoono.GameTweaks/**`, `src/OniMoono.Host/GameTweaks/**` | the build, lint, `OniMoono.UnityEngine.Tests`, `check-types`, `check-tweaks` |
| `translations/**` | the same without `check-types`, with the macOS publishes |
| other `src/**`, the props files, `global.json`, `OniMoono.slnx` | every step but the script tests |
| `tools/CHeaderCheckGen/**`, `scripts/c-header-check*.sh` | the build, lint, the script tests and `c-header-check` (our OpenGL, FreeType and SDL declarations against the official headers) |
| `tests/SUITE/**` | the build, lint and that suite; `tests/Shared/**` all three suites |
| `tests/scripts/**`, `tests/e2e/**`, `scripts/**`, `.github/**`, `ci/**` | lint and the script tests, plus the step a script belongs to (`check-tweaks.sh`, `stub-lock.py`, ...) |
| `scripts/check.sh`, `check-plan.py`, `env.sh`, `contain.sh` | every step |

A file that matches no rule runs every step. So does `--full` or `CHECK_FULL=1`, and a tree with
no changes against `origin/master` (a clean, pushed master). Releases and QA run the full gate:
`qa.sh`'s `unit` stage runs `check.sh --full`, and so does a release's checklist
([RELEASES.md](RELEASES.md#before-a-release)). A new step or file area adds its rule to
`check-plan.py`, and `tests/scripts/test_check_plan.py` tests the mapping.

`qa.sh` runs four stages, all by default:

- `unit`: the build and `check.sh --full`.
- `dogfood`: scripted play sessions compared against reference captures (menu, new game, colony,
  every main screen and overlay, typing, save, load, resize).
- `verify`: a large colony with every tweak in verify mode.
- `perf`: its frame rate and memory against the reference.

Details:

- **References.** `--bless` stores a run's results as the references once they have been looked
  at.
- **Scenario input.** A dogfood scenario (`scripts/qa-scenarios`, `scripts/m9-scenarios`; its
  settings are listed in `qa.sh`'s `run_scenario`) clicks UI elements by path, `--input
  FRAME:click:@PATH`, not by pixel, so a scenario still hits its button when an update moves it
  (the path syntax is in [ARCHITECTURE.md](ARCHITECTURE.md), "Development diagnostics"). Take the
  path from the scenario's `--dump-ui` output (`f*.txt` beside its captures), and prefer names and
  `[text=...]` to sibling indices. Clicks on the world stay pixels, with a comment. A path that
  matches no element, several, or a covered one drops its input and fails the scenario.
- **Local setup.** The large-colony stages need local setup in `out/local-tools/qa.env`, and are
  skipped without it.
- **Hangs.** A large-colony run that logs no frame rate for `QA_HANG_MIN` minutes (default 5) is
  hung. Its stacks go to the stage's `hang` folder (`scripts/hang-dump.sh`) before it is killed.
  `ONI_TEST_HANG=FRAME[:spin|wait]` (the test hooks') hangs one on purpose.
- **Memory.** The `memory` stage (`--memory`, or `QA_MEMORY_ONLY=1`, runs it alone) measures the
  large colony's peak memory only. It takes no perf lock and waits for no quiet machine (memory
  does not depend on the load). It stops once the first autosave has passed and memory has not
  risen for `QA_MEMORY_SETTLE_FRAMES` frames, and reports the peak, its frame and the
  RssAnon/RssFile split.
- **Ending a player.** A player of `qa.sh` or `e2e.py` ends with its run, however that ends, and
  so does its Xvfb. A player is stopped with SIGTERM, which quits ours at the next frame
  boundary with its GPU work done (within `ONI_QUIT_DEADLINE` seconds, default 8; a quit that
  misses it logs each thread's state and wait channel first). It is killed only when it still
  runs `E2E_QUIT_GRACE` seconds (default 10) later.

`e2e.py` plays a spec (a fixture save, Workshop mods, orders and UI input) in our player, the
original or both, and checks what came of it.
[tests/e2e/README.md](../tests/e2e/README.md) describes specs, lanes and verdicts.

- **Shared lanes.** Runners in every worktree share lanes (ports and an Xvfb display each), a
  players' memory budget and locks in `~/.cache/oni-brutal-e2e` (`E2E_LOCK_DIR`).
  `scripts/e2e.py --status` shows them, with who waits on what and what dead runners left
  (`--clean` cleans that).
- **Perf lock.** `qa.sh`'s perf stage writes `perf.wanted` there, so no new spec starts, and
  takes `perf.lock` exclusively once the running ones finish. Other perf jobs can do the same
  with `flock -x ~/.cache/oni-brutal-e2e/perf.lock CMD`.
- **Fixtures.** The fixture saves are not in git. `tests/e2e/fixtures.json` lists them by hash,
  and `scripts/fixtures.py` fetches them into a worktree from the shared cache
  `~/.cache/oni-brutal-e2e/fixtures` or the private refs repository's releases (with your `gh`
  login), as `e2e.py` and `qa.sh` do before a run. `scripts/fixtures.py bless PATH` uploads a
  new or re-blessed one and updates the manifest.
- **Mod sweeps.** `scripts/mod-sweep.py NAME` runs Workshop mods in batches through the same
  machinery, in both players, and bisects failing batches. Ours plays in Moono's sandbox at
  `standard` (`--sandbox LEVEL`, or `off`), as mod specs do by default; a mod that fails there
  runs once more outside it, to tell a sandbox-only failure from one of ours.
  `scripts/modtable.py > docs/MOD_COMPATIBILITY.md` regenerates the compatibility table from the
  results.

Both install Workshop mods only through the mod gate (`scripts/mod-gate.py`, run by `ws-mods.py
profile`): a mod is played only when onimaxxing has reviewed the exact upload SteamCMD fetched.
Three things must hold:

1. Its upload handle (the `ugchandle` in SteamCMD's `appworkshop_457140.acf`, signed, taken mod
   2^64) must be the `file` of a version with `reviewed: true` in onimaxxing's
   `mods-data/BUILD/mod/ID/index.json`.
2. The unpacked DLLs in `out/ws/ID` must include every `managed[].sha256` of that version's
   facts (`mod/ID/FILE.json`). They are compared by hash because a zip's non-ASCII names unpack
   under another encoding.
3. The catalog row must carry no `malware`, `credentials`, `chatWebhook` or `obfuscated` flag.

A mod with no binaries needs only the last. Any other mod is skipped, with the reason ("not
reviewed by onimaxxing yet: upload N is not analyzed"), and waits for onimaxxing's review:
`e2e.py` reports its spec as skipped, and `mod-sweep.py` records it as not run.

`scripts/mod-gate.py ID...` checks mods without playing them. onimaxxing's data is cached in
`out/modgate/cache/BUILD/` with its fetch time, for an hour. The build is the game folder's
(766861 for `oni-linux-766861`, else U59's 744825), or `ONI_GAME_BUILD`.

### Test hooks

The switches and probes that only tests use live in their own assembly,
`OniMoono.TestHooks` (`src/OniMoono.TestHooks`), never in the player's. The player reaches them
through one seam, `TestHookSeam` (`src/OniMoono.Host/TestHookSeam.cs`): at the start of `Main`
it looks for `OniMoono.TestHooks.dll` beside the player, loads it when it is there, and lets it
set the seam's hooks. Without the file every hook stays null. The player then knows none of the
hooks' options, reads none of their variables, and has none of the probes' code.

The hooks hold:

- The options `--test-native-crash WHERE[:FRAME]`, `--dxgi-fault WHAT` and `--audio-wav DIR`.
- Every `ONI_TEST_*` variable: hangs, restarts and the slow quit (`ONI_TEST_HANG`,
  `ONI_TEST_APP_RESTART`, `ONI_TEST_QUIT_DELAY_MS`), `ONI_TEST_STALL_FENCE`, the smooth camera's
  raw input source, posted pointer, stalls and input trace (`ONI_TEST_CAMERA_INPUT`,
  `ONI_TEST_CAMERA_POINTER`, `ONI_TEST_STALLS`, `ONI_TEST_INPUT_TRACE`), its uneven frames, late
  handovers and late input (`ONI_TEST_CAMERA_FRAMES`, `ONI_TEST_CAMERA_HANDOVER_DELAY`,
  `ONI_TEST_CAMERA_INPUT_DELAY`),
  `ONI_TEST_NO_MONITOR`, and the GitHub
  updater's (`ONI_TEST_GITHUB_INSTALL`, `ONI_TEST_GITHUB_URL`, `ONI_TEST_GITHUB_UPDATE`,
  `ONI_TEST_GITHUB_ROOT`, `ONI_TEST_FORWARD_LOG`).
- The sandbox probes, the audit loader and the macOS preferences probe (`ONI_TEST_SANDBOX_*`,
  `ONI_TEST_PREFS_PROBE*`), and e2e's tunnel into the sandbox (`ONI_TEST_SANDBOX_TUNNEL`:
  [SANDBOX.md](SANDBOX.md#the-e2e-tunnel)).
- The game tweaks' test switches (`ONI_TWEAK_TEST_*`, `ONI_TEST_FAILED_LOAD_IDS`,
  `ONI_TEST_SIMDATA_SKIP`).
- The renderers' fault injection (`ONI_VULKAN_FAIL`, `ONI_D3D11_FAIL`, `ONI_METAL_FAIL`), and
  the capture's forced sizes (`ONI_CAPTURE_WINDOW`, `ONI_CAPTURE_MAX_TEXTURE`).

The code these switches test stays in the player: the crash watcher and its records, the
sandbox, the fault points in the renderers, the single-instance check. Only what triggers them
moved. Three things stay in the player on purpose:

- `--run-home` and `--native-override` (the Steam double). CI runs the release archives
  themselves with them (`macos-package.yml`, `macos-update.yml`: setup.sh's install, the
  Workshop item's, the loader's versioned install, which copies only the release manifest's
  files). `--native-override` works only in a test run's environment (`Options.IsTestRun`).
- Diagnostics that only observe or drive the game as a player would: `--input`, `--capture`, the
  dumps, `ONI_VERIFY_*`, `ONI_UPDATE_*`. A package test sets `ONI_UPDATE_RELEASES_URL=none` to
  stay offline.
- The crash window's render mode, `--crash-dialog-render`: a check mode that draws the shipped
  window code from sample facts and starts no game.

**Builds.** The host's build builds the hooks against its own output and copies the DLL beside
the player, in `dotnet build` and `dotnet publish` alike. So `check.sh`, runq jobs, e2e,
`sandbox-check-*`, `check-native-crash*.sh` and the CI workflows that build the host all run with
them. `-p:MoonoTestHooks=false`, or `MOONO_TEST_HOOKS=0` in the environment, leaves them out and
deletes a copy an earlier build left. `scripts/release.sh` sets `MOONO_TEST_HOOKS=0`, and so do
`build.sh` and `build.ps1`. The same switch builds the native executables with
`MOONO_NO_TEST_HOOKS` (`build-linux.sh`, `build-mac.sh`, `build.cmd`). That define leaves out
`moono_crash_test` and its export, which `--test-native-crash` calls, and the native test
variables: `ONI_TEST_DUMP_NO_READ`, `ONI_TEST_DUMP_ADD_MS`, `ONI_TEST_HANG_DUMP`, `ONI_TEST_WER_POSITIONAL`, `ONI_MOONO_TEST_MACOS_VERSION`,
`ONI_MOONO_TEST_ALERT_SECONDS` and the crash window's `ONI_MOONO_CRASH_OPEN`. It also compiles
the loader mod without `ONI_MOONO_LOADER_TEST_FAILURE`: the Workshop workflow builds it with
`-p:MoonoTestHooks=false`.

The native checks run the test build of the executables, which differs from the release build
only in those `#ifndef MOONO_NO_TEST_HOOKS` blocks. `check-windows-host.py --no-test-hooks` and
`check-linux-host.py --no-test-hooks` check that a release build has no `moono_crash_test`
export.

**The packaging check.** `scripts/check-release-clean.py PACKAGE...` fails a folder or zip
that holds `OniMoono.TestHooks.dll` or `.pdb`. It also fails one with any of these in any
file, as UTF-8 or UTF-16 (native strings, .NET names and string literals): `ONI_TEST_`,
`ONI_TWEAK_TEST_`, `ONI_MOONO_TEST_`, `ONI_MOONO_LOADER_TEST_`, `moono_crash_test`,
`sandbox probe:`, `prefs probe:`, `resolve example.com`. `release.sh` runs it on each archive's
folder, and `workshop.yml` on the Workshop item.

### Game tests in CI

GitHub's runners have no game, so the **Build** workflow's game job runs on a stripped copy of
it. `tools/GameStrip` makes the copy from a Linux install with its DLC content:

```sh
dotnet build tools/GameStrip -c Release
dotnet out/bin/GameStrip/release/GameStrip.dll census GAMEDIR       # what the install streams
dotnet out/bin/GameStrip/release/GameStrip.dll strip GAMEDIR OUT    # the stripped copy
```

The copy keeps every serialized file and header, and the game's assemblies, plugins and
StreamingAssets. It drops:

- The texture and video payloads, which are only ever drawn or played.
- The FMOD banks' sample data (FMOD still loads every event, which plays silently).
- Unity's player and Mono.

Code reads texels only from readable textures, and all of those are stored inline, so they stay.
`OUT/OxygenNotIncluded_Data/moono-stripped.txt` lists what was kept. A U59 copy is about 820 MB,
and 110 MB with zstd. Make a U60 copy with master's tool (a U59 copy with the frozen u59
branch's): the tool reads Unity's type trees for that game update.

The player runs a copy only in no-content mode, `ONI_NO_CONTENT=1`. A dropped texture keeps its
declared size, the GL device draws a 1×1 gray placeholder for it, and a dropped video plays black
for its length. Without the mode, a dropped payload is an error that names the variable, so
normal play never shows a placeholder.

The copies are release assets of the private refs repository, one release per build and
archive hash (tag `game/BUILD-SHA16`, the archive's SHA-256 to 16 digits). Each holds the zstd
archive `oni-BUILD.tar.zst` and its `SHA256SUMS`. `ci/game-content.json` names this branch's tag,
asset, size and SHA-256. The fixture saves come from their own `saves/` releases through
`tests/e2e/fixtures.json`. `scripts/fetch-game-content.py` fetches and checks both with
`gh release download`, which uses `GH_TOKEN` when it is set (as in CI) and your gh login
otherwise.

```sh
scripts/fetch-game-content.py game OUT            # this branch's stripped build into OUT
scripts/fetch-game-content.py saves early-base    # fixtures, through scripts/fixtures.py's cache
scripts/ci-game-tests.sh push OUT                 # what the game job runs (QA_U57_STEAM, E2E_ONIMCP)
```

`scripts/ci-game-tests.sh` runs a list:

- **push** (every push to master, about 15 minutes): `check-tweaks.sh` against the game's
  assemblies, the unit tests that need the game (the no-game unit test job skips them), and
  `ci/game-tests/push.txt`. That list holds load, simulate, save and reload runs on early-base
  (headless) and a Spaced Out colony with rockets (under Xvfb), a verify run with every tweak (zero
  wrong answers, read by `qa-tools.py verify`), and `exact-worldgen` under Xvfb.
- **nightly** (the **Game tests (nightly)** workflow, on master):
  `ci/game-tests/nightly.txt`, which holds UI specs that check their own expectations and dumps,
  mod loading with our own test mods, and a ten-minute verify run on a mid-game colony.

The verify runs set only the verify modes that check without drawing, which a headless player (no
GL device, as in the push run) reports: `ONI_TWEAK_VERIFY`'s game tweaks,
`ONI_VERIFY_FETCH_BY_CELL`, `_CANVAS_CULL`, `_CANVAS_PRODUCTS`, `_COMPONENT_LAYOUTS`,
`_RAW_LOADS` and `_TEXT_SCALES`. `ci/game-tests/verify/SPEC.txt` lists the checks each run must report. A check
that reports nothing fails the run, as a wrong answer does: silence is not zero wrong.

CI does not cover the modes that need drawing, input or a GPU: `ONI_VERIFY_CANVAS_SKIPS`,
`_RAYCAST_CACHE`, `_CULL_CACHE`, `_MESH_REUSE`, `_TEXEL_COPIES`, `_PARTIAL_UPLOADS`,
`_PARALLEL_DRAWS`, `_BINDLESS`, `_PASS_STATES`, `_PROPERTY_SHEETS` and `_VK_DRAWS`. Headless,
these report nothing or check nothing; run them with `scripts/qa.sh verify` on a real display.
Nor does it cover `ONI_BUNDLE_BLOCKS_VERIFY`: a stripped copy's bundles are not read by blocks,
so it checks nothing.

Each run is checked against its log-signature budget, `ci/game-tests/budget/BUILD.txt`: a run
fails on an error or exception the budget lacks. `E2E_NO_SHOTS=1` keeps specs from taking
screenshots, and no spec compares pixels. OniMcp is built fresh for each run by
`scripts/onimcp.py`, against the copy and from its author's repository, with Jlib, the PLib fork
it loads beside it, as in a local build.

oni-moono is public, so the job:

- reads the refs repository only with a short-lived token of the GitHub App
  oni-moono-refs-reader (read-only Contents on that repository alone; `REFS_APP_ID` and the
  secret `REFS_APP_KEY`, docs/RELEASES.md), and skips itself in any run without the key, such as
  a fork's;
- caches no game files, saves or OniMcp builds, and fetches them fresh every run;
- uploads no game files, saves, screenshots, UI dumps or logs as artifacts, and prints verdicts
  and short report lines only.

Keep it that way.

To refresh a copy after a game update:

1. Strip it.
2. Archive it with
   `tar --sort=name --mtime=@0 --owner=0 --group=0 --numeric-owner --transform s,^DIR,BUILD, -cf - DIR | zstd -19`.
3. Upload it as release `game/BUILD-SHA16` of the refs repository, with its `SHA256SUMS`:
   `gh release create game/BUILD-SHA16 -R tigin-backwards/oni-moono-refs --latest=false oni-BUILD.tar.zst SHA256SUMS`.
4. Point `ci/game-content.json` at the tag, with the archive's size and SHA-256.

### The Mac build in CI

The **macOS** workflow (`.github/workflows/macos.yml`, macos-latest, arm64) publishes the host
for osx-arm64 and runs the unit tests as the Linux job does. Its second job fetches the Mac
build's private data, named by `ci/game-content.json`'s `macos` entry: both are assets of one
refs release, `game/BUILD-mac-SHA16` (the bundle archive's hash).

- **The stripped bundle**, `oni-BUILD-mac.tar.zst`: `GameStrip strip …/OxygenNotIncluded.app OUT`
  writes `OUT/OxygenNotIncluded.app` (its Info.plist, Resources with the data stripped as above,
  and PlugIns whole; no Unity player, Mono or bundle signature). The job checks the host's
  P/Invokes against its plugins' arm64 slices (`--check-natives --native-arch arm64`).
  `scripts/fetch-game-content.py game OUT --platform macos` unpacks it as
  `OUT/OxygenNotIncluded.app`.
- **The shader pack**, `shaders-BUILD-mac.pack`: `ShaderSurvey pack DATADIR OUT` keeps every
  Shader object of the data folder and its bundles as stored (each platform's programs,
  parameter blobs and pass state). ShaderSurvey's other modes take a pack in place of a data
  folder. The job runs `tools/MetalCheck run PACK --bundles`: every Metal program compiled on
  the runner's device and each pass's pipelines built. `MetalCheck plan PACK` shows the same
  work on any OS. `scripts/fetch-game-content.py shaders OUT` fetches it.

A third job runs the player headless on the stripped bundle (`scripts/headless-smoke.py`, which
also runs on Linux): the osx-arm64 player, E2eDriver built against the bundle's own assemblies,
and the DLC-owning Steam double built for macOS (`tools/SteamStub/build.sh --dlc`, an arm64
dylib from clang). It goes from the main menu through New Game, a coordinate typed in and
worldgen to the Duplicant selection, then resumes the early-base fixture with the game's
`devQuitAfterLoadingSave`, and fails on an exception or error signature outside the build's
budget. It prints whether worldgen drew exact-worldgen's maps, but never fails on it. By hand:

```sh
scripts/headless-smoke.py --player PLAYER --game GAME --steam "$(tools/SteamStub/build.sh --dlc)" \
    --driver out/bin/E2eDriver/release --save tests/e2e/fixtures/early-base.sav --out out/smoke
```

GAME must be a copy of the install: the load stage writes `settings.yml` into it.

To refresh them, strip the `.app` into a folder named `BUILD-mac`, archive that folder as above
(no `--transform`), pack the shaders, and upload both with one `SHA256SUMS` as release
`game/BUILD-mac-SHA16`.

**Klei's own Mac player** runs in `.github/workflows/macos-original.yml` from a third copy, the
`player` entry: `GameStrip strip-player …/OxygenNotIncluded.app OUT` keeps the Unity player, Mono,
plugins and every texture and video, and drops only the banks' samples and the bundle signature
(release `game/BUILD-mac-player-SHA16`, asset `oni-BUILD-mac-player.tar.zst`, archived and
uploaded as above). `scripts/fetch-game-content.py player OUT` unpacks it as
`OUT/OxygenNotIncluded.app`; `scripts/mac-original.py prepare --app APP --steam LIB` puts the Steam
double in its `steam_api.bundle` and signs it again ad hoc, and `mac-original.py run` drives the
original and ours through E2eDriver and compares their folders, PlayerPrefs, SystemInfo, worldgen
and Metal captures (docs/research/macos-metal.md §11). It uses the runner's own home, so it
refuses to run outside CI without `--scratch-mac`. Drawn with every texture on the runner's Metal
device either player loses the runner; the captures run on the player bundle with the stripped
bundle's data.

## Slow C#

The build fails on C# that is slow or allocates for no reason, in all code under `src/`:

| Rule | What it finds | Instead |
| --- | --- | --- |
| MOONO010 | a LINQ call or query | a loop |
| MOONO011 | `foreach` over an interface (`IEnumerable<T>`, `IReadOnlyList<T>`, …) | take the `List`, array, set or span itself, or index it |
| MOONO012 | `Regex.IsMatch` and the other static calls, and a `new Regex` that isn't kept | a `static readonly Regex` |
| .NET's CA18xx | calls with a faster form that does the same (the list is in `.editorconfig`) | the form the message names |

The first three are `SpeedAnalyzer` in `src/OniMoono.Analyzers`. They leave alone what runs once by its
form: static constructors and static fields' initializers, Harmony transpilers, and the building of
an exception that is thrown.

Other code that runs once (at start-up, for each shader or file), or only when someone asks for it,
says so:

```csharp
[RunsRarely("at start-up")]
static string Describe() => string.Join(", ", names.Select(n => n.Trim()));
```

It goes on a method, a property or a type, and the text says when the code runs. It is not for code
that only seems cheap: what a frame or a game tick can reach again and again writes the loop.

The three rules are off for whole folders that don't run while the game plays: the launcher, the installer,
the sandbox's set-up, the test hooks and the loader mod (`.editorconfig`).

The build does not look for closures, boxing or strings, which most code that logs or sets something
up has. The nightly game tests catch those where they matter: they fail when a paused frame
allocates more than the last release's (docs/PERFORMANCE.md, "Perf gates in the nightly").

## The OniMoono rename

The internals were renamed from OniBrutal to OniMoono. `scripts/rename-internals.py` does that
rename and is idempotent: run it on a branch from before the rename before merging or rebasing it
onto master. `--dry-run` shows what it would change, and `--audit` lists what still names the old
one and fails on anything not kept on purpose (the lock folder, the Windows staging folder, the
code that recognizes older players).

## Known differences

[ARCHITECTURE.md](ARCHITECTURE.md) §2.1 lists where Mono and .NET, or Unity's player and ours,
differ in ways game or mod code notices (D1–D58), each with how the host resolves it or why it is
kept. The host:

- Patches a few game methods (D1, D3, D11, D26).
- Rewrites game and mod IL as it loads where it depends on Mono (D29–D31 and D47 for both; mods'
  alone in D22, D23, D27, D28, D32, D40, D42, D50, D51, D57 and D58).
- Adjusts the game's Harmony where patches would run differently (D12–D14, D17–D21, D33, D34,
  D43).

Float arithmetic in game code rounds as .NET does, not as Unity's Mono (D25), except in
worldgen under the `exact-worldgen` tweak. The engine's own math follows the original bit for
bit where that was measured.

## README translations

`README.CODE.md` are translations of `README.md`; the docs stay English. A change to
`README.md` updates every translation in the same commit, as a string change updates the
`.po` files. Each translation's first line names the `README.md` it was translated from, by
its git blob (`git hash-object README.md`):

```text
<!-- translated from README.md blob SHA -->
```

`scripts/lint.sh` (and so `scripts/check.sh` and CI) fails while any translation names
another blob, and lists them; `git cat-file -p SHA | diff -u - README.md` shows what changed
since. In-page links point to the translated heading's anchor.

## Documents

- `docs/PLAN.md`: milestones, their exit criteria, and current status
- `docs/ARCHITECTURE.md`: how the pieces fit together, and the deviations
- `docs/PARITY.md`: what has been compared against the original player, and how
- `docs/PERFORMANCE.md`: where the frame time goes, and what each change bought
- `docs/TWEAKS.md`: the game tweaks and their options
- `docs/tweaks/`: how a tweak is written, checked and translated, and each tweak's design notes
- `docs/MOD_COMPATIBILITY.md`: which Workshop mods work, generated by `scripts/modtable.py`
- `docs/ENGINE-CONVENTIONS.md`: coding rules for the engine
- `docs/LICENSING.md`: what we redistribute, and what we rely on the game install for
- `docs/GAME-UPDATES.md`: checks to run again when the game updates, and where the decompiled
  game's history is (oni-archives)
- `docs/research/`: the studies behind decisions; they cite game code as `docs/GAME-UPDATES.md`
  ("Citing game code") says
- `tests/e2e/README.md`: end-to-end specs, how they run, and the mod batch workflow
- `tools/UnityProbe`: a mod that records how the original player behaves, so the same scenarios
  can be compared in both players
