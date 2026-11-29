# Incremental path probes

On by default, though it changes gameplay in one way (it is in the Changes gameplay group and
not in `exact`). Costs and reachable cells are the original's, but where two routes cost the
same a Duplicant may walk another one than in the original (Navigator builds the walking path
from the probe, PathGrid.BuildPath). It keeps about 0.9 MB a Duplicant (four bits of suit flags
a state, on a 640×404 world). It steps aside while Fast Track's Cache Paths is on (below).

**In the game.** Each Duplicant's path probe is the cost to every cell it can reach, which
errands and pathing read until its next probe. It is redone every few seconds, four Duplicants a
frame, on a separate thread.

**With `path-probe-repair`,** a probe from the same cell, nav type, suit flags and abilities as
the Duplicant's last one repairs that one instead:

- What changed since is found through the game's own writers: the nav grid's links, doors and
  their permissions, liquid and solid cells, tube entrances, suit checkpoints.
- The cells whose route changed or got worse are dropped with the cells reached through them,
  and found again.
- Cheaper routes spread as in the game's search.

Any other probe is the game's search. So is a repair that would redo half of what the last probe
reached (a door by the Duplicant's spot), because a search costs less then. The probes are not
delayed, and temperature and building checks are untouched.

**What differs from the original.** Where two routes to a cell cost the same, the game keeps the
one its search finds first, the repair the one it had or finds first. A Duplicant can then take
the other route of the same cost. The route it keeps can also change what lies beyond that cell:

- When the two routes carry different suit flags (one passes a suit checkpoint), the cells past
  it may cost more or less, or be reachable or not, depending on the flags.
- A step back the way the route came is never searched from a cell, so with the other route a
  cell next to it can be found at another cost.

Such a difference is what the game's own search gives with another search order, and lasts until
the Duplicant's next full search (when it moves).

**Verify.** With `ONI_TWEAK_VERIFY=1` every repair is checked against a new search. One that
answers otherwise is checked to be a result the game's search can give (each cell set from its
route, none reachable cheaper), and only a repair that is not counts as wrong. Every search is
also checked against the game's own on the same Duplicant. In a 200-Duplicant colony and a
late-game base-game colony (U60) none of about 10,700 repairs and 180 searches checked gave
another cost or reachable cell.

**Other mods.** It stands down for the session, logged once in Player.log
(`path-probe-repair: off (...)`), when another mod patches the probe or the methods it relies
on:

- Fast Track's **Cache Paths** does. Turn off Cache Paths to use this.
- Fast Track's **Background Pathing** only wraps two PathGrid methods in locks. The tweak checks
  that they answer as the game's and runs alongside it.
- With Fast Track's Fast Reachability on and its next chore priority set to Delay, Fast Track
  also patches the probe's work order, and the tweak stands down.
