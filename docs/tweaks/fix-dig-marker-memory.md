# The dig marker memory fix

`fix-dig-marker-memory` fixes a bug in the game's code: a dig order under sand, mud or anything
else that can fall made a new copy of its marker's material every 2 game seconds and never freed
the old one, in the original game as in Moono. It is on by default, in the Bug fixes group and
left out of `exact`.

- **The bug.** In a late colony with many dig orders waiting, memory grows for as long as the game
  runs. A colony with 4,232 dig orders, 540 of them under falling material, gained about 270
  materials a game second at speed 3 in Moono, about 48,000 a minute of play; a player's log
  showed 6.9 million after 5 hours and the managed heap grown from 5.3 to 16.8 GB, until the
  machine ran out of memory. The original game, on the same colony, gained 40,700 materials a
  game minute and its process about 115 MB a minute.
- **Why.** `Diggable.OnSolidChanged` sets the marker's renderer to one of its shared materials
  (one per hardness: soft, firm, very firm, super-hard, undiggable), then `UpdateColor` reads
  `childRenderer.material` to color it. Reading `material` after a shared material was assigned
  copies it (Unity's documented behavior), and the copy the renderer held before is left to no
  one: Unity frees neither on its own, nor when the marker goes. While an unstable cell lies above
  the order, `PeriodicUnstableFallingRecheck` calls `OnSolidChanged` again every 2 game seconds.
- **The fix.** Before `OnSolidChanged` the tweak notes the renderer's material; after it, when
  the renderer holds another one and the noted one is a copy (its name ends in "(Instance)" and
  it is none of the marker's shared materials), that copy is destroyed. When the marker is
  cleaned up (dug, canceled), its last copy goes too. The renderer keeps the copy the game just
  made, with the color the game set, so markers look and compare as before (`OnReachableChanged`
  reads the current copy's color). Mods that tint or read the marker (CoopColonies,
  OniRetroEdition, DemolishNeutronium) reach the current copy through `childRenderer.material`,
  never an earlier one.
- **Numbers.** The same colony at speed 3 in Moono, a memory line a minute (its by-type part),
  the minutes after the first line: without the tweak 50,918, 98,983, 147,586 and 193,637
  materials (2.27 to 2.41 million engine objects); with it about 12,000 throughout (2.23 million
  engine objects, +3,000 in three minutes).
- **Checks.** [`tests/e2e/fix-dig-marker-memory.yaml`](../../tests/e2e/fix-dig-marker-memory.yaml)
  marks eight dig orders under sand and six under stable rock, walled in so no Duplicant reaches
  them, in an early colony: over 60 game seconds the original adds 480 materials and Moono with
  the tweak none, and the markers look as in the original (0.4% of pixels differ).
