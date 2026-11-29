# Partitioner slots held until the next scan

`partitioner-slot-quarantine` fixes a bug in the game's code (U59 and U60; issue #134, and Klei's
bug report r51270). It is on by default, in the Bug fixes group and left out of `exact`, as it
changes which internal slot a new scene-partitioner entry gets.

- **The bug.** The scene partitioner (`GameScenePartitioner`: what is where, by layer and 16×16
  node) keeps its entries in a `KCompactedVector`. Its handles carry a byte version: freeing one
  bumps its slot's version and pushes the slot on a stack, and the next entry added pops it at
  once. Removing an entry only marks its nodes dirty: the freed handle stays in their lists until
  `ScenePartitioner.Sim1000ms` scans the dirty nodes, once a game second, or a walk of the node
  meets it, and either drops it because its lookup fails. When one slot is freed and reused 256
  times before that, the version wraps back to the stale copy's, and the copy names the slot's
  new owner, in another layer. A pile of debris does it: each falling item adds and frees an
  entry (`Pickupable.AddFaller`), 512 times in a frame on a late-game colony. A fetch errand's
  stale handle then finds a falling item: the original logs ChoreConsumer.FindNextChore's
  "found an entry that wasn't a FetchChore" (the Auto-Sweeper is one place it shows). In Moono,
  `FetchAreaChore`'s gather of nearby errands reads the entry as an errand and crashes.
- **The fix.** A free still bumps the slot's version, so stale copies fail their lookup as
  before, but the slot goes to a list held back from reuse instead of the stack. After the
  next `Sim1000ms` that started after the free, which has cleaned every node the free marked
  dirty and so every copy of the handle, the held slots go back on the stack in the order they
  were freed. With `fast-partitioner-cleanup` the scan drops the same handles from the record of
  each node's removals. A slot's version so moves by at most one a scan, and no copy outlives
  the scan after its free.
- **Cost.** The slots freed within a game second are new slots for a while, 5 bytes each in
  the slot table, and a free appends to a list. On a late-game Spaced Out colony about 1,600
  slots a game second, at most 2,900 held at once: about 15 KB of slots and 12 KB of list.
  When 16,384 are held before a scan (a load frees hundreds of thousands of entries before its
  first scan; a paused game while the player deletes a lot), they all go back at once, so the
  slot table grows by at most that many (about 0.2 MB with the list). Each of them was freed
  once since it was handed out, so a slot's version still moves by one every 16,384 frees at
  most, and a wrap would take over 4 million frees before a scan. Unloading a colony drops what
  is held.
- **What else changes.** Only the internal slot numbers (handle values). The game saves no
  handles, the partitioner's lists keep their order of insertion, and its entry list is ordered
  by adds and frees, not by slot.
- **Tests.** `PartitionerWalkTests` model the slots and nodes with the tweak, with and without
  the cleanup tweaks' records. `tests/e2e/partitioner-slot-quarantine.yaml` (with
  `tools/SlotWrapTestMod`) frees a fetch-layer entry and then adds and frees another 512 times in
  one frame: in the original and with the tweak off, the 256th add's handle equals the freed one
  and a gather of the fetch layer returns the new entry; with the tweak, never.
