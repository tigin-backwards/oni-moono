# Frame inventory, default tweaks: U57 and Gluttony (2026-12-16)

Where Moono's frame goes now, for the late-game colony (U57) and the pile-heavy colony (Gluttony,
the uncleaned save with its stuck falling objects), with the tweaks a player gets by default. The
method is that of [frame-inventory-2026-11.md](frame-inventory-2026-11.md) (Nov 7, every tweak,
U57 and 2minnow) and [u57-frame-inventory.md](u57-frame-inventory.md) (Oct 19, before the
tweaks); the Nov 7 numbers are set beside today's where the two compare. The second half lists
the costs no study has looked at yet: [What has not been looked at before](#what-has-not-been-looked-at-before).

**Build:** origin/master 60cdb4aac ("docs: no other closest-item scan worth the cell bound"),
release, game U60 build 766861 with every DLC, CoreCLR 10, Server GC (DATAS). Linux runs under
WSL2 (Xvfb 1280×720, OpenGL through Mesa's D3D12 layer), Windows runs on the same machine
(Windows 11, Ryzen 7 9800X3D, RTX 3090, Vulkan presented through DXGI). The player's large
colony was left out: two colonies already took the slot's budget.

## The short version

| | U57 (cycle 17,077) | Gluttony (cycle 15,305) |
|---|---|---|
| **Windows, default tweaks** (fps, p50 / p99 frame) | **66.3 fps**, 13.5 / 43.4 ms | **23.9 fps**, 38.8 / 88.3 ms |
| Windows, every tweak | 124.6 fps, 6.5 / 27.1 ms | 41.7 fps, 22.2 / 53.8 ms |
| Linux perf run, default tweaks | 48.1 fps, 20.8 ms; main thread busy 98% | 17.6 fps, 56.9 ms; busy 94% |
| Linux perf run, every tweak | 42.3 fps (a window with the cycle's end in it) | — |
| Linux, no tweaks at all (for scale) | 25.0 fps | — |
| Nov 7, every tweak, Linux | 40.4 fps, 24.8 ms | — |
| What limits it | the main thread | the main thread |
| Allocation (Windows) | 150 KB a frame, 10 MB/s | 220 KB a frame, 5.4 MB/s |
| GC (Windows) | one gen0 in ~80 s, **97 ms** | one gen0 in ~4 min, **86 ms** (every tweak: 102 ms) |
| GC (Nov 7, Linux, every tweak) | one every 30–60 s, 32–449 ms, 17.8 MiB/s | — |

- **The UI raycast is done**: 0.19 ms a frame on U57 (1.0%), 0.25 on Gluttony (Nov 7: 1.29 and
  1.08). The raycast cache (a0d174f54, Nov 8) and the closed-screen skip took it. Its last ~0.2 ms
  is a pass made afresh where the pointer rests over the world (Xvfb's pointer sits in the middle
  of the window). Windows `--no-focus` runs don't raycast at all (StandaloneInputModule ignores
  input while unfocused), so Windows frame rates never showed it either way.
- **Animation is the largest group on U57** (3.31 ms, 17%), per playing animation in view: real
  work, as on Nov 7.
- **On Gluttony the gravity step is 12.5% of the main thread** (6.5 ms on Linux), for about
  17,500 objects stuck falling below two rocket interiors. `off-world-fallers` (off by default,
  changes behavior) removes them; with default tweaks they stay.
- **GC is rarer but each pause is longer.** Allocation fell from 17.8 MiB/s (Nov 7, Linux) to
  4.7–5.2 MiB/s (Linux) and 10 MB/s at Windows' frame rate, so a gen0 comes every 80 s to 4 min.
  Each gen0 now pauses 86–102 ms on Windows (Nov 7's steady gen0s: 23–26 ms, gc-pauses.md).

## Method

The same as Nov 7, through runq (owner `inv-dec`, level `study`), one launch per row:

- **Linux perf runs** (`linux-perf` jobs): the release player from the menu with PerfProbe
  (`load.txt`, speed 3, `noautosave.txt`, `novictory.txt`, 600-frame windows), `perf record -e
  cpu-clock:u -F 499 -g` of every thread for 90 s from the fifth window, `DOTNET_PerfMapEnabled=1`,
  `/proc` schedstat per thread before and after. A run's tweaks are the player's defaults (a
  fresh run home, `ONI_TWEAK_SETTINGS=1`), or `--game-tweak all`.
- **Linux frame-stats runs**: `--frame-stats`, `ONI_BUCKET_PROFILE=1`, PerfProbe's `alloc.txt`,
  14 windows; medians of the windows after the third.
- **Windows runs** (`win-perf` jobs): a warm-up launch to the menu, then the colony resumed at
  1280×720 on monitor 2, `--no-focus`, High priority, vsync off, 10 windows of 600 frames, the
  first two left out; `frametimes.txt` for p50/p99, `alloc.txt` for the GC (collections and
  .NET's pause total per window).
- **Allocations by site**: `scripts/alloc-compare.py run ours U57.sav --trace --sites --secs 180`
  (EventPipe allocation ticks with stacks). Tracing slowed this run to 5.3 fps, so it over-weights
  what is allocated per game second against per frame: shares, not rates.
- **Groups** are assigned per sample by the first matching group in a fixed order (GC,
  reachability, UI input, canvas, rendering, brains, animation, conveyors, cell changes, falling
  objects, pipes and power, navigators, world visuals, per-object monitors), by method names
  anywhere on the stack. "Script dispatch and lifecycle" is what is left whose nearest managed
  frame is the engine's (dispatch, awake/enable, destroy queue, spawns), so it is wider than Nov
  7's row of the same name, and "Everything else" narrower. "Falling objects" is new.

**Caveats.** perf samples user mode only. The Linux numbers give the CPU split; frame rates come
from Windows. Windows' frame rates were lower today than in the Nov 13 re-profile (U57 default
94–112 then, 66 now; the Bionic study of the same day measured 68–79): the game build (U60
766861 against U59 744825) and the desktop in use beside the runs both differ, so compare
today's Windows numbers with each other, not with November's. The Linux every-tweak window held
U57's cycle end (17,077 → 17,078), which is why it reads slower than the default run.

## Where the main thread goes (Linux perf, ms a frame)

Removing a share x raises the frame rate by up to 1/(1 − x) where the main thread limits the
frame, as it does on Windows for both colonies.

| Group | Where | U57 default | % | U57 every tweak | Nov 7 U57 every tweak | Gluttony default | % |
|---|---|---|---|---|---|---|---|
| Animation: updates, batch writes, events | Game | **3.31** | 17.1% | 3.36 | 2.97 | 5.51 | 10.6% |
| Per-object monitors and checks | Game | 2.48 | 12.8% | 3.25 | 2.14 | 7.71 | 14.8% |
| Brains (chore choice, sensors, fetch scan's main-thread share) | Game | 2.20 | 11.4% | 1.81 | 1.50 | 3.41 | 6.6% |
| Rendering (draw recording, culling, HUD batching) | Engine | 1.77 | 9.2% | 1.87 | 1.80 | 3.62 | 7.0% |
| Script dispatch and lifecycle | Engine | 1.19 | 6.1% | 1.38 | 0.45 (narrower) | 3.23 | 6.2% |
| Conveyors | Game | 1.05 | 5.4% | 1.13 | 1.18 | 1.50 | 2.9% |
| Pipes and power | Game | 1.01 | 5.2% | 1.31 | 1.03 | 2.84 | 5.5% |
| World visuals | Game | 0.86 | 4.5% | 0.95 | 0.97 | 1.54 | 3.0% |
| Navigators and transitions | Game | 0.78 | 4.1% | 1.01 | 0.91 | 3.28 | 6.3% |
| Canvas build and update | Engine | 0.77 | 4.0% | 0.88 | 1.30 | 1.37 | 2.6% |
| Moving objects (cell changes) | Game | 0.67 | 3.5% | 1.08 | 1.18 | 1.62 | 3.1% |
| **Falling objects (gravity step)** | Game | 0.01 | 0.0% | 0.02 | — | **6.53** | **12.5%** |
| UI input (raycasts) | Engine | **0.19** | 1.0% | 0.19 | **1.29** | 0.25 | 0.5% |
| Reachability | Tweak | 0.05 | 0.3% | 0.07 | 0.50 | 0.17 | 0.3% |
| GC (collector on the stack) | Runtime | <0.01 | 0.0% | <0.01 | 0.13 | <0.01 | 0.0% |
| Everything else (radbolts, partitioner, colliders, doors, spawns, sounds, …) | mixed | 2.97 | 15.4% | 3.50 | 5.15 (wider) | 9.47 | 18.2% |
| **Sampled main thread** | | **19.32** of a 20.8 ms frame | | 21.79 of 23.6 | 22.5 of 24.8 | **52.05** of 56.9 | |

By owner (nearest managed frame outside the BCL): U57 default game 67.9%, engine 22.9%, tweaks
7.5%, uGUI/TMP 0.9%; Gluttony game 75.0%, engine 18.0%, tweaks 5.5% (Nov 7 U57: 64.0, 22.2, 8.1,
4.0).

**What shrank since Nov 7** (U57, every tweak against every tweak, ms a frame):
- UI input 1.29 → 0.19 (the raycast cache).
- Reachability 0.50 → 0.07 (the `Forget` list scan, fixed the day after).
- Canvas build and update 1.30 → 0.88.
- Moving objects 1.18 → 1.08 at a lower frame rate; GC on the stack 0.13 → under 0.01.

**What is on top now:** animation (3.3 ms), the per-object monitors (2.5–3.3, dozens of systems
under 0.6 ms each), brains (1.8–2.2) and rendering (1.8) on U57; on Gluttony the monitors (7.7),
the falling objects (6.5) and animation (5.5).

### By player-loop entry (Linux perf, ms a frame)

| Entry | U57 default | Gluttony default | Nov 7 U57 every tweak |
|---|---|---|---|
| `Game.Update` (sim sub-ticks, 200 ms step, …) | 7.48 | 31.19 | 9.78 |
| `Game.LateUpdate` (render-every-tick buckets, brains) | 3.21 | 4.11 | 2.46 |
| `Global.LateUpdate` (KBatchedAnimUpdater) | 1.99 | 2.32 | 1.84 |
| Rendering (FrameRenderer.RenderFrame) | 1.83 | 3.79 | 1.73 |
| Canvas (CanvasSystem.Update: build, willRenderCanvases) | 0.79 | 1.49 | 1.25 |
| `World.LateUpdate` (animation batch writes) | 0.70 | 2.08 | 0.68 |
| `Global.Update` (AnimEventManager) | 0.48 | 0.84 | 0.51 |
| `PropertyTextures.LateUpdate` | 0.24 | 0.46 | 0.19 |
| UI input (StandaloneInputModule) | 0.19 | 0.25 | 1.29 |
| `Scheduler.Update` | 0.19 | 0.64 | 0.13 |
| `InterfaceTool.LateUpdate` (hover) | 0.17 | 0.41 | 0.18 |

### Frame stats (Linux, medians of the steady windows)

| | U57 default | Gluttony default |
|---|---|---|
| Frame phases: update / late / post-late / render (ms) | 14.29 / 8.36 / 0.95 / 2.42 | 39.74 / 14.46 / 1.77 / 4.57 |
| `Game.SimEveryTick` / `UnsafeSim200ms` (ms, timed) | 9.59 / 2.88 | 32.33 / 7.85 |
| Brains (`BrainScheduler`, timed) | 2.52 | 5.99 |
| Jobs (11–12 runs a frame), of it waiting for workers | 2.19, 0.26 | 6.40 |
| GL thread busy | 15.2 ms | 33.4 ms |
| Draws / texture uploads a frame | 1,071 / 122 | — |
| GC in the 12 / 11 steady windows | 1 gen0, 208 ms | 2 gen0, 87 and 150 ms |
| Allocation | 5.2 MiB/s | 3.9 MiB/s |

The costliest update kinds (bucket profile, timed, ms a frame):

| Update kind | U57 | Gluttony |
|---|---|---|
| BrainScheduler (render every tick) | 2.51 | 6.01 |
| KComponentsInitializer Sim33ms (the gravity step) | — | **6.71** |
| RequireInputs (200 ms) | 0.58 | 1.50 |
| SolidTransferArm batch (1000 ms) | 0.43 | 1.53 |
| UpdateNavigator (every tick) | 0.47 | 1.15 |
| HighEnergyParticle ready (every tick) | 0.06 | 1.01 |
| Sublimates batch (200 ms) | 0.31 | 0.48 |
| CritterTemperatureMonitor (200 ms) | 0.31 | 0.56 |
| KCircleCollider2D (render every tick) | 0.28 | 0.19 |
| RanchStation FindRanachable (200 ms) | 0.26 | 0.47 |
| AmountInstance batch (200 ms) | 0.25 | 0.46 |
| KComponentsInitializer Sim200ms (structure temperatures) | 0.22 | 0.54 |
| Rottable (1000 ms) | 0.08 | 0.58 |
| GasLiquidExposureMonitor (33 ms) | 0.08 | 0.57 |

### Threads (Linux perf, U57 default / Gluttony default, busy over the window)

| Thread | U57 | Gluttony |
|---|---|---|
| Main | 97.7% (20.3 ms a frame) | 94.0% (53.5) |
| KFastWorker ×15 (fetch scans, arms, amounts, conduits) | 53.9% in all (11.2 ms) | 37.1% (21.1) |
| Unnamed native threads ×16 (path probes, SimDLL, FMOD) | 47.4% (9.9) | 77.9% (44.4) |
| GL thread | 40.6% (8.4) | 34.6% (19.7) |
| Mesa driver threads ×2 | 34.9% (7.3) | 28.8% (16.4) |
| Draw recording ×3 | 8.8% (1.8) | 6.7% (3.8) |
| Server GC ×16 | 2.7% (0.56) | 1.7% (0.96) |

## GC pauses and allocations

| | U57 Windows default | U57 Windows every tweak | Gluttony Windows default | Gluttony every tweak |
|---|---|---|---|---|
| Allocated, KB a frame (MB/s) | 136–213 (9–14) | 76–128 (10) | 197–292 (5–6.5) | 137–234 (6–9) |
| gen0 / gen1 / gen2 in ~8 windows | 1 / 0 / 0 | 0 / 0 / 0 | 1 / 0 / 0 | 1 / 0 / 0 |
| Pause | 97 ms | — | 86 ms | 102 ms |
| Seconds between gen0s (from the allocation rate and budget) | about 80 | over 90 | about 240 | about 150 |

Linux (frame-stats runs): U57 one gen0 of 208 ms in 12 windows, Gluttony two of 87 and 150 ms
in 11; the load's own collections (in the first window) 232–1,060 ms. No gen1 or gen2 came in any
steady window.

So the picture against Nov 7:
- **Frequency is down 3–4×**: 4.7–5.2 MiB/s on Linux against 17.8 (allocation batches 1–4, the
  pools of Nov 11–29, the paused-allocation fixes).
- **The pause is longer**, 86–102 ms on Windows against 23–26 ms for a steady gen0 in
  gc-pauses.md. A gen0's cost follows what survives it and the cards it marks, not what was
  allocated, and with collections 3–4× apart more of what each one finds is still alive (state
  machines, spawned items' components, path pages). Allocating less made the hitches rarer, not
  shorter.

**Where the allocations come from** (U57, the trace's shares of 320 MB sampled):

| Site | Share | What |
|---|---|---|
| `MeshNative.NewChannelAtLeast` from `CanvasSystem.Concatenate` | 15.6% | merged canvas batches' channel arrays when no spare is free yet (per frame) |
| `RemoteChore.CollectChores` | 15.3% | boxing a `Chore.Precondition.Context` into `context.data` for each of a remote worker dock's sub-chores (game code, per chore collection) |
| `Object.Construct` (Instantiate) | 12.5% | spawned objects' components |
| `UIPrimitiveBase.SetVbo`, `UILineRenderer` | 5.0% | the diagnostics' line charts (game code) |
| `KAnimControllerBase..ctor`, state machine instances, `Workable..ctor` | 6.3% | spawns |
| `GlTextures.UploadChanged` | 2.2% | upload staging |
| everything under 1.2% each | 43% | |

The trace ran at 5 fps, so the per-frame sites (the canvas merges, uploads) weigh more at a
player's frame rate than these shares say, and the per-game-second ones (chore collection,
spawns) less. None of the top three is a contained cut: the canvas merges already reuse spares
and allocate when the device still holds them; the remote chore boxing is game code whose boxes
the chore lists keep between collections, so reusing them is not exact without following every
reader; Instantiate allocates what Unity allocates too. Cutting the per-frame engine sites would
make the gen0s rarer still, not shorter, and they are already 1.5–4 minutes apart. Not chased.

## What has not been looked at before

The candidates the user named first are done or below the bar: the UI raycast (0.19–0.25 ms on
Linux, cached since Nov 8), GC (rarer by 3–4×, pause size set by survivors, above) and animation
(real work per playing animation in view; its one exact piece, the moved controllers' batch check
`IsCorrectlyRegistered`, is about 0.15 ms on Linux and 0.05 on Windows).

The gravity step's cleanup check on the pile-heavy colony was measured (an exact change, an empty
cleanup set replaced so `Contains` skips the hash: Linux p50 66.8 → 63.5 ms in one alternating
launch) and not pursued: stuck falling objects are an edge case. The code is kept locally.

So every main-thread entry of 0.3 ms or more on Linux (on this machine today Windows' frame is
only about 1.4× shorter than Linux's, so 0.3 ms on Linux is about 0.2 ms on Windows) was checked
against the research docs and the git log. Most have a study: brains (brain-probes,
parallel-brains, bionic-sensors-and-sweepers), animation (u60-tweaks-anim, display-rate-animation),
the per-object monitors that poll (idle-updates: `RequireInputs`, ranch stations), pipes and
conveyors (conduit-updates, rail-bridge-moves), rendering and canvases (main-thread-rendering,
PERFORMANCE_CASE_STUDY_4), nav grids (navgrid-links-store, parallel-main-thread), the cell-change
monitor (the U60 spike in frame-inventory-2026-11), radbolts (case study 3), fetch scans
(pile-heavy-colony). These had none, ranked by cost (Linux, ms a frame, pile-heavy / late-game):

| # | System | Pile-heavy | Late-game | What it is, per object | Exact fix? |
|---|---|---|---|---|---|
| 1 | **Object lifecycle**: activation (`Lifecycle.ApplyActive` → `AwakeAndEnableAll`), `Start`s (`BehaviourManager.RunStarts`), the destroy queue (`DestroySubtree`'s callbacks), `KMonoBehaviour.Spawn` | 3.23 | 1.19 | Items split off piles (`ElementSplitterComponents.OnTake`), resources the sim spawns (`Substance.SpawnResource`), radbolts launched, pop-up texts. The engine's own walk is under 0.1 ms of it; the rest is the game's `Awake`, `OnSpawn`, `OnStart` and `OnDestroy` (`Pickupable.OnSpawn`, `MyAttributes`, scene partitioner adds and frees, scheduler registrations) | No: the time is the game's callbacks for objects that really come and go |
| 2 | **Event dispatch** (`EventSystem.Trigger`, every caller) | 3.19 (own code 0.59) | 1.04 (0.22) | Two dictionary lookups on the object's event system and a walk of its routes, then the handlers: `Pickupable.OnCellChange` from the cell-change monitor, state machine events, irrigation, decor | Handlers are real work; the own part is cache misses on each object's dictionaries, about 0.07 ms on Windows on the late-game colony |
| 3 | **State machine transitions** (`GoTo` → `PushState` → `ExecuteActions`; `Scheduler.Update`'s `ScheduleGoTo` callbacks) | 2.02 (Scheduler 0.55) | 0.55 (0.18) | The actions entered states run: critters' idle moves and seed planting, chore starts, radbolt launches, fetch deliveries. The machinery (`PushState`'s own work, transition contexts) is about 0.1 ms | No: the actions are the game's work |
| 4 | **Polled transitions** (`TransitionUpdater`) | 0.76 | 0.17 | About 20 conditions polled each sim tick, none over 0.08 ms: suffocation, radiation, scalding, incubation, bladder, external temperature | No: gas and temperature inputs change continuously, and temperature checks are never delayed |
| 5 | **Food rot** (`Rottable.RotCB` → `RefreshModifiers`) | 0.47 | 0.08 | Each food item, in 1000 ms slices: refrigeration level from its temperature and storage, atmosphere, status items set again | No: temperature-driven |
| 6 | **Area chore search** (`GameScenePartitioner.VisitEntries` in `ChoreConsumer.FindNextChore`) | 0.43 | under 0.1 | The fetch-area chores' item test (`FetchChore` precondition → `FetchManager.IsFetchablePickup`) over partitioner entries near the Duplicant | Not as a contained change: the same item tests as the fetch scan, which `fetch-by-cell` (off by default) reorganizes |
| 7 | **World inventory totals** (`WorldInventory.Update`) | 0.36 | 0.06 | Each frame, each world: walks its tag dictionary up to the next tag, then sums that tag's items' amounts (thousands of items for some tags on the pile-heavy colony) | The walk to the index could be skipped (exact, small); the sum reads every item and its float order must stay: no |
| 8 | **Collider re-registration** (`KCollider2D.RenderEveryTick` → `MarkDirty`) | 0.10 | 0.25 | 1,006 circle and 217 box colliders a frame: extents recomputed, and on a change the partitioner entry freed and added again | Moving the entry in place would change the partitioner's entry order, which queries return: not exact |

**Dug into:** 1 (lifecycle), 2 (event dispatch), 3 (state machines), with 5, 7 and 8 read
alongside. **Built:** nothing. None of these has an exact change worth 0.2 ms on Windows: the
large ones are the game's own work for objects that really spawn, move, change state or get
events, and the small exact pieces (the inventory walk, the dispatch's own lookups, the batch
check) come to 0.05–0.1 ms each.

The largest costs left are cross-cutting rather than one system's: object churn, event dispatch
and state machine actions add up to 8.4 ms of the pile-heavy colony's 52 ms on Linux and 2.8
of the late-game colony's 19.3 (with some overlap: events start state changes and the reverse). Cutting them would mean changing how the game creates and
notifies objects (pooling, batched dispatch), which no exact tweak does.

## Files

The captures (perf data and maps, schedstat snapshots, frame stats, Windows logs and frame
times, the allocation trace) and the run and analysis scripts are local (`out/inv-dec/out/inv/`),
not committed.
