# The sound pile fix

Many copies of one sound starting together let FMOD, the game's sound engine, pile up event
instances until its Studio thread runs out of CPU: the game then stalls in an FMOD call and falls
silent, or freezes for good (issue #51; [measurements](../research/vole-audio.md#the-two-sound-fixes-2026-11-04)).
The tweak is on by default, in the Bug fixes group and left out of `exact`.

**`fix-sound-piles`** limits how many copies of one sound start in one cell in one frame:

- **The limit.** A one-shot over the limit (3) of the same event, in the same cell, in the same
  frame, is not made.
- **What counts.** Only 3D one-shot events, played anywhere but the origin, where the game plays
  its menu, UI and screen sounds. Looping, 2D and UI sounds are never skipped.
- **What differs from the original.** Where many critters stand in one cell (1,500 Shove Voles
  in one cell start about 2,400 landing sounds a second, all at one point), only the first
  copies of each frame play. A pile sounds quieter, and the game doesn't freeze. Events that
  read the game's `objectCount` parameter see the copies made.
- **In normal colonies** it fires only where critters or Duplicants crowd one cell (a ranch, a
  fish tank). In the six colonies measured it fired only on sounds whose FMOD event plays one
  copy at a time anyway, so the copies it skipped would not have played.
- **The log.** Player.log notes how many it skipped, at most once a minute
  (`fix-sound-piles: skipped ...`).
