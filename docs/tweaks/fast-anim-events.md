# Animation events

Every frame the game's animation event loop visits each playing animation and reads its
controller: whether it was destroyed, its current animation and play mode (for the frame), and
its play speed. With `fast-anim-events` the loop is the same, entry by entry, but those inputs
come from a compact copy, refreshed whenever the game changes them (an animation started, queued
or swapped, a mode set, a controller destroyed, an animation's events restarted).

**Other mods.** It stands down for the session, logged once (`fast-anim-events: off (...)`),
when another mod patches the loop or the methods it copies or reads (`PlayEvents`,
`StopEvents`, the frame index, the play speed). That is checked at the first frame in a colony.

- A postfix alone keeps it on, except on the methods it copies or reads.
- On the methods whose changes refresh the copy only a finalizer counts. The refresh is marked
  after anything else a mod's patch does there (Fast Track's animation options patch one).

**Verify.** With `ONI_TWEAK_VERIFY=1` every entry's copy is compared with the controller's own,
and differences are logged.

A mod that writes an animation's play speed directly, without restarting the animation, isn't
seen until the animation next changes. On screen its events stay within 0.01 s of it (each frame
the game resets their clock to the animation's once the two differ by that much); off screen
their timing drifts from the animation until it next changes.
