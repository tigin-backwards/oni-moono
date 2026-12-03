# How `fast-jobs` workers wait and wake (2026-12-02)

How the `fast-jobs` tweak's worker threads wait for work and are woken, measured on Windows
(the frame-rate reference) and on Linux under WSL2 (CPU-side direction only). It covers:

- the Windows A/B of eb847dc81 (spin 20 µs, then block on a monitor) against the per-worker
  `SemaphoreSlim` before it;
- what the scheduler's runs look like: gaps between runs, items, item cost and wake latency;
- five prototypes, each A/B'd in one launch;
- what landed;
- a spike on user-mode monitored waits (MONITORX/MWAITX, UMWAIT/TPAUSE).

The tweak, its history and the scheduler are in [TWEAKS.md](../TWEAKS.md) (`fast-jobs`) and
[ARCHITECTURE.md](../ARCHITECTURE.md); the macOS finding that started this is
[macos-metal.md](macos-metal.md) §23.

## Method

- **Machine.** The user's desktop: Windows 11 (26200), Ryzen 7 9800X3D (8 cores, 16 threads,
  Zen 5), RTX 3090; Linux is Ubuntu 24.04 under WSL2 on the same machine (OpenGL through Mesa's
  D3D12 driver, Xvfb).
- **Colony.** A late-game Spaced Out colony with every DLC (cycle 17,000+), the game's U60
  build 764961 (the frozen copy in `E:\oni-builds`), `--game-tweak exact`, 1280×720 windowed,
  speed 3, vsync off, no autosaves, the victory sequence held off.
- **Windows launches.** Each a runq `win-perf` job of at most 15 minutes: a fresh run home, a
  warm-up launch to the main menu, then the colony unfocused (`--no-focus`) on the second
  monitor at High priority, with `ONI_HOST_NO_DIALOG=1`.
- **In-launch A/B.** Two launches of one configuration differed by up to 43% on 2026-11-13
  ([reprofile-2026-11-13.md](reprofile-2026-11-13.md)), so every comparison here runs both
  sides in one launch. PerfProbe's `ab.txt` flips a static switch in 12 segments of 18 s after
  30 s of settling, ordered A B B A A B B A…. Each launch reports, per side:
  - the frame rate (frames over time);
  - p50 and p99 frame times and the 1% low, pooled over that side's segments (PerfProbe now
    also logs each segment's p50 and p99, and writes its frame times to `abframes.csv` with
    `frametimes.txt`);
  - the median of the six adjacent pairs' frame-rate ratios.
- **Scheduler measurements.** `ONI_FAST_JOBS_STATS=1` (`FastJobsStats`) keeps everything per
  side of the switch. Per call site of `JobManager.Run` (the work items' type) on the main
  thread:
  - runs per frame, items per run, the items' time (on any thread);
  - the main thread's time in Run and its wait for the workers;
  - the gap from the end of the run before, within the frame or across frames.
  Per worker wake:
  - the time from the wake call to the worker starting, after spinning or after blocking;
  - wakes that found no item left;
  - the workers' CPU: Windows `QueryThreadCycleTime`, exact, given as Mcycles a frame;
    `GetThreadTimes` moves at the clock tick, so its ms a frame is only a rough guide. Linux
    `CLOCK_THREAD_CPUTIME_ID`.
  The timestamps cost the frame a little on both sides alike; the fps rows compare sides,
  not releases.
- **Microbenchmarks.** One-way wake latency between two pinned threads (the waker waits a gap,
  stamps, signals; the waiter stamps when it sees it), 300 to 4,000 wakes per gap:
  - `wakebench.c` (MSVC, Windows): spin, MONITORX/MWAITX, UMWAIT where the CPU has it,
    WaitOnAddress, an auto-reset event, an SRW lock with a condition variable;
  - `wakebench-cs` (.NET 10, Windows and Linux): spin, Monitor (as `WorkerWakes` used it),
    SemaphoreSlim, WaitOnAddress or futex.
  The sources are not in the repository; the tables give what they measured.

The jobs: j0013455 (semaphore A/B), j0013467 (the same on Linux), j0013494, j0013530–j0013532,
j0013556–j0013557 (prototypes), j0013549–j0013551 and j0013573–j0013575 (combined), j0013546–
j0013547 (microbenchmarks).

## 1. eb847dc81 on Windows: not worse

`WorkerWakes.SemaphoreWaits` (test switch, since removed) put the workers back on a
`SemaphoreSlim` each, waking and waiting as before eb847dc81, in the same launch.

| Windows, one launch | monitor (eb847dc81) | SemaphoreSlim (before) |
|---|---|---|
| fps | 97.0 | 95.2 |
| median pair ratio | 1.000 | |
| p50 / p99 ms | 9.16 / 24.76 | 9.32 / 25.04 |
| 1% low fps | 33.3 | 33.1 |
| main thread in Run, ms a frame | 0.804 | 0.772 |
| of it waiting for workers | 0.211 | 0.201 |
| workers' CPU, Mcycles a frame | 34.3 | 39.0 (+14%) |
| workers' CPU, ms a frame (tick-based) | 6.97 | 8.09 |

| Linux (WSL2), one launch | monitor | SemaphoreSlim |
|---|---|---|
| fps | 54.3 | 52.1 |
| median pair ratio | 1.018 | |
| p99 ms | 39.5 | 43.0 |
| main thread in Run / waiting, ms a frame | 2.215 / 0.285 | 2.069 / 0.294 |
| workers' CPU, ms a frame | 11.1 | 14.1 (+27%) |

On Windows the frame rate, p99 and 1% low are the same within the run's noise. The main
thread's time in Run and its wait differ by 0.01–0.03 ms a frame, which is noise at about
10 ms a frame. The workers use 12% fewer cycles. eb847dc81 stays.

## 2. What the runs look like

### Windows, per call site (monitor side of the run above, 12,648 frames)

| Call site (work items) | Runs a frame | Items a run | Item µs | Work µs a run | Run µs | Wait µs a run | Helpers |
|---|---|---|---|---|---|---|---|
| UpdatePickupWorkItem (fetch updates) | 1.00 | 212 | 17.6 | 3,735 | 355 | 68 | 15 |
| ChoreProviderCollectContext (chore collection) | 0.94 | 20 | 22.9 | 456 | 133 | 84 | 15 |
| SolidTransferArmBatchUpdater (conveyor arms) | 0.03 | 35 | 482 | 16,863 | 2,422 | 1,148 | 15 |
| WorkItem (game's generic) | 5.00 | 4.1 | 4.9 | 20 | 13.7 | 2.7 | 3.1 |
| AmmountInstanceBatchUpdateDispatcher (amounts) | 0.16 | 30 | 90.5 | 2,712 | 267 | 44 | 15 |
| RenderMeshBatchJob (mesh batches) | 2.00 | 9.9 | 2.2 | 22 | 21.0 | 0.9 | 8.2 |
| UpdateNetworkTask (conduit flow) | 0.25 | 184 | 9.5 | 1,750 | 152 | 8 | 11.3 |
| GlobalChoreProviderMultithreader | 0.86 | 7.1 | 8.4 | 60 | 40.9 | 0.7 | 6.1 |
| ConduitJob | 0.13 | 24 | 45.8 | 1,101 | 122 | 13 | 15 |
| FindEggsTask | 0.16 | 4.0 | 4.1 | 17 | 19.1 | 2.3 | 3.0 |

The whole picture:

- **The main thread.** About 10.5 runs a frame, 0.80 ms a frame in Run, 0.21 ms of it waiting
  for workers: 2% of a 10 ms frame. Most of the wait is load imbalance at a few sites, not
  wake latency:
  - the chore collection: 20 items of 23 µs on 16 threads;
  - the conveyor arms: 35 items of 0.5 ms;
  - the fetch update's tail.
- **Gaps between runs in a frame.** 120,762 gaps, mean 394 µs:

  | <5 µs | 5–10 | 10–20 | 20–50 | 50–100 | 100–200 | 200–500 | 0.5–1 ms | 1–2 ms | 2–5 ms | ≥5 ms |
  |---|---|---|---|---|---|---|---|---|---|---|
  | 14,293 | 6,247 | 7,526 | 34,844 | 19,653 | 4,834 | 13,841 | 8,171 | 7,080 | 2,746 | 1,527 |

  So the 20 µs spin covers 23% of them. Across frames the gap is 5–20 ms, so the spin never
  catches the next frame's first run.
- **Wakes.** 941,000 in 12,648 frames (74 a frame):
  - 862,000 found the worker blocked, mean 28.7 µs from the wake call to the start; most
    were 10–50 µs;
  - 79,000 found it spinning, mean 0.7 µs;
  - 279,000 (30%) found no item left: the caller and the earlier workers had taken them all.
- **Linux (WSL2).** Blocked wakes average 156 µs, five times Windows'. The cheap sites cost
  far more than their work:

  | Site | Work µs a run | Run µs |
  |---|---|---|
  | RenderMeshBatchJob | 27 | 165 |
  | WorkItem | 23 | 48 |
  | FindEggsTask | 19 | 69 |

### Where the time goes: the wake call, not only the wake

The microbenchmarks (section 4) give the reason. Signaling a blocked thread costs the
signaling thread:

- about 1.0–1.6 µs on Windows (WaitOnAddress, event, condition variable, .NET Monitor);
- about 15.5–17.5 µs under WSL2 (futex, Monitor), where waking another vCPU goes through the
  hypervisor.

The scheduler signaled each worker from the main thread in turn. A 15-helper run cost the main
thread about 18 µs of signals on Windows and about 230 µs under WSL2 before it ran an item of
its own, and the last worker was woken that much later. Chained wakes (3f) take this off the
main thread.

## 3. Prototypes

Each prototype is a static switch flipped by PerfProbe in one Windows launch. "Run" and "wait"
are the main thread's ms a frame in `JobManager.Run`; CPU is the workers' Mcycles a frame.
Every prototype keeps the hand-over (`BatchHandOver`), and every item still runs once before
Run returns (unit tests in `WorkerWakesTests`).

| Prototype (Windows) | fps off → on | pair median | p99 ms off → on | run ms | wait ms | workers' CPU |
|---|---|---|---|---|---|---|
| d. WaitOnAddress in place of the monitor | 104.1 → 104.7 | 1.000 | 24.1 → 23.4 | 0.759 → 0.711 | 0.210 → 0.183 | 32.8 → 31.9 (−3%) |
| b. adaptive spin | 104.7 → 102.3 | 0.987 | 25.0 → 26.9 | 0.748 → 0.747 | 0.204 → 0.195 | 31.8 → 25.5 (−20%) |
| e. a helper per 20 µs of work | 101.8 → 100.2 | 1.021 | 27.8 → 28.2 | 0.768 → 0.762 | 0.205 → 0.201 | 32.0 → 29.3 (−9%) |
| c. small runs inline (under 10 µs) | 92.9 → 98.0 | 0.993 | 29.3 → 27.2 | 0.795 → 0.752 | 0.203 → 0.193 | 33.5 → 31.7 (−6%) |
| f. chained wakes, on top of b, d and e | 94.0 → 91.9 | 0.998 | 27.8 → 29.7 | 0.831 → 0.843 | 0.223 → 0.180 | 28.2 → 27.4 (−3%) |

The fps columns are within the launches' noise (pairs spread ±5–20%). The run, wait and CPU
columns are what each prototype is judged by.

**a. Wake-ahead.** Not built. Bound:
- The first run of a frame comes 5–20 ms after the last run of the frame before.
- Waking workers ahead of it would hide at most one blocked wake (26–29 µs) once a frame:
  0.3% of a 10 ms frame.
- It would need a frame-phase hook per site or a learned offset with a spinning worker, which
  spends the CPU the other prototypes save.
- The main thread's wait is mostly load imbalance at three sites (above), which an earlier
  wake does not shorten.

**b. Adaptive spin per call site** (`RunPlans.SpinAfter`). After a run, the workers spin 20 µs
only when the next run on the main thread usually starts within 20 µs of this site's runs (a
moving average, 0.25 weight); otherwise they block at once. This is the spin-then-block rule
of Karlin et al. made per site.
- Spun wakes fell from 90,000 to 5,000.
- The main thread's run and wait did not move.
- The workers' cycles fell 20% (thread time 6.7 → 5.1 ms a frame).
- The 20 µs spin catches 23% of the gaps, and a caught wake saves about 28 µs of latency on a
  worker the caller is not waiting for. The caller works through items itself, so a late
  worker only shifts items to it.
- Kept.

**c. Inline small runs.** At 10 µs predicted, only the mesh batches (about 20 µs of work)
went inline, in half their runs. Their run time did not change. The other small sites
(WorkItem, FindEggs, 16–20 µs) run faster with helpers than alone. The main thread already
claims items alongside the workers. Dropped: chained wakes and adaptive spin give its CPU
saving without a threshold to tune.

**d. Cheaper parking: WaitOnAddress (Windows) and futex (Linux).** The worker blocks on its
wake count's address in place of a monitor.
- On Windows the main thread's run time fell 0.048 ms a frame (−6%) and its wait 13%.
  Blocked wakes under 5 µs rose from 1,000 to 8,700, as WaitOnAddress's user-mode path
  finds the waiter.
- The microbenchmark puts futex about 10% faster than Monitor under WSL2 (25.5 against
  28 µs, 15.5 against 17 µs to signal).
- macOS keeps the monitor: `os_sync_wait_on_address` needs macOS 14.4, and `__ulock_wait` is
  private.
- Kept.

**e. Fewer workers: one per 20 µs of predicted work** (`RunPlans.Helpers`).
- Wakes fell 46%, and wakes that found nothing fell 65%.
- Cycles fell 9%. The run time held overall, and the mesh batches ran faster (13 against
  19 µs with one helper).
- Combined with b and d, though, it made the 15-helper sites slower on Windows (section 3,
  combined). The generic WorkItem site, 5 runs a frame, went from 3 helpers to 1 and took
  12–18 µs in place of 12–14. The fetch update and chore collection took 8–32 µs longer as
  they woke workers that had slept longer.
- Dropped, in favor of f.

**f. Chained wakes.** The caller hands the run to all its workers but wakes only workers 0 and
1. Each worker that takes the run wakes workers 2j+2 and 2j+3 below the run's helper count: a
binary tree, as Unity 2022.2's workers wake each other.
- On Windows (with b, d and e on): wait −19%, run +0.012 ms (noise), blocked wake latency
  32.5 → 22.4 µs.
- On Linux:
  - run 2.101 → 1.811 ms a frame (−14%);
  - blocked wake latency 160 → 70 µs;
  - fps 45.3 → 48.2, pair median +4.7% (direction only).
- Kept in place of e, but only where signals are costly (see the combined runs below).

**Combined.** Each combination ran against everything off (`WorkerWakes.Plain`, eb847dc81's
behavior) in one launch.

| Combined | fps Plain → on | pair median | p99 ms Plain → on | run ms | wait ms | workers' CPU |
|---|---|---|---|---|---|---|
| b+d+e, Windows launch 1 | 99.8 → 103.5 | 1.010 | 27.2 → 25.5 | 0.742 → 0.770 | 0.186 → 0.208 | 31.7 → 26.0 (−18%) |
| b+d+e, Windows launch 2 (busy desktop) | 74.1 → 69.3 | 0.923 | 35.8 → 41.3 | 0.927 → 1.000 | 0.209 → 0.234 | 38.2 → 32.8 (−14%) |
| b+d+e, Linux | 50.8 → 54.1 | 1.039 | 41.7 → 39.4 | 2.240 → 1.878 | 0.318 → 0.299 | 11.2 → 9.1 ms (−19%) |
| b+d+f, Windows launch 1 | 87.0 → 86.2 | 1.002 | 29.8 → 31.7 | 0.831 → 0.889 | 0.201 → 0.205 | 34.9 → 29.9 (−14%) |
| b+d+f, Windows launch 2 | 96.8 → 92.7 | 0.971 | 29.7 → 31.5 | 0.775 → 0.855 | 0.194 → 0.196 | 32.8 → 28.5 (−13%) |
| b+d+f, Linux | 44.1 → 45.2 | 1.014 | 52.1 → 49.3 | 2.444 → 2.041 | 0.374 → 0.403 | 12.5 → 11.4 ms (−9%) |
| **landed:** b+d, f where signals cost over 4 µs, Windows launch 1 | 101.6 → 102.4 | 1.006 | 28.1 → 26.9 | 0.738 → 0.762 | 0.189 → 0.197 | 31.4 → 26.4 (−16%) |
| **landed**, Windows launch 2 | 95.3 → 97.0 | 0.997 | 30.4 → 28.4 | 0.782 → 0.798 | 0.201 → 0.219 | 32.6 → 27.3 (−16%) |
| **landed**, Linux | 51.4 → 54.6 | 1.067 | 46.1 → 42.8 | 2.225 → 1.789 | 0.327 → 0.345 | 11.1 → 9.8 ms (−12%) |

**Chained wakes are slower on Windows.** In b+d+f's second Windows launch all six pairs were
slower with it (0.906–0.980). The main thread spent 0.06–0.08 ms a frame more in Run. Blocked
wakes started sooner (17 against 30–33 µs from their own signal), but three sites ran longer:

| Site, Windows | Plain | b+d+f | Per frame |
|---|---|---|---|
| fetch updates (15 helpers) | 347–381 µs | 380–405 µs | +24–34 µs |
| WorkItem (3 helpers) | 12.3–12.6 µs | 16.0–16.2 µs | +17–20 µs |
| GlobalChoreProviderMultithreader (6 helpers) | 41–44 µs | 59–61 µs | +14–16 µs |

Each level of the tree adds a wake's latency, which on Windows is 3–9 µs. The main thread
signaling each worker in turn saves only about 1.2 µs a worker there. Under WSL2 a signal costs
the main thread 15 µs, so the tree wins. So the scheduler now chains only where it pays:
`WorkerWakes` keeps a moving average of what signaling a blocked worker costs, and a run of 3
or more helpers is chained only while that average is over 4 µs. On this machine that means
Linux under WSL2 and not Windows.

**The landed set against eb847dc81** (last three rows of the table):

- **Windows.**
  - The frame rate is unchanged: pair medians 1.006 and 0.997, both sides within 2%.
  - p99 is 1.2–1.9 ms lower in both launches.
  - The main thread's time in Run is 0.016–0.024 ms a frame higher. That is within the
    run-to-run spread of this measure (0.71–0.93 ms with the same code), and address waits
    alone measured 0.048 lower.
  - The workers use 16% fewer cycles: about 5 Mcycles a frame, or 0.5 GHz of one core at
    100 fps.
- **Linux under WSL2.** All six pairs are faster, median +6.7%, and the main thread spends
  20% less time in Run.

## 4. Wake latency, microbenchmarks

Waiter on logical CPU 2. Waker on CPU 6 (another core) or CPU 3 (the SMT sibling). Latency is
p50 / p99 in ns, at a 50 µs gap (a typical gap in a frame) and a 3 ms gap (the cores idle
long enough to sleep). "Call" is the waker's own cost, p50.

**Windows, native (MSVC).** The CPU reports MONITORX/MWAITX, no WAITPKG (an AMD part), and the
hypervisor bit (Windows runs under Hyper-V with VBS).

| Method | other core, 50 µs | other core, 3 ms | SMT sibling, 50 µs | call ns |
|---|---|---|---|---|
| spin (`pause`) | 50 / 80 | 60 / 14,117 | 35 / 55 | 10 |
| MONITORX/MWAITX (C1 hint, timer) | 240 / 281 | 250 / 341 | 136 / 146 | 10 |
| WaitOnAddress | 4,418 / 61,327 | 6,883 / 6.6 ms | 2,801 / 13,100 | 1,222 |
| auto-reset event | 3,958 / 24,507 | 8,065 / 4.6 ms | 3,943 / 31,054 | 1,242 |
| SRW lock + condition variable | 4,669 / 125,799 | 8,687 / 3.9 ms | 3,692 / 30,714 | 1,192 |
| UMWAIT | not on this CPU | | | |

**.NET 10.** Windows Stopwatch ticks are 100 ns.

| Method | Windows, other core, 50 µs | Windows, 3 ms | WSL2, other core, 50 µs | WSL2, 3 ms | call ns Windows / WSL2 |
|---|---|---|---|---|---|
| spin | 100 / 1,300 | 200 / 700 | 110 / 5,510 | 273 / 9,694 | 0 / 40 |
| Monitor (`WorkerWakes` until now) | 4,000 / 45,900 | 8,100 / 3.2 ms | 28,203 / 64,171 | 35,893 / 1.3 ms | 1,200 / 17,463 |
| SemaphoreSlim | 3,400 / 47,100 | 8,800 / 4.0 ms | 383 / 45,523 | 37,384 / 169,403 | 1,400 / 80 |
| WaitOnAddress / futex | 3,200 / 45,700 | 9,400 / 7.2 ms | 25,731 / 50,049 | 33,836 / 80,334 | 1,200 / 15,830 |

What follows:

- **On Windows every kernel-backed wait wakes in 3–9 µs.** Monitor, WaitOnAddress, event and
  condition variable are within each other's noise. Each costs the waker 1.0–1.6 µs a signal.
  The game's 26–29 µs mean blocked wake is mostly the queue of signals before a worker's own,
  plus cores in deeper sleep.
- **Under WSL2, the signal costs the waker 15–17 µs, and the wake takes 25–36 µs.** This is
  why chained wakes help so much there.
- **SemaphoreSlim's spin** (140 rounds of SpinWait, yields among them) carries a waiter
  through a 50 µs gap under WSL2 (0.4 µs wakes). On Windows it gives up sooner (3.4 µs wakes)
  but still kept the waiter busy for 68–75% of a core at that gap. That is why its workers'
  CPU was higher.
- **MWAITX wakes in 136–250 ns,** 15–30 times faster than any kernel wait. The waker pays
  nothing beyond its store (10 ns).

## 5. User-mode monitored waits (spike)

**What they are.**
- **AMD MONITORX/MWAITX** (CPUID Fn8000_0001 ECX bit 29; Carrizo onward, every Zen):
  - `monitorx` arms a cache line, and `mwaitx` waits for a store to it, an interrupt, or an
    optional timer.
  - With ECX bit 1 set, EBX gives the most TSC-rate clocks to wait; Linux caps its own use at
    `UINT_MAX`.
  - EAX is a C-state hint. Linux's `delay_mwaitx` asks for no deep C-state (`0xF0`);
    Highway's thread pool uses hint 0 (C1).
  - It runs at CPL3. On this machine's Windows it works in user mode, and in a hypervisor
    guest that exposes it.
- **Intel WAITPKG: UMONITOR/UMWAIT/TPAUSE** (CPUID.7.0 ECX bit 5; Tremont, Alder Lake and
  later client, Sapphire Rapids and later server; not Lakefield):
  - They run at CPL3 unless CR4.TSD is set. The OS limits them through IA32_UMWAIT_CONTROL
    (MSR 0xE1): bits 31:2 hold the most TSC quanta a wait may last (0: no limit), and bit 0
    turns C0.2 into C0.1.
  - Linux sets 100,000 TSC quanta (about 20–33 µs) with C0.2 allowed, tunable in
    `/sys/devices/system/cpu/umwait_control/{max_time,enable_c02}`. An "infinite" UMWAIT
    returns at the limit with CF set, so callers loop.
  - Windows' setting is not documented, and user mode cannot read the MSR (.NET's WaitPkg API
    review left out `GetMaximumWaitTime` for that reason).
  - C0.1 wakes faster; C0.2 saves more power and, per the SDM, "improves performance of the
    other SMT thread(s) on the same core".
  - Wake latency on Intel parts is tens to hundreds of ns (Kuns, Tröpgen and Schöne, ICPE '25).
    Highway measured C0.2 on Sapphire Rapids at 0.4–0.6 µs more than `pause`, with 20 times
    fewer spurious wakes and 4% less package power.
  - oneTBB's `prolonged_pause` uses TPAUSE (C0.2, 1,000 TSC ticks) where WAITPKG exists.

**This machine.**

| | MONITOR | MONITORX | WAITPKG | Hypervisor bit | Result |
|---|---|---|---|---|---|
| Windows 11 (VBS on) | 1 | 1 | 0 | 1 | MWAITX works in user mode: 136–250 ns wake, 10 ns signal |
| WSL2 guest | 0 | 0 | 0 | 1 | not exposed (Hyper-V hides it); executing it raises #UD |

**What it would take, and why it did not land.**

- **What it is good for.** MWAITX could replace the spin: a worker waits on its wake count's
  line with a timer, wakes in about 0.25 µs, and the waker's increment is the signal (no
  call).
- **Costs and unknowns.**
  - It needs native code; .NET 10 has no intrinsic for MONITORX. .NET's
    `X86Base.UMonitor/UMWait/TPause` is approved, but WAITPKG only.
  - It needs a CPUID check per platform, a hard timer bound, and the spinning fallback
    elsewhere.
  - To the OS the waiting thread is running: the benchmark showed 100% thread time and full
    `QueryThreadCycleTime` cycles. So it saves power and SMT resources (the core sits in C1),
    not the CPU time the scheduler sees, and it holds the core as a spin does.
  - It is absent in WSL2 and on Intel; Intel's WAITPKG is capped by the OS (about 30 µs on
    Linux) and is undocumented on Windows.
- **What it could save.** The wakes it would speed up are the ones a spin already catches
  (23% of the gaps, 0.7 µs each). The gaps past 20 µs would still block, unless workers
  monitor-waited for longer, which holds cores the way spinning does.
- **Verdict.** On these numbers the upside is power and SMT-sibling throughput during the
  spin, not frame time. It is left as research: MWAITX for the 20 µs spin (adaptive spin
  already cut the spinning by 94%), and UMWAIT C0.2 on Intel through .NET's API once it
  ships.

## What landed

- **Workers block on their wake count's address:** futex on Linux (x86-64, arm64),
  WaitOnAddress on Windows, the monitor elsewhere (`WorkerWakes`, `AddressWait`).
- **Adaptive spin per call site** (`RunPlans.SpinAfter`): spin 20 µs after a run only when the
  next run usually follows that soon, else block at once.
- **Chained wakes where signaling is costly:** when signaling a blocked worker has cost over
  4 µs lately (under WSL2; not on Windows), a run with three or more helpers wakes two
  workers, and each woken worker wakes two more.
- **`ONI_FAST_JOBS_STATS=1`** (`FastJobsStats`): the measurements above, per call site, in
  Player.log every 600 frames. `ONI_FAST_JOBS_SPIN_US` changes the 20 µs.
- **`WorkerWakes.Plain`**, a test switch: eb847dc81's behavior in the same launch, for later
  A/Bs.
- **PerfProbe's `ab.txt`** logs each segment's p50 and p99, and with `frametimes.txt` writes
  `abframes.csv`.

Every item still runs exactly once before Run returns. Workers are handed a run before any
wake, so a worker woken by another runs the same hand-over (`BatchHandOver`) as one woken by
the caller. Tests:

- `SwitchesLoseNoWake`: switching between the address and the monitor at any time, with and
  without spin, loses no wake;
- `AddressBlockedWorkerIsWoken`;
- `LateWorkersNeverTakeItemsOfALaterRun`, which now uses chained wakes and spinless waits;
- `SignalsStartCheap`;
- `RunPlansTests`.

## Sources

- A. R. Karlin, K. Li, M. S. Manasse, S. Owicki, "Empirical Studies of Competitive Spinning
  for a Shared-Memory Multiprocessor", SOSP '91, pp. 41–55, doi:10.1145/121132.286599.
  - Spinning for as long as a block costs, then blocking, is within twice the offline optimum.
  - Adaptive variants did better than fixed ones on their traces.
- B.-H. Lim, A. Agarwal, "Waiting Algorithms for Synchronization in Large-Scale
  Multiprocessors", ACM TOCS 11(3):253–294, 1993, doi:10.1145/152864.152869.
  - Two-phase waiting.
  - A static spin of about 0.54× (exponential waits) to 0.62× (uniform waits) the blocking
    cost is optimal against their adversary.
  - Spinning for the full blocking cost is robust in practice.
- Intel SDM, UMONITOR/UMWAIT/TPAUSE (https://www.felixcloutier.com/x86/umwait,
  https://www.felixcloutier.com/x86/tpause).
- Linux, `arch/x86/kernel/cpu/umwait.c` (default `UMWAIT_CTRL_VAL(100000, UMWAIT_C02_ENABLE)`),
  `arch/x86/lib/delay.c` (`delay_halt_tpause`, `delay_halt_mwaitx`),
  `arch/x86/include/asm/mwait.h`, `Documentation/ABI/testing/sysfs-devices-system-cpu`.
- M.-C. Kuns, H. Tröpgen, R. Schöne, "An Analysis of User-space Idle State Instructions on x86
  Processors", ICPE '25, pp. 232–239, doi:10.1145/3676151.3719370 (abstract).
- Google Highway, `hwy/contrib/thread_pool/spin.h` (MONITORX on Zen 2+, UMWAIT C0.2 on Intel,
  measured wake costs).
- oneTBB, `include/oneapi/tbb/detail/_utils.h` (`atomic_backoff`), `src/tbb/scheduler_common.h`
  (`prolonged_pause`, and `stealing_loop_backoff`, which spins about as long as a wake takes,
  "no worse than 2x the optimal").
- .NET runtime, `LowLevelLifoSemaphore.cs`, `PortableThreadPool.WorkerThread.cs` (spin limit 70,
  `DOTNET_ThreadPool_UnfairSemaphoreSpinLimit`), `SpinWait.cs`, `SemaphoreSlim.cs` (140 rounds
  before blocking), release/10.0. main's rewrite assumes about 10 µs of thread wake latency.
- Microsoft Learn, `WaitOnAddress`. Raymond Chen, The Old New Thing, 2016-08-23 and 2016-08-26
  (how WaitOnAddress works).
- Apple, `os_sync_wait_on_address` (macOS 14.4); XNU `bsd/sys/ulock.h`.
- C. Gyrling, "Parallelizing the Naughty Dog Engine Using Fibers", GDC 2015: 6 workers locked
  to cores, atomic spin locks and adaptive mutexes. The slides do not say how idle workers
  wait.
- K. MacAulay Vacheresse, "Improving job system performance scaling in 2022.2 – part 2:
  Overhead", Unity blog, 2023-03-14. The main thread signaling each worker was a cost; from
  2022.2 each worker has its own semaphore or futex, and workers wake other workers.
