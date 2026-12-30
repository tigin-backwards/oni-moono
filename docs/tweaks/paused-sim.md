# Faster paused game

On by default (`paused-sim`, in the Simulation group, in `exact`).

**In the game.** While the game is paused, every frame still calls the simulation with no time
(`Game.SimEveryTick` calls `UnsafeSim200ms(0)`). SimDLL goes over every cell of every discovered
world for it, and the game reads the whole state back. The cost follows the size of the map and
the frame rate: on a map of 256,944 cells it was most of a paused frame.

**With the tweak** a paused frame calls the simulation only when something could have changed
(`PausedSimCore`):

- for 17 frames after the last frame with game time (the flow rate on the hover card is a total
  over 15 calls, and goes to 0 in a pause);
- for three frames after any message the game or a mod sends the simulation, and after a key or
  mouse press;
- on every frame the left mouse button is held (a tool being dragged);
- otherwise five times a second.

The first frame after a pause calls it before its own work if the last paused frame did not, so
play goes on from the state it would have had.

**How messages are noticed.** Everything the game asks of the simulation (a dug or built tile, a
sandbox brush, a new building's heat) goes through two functions of `Sim`. As the game's assembly
loads, the host makes them count (`SimMessageCount`), which covers mods too. A mod that calls
SimDLL through its own import is not counted; its change shows within 0.2 s.

## Measured

Windows, Vulkan, 1920×1080, no vsync, paused, the tweak switched off and on in one run (frames a
second in each stretch, in the order off, on, on, off, ...):

| Colony | Off | On |
|---|---|---|
| Early, 256,944 cells | 396, 382, 378, 216 | 986, 1107, 836, 637 |
| Mid-game | 354, 335, 305, 296 | 404, 382, 311, 336 |
| Late-game | 143, 228, 222, 264 | 278, 388, 293, 252 |

Other work on the machine made the late-game run uneven.

## What was checked

- **Calls with no time change nothing.** On two colonies on Windows (256,944 and 84,980 cells)
  every array the simulation hands back was compared over 600 paused frames each: elements,
  temperatures, masses, germs, radiation, back walls, building and debris temperatures, and the
  textures it fills. No value changed, there were no events, and the game sent nothing but the
  three messages each call sends.
- **Three calls are enough.** A dug tile, a placed tile, a tile's insulation and water each
  came back with the second call after the message. Debris from the dug tile sent messages of
  its own, which start the count again.
- **The flow rate goes to 0.** In a colony paused six times mid-play, the flow of every cell went to
  0 at once, 3 to 12 calls into the pause, and stayed there. With three calls a pause, the tweak
  delayed that by up to 3 seconds (found by CI's verify run).
- **Verify mode** (`ONI_TWEAK_VERIFY=1`): each frame the tweak would leave out calls the
  simulation, and its grids and textures must come back as they were.
- [`paused-sim.yaml`](../../tests/e2e/paused-sim.yaml) digs and builds in a paused colony.

**Other mods.** While another mod patches `Game.SimEveryTick`, `Game.UnsafeSim200ms` or
`Game.StepTheSim`, the game's code runs (`paused-sim: off (...)` in Player.log).
