# Bionic item sensors and auto-sweepers (2026-12-16)

Two leads from [parallel-brains.md](parallel-brains.md) ("Side findings"), measured directly and
turned into two exact tweaks:

- about 0.84 ms of the Duplicant sensors' time on the late-game colony (Linux, by difference)
  sat in no timed sensor; most likely the Bionic Duplicants' closest-item sensors;
- outside the brain scheduler, 31–49 chore searches a frame from auto-sweepers
  (`SolidTransferArm`), 0.32–0.66 ms on Linux.

## Verdict

- **The Bionic sensors: confirmed, and cut by about two thirds.** The power bank sensor
  (`ClosestElectrobankSensor`) is the whole 0.84 ms: on the late-game colony each Bionic
  Duplicant's update scans about 2,480 power banks (2,346 of them in three piles of about 780)
  and costs 1.26 ms on Linux. `fast-closest-items` (on by default, exact) checks the items pile
  by pile from the cheapest bound and stops once no pile can beat the best: 0.45 ms an update.
- **The auto-sweepers: the chore searches are not the cost; the job before them is.** Once a
  game second every working sweeper runs `AsyncUpdate` on the job threads, handed out 8 at a
  time; a batch of 8 sweepers beside big piles holds the main thread while the other threads
  idle. On the pile-heavy colony the whole update (job and searches) took 15 ms of the main
  thread a game second (2.8–3.0 ms a frame, Linux). `fast-arm-batches` (on by default, exact)
  hands them out one at a time.
- The searches themselves (`FindNextChore` with a sweeper, 0.13–0.85 ms a frame on Linux) stay
  as they are: see "Not built".

## The colonies

Counted in the saves with the save editor (objects outside storage):

| Colony | Auto-sweepers | Conveyor loaders | Bionic Duplicants | Power banks (loose) |
|---|---|---|---|---|
| Late-game colony (Spaced Out, cycle 17,000+) | 278 | 193 | 12 of 22 | 2,346 in 7 cells (3 piles of ~780) |
| Pile-heavy colony (67 Duplicants) | 324 | 271 | 0 | 0 |
| Late-game base-game colony (15 Duplicants) | 422 | 310 | (base game) | 0 |
| A player's large colony (640×768, every DLC) | 367 | 266 | 4 of 28 | 23 |
| 200-Duplicant colony | 0 | 2 | 0 | 0 |
| A mid-size colony with daily reports | 69 | 62 | 3 of 20 | 5 |

The pile-heavy colony is the one where sweepers cost most, not the one with the most of them:
its sweepers stand beside piles (about 250 items in reach each against about 60 on the
late-game colony). The player's large colony has 367 sweepers, but only about 45 of them work
(the rest are unpowered or disabled), so their update is small there.

## How it was measured

PerfProbe's `brainsplit.txt` mode from parallel-brains.md (local), extended:

- the closest-item sensors' `Update`, keyed by sensor type (patched on
  `ClosestPickupableSensor<Pickupable>`; the instantiations over reference types share one
  body), and, with `BRAINSPLIT_ITEMS=1`, counts of scans, items checked and path costs;
- the sweepers: `SolidTransferArm.BatchUpdate` (the whole update), `Sim` (each sweeper's chore
  search on the main thread), the chores evaluated, `FetchManager.FindFetchTarget` over the
  sweeper's item list and the list's length, and, with `BRAINSPLIT_ASYNC=1`, `AsyncUpdate`'s CPU
  time on the job threads and the partitioner entries it visits and keeps;
- with `ab.txt`, the times keyed by the side of the tweak's `Bypass` switch.

Moono master (this branch's release build), U60 766861, Linux under WSL2, Xvfb 1280×720,
default tweaks, speed 3, no autosave; medians of the 600-frame windows after the second. The
counters cost time of their own (the per-item ones about as much as what they count): the
times below come from runs without them unless marked.

## The Bionic sensors

What a Bionic Duplicant's update runs after the fetch update (`BionicMinionConfig` adds them;
`ClosestPickupableSensor<T>.Update`, U60 766861):

1. `GetForbbidenTags`: the Duplicant's forbidden items (the power bank sensor adds the
   batteries Bionics can't use).
2. `FindClosestPickupable`: every item with the sensor's tag on the Duplicant's worlds
   (`WorldInventory.GetPickupablesFromRelatedWorlds`, copied into a pooled list); for each,
   `FetchManager.IsFetchablePickup_Exclude` (amount left unreserved, forbidden, required tags,
   storage priority), then `Workable.GetNavigationCost` (the item's work offsets, the path
   cost of each); the first item of the lowest cost wins.
3. When no allowed item was found: the same scan again without the forbidden items, to show
   "in reach but not allowed".

The power bank sensor is always active; the oxygen canister and gear oil sensors only while
the monitors that use them need them.

| Linux | Late-game colony | Player's large colony |
|---|---|---|
| Bionic sensor updates a frame | 0.485 (12 of 22 Duplicants) | 0.147 |
| Power banks scanned an update | ~2,480 (`items checked` 1,208 a frame) | 23 |
| Path costs an update | ~2,350 | – |
| Second scans (nothing allowed) | power banks 0.005 a frame; gear oil every update (no gear oil on the colony, so empty) | power banks and gear oil every update |
| Power bank sensor, ms an update | 1.26 (2.25 with the per-item counters) | under 0.01 |
| Power bank sensor, ms a frame | 0.61 | under 0.01 |

So the untimed 0.84 ms of parallel-brains.md is the power bank sensor (its run had the probe's
own costs in the fetch update; here 0.61 ms a frame without the per-item counters). It grows
with the number of power banks (or, for the other sensors, canisters and gear oil) on the
Duplicant's worlds times the Bionic Duplicants' share of brain updates. It allocates nothing
but a `HashSet` when nothing is allowed and the oxygen sensor's forbidden set.

### fast-closest-items

The bound: an item's work offsets, while its `OffsetTableTracker` is on the item's cell and its
offsets are current (so `GetOffsets` would return them unchanged), were made by
`OffsetTableTracker.UpdateOffsets(cell, table)`, which keeps a subset of the first offsets of
the table's rows. Its path cost is therefore never below the lowest cost over those first
offsets from its cell, and is -1 when they are all -1. The tweak groups the list's items by cell
and table (one bound each), checks the groups from the lowest bound with the game's own calls,
each in the list's order, and stops at a group whose bound is above the best cost found (or
equal, past the best item's place in the list). Items the bound doesn't cover (another
tracker, offsets not current) are checked first, in the list's order, exactly as the game
checks them: only their `GetOffsets` can change anything. Everything skipped only reads.

| Linux, late-game colony, one launch, in-launch A/B (12 segments of 18 s) | Game's scan | Tweak |
|---|---|---|
| Power bank sensor, ms an update | 1.26 | 0.45 |
| Items skipped (verify run) | – | 73% |

Verify (`ONI_TWEAK_VERIFY=1`, the game's scan run first and used): late-game colony 8,193 scans,
6.6 M items, 0 differed, and with the final build 6,145 scans, 5.1 M items, 0 differed. The
player's large colony ran 2,049 scans, all of them on empty lists (no charged power bank, canister
or gear oil on the Bionic Duplicants' worlds), so it checks only that the tweak leaves those
alone; the late-game colony is the Bionic-heavy save of the set.

The 25–27% still checked: in the final verify run every item was covered by a bound (0 not
covered) and a scan met 3.6 piles on average, so the checked items are all inside the piles that
can win: items earlier in the list than the winner, in its pile or one of equal bound, that the
Duplicant may not take (reserved, forbidden or in storage it may not take from). Checking them is
what decides which item comes first, as in the game. Not reduced further.

## The auto-sweepers

`SolidTransferArm` is an `ISim1000ms` with a batch updater: once a game second, for all
sweepers at once (`SolidTransferArm.BatchUpdate`, U60 766861):

1. A job (`SolidTransferArmBatchUpdater`, 8 sweepers a work item) runs each working sweeper's
   `AsyncUpdate`: its reach (81 cells, a line-of-sight test each, compared with the kept set;
   the reach counts `MinionGroupProber.Occupy`/`Vacate` when it changed) and its item list (the
   partitioner's pickupable and stored-pickupable layers over its 9×9 area, kept when
   conveyable, reachable and not reserved).
2. The main thread then runs each working sweeper's `Sim`: `ChoreConsumer.FindNextChore`
   (the fetch chores in its area from the partitioner's fetch chore layer, the reachable ones'
   preconditions, `IsFetchTargetAvailable` scanning the sweeper's item list), and
   `ChoreDriver.SetChore` when it found a better chore.

Conveyor loaders cost nothing of their own here: their storage's fetch chores are what the
sweepers find. Every working sweeper searches every game second, with or without a change
around it.

| Linux, a frame | Late-game colony | Pile-heavy colony | Base-game colony | Player's large colony |
|---|---|---|---|---|
| Sweepers in the update (working) | 18.5 (18.5) | 56.7 (48.3) | 31.7 (30.4) | 15.3 (1.9) |
| The whole update (`BatchUpdate`), ms | 0.48 | 2.99 | 0.22 | 0.03 |
| · its runs a frame, ms a run | 0.067, 7.1 | 0.175, 17.3 | 0.075, 3.0 | 0.042, 0.67 |
| · chore searches (`Sim`), ms | 0.26 | 1.02 | 0.14 | 0.01 |
| · the job (by difference), ms | 0.22 | 1.98 | 0.08 | 0.02 |
| Fetch chores evaluated a search | 3.0 | 4.6 | 2.6 | 3.0 |
| Items in a sweeper's list | 62 | 125 | 7 | 0 |
| Searches that found a better chore | 1.8% | 1.3% | 0.4% | 0% |

The pile-heavy colony with `BRAINSPLIT_ASYNC=1`: `AsyncUpdate` took 0.10 ms of CPU a sweeper
(28 ms a run over 276 working sweepers, 251 partitioner entries visited and 125 kept each) and
reach never changed. 28 ms of work on 16 threads would take under 2 ms; the run took about
10 ms of the main thread's time, as 35 work items of 8 sweepers each are as uneven as the piles
beside them.

### fast-arm-batches

Each sweeper is its own work item: `Reset` sets the count to the list's length and `RunItem`
runs one sweeper's update, the game's loop body. Same calls on the same sweepers, before the
same main-thread pass; a sweeper's update reads nothing another's writes (it writes its own
reach and list, and the shared reach counts by interlocked adds, as the game's threads already
do in any order).

| Linux, pile-heavy colony, one launch, in-launch A/B | Game's batches | Tweak |
|---|---|---|
| `BatchUpdate`, ms a run | 18.3 | 10.7 |
| of it the chore searches (`Sim`, 0.019 ms a sweeper) | about 5.2 | about 5.2 |

Verify (every sweeper handed out exactly once a run): late-game colony 640 runs, 177,920
sweepers, 0 wrong; pile-heavy colony 1,088 runs, 352,512 sweepers, 0 wrong; the player's large
colony 384 runs, 140,928 sweepers, 0 wrong.

## Windows

One `win-perf` launch each (Windows 11, Ryzen 7 9800X3D, RTX 3090), the colony unfocused on the
second monitor at High priority, speed 3, 1280×720, every default tweak, PerfProbe's
`brainsplit.txt` timing and `ab.txt` flipping the tweak's `Bypass` in 12 segments of 18 s after
30 s (A B B A ...).

| Windows | Game's path | Tweak |
|---|---|---|
| **Late-game colony, `fast-closest-items`** | | |
| Power bank sensor, ms an update | 1.10 | 0.35 |
| · a frame (0.48 Bionic updates a frame) | 0.53 | 0.17 |
| Frame rate, mean of 6 segments (median adjacent-pair ratio) | 68.5 | 78.7 (1.13) |
| 1% low frame, p99, ms | 52.5, 41.1 | 41.5, 34.5 |
| **Pile-heavy colony, `fast-arm-batches`** | | |
| The sweepers' update (`BatchUpdate`), ms a run (once a game second) | 14.1 | 9.0 |
| · of it the chore searches (`Sim`) | about 3.5 | about 3.5 |
| Frame rate, mean of 6 segments (median adjacent-pair ratio) | 22.2 | 23.1 (1.035) |
| 1% low frame, p99, ms | 97.1, 89.7 | 94.0, 87.3 |

- `fast-closest-items` saves about 0.36 ms a frame on the late-game colony, more than 0.2 ms.
  The frame-rate gain in that launch (13%) is larger than the time saved explains (about 3% of
  a 14 ms frame); one launch, so take it as noise until repeated. Colonies without Bionic
  Duplicants or power banks gain nothing and lose nothing.
- `fast-arm-batches` saves about 5 ms of the main thread every game second on the pile-heavy
  colony, about 0.6 ms a frame on average at its 22 fps and speed 3, and it shortens the frame
  that holds the update. On colonies whose sweepers have little in reach the job is short
  either way (the late-game colony's Linux run: 0.22 ms a frame of job).

## Not built

- **The sweepers' chore searches.** Most searches find nothing better (98% or more). Making
  them exact and cheaper means knowing that nothing a search reads changed: the fetch chores
  in the area, their preconditions (priorities, schedules, storage), the items in the
  sweeper's list and their reservations. A cheaper exact piece is `FindFetchTarget` over the
  sweeper's list: for a chore that matches by prefab, only items of those prefabs can pass, so
  a per-run index by prefab tag would skip the rest (0.42–0.60 ms a frame on the pile-heavy
  colony with the per-item counters, perhaps 0.1 ms on Windows). Left for later.
- **Skipping an idle sweeper's item list.** The list is read only by its own chore search; a
  sweeper with no fetch chore in its area never reads it. But it stays readable until the next
  update, and an earlier sweeper's chore start in the same pass can change what a later list
  would hold, so a lazy list is not the game's. Not exact.
- **The Bionic scans across updates.** Keeping the piles from one update to the next would
  need every change to the items' cells, trackers, reservations and storage. The per-update
  grouping is cheap enough.

## The same pattern elsewhere (2026-12-16)

Is there another scan, like the Bionic sensors', that checks many candidates and keeps the
closest or cheapest by path cost, where `fast-closest-items`' bound (a lower bound per cell from
the offset table, piles checked from the cheapest) would pay? Every caller of
`Navigator.GetNavigationCost` and `Workable.GetNavigationCost` in U60 766861 was read.
`FetchManager.UpdatePickups` is left out: `fetch-by-cell` covers it, and the game already costs
it once per distinct cell.

**No other candidate reaches 0.2 ms a frame on Windows on any of the colonies, so none is worth
building.** The times come from the study runs above (PerfProbe's `brainsplit.txt`: each
Duplicant sensor timed on its own, one Duplicant update a frame) and, for the 200-Duplicant
colony, from [parallel-brains.md](parallel-brains.md). They bound every candidate below 0.2 ms
on Windows, so no new run was needed. Windows is estimated at 0.4 times Linux, as in
parallel-brains.md.

| Candidate | Linux, ms a frame (late-game / pile-heavy / player's large / base-game / 200-Duplicant) | Windows, est. max | Bound exact? | Effort | Worth building |
|---|---|---|---|---|---|
| Critter food search (`SolidConsumerMonitor.FindFood`) | part of the critter monitor searches: 0.12 / 0.37 / 0.07 / 0.06 / 0.32 (every monitor together) | under 0.15 | doesn't apply | – | no |
| Fetch chores and sweep orders (`GlobalChoreProvider.UpdateFetches`, `ClearableManager.CollectAndSortClearables`) | 0.16 / 0.12 / 0.18 / 0.22 / 0.12 | 0.09 | no (a full sort) | small for a memo | no |
| Sweepers' fetch target (`SolidTransferArm.FindFetchTarget`) | 0.14 / 0.60 / 0.00 / 0.02 / – (with per-item counters) | about 0.1 | doesn't apply (no path cost) | see "Not built" | no |
| Closest food (`ClosestEdibleSensor`, `FetchManager.FindEdibleFetchTarget`) | 0.049 / 0.068 / 0.004 / 0.045 / – | 0.03 | doesn't apply | – | no |
| Toilet (`ToiletSensor`) | 0.004 / 0.023 / 0.013 / 0.014 / – | 0.01 | no | – | no |
| Bionic oxygen canister and gear oil sensors | gear oil 0.001 / – / under 0.001 / – / – | – | yes | none: already covered | done |
| Other single searches (listed below) | each 0.015 or less where timed | – | – | – | no |

What each scans, and why the bound does or does not fit:

- **Critter food search.** A critter's pre-update (5 critter updates a frame) runs `FindFood`
  when its target is gone: feeders in a 32×32 box, then plants, then the pickupables in a 16×16
  box (hundreds beside a pile). The first item of the lowest cost wins (`ProcessEdible`, `<`).
  But a critter's cost for an item is one path-grid lookup of a single cell
  (`GetCost(cell)`), not the cheapest of an offset table, so a per-cell bound costs as much as
  the check it would skip. The per-item work is the tag and diet checks, which decide the order
  among items of equal cost and must run in the game's order. The monitors together are
  0.06–0.37 ms on Linux; this one is a part of that. Mods: No Manual Delivery, Storage
  Network, MoreTek, Morphs Not Included, Creature Gas Feeder and others name `FindFood`.
- **Fetch chores and sweep orders.** Every Duplicant fetch update (one a frame) costs each fetch
  chore's destination storage (hundreds of chores) and every debris item marked for sweeping on
  every world (0–14 in these saves). It then sorts both lists with `List.Sort`, which is
  unstable. The chore search takes the first sweep order whose preconditions pass, so every
  cost feeds a sort whose order among equal keys depends on all the items. Skipping far items
  would change that order, so the bound is not exact here. An exact memo (one cost per
  destination, or per cell and offset table) would save part of 0.12–0.22 ms on Linux, under
  0.05 ms on Windows. A colony with thousands of marked items would make it larger; none of
  ours has them. Mods: Fast Track, Delivery Temperature Limit, Supply to Closest and Stock Bug
  Fix name `ClearableManager`; Fast Track, Supply to Closest, Prioritize Closer Errands, Resource
  Hub and others patch `UpdateFetches`.
- **Sweepers' fetch target.** This search returns the first item in the sweeper's list that
  passes `IsFetchablePickup`, with no path cost, so it does not have this shape. The prefab
  index in "Not built" is the cheaper exact change.
- **Closest food.** `FindEdibleFetchTarget` scans the Duplicant's pickup list, which the fetch
  update just built with its path costs already in it, and then the food rehydrators. There
  is no path cost to bound. Mods: Colony Cuisine, Diet Variety, Stale Food First, Resource
  Hub, MoreTek.
- **Toilet.** It scans every toilet (2–19), one single-cell cost each, and must call
  `IsUsable` on all of them for its "any usable toilet" flag.
- **Bionic oxygen canister and gear oil.** `ClosestOxygenCanisterSensor` and
  `ClosestLubricantSensor` are `ClosestPickupableSensor<Pickupable>`, whose scan shares its code
  with the power bank sensor (ARCHITECTURE D18). `fast-closest-items` already patches it, so it
  already covers them. On these colonies their lists are empty (no canisters or gear oil
  loose). Bionic Maintenance Tweaks patches `FindClosestPickupable`, and the tweak steps aside
  for it.
- **The rest.** Each scans a few candidates with single-cell costs, or none: critter condos
  (Critter Condo Fix patches `FindCondoTarget`), milk feeders, egg protection, lures, crop
  tending, seed planting, bee foraging, underwater breathing spots, auto-assigning an
  assignable, rescue and resuscitation, binge eating and aggression targets. The safe, idle,
  mingle and balloon-stand cell sensors walk the path grid instead (`PathFinderQueries`) and
  scan no items. None of these draws `Random` while it searches. The idle cell sensor draws a
  radius, but it is not a closest-item scan.

So the bound pays only where an item's cost is the cheapest of an offset table and the scan
keeps one winner: the Bionic sensors (built) and the fetch update (`fetch-by-cell`).

## Mods

The tweaks step aside per method through `ForeignPatches.Find`
(`src/OniMoono.GameTweaks/ForeignPatches.cs`):

- `fast-closest-items`: `ClosestPickupableSensor<T>.FindClosestPickupable` (both
  instantiations the game makes), `FetchManager.IsFetchablePickup_Exclude`,
  `Workable.GetNavigationCost` and `GetOffsets`, `OffsetTracker.GetOffsets`,
  `Navigator.GetNavigationCost` (both overloads).
- `fast-arm-batches`: `SolidTransferArmBatchUpdater.Reset` and `RunItem`.

## Runs

All runq jobs, owner `bionic-sensors`, level `study`; local, not in the repository: the probe
(`tools/PerfProbe/BrainSplit.cs`), the run scripts and logs (`out/bionic-sensors/out/`).

| Run | Job | What |
|---|---|---|
| Study, Linux | j0023278, j0023279, j0023280, j0023282, j0023287 | late-game, base-game, player's large, pile-heavy (counters), pile-heavy (`AsyncUpdate`) |
| A/B, Linux | j0023285, j0023295, j0023296 | late-game `fast-closest-items` (in-order, then grouped), pile-heavy `fast-arm-batches` |
| Verify, Linux | j0023284, j0023294, j0023297, j0023300, j0023302, j0023305, j0023306 | late-game (four builds), pile-heavy, player's large (two) |
| A/B, Windows | j0023299, j0023303 | late-game `fast-closest-items`, pile-heavy `fast-arm-batches` |
