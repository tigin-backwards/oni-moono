# Accurate timing at low FPS

Off by default (`low-fps-timing`, in the Changes gameplay group, not in `exact`).

On long frames or at high game speeds, parts of the game run on the frame's time or real time
instead of the simulation's. This tweak holds the fixes for that, in three parts so far: the game
time cap, automation ticks and leak timing.
Each part checks for other mods on its own, so a mod that patches what one part relies on turns
off that part only, and the other stays on. Later fixes of this kind join this tweak as parts.
The cases are in [research/frame-rate-dependence.md](../research/frame-rate-dependence.md).

## The game time cap

**In the game.** `Game.SimEveryTick` gives the simulation at most 0.2 s of game time a frame
(its sub-ticks of 1/60 s; less than one is kept for the next frame) and drops the rest. The
frame's game time, `Time.deltaTime`, is the real frame time capped at 1/3 s and multiplied by
the speed: up to 1 s a frame at speed 3. Animations, the automation clock, `Time.time` and what
the game updates every frame advance by all of it, so on long frames they run up to 5 times as
fast as the simulation:

- Duplicants and critters finish what waits on an animation sooner (work, eating, jumps, ledge
  climbs), so they get more done per game second.
- Buffer and Filter Gate delays, and Limit Valve resets, last less game time.
- Timers on `Time.time` fire sooner: overheat damage (every 7.5 s), scald and cold damage
  (every 5 s), slimelung coughs, the 4 s window of temperature checks (below 3.75 fps at speed 3,
  Duplicants are then never Too Hot or Too Cold), Athletics from moves, algae dissolving.

**With this part** each frame's game time is capped at the simulation's 0.2 s while a colony
runs, so everything advances by the game time the simulation does. It acts only on frames
longer than that: below 15 fps at speed 3, 10 fps at speed 2 and 5 fps at speed 1. Above those
the game time is the same, bit for bit. `Time.time`, `smoothDeltaTime`, `timeSinceLevelLoad`
and the `FixedUpdate` steps follow the cap. `unscaledDeltaTime` and the real-time clocks stay
real, so the camera, menus and input are unchanged. The main menu and loading screens have no
cap. The cases are in [research/frame-rate-dependence.md](../research/frame-rate-dependence.md)
(cases 1-8, 11 and 18).

**Other mods.** While another mod patches `Game.SimEveryTick` other than with a postfix (it could
change the simulation's cap), this part is off and the game's timing stays
(`low-fps-timing: game time cap off (...)` in Player.log). The automation part stays on unless
it steps aside too.

**Measured** with this part on alone, on a Linux lane with a new colony
(`tests/e2e/frame-rate-probe.yaml`, `tools/FrameRateProbeTestMod`), 40 s of game time at speed 1 at about 220 fps (the target),
then about 51 s at speed 3 capped at 5 fps (`--max-frame-rate 5`), 2026-11-18. Counts, not
frame rates:

| Speed 3 at 5 fps, per game second the simulation ran | Without | With | Speed 1, 220 fps |
| --- | --- | --- | --- |
| `Time.time` advanced | 3.0 s | 1.0 s | 1.0 s |
| Automation ticks | 30 | 10 | 10 |
| A 10 s Buffer Gate's delay (100 ticks), in game time | 3.3 s | 10.0 s | 10.0 s |
| Overheat hits (Overheatable's rule) | 0.23 | 0.12 | 0.12 |
| Scald hits (ScaldingMonitor's rule) | 0.49 | 0.18 | 0.17 |
| A 1 s animation played once, again on its end (game time a play) | 0.41 s | 1.20 s | 0.97 s |

With this part, a step that waits on an animation still ends on a frame boundary, a frame after
its last frame (case 9 of the study): at 0.2 s a frame, a 1 s animation takes 1.2 s, as it does
at speed 1 and 5 fps without it (1.12-1.19 s).

At speed 3 and 60 fps, and at 20 fps (0.15 s of game time a frame), no frame was capped.

## Automation ticks

**In the game.** Automation ticks every 0.1 s of game time (`LogicCircuitManager.Refresh`, from
`Game.Update`), all of a frame's ticks before the frame's simulation sub-ticks. A frame of more
than 0.1 s of game time (below 30 fps at speed 3, 20 at speed 2, 10 at speed 1) holds two ticks
or more, run back to back. A signal that lasts one tick then turns on and off with no sub-tick in
between: buildings that react to the signal's change see both edges, but a pump, door or valve
switched on for one tick does nothing in it. At speed 3 that hides a third of one-tick signals
at 20 fps, half at 15 fps and two thirds at 10 fps.

**With this part** a frame's first tick runs where the game runs it, and each later one just
before the sub-tick it falls on, so a sub-tick follows each tick. The ticks are the game's own,
counted by its loop: as many, with the same clock left over. Frames with one tick, or one sub-tick
at most, run exactly as the game's. Network rebuilds, bridge lists and overload checks stay where
they are. It shares the simulation's loop with `sim-step-pace`; either can be on alone. Without
the game time cap, a long frame at speed 3 holds up to 10 ticks over its 12 sub-ticks, still a
sub-tick after each; with it, at most 2.

**Other mods.** While another mod patches `LogicCircuitManager.Refresh` or `RenderEveryTick`, or
`Game.SimEveryTick`, this part is off and the game's code runs
(`low-fps-timing: automation ticks off (...)` in Player.log). The game time cap stays on unless
it steps aside too.

**Measured** in the same runs, with this part on alone and with both: the share of automation
ticks followed by no sub-tick before the next one (a one-tick signal the simulation never sees),
2026-11-18.

| Speed 3 | Without | With |
| --- | --- | --- |
| 20 fps | 168 of 504 (33%) | 0 of 504 |
| 5 fps | 1,281 of 1,537 (83%) | 0 of 1,536 |
| 5 fps with the game time cap | 256 of 512 (50%) | 0 of 512 |
| 60 fps | — | 0 of 502, no tick moved |

Speed 1 at about 220 fps, the target, hid 2 of 402 ticks (on a hitch, a frame of over 0.1 s).
The plan costs about 70 ns a frame in the worst case (speed 3 at 5 fps, 6 ticks over 12
sub-ticks) and allocates nothing (`LogicTicksTests`); it moves the game's work, adding none.

## Leak timing

**In the game.** A solid tile damaged past 15% with more than 1 kg of liquid behind it leaks 1 kg
into the open cell on its other side, at most once a second per cell
(`WorldDamage.ApplyDamage` and `Update`). That second is real time (`realtimeSinceStartup`), so
at speed 3 a damaged tile leaks a third as often per game second as at speed 1, and less again
with mods that raise the game speed. It matters only while a tile takes damage more often than
once a second, as when liquid pressure cracks it (digging leaks nothing).

**With this part** the second is game time, read from the game clock, so a tile leaks at most
once a game second at any speed: at speed 1 as in the game. While paused, nothing damages tiles
and the window waits with the game clock, so paused frames are unchanged.

**Other mods.** While another mod patches `WorldDamage.ApplyDamage` or `Update` other than with
a postfix, this part is off and the game's real-time window stays
(`low-fps-timing: leak timing off (...)` in Player.log). The other parts stay on.
