# Instant reachability

On by default, though it changes timing (it is in the Changes gameplay group and not in `exact`):
the answers are the original's, but they come sooner.

**In the game.** Once a game second, the game rechecks whether a Duplicant can reach each errand
and item it tracks (tens of thousands in a large colony, most of them items in storage). It
compares the object's cell and work spots with the cells the Duplicants can reach. A change,
such as a door locked or a tile dug, is seen up to a second later, at each one's next check.

**With `instant-reachability`** an answer is rechecked only when something it reads changes:

- A cell becomes reachable or unreachable for every Duplicant (found where the game updates its
  count of Duplicants reaching each cell).
- The object moves.
- Its work spots change.

The recheck is the game's own, on the frame of the change. So the reachable tag, the status
items and the fetch lists change as they do in the original, up to a second sooner. An object
whose cell or work spots come from code the tweak does not know (some mods' own) keeps the
game's once-a-second check.

**Verify.** With `ONI_TWEAK_VERIFY=1` every answer is compared with the counts every few frames
(`instant-reachability: ... N checks, M mismatches` in Player.log every 30 s).

**Other mods.** It stands down for the session, logged once (`instant-reachability: off (...)`),
when another mod patches the monitor, the counts or how an object's cell and work spots are
read. Fast Track's **Fast Reachability** does, and replaces the same check its own way.
