# Conveyor bridge moves

When a conveyor bridge (or a conveyor meter, which is one) passes a whole item on, the game takes
the item off the rail and puts it back: the item is told it left storage and, in the same call,
that it is stored again. In between it loses and regains its Stored tags, gets a faller, a place
in its tile's item list, partitioner entries and a place in the save list, and loses them all
again. On a late-game colony that is about 50 µs for each item a bridge moves.

`direct-rail-bridges` (Simulation) is on by default but left out of `exact`, as the rails'
internal handles and the world inventory's empty lists differ (below). With it the item only
changes rail tile, as it does between two plain rail tiles. The tweak does by hand the few
things the round trip leaves behind:

- The tile the item is filed under.
- The event that weight plates and other sensors of that tile listen for.
- The conveyor overlay's look.
- For an egg, its incubation monitor's two notices.

A split item (a meter reaching its limit) is moved by the game's code.

What is the same: what the rails carry and when, masses, temperatures and heat exchange, germs,
freshness, eggs (an egg at 100% still starts hatching at a bridge, as in the game), the meter's
count, and the save file.

What differs:

- An item keeps its place in the rails' internal list instead of going to its end. With the
  Conveyor overlay opened or closed while two rail items overlap on screen, they may be drawn in
  the other order.
- An item Duplicants can reach is, in the game, listed as fetchable for the instant of the
  crossing. Nothing can fetch it in that instant, but the world inventory keeps empty lists for
  its tags because of it. With the tweak those lists are made when an item of that kind is
  first really fetchable. The amounts shown are the same.
- Internal handles (the fetch manager's, the partitioner's, the item's status-item order) differ.

What still crosses the game's way:

- A kind of item the colony has not discovered yet (the crossing can be what discovers it).
- Critters.
- Anything with a storage of its own.
- Items a mod has added a component or state machine to.
- Any item not in the state the rails leave items in.

The tweak turns itself off while another mod patches the bridge's update, the rails' add or
remove, or the item's and the egg's store handlers.

**Verify.** With `ONI_TWEAK_VERIFY=1` every other eligible move is made by the game's round
trip. The item after both kinds of move is compared with what the audit says the round trip
leaves (tags, storage, parent, position, rotation, filed tile, mass, temperature, germs, sim
chunk, overlay look, selectable, save list, listeners, faller, reservations, status items,
every state machine's state, freshness, the egg's amounts, discovered kinds, the rail's
contents and handle). On a late-game colony, 150 s at speed 3: 12,928 direct moves and 12,928
of the game's round trips compared, 0 wrong.

**Measured.** On that colony (Linux, speed 3) the bridges' update went from 2.56 to 1.46 ms a
game second and the rails' whole step from 5.72 to 4.35 ms.

The audit, row by row, is [research/rail-bridge-moves.md](../research/rail-bridge-moves.md).
