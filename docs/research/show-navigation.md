# Show Navigation's cost (#214)

#214's reporter saw the frame rate fall from about 100 to 20 fps while following a Duplicant
with its **Show Navigation** button on. This page splits that cost and lists what can be made
cheaper without changing what the game does or draws.

## What the game does

The Duplicant's user-menu button calls `Navigator.OnDrawPaths`, which hands the navigator to
`NavPathDrawer.SetNavigator`. `NavPathDrawer` sits on the `overlayNoDepth` camera, and its
`OnPostRender` runs every frame:

```
GL.PushMatrix(); material.SetPass(0); GL.Begin(GL.LINES);
navigator.RunQuery(PathFinderQueries.drawNavGridQuery.Reset(null));
GL.End(); GL.PopMatrix();
```

- `Navigator.RunQuery` runs `PathFinder.Run` from the Duplicant's cell
  (`Grid.PosToCell(navigator)`), its `CurrentNavType` and path flags, with
  `GetCurrentAbilities()`, over the static, world-sized `PathFinder.PathGrid`.
- `DrawNavGridQuery.IsMatch` never matches, so the search is a full Dijkstra flood of every state
  the Duplicant can reach. For each state taken off the open list (except tube states) whose cell
  and parent are in the active world, it calls `GL.Color(Color.white)` and two `GL.Vertex` calls
  at `Grid.CellToPosCCC(cell, Move)`: one line from the parent cell to the cell.
- The cost grows with the reachable area, not with the colony's size or the view.

## The cost, split

`tools/NavigationProbeTestMod` (`tests/e2e/show-navigation-probe.yaml`) picks the active world's
Duplicant whose flood reaches the most states, follows it, plays at speed 3 and holds each phase
12 s: selected; Show Navigation on; off, with the probe running the same flood each frame
without drawing (a counting query); on again; selected. It times `NavPathDrawer.OnPostRender`,
`Navigator.RunQuery`, our `GL.End` and its own flood.

A late-game Spaced Out colony with 22 Duplicants; the probe's Duplicant reaches 9,507 states:
9,483 lines (18,966 vertices) a frame. Windows: win-perf runs (High priority, unfocused), one
launch a build; Linux: e2e lanes, for the direction only.

Main thread, ms a frame (lines: `RunQuery` with the lines less the flood alone; `GL.End`:
ours only, the original's is native and shows in `OnPostRender` less `RunQuery`, about 0):

| | flood | lines (IsMatch, GL.Color, GL.Vertex) | GL.End | OnPostRender |
|---|---|---|---|---|
| Original, Windows (Direct3D 11) | 4.06 | 1.4 | about 0 | 5.39 |
| Ours before, Windows (Vulkan) | 2.13 | 0.3 | 0.57 | 3.01 |
| Ours after, Windows (Vulkan) | 2.11 | 0.2 | 0.024 | 2.36 |
| Ours before, Linux (OpenGL) | 3.13 | 0.2 | 0.27 | 3.55 |
| Ours after, Linux (OpenGL) | 3.11 | 0.2 | 0.033 | 3.30 |

Windows, whole frames (mean):

| | flood only | Show Navigation (two phases) | longest frame with the lines |
|---|---|---|---|
| Ours before | 18.6 ms | 22.7, 22.5 ms (44.1, 44.4 fps) | 113, 89 ms |
| Ours after | 18.0 ms | 21.5, 19.7 ms (46.5, 50.7 fps) | 58, 44 ms |
| Original | 96.4 ms | 95.4, 95.7 ms (10.5, 10.4 fps) | 139, 145 ms |

The flood is three quarters of the original's time and most of ours. Before, our frame with the
lines drawn was 4.0 ms longer than with the flood alone while the drawing took 0.9 ms of the
main thread; the rest was the 3 MB a frame of vertex data (below) and the collections that
garbage caused, seen in the longest frames. After, the lines cost 2.6 ms over the flood (the
phases spread about 2 ms) and the longest frames are near the flood-only phase's 41 ms.

## Options

### a. Our GL immediate path (built, exact)

`GLState` kept each `GL.Vertex` as a 156-byte `ImmediateVertex` (position, color and eight
texture coordinates) in a list, and each device's `DrawImmediate` copied the list into a new
`float[]` of the same size for its worker thread, which copied it again into the GPU's stream.
For 18,966 vertices that is 3 MB written twice on the main thread and a 3 MB large-object-heap
array every frame.

Now `GLState` writes 7 floats a vertex (position and color) while every texture coordinate
given is +0 (bitwise), and widens to the full 39 floats the first time one is not. The devices
copy the compact data into the frame's arena (0.5 MB here, no allocation once the arena has
grown) and write the full interleaved layout straight into the GPU buffer (Vulkan's stream,
Direct3D 11's mapped buffer, Metal's staging) or a reused array (OpenGL): the GPU gets the same
bytes as before. Unit tests (`GLImmediateTests`) check the vertices bitwise, including a
texture coordinate set partway through a primitive and a -0 coordinate. Pictures of the paused
colony with the lines drawn (`tests/e2e/show-navigation-shot.yaml`), on OpenGL (Linux) and
Vulkan (Windows), differ between the builds only in buildings' blinking status icons and a few
Duplicants' animations, as two pictures of one build do; no line pixel differs. Direct3D 11 and
Metal write the same widened bytes through the same helper and were not pictured.

### b. Reusing the flood between frames (not built)

The flood's result changes only when something it reads changes, but it reads a lot:

- the Duplicant's cell, nav type, path flags (suits) and abilities (assignables proxy, access
  tag, jet suit fuel, swim skill);
- the nav grid's links;
- for every link it evaluates: submerged cells (`Grid.Element` of the cell and the one above,
  `Grid.Solid`), door permissions (`Grid.HasPermission` for the target and the transition's void
  offsets), tube entrances and their reservations, suit markers, suits and empty lockers in
  their docks, the idle-traversal mask;
- `Grid.WorldIdx` and the active world (which lines are drawn).

Liquids flip cells between submerged and not every sim tick somewhere, and tube entrances and
suit docks change as they are used, so there is no cheap "nothing changed" test without a
change feed. `path-probe-repair` (src/OniMoono.GameTweaks/ProbeRepair.cs) has exactly that feed,
through the game's own writers, audited every frame in verify mode, for the same rules
(`MinionPathFinderAbilities.TraversePath`, `IsSubmerged`). A cache keyed by the Duplicant's
cell, nav type, flags, abilities and active world, dropped on any feed event that touches a cell
the flood read, could replay the recorded lines (same order, so the same draw) and is checkable
the usual way (verify mode floods each frame and compares the line list). It is not built here:

- The feed lives inside `path-probe-repair`, a tweak that changes gameplay and can be off or
  stood down; the cache would need the feed without the repair.
- The win depends on how long the Duplicant stands on one cell. The probe's flood-only phase
  digests each frame's lines (cell, parent and cost, in order): on Linux at speed 3, 384 of
  428 frames gave the frame before's lines again, and the 44 that did not were the 44 frames the
  Duplicant had moved to another cell. So no input but the Duplicant's cell changed the result in
  those 12 s, and a cache with complete invalidation would have skipped about 90% of the floods
  (3.1 ms each here). A Duplicant walking the whole time changes cell every few frames at
  speed 3, and the cache would save less.

### c. Lines out of view (not built)

At the probe's zoom (orthographic size 6: 12 cells by 21 at 16:9) at most a few hundred of the
9,483 lines can touch the screen. Leaving out lines whose
two ends lie outside the same edge of the view would be exact on screen, but after (a) the lines
cost about 0.2 ms of the main thread here; the flood stays.

### Other

The flood itself is the game's `PathFinder.FindPaths`, already 1.9 times faster in ours than in
the original on Windows. Making the game's search faster would also help every pathing query
and is a larger, separate piece of work.
