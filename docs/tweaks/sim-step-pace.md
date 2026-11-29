# Simulation not tied to FPS

Off by default (`sim-step-pace`, in the Changes gameplay group, not in `exact`).

**In the game.** The game steps its simulation five times a second, each step 0.2 s of game
time (`Game.SimEveryTick`). On a frame with no game time to step, which at normal speed happens
only above 60 fps, it also calls the simulation with no time (`UnsafeSim200ms(0)`). That call
reads the simulation's state back, so the frame waits for the step still running (a median
25 ms on a large modded colony on Windows). It also runs another pass of the simulation, about
10 ms of CPU each.

**With the tweak** those calls are left out, so the simulation is called only at its steps, as
the game already does below 60 fps and at speeds 2 and 3. Sub-ticks, errands and the steps
themselves run as in the game.

**What changes,** above 60 fps at normal speed: a change the game asks of the simulation (a dug
tile, a built tile, a door) shows when the next step's results come back. That is about 0.3 s
later than without the tweak (median 27 → 310 ms for a dug tile, at most about 0.4 s), as it is
below 60 fps. Paused, the game's calls still run, so tools used while paused show at once.

**Other mods.** While another mod patches `Game.SimEveryTick` or `Game.UnsafeSim200ms`, the
game's code runs (`sim-step-pace: off (...)` in Player.log).

**Measured** on Windows on a large modded colony at 1×, off against on in alternating segments
of one run: 112 → 220 fps, frame times p50 7.4 → 3.9 ms and p99 34 → 12 ms, the sim's CPU about
160 → 38 ms a step.
