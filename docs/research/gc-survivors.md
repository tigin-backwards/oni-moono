# What survives a gen0, and why the pause is that long (2026-12-16)

The question: [frame-inventory-2026-12.md](frame-inventory-2026-12.md) measured one gen0 of
86–102 ms on Windows for the late-game colony, against 23–26 ms for November's steady gen0s
([gc-pauses.md](gc-pauses.md)). What does each one copy, who made it, and which old objects lead
the collector to it? Measurement only: nothing was changed.

**In short:**
- **December's 97 ms was the first gen0 in play after the load**, about 75 s in, with the 1.5 minutes
  of play the run had. It is near steady, not a load leftover: later gen0s on Windows pause
  33–49 ms (60–80 MB promoted), the first one 63 ms (127 MB) in this run.
- **What survives is the colony's new item entities.** About 10% of what play allocates
  survives a gen0, and about three quarters of that is new entities and their components:
  chunks split off a stack as it is picked up (`ElementSplitterComponents.OnTake`), resources the
  sim spawns (`Substance.SpawnResource`) and `EntitySplitter.Split`. They live minutes, so each
  gen0 copies all made since the last, and the next gen1 copies them again. They are the game's
  own objects; the original makes them too.
- **Rarer gen0s copy more each.** Survival is flat across the minutes between two gen0s, so
  bytes promoted per gen0 grow with the gap between them. The allocation cuts since November made
  gen0s rarer, not cheaper; promotion per minute is unchanged.
- **One heap marks a third or more of the survivors alone.** Card marking promotes nearly
  everything (cards: 90–97% of promoted bytes), and one of the 15 heaps marks 35–50% of it while
  the others wait at the next join: 6–9 ms of a 33–49 ms Windows gen0, about 18 ms of a Linux
  one. The likeliest source is the engine's `ObjectTable.slots` (one 33.5 MB array that holds every
  engine object, a reference to each new one), but the dump could not prove it.
- **The dependent-handle phase is not handle work.** 53,000 dependent handles, 72% of them
  `fast-smi-lookups`' table, but only 1,000 young. The time the trace gives that phase is the
  other heaps waiting for the busy one.
- **No exact, contained change reaches 30% of the pause.** Candidates and estimates under
  [What could change](#what-could-change).

## Method

- **Build:** the December inventory's (origin/master 60cdb4aac, release, game U60 766861 with
  every DLC, CoreCLR 10, Server GC with DATAS, 15 heaps), default tweaks, the late-game colony,
  speed 3, autosave off, PerfProbe's `alloc.txt` lines. Runs through runq (owner `gc-surv`, level
  `study`).
- **Windows** (`win-perf`: monitor 2, `--no-focus`, High priority, warm-up launch first): 660 s of
  play, the runtime's GC events in an EventPipe file
  (`Microsoft-Windows-DotNETRuntime:0x1:5`), 76 fps on average. The machine's memory was 97%
  in use by other work (97.5 of 100.5 GB at the end), see [the full collection](#a-full-collection-from-low-memory).
- **Linux** (a contained Xvfb player, 28 fps on a busy machine): from 100 s into play,
  `dotnet-trace` for 540 s with the GC keyword at verbose level plus
  GCHeapSurvivalAndMovement (`0x400001:5`, stacks on), then a heap dump. The survivor walk adds
  7–15 ms to each traced pause; the Linux pauses below include it.
- **Analysis** (local tools, not committed):
  - Pauses from SuspendEE to RestartEE.
  - Phases from the GC's join events (begin mark, the dependent-handle join after cards, the
    weak-handle and finalization joins, decide on compaction, relocate, done).
  - Mark time and bytes per root kind per heap (`GCMarkWithType`).
  - Survivors: each allocation tick's sampled object (about one per 100 KB a heap) checked
    against the next collection's surviving and moved ranges, weighted by the bytes it stands
    for. The sampled survivors agree with the GC's promoted bytes within 2%.
  - The dump: every object in gen1, gen2 and the large-object heap with references into gen0
    or gen1, by type and field, and the young objects they reach. Also the GC handles by kind
    and the dependent handles by type.

## Pauses per collection

**Windows, in play** (the load and `post-load-gc` left out):

| Time in play | GC | Pause | Promoted | Mark to the card join | Weak handles, finalization | Plan | Relocate | Compact and the rest | Cards: median heap / slowest heap | Busiest heap's card bytes |
|---|---|---|---|---|---|---|---|---|---|---|
| 75 s | gen0 | 62.6 ms | 128 MB | 29.0 | 2.1 | 4.6 | 16.9 | 9.3 | 25.1 / 29.1 ms | 17 of 123 MB |
| 152 s | gen1 | 123.0 ms | 64 MB to gen1, 511 MB to gen2 | 33.8 | 3.8 | 15.3 | 31.1 | 38.5 | 24.9 / 33.5 ms | 95 of 566 MB |
| 318 s | gen0 | 47.8 ms | 80 MB | 25.6 | 2.6 | 3.5 | 9.7 | 6.3 | 16.6 / 25.2 ms | 28 of 76 MB |
| 404 s | gen0 | 32.8 ms | 66 MB | 14.3 | 1.2 | 2.8 | 7.7 | 6.6 | 8.0 / 14.3 ms | 22 of 63 MB |
| 500 s | gen1 | 71.8 ms | 66 MB to gen1, 118 MB to gen2 | 29.9 | 6.9 | 6.9 | 14.7 | 13.3 | 9.1 / 29.5 ms | 78 of 179 MB |
| 588 s | gen0 | 48.9 ms | 60 MB | 15.9 (+4.4 suspending) | 13.7 | 2.4 | 6.0 | 6.5 | 11.1 / 19.3 ms | 22 of 57 MB |

Plus one blocking full collection of 1,376 ms at 209 s, see below.

**Linux** (traced with the survivor walk, a busy machine):

| GC | Pause | Promoted | Mark to the card join | Weak handles, finalization | Plan | Survivor walk | Relocate | Compact and the rest | Cards: median / slowest heap | Busiest heap |
|---|---|---|---|---|---|---|---|---|---|---|
| gen1 | 283.5 ms | 117 MB to gen1, 554 MB to gen2 | 75.6 | 31.0 | 36.2 | 21.4 | 58.1 | 58.5 | 51.2 / 77.3 ms | 84 of 659 MB |
| gen0 | 129.5 ms | 102 MB | 33.0 | 33.0 | 9.6 | 14.8 | 19.1 | 15.4 | 21.0 / 37.4 ms | 45 of 97 MB |
| gen0 | 88.3 ms | 96 MB | 33.4 | 12.3 | 7.5 | 6.7 | 14.7 | 9.1 | 19.6 / 37.8 ms | 46 of 91 MB |

- **Was December's pause steady?** No: it was the first gen0 in play (the run's 10 windows
  covered about 90 s, and the first window held the load's own collections). This run's first gen0
  in play promoted 128 MB in 63 ms. Later gen0s promoted 60–80 MB in 33–49 ms, and the gen1s
  that copy them on to gen2 took 72–123 ms. December's 97 ms against this run's 63 ms is launch
  and machine spread: both ran on a loaded machine.
- **Where the time goes in a steady gen0 (Windows):** marking to the card join is 33–54% of the
  pause, relocate 12–23%, compact 13–20%, plan 5–9%, weak handles and finalization 4–28%. Stack,
  handle and finalization-queue roots promote nothing measurable. Cards promote 90–97% of
  everything.
- **Suspension** is under 0.5 ms except twice (4.4 and 0.8 ms).

### A full collection from low memory

At 209 s into play the runtime ran a blocking, compacting gen2 (`InducedLowMemory`): 1,376 ms,
of which marking 410, the weak-handle and finalization phase 519, relocate 158, compact 188. The
machine had 3 GB of its 100 GB free, used by other runs; Windows signaled low memory and the GC
answered with a full collection, as in [gc-pauses.md](gc-pauses.md)'s "The first full collection
after an autosave". It is the machine's state, not the colony's, but it is the worst single pause a
player with little free memory meets: well over a second.

## What survives

**Linux, the two steady gen0s** (about 940 MB allocated before each, 96–103 MB survived, 10–11%):

| Who made it (the first game frame above the spawn path) | MB per gen0 |
|---|---:|
| `ElementSplitterComponents.OnTake`: part of a stack picked up, spawned as a new chunk (`prevent_merge`) | 21.8 |
| `Substance.SpawnResource`: resources the sim and buildings spawn | 19.9 |
| `EntitySplitter.Split` | 5.7 |
| `OffsetTableTracker.UpdateOffsets`: new `CellOffset[]` | 3.5–6.0 |
| State machines created (`CreateSMIFromDef`), parameter contexts, event subscriptions | 5–6 |
| Hatchings, crops, droppings, fabricators, ore chunks, butchering | 5–6 |
| `RemoteChore.CollectChores`: boxed `Chore.Precondition.Context`s (4.4–4.8 survive of 310–320 MB allocated) | 4.6 |
| path-probe-repair's `ProbeEvent[]`, `PLink[]` (tweaks) | 1–3 |
| Per-frame engine arrays (canvas merges, uploads) | under 1 |

By type, the largest: `Pickupable` 9.5, `Clearable` 5–7, `GameObject` 5–6, `Transform` 4–6,
`CellOffset[]` 3–6, `HashSet<Tag>` and its entries 4–7, `Context` 4–5, `Prioritizable` 3,
`KPrefabID` 3, `PrimaryElement` 2–3, `KSelectable` and `SimTemperatureTransfer` 2–3 each. By
owner of the types: game 70%, engine and UnityEngine facades 14% (mostly `GameObject` and
`Transform`), BCL collections and arrays 13%, tweaks 3%.

**By age:** of what survived, about 13 MB was allocated in the last 10 s before the collection,
then a flat 4–6 MB for every 10 s back to the previous collection, 3 minutes before. Whatever is
made in play lives longer than the gap between gen0s. The dump agrees: gen1 held 41,640
`Pickupable`s, each with its `Clearable`, `KPrefabID`, `PrimaryElement`, `Prioritizable`,
`SimTemperatureTransfer` and `KSelectable`, made since the last gen1 6 minutes earlier. The
gen1 that copies them on promoted 511–554 MB.

So a gen0's cost is the item entities the colony made since the last one. With collections
1.5–3 minutes apart, each copies 1.5–3 minutes of them. November's gen0s came every 45–60 s
and copied 41–47 MB. The bytes per minute are about the same, in fewer, longer pauses.

## Which old objects lead to them (cards)

A gen0 marks what roots and older objects reference. The cards are how it finds the older
objects that were written with young references. From the dump, the older objects with references
into gen0, by references:

| Source (generation) | References into gen0 | Objects |
|---|---:|---|
| `Chore.Precondition.Context[]` (large-object heap): the chore lists' arrays, each holding the boxed contexts of the last collection | 43,237 | about 30 arrays of 150–270 KB, 1,400–1,550 young references each |
| `Dictionary<int, SBOVector4<EventSystem.Entry>>` entries (gen2, gen1): event subscriptions | 21,391 | 788 tables |
| `ObjectTable.slots` (large-object heap): the engine's table of every engine object | 13,356 | one `object[]` of 4.19 M slots, 33.5 MB, 2.77 M in use |
| `ScenePartitionerEntry.obj`, `.callbackContext` | 4,300 | 3,128 entries |
| `EventSystem.Entry[]` (large-object heap, 21 MB) | 1,834 | one array |
| `ElementSplitter[]`, the reachability monitors' update bucket, scheduler entries, `KObject` and `KPrefabID` tables, `instant-reachability`'s table | 600–1,720 each | single large arrays and dictionaries |

- **Hot old objects written often: yes, a few large arrays.** The chore lists' 30 arrays take a
  new box in every slot at each chore collection (game code). `ObjectTable.slots` takes every new
  engine object in a reused free slot, so the new objects' references are spread over the
  33.5 MB array. The 21 MB `EventSystem.Entry[]` and the splitter and update-bucket arrays take
  each new entity.
- **The single-heap cluster.** One heap marks 22–28 MB of a Windows gen0 (35–50%) and 45–46 MB
  of a Linux one, and finishes its cards 1.5–2× after the others. A heap marks whatever it reaches
  first, through the whole young graph below it, so a large array that references a new entity
  before any other old object makes its heap mark that entity, its components and their
  collections. `ObjectTable.slots` references every new `GameObject`, `Transform` and component
  and is one object on one heap, which fits. The chore lists' 30 arrays reach only boxed contexts,
  4–5 MB. **Not proven:** the dump was taken 20 s after a gen0 (19 MB of live gen0), so it shows
  who points at young objects, not which card the collector scanned first.

## Dependent handles and the weak-handle phase

| Handles | Count |
|---|---:|
| Dependent (`ConditionalWeakTable` entries) | 53,131 |
| - `fast-smi-lookups` (`StateMachineController` → its kept answers) | 37,877 |
| - engine: `Action<MonoBehaviour>` → `MethodInfo` (the message delegates) | 7,135 |
| - `paged-path-grids` (`PathFinder.Cell[][]`, `PathGrid.ProberCell[][]` → page info) | 3,008 |
| - `StandardOffsetTracker` → `Pickupable` (game), MonoMod's reflection cache, `fix-table-scroll` | 1,169; 1,166; 1,535 |
| Weak short (texture, mesh and shader records; reflection) | 25,481 |
| Weak long (type caches, dynamic methods) | 17,530 |
| Strong, pinned | 131 |

By generation, 43,337 dependent handles have both objects in gen2, 6,563 in gen1, and fewer
than 1,500 touch gen0. The join events show the phase's time is not spent on them:

- The first dependent-handle event ends 3.5 ms after the slowest heap finishes its cards; the
  other heaps wait at that join from their own end of cards (Linux: 19.5 ms) until then. That is
  the "dependent handles" time of a per-root breakdown: waiting for the busy heap.
- In the finalization rescan, one heap arrives at the join 6 ms after the rest, again with
  nothing promoted. That is one heap's own work, likely its mark-stack overflow processing after
  a deep graph (an inference: the runtime's events do not say).
- On Windows the phase is 1.2–2.6 ms in two of the three steady gen0s (13.7 in the third).

So taking `fast-smi-lookups` off a `ConditionalWeakTable` would save well under 1 ms a gen0.

## What could change

| Candidate | Exact | Contained | Saves (Windows steady gen0) | Verdict |
|---|---|---|---|---|
| Spread the single heap's marking: keep `ObjectTable.slots` from being the first path to new entities (chunked tables allocated on different heaps, or slots that hold weak references while their objects are young) | the chunks yes; weak slots no (they keep objects alive) | no: which heap allocates a chunk, or which card is scanned first, is the runtime's choice | up to the gap between the slowest and median heap, 6–9 ms (15–20%), only if the cluster is this array's | not built: unproven source, uncertain gain, under 30% |
| Fewer dependent handles (`fast-smi-lookups` off its `ConditionalWeakTable`) | yes | yes | under 1 ms | not worth it |
| Reuse `OffsetTableTracker`'s `CellOffset[]` | needs every reader followed | game code | 3–6 MB of 60–80, about 5% | small |
| Keep `RemoteChore`'s boxed contexts between collections | not exact without following every reader (frame inventory) | game code | 4–5 MB promoted and the cards of 30 arrays, about 5% | small |
| Smaller engine records per entity (the `GameObject`/`Transform` facades, `BehaviourNative`; [live-managed-heap.md](live-managed-heap.md) candidate 3) | yes | no, large | about 14% of promoted bytes, a few ms | the existing design; not for this |
| Fewer entities (merging splits sooner) | no | – | most of it | changes game behavior |

Nothing reaches 30% of the pause exactly. The pause is the game's own entities, which live
minutes, copied once by a gen0 and again by a gen1. Allocating less per frame, as the November
batches did, spaces these copies out without shrinking them.

Not measured: the pile-heavy colony; a run on a machine with free memory, which
would not have had the 1.4 s full collection.
