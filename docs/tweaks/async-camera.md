# The async camera

How the async camera ([TWEAKS.md](../TWEAKS.md#async-camera)) moves the view between game
frames. It is an option, not a tweak: off by default, `--async-camera on|off` or the Async camera
row under Graphics.

## What it does

The game draws a frame with the camera where the game put it. The presenter then shows that frame
moved and scaled to where the camera is at each display refresh, until the next game frame comes.
Panning (drag, held keys) and wheel zoom follow ONI's rules: its zoom target, cursor anchor,
easing speed, key pan speed, camera bounds and bookmarks. The game still handles every click,
selection, menu, key binding and tool on its next frame.

The HUD (the overlay canvases) is drawn into a separate layer each game frame and put over the
moved world unmoved. On Windows the hover card is a third layer that follows the pointer.

Where the moved view shows parts of the world the last frame did not draw, the presenter uses, in
this order: a wider half-resolution view drawn around the camera on recent frames, a photograph
of the whole colony (up to 16 megapixels, 6,144 pixels on its long side) and, when there is
none, a map built from the views the game drew. Each map takes 16 MB of GPU memory, made on first
use; up to two are kept for the current world, so going back to a recent overlay shows its colors
at once. Overlay colors are prepared a little beyond the screen during a pan.

The sky (stars, the shattered planet, orbiting objects) stays in screen space and the world moves
over it. To separate the two, the world camera's frame is drawn a second time against a light
backdrop and the difference gives how much sky shows through each pixel. Paths, building ranges
and placement guides drawn on the world camera are kept apart from the terrain so turning one off
shows the terrain under it.

## Where it runs

- Linux: Vulkan.
- Windows: Vulkan with Present through Direct3D on. `OniMoonoAsyncCamera.dll` (beside the
  player, `src/OniMoono.NativeHost/async-camera.cpp`) runs a display thread, so the view
  keeps moving while the game's thread is busy (a garbage collection, a slow frame).
- macOS: Metal.

With OpenGL or Direct3D 11, or on Windows with Present through Direct3D off, the row is locked
and the option does nothing (`Player.log`: `async camera: off (…)`).

## What stays as in the game

- Clicks and the pointer's world position: the world camera's `ScreenToWorldPoint` and
  `ScreenPointToRay` of the mouse position give the world point shown under the pointer, and its
  `WorldToScreenPoint` gives where a world point is shown, so UI placed over world objects lines
  up. Other cameras, other screen points, and the game's camera code (`CameraController.Update`,
  `PlayerController.UpdateDrag`) keep the game's projection.
- Screen captures (`ScreenCapture`, the debug screenshot keys, the timelapse's freeze frame, test
  captures): the screen as shown, HUD included. Vulkan draws the HUD back into the read; on Metal a
  capture asked for after the HUD was drawn apart is taken on the next frame, drawn whole.
- Save previews and the timelapse are drawn by the game's cameras, as without it.

## Mods

The async camera patches `CameraController.Update`, `ConstrainToWorld` and `OnKeyUp`,
`PlayerController.UpdateDrag`, `KAnimBatch.Register`, `LightBufferCompositor.OnRenderImage`,
`PropertyTextures.GetVisibleCellRange`, `Grid.GetVisibleExtents` and `SimDebugView.UpdateData`,
rewrites calls in `World.LateUpdate`, `KBatchedAnimUpdater.UpdateVisibility`,
`BlockTileRenderer.Render`, `PropertyTextures.LateUpdate`, `SimDebugView.UpdateData` and
`OverlayScreen.LateUpdate`, and mirrors `CameraController.RenderCameraForTimelapse` and
`Game.LateUpdate`. It is checked and installed as a tweak is (fingerprints, rewrite counts, all or
nothing).

Between game frames the camera keeps to the limits `ConstrainToWorld` has that frame: the active
world's bounds, or, when another mod patches the method, the limits measured by running the patched
method on the camera pushed past each edge (position restored, the async camera's own hooks out of
the way). A clamp a mod skips has none (Bigger Camera Zoom Out, FreeCamera); a probe that throws
turns the async camera off. When another mod patches one of the others (any
patch on the camera's input methods, a prefix, transpiler or finalizer on the rest), the async
camera turns itself off for the session, with
one `async camera: off (MOD patches Type.Method)` line, and the Tweaks screen lists the overlap on
its row. Its rewrites never throw when a mod's transpiler ran first: the method is left as it is.

## Tests

- `tests/OniMoono.UnityEngine.Tests/AsyncCameraTests.cs`: motion, picking, the stored views.
- [`tests/e2e/async-camera.yaml`](../../tests/e2e/async-camera.yaml): pan, zoom, clicks, building,
  overlays, save and captures with it on.
- [`tests/e2e/async-camera-stall.yaml`](../../tests/e2e/async-camera-stall.yaml): on Windows, the
  display thread's pictures through a blocking collection and an autosave in a late-game colony.
- [`tools/D3d11Native/async-camera-colors.cpp`](../../tools/D3d11Native/async-camera-colors.cpp):
  the Windows shaders under Direct3D WARP (paths, buildings, map edges and glass as the sky
  changes); build and run commands at the top of the file.
