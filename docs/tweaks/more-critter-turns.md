# More critter turns

Off by default (`more-critter-turns`, in the Changes gameplay group, not in `exact`).

**In the game.** Critters take turns deciding what to do, 5 a frame in a fixed order, however many
there are. With 9,000 of them at speed 3 and 7 fps a critter's turn comes every 350 game seconds.
Between turns it finishes its errand and then stands idle: it eats, seeks a groomer and flees
late, or not at all (#233).

**With the tweak,** as many critters get a turn each frame as a round of all of them within 15 game
seconds takes. The added turns take at most a tenth of the frame's time, by what turns have cost
lately (an average over some 20 frames), so the largest colonies may still wait longer than that.
Where the game's 5 are enough, nothing changes: that is up to 1,000 critters at speed 3 and 40 fps.

The turns are the game's own, in its order and on the main thread, only more of them a frame.
[parallel-brains.md](../research/parallel-brains.md) has why they stay there. The 15 seconds are
`brain-rate`'s floor: a Puft's meal lasts it 18, so one that eats once a turn stays fed (#85).

- With `brain-rate`, that tweak's cap applies to the raised count. Its own floor is the same
  round, so it never holds this one back.
- With `critter-needs-first`, one turn in 5 of the raised count goes to a critter in need.

**Measured** on Linux, 2026-12-25, a modded colony with 8,900 critters at speed 3, one launch with
alternating segments of 41 s: a round every 16 game seconds with the tweak (110 turns a frame,
11–15 ms) and every 350 without (5 turns, 2–3 ms). The machine was busy, and frames of 118–169 ms
varied more between segments of the same kind than the tweak changed them.

`tests/e2e/more-critter-turns.yaml` checks the round with 1,700 critters. For measuring,
`ONI_CRITTER_TURNS_SHARE=0.2` sets another share of the frame and logs the turns, their cost and
the round every 20 seconds.
