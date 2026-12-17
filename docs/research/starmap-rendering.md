# The starmap's rendering: what an exact engine can leave out (2026-12-17)

Opening the Spaced Out starmap (`ClusterMapScreen`) on a late-game colony (cycle 17,077, 26
rockets, 142 debris hexes) raises the frame's draws from about 1,050 to about 3,050 (#216).
The question here: which of that work the engine can leave out or make cheaper without changing
a pixel. Two changes were built; the rest is measured or estimated below.

**Verdict.**
- **Two thirds of the starmap's draws are off the screen.** At the default zoom about 2,100 of
  3,000 overlay draws lie wholly outside the 1280x720 screen, 1,500 to 2,300 at the zooms and
  places a player pans to. Nearly all are the hex grid: each of the 561 hexes is a uGUI `Mask`
  whose fill draws twice (the stencil write, then the pop) next to two borders.
- **Built: off-screen overlay draws are left out** (`CanvasSystem.OffScreen`). Exact for color,
  depth and stencil, the masks' stencil write and pop included. About 1,900 draws a frame at the
  default zoom. 14.7 million draws left out were checked vertex by vertex and 80 frames pixel by
  pixel: none reached the screen, no pixel differed.
- **Built: animations are no longer baked when they move.** Klei's `BatchedAnimationUI` reads no
  vertex position, but every moving element was transformed and uploaded again each frame:
  about 160 elements and 100,000 vertices a frame. They now stay in their own space: 1,000
  vertices a frame. The starmap's pictures before and after are identical.
- **Windows: the open starmap's frame 23.5 → 19.0 ms** (speed 3, panned and zoomed, one launch
  each, the same build with the two switches off then on). Rendering 4.6 → 2.4 ms a frame; the
  closed map unchanged (10.2–11.6 ms either way).
- **Not built.** Leaving out off-screen animations needs their boxes: the cull-anim-batches
  tweak (merged) computes them for world batches only; extending it to UI batches would save
  about 200 draws, about 0.2 ms. Merging the animations' draws
  needs their per-batch textures in one binding (bindless). The hex masks' stencil draws cannot
  be elided cheaply. The canvas walk's +2 ms (Linux) has no exact incremental path short of
  keeping each subtree's draws.

## The draws

`ONI_CANVAS_CENSUS=1` (with `ONI_CANVAS_OFFSCREEN=0`) logs the overlay canvases' draws by kind
every 300 frames: by their mesh's bounds on the screen for shaders that place vertices where
the mesh does, by their object's position with a 150-pixel margin (marked ~) for the others.
Linux, 1280x720, the starmap open at its default zoom, a frame:

| Kind | On the screen | Off the screen | What they are |
|---|---|---|---|
| UI/Default | 463 | 964 | hex `Border` and `BorderAccent` (434 each off), backgrounds, icons, path ends |
| UI/Default, `Mask` stencil write | 125 | 436 | the hexes' `Fill` |
| UI/Default, pop | 115 | 434 | the same fills, restoring the stencil |
| `Klei/BatchedAnimationUI` ~ | 125 | 212 | visualizers (104 off), debris swaps (about 90), rockets |
| TextMesh Pro | 95 | 52 | name labels |
| In all | 923 | 2,098 | |

Panned and zoomed as `starmap.txt pan` does (zoom 50 to 150, four places): 1,500 to 2,230
UI/Default draws and stencil draws off the screen, 105 to 326 animations.

Inside the open map no draw tests the stencil: the hex masks mask nothing that is drawn. Their
stencil writes and pops only divide the draw order.

## 1. Off-screen draws (built)

An overlay canvas draws in screen pixels and Unity culls none of its elements; uGUI's `Mask`
does not cull, only `RectMask2D` does. The engine now leaves out a draw when:

- its shader is one of the layering's plain shaders (`PlainShaders`: vertex positions through
  `unity_ObjectToWorld` and `unity_MatrixVP` alone) without a TextMesh Pro vertex offset, and
- its baked mesh's bounds, through its object-to-world matrix (affine; else it is kept) and
  padded as the layering pads them, lie wholly left of, below, right of or above the
  projection's 0..width, 0..height.

**Why it is exact.** Such a draw rasterizes no fragment, so it writes no color, depth or stencil.
A mask's stencil write and its pop are draws like any other here: neither touches a pixel on the
screen, so the stencil there, and every later test of it, is what it would have been, children
of that mask included. The layering then orders the draws left; a barrier left out no longer
divides them. That is exact too: between two barriers still drawn, the non-barrier draws write no
stencil, so the screen's stencil is the same all along that stretch, and the layering's own rule
(two draws that share no pixel may swap) does the rest.

**Kept.** Draws that follow AsyncCamera's pointer layer (drawn elsewhere), every draw of a
super-sized capture (tiles of a larger virtual screen) and of `RenderOverlaysInto` (another
target), and camera and world-space canvases (not culled by this path).

**Where it is tested.** In `Item`, after the bake (a hit in the bake cache for a still element),
before the draw state, its property sheet and its draw record are made.

**Checks** (Linux, Mesa d3d12, `starmap.txt` with pans):
- `ONI_VERIFY_CANVAS_OFFSCREEN=1`: each draw left out tested vertex by vertex. 14.7 million
  draws in two runs (6.5 and 8.2 million), 0 reaching the screen.
- The same switch draws the overlay canvases again into a target of their own with and without
  the off-screen draws, in the layered order, every 120th frame: 80 frames, 0 pixels differed.
- `ONI_VERIFY_CANVAS_ORDER=1` beside it: 320 orders verified, 0 wrong.
- `tests/e2e/starmap-shot.yaml`, paused at the default zoom, before (`ONI_CANVAS_OFFSCREEN=0
  ONI_CANVAS_BAKE_UNREAD=1`) and after: 0 of 921,600 pixels differ, in both pictures. Two
  pictures of one run differ by 6,831 pixels (the map's animations play while paused), so the
  two runs drew the same frames.

## 2. Per-draw cost and merging

**What the animations' materials differ in.** Each `KBatchedAnimCanvasRenderer` has its own
material (`uiMat`) and copies into it, every `LateUpdate`, its batch's four data textures
(`instanceTex`, `buildAndAnimTex`, `symbolInstanceTex`, `symbolOverrideInfoTex`), their sizes,
the atlases and two floats (`CopyPropertyBlockToMaterial`). Every UI animation has a batch of its
own (245 UI batches with the map open), so the draws differ in bound textures, not just in
uniforms. Merging consecutive ones would need those textures in one binding (a texture array or
bindless indexing of the program's samplers), which the shipped `BatchedAnimationUI` programs do
not do. No exact cheap merge.

**What a draw costs us.** On Windows (Vulkan) the main thread records a draw in about 0.63 µs in
this scene (Record 0.59 ms for 1,009 draws with the map closed, 1.77 ms for 2,870 open). The device
thread's side is in `vulkan-draw-binding.md` (about 1.2 µs a draw on Vulkan, two thirds of it our
own bookkeeping); the main thread gathers, orders and records each.

**Letting the masks' draws join the layering.** Stencil writes and pops are barriers by design
(`load-screen-many-saves.md`), though stencil acts per pixel as blending does. Tried as a study
switch: the open map's draws went 1,093 → 533 items against about 848 → 566 without it, as the
animations (non-plain shaders, barriers too) still divide the order between nearly every hex.
Not kept.

## 3. Eliding a mask's stencil draws

A mask whose children all lie inside its graphic's opaque area could skip the write and the pop
only if the children's stencil test were also changed to pass (they test for the mask's value),
which changes their materials and their merging. For the starmap's hexes the question is moot in
another way: nothing drawn tests the stencil there, yet the stencil write is also the visible
fill, so only the pop (115 on the screen, a color mask of 0) could go, and only with a proof
that no later draw before the next clear reads the stencil the pop restores. Not provable from a
draw alone; about 0.1 ms. Not built.

## 4. The canvas build for the debris

`ONI_RENDER_TIMING` with the map open (Linux): the post-late canvas build (the walk that collects
draws, numbers elements for raycasts and records each element's place) goes from 0.59–0.63 to
2.5–2.75 ms: about 9,000 more objects walked (the map's 7,271 RectTransforms and the names'
2,674), about 0.2 µs each. It does not rebuild meshes or re-sort; it is one walk over the
hierarchy. Nothing in it is done twice: placement products are kept per element
(`RelativeCache`) and recomputed only for those that moved.

The rebuild that was more than needed is the bake (section 5): about 160 animated elements a frame
moved with their symbols and were transformed (100,000 vertices) and uploaded again, though their
program never reads the positions.

An incremental walk (keep each unchanged subtree's draws and skip it) would have to keep what the
walk sets on every element each frame (its placement for `hasMoved`, its depth when the sort
root renumbers, the hidden-subtree marks) and invalidate on transform moves below. Estimated
gain at most the walk's 2 ms on Linux, less the moving debris; not attempted.

## 5. Unread vertex positions (built)

`ShaderNative.ReadsVertexPosition` already sends such draws to the root canvas's space; now
`Item` also bakes them with the identity: their geometry is copied once and the cached bake is
used while geometry and color stand, however the element moves. Their mesh bounds then say
nothing of where they draw, which they never did for such a program; `PointerBounds` treats one
as unknown (the whole layer), as it treats a draw without bounds. `ONI_CANVAS_BAKE_UNREAD=1`
bakes as before.

Linux, the map open: elements baked 141.7–174.6 a frame (90,000–128,000 vertices) → 45–52
(1,000 vertices; the rest are UI/Default quads).

## Windows numbers

`tools/PerfProbe/starmap-win-pair.sh`: `starmap.txt` `4 900 600 pan quit` on the late-game
colony, 1280x720, unfocused, High priority, speed 3, default tweaks, `ONI_RENDER_TIMING=1` in
both launches. Before: `ONI_CANVAS_OFFSCREEN=0 ONI_CANVAS_BAKE_UNREAD=1`; after: the defaults.
The first open is left out of the means (its animations' batches are not made yet in either).

| | before | after |
|---|---|---|
| frame, map open (cycles 2–4, mean of each window) | 23.73, 22.70, 24.14 ms | 19.02, 18.67, 19.37 ms |
| frame, map closed (cycles 1–4) | 10.19–11.59 ms | 10.13–11.17 ms |
| rendering, map open (render timing, three windows) | 4.98, 4.33, 4.61 ms | 2.45, 2.49, 2.29 ms |
| of it, overlay batching | 2.78, 2.24, 2.53 ms | 0.90, 0.86, 0.82 ms |
| of it, recording | 1.77, 1.66, 1.66 ms | 1.15, 1.23, 1.07 ms |
| canvas draws gathered (left out) | 3,015, 3,146, 2,791 | 876 (2,140), 1,078 (2,049), 846 (1,947) |
| frame draws | 2,870, 2,995, 2,687 | 1,362, 1,517, 1,322 |
| vertices baked a frame | 127,000–181,000 | 600–4,000 |
| post-late canvas build | 1.95, 1.98, 1.73 ms | 1.68, 1.78, 1.52 ms |

The frame gains about twice what the main thread's rendering does (4.5 ms against 2.2): the
device thread records and uploads half as many draws and no longer uploads about 2 MB of
positions a frame.
