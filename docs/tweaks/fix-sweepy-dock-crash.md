# The Sweepy dock crash fix

`fix-sweepy-dock-crash` fixes a bug in the game's code, in the original game as in Moono. It caused
the crash in issue #242. It is on by default, in the Bug fixes group and left out of `exact`.

- **The bug.** A Sweepy's dock marks its items for sweeping, so that Duplicants empty it. When a
  Sweepy drops off part of a pile, the new item gets its mark just before the game finishes creating
  it. The game then clears the mark, but leaves the item on the list of sweep errands. An item
  without a mark is never taken off that list.
- **The crash.** An Auto-Sweeper puts such an item on a conveyor rail. It is still a sweep errand,
  so a Duplicant or Flydo takes it off the rail, and the rail goes on moving it too. The item can
  then be used up in one place while a critter feeder still lists it. The next hungry critter
  crashes the game with a `NullReferenceException` in `SolidConsumerMonitor.FindFood`.
- **When.** A Sweepy's dock is emptied by an Auto-Sweeper onto conveyor rails. In the save of #242
  this happened within a few cycles, with Moono's tweaks on or off.
- **The fix.** The item keeps its mark. It is swept from the dock as before, and the errand ends
  when the item is stored somewhere else.
- **Check.** [`tests/e2e/fix-sweepy-dock-crash.yaml`](../../tests/e2e/fix-sweepy-dock-crash.yaml)
  moves part of a pile into a dock and from there into a Storage Bin. Without the fix it is still a
  sweep errand there.
