# Performance

How fast Moono runs against the original game, why, and what's still in the way. Four
colonies stress it differently, so each has its own case study:
- **U57**, late game, held back by the game's own logic (this document);
- **2minnow**, mid game, where more of the frame is drawing
  ([PERFORMANCE_CASE_STUDY_2.md](PERFORMANCE_CASE_STUDY_2.md));
- **Gluttony**, very late game with 67 Duplicants, where the simulation's many small updates
  take most of the frame ([PERFORMANCE_CASE_STUDY_3.md](PERFORMANCE_CASE_STUDY_3.md));
- **a heavily modded colony** with 139 mods, where two mods cost more than the colony itself
  ([PERFORMANCE_CASE_STUDY_4.md](PERFORMANCE_CASE_STUDY_4.md)).

Other test colonies named in the tables below:
- **c100**, a 200-Duplicant colony;
- **DeCrew**, a late-game base-game colony (cycle 17,600+, 15 Duplicants);
- **soggy lab 2**, a large colony from a player's report, played with their mods.

The raw working notes, dead ends included, are in
[research/u57-frame-inventory.md](research/u57-frame-inventory.md).

## How it's measured

**The machine.** Native Windows 11: a Ryzen 7 9800X3D (8 cores, 16 threads), an RTX 3090 with
NVIDIA's own OpenGL driver.

**The players.** Both load the same save at 1280×720, windowed, with the same probe mod
(`tools/PerfProbe`) holding speed 3 and logging the frame rate every 600 frames. The probe also
turns vsync off and keeps the game from sleeping when its window loses focus (the game slows
itself down then), the same in both players. The original runs as an isolated copy of the
installed game. Neither touches the user's own saves or Steam account.

**The tables' figures** are from 2026-11-13: releases v2026.11.13.02 (master 01c5dc35) on the
game's U59 build 744825 and v2026.11.13.03 (u60 77a54e7b) on U60 build 763023, with every DLC,
each against the original of the same build measured the same day.

- **A launch** is the second in a fresh run home (a warm-up launch to the main menu first),
  unfocused on the second monitor at High priority. It has no autosaves and the colony's victory
  sequence held off (PerfProbe's `noautosave.txt` and `novictory.txt`), and each frame's time
  is logged (`frametimes.txt`).
- **Windows.** Moono runs 9 windows of 600 frames, the first 3 left out (warm-up). The original
  runs windows of 200 frames for up to 240 s, the first 2 left out.
- **Figures.** A launch's frame rate is the mean of its kept windows, and p50 and p99 are over
  all their frames.
- **Launches.** A configuration ran once or twice. A cell with a range is the median of two
  launches with both, a cell without is one launch.
- **Spread.** Runs on a desktop move when something else wakes up. On 2026-11-13 two launches of
  one configuration differed by up to 43%.
- **"Default tweaks"** is what a player gets with no settings changed ([TWEAKS.md](TWEAKS.md)).
  **"Every tweak"** is `--game-tweak all`, which adds `fetch-by-cell`, `off-screen-conveyors`,
  `sim-step-pace`, `brain-rate` and `off-world-fallers`.
- **No frame stats.** The launches ran without `--frame-stats`, whose timing patches cost up to
  about 15% of the frame rate with every tweak.
- Nothing records the screen during these runs.

The full method, every launch and the controls are in
[research/reprofile-2026-11-13.md](research/reprofile-2026-11-13.md).

**The rows kept from 2026-11-06** (release v2026.11.06.01, master 4f383caa, U59) ran three
launches each, with 15 windows of 600 frames and then three autosaves, the victory sequence left
on, and the working set sampled every second. The original's figures there are from 2026-10-22.
The breakdown in [Where a frame goes now](#where-a-frame-goes-now) and the tweaks' leave-one-out
figures are also from 2026-11-06.

**Earlier numbers** were taken on Linux under WSL2, where OpenGL goes through Mesa's Direct3D 12
backend. That layer makes some driver calls far more expensive than on a native driver (a small
texture upload cost about 75 µs there against about 2.5 µs on Windows), and the game's code
also ran about half as fast. The case studies' deep dives that still come from Linux say so.

## Frame stats in a player's log

A player who reports slowness can turn on **Frame stats in the log** (Moono Tweaks, General) or
start with `--frame-stats`. Player.log then gets:

- **Every 60 frames:** the frame's phases (`frame stats`), the device's counts (`frame counts`:
  the GL thread's time, draws, uploads, the presenter's time per picture) and any frame over
  250 ms (`slow frame`; `ONI_SLOW_FRAME_MS` sets the limit). A slow frame gives its phases, the
  main thread's JIT time, the GC's pauses and the bytes all threads allocated in it.
- **Every 600 frames:** the scripts' update times (`script time`, the 25 slowest;
  `ONI_SCRIPT_TIME_COUNT` sets how many), memory (`memory:`: the
  working set and its peak, the managed heap, collections; `video memory:`), and the lines
  listed below.
- **`video memory:`** also at the main menu, after each scene load and after
  `Resources.UnloadUnusedAssets`
  ([research/vram-startup.md](research/vram-startup.md)). It gives:
  - The driver's free memory (on OpenGL with NVIDIA, the evictions since the device started and
    those the whole system saw).
  - The device memory asked for by kind (textures by format, render target color, depth and
    multisampled surfaces, mesh and stream buffers; on Vulkan at VMA's sizes, with the staging,
    stream and uniform chunks), with each kind's peak since the last line.
  - The CPU memory uploads go through (pooled texel copies, texels read ahead of background
    uploads, all texel memory).
  - The engine's live textures.
  - On Windows, the process's local and non-local video memory as Windows counts it, and its
    local budget: past the budget, Windows moves allocations into system memory.

The 600-frame lines, all in ms a frame over the window unless they say otherwise:

- `game speed`: the speed setting, game seconds a real second (what the game asked for, and what
  it got), the sim's 200 ms steps and its calls a frame, how many frames hit the game's limit of
  200 ms of game time a frame (above it the game slows down rather than step more), and how
  many were paused.
- `sim`: `Game.SimEveryTick`, `UnsafeSim200ms` and `StepTheSim`, each split into time inside
  SimDLL (the native simulation) and the managed rest, then all of the main thread's SimDLL
  calls and their count.
- `game update`: the state machine buckets by update rate (render every tick, render 200 ms and
  1000 ms, sim every tick, 33 ms, 200 ms, 1000 ms and 4000 ms; `BrainScheduler` runs inside
  render every tick), brains, cell info, nav grids, path probes, anim events and the game's
  jobs, with calls a frame, and how long the main thread waited for the job workers.
- `main thread waits`: for the device to take the next frame (the previous one still drawing),
  for results from it (read-backs, diagnostics), for last frame's texel copies; the device
  thread waiting for the presenter; GC pauses and collections in the window (with the longest
  pause seen, of the last collection at each frame's end, and the most a frame was paused in
  all), allocation, JIT
  time on all threads, lock contentions and the thread pool (threads, queued items).
- `machine`: the process's CPU in cores and the main thread's share of the time, page faults
  (hard faults: the process's on Linux, the system's disk reads for them on Windows), available
  RAM and commit, and where the system offers them: AC or battery, battery saver, the power
  plan and mode (Windows) or platform profile and governor (Linux), and the CPU clock against
  its rated one. Windows often reports the rated clock as the current one; a `limit` below it
  means the CPU is held back.

How it is timed:

- Patches made at start-up, only with frame stats on, time the game's parts (a prefix first and
  a postfix last, so mods' patches of a method count in its time).
- SimDLL's time is that of the game's calls of its P/Invokes (the sim's messages, among them
  the step itself, and the conduit temperature update), timed at each call site in Sim,
  SimMessages and ConduitTemperatureManager.
- With frame stats off none of it is installed or counted.
- The patches cost frame rate where the frame is short. On Windows (2026-11-06) U57 ran at
  129 fps with every tweak and frame stats on, against 144 with them off, and at 47 against 51
  with no tweaks. With the default tweaks the two were within the runs' spread (91 and 90).
  2minnow lost 6–7% in each.
- Until 2026-11-15 frame stats also turned `fast-anim-events` off (its check took the timing
  patches for a mod's), so those figures with tweaks and frame stats on were measured without
  that tweak. With that fixed, one pair on Windows on 2026-11-15 (a late-game colony, default
  tweaks, speed 3, one launch each, `fast-anim-events` on in both): 76.5 fps with frame stats
  off and 91.4 with them on. The launch without them had two slow windows, and launches differ
  by more than that, so this one pair shows no cost.

Two settings for test runs go with frame stats:
- `ONI_BUCKET_PROFILE=1`: the state machine buckets' loop runs with each bucket timed (the same
  calls in the same order), and each 600-frame window adds `bucket profile` lines: the 40
  costliest update kinds, each with its rate, ms a frame, calls a frame, entries a call, µs an
  entry, the bucket's name, its data type and the callback or updater it runs.
- `ONI_FRAME_STATS_AB=TYPE, ASSEMBLY FIELD`: a static bool (a tweak's `Bypass`, such as
  `OniMoono.GameTweaks.FastSmiLookups, OniMoono.GameTweaks Bypass`) flipped after every 600-frame
  window, whose lines end with `frame stats ab: FIELD=VALUE` for the value it ran with: a change
  and itself switched off, alternating in one run.

The tweaks' other settings for measurements and test runs (environment variables, read at
start-up; none is needed to play):
- `ONI_TWEAK_VERIFY=1`: every tweak's verify mode ([tweaks/README.md](tweaks/README.md#how-exactly-the-same-is-checked)).
  `ONI_VERIFY_FETCH_BY_CELL=1` turns on one tweak's alone.
- `ONI_RENDER_TIMING=1`: every 600 frames, the main thread's time in rendering and its draw
  queues (`render timing`), and the render phase split into its parts with their counts, each
  camera's time and the canvas update's parts (`render split`;
  [research/main-thread-rendering.md](research/main-thread-rendering.md)).
- `ONI_TWEAK_TIMING=1`: `fast-anim-batches` and `fast-symbol-overrides` log their time a frame
  every 600 frames, and their sampled checks' time.
- `ONI_TWEAK_SAMPLE_VERIFY=0`: `fast-anim-batches` and `fast-symbol-overrides` make no sampled
  checks ([tweaks/README.md](tweaks/README.md#sampled-checks); on by default).
- `ONI_FAST_ANIM_BATCHES_SERIAL=1`: `fast-anim-batches` leaves every write to the game's loop.
- `ONI_CULL_ANIM_BATCHES_BYPASS=1`: `cull-anim-batches` draws every batch without a box, as the
  game does (its A/B switch).
- `ONI_SYMBOL_PLANS=0`: `fast-symbol-overrides` only skips unchanged writes, and keeps no
  applications.
- `ONI_FETCH_STATS=1`: `FETCHSTATS` lines every 600 frames with the fetch update's time on the
  main thread and on the workers, with `fetch-by-cell` on or off.
- `ONI_PROBE_STATS=FILE`: a line every 5 s with the path probes' count and CPU time and the
  process's CPU and memory. `ONI_PROBE_DIGEST=FILE`: a line for each probe result taken, with
  digests of its reachable cells and costs. `ONI_PROBE_REPAIR_OFF=1`: the game's probes, with
  only those two. `ONI_PROBE_REPAIR_SWITCH=FILE`: `path-probe-repair` repairs nothing while the
  file reads `off`.
- `ONI_NAVLINKS_DUMP=DIR`: each nav grid's links after a load, one file a grid, with
  `compact-nav-links` on or off (for comparing the two).
- `ONI_PIPE_REBUILD_STATS=1`: `fast-pipe-rebuilds` logs its counts every 200 rebuilds.
  `ONI_VERIFY_PIPE_NETWORK_STATUS=1` turns on its verify mode alone.
- `ONI_SOUND_PILE_LIMIT=N`: `fix-sound-piles`' copies of a sound a tile a frame (3).
- `ONI_TWEAK_TEST_*` and `ONI_TWEAK_DESCRIBE` are described in ARCHITECTURE.md;
  `ONI_MOD_OVERLAPS_IGNORE` (test mods' Harmony IDs, left out of the mod-overlap check) is set by
  `scripts/e2e.py`.

## Perf spread on CI's runners

The **Perf spread** workflow (`.github/workflows/perf-spread.yml`, by hand only) measures how
steady GitHub's runners are, before any perf number goes into the nightly.

- **Jobs.** Each of its three jobs builds the last release (A) and the commit (B) against the
  stripped game. It launches each once to warm up, then A and B in turn, five times each, on the
  same save (early-base by default) under Xvfb with Mesa's software renderer, at 960x540. That
  renderer is slow: early-base runs at about 6 fps, 2minnow at about 1.
- **A launch** (`scripts/perf-spread.py run`) holds the colony paused for three windows of 300
  frames (PerfProbe's `pausefirst.txt` and `window.txt`), then runs it at speed 3 for four, with
  `alloc.txt`, `sites.txt` and `--frame-stats`. It stops after 14 minutes with what it has, and
  a launch that falls short prints its last error lines. The first window of each phase is left
  out. Each launch's `result.json` is kept as it ends, so a job cut short still has a summary.
- **Arguments.** `args` and `b_args` add player arguments to both or to B alone (a tweak the
  release lacks can only be named for B).
- **Results.** The job summary and the artifact give, for each label, the spread of the counts
  (allocations per frame paused and per game second running, by update section too, collections,
  draws, texture uploads). For each A/B pair they give the ratio of the medians of main-thread
  ms a frame and the sim's ms a frame, with the runner's CPU model.
- **Frame times.** The times table also has the median frame, the p99 frame and the 1% low
  (1,000 / the p99 frame, in fps), taken over every frame of a launch's measured running windows
  (PerfProbe's `frametimes.txt`); see
  [research/one-percent-lows.md](research/one-percent-lows.md).
- `scripts/perf-spread.py jobs` sets several jobs' summaries side by side.

## Perf gates in the nightly

The **Game tests (nightly)** workflow's second job calls Perf spread for one runner: the branch's
last release (A) and the commit (B), three pairs in turn on early-base, in about an hour, with
`scripts/perf-spread.py gate` on its summary. The gates come from the spread measured on three
runner machines (2026-11-13; above): what was exactly steady fails the job when B rises above A,
what moved by a few percent between launches has a tolerance, and the times only warn.

- Fails the job: the paused colony's draws a frame and every collection count (gen0, gen1 and
  gen2, paused and running) higher than A's; paused allocations a frame more than 5% over A's,
  and each paused update section over 200 B a frame by more than 5% (or by more than A's own
  launches spread, when that is wider); running draws a frame more than 3% over A's; a launch
  of B that did not finish (a crash, a timeout), whatever the launches that did measured.
- Warns: main-thread ms a frame while running, B over A across the interleaved pairs, when it is
  past the larger of 3% and twice the pairs' standard deviation over the square root of their
  number (about 3–6% on these runners).
- Not judged: frame rates and absolute times, which differ by 20–40% between runners (the
  renderer is Mesa's software one), and running allocations, which move by up to a third between
  launches. The p99 frame and the 1% low are reported with B/A and never judged: with three
  running windows of 300 frames, two of them measured, the p99 frame is a launch's sixth-slowest
  of 600, and on the software renderer most of it is the renderer's.

Each run logs the runner's CPU model. A rise against the release that is meant (a new feature
that draws more) fails until the next release becomes A; a fall is noted. When A measures nothing
(a release that does not run on a newer game build), nothing is compared and the job passes with
a note, unless a launch of B did not finish. A launch of A that did not finish is noted.

## Managed allocations against the original

`tools/PerfProbe` with `alloc.txt` logs a `PERF alloc` line after each 600-frame window: running
totals of what the managed heap handed out, so two lines give a span's KB a frame, MB a game
second and MB a real second (powers of 1,000). Both players load the same save with the same probe at speed 3;
`fps.txt` caps the frame rate (vsync off), to measure ours at the original's frame rate, since
fewer frames a game second means less per-frame work in each.

- The original: Boehm's own total, `GC_get_total_bytes`, called in the libmonobdwgc the player
  loaded (both the U59 release build and the U60 development build export it). It counts heap
  bytes as Boehm hands them out, rounded up to its size classes with a byte added for interior
  pointers: the probe's calibration measures a plain object at 32 B, a `byte[100]` at 144 B and a
  `byte[100000]` at 100,048 B. U60's development build also has Unity's "GC Allocated In Frame"
  counter, which comes to about 0.86 of Boehm's total (object sizes, main thread only).
- Ours: .NET's `GC.GetTotalAllocatedBytes(true)` (a plain object is 24 B), with its pause total
  and collection counts. The calibration's objects go into a static field; .NET stack-allocates
  ones that never escape.
- Both: a heap-growth estimate from `Profiler.GetMonoUsedSizeLong` over frames without a
  collection. In ours it lands within 0.3% of .NET's counter; in the original it sees only about
  0.6 of Boehm's total, as Boehm's lazy sweep reuses freed slots without "used" rising, so it is
  not used for the original's figures.

By update section: with `sites.txt` beside `alloc.txt`, PerfProbe's AllocSites brackets the main
update methods (prefix and finalizer) and each state machine bucket (the bucket loop, the same
calls in the same order) and credits the counter's rise to the innermost open section; a
`PERF sites` line after each `PERF alloc` line holds the running totals. The original's counter
is process-wide, ours the main thread's own (`GC.GetAllocatedBytesForCurrentThread`), the rest
of the total being other threads'. By call site and thread (ours only): an EventPipe trace of
the GC's allocation ticks with stacks, converted by `tools/AllocTrace`.

`scripts/alloc-compare.py` runs and reads them (its `--help` has the settings: the game folder,
the Steam double and the original player, from `out/local-tools/qa.env` by default). Linux only,
on Xvfb, through `scripts/contain.sh`; each launch holds the perf queue and a place in the e2e
memory budget. None of it ships: PerfProbe and AllocTrace are built on their own.

```
dotnet build tools/PerfProbe -c Release -p:OniManaged=GAME/OxygenNotIncluded_Data/Managed
dotnet build tools/AllocTrace -c Release        # for --trace
scripts/alloc-compare.py run orig SAVE out/alloc/orig --fps 20 --sites
scripts/alloc-compare.py run ours SAVE out/alloc/ours --fps 20 --sites [--trace --secs 180]
scripts/alloc-compare.py compare out/alloc/orig out/alloc/ours   # sections, Markdown
scripts/alloc-compare.py split out/alloc/ours                    # a --trace run by thread and site
```

The results, by colony, game version and update section, are in
[research/allocations-vs-original.md](research/allocations-vs-original.md).

## The numbers

Measured on 2026-11-13: release v2026.11.13.02 (master 01c5dc35) on the game's U59 build 744825
and v2026.11.13.03 (u60 77a54e7b) on U60 build 763023, each against the original of the same
build, every DLC. A frame-rate cell with a range is the median of two launches with the lower
and higher one; a cell without is one launch. Every launch, the frame times, the memory census,
the allocation tables and the controls are in
[research/reprofile-2026-11-13.md](research/reprofile-2026-11-13.md). Two launches of one Moono
configuration differed by up to 43% that day, so differences under about 30% between Moono rows
are unresolved.

**U57**, a Spaced Out colony with every DLC at cycle 17,077: 24 Duplicants, 1,186 critters, about
62,000 buildings and 90,000 animated objects.

| U59 (744825) | Original | Moono | |
|---|---|---|---|
| Frame rate, default tweaks | about 11.6&nbsp;fps (11.6–11.7) | about 103&nbsp;fps (94.1–112.2) | about 8.9× |
| Frame rate, every tweak | | about 141&nbsp;fps (116.0–165.8) | about 12.1× |
| Frame time, p50 / p99, default tweaks | 76 / 128&nbsp;ms | 9.0 / 23.6&nbsp;ms | |
| Frame time, p50 / p99, every tweak | | 6.3 / 19.8&nbsp;ms | |
| Loading the save | 2&nbsp;min&nbsp;12&nbsp;s – 2&nbsp;min&nbsp;37&nbsp;s | 24&nbsp;s (one launch of four 31&nbsp;s) | about 6× faster |
| Peak working set | 10.7–10.8&nbsp;GB | 13.6–14.4&nbsp;GB | about 1.3× |
| Peak private bytes | 15.4–15.5&nbsp;GB | 14.2–14.8&nbsp;GB | about 0.95× |

| U60 (763023) | Original | Moono | |
|---|---|---|---|
| Frame rate, default tweaks | about 11.2&nbsp;fps | about 98&nbsp;fps (94.8–100.6) | about 8.7× |
| Frame rate, every tweak | | about 154&nbsp;fps (136.1–172.5) | about 13.7× |
| Frame time, p50 / p99, default tweaks | 82 / 139&nbsp;ms | 9.2 / 24.6&nbsp;ms | |
| Frame time, p50 / p99, every tweak | | 5.5 / 19.0&nbsp;ms | |
| Loading the save | 1&nbsp;min&nbsp;21&nbsp;s | 24–25&nbsp;s | about 3.3× faster |
| Peak working set | 14.6&nbsp;GB | 11.4–12.5&nbsp;GB | about 0.8× |
| Peak private bytes | 19.4&nbsp;GB | 12.7–13.8&nbsp;GB | about 0.7× |

**2minnow**, a Spaced Out colony with every DLC at cycle 1,990, with 50 Duplicants.

| U59 (744825) | Original | Moono | |
|---|---|---|---|
| Frame rate, default tweaks | about 27&nbsp;fps (26.4–27.6) | about 99&nbsp;fps (88.0–110.7) | about 3.7× |
| Frame rate, every tweak | | about 112&nbsp;fps (100.8–123.4) | about 4.2× |
| Frame time, p50 / p99, default tweaks | 33 / 57&nbsp;ms | 9.4 / 23.3&nbsp;ms | |
| Frame time, p50 / p99, every tweak | | 8.6 / 17.7&nbsp;ms | |
| Loading the save | 44&nbsp;s | 18–20&nbsp;s | about 2.3× faster |
| Peak working set | 6.8&nbsp;GB | 10.4–10.6&nbsp;GB | about 1.5× |
| Peak private bytes | 11.3&nbsp;GB | 10.6–10.8&nbsp;GB | about 0.95× |

| U60 (763023) | Original | Moono | |
|---|---|---|---|
| Frame rate, default tweaks | about 24.7&nbsp;fps | about 111&nbsp;fps (108.3–113.7) | about 4.5× |
| Frame rate, every tweak | | about 95&nbsp;fps (85.9–103.3) | about 3.8× |
| Frame time, p50 / p99, default tweaks | 39 / 70&nbsp;ms | 8.6 / 17.3&nbsp;ms | |
| Frame time, p50 / p99, every tweak | | 10.3 / 20.4&nbsp;ms | |
| Loading the save | 34&nbsp;s | 18–20&nbsp;s | about 1.8× faster |
| Peak working set | 7.7&nbsp;GB | 8.3–8.5&nbsp;GB | about 1.1× |
| Peak private bytes | 12.2&nbsp;GB | 9.6–9.8&nbsp;GB | about 0.8× |

On 2minnow the every-tweak rows are not resolved from the default ones (on U60 they came out
lower), and its rows are not comparable with 2026-11-06's, which ran with the colony's victory
sequence on.

**The other colonies**: Gluttony (the uncleaned save), c100 and DeCrew. Frame rates in fps, one
launch each but U59's Gluttony (two):

| | Original | Moono, default tweaks | | Moono, every tweak | |
|---|---|---|---|---|---|
| Gluttony, U59 | 6.1 | 28.6 (27.9–29.2) | 4.7× | 48.5 (47.4–49.7) | 8.0× |
| Gluttony, U60 | 4.7 | 28.7 | 6.2× | 52.9 | 11.3× |
| c100, U59 | 22.0 | 126.4 | 5.7× | 188.7 | 8.6× |
| c100, U60 | 18.2 | 117.4 | 6.5× | 172.6 | 9.5× |
| DeCrew, U59 | 31.9 | 177.1 | 5.6× | 206.1 | 6.5× |
| DeCrew, U60 | 25.5 | 157.7 | 6.2× | 195.2 | 7.6× |

Loading is timed as in the original, from the log's first line to the colony (Moono's start-up
included). Memory is the process's, sampled every second through the load and the play, with
default tweaks and every tweak together; these launches make no autosave. In private bytes Moono
is now below the original on both builds; its working set is higher on U59, where the original
keeps several GB committed but not in memory.

Not measured again, from 2026-11-06 (v2026.11.06.01, U59, three launches; the original
2026-10-22), with the colony's autosaves on:

| | Original | Moono | |
|---|---|---|---|
| U57: frame rate, no tweaks | about 11.4&nbsp;fps (11.3–11.5) | about 51&nbsp;fps (47.1–51.7) | about 4.5× |
| U57: autosave freeze, no tweaks | 26.1–26.4&nbsp;s | 7.6–8.2&nbsp;s | about 3.4× shorter |
| U57: autosave freeze, default tweaks | | 2.0–2.4&nbsp;s | about 12× shorter |
| 2minnow: frame rate, no tweaks | about 26&nbsp;fps (25.2–26.3) | about 84&nbsp;fps (77.1–87.2) | about 3.2× |
| 2minnow: autosave freeze, no tweaks | about 5&nbsp;s | 1.5–1.6&nbsp;s | about 3× shorter |
| 2minnow: autosave freeze, default tweaks | | 0.53–0.62&nbsp;s | about 9× shorter |

With no tweaks it's the same game code doing the same work, so those rows are the engine and
runtime alone. The autosave rows time the game's own autosave (what it runs at a cycle's end),
three times in a row, as the longest frame it stalls; the first one in each player is slower (as
code warms up) and is left out.

### What changed since 2026-11-06

The 2026-11-06 tables (v2026.11.06.01 on U59) had U57 at about 90 fps with default tweaks and
144 with every tweak, 2minnow at 133 and 160, and Moono's peak working set on U57 at
16.2–16.8 GB.

- **U57, default tweaks:** 90 → 94–112 fps on U59 (two launches). The 2026-11-06 release,
  launched once on 2026-11-13 the same way, measured 105 fps, so the rise is as much the day and
  the method as the build. **Every tweak:** 144 → 116–166 fps, the two launches on either side
  of the old figure (the old release that day: 124). No regression shows on U57; a change under
  about 30% either way would not.
- **Gluttony** (the uncleaned save, U59): 18.6 → 28–29 fps with default tweaks and 25 → 47–50
  with every tweak, the original unchanged at 6.1. The largest gain of the week; which changes
  made it was not measured.
- **2minnow:** not comparable: 2026-11-06 ran with the colony's victory sequence on, which
  measures about 136 fps with default tweaks on the new release too. Without it, the new
  release measured 88–111 fps (default) and 101–123 (every tweak), and single launches of the
  2026-11-06 release 116 and 156. Not a shown regression at that day's spread, but the one
  colony where the old release came out ahead in every pairing.
- **Memory:** Moono's peak working set on U57 went from 16.2–16.8 GB to 13.6–14.4 GB, and its
  private bytes are now below the original's on both builds (U57 settled: 14.0 against 15.4 GB
  on U59, 13.1 against 18.1 GB on U60).
- **Engine records merged into the facades** (docs/research/facade-merge.md, step 2): scripts
  and plain components have no record of their own any more. On U57 the live heap holds 2.19 M
  objects (8.7%) and 6.45 M references fewer, 126 MB less, which a full collection no longer
  traces; an Instantiate of a 14-script object allocates 23% less (2,480 against 3,232 bytes).
  Steps 3 and 4 merged the GameObject and transform records: 0.33 M objects, 0.99 M references
  and 22 MB fewer on the late-game colony (U59), and transform reads 20–75% faster when their
  objects are out of cache.
- **Frame times** are new: p50 and p99 for every configuration.
- **Opt-in tweaks:** `brain-rate` still makes most of U57's gap between default and every tweak
  (default with it: 142 fps, one launch); `sim-step-pace` gave 159 → 170 fps at speed 1 on U57
  (one pair); `off-world-fallers` still makes Gluttony's gap. `fetch-by-cell` alone measured
  below the default on U57 in its one launch (81 fps), which needs an A/B.
- **Allocations** (Linux, one launch each): at speed 3 Moono hands out less a frame than the
  original on both colonies and both builds (U59: 309 against 429 KB late-game, 105 against 162
  mid-game; U60: 223 against 284, 50 against 59), is level a game second on the late-game
  colony and 1.4–1.9× above it on the mid-game one. U60 is where the tables after allocation
  batch 6 left it, within the runs' spread; U59's mid-game colony went from 182–199 to 105 KB a
  frame since its last table (2026-11-10).
- **On by default since then**, among others: `post-load-gc`, `fast-save-roots`,
  `fast-partitioner-events`, `fast-conduit-sorts`, `shared-duplicates`,
  `compact-report-history`, `lazy-table-refresh` and `loading-animation`.

## Direct3D 11 against Vulkan

The Direct3D 11 renderer (Windows; [research/d3d11-plan.md](research/d3d11-plan.md), "M6") was
measured against Vulkan on 2026-11-25 to decide where auto puts it. Method as [How
it's measured](#how-its-measured), U60 764025 with every DLC, default tweaks: one job per colony
and GPU, a warm-up launch of each renderer, then 5 pairs of launches, Direct3D 11 then Vulkan.
The ratios are Direct3D 11 over Vulkan, each cell's median of its pairs, with the largest
distance of a pair from it. The rule: Direct3D 11 is auto's first choice only if every cell has
an fps ratio of at least 0.98 and a p99 ratio of at most 1.02.

| Colony | GPU | fps, Direct3D 11 / Vulkan | fps ratio | p99 ms, Direct3D 11 / Vulkan | p99 ratio | Cell |
|---|---|---|---|---|---|---|
| late game, Spaced Out, 24 Duplicants | RTX 3090 | 52.9 / 54.7 | 0.995 (±8.5%) | 33.4 / 32.7 | 0.999 (±6.5%) | pass by the medians, spread over ±5% |
| mid game, 50 Duplicants | RTX 3090 | 71.7 / 73.0 | 0.983 (±4.0%) | 20.1 / 19.2 | 1.047 (±17.8%) | fail |
| late game, base game, 15 Duplicants | RTX 3090 | 138.1 / 150.0 | 0.921 (±6.0%) | 15.8 / 14.7 | 1.073 (±3.5%) | fail |
| late game, Spaced Out, 24 Duplicants | Radeon iGPU | 45.4 / 40.2 | 1.130 (±1.2%) | 39.5 / 42.7 | 0.926 (±2.6%) | pass |
| mid game, 50 Duplicants | Radeon iGPU | 40.0 / 32.3 | 1.239 (±8.8%) | 31.9 / 37.4 | 0.863 (±7.8%) | pass by the medians, spread over ±5% |
| late game, base game, 15 Duplicants | Radeon iGPU | 51.8 / 37.9 | 1.368 (±0.4%) | 31.1 / 38.4 | 0.813 (±2.4%) | pass |

- **Result.** Two RTX 3090 cells fail, so Direct3D 11 comes after Vulkan in auto's order on
  Windows, before OpenGL. The rule gives a cell whose pairs spread over ±5% 5 more pairs; those
  were not run, as the two failing cells decide it either way.
- **Integrated GPUs** (decided by the user, 2026-11-25: "If we can detect iGPU (esp since we
  seem to see a lot of Vulkan weirdness with integrated graphics) probably worth defaulting to
  dx for them"): when the GPU Vulkan's choice would draw on (a discrete GPU first, or the
  `--gpu` preference) is an integrated one (VK_PHYSICAL_DEVICE_TYPE_INTEGRATED_GPU), auto tries
  Direct3D 11 first, then Vulkan, then OpenGL. A desktop or laptop with a discrete GPU stays on
  Vulkan first. The evidence is one AMD Radeon iGPU and three colonies; Intel iGPUs are untested
  (their Vulkan driver is already on the deny list below 101.5333).
- **Auto's order on Windows,** then: Vulkan, Direct3D 11, OpenGL; Direct3D 11, Vulkan, OpenGL on
  an integrated GPU. `--renderer d3d11` (or Unity's `-force-d3d11`) chooses Direct3D 11.
- Before these runs the Direct3D 11 renderer copied every texture upload into managed memory
  (about 1.1 GB a second on the late-game colony) and sent whole textures where the other
  renderers send only changed rows; fixing both took that colony from 38 to 51 fps on the RTX
  3090, its p99 from 86 to 34 ms.

## Why the engine alone is faster

Most of it is the runtime. The game's code runs on CoreCLR (.NET 10) instead of Unity's Mono,
with a tiered JIT and profile-guided optimization. Its garbage collector runs in parallel on every
core, its pauses are about a quarter as long, and it's now about 1.4% of a frame.

The rest is the engine itself, profiled on U57 and fixed where the game leans on it hardest
(timed on Linux under WSL2):

| Change | Saved per frame |
|---|---|
| Texture snapshots copied on worker threads (the game re-applies about 20 MB of animation textures every frame) | 2.2 ms |
| Draw queues recorded on worker threads (helpers of the engine's own that sleep between queues), uploads and posting kept in order (`ONI_PARALLEL_DRAWS=0` turns it off) | 1.2 ms (Gluttony 1.8) |
| Component lookups: instances of one prefab share a cached layout, so `GetComponent` goes straight to what it returns instead of testing about 30 components | 1.7 ms |
| The UI walk skips screens hidden by their groups (the game keeps its closed screens active) | 1.3 ms |
| It also skips a hidden screen whose raycasters are all disabled though its group lets raycasts through, as the research screen is hidden (U57: about 6,400 objects a frame) | Windows, U57 with the exact tweaks: post-late 2.3–2.8 → 0.5–0.6 ms, 61–67 → 81–87 fps (objects walked 7,500–7,600 → 1,150–1,300 a frame) |
| Rect masks under closed screens skip their clipping until the screen opens (a table screen, once opened, keeps a mask per row that clipped every frame) | after Consumables, Vitals and Priorities have been opened and closed: 2minnow 6.3 ms, U57 3.1 ms → 0.3–0.4 ms |
| The UI raycast leaves out the graphics under closed screens, which their own raycast would refuse (U57: about 3,700 a frame) | U57 2.0–2.3 → 0.6–0.9 ms, 2minnow 0.9–1.3 → 0.3–0.7 |
| The UI raycast reuses its last pass over a canvas while the pointer and everything the pass reads stay the same (93% of raycasts on a late-game colony with the pointer still) | late-game colony, pointer still: 1.2 → 0.3 ms; no change while it moves |
| Canvas renderers with `cullTransparentMesh` (on for those added at run time) are not batched or drawn while every vertex alpha is below 0.001, as in Unity (Pipe Flow Overlay's hidden icons: 5,744 on one modded colony) | that modded colony: world-canvas draws 1.5 → 0.03 ms, canvas build 2.0 → 1.7 ms, 66 → 84 fps; vanilla unchanged |
| Culling keeps each renderer's world bounds until its transform, mesh or assigned bounds change, and tests them from flat arrays (Fast Track's mesh renderers: about 8,400 visits a frame, 99% from kept bounds) | modded colony with Fast Track's "Use Mesh Renderers" on: renderer culling 3.1 → 0.3 ms, 49 → 60 fps; vanilla unchanged |
| World rotation and scale cached (TextMeshPro reads them for every text, every frame) | 1.1 ms |
| Script dispatch skips removal checks while nothing is being removed | 0.1–0.2 ms |
| A canvas renderer given the same unchanged mesh again keeps its copy: the starmap's ~1,100 UI animations each set their batch's mesh every frame, which was copied and baked anew | U57 with the starmap open: allocations 28 → 0.9 MB a frame, canvas drawing about 10 → 4 ms (profiled on a busy machine) |
| Per-frame engine buffers reused instead of allocated: mesh channel arrays across vertex counts, particle geometry, property block sheets, pass states, upload records, immediate draws (each with a verify mode) | allocations: late-game colony 20.4 → 13.0 MB/s, mid-game 15.2 → 6.9; young collections 1.3 → 0.8 and 1.3 → 0.6 a minute, a gen1 every 3.4 → 5 and 1.8 → 5 minutes (Linux, speed 3, 600 s) |
| Canvas mesh copies and merged canvas batches reuse their arrays once the device has uploaded them; Instantiate and the lifecycle walks keep their maps and lists | allocations: late-game colony 0.38 → 0.25 MB a frame (12.6 → 10.5 MB/s at a higher frame rate), mid-game 8.6 → 6.0 MB/s; young collections 0.7 → 0.6 a minute in both (Linux, speed 3, 600 s) |
| Blits rent their property sheets and a new block's texture store is made at its size; Instantiate copies serialized structs without boxing; a parent's child list grows with spare slots | allocations at those sites: late-game colony 0.71 → 0.20 MB/s, mid-game 0.46 → 0.13; in all, late-game 323 → 285 KB a frame, mid-game 160 → 148 (1.96 → 1.80 MB a game second) (Linux, speed 3, 600 s, a busy machine) |
| The engine's own frame keeps its per-frame buffers (pass copies, render targets, temporary-texture lookups, the canvas render events' handlers); canvas element copies share the arrays released copies give back, and uniform channels one array | allocations: mid-game colony 159 → 109 KB a frame (1.81 → 1.26 MB a game second), canvas rebuilds 17.7 → 3.5 KB a frame; late-game colony at 20 fps 381 → 309 KB a frame (2.46 → 2.06 MB a game second), canvas rebuilds 48.8 → 18.2; a collection fewer in 600 s on both (U59, Linux, speed 3, 600 s) |
| An overlay canvas's draws are put in the order Unity's batcher uses where no pixel changes, so draws of one material and texture merge across elements (`--no-ui-reorder` turns it off) | Load screen, a colony of 715 saves: 5,069 → 76 draws a frame, frame 30–31 → 6–13 ms; the colony list 254 → 80 draws (five pages 896 → 82); in a colony, the research screen 3,817 → 1,080 draws (frame 21.5 → 15.5 ms), a building's details 559 → 294, the build menu 440 → 250, the codex 589 → 270 (every draw of the frame; Linux, Mesa d3d12); the ordering costs 0.05–0.35 ms a frame |
| A layout rebuild's walk stops at inactive rects, below which nothing calculates: a pooled list's hidden rows (a building's Errands tab keeps every row it ever showed) were walked on every layout of the rows in sight | Windows, the Errands tab with 10 errands after one with 7,500 rows: canvas update 24 → 4 ms a frame (#214) |
| Overlay canvas draws wholly off the screen are left out (a Mask's stencil write and pop too), and UI animations, whose program reads no vertex position, are no longer baked again when they move | Windows, a late-game colony with the starmap open and panned: 23.5 → 19.0 ms a frame, draws 2,900 → 1,400, vertices baked 130,000–180,000 → under 4,000 a frame |

Pooling draw records and resolving each material's values once per change also cut allocations
by two thirds.

## System by system, before the tweaks

This profile is from before any game tweaks (2026-10-19, kept as history), on Linux under WSL2
(where the game's code ran about half as fast as on Windows; the proportions are what matter
here): an 82 ms frame (12 fps),
sampled with `perf` over 90 s of play. The game's own code was 71% of the main thread (58 ms), the engine 13% (11 ms),
and native code (memory copies, maths, GC) 7%. The last column is what happened to each system
since.

| System | ms | Objects | Why it costs that | Since |
|---|---|---|---|---|
| Rendering (engine) | 6.3 | ~1,500 draws | recording draws, and copying 20 MB a frame of animation textures the game re-applies | copies moved to worker threads, records pooled |
| Animation updates | 3.2 | 89,794 controllers | advancing each playing animation's frame, every frame | real work, scales with what's on screen |
| Cell-change monitor | 2.8 | ~1,400 moved objects a frame | recomputing each moved object's cell, and the handlers for those entering a new cell | real work, mostly conveyor items (`off-screen-conveyors`) |
| Duplicant and critter brains | 2.7 | 1,186 critters, 24 Duplicants | sensors, fetch updates, food and tree searches | real work; `brain-rate` spreads them out (changes timing; see [The tweaks](#the-tweaks)) |
| Animation events | 2.5 | ~6,450 playing animations | reading every playing animation's controller to find its frame events | `fast-anim-events`: 0.9 ms; 0.67–0.73 ms on 2026-11-06 ([The tweaks](#the-tweaks)) |
| Reachability | 2.5 | ~27,000 workables | every workable re-checked once a game second | `instant-reachability`: under 0.01 ms against the game's polling at 1.03–1.16 ms (2026-11-06, [The tweaks](#the-tweaks)) |
| Sublimation | 2.4 | 2,457 items | every item five times a game second, most of them already blocked | `fast-sublimation`: about 1.0 ms; 0.50–0.57 ms on 2026-11-06 ([The tweaks](#the-tweaks)) |
| UI walk (engine) | 2.4 | ~11,000 UI objects | the game's closed screens stay active, hidden only by their groups | hidden screens skipped: 0.8 ms |
| Plant element absorbers | 1.8 | irrigated plants | the game's event system finding handlers | real work |
| Animation batch uploads | 1.7 | dirty batches | writing per-instance data into batch textures | `fast-symbol-overrides` skips unchanged blocks |
| Workers doing work | 1.6 | 24 Duplicants, 62 remote worker docks | work ticks, splitting element chunks | real work |
| Power | 1.6 | 109 generators | each generator, five times a game second | real work |
| Conveyor rails (sim) | 1.5 | 209 consumers | bridges, consumers, object-layer refreshes | real work |
| Pipes | 1.5 | 821 consumers | consumers, dispensers, bridges | real work |
| Building input checks | 1.4 | 1,918 buildings | power and pipe connections, status items | real work |
| State machine transitions | 1.2 | polled transitions | radiation, fertility and incubation checks | real work |
| Critter temperature | 1.1 | 1,186 critters | each critter's cells checked every tick | real work |
| Conveyor items moving | 1.1 | ~950 items | every item in transit moved along its rail, every frame | `off-screen-conveyors` (changes gameplay; see [The tweaks](#the-tweaks)) |
| Radbolt collisions | 0.9 | **4 radbolts** | each one gathers all 93,840 colliders around it and asks every one whether it's a radbolt | `fast-particle-collision`: 0.44 ms; 0.07–0.09 ms on 2026-11-06 ([The tweaks](#the-tweaks)) |
| Ranch stations | 0.9 | stations × critters | type checks on every ranchable critter | real work |
| UI input | 0.7 | | raycasts on mouse events, mostly against closed screens' graphics | closed screens left out: U57 2.0–2.3 → 0.6–0.9 ms |
| Moving colliders | 0.7 | | partitioner re-inserts | real work |

"Real work" means the time goes to objects that really do need visiting, and nothing exact was
found to skip.

## Where a frame goes now

Main-thread time on Windows at about 129 fps with every tweak, so about 7.7 ms a frame: three U57
launches with every tweak and `--frame-stats` (2026-11-06, taken as the tables' launches were;
frame stats' own patches make them about 10% slower than the tables' 144 fps), each averaged over
its steady 600-frame windows, and the median of the three. All of it comes from `--frame-stats`:
the scripts' own times from the engine timing each script's update, the game's parts inside them
from its `sim` and `game update` lines, the engine's from the frame's phases. A bar under another
is part of it.

![Where a frame goes, as a flame graph](media/frame-flamegraph.svg)

<details>
<summary>The numbers</summary>

Indented rows are part of the row above. `scripts/flamegraph.py` draws the graph from this table.

| Entry point | ms a frame |
|---|---|
| `Game.Update` | 2.87 |
| · `Game.SimEveryTick` | 2.34 |
| · · state machine sim sub-ticks | 1.50 |
| · · `Game.UnsafeSim200ms` | 0.84 |
| · · · `Game.StepTheSim` (0.04 of it in SimDLL) | 0.69 |
| `Game.LateUpdate` | 0.96 |
| · Duplicant and critter brains | 0.43 |
| Rendering (engine) | 0.96 |
| `Global.LateUpdate` (animation updates) | 0.68 |
| UI canvases (engine) | 0.45 |
| `World.LateUpdate` (animation batch uploads) | 0.25 |
| `Global.Update` (animation events) | 0.24 |
| `PropertyTextures.LateUpdate` | 0.13 |

</details>

The rest of the frame is the smaller scripts and the engine's own frame work. Drawing happens on
a separate GL thread, busy about 0.7 ms a frame here. The path prober, which runs on its own
thread, costs the main thread about 0.02 ms a frame to hand out its work. The native simulation
step now costs the main thread little: `StepTheSim` is mostly the game's managed work around it.
(The breakdown before this one, at 79 fps, also timed the fetch updates inside the brains with
PerfProbe's stopwatches; this one leaves them out so the launches that give the frame rates give
the breakdown too.)

About two thirds of what's left is the game's own logic, spread over dozens of systems. Each one
reads thousands of scattered objects, and none takes more than a couple of milliseconds.

## The tweaks

Players turn them on and off on the main menu's Moono Tweaks screen. The default set is every
tweak whose results stay exactly the same (`--game-tweak exact`) and the few behavior-changing
ones marked on by default in [TWEAKS.md](TWEAKS.md); `--game-tweak NAME` names them on the command
line. The last column says whether the game's results stay exactly the same; those that don't
are left out of `--game-tweak exact`.

The measured figures are leave-one-out runs on Linux under WSL2 (2026-11-06, v2026.11.06.01).
That gives the CPU side's direction, not player-facing frame rates.

- **Runs:** U57 at speed 3 with `--game-tweak all` against `--game-tweak all --game-tweak
  -NAME`, three runs of 9,000 frames each, with `--frame-stats` and `ONI_BUCKET_PROFILE=1`,
  interleaved over two lanes and over time (with three or four lanes each run fell to about
  15 fps).
- **Before and after:** "before" is the runs without the tweak, "after" those with every tweak.
  The ranges are the three runs' means over their steady windows, in ms a frame, of the system
  the tweak targets (from the bucket profile or the frame stats line it shows in) and of the
  whole frame.
- **Noise:** these runs ran at 27–32 fps, where the whole frame moves by about ±2.5 ms from run
  to run, so a frame difference under that is noise. `brain-rate` does nothing below 30 fps.
- **Windows:** the tweaks whose effect depends on the frame rate or on what's on screen were
  also measured on Windows the same way, three runs each without frame stats (U57, every tweak:
  143.7–151.4 fps).
- **Older measurements** that still add something, on other colonies or for tweaks these runs
  don't exercise, are in the notes under the tables, with their dates.

### On by default, exact

| Tweak | Measured | Results |
|---|---|---|
| `fast-jobs`<br>worker threads aren't all woken and waited on for every small job (about 14 a frame) | jobs and the wait for workers 5.11–5.43 → 2.45–2.62 ms<br>frame 37.4–41.3 → 32.8–36.1 ms | exact |
| `fast-anim-events`<br>the animation event loop reads a compact copy of each controller | animation events 1.29–1.39 → 0.67–0.73 ms | exact |
| `fast-sublimation`<br>items blocked by full gas cells are skipped in one batched update | sublimation 0.96–1.02 → 0.50–0.57 ms | exact |
| `fast-particle-collision`<br>a radbolt skips the collider gather when no other radbolt is nearby | radbolts 0.27–0.31 → 0.07–0.09 ms | exact |
| `fast-offset-tables`<br>fetch updates recheck only items whose work spots can have changed | Duplicant brains 3.19–3.38 → 2.85–3.04 ms | exact |
| `fast-anim-cleanup`<br>the sweep for destroyed animations skips chunks that can't hold any | animation updates (`Global.LateUpdate`, the sweep inside) 1.86–2.19 → 1.78–1.83 ms | exact |
| `fast-partitioner-cleanup`<br>the spatial index's cleanup looks only at removed entries | the spatial index's cleanup 0.25–0.29 → 0.06 ms<br>Windows, 2026-11-21: its first scan after a load took 1.4 s on a late-game Spaced Out colony and 0.56 s on another (the first frames after unpausing, #105), each dropped handle checked against all dropped before it; 0.15 and 0.11 s since | exact |
| `fast-symbol-overrides`<br>unchanged symbol-override blocks aren't uploaded again | animation batch uploads (`World.LateUpdate`) 1.48–1.52 → 0.90–0.98 ms<br>frame 40.9–44.8 → 32.8–36.1 ms | exact |
| `fast-anim-batches`<br>animation batches are written on worker threads | `World.LateUpdate` 0.96–1.01 → 0.90–0.98 ms | exact |
| `fast-conveyor-paths`<br>the conveyor network's rebuild finds its paths from an index | the load, from the menu to the colony, 28.3–29.0 → 25.4–27.6 s | exact |
| `fast-pipe-rebuilds` (U60)<br>one handler checks the rebuilt kind of pipes instead of every pipe handling every rebuild | a pipe network rebuild 50–66 → 28–41 ms (the handlers 6–10 ms of it)<br>frame unchanged: no rebuild in play without pipe edits | exact |
| `fast-crowding-checks`<br>a critter's crowding count goes on from the cavity's last count when critters were only added since; a critter joining a cavity remakes its room once, and the old room comes off the end of the room list without a walk of every assignment (#202) | Linux, 2026-12-13, a late-game Spaced Out colony with 5,000 critters in one open area, one off/on launch, four tile changes each: the crowding counts in the room prober's refresh 596–1,009 → 1–6 ms, the refresh 687–1,190 → 61–341 ms; pipe changes cost nothing either way<br>the rooms, one launch each way, eight tile and ladder changes: the room updates in the refresh 53–110 → 2–8 ms, the refresh 104–331 → 39–105 ms (a loaded machine: frames of 300–600 ms around it)<br>verify: 0 wrong in 36,865 carried counts; 0 wrong in 90,113 rooms taken off the end and 90,846 assignment walks skipped, with 84,012 first rooms left out | exact |
| `fast-food-search`<br>a critter with no food in reach goes through the items some critter eats, kept for each part of the spatial index until it changes, instead of everything around it (#233) | the search was 400–600 µs on a colony with 9,000 critters, through 3,500–4,200 items, most of them other critters; its saving was lost in the noise of a loaded machine<br>verify: 0 wrong in 49,153 searches | exact |
| `fast-closest-items`<br>a Bionic Duplicant's closest-item scan (power banks, oxygen canisters, gear oil) checks the items pile by pile from a path-cost bound and stops once no pile can beat the best | Windows, 2026-12-16, a late-game Spaced Out colony with 12 Bionic Duplicants and 2,346 loose power banks, one launch, 12 alternating segments: the power bank sensor 1.10 → 0.35 ms an update, about −0.36 ms a frame<br>verify: 0 differed in 8,193 scans | exact |
| `fast-arm-batches`<br>the auto-sweepers' once-a-second job hands out one sweeper a work item instead of 8 | Windows, 2026-12-16, a very late colony with 324 auto-sweepers beside large piles, one launch, 12 alternating segments: the sweepers' update 14.1 → 9.0 ms a run (once a game second), frame rate 22.2 → 23.1 fps (median pair ratio 1.035)<br>verify: every sweeper handed out once in 1,088 runs | exact |
| `fast-errands-tab`<br>a building's Errands tab walks each Duplicant's errand list once a refresh instead of once per errand, and leaves its rows' order alone when the refresh would end with it unchanged | Windows, 2026-12-17, a mid-game Spaced Out colony with 50 Duplicants, a storage bin with queued fetch errands, one launch each (a loaded machine): the tab's update 28.0 → 1.8 ms a frame with 150 errands and 3.1 → 1.2 ms with 10; 15 → 55 fps with 150 errands (the original 4 fps)<br>verify: 0 differed in 1.59 M rows, 0 of 27,928 lists out of order | exact |
| `cull-anim-batches`<br>each animation batch's draw carries a box computed from the bytes its shader reads, and cameras whose view misses it skip it (the batch mesh's bounds are infinite, so every batch in the chunks around the view was drawn) | Windows, 2026-12-17, one launch each, 8 alternating segments of 20 s: the late-game colony 10.28 → 9.79 ms a frame (p50 9.34 → 8.61 ms), about 460 of 690 batch draws skipped; the pile-heavy colony 41.97 → 38.92 ms (p50 40.35 → 37.11 ms), about 1,220 of 1,600 ([research/off-screen-visuals.md](research/off-screen-visuals.md))<br>verify: 0 of 88.5 M quads outside their box, 0 stale in 730,641 boxes | exact |
| `compact-nav-links`<br>the pathfinding grids keep each cell's links packed | managed heap after the windows 8,129–8,337 → 7,891–8,104 MB<br>frame within noise | exact |
| `fast-smi-lookups`<br>state machine lookups (`GetSMI<T>()`) are answered from earlier answers | frame within noise | exact |
| `fast-save-roots`<br>a stored item leaves the save list by a reference search instead of `Equals` on every saved item of its kind | Linux, 2026-11-12, a late-game colony, six off/on pairs in one run: item hand-offs (`Pickupable.OnStore`) −19%, the conveyor rails' update −9%, the 200 ms sim step −3% | exact |
| `fast-partitioner-events`<br>a `Grid.Objects` write on a layer whose entries have no callbacks (every item's) skips the partitioner's walk of the whole node, dropping freed handles as the walk would | Linux, 2026-11-12, prototype, four off/on pairs in one run: the walks' time −86% on a late-game colony, where they are 2.3% of the main thread (−82% and −56% on two smaller colonies, where they are 0.1%)<br>Windows, 2026-11-13, with `fast-conduit-sorts`, four off/on pairs: the conveyor rails' update −22%, the 200 ms sim step −5%, frame rate +2 to +5% | exact |
| `fast-conduit-sorts`<br>the pipe and rail flows' once-a-second updater sort replays its last permutation while the priorities are unchanged | Linux, 2026-11-12: the sort is 35 µs a flow, about 0.1 ms a game second on a late-game colony | exact |
| `fast-overlay-removals`<br>with the Decor overlay open, a stored or removed item leaves the overlay's grid by a reference search instead of `Equals` on every entry | Windows, 2026-11-13, a late-game colony, one off/on pair (the off run had outside load; the census runs agree with it): sim steps over 50 ms with the overlay open 57 → 0 in 36 s, the worst 254 → 23 ms; frames over 50 ms in the 3-minute overlay scenario 214 → 18 | exact |
| `fast-anim-frames`<br>a looping animation's `elapsed % length` takes a remainder computed in doubles instead of the C runtime's `fmodf`, the same bits for every input | a remainder on game-like inputs: Windows 9–10 → 2 ns, M2 12–36 → 2–3 ns<br>Windows, 2026-12-03, the late-game colony (cycle 17,077), speed 3, one launch of 12 alternating segments: main thread 12.67 → 12.74 ms, frame rate within noise; M2, one pair: 54.00 → 54.02 fps ([research/perf-wins.md](research/perf-wins.md#float-remainder-and-conveyor-steps-2026-12-03)) | exact |
| `fast-conveyor-steps`<br>conveyor rendering reads the cell-change monitor once a frame instead of through a locked getter twice an item | Windows, 2026-12-03, the same launch setup: the update phase 5.70 → 5.62 ms, main thread 12.06 → 11.95 ms, frame rate +1.2% (within noise) | exact |
| `trim-anim-lists`<br>the anims' frame and symbol lists are cut to their length once loaded | not measured in these runs (see note) | exact |
| Save tweaks<br>`fast-serialization`, `fast-save-type-checks`, `fast-save-compression`, `no-save-gc`, `background-save` | not measured in these runs (see note) | exact; saves still load in the original |
| `post-load-gc`<br>two young collections at the end of a load, while the game is still paused | Windows, 2026-11-07: the first gen1 in play, a 283–344 ms pause 40–85 s after every load (6 of 6), is gone: no pause over 68 ms in the first 90 s (6 of 6)<br>the load ~0.2–0.25 s longer; steady play and memory unchanged ([research/gc-pauses.md](research/gc-pauses.md)) | exact |

### On by default, changing behavior

| Tweak | Measured | Results |
|---|---|---|
| `path-probe-repair`<br>each Duplicant's last path probe is repaired instead of searched again | the state machines' 200 ms updates 5.51–7.09 → 4.87–5.69 ms<br>frame 36.1–41.1 → 32.8–36.1 ms (+11%)<br>Windows: 115.6–135.7 → 143.7–151.4 fps (+24%), about 1.7 ms a frame | same costs and reachable cells; equal-cost routes may differ |
| `instant-reachability`<br>reachability rechecked only where and when something changed | reachability (`UpdateReachability`, the game's polling) 1.03–1.16 → under 0.01 ms, below the bucket profile's top 40<br>Windows: 131.1–137.6 → 143.7–151.4 fps (+6%), about 0.4 ms a frame | changes timing: answers up to a second sooner |

### Off by default

| Tweak | Measured | Results |
|---|---|---|
| `brain-rate`<br>at most 30 Duplicant and 150 critter brain updates a second of real time; more in a large colony at a high game speed, so every brain gets a turn within 15 game seconds; critters ready to inhale or excrete go first within the cap | brains 2.91–3.06 → 2.85–3.04 ms (does nothing below 30 fps)<br>Windows, with the plain caps, before the floors: 89.6–112.7 → 143.7–151.4 fps (+40%), the frame 9.7 → 6.9 ms (medians); most of it is the Duplicant cap<br>The critter cap's share was not measurable: six alternating Windows launches on the late-game colony at speed 3 gave 99, 118 and 132 fps with it and 106, 121 and 112 without, the ranges overlapping, the same build varying by a third between launches<br>Expected from the turn counts: 214 critter turns a second with the cap against 530–600 without, about 0.1 ms each, so at most 4% of the main thread on that colony (1,070 critters)<br>The floor stops the cap binding from `25 × fps` critters at speed 3 (3,000 at 120 fps): critter-heavy colonies gain nothing from it | changes timing, and when critters act |
| `more-critter-turns`<br>as many critter brain turns a frame as give every critter one within 15 game seconds, the added ones within a tenth of the frame (#233) | costs time: on a colony with 8,900 critters at speed 3, 110 turns a frame (11–15 ms) for 5 (2–3 ms), and a turn for each critter every 16 game seconds for every 350 ([tweaks/more-critter-turns.md](tweaks/more-critter-turns.md)) | critters act sooner in huge colonies |
| `off-screen-conveyors`<br>items on rails off screen are placed when they stop or come into view | animation updates (`Global.LateUpdate`) 2.32–2.50 → 1.78–1.83 ms; the conveyor items' colliders 0.34–0.40 → 0.08 ms<br>frame 36.4–42.2 → 32.8–36.1 ms (+6%)<br>Windows: 126.8–133.6 → 143.7–151.4 fps (+11%), about 0.8 ms a frame | changes positions while off screen |
| `fetch-by-cell`<br>each pile of identical items is checked once in a Duplicant's fetch update, not item by item | Windows, a late-game colony with 33,600 fetchable items in 3,600 piles, 3 alternating launches each, about 30 fetch updates a second: the update 3.1–3.4 → 0.39–0.40 ms of the main thread each, its workers' CPU 6.3–6.8 → 2.1 ms each; frame 9.9–14.3 → 8.2–9.1 ms (71–101 → 110–124 fps)<br>Linux: U57 (21,000 items in 3,900 piles) the update's workers 5.6 → 3.1 ms each, frame unchanged; a mid-game colony (4,400 items in 2,700 piles) unchanged<br>the mirror: about 5.1 MB managed for 33,600 items | the same results but for ties: of identical items in one pile a Duplicant may take another |
| `off-world-fallers`<br>bug fix for items stuck falling below a world; faster only on colonies that have them | no measurable effect on U57 (3 objects landed)<br>frame 34.6–36.0 → 32.8–36.1 ms, within noise<br>Windows: 124.7–138.8 → 143.7–151.4 fps, within the runs' noise | bug fix: such items are landed where they hang |
| `critter-needs-first`<br>a critter ready to inhale its food, to excrete or to attack takes one of the frame's brain turns ahead of the others | adds no turn and no measurable time: it hooks two moments, and tests at most 4 critters that look for a target a frame<br>2,400 critters at 20 and 30 fps: 8 Slicksters went from no excretion in 600 game seconds to 85 and 89; the other critters' turns came 1–3% later. 12 Beetas among 500 critters at speed 3 and 15 fps: 2 stings in 600 game seconds without, 19 with ([research/brain-probes.md](research/brain-probes.md)) | bug fix: gas-eaters in huge colonies keep excreting at low frame rates, and Beetas still attack at speed 3 |

Notes on the rows (more in [TWEAKS.md](TWEAKS.md)):
- `fast-symbol-overrides` also re-applies Duplicants' overrides only where they changed. On c100,
  a 200-Duplicant colony, it took the frame rate from 34.9 and 40.7 to 62.4 and 84.7 fps
  (2026-11-02, Windows, Vulkan).
- `fast-anim-batches` writes each controller's instance and symbol data on workers and the rest
  in the game's order. On Gluttony, a very late colony with 67 Duplicants, it took them from
  1.9–2.0 to 1.5–1.65 ms a frame (2026-10-23, Linux).
- `fast-conveyor-paths`: the rails' network is rebuilt on every rail built, removed or
  reconnected, and at the load. The tweak answers its path searches from an index of the kept
  paths instead of searching every kept path for every path found. On U57 it took a rebuild after an
  edit from 50–510 to 2–14 ms, and the load's from 840–850 to 14 ms (2026-10-25).
- `fast-pipe-rebuilds`: since U60 every gas and liquid pipe handles every pipe network rebuild,
  twice for pipes with Pipe Flow arrows. On a late-game base-game colony with 27,349 pipes
  (13,526 gas, 13,823 liquid) it took a rebuild from 50–66 to 28–41 ms (30 forced rebuilds each
  way), and the rebuild after deconstructing 1,200 liquid pipes at once from 122 to 26 ms. Steady
  play made no rebuild in 330–390 game seconds either way (2026-11-10, Linux).
- `fast-crowding-checks`: a tile, ladder or building that changes a cavity (an open area or
  room) makes the room prober replace it, and each critter that was in it joins the new one and
  recounts its critters and eggs (`OvercrowdingMonitor.Occupancy.Analyze`): N²/2 steps for N
  critters. The original pauses the same way, 0.8–0.9 s for 5,000 critters in one cavity on the
  same colony (#202). Each critter that joins the new cavity also has the room prober remake
  the cavity's room twice (`RoomProber.UpdateRoom`), and each time the old room is found by a
  walk of every room in the world and every assignment (53–110 ms of the refresh). The tweak
  takes the room off the end of the list, skips the walk for a room nothing was ever assigned
  to, and leaves out the first of the two rooms when the cavity has no buildings or plants
  (nothing sees it before the second replaces it). That last part counts on the room-type checks
  only reading, as the game's do; it stands down while a mod patches how room types are set up
  or checked, or brings room types, constraints or checks of its own. What is left (39–105 ms on a loaded machine)
  is each critter's own update: moving between the cavities' lists (the old one's front removal
  is a shift of the rest), its crowding effects and tags, the event that wakes it, and the
  game's flood of the cavity.
- `fast-closest-items`: each Bionic Duplicant's brain update scans every power bank on its worlds
  (`ClosestPickupableSensor<T>.FindClosestPickupable`), checking each one and its path cost. An
  item's work offsets are a subset of its offset table's first offsets, so its cell gives a lower
  bound on its cost; whole piles that cannot beat the best are passed over. On the same colony,
  in the same launch, the frame rate went from 68.5 to 78.7 fps (median pair ratio 1.13), more
  than the time saved explains; take it as noise until repeated. Details:
  [research/bionic-sensors-and-sweepers.md](research/bionic-sensors-and-sweepers.md).
- `fast-arm-batches`: the job ran the sweepers 8 to a work item, and 8 sweepers beside big piles
  held the main thread while the other threads idled. On Linux the same colony's update went
  from 18.3 to 10.7 ms a run. Colonies whose sweepers have little in reach gain little.
- `trim-anim-lists`: the batch groups' frame, frame element and symbol frame lists grew by
  doubling. On U60 with every DLC it cut 5,923 lists, 66.5 MB of unused slots, and c100's live
  managed heap at the load went from 8,251 to 8,186 MB (2026-11-03, Linux).
- `compact-nav-links` keeps the links as compressed rows instead of a fixed row of slots for
  every cell of the map. On soggy lab 2, a large modded colony, the grids' links went from
  2,387.5 to 118.2 MB and on c100 from 670.1 to 55.3 MB; on Windows the managed heap was 2.3 GB
  lower on soggy lab 2 and 0.6 GB on c100, whose load was 7 s shorter, frame rate unchanged
  beyond noise (2026-11-03, U60).
- `fast-smi-lookups` keeps each object's answers until its list of state machines changes. On
  c100 it took sleeping Duplicants' updates from 0.51 to 0.26 ms a frame, frame rate unchanged
  beyond noise (2026-11-03, U60, Windows).
- The save tweaks took U57's autosave freeze from 11.7 to 4.8 s (2026-10-20, Linux).
- The report history's writers (2026-11-13, U60, Windows, one launch before and one after, three
  autosaves each with stage brackets): the late-game colony's save took 2,046 and 2,136 ms of
  the main thread before and 1,099 and 1,064 ms after (the launch's first save 2,636 and
  1,700 ms). `ReportManager`'s object went from 733–846 to 148–159 ms (its notes from 294–304
  to 71–83 ms) and the colony summary's main-thread part from 118–127 to 46–51 ms
  ([compact-report-history.md](tweaks/compact-report-history.md)).
- `instant-reachability` rechecks where a Duplicant's reach, an object's cell or its work spots
  changed, on the frame they changed, with the game's own check.
- `brain-rate` spreads the updates over frames, instead of 1 Duplicant and 5 critter brains
  every rendered frame. Critter turns are about 2% of the main thread at 40–50 fps (Linux) and
  grow with the frame rate, as the game gives 5 a frame.
- `off-world-fallers` speeds up only colonies with objects stuck falling forever. On Gluttony,
  a colony with 17,552 of them (10,317 diamonds and about 7,200 egg shells below two rocket
  interiors, fed by a conveyor chute), the game steps every falling object 30 times a game
  second; the tweak took the gravity step from about 17,570 objects to 33 and the frame rate
  from 18.6 to 25.1 fps (2026-10-22, Windows; see
  [case study 3](PERFORMANCE_CASE_STUDY_3.md#objects-falling-forever)). On a colony without them
  it does nothing for speed.

The bug fixes on by default, `fix-endless-sounds` and `fix-sound-piles`, left U57's frame within
the noise (35.1–36.4 and 34.5–37.0 → 32.8–36.1 ms). On Windows the two tweaks the defaults leave
out that speed U57 up, `brain-rate`'s 2.8 ms and `off-screen-conveyors`' 0.8, over every
tweak's 6.9 ms make 10.5 ms, about 95 fps. That's a rough prediction: the default tweaks
measured 89.7 fps. `off-world-fallers` lands only 3 objects on U57, so it's left out.

The exact tweaks that skip work each have a verify mode, which recomputes whatever was skipped
and counts disagreements. `scripts/qa.sh` runs them all on U57 for at least 10 game minutes,
opening every overlay in turn, and requires zero. `fast-symbol-overrides`' skipped setter calls
need none (they would only write values already there). Its kept override applications have
one.

## Tried and dropped

Measured ideas that didn't pay off, so nobody needs to try them again:
- Caching the whole UI build: it never hit, because the HUD changes every frame.
- Skipping uploads of identical animation frames: not exact (some objects change their data
  without marking it dirty), and no faster anyway.
- Recording immediate draws and command buffers on worker threads: the game changes materials
  between those draws, so each draw's inputs would need copying, which costs about as much as
  it saves. Queued draws have no game code between them and are now recorded on workers (see
  [research/parallel-main-thread.md](research/parallel-main-thread.md)).
- Recording draw queues with `Parallel.For`: on a busy machine the thread pool's workers spin
  for work after each one, taking the cores of the GL thread and the game's job threads. U57
  with 12 of 16 cores busy ran at 14.3 fps against 17.5 serial. Helper threads that sleep give
  19.2.
- Building navigation links on worker threads: exact, but each update is too small (about
  40 µs) for a fork and join to pay.
- Early-outs inside per-item systems like sublimation and sensors: the cost is reaching each
  object at all, not the work after that.
- Equivalents of Fast Track (Peter Han's mod), reviewed option by option: the ones that would
  matter here all change what the game does.
- The other exact levers of oni-perf-mod (2026-10-25; Linux, U57 and 2minnow, stopwatch and
  per-camera times at speed 3), each too cheap here or not exact:
  - Property textures refilled only on a sim tick or a view change: `PropertyTextures.LateUpdate`
    is 0.5–0.9 ms in all, and what it reads also changes between sim ticks (revealed cells,
    lights). The engine already skips uploading rows that did not change.
  - The hover card reused while nothing visible changed: building it is about 0.3 ms
    (`InterfaceTool.LateUpdate` with the card), and it shows live values (a cell's mass and
    temperature) that change in between.
  - The timelapse camera and the sim overlay camera off when unused, the six texture lerpers as
    blits: together under 0.25 ms of the main thread (each lerper 0.01–0.04 ms).
  - Idle workers' and outfits' updates (0.02–0.06 ms), the heat effects' (0.04–0.12 ms, about
    1,300 of them in U57), progress bars (0.02 ms). The pipe contents and per-Duplicant passes
    cached while paused only help a paused game.
  - The liquid and gas networks' flow pass (ConduitFlow's BuildNetworkTask, linear searches over
    each network's edges): every network takes under 0.1 ms on the job threads. A rebuild's
    3–12 ms is the connections pass on the main thread.
  - The load's garbage collections: U57's load pauses for 3.2–3.9 s of its 26–28 s in 34–41
    full collections. A larger gen0 budget (2.0–2.6 s paused) loaded in 27.7–32.0 s and the
    non-concurrent collector in 26.6–26.8 s, no shorter. Holding collections off for the load
    would keep its garbage too (2minnow allocates 12 GB by the time its colony starts).
- Closed screens' game scripts (toggles' and Duplicant portraits' updates): about 0.7 ms a
  frame on 2minnow after three table screens were opened, once their masks and raycasts are
  skipped. Only disabling the game's components (not exact) would remove it.
- The rest of the [performance mods' shortlist](research/perf-mods-inventory.md#shortlist)
  (2026-10-25; Linux, a quiet machine, U57, 2minnow and Gluttony at speed 3 with the exact
  tweaks, PerfProbe's stopwatches; `brain-rate` is the one kept):
  - Switched-off effects left out of the cell-change monitor and the animation updater (ONI
    Perf's `markSkip` and `parkAnims`):
    - **Counted on Gluttony, a frame:** 3,860 `MarkDirty` calls on 726 transforms (a moving one
      is marked about five times). 175 of those have no cell-change or movement handler (134 of
      them switched off), and 15–21 switched-off ones only their animation's movement handler.
    - **The cost:** `CellChangeMonitor.RenderEveryTick` is 2.4 ms there (1.2–1.3 on U57, 0.65 on
      2minnow), mostly the handlers of objects that did change cell.
    - **The monitor half saves nothing.** Skipping the handler-less transforms exactly would
      still have to answer `IsMoving` for them and put them back in the game's order when a
      handler is registered on one (about 54 registrations a frame land on one). Telling them
      apart costs as many lookups at each of the five marks as the skip saves.
    - **The animation half isn't exact.** A switched-off controller that once played keeps its
      movement handler, which puts it on the update list while its Duplicant moves (142 of
      2,700 `UpdateAnim` calls a frame on Gluttony, each returning at once). Leaving it off
      changes the list's swap-removal order, and with it the order other animations' events
      fire.
  - A one-pass irrigation update (Fast Track's FlattenAverages): `IrrigationMonitor.UpdateIrrigation`
    is 0.31 ms a frame on Gluttony (about 275 calls, 1.1 µs each), 0.11–0.12 ms on U57 and
    0.08–0.09 ms on 2minnow. The absorbers' whole update, its storage events included, is 0.9 ms
    on Gluttony. One scan of a planter's one or two items instead of two saves part of that 1 µs.
  - Steam polled less often (ONI Perf's `steamPoll`): `SteamManager.Update` (`SteamAPI.RunCallbacks`)
    takes 0.004 ms and `GameInputManager.Update` (`SteamInput.RunFrame` within) 0.012–0.018 ms
    here, but against the Steam stub. With real Steam on Windows the bound is `Global.Update`'s
    0.3 ms in all, and callbacks run less often would arrive later.
  - The achievement tracker (0.006–0.010 ms a frame), `TrackerTool.Update` (0.04–0.07 ms) and
    `SuitMarker.Update` (0.05–0.10 ms, for 1 checkpoint on U57 and 5 on 2minnow and Gluttony).
  - The colony preview read back asynchronously and encoded in the background (Fast Save's
    Background Save). After U57's autosave (a 3.0–3.2 s frame) the preview takes one frame of
    260–420 ms (the first after the load 6.4 s). Encoding its PNG is 18 ms of that. Nearly all
    the rest is `ReadPixels` waiting for the GL thread to draw the whole colony into the
    preview's target, uploading the animation batches that come into view. A version that read
    the target in the frame's GL work and encoded and wrote the PNG on another thread (the same
    bytes, checked) only moved that wait into the next frame's present.
  - The state-machine restore's type names cached (ONI Perf's `typeNameCache`, `smRestore`):
    profiled through U57's 33 s load, `StateMachineSerializer` is 5% of the main thread's
    samples (about 0.8 s) and `Type.GetType` 1.5% (about 0.26 s).

## Main-thread rendering

[research/main-thread-rendering.md](research/main-thread-rendering.md) splits the main thread's
rendering and the canvas update beside it, and builds fixes for them (2026-11-17):

- **TextMesh Pro's scale check** runs only for texts whose transform, or an ancestor's, changed
  since their scale last settled: 2,000–2,300 calls a frame became 10–40, and the check's time
  went from 0.83 to 0.01 ms a frame (late game) and from 1.84 to 0.06 ms (mid game) on Linux.
  Exact, with a verify mode (`ONI_VERIFY_TEXT_SCALES=1`, 0 wrong on both colonies and on
  Vulkan). The Windows series could not resolve its effect on the frame: the machine slowed
  during the runs, and the expected 0.5 ms is far inside their spread.
- **Queued meshes** (`Graphics.DrawMesh`) are skipped by cameras whose culling mask has none
  of their layers: 9 of 15 cameras, about 7,300 of 12,160 visits a frame on the late-game
  colony. Exact; not timed, as the machines were under heavy load.
- **Reusing last frame's draw values** is exact (0 wrong in 4 million reused draws, OpenGL and
  Vulkan) but reuses only 25–41% of the passes it could, as draw items are pooled by position.
  Not landed.

## What's left

The biggest per-object costs are animation updates, cell-change
handlers, brains, conduits, power and critter temperature, at 1–3 ms each. It's spread thin, and
the time goes to cache misses chasing object references, not to computation.

A spike compared flat arrays against reading the game's objects. Sublimation's
decision dropped from about 400 ns to about 5 ns per item, and a pickupable scan from about
160 ns to about 1 ns. Rewriting the per-item systems that way could save up to about 10 ms of a
70 ms frame (on Linux, before the tweaks). But mods and the UI write the same game state, so it would mean rewriting the game's
systems rather than tweaking them.

## Timelapse snapshots and colony previews (U60)

U60's Timelapser renders its daily snapshot (512×768 by default, up to 8192×12288 in the save
options) and a save's colony preview into a render texture, reads it back with
`AsyncGPUReadback`, copies the pixels in the callback, then encodes and writes the PNG on a task.
In Moono the read-back used to be synchronous: `AsyncGPUReadback.Request` read the target as
floats on the main thread, waiting for the GPU, and the encoder copied the image twice more
before compressing it on one thread. Now the read-back goes with the frame's GPU work (a pixel
buffer and a fence on OpenGL, a host buffer under the frame's fence on Vulkan; a read past 32 MB
is copied on the GPU and read 32 MB a frame), and `EncodeArrayToPNG` reads the game's array where
it is and deflates it in parallel bands (ARCHITECTURE §3.5, PNG encoding).

Measured on an early colony on Linux (WSL, OpenGL through Mesa's D3D12 driver; the original on
the same driver, its frames held to 60 fps), one snapshot after another, 2026-11-11. The hitch is
the capture's longest frame less the median frame before it; memory is the peak over the
capture, above where it started; the first snapshot after the load also pays one-time costs in
every player. Two runs of Moono after the change gave the range shown.

| | Original | Moono before | Moono after |
|---|---|---|---|
| 512×768 snapshot (the first): hitch | 101 ms | 363 ms | 225–232 ms (61–81 ms, below) |
| 2048×3072 snapshot: hitch | 57 ms | 284 ms | 44 ms |
| 2048×3072: peak resident / managed memory | 50 / 29 MB | 160 / 139 MB | 34–69 / 41 MB |
| 8192×12288 snapshot: hitch | 775 ms | 2.8 s | 144–192 ms |
| 8192×12288: peak resident / managed memory | 772 / 433 MB | 1.4 / 1.5 GB | 482–489 / 434 MB |
| 8192×12288: request to file written | 5.3 s | 5.6 s | 2.9 s |
| 1272×808 colony preview: hitch | 37 ms | 136 ms | 58 ms |
| 1472×608 colony preview of a Spaced Out cluster (the first): hitch | 530 ms | 2.2 s | 2.0 s (334–351 ms, below) |

What is left of the 8192×12288 hitch is the frame that renders the image (the GPU copy and the
first band, 150–200 ms of waiting for the GL thread) and the game's own callback, which copies the
403 MB into a managed array on the main thread (85–110 ms, the copy shared between four threads;
the original's takes 376 ms). That array is most of the managed peak, in the original too.

The files are smaller, and decode to the same pixels:

| PNG | Original | Moono before | Moono after | Encode time after (on the task) |
|---|---|---|---|---|
| 512×768 snapshot | 253 KB | 257 KB | 192 KB | 112–114 ms |
| 2048×3072 snapshot | 3.44 MB | 3.29 MB | 2.59 MB | 334–339 ms |
| 8192×12288 snapshot | 42.9 MB | 42.7 MB | 30.6 MB | 2.2–2.3 s |
| 1272×808 colony preview | 1.00 MB | 0.99 MB | 0.77 MB | 183–191 ms |

Level 9 costs time on small images, which are one band and so one thread: 512×768 took 13 ms
to encode before. All of it is on the Timelapser's task, not the main thread (encodes on the main
thread, as U59's, take level 6).

### The first capture after a load

The first snapshot or preview after a load stayed slower than the original's after the read-back
stopped waiting. That was not the read-back, nor program builds (none) or the encoder (on its
task), but the GL thread making, in one frame, everything the capture showed for the first time.
Capturing moves the camera out to the whole world: the game activates every animation batch in
view and writes their data textures, builds the terrain chunks' meshes, and the render draws them
all. The main thread waited for that at the next frame's present. Broken down with
`ONI_GL_BATCH_PROFILE=1` (below; it slows what it times) and `ONI_STARTUP_STATS=1`:

| GL thread, the capture's frame | Early colony, 512×768 snapshot | Spaced Out, 1472×608 preview |
|---|---|---|
| Before: textures made and filled | 57–62 ms (about 110) | 1.1 s (about 2,150; 230 MB of animation batch data) |
| Before: meshes made | 120 ms (2,500, most of them terrain chunks) | 0.36 s (2,600) |
| Before: draws | 21–23 ms (3,890) | 83 ms (6,664) |
| Before: render targets made (the capture's, the post effects') | 14–18 ms | 28 ms |
| Before: read-back started | 11 ms | 11 ms |
| Before: in all | 217–233 ms | 1.65 s |
| After: in all | 37–84 ms: draws, targets, read-back | 0.3–0.4 s: 0.2 s of uploads, the rest as before |

In the Spaced Out preview the frame before the capture's is the game's late update with every
batch active (about 160 ms of the main thread) and the camera's draws (89 ms); the original
spends 260–400 ms there as well. Three changes took the rest apart (each can be turned off for a
comparison):

- Textures and meshes are made ahead of their first draw (`GlAhead`, `ONI_AHEAD_OF_USE=0`): a
  script's new texture's storage when it is created, a mesh's buffers and data at the end of the
  frame that gave it data without drawing it, on the GL thread while it has no frame to execute
  (or for a millisecond before each frame when it never runs out). On Mesa's D3D12 driver making
  a texture takes about 0.4 ms and a mesh about 40 µs. After the early colony's load 9,500 of
  them were made in 0.48–0.55 s of the GL thread, none of it in a frame; after the Spaced Out
  cluster's, 8,400 in 0.63 s. The textures take their video memory at the load rather than at
  first sight (73 MB more in the Spaced Out cluster, which its first preview allocated anyway).
- Mesh buffers up to 64 KB take the dynamic usage hint: on that driver a small static buffer
  took about 0.3 ms to make, a dynamic one 10 µs (1,480 of them in the Spaced Out preview's
  frame, 0.4 s).
- A texture made ahead records its first upload when the script applies it, and once 32 MB of
  uploads are recorded the frame so far goes to the GL thread if it is idle (`ONI_UPLOAD_FLUSH=0`):
  the preview's uploads run during the late update that writes them instead of after the frame.

Measured as above, Moono and the original taking turns, three runs each, 2026-11-11, with other
players running on Windows throughout; Moono before these changes from an earlier round the same
day, run the same way (the original 97–106 ms and 409–438 ms there). The frames are the capture's
two longest:

| | Original | Moono before | Moono after |
|---|---|---|---|
| Early colony, first 512×768 snapshot: hitch | 81–87 ms | 249–259 ms | 61–81 ms |
| its longest frames | 93–100, 57–72 ms | 256–266, 55–56 ms | 66–86, 51–54 ms |
| Spaced Out, first 1472×608 colony preview: hitch | 443–624 ms | 1.74–1.76 s | 334–351 ms |
| its longest frames | 454–642, 255–401 ms | 1.74–1.77 s, 297–349 ms | 340–358, 300–318 ms |
| Median frame before the capture | 10–18 ms | 5–8 ms | 5–7 ms |

The later captures were as before (second 512×768 snapshot 26–29 ms, 1272×808 preview 19–27 ms
of hitch), and so are the files: the Spaced Out preview read back synchronously as well
(TimelapseTimingTestMod's `Verify`) has the same bytes and texels. What is left of that preview
is the game's work in the frame before it, uploads the game applies a second time in the
capture's frame (about 100 ms: a texture the GPU has not finished with waits on that driver), the
6,650 draws, and the preview's target, made in its frame (30–70 ms). Uploading through a
pixel-unpack buffer would take the 230 MB in 210 ms instead of 360 ms, but that path corrupted
textures on Mesa's D3D12 driver in long runs (ARCHITECTURE §3.5), so it is not used.

`ONI_GL_BATCH_PROFILE=1` times each command the GL thread runs and, after a batch of 30 ms or
more, logs where the time went (`gl batch frame F took T ms: ...`): draws, render targets made,
texture uploads by size and format (made or updated), mesh uploads by name, and within them the
driver calls (glTexSubImage2D, glNamedBufferData) and the copies kept for partial uploads.

### Snapshots on Vulkan, on a late-game colony

Measured on Windows (Vulkan, an RTX 3090) on a late-game Spaced Out colony (cycle 17,000, 62,000
buildings, one discovered asteroid) with a player's default tweaks at speed 3, 2026-11-15, one
launch. The snapshots were asked for one after the other while the game ran
(`tools/TimelapseTimingTestMod`); the frames before them took 23–37 ms.

| Snapshot | The capture's frames | Encode, on the task |
|---|---|---|
| 512×768, the first after the load | 97, 354, 410 ms | 102 ms |
| 512×768, the next | 61, 205, 127 ms | 93 ms |
| 8192×12288 | 48, 182, 142 ms, then 345 ms with the callback's copy (69 ms) | 2.8 s |

The first frame reads the screen for the freeze frame and moves the camera out. The second is
the game's late update with the whole colony in view (177 ms in another launch) and the render.
The third waits for the device to draw it (250 ms there). No frame reached half a second, at
the largest size either. A mid-game colony (cycle 2,000, 14,000 buildings) gave 116, 233 and
380 ms for its first snapshot.

On Linux under WSL the only Vulkan device is Mesa's software rasterizer (lavapipe), which
`--renderer auto` refuses. With `--renderer vulkan` the late-game colony runs at 195 ms a frame
there, and its 512×768 snapshot has a frame of 3.9 s, 3.7 s of it waiting for the device. An
early colony's 8192×12288 snapshot took 10 s the same way (2026-11-14). Those are the
rasterizer's times, not a GPU's.

In the late game a snapshot comes every tenth cycle, of the starting asteroid only: the
Timelapser's rule past its list of cycles (to 500) holds only for an asteroid discovered at the
start. Before that, each discovered asteroid has its snapshot days, and those that fall on
the same day are taken one after the other, two frames each.

## Long-list screens (U60)

The management screens that list every Duplicant (Vitals, Consumables, Priorities, Schedule,
Skills) and the other long lists (Research, Reports, the Codex, the build menu's search), measured
on a 50-Duplicant colony at speed 3 with PerfProbe's `uilists.txt` scenario
(`tools/PerfProbe/UiLists.cs`): each screen opened as its button does, then 600 frames as it is,
its longest list scrolled down and up for 720 frames, Consumables' columns scrolled sideways, a
Consumables checkbox and a priority clicked every 10th frame, and the build menu's search typed
into. Native Windows, 1280×720, unfocused at High priority; Moono on Vulkan without game
tweaks, the original on Direct3D 11 (2026-11-12, the mean frame in ms of two launches each).

| Span | Original | Moono before | Moono after |
|---|---|---|---|
| No screen open | 38.9 | 14.1 | 14.3 |
| Vitals, still | 41.6 | 15.8 | 15.8 |
| Consumables, opening (180 frames) | 59.4 | 25.8 | 22.6 |
| Consumables, still | 59.6 | 23.6 | 20.9 |
| Consumables, scrolling the list | 76.4 | 32.4 | 30.0 |
| Consumables, scrolling the columns | 70.4 | 31.5 | 28.5 |
| Consumables, a checkbox clicked | 57.8 | 22.4 | 20.4 |
| Priorities, still / scrolling | 44.9 / 57.1 | 18.5 / 21.6 | 18.0 / 20.8 |
| Schedule, still / scrolling | 49.0 / 68.7 | 24.0 / 33.0 | 21.3 / 30.7 |
| Skills, still / scrolling | 40.1 / 44.7 | 15.8 / 17.7 | 15.4 / 17.4 |
| Research, still / panning | 46.9 / 41.3 | 22.0 / 22.0 | 21.1 / 22.2 |
| Reports, Codex, the build menu's search | 38.8–57.9 | 14.2–18.5 | 14.2–18.4 |

"After" is the rect and nearest-canvas caches below; the rest moved within the runs' spread.

Where Moono's time went on the table screens, from EventPipe samples of the main thread on
Linux: the canvas update (25% of the frame with Consumables scrolling), and in it the masks' pass
(`RectMask2D.PerformClipping`, 12%). A table keeps a RectMask2D per row, and each mask checks
every graphic it clips every frame: its rect's size and whether it moved
(`CanvasRenderer.hasMoved`). Both walked every parent up to the canvas, for each graphic: 2.9 ms a
frame with Consumables still, 5.5 ms while it scrolled. A RectTransform now keeps its rect until
something it reads changes (any anchor, size or pivot written, or any parent changed: a "rect
epoch"), and each object keeps its nearest live canvas while the hierarchy is unchanged
(`Hierarchy.Touches`). `ONI_VERIFY_UI_CACHES=1` computes both again for every answer kept; on the
colony through every screen, 69 million rects and 47 million canvases, none wrong. The game's own
code on these screens (the table's `ScreenUpdate`, each row's scrollers) is under 1% of the frame.

Once a second the render 1000 ms bucket marks every table column dirty (`TableColumn.Render1000ms`)
and the open table refreshes every widget in its next frame. With Consumables open that refresh
costs the original about 22 ms on Windows, and Moono 12 ms before the change and 8 ms after
(the two frames around each refresh against the others).

Allocations differ most while lists scroll: Schedule allocates about 200 KB a frame scrolling
(Linux, the original's Boehm total 75 KB), nearly all of it new channel arrays for the
Schedule's nested canvas, whose shared mesh is rebuilt every frame its content moves
(`CanvasSystem.Concatenate`). Letting that mesh keep 40 spare arrays instead of 16 raised the
reuse of all mesh arrays from 93.5% to 96% but left that screen's allocations as they were, so it
was not kept.

### Opening a table screen

On a 200-Duplicant colony, where a table has 64,000 objects (Consumables), 21,000 (Priorities) or
6,600 (Vitals), opening one was the largest interaction hitch after the autosave
([research/perceived-smoothness.md](research/perceived-smoothness.md)). Where the six frames from
the click went before this work, ms, from exact brackets on Windows (Vulkan, speed 3, one run
with PerfProbe's brackets, which add some time of their own; "again" is the mean of the second
and third openings):

| | Vitals first / again | Consumables first / again | Priorities first / again | Schedule first / again | Skills first / again |
|---|---|---|---|---|---|
| The six frames | 425 / 262 | 1,878 / 929 | 684 / 356 | 466 / 314 | 646 / 430 |
| Game: the cells' load actions | 16 / 4 | 701 / 74 | 47 / 18 | 0 / 0 | 11 / 5 |
| Game: other screen code | 11 / 6 | 22 / 11 | 31 / 21 | 8 / 2 | 31 / 16 |
| `ShowOptimizedKScreen`'s walk and what it enables | 1 / 5 | 1 / 58 | 1 / 12 | 2 / 1 | 1 / 2 |
| Engine: instantiate | 69 / 0 | 158 / 0 | 84 / 0 | 19 / 0 | 35 / 15 |
| Engine: activation (`SetActive`) | 3 / 1 | 106 / 3 | 3 / 1 | 39 / 16 | 98 / 70 |
| Engine: layout rebuilds | 38 / 37 | 394 / 318 | 85 / 47 | 29 / 9 | 17 / 16 |
| Engine: text meshes | 7 / 1 | 5 / 0 | 5 / 0 | 3 / 2 | 13 / 12 |
| Engine: clipping (`RectMask2D`) | 8 / 7 | 68 / 85 | 40 / 35 | 6 / 6 | 7 / 9 |
| Engine: canvas build | 13 / 31 | 81 / 104 | 68 / 43 | 30 / 29 | 14 / 17 |
| The frames' ordinary work (the sim) | 72 / 75 | 78 / 91 | 107 / 75 | 79 / 93 | 20 / 23 |
| Not bracketed (drawing, uploads, the rest) | 187 / 94 | 265 / 187 | 215 / 103 | 251 / 156 | 400 / 246 |

What that was, from `perf` samples on Linux, and what changed:

- **The load actions were two searches.** Each cell asks the table for its widget's row and
  column, found by searching every row and column built so far (870 of the 2,240 ms of
  main-thread time in the frame that builds Consumables), and each food cell goes through every
  row's scroll bar (`refresh_scrollers`, 76 ms, and most of a reopening's load actions). The
  `fast-table-rows` tweak (exact) enters each widget as its row is built and runs the scroll bar
  pass once a row ([fast-table-rows.md](tweaks/fast-table-rows.md)).
- **A reopening loaded every row again.** `TableScreen.RefreshRows` runs each time the screen
  shows. `lazy-table-refresh` now loads only the rows near sight then too
  ([lazy-table-refresh.md](tweaks/lazy-table-refresh.md); its documented difference, on by default).
- **Layout walked each table three times a pass.** The screen, its scroll view and the rows'
  content are three layout roots, one inside the other; a pass rebuilt each over nearly the
  whole table. A rebuild run by the pass now leaves a nested root that is still queued to that
  root's own rebuild (only where every layout component below is uGUI's or TextMeshPro's own,
  whose calculations read direct children only), and the walks read typed component lists.
  Layout on a later opening of Consumables, Linux: 143–194 ms in the click's frame to 47–60,
  175–177 to 84–115 in the next, 140–173 to 48–55 on closing.
- **Three smaller searches.** A behavior enabled and disabled within a frame searched the list
  of those waiting to join the update pass (113 ms building Consumables); every text enabled
  searched `Canvas.willRenderCanvases`' subscribers for itself (46 ms of each Skills opening);
  and a layout group writing a child's unchanged anchors and size dropped every kept rect.

One run before and one after on Windows (Vulkan, speed 3, unfocused at High priority, default
tweaks, 2026-11-13): time lost in the four frames from the click, ms, as the hitch census counts
it, with the longest frame in brackets. A single pair: the run before had other work on the
machine's Linux side during most openings (up to 6.5 cores busy) and the run after did not, so
part of each difference is that; differences under about 100 ms (Vitals, Schedule) are within
what that could explain.

| Screen | First opening, before → after | Opened again (second, third), before → after | Closing (mean of three) |
|---|---|---|---|
| Consumables | 1,990 (1,503) → 897 (578) | 703, 612 → 286, 332 | 266 → 110 |
| Skills | 763 (632) → 627 (470) | 234, 309 → 175, 168 | 33 → 24 |
| Priorities | 514 (348) → 419 (256) | 377, 237 → 172, 183 | 93 → 31 |
| Vitals | 326 (173) → 409 (224) | 118, 109 → 86, 81 | 14 → 11 |
| Schedule | 273 (109) → 243 (93) | 233, 153 → 186, 131 | 34 → 22 |

The screens draw the same: on Linux (OpenGL), with the colony paused and the pointer held in
place, 14 pictures of the five screens (first opening, scrolled, opened again) were the same
pixel for pixel inside each screen's panel before and after, but for 13 to 42 pixels one or two
levels apart in one picture of Consumables and one of Vitals, which differ as much between two
runs of the same build. The pictures were not taken on Vulkan.

Not done: building the rows ahead of the first opening. A table has no rows until
`ScreenUpdate` first runs for the shown screen, and a mod's rows and columns join in that same
pass; doing it earlier needs the screen activated early (`KScreen.Activate` registers it with
the screen manager, and Consumables alone adds 64,000 objects (the managed heap grew by about 370 MB across that opening, on Linux, before any collection) to
every colony whether or not the screen is ever opened), which is observable. What is left of a
first opening is instantiating and activating the widgets, and the frames after it (new meshes
drawn and uploaded for the first time).

### What Klei changed in U60

- `ShowOptimizedKScreen` (Vitals, Consumables and Priorities, and the resources and diagnostics
  screens) disables the RectMask2Ds, ScrollRects, animated portraits and (761654 on) the
  GraphicRaycaster under a hidden screen, and enables those again when it shows. Closed tables cost
  nothing a frame, and opening and closing one costs a walk of its subtree. Moono's skip of masks
  under hidden screens (`CanvasSystem.OutOfSight`) still applies to the screens that are not
  ShowOptimized (Research, the build menu's panels).
- `TableScreen.SetScrollersDirty` ignores a column position within 0.001 of the current one, and
  `ZeroScrollers` runs only when a table shows.
- The build menu (`PlanScreen`, always open in a colony) caches what it looked up each frame: its
  grids, the copy button's images, the research icons, its toggles by index; a button's tooltip
  and label are rebuilt only when they change, and its search only when the text does.
- The reports screen counts a row's notes only when its values change (`NoteCounter`) and builds
  its title and tooltips with a pooled string builder.

None of Moono's tweaks patch these screens; `compact-report-history`'s `CollectNotes` is the
method U60's reports call, less often.

### Columns jumping back while they scroll

Scrolling a table's columns sideways (the wheel over a row, or the columns' scroll position),
both players throw every row back to the first columns for a frame or more, once a second or so:
the default ("New Duplicants") row's scroller reports its content at the start (its content is
back at x = 798, the left edge, without any input) and `TableScreen.SetScrollersDirty` takes its
0 for every row. Frame-by-frame captures showed it in the original on Direct3D 11 and Vulkan and
in Moono on Vulkan and OpenGL, 2 to 4 times in 120 frames. The default row's scroller object
also holds the layout group that places its columns: when the table's rows are laid out again
(a value in a row changes width as the game runs), that group puts the columns back at the
start. The `fix-table-scroll` tweak ([fix-table-scroll.md](tweaks/fix-table-scroll.md)) puts them back at the table's position.

## Loading

Loading U57 takes 25–26 s on Windows with the default tweaks, against 2 min 22 s in the original,
timed from the log's first line to the colony (2026-11-06, three second launches); the save
itself, from the menu's load to the colony, is 18.1–18.3 s, and the garbage collector pauses
2.8–3.3 s of the whole. The earlier 35–36 s were first launches, which also rewrite the game's
assemblies once (see Start-up). Profiled on Linux,
about two thirds of it is the game's own work (reading the save and setting up each object), and about a quarter is the engine
creating those objects. Unloading unused assets during the load takes another 1.2 s.
Compiling ahead of time (ReadyToRun) saved nothing measurable, so the JIT's compile time isn't
the bottleneck. The speed of the code it runs during a load was: with the runtime's default
tiering, nothing tiers up while a load compiles, so the load ran unoptimized tier-0 code.

Since 2026-11-21 Moono sets tiered compilation's call-counting delay to 0
([research/tiered-compilation.md](research/tiered-compilation.md)), so hot code is optimized
after its 30th call. Medians of four second launches each on Windows (U60 764025, from
"Loading save file" to the end of the colony's third frame):

| Save | Load before | Load with delay 0 | Slow load frame before | With delay 0 | Main menu before | With delay 0 |
|---|---|---|---|---|---|---|
| The late-game colony above | 20.9 s | 15.5 s | 2.0 s | 0.73 s | 17.3 s | 14.1 s |
| A large ice colony (issue #105's) | 15.3 s | 8.7 s | 1.4 s | 0.27 s | 16.4 s | 14.0 s |

These launches ran a timing probe and start-up stats, so their menu times are longer than the
start-up figures below. The late-game colony's frame rate at speed 3 did not drop (91.1 fps before, 94.8 after,
medians of four launches; p99 33.7 and 29.5 ms).

## Start-up

**How it was measured:** on Windows, every DLC, 1280×720 on the second display, priority
raised, the machine quiet. Both players had a warm-up launch in the same run home first, so
these are second launches. (Moono's first launch after a new build also rewrites the game's
assemblies, about 2.3 s, then cached.)

- **To the main menu:** the original in 17.41 s (2026-10-25), Moono in 10.4 s with the default
  tweaks (9.9–11.0 s over six launches, 2026-11-06, v2026.11.06.01), about 1.7× faster.
- **Tweaks:** with no tweaks Moono took 9.1–10.3 s, and with every tweak 10.05–11.9 s. The
  tweaks add about a second.
- **Which launches:** these are the launches of the tables above (`ONI_STARTUP_STATS=1` on,
  frame stats off). On 2026-10-25 (master ab5b342) Moono took 9.79 s.
- **Recording the screen** added about 0.2 s to each (2026-10-25: original 17.44, 17.61,
  17.71 s; Moono 10.90, 10.02, 9.94 s).
- **The window:** Moono's appears after about 1.3 s, the original's after 0.45 s.
- **The biggest single wait** in both is the game's own FMOD bank loading (about 2.8 s).

The Linux breakdown below is older and taken differently (first launches, page cache warm):

From process start to the main menu on Linux under WSL2 (Mesa's d3d12 driver), 1280×720, three
rounds back to back on a quiet machine, each round the original and each build of ours, with the
page cache warm; the medians:

| | Original | First round of changes | Now | Now, without background uploads |
|---|---|---|---|---|
| Menu on screen, every DLC | 25&nbsp;s | 21&nbsp;s | 12&nbsp;s | 20.5&nbsp;s |
| Menu on screen, base game | 11&nbsp;s | 12&nbsp;s | 6.5&nbsp;s | 12&nbsp;s |
| Klei's logo on screen | 4.5–5&nbsp;s | 7&nbsp;s | 2.5&nbsp;s | 6.5–7&nbsp;s |

(Before any of the changes the menu took 40.5 s with every DLC and 19 s for the base game, on a
busier machine.) Where the time goes now, in ms since the process started (base game, then every
DLC):

| | First round | Now |
|---|---|---|
| Window and GL device ready | 1,068 / 1,236 | 792 / 964 |
| First scene loaded | 2,188 / 2,458 | 1,914 / 2,157 |
| Frame 0 done (Klei's logo) | 6,371 / 6,595 | 2,052 / 2,295 |
| Frame 1 done (the game's start-up) | 9,465 / 18,190 | 5,492 / 10,030 |
| The menu's first frame done | 11,566 / 19,416 | 6,212 / 10,775 |

- The first scene's Global prefab references every animation texture: about 2,550 textures,
  2.1 GB, which Unity uploads before its first frame. They now go to the GPU in the background
  (ARCHITECTURE §3.5): the GL thread uploads them between frames, about 400 MB/s through Mesa's
  d3d12 driver, done 3.5–3.9 s after start, while frame 1 runs the game's start-up. With every
  DLC, the content bundles' 923 MB of textures go up as the bundles load and are done before
  the start-up frame ends (they used to be recorded at its end, and the menu's first frame
  waited for them). Frame 0 went from 6.1–6.3 s to 2.0–2.3 s, the menu's first frame from
  1.2–2.2 s to 0.7–0.8 s. The longest single upload is 10–150 ms. Through two colonies resumed from
  the menu (DeCrew, base game; U57, every DLC; 3,000 frames each), the same two frames over
  100 ms as before once they have loaded (115–307 ms against 126–361 ms).
- The DLC bundles (one LZMA stream each, about 1.1 GB decompressed) are decompressed on worker
  threads from the player's start (`ONI_BUNDLE_PREFETCH=0` turns it off); loading them takes
  the game 0.3–0.6 s instead of 9–11 s.
- U60's bundles (LZ4 in 128 KiB blocks) are read block by block from their files, as Unity
  reads them (ARCHITECTURE §3.4), instead of decompressed whole into the managed heap: with
  every DLC (Linux, 2026-11-03) the menu's live heap after a full collection is 1,717 → 637 MB,
  a 200-Duplicant colony's 3,450 → 2,336 MB at its load and 4,690 → 3,578 MB 300 s in.
  The main thread decodes the blocks of the objects it loads (201 MB in 5,565 reads, 0.18–0.20 s,
  which the prefetch threads used to do); the time to the menu did not change beyond the runs'
  spread (16.6–16.7 s before, 16.0–16.7 s after).
- The host's patches of the game and of Harmony are made while the window opens: the window and
  device are ready 0.28 s sooner.
- Serialized files are mapped instead of read whole: the first scene loads about 50 ms sooner,
  and no 391 MB array is allocated for sharedassets0.assets. Parsing its metadata (type trees,
  the object table) takes about 10 ms, so a cache of the parsed file across launches has nothing
  left to save; what loading the scene costs (about 1 s) is the scene's MonoBehaviours' fields
  (about 0.6 s) and the game's own Awake (about 0.5 s).
- What remains is the game's own start-up (Steam, FMOD loading its banks, the Global prefab
  with `Assets`, `Db`, the mods and the localization): 3.4 s for the base game, 7.7 s with every
  DLC, and the original's is no shorter.

The original shows a black window for 4.5–5 s, then Klei's logo, still, until its menu.
`--splash moo` (ARCHITECTURE §3.5) changes nothing in these times.

`ONI_STARTUP_STATS=1` logs the start-up phases with the time since the process started and the
JIT's work so far (compile time summed over all threads, compiles, and the logging thread's
compile time; on the main thread that is the time start-up waited for the JIT), and for each
slow frame its texel reads, uploads, program builds, GL-thread time and window-message pumps.
