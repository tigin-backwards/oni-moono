# The destroyed item memory fix

`fix-destroyed-item-memory` fixes two bugs in the game's code (issue #228) that keep things in
memory after they are gone, in the original game as in Moono. It is on by default, in the Bug
fixes group and left out of `exact`.

- **Items.** `WorldInventory` lists every item that can be fetched, under each tag the item has
  when it is added. When the item is gone it is taken off the lists of the tags it still has. A
  destroyed item has lost `Reachable` by then: its `ReachabilityMonitor` stops first and removes
  the tag, then its `FetchableMonitor` reports the item gone. So the `Reachable` list keeps every
  item ever destroyed until the colony is closed or loaded again; `Fresh` and `Sealed` keep some
  too. Each is about 4 KB, with its components.
- **Labels.** `NameDisplayScreen` keeps a label (name, health bar) for each Duplicant and critter
  and removes those of the dead only while labels show: zoomed in, with no overlay. A colony left
  zoomed out keeps them all until the player zooms in.
- **How much.** A colony at cycle 14,046 with 38 Duplicants and 66 mods, played for 57 minutes
  (8 cycles): the destroyed items on the lists grew from 11,826 to 84,538, about 300 MB, and the
  dead critters' labels from 288 to 1,833. A mid-game colony without mods, after 10 minutes of
  play: 5,970 items on the `Reachable` list in the original game and 6,104 in Moono, for 4,346
  items in the colony.
- **The fix.** An item that can no longer be fetched is taken off every list. Labels of the dead
  are removed every ten seconds in any view.
- **Check.** [`tests/e2e/fix-destroyed-item-memory.yaml`](../../tests/e2e/fix-destroyed-item-memory.yaml)
  compares the `Reachable` list with the items there are.
