# Parallel brains: can brain updates run in parallel, exactly? (2026-12-16)

The question: can the Duplicant and critter brain updates (`BrainScheduler.RenderEveryTick`)
run partly in parallel with the same results in the same order, and how much would that gain?

Earlier work this builds on and does not repeat:

- [brain-probes.md](brain-probes.md): how the scheduler runs (1 Duplicant and 5 critter brains a
  rendered frame), the path probes already on their own thread, the fetch job inside a
  Duplicant's update, and what a critter turn costs by part.
- [one-percent-lows.md](one-percent-lows.md): brains are 1.6 ms of a frame without a sim step
  and 2.8 ms in the slowest 1% (late-game colony, Windows, default tweaks); a millisecond off
  every frame is worth about +1.3 fps of 1% low.
- [parallel-main-thread.md](parallel-main-thread.md): the rule (the same results by
  construction, proved by a verify mode), what was moved (animation batch writes, draw
  recording), and its earlier one-line ruling on brains ("preconditions with caches and
  reservations, order-dependent").
- [conduit-updates.md](conduit-updates.md) "What was ruled out" and
  [one-percent-lows.md](one-percent-lows.md) "Computing the step ahead": the standard of
  exactness held here.

## Verdict

- **Ruled out, like the pipe step.** No exact design is worth building. The best two together
  come to at most about 0.4 ms of a Windows frame on these colonies (about +0.5 fps of 1% low),
  before fork and join and before the redo that exactness needs, and each is a large piece of
  work with a wide mod surface.
- **Why so little:** the one big block in a brain update, the Duplicant's fetch update
  (`FetchManager.UpdatePickups`), is already parallel: the game runs it on its job threads and
  the main thread joins in. So is most of the chore search's precondition work (jobs of 16
  chores, by Klei). What stays on the main thread is order-dependent: chore starts that write
  reservations, tags, events and `Random` draws that the next brain reads, and searches mixed
  with state changes.
- **Measured (Linux, default tweaks, speed 3; the runs were flagged noisy):** brains are
  9–10% of the main thread on all three colonies (3.9 ms of 38 on the late-game colony, 2.2 of
  25 on the 200-Duplicant colony, 7.0 of 68 on the pile-heavy colony with 893 critters). The
  Duplicant's update is 75–85% of it, and its fetch update alone 35–69%; the 5 critter turns
  are 15–26%.
- **Which design first, if any:** none. If brains have to get cheaper, the measured way stays
  `brain-rate` (opt-in, changes timing) and, for pile-heavy colonies, `fetch-by-cell` (opt-in,
  exact but for ties).
- **Side findings, not parallel work:**
  - On the late-game colony about 0.84 ms of the Duplicant's sensors (Linux, by difference) is
    not in any sensor timed here; it is most likely the Bionic Duplicants' closest-item sensors
    (`ClosestPickupableSensor<T>`, generic, not timed separately). A serial scan, worth its own
    look.
  - Outside the scheduler, 31–49 chore searches a frame come from conveyor loaders and
    auto-sweepers (`ChoreConsumer.FindNextChore` with a solid transfer arm): 0.32–0.66 ms on
    Linux.

## How a brain turn runs (U60 766861)

`BrainScheduler.RenderEveryTick` runs inside `Game.LateUpdate`, among the other render-every-tick
updaters (`StateMachineUpdater.RenderEveryTick`). It runs the Duplicant group, then the critter
group. A group takes up to its count of running brains a frame (1 and 5), from its priority queue
first and then round robin. Robots with fetch and sweep chores take turns in the critter group
([brain-probes.md](brain-probes.md)).

`Brain.UpdateBrain` is two phases, then `MinionBrain` adds a third:

1. **Pre-update** (`onPreUpdate`).
   - Duplicant: `Sensors.UpdateSensors`, the sensors in the order `BaseMinionConfig` adds them:
     path prober (a no-op: the probe is asynchronous), safe cell, idle cell, pickupable, closest
     edible, assignable reachability, mingle cell, balloon stand cell; toilet; Bionic Duplicants'
     closest electrobank, oxygen canister and lubricant. The pickupable sensor runs
     `GlobalChoreProvider.UpdateFetches` and `FetchManager.UpdatePickups` (two job runs on the
     game's job threads, which the main thread joins and waits for).
   - Critter: `Navigator.UpdateProbe` (its path probe, on the main thread, in a 65×65 window),
     then the `PreBrainUpdate` callbacks of the monitor states it is in: food
     (`SolidConsumerMonitor.FindFood`), gas and liquid, condo, milk feeder, lure, threat,
     pollinate, stomp, shake-harvest, mosquito victim, surface air.
2. **Chores** (`Brain.UpdateChores`): `ChoreConsumer.FindNextChore`, then, when it found a
   better chore, `ChoreDriver.SetChore`.
   - `FindNextChore` refreshes the consumer state (its schedule block), collects each provider's
     chores with their preconditions run (`CollectChores`), sorts the successes
     (`Chore.Precondition.Comparer`, whose last key is the chore id), picks one (`ChooseChore`)
     and copies the snapshot.
   - **The game already runs part of this on its job threads.** A provider with more than 48
     chores (`ChoreProvider.CollectChores`, and `GlobalChoreProvider` for its fetches) splits
     them into blocks of 16 and runs `RunPreconditions` on the job threads. A worker runs only the
     preconditions marked `canExecuteOnAnyThread`. A context that passes them all but skipped a
     main-thread one is "incomplete", and the main thread finishes it in
     `MultithreadedCollectChoreContext.Finish` (`FinishPreconditions`), thread list by thread
     list. Every standard chore carries two main-thread preconditions (`IsValid`,
     `IsPreemptable`), and most work and fetch chores a third (`CanMoveTo`,
     `IsFetchTargetAvailable`), so most chores that pass the cheap tests come back to the main
     thread.
   - `SetChore` stops the current chore and starts the new one in the same call: the chore
     driver's state machine moves, the old chore ends (reservations released, events), the new
     one begins (its driver set, reservations taken, its state machine entered).
3. `MinionBrain.UpdateBrain` then checks two discovery flags (space, oil field) and may queue a
   message.

## Where the time goes

PerfProbe's `brainsplit.txt` mode (local, not committed): stopwatches as Harmony prefixes and
postfixes, patched at mod load (before the colony's first brain update, so the JIT has not yet
inlined `Brain.UpdateBrain` into the group loop), keyed by group, with counters for events
(`EventSystem.Trigger`), tag writes (`KPrefabID.AddTag`, `RemoveTag`, `SetTag`) and
`UnityEngine.Random` draws inside each phase, and the distance between the frame's critters.
Moono master (Dec 13 release build), U60 766861, Linux under WSL2, Xvfb 1280×720, default
tweaks (`brain-rate` off), speed 3, no autosave. Medians of 7 windows of 600 frames (the 4th to
the 10th). Each phase's time includes the stopwatches' own cost (about 1%, brain-probes.md).

| Linux, ms a frame | Late-game colony | 200-Duplicant colony | Pile-heavy colony |
|---|---|---|---|
| Duplicant brains, critter brains | 25, 1,073 | 204 Duplicants, 509 critters in the save | 67, 893 |
| Frame | 38.2 (31–44: noisy) | 24.7 | 67.6 |
| **Brain scheduler** | **3.91 (10.2%)** | **2.25 (9.1%)** | **7.00 (10.3%)** |
| · Duplicant update (1 a frame) | 3.31 | 1.68 | 5.91 |
| · · sensors | 2.51 | 1.16 | 5.10 |
| · · · fetch update (`UpdatePickups`), of it its job run | 1.35, 1.20 | 0.89, 0.81 | 4.84, 4.68 |
| · · · fetch chores (`UpdateFetches`) | 0.22 | 0.12 | 0.13 |
| · · · the other sensors | 0.94 (about 0.84 untimed: Bionic item sensors) | 0.15 | 0.13 |
| · · chore search (`FindNextChore`) | 0.82 | 0.40 | 0.60 |
| · · · of it precondition job runs | 0.44 | 0.23 | 0.27 |
| · · · the rest on the main thread (`Finish`, small providers, clearables, sort) | 0.38 | 0.17 | 0.33 |
| · · starting a chore (`SetChore`; starts a frame) | 0.03 (0.10) | 0.11 (0.55) | 0.12 (0.56) |
| · · contexts checked a search (succeeded) | 959 (58) | 224 (1.5) | 257 (5.9) |
| · Critter updates (5 a frame) | 0.58 | 0.58 | 1.06 |
| · · path probes | 0.03 | 0.08 | 0.04 |
| · · monitor searches (by difference) | 0.20 | 0.32 | 0.41 |
| · · chore searches | 0.18 | 0.10 | 0.33 |
| · · starting chores (starts a frame) | 0.16 (3.4) | 0.06 (1.3) | 0.27 (4.3) |

What the phases write, counts a frame:

| | Late-game colony | 200-Duplicant colony | Pile-heavy colony |
|---|---|---|---|
| Events: Duplicant sensors, Duplicant chores | 0.16, 0.96 | 0.68, 2.46 | 0.49, 3.82 |
| Events: critter pre-updates, critter chores | 0.10, 11.8 | 0.00, 4.9 | 0.00, 15.3 |
| Tag writes: Duplicant chores, critter pre-updates, critter chores | 0.09, 0.08, 4.0 | 0.95, 0.00, 1.7 | 0.50, 0.00, 5.0 |
| `Random` draws: Duplicant sensors, Duplicant chores | 0.005, 0.015 | 0.29, 0.18 | 0.10, 0.07 |
| `Random` draws: critter pre-updates, critter chores | 0.007, 3.6 | 0.00, 1.7 | 0.00, 4.9 |
| Frames where two of the 5 critters are within 16 cells (32, 64) | 99% (100%, 100%) | 90% (98%, 100%) | 99% (100%, 100%) |

- **The Duplicant's update is most of it** (75–85%), and in it the fetch update (35–69% of the
  scheduler), which already runs on the game's job threads. The job run's wall time includes the
  main thread's own share of the items and its wait for the rest; on Linux the wait is inflated
  by WSL2's slow wakes ([worker-wake.md](worker-wake.md): 156 µs a blocked wake, against
  about 29 µs on Windows).
- **The critters are 0.6–1.1 ms**, as [brain-probes.md](brain-probes.md) found (about 2% of the
  main thread at 40–50 fps). Their searches write almost nothing; their chore starts write
  events, tags and `Random` draws in every frame.
- **The critters of a frame are near each other**: round robin follows the brain list, which is
  in spawn order, so the 5 are often from one ranch or one herd.
- **Windows:** [one-percent-lows.md](one-percent-lows.md) measured the scheduler at 1.62 ms of a
  10.7 ms frame without a sim step on the late-game colony (U60, default tweaks), 2.81 ms in the
  slowest 1%. Against this run's 3.91 ms that is a ratio of about 0.4, used below for Windows
  estimates.

## Read and write sets

What each phase reads and writes, from the code. "Shared" means another brain, or another part
of the frame, reads or writes it too.

| Phase | Reads | Writes |
|---|---|---|
| Duplicant sensors: safe, idle, mingle, balloon stand cell | its path grid, `Grid`, the mingle cell tracker, its own tags | its own sensor fields; **`UnityEngine.Random`** (idle cell: a radius of 30–60 drawn every update; mingle and balloon cells: a random pick); the shared `PathFinderQueries` query objects and the abilities' idle mask (set and cleared around the query); events when a result changes (safe cell found or lost) |
| Duplicant sensors: pickupable | every fetch chore on its world, their destinations' path costs; every fetchable item (tags, storage, reservations, offsets) and its path cost | **the global per-update scratch**: `GlobalChoreProvider.fetches` and `FetchManager`'s per-prefab-group pickup lists, rebuilt for this Duplicant; the clearables' sorted list; fetch chores whose provider is gone are cancelled; the offset tables' caches |
| Duplicant sensors: closest edible, Bionic items | the pickup lists the pickupable sensor just built, the Duplicant's forbidden tags | its own fields; an event on change |
| Duplicant sensors: assignable reachability, toilet | assignables, path costs | its own fields; events on change |
| Critter pre-update: path probe | `Grid`, nav grids | its own path grid |
| Critter pre-update: monitor searches | the scene partitioner (plants, pickupables, attackables), feeders' storages, other objects' tags (`Creatures.ReservedByCreature`), path costs | its own state machine parameters, so **parameter transitions** (state changes, which toggle behavior tags and fire events); the partitioner's per-entry query marks and stale-handle removal; the static list pools; `UnityEngine.Random` in some (the climbable tree pick) |
| Chore search (both) | every chore of its providers and their preconditions' inputs: the chore's driver, priorities, schedule, red alert, rooms, assignments, skills, urges, tags, path costs and offsets, the fetch scratch above, selection (`IsMoreSatisfying` reads whether the Duplicant is selected) | its own snapshot lists; `context.data` (the fetch target picked); the schedule block; offset caches through path costs; chores cancelled when their provider is gone |
| Choosing | the sorted successes, the current chore | nothing |
| Starting the chore (`SetChore`) | everything the chore's begin reads | the old chore's end and the new chore's begin: drivers, reservations (pickupables, `ReservedByCreature` tags on food, condos, feeders, plants, eggs), tags, the chore driver's and the chore's state machines, events and their handlers, `UnityEngine.Random` in many states' enter (idle moves, emotes, attack waits) |

### What later brains in the same frame read

- **The critters among themselves.** A critter that starts eating reserves its food (a
  `ReservedByCreature` tag) in `SetChore`; the next critter's food search skips items with that
  tag. The same goes for condos, milk feeders, plants, eggs and pollination targets. Their
  searches also share the partitioner's query marks and the list pools, and every state enter
  may draw from the one `Random` stream.
- **The Duplicant and the critters.** The Duplicant goes first. Its `SetChore` can reserve items
  and start ranching, wrangling or egg chores that the critters' monitors and preconditions read
  in the same frame.
- **The Duplicant and the next Duplicant.** One Duplicant a frame, so none in the same frame. But
  the fetch scratch is rebuilt per Duplicant and read by its own chore search: two Duplicants
  could not run at once without a copy of it each.
- **The brains and the rest of the frame.** The sim sub-ticks (`Game.Update`) and the other
  render-every-tick updaters before and after the scheduler write chores (new, cancelled,
  reprioritized), storages, tags, reservations and the path grids handed over by
  `AsyncPathProber.TickFrame`. Animation updates and their events end chores and workables in
  the same frame.
  Rendering and present are the only main-thread phases that write none of it.

### `Random`

`UnityEngine.Random` is one stream for the whole game. Brains draw from it in both phases: the
Duplicant's idle cell sensor every update (its query radius), the mingle and balloon stand
sensors when they pick, and many critter and chore states when they are entered. So the order of
brain work against every other `Random` user in the frame is part of the result. A brain phase
moved to another thread, or to another point of the frame, would have to draw nothing, or take
its draws at its original place in the stream.

## Candidate designs

Each design keeps the game's decisions, events and `Random` draws in the game's order, or is
flagged otherwise. Savings are Linux main-thread ms a frame from the table above, upper bounds
before fork and join; "Windows" scales them by the late-game colony's Windows/Linux ratio for
brains (about 0.4, above). Part 3 of [one-percent-lows.md](one-percent-lows.md) prices a
millisecond off every frame at about +1.3 fps of 1% low on a launch at 32 fps of 1% low, about
1.5 times that at the re-profile's 39–42.

### A. The 5 critter brains' read phases on workers, applied in order

- **What would move:** each critter's path probe, its monitors' searches and its chore search,
  run for all 5 at once from the state at the start of the critter group; then, on the main
  thread in the game's order, each critter's results applied (the monitor parameters set, the
  chore started).
- **Exactness:** only with validation per critter, because critter *k*'s reads depend on what
  critters 0..*k*−1 wrote in their `SetChore` (reservation tags on food, condos, feeders and
  plants; state changes and their events), and on which 5 critters run at all (the priority
  queue is fed during the loop: a chore that ends can prioritize a brain, as can
  `critter-needs-first`). The searches are game code that sets state machine parameters as
  it goes (`FindFood` clears and sets its target edible, the lure and threat callbacks do the
  same), so the worker side means a pure copy of each of the dozen `PreBrainUpdate`
  callbacks, plus a serial fallback for every callback that is not ours to copy (mods add their
  own). Searches also mark partitioner entries with the shared query id and recycle static list
  pools, which would need per-thread versions.
- **How often a critter would have to be redone:** in 90% of the 200-Duplicant colony's frames
  (98–99% on the other two) two of the 5 critters stand within 16 cells of each other, so their
  food-search boxes overlap. Overlap is not conflict, but a validation coarser than per item
  would fail on most frames.
- **Verify mode:** run the game's callbacks and chore search after the apply, at the same
  place, and compare the targets, costs, chosen chore and snapshot.
- **Saving:** the read part (probes, searches, chore searches) is 0.41, 0.50 and 0.78 ms on
  Linux (late-game, 200-Duplicant, pile-heavy). Run 5 at once, at most four fifths of it comes
  off: 0.33, 0.40 and 0.62 ms, about 0.13–0.25 ms on Windows, before the fork and join and
  before the critters that have to be redone. Most frames would redo some.
- **Effort:** large (a copy of each monitor search, per-thread partitioner marks and pools, a
  dependency check per critter).

### B. More of the Duplicant's precondition checks on the job threads

- **What would move:** the main-thread-only preconditions that the game runs in `Finish` after
  its job run (`IsValid`, `IsPreemptable`, `CanMoveTo`, `IsFetchTargetAvailable`,
  `IsScheduledTime` and others), run on the job threads in the same job run, where their reads
  are plain field reads under Moono's engine (Unity's null test and transforms are safe to read
  from other threads there; see [parallel-main-thread.md](parallel-main-thread.md)).
- **Exactness:** the main thread waits during the job run and nothing else runs, so the state is
  fixed; a pure precondition gives the same answer on any thread. The successes are sorted
  with a comparer whose last key is the chore id, so their order does not depend on which
  thread produced them (the game already relies on this). Two things need care:
  - `failedPreconditionId`, which the Errands panel shows, depends on which preconditions a
    worker skips; a worker would have to report the index the game's split would have reported.
  - The lazy caches behind path costs (work offsets: `OffsetTracker`, the offset tables) are
    written on first read after a change; two workers could refresh the same one. They would
    have to be refreshed on the main thread first, which is part of the cost being moved.
- **Verify mode:** run the game's `Finish` beside it and compare each context (success,
  failed index, cost, `data`) and the sorted list.
- **Saving:** the main thread's part of chore collection, outside its job runs: 0.38, 0.17 and
  0.33 ms on Linux, 0.07–0.15 ms on Windows, as an upper bound. Only part of that is the
  main-thread preconditions; the rest is the serial collection of providers with 48 chores or
  fewer, the clearables and the list copies. The collection job already waits on its slowest
  items (20 items of 23 µs on 16 threads, [worker-wake.md](worker-wake.md)); more work in each
  item makes those longer.
- **Effort:** medium (an allow-list of the game's own precondition objects with a read audit
  of each, the offset pre-pass, the failed-index rule).

### C. Overlapping the brains with another main-thread phase

- Brains read what nearly every other part of the frame writes (above). The only main-thread
  phases that write none of it are rendering and present, which come after `LateUpdate`.
- Running the brains beside the render of frame *N* means running them on frame *N*'s end
  state instead of at their place in frame *N*+1, after its sim sub-ticks and the path grids
  it hands over. That moves them in time, the same kind of move that
  [one-percent-lows.md](one-percent-lows.md) ruled out for the sim step.
- Inside the scheduler, the only wait is the fetch job (below). Work that could fill it must not
  touch what the job reads (every fetchable, storage, tag, reservation and path cost) nor draw
  from `Random`, and must come after it in the frame. The critter path probes are the one
  candidate: their inputs (`Grid`, the nav grids, the critter's own position) are not written
  by brain updates. They cost 0.03–0.08 ms, and which critters run is not known until the
  loop reaches them.
- **Ruled out:** not exact, or under 0.1 ms.

### D. Speculating the next Duplicant's update and validating it

- The next Duplicant is known one frame ahead (round robin, when no priority brain is queued),
  so its sensors and chore search could run on a worker during frame *N* and be checked at its
  place in frame *N*+1.
- The check would have to cover the whole read set: every chore on its world and its
  preconditions' inputs, every fetchable item, storages, tags, reservations, schedules, room
  and assignment state, selection, and its own path grid, which `AsyncPathProber.TickFrame`
  replaces at the end of `Game.Update`. In a running colony some of that changes in every
  frame (items move, chores begin and end, 4 path probes are handed out a frame), so the check
  would fail nearly always, and it needs a write barrier on every writer, mods' included.
- The idle cell sensor's draw from `Random` is an input to its query, and the stream's position
  at the brain's place is not known a frame ahead.
- **Ruled out.**

### E. The fetch job itself

- It is already parallel: the game's job threads run `FetchablesByPrefabId.UpdatePickups` per
  prefab group, and the main thread works items too and then waits.
- [worker-wake.md](worker-wake.md) measured it on Windows (late-game colony): a run of 355 µs,
  68 µs of it waiting; the chore collection's run 133 µs, 84 µs waiting, from 20 items of
  23 µs on 16 threads. [u57-frame-inventory.md](u57-frame-inventory.md): running the largest
  groups first did not shorten the run (memory-bound).
- The Linux runs here see much larger job runs (0.8–4.7 ms a frame), partly because a blocked
  wake costs about 156 µs under WSL2, five times Windows', and partly because the pile-heavy
  colony's fetch update has far more items to check. [worker-wake.md](worker-wake.md) already
  worked on the wakes; what is left on Windows is about 0.15 ms of waiting a Duplicant update
  (68 µs in the fetch run, 84 µs in the collection run).
- `fetch-by-cell` (opt-in) cuts the job's work by checking each pile once.
- **Nothing new to build here.**

### F. Not exact, for reference

- `brain-rate` (shipped, opt-in): fewer brain updates a real second. It is the measured way to
  a lower brain cost (one-percent-lows.md).
- `more-critter-turns` (opt-in, 2026-12-25): the other way, more critter turns a frame on the main
  thread for colonies with thousands ([tweaks/more-critter-turns.md](../tweaks/more-critter-turns.md)).
- Fast Track's PickupOpts and ChorePriorityMode: fetch updates on worker threads during
  `World.LateUpdate`, its own scheduler (perf-mods-inventory.md: not exact).

## Mods

A string scan of the 3,221 downloaded mods (`out/ws`, 5,267 DLLs) for the methods the designs
would touch, then the decompiled sources where we have them (`out/local-tools/moddecomp`):

- **Scheduler and brain updates** (`BrainScheduler`, `Brain.UpdateBrain`): Fast Track (replaces
  the scheduler), CycleTrim (caps the critter group, `BrainGroup.RenderEveryTick`), Colony
  Performance Fixes, the multiplayer mods (Cooperative Colonies, ONI Together, Multiplayer
  Mod, ONI Coop and others, which hook decisions to sync them), Rephysicalized, Squirrel Wheel,
  Butcher & Fishing Stations, Wrangle & Carry, Just Fall Already!.
- **Chore search** (`FindNextChore`, `CollectChores`, `ChooseChore`): AI Improvements (a
  `FindNextChore` postfix and a `FinishPreconditions` postfix that changes `priorityMod`),
  Priority Master, Priority Restrictor, Direct Orders (`RunPreconditions`,
  `FinishPreconditions`), Delivery Temperature Limit and its forks, Supply to Closest, Proximity
  Matters, Better Dupe Assignment, DirectErrandAssignment, Strict Disallow, Zoned Auto Sweeper,
  Smart Drone "Prism", Dupe It Yourself, Applied Logistics Network.
- **Sensors and fetch updates**: CycleTrim (`PickupableSensor.Update`, the per-group
  `UpdatePickups`), Lag Fix (Fetch/Sensor/NavGrid), Efficient Supply, StaleFoodFirst, Sweepn't,
  Colony Cuisine, Jlib.
- **Custom preconditions:** 34 mods reference `canExecuteOnAnyThread`, that is, define
  preconditions of their own with their own thread flag. Design B could only ever move the
  game's own precondition objects, by identity.
- **Critter monitor searches** (`PreBrainUpdate` callbacks): Crabs flip Compost, Mutations:
  Cross-Pollinated, Rephysicalized, Morphs Not Included, Critter Gaseous Feeder (and food-search
  mods such as No Manual Delivery and StorageNetwork, which name `FindFood`).
- Six mods (MoreTek, MaxLevelUp, Fast climb fire pole, Water Sieve cleans germs, Slim Transit
  Tube Access, Atomic Bank Tweaks) match every name. MoreTek's source shows why: it ships
  copies of the game's classes (a copied `Brain`), not patches. They are not counted above.

Any design would stand down per method through `ForeignPatches.Find`
(`src/OniMoono.GameTweaks/ForeignPatches.cs`), the way every tweak does, on
`BrainScheduler.RenderEveryTick`, `BrainGroup.RenderEveryTick`, `Brain.UpdateBrain`,
`ChoreConsumer.FindNextChore`, the `CollectChores` overloads, `Context.RunPreconditions`,
`FinishPreconditions` and `DoPreconditions`, and (design A) each monitor callback it copies. The
multiplayer mods and Fast Track touch most of these, so a large share of modded play would run
the game's path anyway.

## Runs

All three as runq `linux-perf` jobs, owner `parallel-brains`, level `study`; each was started
noisy (2.3–3.7 cores busy outside runq), so the frame times are rough and the shares and counts
are what to read.

| Run | Job | When (local) | What |
|---|---|---|---|
| 200-Duplicant colony | j0023273 | 2026-12-16 14:25–14:28 | 10 windows |
| Pile-heavy colony | j0023274 | 2026-12-16 14:43–14:52 | 10 windows |
| Late-game colony | j0023275 | 2026-12-16 15:07–15:13 | 10 windows |

No Windows timing run: the saving bounds above are too small to be worth one. Local, not in the
repository: the probe (`tools/PerfProbe/BrainSplit.cs`, worktree `out/parallel-brains`, not
committed), the run script and the logs (`out/parallel-brains/out/r-*`).
