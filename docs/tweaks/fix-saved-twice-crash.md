# The fix for items saved twice

`fix-saved-twice-crash` fixes a bug in the game's code, in the original game as in Moono. It caused a
second crash in the colony of issue #242. It is on by default, in the Bug fixes group and left out of
`exact`.

- **The bug.** An item that is in two places at once, such as on a conveyor rail and in a building, is
  written to the save twice with one ID. After a load these are two items. The game finds an item's
  own timers' target by that ID, so the first copy's timers point at the second copy.
- **The crash.** When the second copy is used up, the first copy's rot timer points at nothing. The
  next time that food is eaten, cooked or goes stale, the game crashes with a `NullReferenceException`
  in `(VineFruit).Rottable.root.Fresh`, or the name of another food.
- **When.** The save has an item twice. The [Sweepy dock bug](fix-sweepy-dock-crash.md) makes such
  saves, and its fix doesn't repair the ones that exist. The log of a load says "KPID instance id …
  was previously used by … Conflict!".
- **The fix.** While an item's timers are restored, its ID means the item itself. Both copies stay in
  the colony, as in the original.
- **Check.** [`tests/e2e/fix-saved-twice-crash.yaml`](../../tests/e2e/fix-saved-twice-crash.yaml)
  saves two food items with one ID, loads the save and deletes one item, then the other.
