# GC modes: fast, low memory and a capped heap count (2026-11-03)

The question: what do the garbage collection option's two modes cost and save in play, does a
capped Server GC heap count do better, and is a device heuristic (by RAM or cores) justified?
The option is in Moono Tweaks, General ([TWEAKS.md](../TWEAKS.md#garbage-collection)).

**Verdict: no heuristic; Fast stays the default for everyone.**

- **Low memory saves** 0.8-0.9 GB of settled working set on both colonies (about 8%), but only
  0.3-0.4 GB at the peak. The peak comes during the load and decides whether a PC short on RAM
  pages.
- **It costs** 4-8 s more GC pause while loading (the load takes 8-13 s longer) and about ten
  times as many collections in play. Those stay below 1% of the time, and its longest pauses
  were no longer than Fast's.
- **Six cores and twelve threads change nothing.** DATAS sizes the Server GC for them, and the
  numbers match those on all sixteen threads.
- **A capped heap count (4)** saves nothing and pauses up to five times longer.

A later look at Fast's pauses in play found one large one, about a minute after each load of a
large colony, and moved it into the load: [gc-pauses.md](gc-pauses.md) (the `post-load-gc`
tweak).

A crash report from an 8 GB PC (2026-11-30) led to a third change: high memory load from 99%
of physical memory, not 90% ([High memory load](#high-memory-load-2026-11-30), below).

A hang on a hybrid laptop (#183, 2026-12-06) led to a fourth: on hybrid CPUs the Server GC's
threads are not pinned ([Pinned GC threads](#pinned-gc-threads-2026-12-06), below).

## Facts checked first

- `src/OniMoono.Host/OniMoono.Host.csproj` sets `ServerGarbageCollection`,
  `ConcurrentGarbageCollection` and `TieredPGO` to true.
- We start the runtime ourselves on Windows: OniMoono.exe (src/OniMoono.NativeHost/host.c)
  calls `hostfxr_initialize_for_dotnet_command_line` with this process's arguments, so the
  runtimeconfig's properties apply and the host can set more with
  `hostfxr_set_runtime_property_value` before `hostfxr_run_app`. Linux and macOS start through
  the SDK's apphost, which reads only `OniMoono.runtimeconfig.json`; there the option execs the
  player again with `DOTNET_gcServer` (TWEAKS.md).
- DATAS is on in our player on .NET 10 (10.0.9 on Windows): the log's `gc config:` line has
  `ServerGC=True`, `GCDynamicAdaptationMode=1` on Windows and Linux. `HeapCount` reads 16
  there, or 12 under a 12-thread affinity: under DATAS it is the most heaps the GC may use, not
  the heaps in use. `DOTNET_GCHeapCount=4` turns DATAS off (`GCDynamicAdaptationMode=0`, 4
  heaps). Workstation GC reports `HeapCount=1`.

## Method

- **Player**: the option on u60 at `9ef12422`, `scripts/build-windows.sh release`,
  default tweaks and renderer (Vulkan).
- **Game**: the frozen U60 761211 Windows install, with the all-DLC Steam double.
- **Saves**: c100 (200 Duplicants; managed heap about 9 GB) and soggy lab 2, vanilla on U60
  (managed heap about 5.5 GB; with compact-nav-links on, as by default).
- **Modes**: fast (as shipped: Server GC with DATAS, concurrent), cap4 (fast with
  `DOTNET_GCHeapCount=4`), low (`--gc low-memory`: Workstation concurrent GC, set by OniMoono.exe).
- **CPUs**: all (Ryzen 7 9800X3D, 8 cores, 16 threads, 94 GB) and 6c: affinity 0xFFF (6 cores,
  12 threads) from process creation (`start /affinity`), so the runtime sizes itself for 12, to
  stand in for a Ryzen 5 5600H laptop.
- **Runs**: PerfProbe at speed 3 with the busiest world active, `--frame-stats`, 1280x720 on
  monitor 2, `--no-focus`, High priority, sound off, 15,000 frames. The modes of one save and
  CPU set ran back to back; fast and low on all CPUs got a second launch each. Each run held the
  shared Windows lock from launch to kill; other agents' Linux players loaded the machine (load
  average 5-15) and its free RAM moved between 4 and 22 GB.
- **Windows** (from 120 s after the busiest world became active): frame rate (PerfProbe),
  main thread (the sum of the frame phases), working set settled (mean of the 600-frame memory
  lines) and the process's peak, managed heap, GC pause (ms per second, from
  `GC.GetTotalPauseDuration`), the longest pause (`GetGCMemoryInfo` at each frame's end) and
  collections a minute. The load's GC pause is PerfProbe's at the colony's first frame.
- **Linux** for direction (U60 761211, release build, Xvfb lanes through `scripts/e2e.py`
  in the shared queue, `E2E_MAX_PLAYERS=2`, 900 game seconds at speed 3; 6c with `taskset -c
  0-11`).

Frame rates moved with the machine far more than with the GC: soggy lab 2 on low memory ran
25.7 fps in one launch (main thread on its CPU 66% of the time) and 64.5 in the other; c100 on
fast 36.1 and 53.3. Read them as ±40%. The memory and GC numbers repeated within a few percent.

## Results (Windows)

| Save, CPUs | Mode | fps | Main ms | Working set settled / peak (MiB) | Heap (MiB) | GC ms/s | Longest pause ms | Gen0/1/2 a minute | Load s (its GC) |
|---|---|---|---|---|---|---|---|---|---|
| c100, all | fast | 36.1, 53.3 | 28.2, 19.1 | 10,580 / 11,565 | 9,005 | 1.2, 1.7 | 93, 105 | 0.8 / 0.5 / 0.26 | 31, 33 (1.7, 1.9 s) |
| c100, all | cap4 | 35.9 | 28.0 | 10,744 / 11,425 | 9,009 | 1.9 | 409 | 0.6 / 0.2 / 0.20 | 36 (1.8 s) |
| c100, all | low | 33.2, 59.6 | 30.4, 17.4 | 9,798 / 11,126 | 8,910 | 8.6, 9.4 | 82, 67 | 8.2 / 7.6 / 0 | 42, 41 (7.4, 6.4 s) |
| c100, 6c | fast | 40.6 | 26.3 | 10,574 / 11,531 | 8,930 | 0.8 | 74 | 0.5 / 0.5 / 0 | 32 (1.8 s) |
| c100, 6c | cap4 | 52.7 | 19.3 | 10,723 / 11,466 | 8,932 | 0.7 | 358 | 1.0 / 0 / 0.32 | 34 (1.9 s) |
| c100, 6c | low | 41.7 | 26.2 | 9,849 / 11,124 | 8,926 | 8.7 | 86 | 6.8 / 7.2 / 0 | 44 (7.6 s) |
| soggy, all | fast | 48.9, 55.4 | 20.5, 18.1 | 10,277 / 12,613 | 5,526 | 0.2, 0.9 | 256, 84 | 0.8 / 0 / 0.15 | 43, 32 (2.6, 1.3 s) |
| soggy, all | cap4 | 48.1 | 21.0 | 10,194 / 12,557 | 5,674 | 2.7 | 488 | 0.6 / 0.3 / 0 | 44 (2.4 s) |
| soggy, all | low | 25.7, 64.5 | 54.4, 15.8 | 9,366 / 12,327 | 5,535 | 2.8, 3.0 | 144, 35 | 6.6 / 1.2 / 0 | 56, 40 (10.8, 6.7 s) |
| soggy, 6c | fast | 39.4 | 34.1 | 10,082 / 12,676 | 5,590 | 0.7 | 110 | 0.3 / 0.2 / 0.16 | 42 (2.2 s) |
| soggy, 6c | cap4 | 55.0 | 18.0 | 10,201 / 12,738 | 5,663 | 3.3 | 419 | 0.9 / 0.4 / 0 | 35 (1.9 s) |
| soggy, 6c | low | 47.4 | 22.4 | 9,327 / 12,334 | 5,543 | 3.1 | 38 | 7.4 / 1.4 / 0 | 46 (7.8 s) |

Two values in a cell are the two launches; memory with two launches is their mean.

- **Memory.** Low memory's saving is the same on every CPU set: settled working set −0.73 to
  −0.91 GB, peak −0.29 to −0.44 GB. The managed heap is the same in all three modes (the colony's
  live data); what Workstation GC gives back is Server GC's spare room per heap. The peak is
  reached during the load in every mode, 1-2.4 GB above the settled working set.
- **GC in play.** Fast collects about once a minute (gen0, gen1, an occasional background gen2);
  low memory 8-16 times a minute, gen0 and gen1, and no gen2 in the windows. Its pause total is
  3-9 ms a second, below 1% of the time and 0.05-0.26 ms a frame. Its longest pauses were 35-144
  ms against Fast's 74-256: no longer.
- **Loading.** Low memory pauses 6.4-10.8 s for GC while a colony loads, Fast 1.3-2.6 s; the
  load takes 8-13 s longer (c100 31-33 → 41-44 s, soggy 32-43 → 40-56 s).
- **cap4.** No memory saved (settled and peak within 0.2 GB of Fast), and the longest pause
  358-488 ms, two to six times Fast's.
- **6 cores.** DATAS reports 12 heaps at most; memory, GC time and pauses match all 16 threads
  in each mode. The frame rate did not drop with fewer cores beyond the runs' spread.

## Linux (direction)

| Save, CPUs | Mode | Working set settled / peak (MiB) | GC ms/s | Longest pause ms | Gen0/1/2 a minute |
|---|---|---|---|---|---|
| c100, all | fast / cap4 / low | 11,220 / 12,109; 11,211 / 12,052; 10,661 / 11,629 | 2.4; 2.3; 8.8 | 245; 654; 91 | 0.8/0.5/0.17; 0.6/0.3/0.15; 7.0/8.1/0.18 |
| c100, 6c | fast / cap4 / low | 10,932 / 11,547; 11,062 / 11,952; 10,679 / 11,593 | 2.0; 3.0; 9.9 | 356; 487; 101 | 0.7/0.3/0.17; 0.5/0.5/0.16; 6.2/9.0/0.16 |
| soggy, all | fast / cap4 / low | 10,159 / 10,340; 10,213 / 10,576; 9,494 / 9,505 | 1.7; 1.3; 3.1 | 294; 354; 105 | 0.2/0.2/0.23; 0/0.2/0; 2.0/1.2/0 |
| soggy, 6c | fast / cap4 / low | 10,358 / 10,390; 10,041 / 10,093; 9,353 / 9,364 | 1.5; 1.6; 2.3 | 416; 424; 93 | 0/0.2/0; 0/0.2/0; 2.0/0.7/0 |

The same direction: low memory 0.25-1.0 GB below Fast, several times the collections, shorter
longest pauses; cap4 saves nothing and pauses longest. Two soggy players (cap4 on all CPUs, low
on 6c) ended without a trace in the log at about 10 GB, well inside the test slice's cap, in
different modes; both reran to the end and their second runs are the ones above.

## Recommendation

A device heuristic is not justified by these numbers:

- **Cores**: nothing to act on. With DATAS the Server GC already sizes itself to the CPUs it
  gets; on 6 cores and 12 threads memory and pauses are the same as on 16 threads.
- **RAM**: switching a small-RAM PC to low memory by itself would buy 0.3-0.5 GB at the load's
  peak and about 0.8 GB in play, of 11-13 GB, for loads 8-13 s longer, every time. That is the
  trade the option offers a player who sees paging; it is not one to make for them.
- **Capped heap count**: worse than both modes; not worth an option.

The project comment's "about 2 GB more memory" for Server GC (U57, before DATAS) is now about
0.8 GB in play on these colonies. If memory is to come down further, the levers are the live
data (as compact-nav-links did: 2.1 GiB on soggy lab 2) and the load's peak, not the GC mode.
To revisit: a real 16 GB laptop that pages on a large colony, measured with both modes.

## High memory load (2026-11-30)

**Change: `System.GC.HighMemoryPercent` 99 in the runtimeconfig** (.NET's default is 90).

A crash report from an 8 GB PC (Workstation GC by the low-memory option, a 4-core PC, a cycle
2,300 colony with 40 mods): five freezes of 6-14 s, about every two minutes in play, until
Windows ended the game as not responding. Its memory line: 179 MB of RAM free, a 3.5 GB managed
heap, 71 gen2 collections and 68.6 s of GC pause in 4 minutes, the last gen2 promoting 3.3 GB
(nearly all of it live). A load's UnloadUnusedAssets collection took 11.4 s there.

What .NET does at high memory load (gc.cpp, release/10.0):

- From `GCHighMemPercent` (90) a GC that would be a gen1 is raised to a full collection once 10%
  of the gen2 budget is used, and made blocking (no background GC) when the gen2 garbage
  reaches `min(available RAM, 256 MB)`. From 97% that threshold is about 3% of RAM divided by
  the processors (60 MB on an 8 GB, 4-thread PC), and the collection compacts.
- A colony's live data does not shrink, so the memory load stays high and the next collection
  is full and blocking too. Each walks and compacts the whole heap, paged-out parts included.
- On Windows the finalizer thread also starts a collection while Windows signals low memory
  (`LowMemoryResourceNotification`, about 64 MB available on 8 GB); that one is treated as
  very high load whatever the setting. No runtime setting turns it off.

Method: Linux, release build at cbf9d0f6 with the setting given by `DOTNET_GCHighMemPercent`,
U60 764961, the report's save without its mods, both players on Mesa's llvmpipe, `--gc
low-memory`, `exact` tweaks, 480 game seconds at speed 3. The player's systemd scope had
`MemoryMax=8704M`, `MemoryHigh=8500M` and up to 4 GB of swap, so the kernel pages it out above
8.5 GB and .NET reads a memory load of 96-97% (`DOTNET_GCHeapHardLimit` 16 GB, so that the
cgroup's limit does not also set a heap limit). GC events from EventPipe; frames over 1 s from
E2eDriver's stopwatch. Without a limit ours used about 12 GB here and the original 11.5 GB
(textures in process on llvmpipe), so 8.5 GB is about 3.5 GB short for both.

| Run (8.5 GB) | Blocking gen2 in play | Their pauses | GC pause in all | Frames over 1 s in play |
|---|---|---|---|---|
| ours, default (90) | 8 | 1.0-1.7 s each, 10 s in all | 21.6 s | 1.7, 1.2, 1.2 s; 14.1 s over 3 frames at the autosave |
| ours, 99 | 0 (24 background gen2s) | - | 10.5 s | none; 11.4 s over 3 frames at the autosave |
| ours, 99 from the runtimeconfig | 0 (29 background gen2s) | - | 9.3 s | none; 10.2 s over 3 frames at the autosave |
| original | - | - | - | none; 14.6 s over 2 frames at the autosave |

- The load's own `GC.Collect` calls (0.7-1 s each) are the same in both runs.
- The autosave froze both players for 11-15 s under this limit: its writes and the pages it
  touches, not collections (8.6-8.8 s of it was one frame's present). The original had used
  all 4 GB of swap by then.
- Memory over time: ours' working set settled within a minute of the load and grew only with
  gen2's uncollected garbage (about 20 MB a minute) until a background gen2; the original's
  stayed flat. No leak in either over these 8 minutes.
- Below 90% the setting changes nothing: the GC reads the load only to choose these paths.

## Pinned GC threads (2026-12-06)

**Change: on a hybrid CPU (P and E cores) the host sets `System.GC.NoAffinitize`**, so Windows
and Linux may run Server GC's threads on any logical processor. Everywhere else they stay pinned.

The report (#183): an i9-13900HX laptop on the Balanced plan, clocks capped at 2.2 GHz. Its
dumps show Server GC's threads each pinned to one logical processor, at `THREAD_PRIORITY_HIGHEST`
in a Normal-class process. Every join waited on one thread that was woken but could not run, its
processor busy outside the game: 66.8 s of GC pause in about 2 minutes, then a hang. Server GC
pins heap N's thread to processor N unless `GCNoAffinitize` is set (or a
`GCHeapAffinitizeMask`), and a collection's phases wait for all of its threads. Unpinned, the
threads keep Server GC and DATAS and only lose their hard affinity.

Method: master at 50102ad3b, release, Windows, Vulkan, the frozen U60 766087 install, the
200-Duplicant colony (managed heap about 3.6 GB now), `--game-tweak exact`, PerfProbe at speed 3,
`--frame-stats`, 1280x720 on monitor 2, `--no-focus`, High priority (runq `win-perf`), sound
off, 9,600 frames a launch. Each pair is two launches back to back in one job: as shipped and
`DOTNET_GCNoAffinitize=1` (the log's `gc config:` line read `NoAffinitize=False` and `True`).
Pair 3 ran them in the other order. Pair 2 added a spin loop in its own process, High class and
`Highest` thread priority (15, the GC threads' own in a High-class game), pinned to logical
processor 2, for both launches. Play numbers are from the 14 windows of 600 frames after the
first. Ryzen 7 9800X3D (8 cores, 16 threads, not hybrid).

| Pair | GC threads | Load: start to colony (GC in it) | post-load-gc | fps | Frame ms | GC ms/s in play | Longest pause in play | Working set settled | GC pause in all |
|---|---|---|---|---|---|---|---|---|---|
| 1 | pinned | 14.3 s (865 ms) | 110 ms | 90.3 | 11.13 | 0.26 | 24 ms | 8,983 MB | 1,093 ms |
| 1 | not pinned | 14.1 s (928 ms) | 151 ms | 86.9 | 11.62 | 0.24 | 23 ms | 8,845 MB | 1,175 ms |
| 3 | not pinned (first) | 17.3 s (1,019 ms) | 121 ms | 92.1 | 10.92 | 0.33 | 21 ms | 8,659 MB | 1,267 ms |
| 3 | pinned | 14.4 s (930 ms) | 147 ms | 96.8 | 10.40 | 0.50 | 27 ms | 8,376 MB | 1,185 ms |
| 2, one processor busy | pinned | 15.8 s (2,830 ms) | 178 ms | 90.7 | 11.08 | 1.02 | 62 ms | 8,734 MB | 3,230 ms |
| 2, one processor busy | not pinned | 14.5 s (1,019 ms) | 152 ms | 85.2 | 11.81 | 0.41 | 29 ms | 8,708 MB | 1,282 ms |

- **The stall is not hybrid-specific.** One busy processor tripled the load's GC pause with
  pinned threads (865-930 → 2,830 ms) and doubled the longest pause in play; unpinned, the load's
  GC stayed at 1,019 ms, as without the spin loop. On a hybrid CPU it is likelier and worse: the
  scheduler keeps other work on the E cores, which also run a pinned GC thread slower, so every
  phase waits for the threads on them.
- **Not pinned costs a little without contention.** The load's GC 7-10% longer (865-930 →
  928-1,019 ms) and the frame rate 4-5% lower in all three pairs, in either order (frame time
  +0.5 ms). GC in play is too rare here (one or two collections in 90 s) to account for the
  frame rate, and three pairs on a loaded machine (10 GB of 94 free) are few; but it is the same
  sign every time, so it is not "nothing measurable".
- **Memory**: no difference beyond the launches' spread.

So pinning stays where it costs nothing, and goes on hybrid CPUs, where #183 came from. The
hosts decide before the runtime starts:

- Windows (OniMoono.exe, host.c): `GetLogicalProcessorInformationEx(RelationProcessorCore)`;
  more than one `EfficiencyClass` among the cores is hybrid.
- Linux (OniMoono, host_linux.c): `/sys/devices/cpu_core` and `/sys/devices/cpu_atom` both
  present (Intel), or CPUs whose `cpu_capacity` differs (Arm big.LITTLE).
- macOS: nothing; the runtime pins no thread there. A Linux player started through the SDK's
  apphost (built with no C compiler) keeps pinning.

The log's `gc config:` line ends with the decision, for example `...; GC threads pinned to
processors (cpu: 8 cores in 1 efficiency class)` or `GC threads not pinned (cpu: 24 cores in 2
efficiency classes)`. A `DOTNET_GCNoAffinitize` in the environment wins either way, and the line
says so. Until a release has this, Low memory (Workstation GC, one heap and no pinned threads) is
the workaround on an affected PC.

**Update (2026-12-14): an option.** crash-repo #2 hit the same stall on the Ryzen 7 9800X3D, which
is not hybrid: one pinned GC thread released but not scheduled for minutes, its processor busy.
The hybrid check stays the default, and Moono Tweaks' **Pin garbage collection threads** row
(`--gc-pinning auto|on|off`, `settings.json`'s `"gcPinning"`) chooses over it: Auto as above, On
pins on every CPU, Off pins on none. The hosts read it as they read the gc option, and the `gc
config:` line names the setting, for example `GC threads not pinned (the gc-pinning option is off
(the settings file); cpu: 8 cores in 1 efficiency class)`.
