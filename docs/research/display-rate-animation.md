# World motion at the display's rate (2026-12-16)

The question: the smooth camera ([smooth-camera.md](../tweaks/smooth-camera.md)) moves the view
at every display refresh, while everything in the world (Duplicants, critters, debris, animation
frames, liquids, gases, the HUD) changes only at the game's frame rate. On a 144 to 280 Hz
monitor with the game at 60 fps or less, the camera glides and the world's content steps. How
much would moving the world's content at the display's rate gain, what would it cost, and is it
worth building as an opt-in Moono Tweaks option?

Nothing landed with the study. The source reading is U60-766861 (the oni-archives `norm` tree)
and master at 236f188ad. The judder figures are a model of a walking Duplicant replayed on real
display-thread traces from the 280 Hz study (below, [Method](#method)); no new runs were made.

## Verdict

- **The gain is large where it applies.** A walking Duplicant on a 280 Hz monitor steps about
  200 % off an even motion (jitter) with the game at 60 fps, and about 440 % at 15 fps. Predicted
  per refresh from its walk, the same Duplicant is 22 to 42 % off, the floor the camera itself has
  at 280 Hz on this PC (late flips). On a 60 Hz monitor at 15 fps it goes from 185 % to 44 %.
- **It is not only a high-refresh problem.** Duplicants and critters move in sim sub-ticks of
  1/60 game second, so at speed 1 they step at 60 Hz even when the game renders at 254 fps, and
  falling debris at 30 Hz. Any game frame rate below the refresh rate shows it too, so the
  late-game players the smooth camera already serves (15 to 30 fps) gain the most.
- **The discrete parts gain nothing.** 99 % of the game's 11,030 animations are authored at
  30 fps (below). A new animation frame shows when the game draws one; moving it per refresh
  without tweening the frames changes nothing. Liquids and gases change with the sim (200 ms).
- **The cheap designs don't exist for the case that matters.** The display thread does not draw
  the world: it moves and scales one flattened picture per game frame. Any per-object motion
  between game frames needs the moving objects drawn apart from the rest (a mover layer) and
  their motion handed to the display thread. Drawing the world per refresh is out of reach (a
  late-game frame takes 10 to 20 ms of GPU time).
- **Cost of the design that works (a mover layer with predicted positions):** an extra pass in
  the game's world render (estimate 0.3 to 1 ms of game-thread time, to be measured), about
  45 MB of GPU memory at 2560x1440, and a display thread that presents every refresh whenever a
  Duplicant walks on screen, also with the camera still (now about 60 presents a second there,
  then 280). 4 to 8 weeks of work, Windows and Linux shaders, the sandbox's frame checks.
- **Risk:** name tags, status icons and selection markers drawn at the game's position detach
  from the Duplicant by up to one game frame's step (10 px at speed 3, 60 fps, a normal zoom;
  40 px at 15 fps) unless they move with it; carried items need their parent's motion; mods that
  move objects in their own way get the game's position at the next frame.
- **Recommendation: conditional go.** A one-week spike, no player change: trace a Duplicant's
  real positions to check the model, and draw the visible Duplicants into a layer of their own
  through the existing separate-pass mechanism, to measure the game-thread and GPU cost. Build
  the option only if the pass costs at most 1 ms a frame (the smooth camera goal's limit) and the
  tags can follow. The full design is not worth starting before those two numbers exist.

## How the display thread makes each refresh

Read from `async-camera.cpp` (Windows) and `async_camera_linux.c` (Linux); they draw the same
picture.

- Each game frame hands over its world picture (the world camera's frame, lit), the HUD layer,
  the sky separation and the camera data (pose, trajectory, limits). The game renders these on
  its own device; the display thread has a device of its own (D3D11 on Windows, a second Vulkan
  device on Linux) and never sees the scene: no meshes, no animation atlases, no batches.
- Per refresh it draws one full-screen triangle that samples the handed-over picture moved and
  scaled to the camera's pose at that refresh, fills the uncovered edge from the world cache, the
  wider view or the colony photograph, blends the HUD layer and the hover-card layer over it, and
  presents (`Present(1, DXGI_PRESENT_DO_NOT_WAIT)`). It is a reprojection, not a redraw.
- It presents every refresh only while the camera moves. With the camera and pointer still it
  presents only new game frames.

So objects that move inside the world move with the picture they were drawn in: between two game
frames a walking Duplicant is carried along with the ground, then jumps by its walk when the next
frame comes.

**Drawing the world per refresh** would mean running the game's world render (KAnim batches,
tiles, liquids, lights, the post-processing) from a thread-safe snapshot on the display thread,
280 times a second. The world render costs 9.4 to 10.5 ms of GPU time at 1280x720 on an RTX 3090
(smooth-camera.md) and about 20 ms in a late-game colony at 2560x1440: a GPU that cannot draw
the game's frames at 100 fps cannot draw them at 280. It also needs the render decoupled from
the simulation, which [main-thread-rendering.md](main-thread-rendering.md) covers as a far larger
project. Not considered further.

## What moves on screen

Pixels per cell at 1440 lines: 1440 / (2 x orthographic size), so 120 px at size 6 (close), 60 px
at size 12 (a common play zoom) and 36 px at size 20 (the farthest zoom). Speeds below are in
cells per game second; speed 2 and 3 (`SpeedControlScreen.ultraSpeed` = 3) multiply them.

### Duplicants and critters: continuous, but in sub-ticks

`TransitionDriver.UpdateTransition` moves a looping transition (walk, climb, swim, tube, hover)
by `dt x transition.speed` toward its target cell and, past it, sets the position to the target
and starts the next transition. `BipedTransitionLayer` sets the speeds for Duplicants and rovers:
3.325 cells/s on floors, 2.5 on ladders, 15 sliding down a pole, 7 with a jet suit, each scaled
by Athletics and the floor tile; critters default to 2 (`EntityTemplates.moveSpeed`). The
Navigator runs in `SIM_EVERY_TICK`, sub-ticks of 1/60 game second
([frame-rate-dependence.md](frame-rate-dependence.md)), so a Duplicant moves in steps of
1/60 game second whatever the frame rate: at speed 1 never more often than 60 times a second.

A Duplicant walking on a floor at speed 3, at 2560x1440:

| Orthographic size | px/s | Step per game frame at 60 / 30 / 15 fps | Even step per refresh at 144 / 280 Hz |
|---|---|---|---|
| 6 | 1,197 | 20 / 40 / 80 px | 8.3 / 4.3 px |
| 12 | 599 | 10 / 20 / 40 px | 4.2 / 2.1 px |
| 20 | 359 | 6 / 12 / 24 px | 2.5 / 1.3 px |

At speed 1, a third of these, and never finer than 60 Hz steps (3.3 px at size 12).

A non-looping transition (a jump onto a ledge, climbing onto a ladder) is played by the animation
with the transform still, and the transform jumps a whole cell when the animation ends
(`navigator.transform.SetPosition(targetPos)`). Any interpolation of the transform must stop
there, or the sprite would slide a cell and snap back.

### Falling debris and liquid

`GravityComponents` step in `Sim33ms`: positions change every 33 game milliseconds, 30 times a
second at speed 1 at any frame rate. Falling liquid (`FallingWater`) is a particle system the
game updates per frame. Both accelerate, so a per-refresh prediction needs the velocity and the
gravity, and stops where they land.

### Pipe and conveyor contents

`ConduitFlowVisualizer` and `SolidConduitFlowVisualizer` place the blobs and items each frame
between the flow's 1 s steps (`Game.LateUpdate`, scaled time): they move at about a cell per
game second, 3 to 9 px per game frame at size 12 and speed 3 and 60 fps. Small and mostly seen in
the overlays.

### Animation frames

Parsed from the U60-766861 Linux build's asset files (every `anim.bytes`): 1,746 animation files
with 11,030 animations. Frame rates: 30 fps for 10,922, 60 for 65, 30.3 for 32, 12 for 7, 24 for 4.
Duplicant walks (`walk_loop`, `floor_floor_1_0_loop`) are 30 fps. `KAnim.Anim.GetFrame` takes
the frame index as `floor(elapsed x frameRate)` and the elapsed time is scaled game time, so:

- At speed 1 a new frame comes every 33 ms: each frame is held for 2 game frames at 60 fps, and
  for 4 to 9 refreshes at 144 to 280 Hz.
- At speed 3 the animation runs at 90 frames a second: at 60 fps the game shows every frame or
  every other one, never a frame twice.

The frames are discrete poses of a symbol hierarchy (each frame stores each symbol's affine
transform), so tweening them is possible in principle, but only by drawing the animation again,
the redraw ruled out above. Moving the whole sprite per refresh while its pose changes at the
game's rate is what a 60 fps game shows at 60 Hz, and fine.

### What stays at the game's rate on purpose

- Liquids and gases: cell textures from the sim's 200 ms state; the gas shader's motion is driven
  by time per frame and is slow.
- Buildings: in place, animations only.
- Build previews, the drag area and tool markers: snapped to cells by design. The pointer is the
  system's and the hover card already moves per refresh on its own layer.
- The HUD: menus and side screens. But name tags (`NameDisplayScreen`) and status icons follow
  Duplicants and would have to move with them (risks, below).
- The camera's follow mode: `CameraController.UpdateFollowTarget` eases the camera toward the
  followed object each frame. The smooth camera does not predict it (`normalPan` is false with a
  follow target), so the whole view steps at the game's rate while following a Duplicant.

## How much it would gain

### Method

A model of one Duplicant walking on a floor (3.325 cells/s, 60 px a cell), replayed on the real
timing of display-thread traces from the 280 Hz smooth-camera runs (`camera-trace.txt` of runq
jobs j0023245 to j0023259, 2026-12-16; RTX 3090, 2560x1440, sandbox, monitor 1 at 279.96 Hz and
monitor 2 at 59.94 Hz, during the scripted pans so the display thread draws every refresh):

- Each picture is placed on the refresh DXGI showed it at (`camera-smoothness.py`'s `place`), and
  a refresh without a new picture shows the last one (a late flip).
- The game's clock: each handover (`K` line) is a game frame; game time grows by speed x the
  frame's interval capped at 0.2 s, and the Duplicant moves in whole 1/60 game-second sub-ticks
  with the remainder kept, as `Game.SimEveryTick` does.
- **Now:** a picture shows the Duplicant where the last game frame handed over before it was
  drawn put it.
- **Sub-tick interpolation:** as now, plus the remainder of the sub-tick, so the position is the
  frame's time, not the last sub-tick's (design A below).
- **Predicted:** the frame's position plus the walk's speed times the time from the frame's last
  sub-tick to the refresh the picture is drawn for, at most 100 ms ahead (design B).
- Only steady stretches count: refreshes whose game frame came within 2.5 times the median frame
  interval of the one before (collections and stalls left out). Jitter is the docs' metric: the
  RMS of each refresh's step less the mean step, over the mean step. Held: refreshes the
  Duplicant did not move.

The model's "now" matches the theory for a sprite held k = refresh/frame rate refreshes and then
moved: a jitter of sqrt(k - 1), 192 % for 280 Hz at 60 fps (measured 196 to 209 %), 421 % at
14.6 fps (436 %), 173 % for 60 Hz at 15 fps (184 %).

### Results

Speed 3 (speed 1 within a few points; mean step 2.1 px a refresh at 280 Hz and 10 px at 60 Hz):

| Display, game | Now: jitter, held, p99 step | Sub-tick interpolation | Predicted |
|---|---|---|---|
| 280 Hz, 60 fps cap (two runs) | 196 %, 79 %, 13 px | 194 %, 79 %, 12 px | 22 to 25 %, 2 %, 4.3 px |
| 280 Hz, 30 fps cap (25 fps) | 346 %, 91 %, 30 px | 345 %, 91 %, 28 px | 42 %, 12 %, 4.3 px |
| 280 Hz, 15 fps cap | 436 %, 95 %, 43 px | 436 %, 95 %, 44 px | 38 %, 4 %, 4.3 px |
| 280 Hz, uncapped (254 fps), speed 1 | 202 %, 80 %, 3.3 px | 64 %, 18 %, 1.7 px | 23 %, 2 %, 1.4 px |
| 280 Hz, uncapped (254 fps), speed 3 | 96 %, 45 %, 6.7 px | 64 %, 18 %, 5.1 px | 23 %, 2 %, 4.3 px |
| 60 Hz, uncapped (59 fps) | 34 %, 5 %, 20 px | 32 %, 5 %, 20 px | 6 %, 0 %, 10 px |
| 60 Hz, 30 fps cap (24 fps) | 148 %, 64 %, 43 px | 148 %, 64 %, 45 px | 40 %, 13 %, 10 px |
| 60 Hz, 15 fps cap | 184 %, 75 %, 63 px | 184 %, 75 %, 63 px | 39 %, 4 %, 30 px |

- The predicted motion never stepped back in any run: a prediction bounded by the walk's target
  cell can stop short, not overshoot.
- What is left predicted is the display's own: at 280 Hz on this PC a picture shows a refresh late
  about every 109.5 ms (the open late-flip question in the smooth camera goal), a held refresh
  and a double step, the same 5 to 31 % jitter the camera has there. At 60 Hz it is 6 %.
- The 12 to 13 % held at 25 fps are the 100 ms limit on the prediction meeting frames longer than
  that; a longer limit trades them for larger corrections after a stall.
- The model has no cell ends: at each cell the game loses the rest of the sub-tick and a
  prediction bounded by the target cell waits there until the next frame unless the next
  transition is handed over too. That adds a short hold about 10 times a second at speed 3. The
  first step below measures it on real positions.

### What a player sees

On a sample-and-hold display an eye following a moving object sees it smeared or repeated over
the distance it jumps between updates ([Blur Busters](https://www.blurbusters.com/persistence-vs-motion-blur/)).
Today a walking Duplicant at speed 3 and a normal zoom is a 10 px step at 60 fps and a 40 px step
at 15 fps, on any monitor; the ground under it glides at 2 to 4 px a refresh while the camera
pans, so the Duplicant visibly shudders against it. Predicted, it moves 2.1 px a refresh at
280 Hz, like the ground. With the camera still, today's picture is exactly the original game's at
the game's frame rate; predicted, the moving objects glide and everything else stays.

Who gains: everyone whose game frame rate is below the refresh rate while watching Duplicants or
critters move, most for late-game colonies at speed 3 (15 to 30 fps), on any monitor. Players on
high-refresh monitors with a fast early-game colony gain at speed 1 and 2 too (60 and 120 Hz
sub-ticks). No one gains on the discrete parts (animation poses, liquids, gases, buildings).

## Designs, cheapest first

### A. Sub-tick interpolation in the game (no display-thread change)

Draw each moving object at its position plus its speed times the game time since its last
sub-tick (bounded by the transition's target), in the KAnim batch only; the transform and the
sim stay as they are.

- **Gain:** only where the game renders faster than the sub-ticks (game fps above 60 x speed): 202
  to 64 % at speed 1 with the game at 254 fps. Nothing at 15 to 60 fps, where it matters most.
- **Cost:** a few nanoseconds per moving object per frame; works without the smooth camera.
- **Risk:** low; the drawn position is at most one sub-tick (1/60 game second) ahead of the
  transform.
- **Effort:** days. It needs the same per-object motion data as B, so it is best built as B's
  first part, not alone.

### B. A mover layer with predicted positions on the display thread (recommended to spike)

1. **Game side, the layer.** The world camera's frame is drawn without the moving objects (the
   base, which goes into the world cache as now), and a second pass draws only them into a layer
   of their own, lit by the frame's light buffer, with whatever is drawn in front of them in the
   game's order (door frames, liquids, front building parts) cutting them out. Moono already
   splits the world camera's draws this way: `FrameRenderer` skips or keeps draws per property
   block for the sky separation (`SeparatingSky`, `VisibleInColonySky`), and
   `AsyncCameraView.AnimationRegistered` marks KAnim batches as they register (the orbital
   objects). Movers would be marked the same way, per batch (a batch holds many instances; one
   with a Duplicant in it goes to the layer whole, standing ones moving by 0).
2. **Game side, the motion.** Per visible moving instance: its screen rectangle in the layer, its
   world velocity and how long it holds (to the transition's target cell, or the next transition
   when the path has one; zero for non-looping transitions, teleports and anything whose last
   frame moved differently from its transition's rule), the game time of its last sub-tick, the
   game speed. Navigator transitions, `GravityComponents` (with gravity), carried items through
   their `KBatchedAnimTracker` parent. Up to 2,000 instances at 32 bytes: 64 KB a frame.
3. **Display thread.** Per refresh, the base moved by the camera as now, then one small quad per
   moving instance sampling its rectangle of the mover layer, shifted by velocity x (refresh time
   - its last sub-tick), clamped to its hold. A paused game or a stall stops them (speed 0, or the
   100 ms limit); the next frame lands them where the game has them, eased like a glide when it
   differs by more than 2 px.

- **Latency:** none added. Interpolating between the last two frames instead would show every
  mover a game frame late (17 to 67 ms), out of step with the camera and with clicks, and gains
  nothing over a prediction that cannot overshoot.
- **Memory:** one 2560x1440 RGBA8 layer is 14.7 MB; with the game's target, the handover copy
  and the display thread's copy about 45 MB (smaller windows less), plus 64 KB of instances.
- **Game-thread time:** a second pass over the mover batches and their occluders: dozens of draws
  in a colony with 30 Duplicants. Estimate 0.3 to 1 ms with the light compositor run on the layer;
  not measured. The smooth camera goal allows at most 1 ms a frame.
- **Display thread:** one more texture and a few hundred quads per picture, small next to the
  existing pass. The real cost is presenting every refresh whenever a mover is on screen, also with
  the camera still: 280 presents a second in place of about 60, more GPU and power, and every late
  flip at 280 Hz now shows on the Duplicants in still play as well (a 4.3 px double step every
  109.5 ms on this PC). Opt-in for that reason.
- **Artifacts:**
  - Name tags, status icons and selection brackets drawn at the game's position detach by up to
    one game frame's step (40 px at 15 fps, speed 3, size 12) and snap back each frame. They have
    to move with their owner: the name tags and status icons into the mover layer with the
    owner's motion, or the HUD layer split. This is the largest open item.
  - Two movers overlapping in the layer carry slivers of each other, as their quads are cut by
    rectangle. An instance-ID target fixes it but needs a change to Klei's animation shader
    (Vulkan runs Unity's shipped SPIR-V), so accept it first.
  - Occluders cut a mover where it was at the frame, off by the same step.
  - Lighting is the frame's: a Duplicant walking from a lamp's light into the dark changes
    brightness per game frame.
  - A click picks at the game's position, at most one step behind the drawn one (40 px at 15 fps
    against a 60 x 120 px Duplicant at size 12): rarely a miss.
  - Mods that move objects by their own code get no prediction (their motion does not match a
    transition) and show as today; mods that draw on Duplicants with their own meshes stay in the
    base and detach like the tags.
- **Follow mode** can then predict the followed object and ease the camera toward it in the
  display thread's rule, so the whole view glides. Alone (without the layer) it would trade the
  view's steps for the followed Duplicant's, as it is drawn into the base; not worth shipping by
  itself.
- **Effort:** 4 to 8 weeks: the layer in `FrameRenderer` with the light compositor, the motion
  collection, the handover and the sandbox's checks (`SandboxCameraFrame.Problem` for the new
  instance list), the Windows HLSL and Linux GLSL passes, the metrics, the tags.

### C. Velocity buffer and per-pixel warp

The game writes a velocity per pixel with the world picture and the display thread warps the whole
picture by it, as frame generation does ([frame-generation.md](frame-generation.md)).

- **Cost:** a 7 MB velocity target and a change to the animation shader to write it (a Moono
  variant of Klei's shader, on both renderers); one more texture per picture.
- **Artifacts:** what was behind a moving sprite is not in the picture, so its trailing edge
  ghosts or smears over up to one game frame's step (10 to 40 px). On sharp 2D art with outlines
  that is the artifact players notice most in frame generation. B has none, as the base is drawn
  without the movers.
- Not recommended.

### D. Draw the world per refresh

Ruled out above: the GPU time of one late-game frame (10 to 20 ms) is several refreshes at
144 to 280 Hz, and it needs the render decoupled from the sim.

## Interaction with the smooth camera

- B uses the same handover, clock and pacing as the camera, and the same easing for a frame that
  lands elsewhere. The world cache keeps the base only, so stale movers no longer smear into the
  cached ground (today a cached area can show a Duplicant a frame or more old).
- The camera's metrics extend naturally: a trace line per game frame with a chosen mover's
  position and per picture where it was drawn, scored by `camera-smoothness.py` as the view is.
- At 280 Hz the late flips every 109.5 ms set the floor for both. Finding their source helps the
  camera and the movers alike, and should come first: with movers, they show in still play too.

## First step

A spike of about a week, nothing for players:

1. A mover trace: the game logs a selected Duplicant's position each frame (beside `camera trace:
   G`), and a run at 280 Hz with the game capped at 60 and 15 fps replaces the model above with
   real positions, cell ends and transitions included.
2. A mover pass behind a test hook: draw the batches holding Duplicants into a layer of their own
   through the sky separation's mechanism in `FrameRenderer`, and measure its game-thread and GPU
   time in a late-game colony at 2560x1440 (one before/after pair, ≤15 min jobs).

Go on to B if the pass costs at most 1 ms a frame and a plan for the name tags and status icons
holds; otherwise stop, with A kept as a small option for high-refresh players at speed 1.
