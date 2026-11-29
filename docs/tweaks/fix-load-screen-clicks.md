# The Load screen click fix

Each refresh of the Load screen (opening it, Load more, a conversion between cloud and local)
lists every save twice and reads each one's header four times.

**`fix-load-screen-clicks`** fixes a bug in the game's code (U59 and U60):

- **The bug.** Each refresh adds the colony list's click handler to the rows already shown
  again, without removing the old one. After k Load more clicks, one click on a colony of an
  earlier page builds that colony's list of saves k + 1 times in one frame (seconds for a colony
  of hundreds of saves). The last build stays on screen.
- **The fix.** A row keeps only the handler of the refresh that filled it.
- **What differs from the original.** The screen ends up the same, but the colony is built once
  a click. So the earlier builds' log lines (`Failed to find cluster ...` for a save of an
  unknown cluster) are not written, a mod patching `LoadScreen.ShowColony` sees one call instead
  of k + 1, and the rows those builds made and destroyed within the frame are not made.
- **Default.** It is on by default (the player's choice), but in the Bug fixes group and left
  out of `exact`, since the original does the repeated work.
- **Game updates.** It installs only where the Load screen still has the bug. When a game update
  changes `LoadScreen.AddColonyToList` or the fields the fix reads, or the method no longer adds
  the handler without clearing the button first, the tweak is left out with one line in
  Player.log (`fix-load-screen-clicks: left out, ...`).
