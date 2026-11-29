# The colony snapshot fix

`fix-timelapse-snapshots` fixes the images the game's Timelapser writes: the colony snapshots in
`RetiredColonies` (every cycle up to cycle 50, then less often) and a save's colony preview.
It is on by default, in the Bug fixes group and left out of `exact`: it changes those images,
and nothing else.

The Timelapser moves the cameras to the snapshot's position and size at the end of one frame and
renders into its image (512×768 by default, 2:3) at the end of the next. That frame's own updates
set up the post-effects for the screen (16:9), 2.67 times wider than the image:
- `Game.LateUpdate` sets `_WsToCs` and `_WsToCcs`, which map the screen to the grid's and the
  world's cells, from the screen's frame. The heat, cold, dust and radiation effects land at
  the wrong cells, and the build grid (`GridCompositor`) maps the left of the image to cells left
  of the grid. There its grid pattern keeps the sign of a negative cell and draws the full grid
  colour in every column: vertical stripes. The grid is on while a building is picked for
  placement, and the Timelapser waits only until no drag is under way, so a player who leaves a
  building picked gets the stripes in that cycle's snapshot.
- The light buffer, drawn by a camera of its own into a screen-sized texture, covers the screen's
  frame and is read with the image's coordinates: lights are squeezed 2.67 times sideways.

**Measured** on an early Spaced Out colony whose snapshot frame reaches left of the grid (the
pod at x = 124, the frame 2 × 170 cells high), in the original and in Moono without the tweak
(2026-11-10):

- With a ladder picked, the image's left 150 columns are covered with stripes. Their brightness
  steps 15 times more from a column to the next than from a row to the next, and they are 119
  levels brighter on average than the image. With no tool picked they are not.
- The two players' images agree to under 0.3% of pixels.
- The building preview (on the `Place` layer, which the snapshot's camera draws) did not show in
  the original's snapshot, nor did anything else that follows the pointer.

**With the tweak,** for the capture's render only:

- The grid compositor is off.
- `_WsToCs` and `_WsToCcs` are set for the image's frame (the base camera's position and size at
  the image's aspect, with `Game.LateUpdate`'s formulas).
- In the frame of the capture, the light buffer camera draws at the image's aspect. The screen
  is behind the Timelapser's freeze frame then, so a player sees no change.

Each of these is set back right after the render, also when it fails. In U60, which reads the
image back asynchronously, the readback is queued before they are set back.
