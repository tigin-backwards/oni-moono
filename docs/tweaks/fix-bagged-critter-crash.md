# The bagged critter crash fix

`fix-bagged-critter-crash` fixes a crash in the game's code, in the original game as in Moono. It
was found with the save of issue #242, and is not the crash reported there. It is on by default, in
the Bug fixes group and left out of `exact`.

- **The bug.** A save holds the state of a critter that is wrangled or carried. After a load the
  game reads that state only when the critter's "bagged" errand starts. How to read it comes from
  the save's list of types, which the game clears each time it saves. If the errand first starts
  after such a save, the game reads the state from the wrong place and crashes with an
  `IndexOutOfRangeException` in `StateMachineSerializer.Entry.Restore`.
- **When.** The critter was bagged when the game saved, and its errand first starts after the next
  save. A colony with 24 mods, whose save had a carried critter, crashed this way in its second
  cycle.
- **The fix.** State that can no longer be read is left out: the errand starts as for a critter
  that was just bagged, so its five minutes until it frees itself start again.
- **Check.** [`tests/e2e/fix-bagged-critter-crash.yaml`](../../tests/e2e/fix-bagged-critter-crash.yaml)
  loads a critter whose bagged state is still unread, saves again and wrangles it. Without the fix
  the game crashes there.
