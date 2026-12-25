# Critter turns

Off by default (`critter-needs-first`, in the Bug fixes group, not in `exact`). `brain-rate`
installs the same hooks for its critter cap.

**In the game.** Critters take turns deciding what to do, 5 a frame in a fixed order, so with
N critters each gets a turn every N / 5 frames: with 500 critters every 3.3 game seconds at
normal speed and 30 fps, but every 10 at speed 3 and every 20 at speed 3 below 15 fps. Two
things need turns more often than that:

- A critter that inhales its food (Slicksters, Pufts) starts one meal a turn. With thousands
  of critters at a low frame rate it stays hungry, so it never excretes.
- A critter that attacks on its own (Beetas, Pokeshells guarding their eggs, critters that
  hunt) looks for a target only on its turn. By the time it notices one, waits its 0–4 s and
  sets off, a Duplicant or critter passing by has gone.

**With the tweak,** such a critter is put in the game's own queue for the next turn, which the
game serves before the fixed order. No turn is added; the others wait that much longer.

- Ready to inhale or excrete: when its wait after a meal ends and it is hungry, and when it can
  first excrete.
- Ready to attack: a critter looking for a target with one it could take in its search box
  (41×41 cells, the game's own tests), or one under threat, once its last turn is older than
  it would be at normal speed and 30 fps (critters / 150 game seconds). Where turns come that
  often anyway, none is asked for. The target test is the game's own (`GatherThreats`); since
  U60 766087 it leaves out defeated targets, as the game does.

At most one critter is asked for in every 5 of the critter group's turns, for all needs
together, and none while the game's own queue still holds a call. Eating, excreting and
attacking share those asks in rotation. The game also queues a critter whose errand has ended,
so critters that eat more often take some more turns than those asked for. The critters that wait for one leave the queue when their
own turn comes first. At most 4 critters a frame are tested for a target; a test reads the
partitioner and the path cache, up to 50 entries, and allocates nothing.

Until 2026-12-24 only the turns to attack had that bound. In a colony with thousands of critters
that inhale their food, those took every turn: the others got almost none, and a critter called
to a grooming station waited behind them, as the game serves its calls from the same queue
(#233).

The critters it follows belong to one colony: each new game forgets them before its critters
start. Leaving a colony frees the critters' state machines without them leaving their states,
so none stops being followed then. Until 2026-11-19 they were kept after loading another
colony, and the first test of one threw every frame (#93). A critter whose test throws is now
dropped.

**Measured** on Linux with 12 Beetas, 500 other critters and a Pip that visits the Beetas for 8
game seconds every 30–40 (`tests/e2e/critter-threat-turns.yaml`), counts only:

- Speed 3, frames held to 15 a second (a turn every 20 game seconds): 2 stings (1 during a
  visit) without the tweak, 19 with it, from 97 turns asked in 600 game seconds.
- Normal speed at 28 fps (a turn every 3.5–3.7 game seconds): 33 stings without, 23 with; the
  tweak asked 13 turns in 450 game seconds, as the round was just over its gap.

In both, nearly every sting came in the Pip's first three visits: in this test later visits
rarely end in one, with or without the tweak.
