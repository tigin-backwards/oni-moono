# Visual work for things off screen (2026-12-17)

How much of each frame's visual work is for objects outside the camera's view, whether skipping
it is exact, and what was built. The colonies are those of
[frame-inventory-2026-12.md](frame-inventory-2026-12.md): the late-game colony (cycle 17,077)
and the pile-heavy colony (cycle 15,305), default tweaks, the camera where the save left it.

## The short version

- **The game already culls most off-screen visual work.** Animation controllers outside the
  32-cell chunks around the view stop updating, their batches are neither written nor drawn,
  sounds are culled by distance, name labels and status icons skip what is out of view, the pipe
  meshes are built for the cells in view only. None of what is left is a large exact skip on the
  CPU side, with one exception.
- **The exception: animation batch draws.** The game queues a draw for every batch in the chunks
  around the view, and their mesh's bounds are infinite, so no camera culls one. On the
  late-game colony 460 of about 690 batch draws a frame hold nothing on screen; on the
  pile-heavy colony 1,220 of 1,600. The new tweak `cull-anim-batches` gives each draw a box
  computed from the same bytes the GPU reads, and the engine skips the draw in every camera whose
  view misses it. Exact: what reaches the screen is the same (verify: 0 of 88.5 M quads outside
  their box, 0 stale boxes in 730,000). Windows: −0.5 ms a frame (−5%) on the late-game colony,
  −3.1 ms (−7%) on the pile-heavy one.
- **The largest off-screen share is not exact to skip.** 78–87% of the animation updates
  (`KBatchedAnimController.UpdateAnim`, about 1.1 ms of the late-game colony's 1.3 ms on Linux)
  are for controllers in the chunks around the view but off screen. Whether a controller is in
  those chunks decides whether its animation clock runs, and that clock ends animations, which
  ends chores: tightening the area changes the game. Only the batch writes they cause are visual;
  deferring those was measured as an upper bound at −0.13 ms on Windows and is not built (below).

- **Windows, one launch per colony, tweak alternated in 8 segments:** the late-game colony
  10.28 → 9.79 ms a frame (97.7 → 102.2 fps; p50 9.34 → 8.61 ms), the pile-heavy colony 41.97 →
  38.92 ms (23.8 → 25.7 fps; p50 40.35 → 37.11 ms). Both runs drifted between segments (the
  pile-heavy one by 15 ms), so the pairs spread widely; three of four pairs favor the tweak in
  each.

## Method

- **A view-count probe** (PerfProbe's `offscreen.txt`, tools/PerfProbe/Offscreen.cs): each
  600-frame window it logs the camera's rectangle in cells; the animation updater's lists by
  kind (visible and within 4 cells of the camera's rectangle; visible, in a chunk the game counts
  as in view, but off screen: "margin"; not visible), with `UpdateAnim`'s calls and wall time by
  the same kinds (prefix and postfix timing, so its absolute figures carry the timer); the batch
  dirty marks by kind; the animation event entries by kind; the batch draws by their nearest
  controller's distance from the view; trackers, status icons, particle systems, pipes; and every
  script with a per-frame method by type, in and out of view.
- **Linux runs** (`linux-player` and `linux-perf` jobs, owner `offscreen-vis`): the release
  player at 1280×720 under Xvfb, speed 3, the camera where the save left it (late-game colony:
  orthographic size 8, a 28 × 16-cell view; pile-heavy colony: size 12.2, 43 × 24 cells).
- **CPU split:** the inventory's perf samples (`out/inv-dec`, the same build and setup) by
  method, times the probe's shares.
- **Windows:** one launch per colony with the tweak alternated in 8 segments of 20 s (PerfProbe's
  `ab.txt` on `CullAnimBatches.Bypass`), 1280×720 on monitor 2, unfocused, High priority, vsync
  off, speed 3.

## Off screen, system by system

Linux, ms a frame of the main thread (sampled), with the off-screen share from the probe.

| System | Late-game | Pile-heavy | Off screen | What already culls it | Exact to skip more? |
|---|---|---|---|---|---|
| Animation updates (`UpdateAnim`) | 1.31 | 1.61 | 78% margin, 17% not visible (late); 70% and 12% (pile) | Controllers outside the chunks around the view are suspended; moving ones keep updating their position | **No.** A controller's clock runs only while it is in those chunks (or moving), and the clock fires animation ends (`TriggerStop` → the animation queue → chores) and loop entries. A tighter area would end animations at other times. Only the batch dirty marks are visual (below) |
| Batch writes (`KAnimBatchManager.UpdateDirty`, `KAnimBatch.SetDirty`) | 0.42 + 0.28 | 1.15 + 0.35 | 3,200 of 4,400 dirty marks a frame are margin controllers | Batch sets outside the chunks are inactive (not written, not drawn) | No: measured as an upper bound, −0.13 ms on Windows, and not exact without per-camera hooks (below) |
| **Batch draws** (recording, culling, sorting) | ~1.1 of the render phase's 1.8 | ~2.6 of 3.8 | **460 of 690 draws; 1,220 of 1,600** | none: the batch mesh's bounds are infinite | **Yes: `cull-anim-batches`** |
| Animation events (`AnimEventManager`) | 0.47 | 0.83 | 2,840 margin and 1,630 not visible of 4,600 playing entries | Sounds are culled by distance inside `SoundEvent.OnPlay` | No: the loop's frame tracking drives animation ends and the event effects |
| Moving controllers' chunk moves (`ProcessMovingAnims`) | 0.22 | 0.26 | most moving controllers are off screen | — | No: keeps the chunk lists, which decide visibility |
| Synchronized meters (`KAnimSynchronizer.SyncTime`) | 0.20 | 0.21 | runs inside visible controllers' updates, margin included | not run for suspended controllers | No: sets the children's clocks |
| Trackers (`KBatchedAnimTracker.LateUpdate`) | 0.09 | 0.32 | 485 of 540 enabled trackers follow a controller that is not visible | they return at the visibility check | Only the dispatch of the empty call (~0.02 ms) |
| Pipe flow meshes (`ConduitFlowVisualizer.RenderMesh`) | 0.14 | 0.17 | 533 of 12,816 liquid and 81 of 3,041 gas conduits on screen | meshes built for the cells in view; the scan over every conduit to find them stays | The scan is a few hundredths of a ms |
| Rail item meshes (`SolidConduitFlowVisualizer.Render`) | 0.22 | 0.10 | — | as the pipes | the items' positions are the opt-in `off-screen-conveyors` (not exact) |
| Status icons (`StatusItemRenderer`) | 0.06 | 0.13 | 51 of 565 entries drawn; 2 of 840 | a rectangle test per entry | the test is most of it; under 0.1 ms |
| Name labels and bars (`NameDisplayScreen`) | 0.10 | 0.12 | culled 500 entries a frame | hides what is out of view | — |
| Particle systems | 0.11 | 0.05 | all 26–32 playing ones off screen (late) | Moono simulates every system (as Unity's "always simulate"; pausing would change what is seen on return) | No |
| Looping sounds (`LoopingSoundManager`) | 0.06 | 0.06 | — | culled by distance | — |
| Scripts with a per-frame method | under 0.1 together | | e.g. 1,209 of 1,259 heat effects, 616 dissolving algae, 287 workers off screen | — | the calls are cheap |

## `cull-anim-batches`

**What the game does.** `KAnimBatchManager.Render` queues `Graphics.DrawMesh` for each non-empty
batch of the active batch sets (the 32-cell chunks the view, 4 cells around it, touches). Each
batch holds up to 30 controllers of one animation group in one chunk; the shared mesh's bounds
are infinite, because the vertex shader places every quad from three textures (the instances,
their symbols, their overrides) and the group's build-and-animation texture. So each draw passes
every camera's culling and is sorted and recorded, whether or not anything of it is in view.

**What the tweak does.** It runs the same loop with the same draws in the same order, each with
a box (the engine's `CulledDraws`: a queued mesh with a cull box, which each camera tests against
its view next to the mesh's own bounds; a draw's sorting distance still comes from the mesh). The
box mirrors the vertex shader of the five batch materials (Klei/BatchedAnimation and its Simple,
Human, Shine and Conduit variants, which place quads the same way, read from the shipped GLSL):

- A slot of the instance texture is drawn when its visible bit is set and its frame index is
  at least its first frame's index. Each quad of that frame is the element's transform applied to
  a corner of the symbol frame's box (or the override's box where the slot overrides that symbol
  frame) times the symbol's scale, then the instance transform.
- Per frame of a group's data (cached, rebuilt when the group's lists grow): the box of its
  elements' symbol boxes, each widened to hold the origin (so any scale in [0, 1] stays inside),
  through the element transforms; and an envelope for a box of any radius R.
- Per batch, when its symbol texture changes: whether a visible symbol has a scale outside
  [0, 1]; when its override texture changes: whether any override is on, and the largest
  coordinate of their boxes. Either widens each slot's frame box by the envelope.
- Per slot, that box through the instance transform; the batch's box is their union, 1 cell
  wider. It is computed again when any of the batch's three textures was applied since
  (`Texture.updateCount`), the group's data grew, or the draw's z changed.

A batch draws without a box (as in the game) when something is outside this model: another
shader, a texture not set up, a frame index past the group's frames, a symbol not in the build,
a transform that is not finite. Off for the session while another Harmony owner patches `Render`
or what fills the group's texture (`ForeignPatches.Find`, at the first frame and every 600), when
the engine has no `CulledDraws`, or when the instance, symbol or override records' layout is not
the one the shader reads (checked at install).

**Why it is exact.** A skipped draw has every quad outside the camera's view, so it would have
written no pixel; the other draws are the same requests in the same order. Nothing the game reads
changes: the batches are written as before, only their draws are culled. Every camera tests the
box itself, so the timelapse camera and tiled captures cull against their own views.

**Verify** (`ONI_TWEAK_VERIFY=1`): a sixteenth of the batches each frame have their box computed
again from nothing cached (stale cache check), and every quad of every drawn slot placed as the
shader does (its symbol's visibility, scale and override, its atlas index), each of which must
lie inside the box. Late-game colony: 0 stale in 441,923 boxes, 0 of 52,523,216 quads outside
(every batch every frame, in an earlier build). Pile-heavy colony, sampled: 0 stale in 288,718
boxes, 0 of 35,996,256 quads outside. Every draw got a box on both colonies (none fell outside
the model).

**Measured.** Windows, 1280×720, Vulkan, default tweaks, one launch per colony, 8 segments of
20 s alternating `Bypass` (B A A B B A A B), ms a frame (mean / p50):

| Segment pair | Late-game, off | on | Pile-heavy, off | on |
|---|---|---|---|---|
| 1–2 | 10.33 / 9.67 | 9.33 / 8.46 | 35.31 / 33.92 | 32.44 / 31.66 |
| 3–4 | 10.95 / 10.10 | 10.53 / 8.26 | 36.68 / 35.61 | 31.52 / 30.99 |
| 5–6 | 10.63 / 9.12 | 9.61 / 8.79 | 54.30 / 51.85 | 48.01 / 44.85 |
| 7–8 | 9.22 / 8.47 | 9.69 / 8.94 | 41.60 / 40.02 | 43.71 / 40.95 |
| **Mean** | **10.28 / 9.34** | **9.79 / 8.61** | **41.97 / 40.35** | **38.92 / 37.11** |

That is −0.5 ms (−5%) and −3.1 ms (−7%), in line with the draws removed: about 460 a frame on
the late-game colony (Linux, `ONI_RENDER_TIMING`: 457 queued meshes a frame out of view by their
boxes, 382 left in view) at roughly 1–1.4 µs of main-thread rendering each, plus the GPU's
vertex work for them. The pile-heavy colony (Linux, the same timing): 1,220 of its
1,600 batch draws a frame skipped, 455 queued meshes left in view.

## Not built: deferring off-screen batch writes

The idea: a batch whose box misses every view keeps its dirty controllers pending, and its
instance, symbol and override writes and texture uploads wait until the box could meet a view.
It was measured as an upper bound and studied for exactness (2026-12-17). It is neither worth it
nor cheap to make exact.

**Measured (upper bound).** A throwaway build: before `KAnimBatchManager.UpdateDirty`, each
dirty batch whose last box (from `cull-anim-batches`) misses the main camera's view, 2 cells
wider, still runs `ApplySymbolOverrides` for its dirty controllers, as the game does. Its writes
and `Apply` calls are skipped and its indices kept pending until the box meets the view. This
counts no cost for the box or for keeping the bytes exact (both below), so a real version can
only save less. Late-game colony, PerfProbe `ab.txt` on the switch, 8 segments of 20 s:

| | Linux (direction) | Windows (unfocused, High, speed 3) |
|---|---|---|
| Dirty controllers a frame, deferred | 350 of 790 | 280 of 630 |
| Batches a frame written, deferred | 50, 72 | 44, 60 |
| `UpdateDirty` with its prefixes, ms a frame (stopwatch), off → on | 0.39 → 0.35 | 0.172 → 0.163 |
| Frame, ms (mean of 4 segments), off → on | 16.88 → 15.91 (segments 14.9–18.3) | 8.68 → 8.55 (segments 8.34–8.84) |

On Windows that is −0.13 ms at most, within the segments' spread. The reason is that
`fast-anim-batches` already writes the instance and symbol data on workers. What stays on the
main thread is `ApplySymbolOverrides`, which is game code and must keep running. The uploads of
about 60 small batch textures a frame are cheap on Vulkan. (The 4,400 dirty marks a frame
counted earlier are marks: one controller is marked several times a frame. About 630–790
distinct controllers are written.)

**Why it is also hard to make exact:**

1. *Views.* `World.LateUpdate` runs `UpdateDirty` and queues the draws in one call, before any
   camera renders, and the camera can still move after it. With the smooth camera, the frame is
   drawn again for the lead (1.2–1.4 screens, shifted toward the motion) and for the guard
   photograph. The guard is 1.65 screens plus the remaining flight's travel, which has no fixed
   bound, and it is planned on the presenting side. Timelapse captures already write the whole
   world (`UpdateActiveArea(0, 9999)`). A margin is not a proof. Exact deferral needs an engine
   hook before each camera culls, which writes the pending batches whose box meets that
   camera's view.
2. *Boxes.* A deferred batch's bytes are stale, so its box would have to come from the
   controllers. That means reading each one's transform (`GetTransformMatrix`, the position or
   a tracker's pivot), which is most of the write's own work.
3. *Side effects.* `ApplySymbolOverrides` is game code: `SymbolOverrideController.ApplyOverrides`
   (version-gated, or every frame when asked), `FaceGraph.ApplyShape` (lazily sets
   `BlinkMonitor.eye_anim`), `SpeechMonitor.DrawMouth` (adds an override), and the atlas
   property blocks. It must run in the same frames. The rest is pure and only touches the batch
   and the controller's own record: the instance write (getters, the controller's own 112-byte
   record, the copy; UI batches excepted, as their transform writes canvas fields), the symbol
   and override block copies (version-gated slots) and `Apply`.
4. *Reveal.* Each write is absolute: the full record from the controller's current state, and
   the full blocks when the version differs. It is not a delta, and the game relies on that for
   batch sets outside the active chunks. But with continuous writing, the bytes hold the state as of a
   controller's last dirty frame. A deferred write holds the state at reveal. The two differ
   whenever bytes-relevant state changes without a dirty mark: a tracker's parent moving while
   the tracked controller is not visible, or the explicit `SetDirty` calls the game adds where
   it needs them (`Telepad`, `HeatCompressor`, the pump guides). Identical bytes would need the
   instance record computed at each dirty frame, which keeps the expensive half. `Deregister`
   also writes into the data texture directly and re-dirties every slot, so pending indices
   must be remapped.

## Not exact: a tighter animation area

The largest off-screen cost is animation updates of controllers in the chunks around the view
but off screen. The chunk area is game-visible: a suspended controller's clock stops, and its
animation ends (and the chores waiting on them) shift. Any tighter area changes when animations
end. Left alone.
