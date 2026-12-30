# The smooth camera

How the smooth camera ([TWEAKS.md](../TWEAKS.md#smooth-camera)) moves the view between game
frames. It is an option, not a tweak: off by default, `--smooth-camera on|off` or the Smooth
camera row under Graphics.

## What it does

The game draws a frame with the camera where the game put it. The presenter then shows that frame
moved and scaled to where the camera is at each display refresh, until the next game frame comes.
Panning (drag, held keys) and wheel zoom follow ONI's rules: its zoom target, cursor anchor,
easing speed, key pan speed, camera bounds and bookmarks. The game still handles every click,
selection, menu, key binding and tool on its next frame.

FPS counters such as Steam's overlay and RivaTuner count pictures presented to the display.
While the camera moves, the display thread aims for one picture per refresh. With the camera
and pointer still, it only presents new game frames. `--frame-stats` logs the game's frame
rate in `Player.log`.

Between game frames the view moves by the game's own camera rule
(`CameraController.NormalCamUpdate` and `ConstrainToWorld`): from the pose each game frame
rendered, with the game's camera state after it (its smoothed frame time, the held keys and the
pan they have left, the flight or zoom target), the presenter steps the rule at the game's frame
time and moves along a curve through the steps (a monotone cubic Hermite), so its speed changes
smoothly from one step to the next and it never goes past a step and back. In straight lines, a
pan key's release at a 15 fps cap slowed in stairs (36 to 13 to 4 px a refresh, four refreshes
each), where ONI at 60 fps slows by 15 % a refresh. The curve keeps the held pan's speed to the
end of the step a released key still drives, so the part of it already shown stays as it was,
and a frame or a key that hands over mid-motion goes on at the speed shown. At the
world's edge the curve runs to where the step was before `ConstrainToWorld` and is clamped, so a
pan keeps its speed up to the edge and stops there, as the game's frames do; clamping each step
and joining them slowed the last frame's stretch from 30 px a refresh to 2 to 5 at a 30 fps cap. At the next game frame's time the
view is where that frame puts the camera, so a new frame changes nothing on screen when the
input and the frame time stayed the same. A key pressed or let go, a wheel detent or a new
flight shows from the frame that sees it; a frame that comes earlier or later than the last ones
moves the view by the difference (a tenth of a frame's step for a frame 15% late). Held keys pan
by the clock: ONI pans at most ten 60 Hz steps a frame, and the smooth camera adds the rest of a
longer frame in the game, so the rule adds it in each step too, and in the steps a released key
still drove (below 6 fps a release that dropped it moved the view back 600 to 1,100 px). The rule is
`CameraTrajectory` in `AsyncCamera.cs` and `async_camera_law.h` for the display threads.

When the picture is shown at another aspect ratio than the game rendered it (DXGI stretching
it to the output), the view keeps the game camera's projection and the pointer is scaled to the
picture.

The HUD (the overlay canvases) is drawn into a separate layer each game frame and put over the
moved world unmoved. With a native display thread (Windows, Linux) the hover card is a third
layer that follows the pointer.

Where the moved view shows parts of the world the last frame did not draw, the presenter uses, in
this order:

1. The world cache: a wrap-around picture three screens wide and high around the camera, in
   world space at the game frames' pixel density. Each game frame (and the margin, below) is
   written into it on the display thread, so ground the view panned over recently shows at full
   resolution again. Animations there can be a frame or more behind. A new world, overlay or
   sky, a window size change or a zoom by more than a quarter empties it. Above 1080 lines it
   keeps 1080 lines' pixel count at a lower density, so it takes at most 112 MB of GPU memory
   (50 MB at 1280x720).
2. A wider half-resolution view drawn around the camera on recent frames.
3. A photograph of the whole colony (up to 16 megapixels, 6,144 pixels on its long side) and,
   when there is none, a map built from the views the game drew. Each map takes 16 MB of GPU
   memory, made on first use; up to two are kept for the current world, so going back to a
   recent overlay shows its colors at once. Overlay colors are prepared a little beyond the
   screen during a pan. The two background passes for a photograph share a frame. On Vulkan
   the GPU reads them back asynchronously. A worker copies and combines the bytes while the
   game keeps drawing: copied on the game's thread, the two 64 MB read-backs took 14 to 126 ms
   of the frame they arrived in (a unit timing). Until the photograph is ready, the presenter
   fills from the views it has.
   The current photograph survives window resizes and menus. On Windows its GPU copy does too
   (in the sandbox, the launcher's). A return to the previous world can reuse its photograph
   until the garbage collector reclaims it. Loading another colony or the main menu drops
   both references and discards any pending result.

Where the game frame or the cache meets the fill of 2 and 3, the two blend over 45 pixels at
1080 lines (scaled with the window's height), so the fill's lower resolution shows no hard edge.

The Smooth camera margin row (`--smooth-camera-margin off|normal|wide`, normal by default) also
draws the world each game frame over a view 1.2 (normal) or 1.4 (wide) times the screen's,
shifted toward the motion, at the screen's resolution (so about 83% and 71% of its density:
ONI's render targets are screen-sized). It goes into the cache, ahead of where a pan goes next.
The margin and the wider view are lit for their own view: the lights near that view (Shine
Bugs, lamps) are drawn for it first, by the rule `LightBuffer.LateUpdate` draws the frame's own,
so a light lands where the game frame then shows it. The frame's light buffer is left as the
game draws it. Lit by the frame's light buffer, drawn for
another view and a frame earlier, the lights there swam and changed size while panning.
Measured on Windows (RTX 3090, 1280x720, the `ac-fast-pan` flights at a 15 and a 30 fps cap,
the share of each moved picture from real pixels, the game frame's or the cache's):

| | Real pixels, 15 fps | Real pixels, 30 fps | Game frame's render | Game frame's GPU time |
|---|---|---|---|---|
| Neither | 92.3% | 92.1% | 3.1 ms | 9.4 ms |
| Cache | 96.3% | 97.1% | 3.2 ms | 9.6 ms |
| Cache and normal margin (default) | 98.7% | 99.0% | 3.8 ms | 10.5 ms |

The cache costs nothing on the game's thread; its passes run on the display thread. The margin
takes about 0.7 to 1 ms of each game frame's render time (wide: 1.3 ms) and 40 MB at 1280x720
(90 MB at 1920x1080): its two pictures in the game, their copies for the presenter's buffers,
the handover image's row and the display thread's own copy. `--smooth-camera-cache off` turns
the cache off, for comparisons.

The sky (stars, the shattered planet, orbiting objects) stays in screen space and the world moves
over it. To separate the two, the world camera's frame is drawn a second time against a light
backdrop and the difference gives how much sky shows through each pixel. Paths, building ranges
and placement guides drawn on the world camera are kept apart from the terrain so turning one off
shows the terrain under it.

For views inside the map, the camera skips the sky passes below the space biome or the
lowest fully exposed sky in the photograph, whichever comes first, with a four-cell margin.
The biome is checked once per photograph so a flickering effect underground cannot move
that boundary. Without a space biome the camera keeps the first trace of sky as its limit.

## Where it runs

- Linux: Vulkan. Moono's own `OniMoono` executable runs a display thread
  (`src/OniMoono.NativeHost/async_camera_linux.c`), so the view keeps moving while the game's
  threads are stopped (a garbage collection, a slow frame, an autosave). It has a Vulkan device of
  its own on the same GPU, so a queue no game thread can hold, and owns the window's swapchain
  while the camera is drawn. The pointer and drag between game frames come from the X server
  (XWayland under Wayland compositors); on GLFW's Wayland backend the view follows the last
  game frame's grip. Without the display thread (on a software device such as llvmpipe, a device without `VK_KHR_external_memory_fd`, or the SDK's apphost in a debug run)
  the presenter thread moves the view, as before (`Player.log`: `smooth camera: no native display
  thread (…)`). On llvmpipe the layers the game renders for the thread and its passes take the
  game's cores: a test lane's frames took 350 ms in place of 160.
- Windows: Vulkan with Present through Direct3D on. `OniMoonoAsyncCamera.dll` (beside the
  player, `src/OniMoono.NativeHost/async-camera.cpp`) runs a display thread, so the view
  keeps moving while the game's thread is busy (a garbage collection, a slow frame). The game
  hands a frame over once its GPU work is done: on NVIDIA the shared texture's keyed mutex
  hands it over at once, and the display's GPU queue then waited for the game's frame (about
  20 ms in a late-game colony at 2560x1440), so the moved pictures behind it missed their
  refresh. Waiting first cut the missed refreshes by about a quarter and the late pictures by half.
- macOS: Metal, with no display thread of its own. The world and the HUD are Core Animation
  layers, and macOS moves the world's at the display's rate (`MetalAsyncCameraLayers.cs`). It
  plays the game's camera back at the times of its frames, a little over one frame late
  (`CameraReplay.cs`): the view then only passes where the game has already drawn, the last three
  frames' layers under the newest cover its edges, and a key let go never overshoots. The cost is
  that extra frame of delay. In the sandbox the launcher shows whole pictures, so the game draws
  the moved view itself between its frames, from the last two.

### The frame rate with vsync

No swap paces the game's frames while the display thread presents them: a handover returns at
once, so with vsync on the game ran uncapped, 100 to 140 fps on a 60 Hz display, and the
display thread took a frame at most every refresh. The extra frames cost CPU and GPU time and
came unevenly. With vsync the main thread now keeps to the display's refresh period times the
swap interval (the measured period, so 59.95 Hz stays 59.95), as a swap would; a lower
`--max-frame-rate` still wins. Waiting in the handover for the display thread's next picture,
as a swap does, was tried as well: the game then lost refreshes (43 to 52 fps at 60 Hz) and
the view jolted more.

The display thread paces itself by the display's refresh period too, not the mode's whole-Hz
rate: Windows gives a 59.94 Hz mode as 59, and pictures paced at 59 Hz left about one refresh a
second without a new picture. On Windows it measures the period from the refresh times in DXGI's
frame statistics, over at least 120 refreshes, counting the refreshes between two times from the
times themselves: the statistics' refresh count fell a refresh behind at each stretch the view
stood still (nearly 500 in a 40 s run), and the period it gave drifted from 59.87 Hz to 57 to 58 Hz,
a refresh without a new picture every 30 to 70. Until then, and when the measurement is more than
3 % off the mode's rate, it keeps the mode's. On Linux it takes `VK_GOOGLE_display_timing`'s refresh cycle where the driver has it.

On Windows the display thread polls a visible pointer once per refresh between game frames.
When the camera is still, a new frame wakes that wait as soon as DXGI has a slot for it.
Waiting until the next pointer poll let a second game frame replace the first before either
was shown. During a drag, pan, zoom or glide the thread keeps its refresh deadline across
handovers so that a new game frame cannot bring a step of the motion forward.

Each picture the display thread presents takes a refresh of its own, so each is drawn for the
refresh after the last one's, just after a refresh (the swap chain's latency waitable, else the
refresh times in DXGI's statistics), and goes at sync interval 1 when DWM composes the window and
at 0 on an overlay plane. At 1 a picture that once missed its refresh stayed queued, and each
after it waited behind the one before: on the overlay plane 97 % of the pictures of a 60 fps run
reached the screen two refreshes after their Present, 33 ms. At 0 the newest picture replaces one
still queued and shows at the next refresh, without tearing (no `DXGI_PRESENT_ALLOW_TEARING`).
On the test machine interval 0 also missed none of the refreshes that interval 1 lost every
1.15 s at 59.87 Hz, a 59 fps beat from outside Moono: the game presenting its own frames does it
too, camera off, in the sandbox or out of it. One drawn less
than half a refresh after the last (an input event waking the thread, a present that came late)
was drawn for the same refresh as the last one and showed the view a refresh behind: a 30 to
37 px step in a fast pan, 13 to 29 times in a 40 s run of pans and drags.

### In the sandbox

The sandbox's launcher owns the window and presents the game's pictures
([SANDBOX.md](../SANDBOX.md), "How the game is shown"), so the display thread runs in the
launcher, which the game's collections never stop: on Windows `OniMoonoAsyncCamera.dll` on the
launcher's swap chain, on Linux the launcher's `OniMoono` executable on the launcher's Vulkan
instance and window surface. The game renders the frame's layers into the texture it shares with
the launcher (Windows: the launcher's D3D11 texture by NT handle and keyed mutex; Linux: the
thread's handover image, its memory sent as a descriptor) and sends the frame's camera data (the
pose it drew, the trajectory, the pointer, the sizes) over the presenter's connection. The launcher
checks each frame before the thread takes it: sizes within the window and the texture, rectangles
inside the picture, every number finite, the trajectory's frame time and length bounded
(`SandboxCameraFrame.Problem`); a frame out of range ends the connection. The
border pattern and the world's photograph come as RGBA images of at most 256 MB. On Windows the
launcher keeps the photograph through its display thread's restarts (menus, resizes) until the
game sends another, or none when the colony goes. The thread
never calls into .NET, so neither process's collections stop it.

The launcher sends the game the view the thread shows just before each pointer button, so a
click and a drag's grip land where the player saw them. A right drag moves the view in the
launcher at once (the thread reads the pointer itself). The view sent is the picture the thread
drew last, even before it reached the screen, and a pan button's press holds the view there until
its grip is steered (`camera_grip`): a picture drawn in between went on past the grip, and the view
stepped back by a refresh's motion (up to 36 px during a key pan) once the steer came.

Pan keys and the wheel move the view in the launcher at once too, also while the game is
stopped (`CameraSteer`, `src/OniMoono.Desktop/CameraSteer.cs`). The key or wheel turn still goes to the game. To know what it
does, the launcher keeps:

- The game's camera bindings: pan up, down, left and right, zoom in and out, with their keys
  and modifiers, rebinds included, and the zoom's step and limits. The game sends them at the
  start and when they change, not each frame.
- One flag per frame (`CameraKeys`): whether held pan keys and the wheel move the camera now.
  It is off while a text field has the focus, a dialog or an editing screen takes the keys, the
  camera's input is off (a sequence, the starmap) or follows something, or a drag the launcher
  did not start is under way.
  The wheel is also off while the pointer is over a panel that takes it. These are the checks
  `CameraController.OnKeyDown` and the screens make.

A key follows the game's input rules: it goes down only with exactly its binding's modifiers
held, and the first camera action of the key is taken, zoom before the pans. The wheel turns
until the next frame make one zoom step, by the sign of their sum, as `KInputController` reads
the wheel once a frame.

The game records the times of the bound pan actions. A key release ends the action chosen
at the press, even if a modifier was released first. For example, Alt+S toggles the HUD
without adding a downward pan to the next frame. The launcher and the game share the
binding lookup, including alternate keys.

From each event's time, the launcher applies it to the last frame's trajectory by the same
camera rule. Each frame carries the number of the last key or wheel event the game took. The
launcher applies the later ones to that frame's trajectory before the thread takes it, so each
handover still starts from the pose the game drew. So that the game's next frame lands where
the launcher shows the view, in the sandbox:

- A frame's camera stands for the moment the game took the launcher's input, not the frame's
  start, which can come long before it (the frame's first work).
- Each frame pans by the times the launcher received the pan keys, from the last frame's moment
  to this one's, not by ONI's whole frames. That includes a key ONI takes up one frame late, and
  a key pressed and let go between two frames that ONI never sees held.
- A frame with a pan key down or just let go lands where the launcher showed the view at the
  frame's moment: the last frame's trajectory with the key changes since, from their times, as
  the launcher steers it. A key's release is the launcher's, not ONI's a frame later, so the
  view stops where it was let go and does not come back. The release ends the pan at the end of
  the step under way, not at the key's moment: the display draws each step on its way to the
  pose the held key gives it, and had already shown part of it (often the next refresh's picture
  too), so a release eased from the key's moment stepped back or stalled and picked up again. At
  a 15 fps cap on a late-game colony that moved the gap between the picture drawn and the
  released pan at the up from a median 11 px to 0, the tails' pick-ups from 11-16 to 3-5 a run
  and the game frames eased in from 72 to 46. The frames after it with no pan key either side
  land on that released pan too, while the display still eases it out: ONI drains its pan by its
  own frame times and stopped short of the view, which glided back 22 to 315 px at 12 to 14 fps
  with uneven frames (8 times in 8 runs; none after a release in 9 runs since). Below 6 fps a held pan's steps go by the time
  held, and the game lands each frame by the keys' times, where the view was at the up: there
  the release ends the pan at the up itself. Kept to the step's end, the view went on up to a
  step past it and glided back 300 to 1,200 px with the next frame; at 1 to 2 fps (late-game
  colony, 2560x1440, speed 3) that took key-up path jank from 105-120 to 0 a minute and all jank
  from 4.3-5.6 % to 0.9-1.0 %, and at 3 to 6 fps from 225 to 27 and 16.2 % to 3.8 %. Such a frame hands the display the
  trajectory the launcher was showing (from its last step before the frame's moment), not one of
  its own: the game steps ONI's easing at its own frame time and the display at the last
  frame's, so a trajectory of the frame's own eased the pan by another step and glided 5 to 25
  pixels from the view each frame of a held pan. That trajectory keeps the time step of the frame
  the pan started on, which under load can be a stall's 150 to 300 ms: its release then stopped
  the view at the up while ONI's shorter frames drained the pan on, and the view lurched forward
  140 to 210 px 0.1 to 0.4 s later. A frame two thirds as long as such a step (over 0.1 s) or
  less goes on from the pose shown with its own step: with 30 % of frames 150 to 300 ms long,
  5 such lurches in 2 runs became none. It goes on at the speed shown, with the pan ONI keeps left
  at that step: a long step leaves none, and built up from nothing the view slowed from 36 to 20
  to 30 px a refresh and glided 28 to 33 px at the next frame.
- A pan key pressed with the camera at rest is steered by the launcher on the frame it has, and
  by the game on its newest frame, which can still be on its way. A frame at rest keeps the time
  step of the one before it, so the two pans are the same one. That holds for the first frame
  at rest after a release too: it keeps the release's path while that eases out, then its step,
  at any frame rate. Frames at rest change their step only when the frame's own time, the last
  frames' usual one and ONI's smoothed one all moved by half or more. Under load, with frames of
  40 to 300 ms, a rest frame took a step of its own, often two to four times the release's,
  and the view glided 20 to 70 px when it came, 3 to 7 times a run; now 0 to 1. They also take
  the frame's own step once those three agree within a tenth and the kept step is a quarter or
  more off: a rest kept a stall's or a catch-up frame's step for as long as one of them stayed
  within twice it (0.091 s for 518 frames at 15 fps; 0.011 s for 2,725 frames at 50 fps), and
  the pans started from it eased in and out by that step.
- Such a rest frame goes on from the last step of that path at or before the frame, not from
  the path's start: its pose has the pan keys' changes since then in it. From the start, the
  game replayed a key let go there on the frame's pose (the key held, then its release's step),
  and the next frame with no key landed a step past the rest the view showed: under load the
  view glided 166 to 365 px when that frame came, 0 to 2 times a run.
- A pan button (right or middle) holds the view from the button's own time, also while a pan
  key is held, and lets it go from where the pointer left it, with the pans held then going on.
  ONI takes the button a frame or two later: the first game frame after the down and after the
  up lands where the launcher showed the view. If a zoom is still approaching the same
  target, that frame takes the position and zoom from the same step. Otherwise a short
  drag could vanish on the next game frame. The keys stay with the launcher while it
  holds the button, for after the up. The frame after a landed one counts the keys' held time
  from the landed frame's time: from the frame before it, a key held through a right click
  panned on twice over, and at 1 to 2 fps the game went 25 to 35 world units past the view.
- Frames a pan button holds still, and the first frame after its up, keep the time step of the
  frame before, and ONI's smoothed one as that frame's path has it then, unless all three times
  moved by half or more (as at rest). The launcher steers the button's up on the frame it has,
  the game on its newest, and the pan keys held through the drag go on from the up by that
  step. With each frame's own step (under load a stall's 0.16 to 0.22 s against 0.05 to 0.09 s)
  the two pans went apart, and the frame after the up glided 10 to 33 px.
- After a stall the game can read a release and the next press together. The old drag ends
  in `PlayerController.LateUpdate`. The camera keeps the new grip while that button is
  held, ONI's camera pans with it and dragging is allowed, without changing the tool's drag
  state. A press a screen took pans nothing, so the view does not follow it.
- A frame with the camera still, as the last one was (a pan button held counts), hands over the
  last one's step: its start, frame time and smoothed frame time. The launcher steers a key or
  a button's up on the frame it has, and the game a frame later on the newest frame it
  rendered, which can still be on its way to the launcher. With each still frame's own frame
  time the two pans went apart from the event on, and the frame that came next glided 4 to 46
  px. In the 40 s cycle on a late-game colony, game frames glided 13 to 16 times a run at 15
  and 30 fps caps, 1 to 6 times with the step kept. A frame rate that changes by half or more
  takes the new frame's.
- A pan's eased tail after the keys went up lands where the launcher showed it too: ONI eases a
  share of it each frame however short the frame, the launcher by time.
- These hold after a wheel zoom too. ONI eases the zoom in by a lerp that stops an ulp or two
  short of its target and stays there, so the view counts as zoomed in once the size is within
  a hundred-thousandth of the target. Compared exactly, no frame landed after the first zoom of
  a session and each key press and drag end glided.
- The pointer picks (a tool's preview, the hover, a drag's end) in the view the launcher will
  show when the frame is handed over, from the same trajectory, so what the frame draws at the
  pointer is under it then. A click picks in the view the launcher showed at the click.

A key the game gives to something else within one frame of the flag (a text field opened just
then) moves the view until that frame corrects it. A key pressed while the last frame had the
flag off (a dialog closing) moves the view only from the next frame, which then jumps to where
the game is.

macOS has no display thread, in the sandbox or out, so keys and the wheel move the view from
the game's frames there ([Where it runs](#where-it-runs)).

### Raw input outside the sandbox

Outside the sandbox the game's own window gets the keys and the wheel, once a frame, when the
game reads its input. The display thread then learns of a key only from the next game frame:
the view starts and stops a frame late and eases to where the frame puts it.
On Windows and Linux, the smooth camera outside the sandbox moves the view as the sandbox's
launcher does, from each event's own time, from raw input; `--smooth-camera-raw-input off` turns
that off (the view then moves from the game's frames). On Linux this works with X11 and
XWayland windows only (below). macOS is planned.

- On Windows a thread in `OniMoonoAsyncCamera.dll` takes the keyboard's and the mouse's raw input
  (`WM_INPUT`, on a message-only window) as it happens. It steers the
  display thread itself, by the C copy of the launcher's rule (`async_camera_input.h`, kept in
  step with `CameraSteer.cs`): the game's bindings, its modifiers, the frame's `CameraKeys`
  flag, the same wheel and pan button handling. It never calls into .NET, so it keeps steering
  through a collection or a slow frame.
- The game's window still gets every event as before; raw input without `RIDEV_NOLEGACY`
  changes nothing about it. When the game reads its input, each key, button and wheel turn its
  window brought is matched to the raw one, in order, and the frame says the last one it took,
  as a sandboxed game's frames do. The game then lands its frames where the view was shown,
  from the raw events' times, and a frame that lands there hands the display the trajectory it
  was showing, as in the sandbox. A raw event that comes after the window's (the game read its
  input between the two) is taken at once and not steered again; one the window never brought
  (Steam's overlay took it) is let go after a whole read of the game's input has passed.
- For a pan button the game takes the original world point from the matched press and the
  pointer position from the matched release. The display may already have moved the view
  when the game reads the press. Picking in that later view would apply part of the drag
  twice. A press and release between game frames also ends the display's hold. A grip
  belongs to the view generation that supplied it and cannot carry into another world.
- Its window is never the foreground one, so it registers with `RIDEV_INPUTSINK` and acts
  only while the game's window is the foreground one (input typed in other programs is
  counted, nothing more). When the window loses it, the keys and buttons held go up, as the
  game's do. It never takes the focus or moves the pointer. Registered without `RIDEV_NOLEGACY` or
  `RIDEV_NOHOTKEYS`, it leaves the game's window messages and the system's hotkeys as they were.
- A raw key is a position on the keyboard, and the game's bindings are the characters the layout
  puts there. The game's thread gives the raw input thread each key's KeyCode under the window's
  layout, and again when the layout changes (on Linux it looks after a key that types nothing, a
  focus change or a key that came as another). A key goes up as the KeyCode it went down as. In
  the sandbox the launcher, whose window has the layout, sends the KeyCode with each key.
- Raw input has one target per device and process. A keyboard or mouse registration another
  part of the process made first stays theirs, and that device is not steered
  (`smooth camera: raw input: ... registered by another raw input user`). One that takes ours
  over later is checked every 2 s and when the window comes to the foreground, and logged once
  (`... took over the keyboard`); the view then moves from the game's frames for that device.

On Linux the same steer and matcher run in Moono's `OniMoono` executable
(`async_camera_linux.c`), beside its display thread:

- A thread of its own, on an X connection of its own, takes the X Input Extension's raw key,
  button and motion events (XI 2.2, selected on the root window for the master devices) as they
  come. A raw key's keycode is GLFW's X11 scancode. A raw button is the physical one, mapped by
  the core pointer mapping as the window's buttons are. The wheel comes as buttons 4 and 5, or,
  from a device with a vertical scroll valuator (libinput's, XWayland's), as raw motion on it: a
  turn for each increment, as the X server's buttons 4 and 5 for the window. X makes no raw
  events for its auto-repeat, so the window's repeats are not matched.
- Raw events come whatever window has the focus. It acts only while the game's window has the
  keyboard focus (`GetInputFocus`, as the display thread's pointer reads it), and when the window
  loses it (`FocusOut`, which its connection selects on the game's window), the keys and buttons
  held go up, as the game's do. Event selections are per connection: the game's own events stay
  as they were. It grabs nothing, takes no focus and never moves the pointer.
- It needs `libxcb.so.1` and nothing more: the X Input Extension's requests go through libxcb's
  own `xcb_send_request`, as `libxcb-xinput` would send them.
- A native Wayland window has no such events for a client (Wayland gives a client the input of
  its own focused surfaces only), so there the view moves from the game's frames:
  `smooth camera: raw input unavailable (the game's window is not an X11 one ...)`. An X server
  without the X Input Extension 2 says so in the same line.
- X has one raw event stream per client, so no other part of the process can take it over.

With `--frame-stats` the 5 s report adds `smooth camera: raw input: N events, N steered, N came
after the window's, N the game never took, N without the window's focus`. Every log has
`smooth camera: raw input: alive (...)` once the first raw events come with the window in the
foreground. When the window brings 8 key and button presses and raw input none, the log says
`smooth camera: raw input: fault: ...` and the view moves from the game's frames again.

During a pan or wheel zoom, the game takes the pose and remaining pan at the input time
from the same trajectory as the display. This includes a pan after a zoom: ONI's size can
stay a few floating-point steps from the target indefinitely. A wheel turn takes effect at its
event time only if the game accepted the zoom. A new target or a focus flight still belongs
to the game. A zoom moves the edges even when its center stands still, so a handover
measures the change of scale too.

A game frame can still land away from the view shown: the game moved its camera itself (an
Automated Notifier or a message focusing the camera on something, the first frame after a long
stall). On Windows and Linux the display thread then eases the difference out over the game's
frame time (at least 1/120 s, at most 0.1 s), from the view shown to the new frame's, instead of
cutting to it; under 2 pixels it cuts. A new world or window size still cuts.

A frame 500 pixels or more away starts a camera flight the display could not foresee (a message
or a Duplicant portrait focusing the camera, the Home key). ONI takes the flight's first step in
that frame at once, a third to a half of the flight at 15 fps, so the original shows it as one picture
1,400 to 1,500 pixels from the last. Eased over the frame time, the display moved 1,000 to 1,400
pixels a refresh for 4 to 6 refreshes and then dropped to the flight's own 150. It eases such a
jump over 0.4 s instead: its fastest refresh then moves about as far as ONI's flight does in its
first frame at 60 fps (its zoom speed of 5 gives a time constant of 0.2 s; over 0.25 s it moved 1.5
to 1.8 times as far), and the flight's next frames and a pan key pressed during it join that
glide rather than restart it. A pan button gripped during it, or held when the flight starts,
pins the center to the pointer, as in ONI, where a drag cancels the flight but not its zoom; the
zoom goes on easing from the size shown. Cut, that zoom jumped 800 to 2,300 pixels in one picture.

A key or wheel event steered from its own time can change the view under a picture the display
thread already drew for the next refresh: a pan key let go after that picture showed the view
past where the key's release leaves it, and the next picture stepped back about 10 pixels at a
15 fps cap (since the release keeps the step under way, only when the picture is for past that
step's end). The display eases that difference out from the drawn picture over the game's frame
time in the same way, so the view never steps back.

In the sandbox the launcher counts a pan key's up from the refresh its last picture was drawn
for, when that is ahead of the key (by at most 0.1 s): the release keeps the step that picture
showed, and the view goes on from it with no difference to ease out. The game takes the up at that
time too, even when it is ahead of the frame that takes it: the frame's trajectory lets the pan go
there. Events after such an up count from it on, in order. At a 15 or 30 fps cap on a late-game
colony, key ups with a gap of over 2 px went from 2 to 7 a run to none, with no steps back in the
tails.

Both display threads draw the same picture: the Linux shaders (`async-camera.glsl`, compiled to
`async-camera-spirv.h` by `scripts/build-async-camera-spirv.sh`) are the Windows HLSL's, and
the trajectory, the frame handed over and the pass's constants are the same
(`async_camera_model.h`).

### Smoothness while moving

With `--frame-stats`, each display thread logs every 5 s its pictures
(`smooth camera: native display, …`) and, when the camera moved, how smooth that was, counting
only pictures shown during motion (`async_camera_metrics.h`):

- `coverage`: the share of display refreshes during motion that got a new moved picture;
  `missed` the refreshes that showed the last one again. A picture moved when it shifts or
  scales the view by at least 1/16 of a screen pixel: less does not show, and the end of an
  eased stop, where float rounding leaves some refreshes on the same pose, is no missed refresh. Refreshes come from DXGI's frame
  statistics on Windows and `VK_GOOGLE_display_timing` on Linux when they cover at least 90 % of
  the moved pictures in that window or motion, else from the present times over the refresh
  period. DXGI gives no statistics for long stretches in a window, so the estimate is the usual
  source on Windows. The native display line shows DXGI's raw counts, how long handovers held
  the display thread, the draws that waited for one, and how DXGI presented the pictures
  (`IDXGISwapChainMedia`): composed by DWM, or on an overlay plane, without composition. Full
  screen (RTX 3090, 2560x1440), the launcher's pictures go on an overlay plane; a screen recording (Desktop
  Duplication) makes DWM compose them while it runs.
- `interval mean`, `p99`, `longest`: time between moved pictures.
- `snap`: how far the view jumps, in screen pixels, when a game frame replaces the trajectory.
  At a drag's end (the frame that takes the button's up, or the launcher's steer of it) the jump
  is from the picture shown then, which a drag puts where the pointer holds the world, and a
  gap is eased from it as a glide: an up the launcher did not steer (raw input off, Wayland)
  does not cut to the game's release pose. Since #205 the jump counts a change of zoom too, as
  the picture's edges move by it (`camera_pose_gap`); before, it was the center's alone, so
  snaps from older builds' logs are not comparable during a zoom.
- `glides`: game frames that landed more than 2 pixels away and were eased in, with the mean
  and largest distance eased.
- `speed step`: how much the view's speed on screen changes from one moved picture to the next,
  from the poses the pictures were drawn for and the refreshes they were drawn for (a zoom as the
  speed of the picture's edges), in pixels per refresh per refresh: mean and largest. An eased pan
  changes by a pixel or two; a correction, or a picture drawn for another time than it shows,
  by more. `jolts`: the steps over 4 pixels. `reversals`: moved pictures whose motion turned back
  against the last one's (a view springing back), both at least half a pixel a refresh. Pictures
  that missed a refresh change nothing here: the step is between the poses over the refreshes
  between them.
- `steers` (the sandbox's launcher): pan key and wheel events that moved the view, and the time
  from each event to the first moved picture after it, within 0.5 s (later, the event moved
  nothing on screen: a pan held against the world's edge); `stalled steers` are those that came
  while the game had sent no frame for 100 ms (a collection, a slow frame).

`scripts/raw-input-linux.sh` (Linux, through runq) runs the game outside the sandbox on an Xvfb
twice, with raw input on and off, and plays the same keys, wheel turns and a right drag through
XTEST (which makes raw events as a keyboard and mouse do) while the game's thread stops for
800 ms every 5 frames (`ONI_TEST_STALLS`): the window's events must be the same in both runs (auto-repeats folded),
and its summary has the raw input lines and the display thread's moved pictures through the
stalls. Its lanes run lavapipe, so it shows what moves and when, not how smoothly.

`scripts/smooth-camera-pans.sh` (Windows, through runq) measures these on a colony: full
screen at 2560x1440, speed 3, the game capped at 15 fps (`FPS=30` for 30, `FPS=0` for no cap,
the game's vsync pacing), 40 s of pan keys,
clicks and right drags posted to the sandbox's launcher window (the drag's pointer moves every
8 ms, as a real mouse's do), then a summary of the 5 s windows and the game's frame rate;
`SAVE` names the fixture, `SMOOTH=off` runs without the smooth camera for a comparison, `MARGIN=`
sets the margin row (`--smooth-camera-margin`).
The display thread reads the pointer and its buttons from the system, which a posted drag never
moves or presses, so it saw no drag and followed one only through the game's frames. The test
hooks' `ONI_TEST_CAMERA_POINTER` (on in these runs; `POINTER=0` turns it off) gives it the
pointer and buttons the launcher's window took from the posted messages instead, so a posted
drag moves the view between game frames as a real one does.
`CASES=1` (in the sandbox) plays odd cases in place of the cycle, each named in `pans.log`, and
the summary gets a row per case: a steady pan, a 9 s pan into the world's edge and one back,
changing the game's speed and pausing during a pan, a pan started paused, wheel zoom during a
pan, switching asteroids, the camera's Home key, the pause menu opened and closed with a key
held, and last the window losing the focus with a key held. `NOSANDBOX=1` runs the game outside the sandbox, which ignores input posted to its window: the
game's input script plays the same cycle at frame boundaries. The display thread there learns of
a key only from the next frame, so each key down and up shows as glides; its coverage and late
pictures still compare (with `--smooth-camera-raw-input off`). `RAW=1` runs it outside the sandbox
with raw input: the test hooks' `ONI_TEST_CAMERA_INPUT` plays pan keys with a keyboard's auto-repeat
and wheel turns from a thread of the display's DLL, each at its own time between frames, as
`WM_INPUT`'s records read by the same decoding as the system's, and hands each to the game's window
at its next read, as a real event's message. While it plays, the game's window counts as the
foreground one, as it does for a person at the keyboard (a test run never takes the focus), and the
window's copy of each key carries the key's scan code, as GLFW's do (with none, the game's keyboard
layout mapped it to no key and saw each held key as a tap). That checks the decoding, the matching,
the steering and where the frames land; not Windows' delivery of `WM_INPUT` nor pointer drags, which
need a person at the keyboard and mouse.

A fixed cap gives steady frames whose pictures reach the launcher at once; a loaded PC does not.
The test hooks' `TestCameraLoad` gives a run that unevenness, each from a seed so a run repeats
(`SEED:MIN-MAX[:SPIKE[:SMIN-SMAX[:FROM[:HITCH:HMIN-HMAX]]]]`, in ms: a time drawn evenly from MIN to MAX, or with
SPIKE percent chance from SMIN to SMAX, 150 to 300 by default, or with HITCH percent chance from
HMIN to HMAX, from game frame FROM on):
`JITTER=` makes each game frame last at least the time drawn (`ONI_TEST_CAMERA_FRAMES`; with
`FPS=0`, `JITTER=7:45-85:3:150-300:640` is 12 to 22 fps with a spike in 3 % of frames);
`HANDOVER_DELAY=` holds each picture that long between the game reading its camera and handing it
to the launcher (`ONI_TEST_CAMERA_HANDOVER_DELAY`); `INPUT_DELAY=` makes the launcher's window
thread take a key, button or wheel event that long after it came to an idle thread, the events
queued meanwhile at once after it (`ONI_TEST_CAMERA_INPUT_DELAY`); not the pointer's moves, which
the display thread reads from the system's pointer. `BURN=N` runs N busy loops of the run's own at
normal priority during the cycle, a real CPU load.

Measured with `CASES=1` on a late-game colony (RTX 3090, 2560x1440, speed 3), a held key's
frames handing the display the trajectory it showed: a 3 s steady pan glided 1 to 3 times (5 to
21 px) where each frame's own trajectory glided 30 to 39 times (36 to 60 px), at a 15 and a 30 fps
cap. Two cases glide by design: the camera's Home key (the game flies the camera itself, 600 to
1,300 px eased over 0.25 s) and, in that colony, a moment where the game zooms and moves the
camera by itself during the 9 s edge pan.

One `smooth camera: motion burst: …` line follows for each motion that ended (four refreshes
without a moved picture), ending with its start on the display thread's clock (`from … s`: the
`QueryPerformanceCounter` seconds the script's `pans.log` uses on Windows). `scripts/frame-split.py` sums them into a table per log.

### How smoothness is measured

The counts above say how often something went wrong, not how it looked. `scripts/camera-smoothness.py`
measures what the screen showed: the view's position at each display refresh during motion, set
against an ideal path. With `ONI_TEST_CAMERA_TRACE=PATH` (the test hooks) the display thread
writes a line to PATH for each picture it presents (when, for which refresh, the pose), each game
frame handed over and each input event it steered (`async_camera_metrics.h`), and the game logs
where its camera was at each frame (`camera trace: G` in `Player.log`), which are the pictures
when the smooth camera is off. With it off in the sandbox, the launcher's window presents those
pictures and writes the trace too (`SandboxPresent`): its DXGI present count as each present
returns and DXGI's frame statistics, so each game frame goes on the refresh it reached the screen
at, as the display thread's pictures do. Before that, the script put each game frame on its own
refresh by the mode's whole rate (59 Hz for a 59.95 Hz display): at 60 fps that hid the refreshes
the display repeated and the pictures it never showed. `scripts/smooth-camera-pans.sh` sets it and ends with the report.

The refreshes are the display's own: on Windows the trace carries DXGI's frame statistics (which
refresh each present reached the screen at, and when), so the script takes the refresh period
from the times between the display's refreshes (not their count, which skips refreshes in a
composed window) and puts each picture on the refresh it showed at. Without them (Linux, older traces) it uses the period the display thread paced by and the
refresh each picture was drawn for. The two can differ: a 59.94 Hz display reports a whole 59 Hz
mode, and pictures paced at 59 Hz miss about one refresh a second, which the paced period hides.
With `--log Player.log` the header also says how much of the run DWM composed (`composed by DWM`,
from the native display lines). Composed, the refresh times are DWM's: a test run's window, never in
the foreground, goes on an overlay plane at times and is composed at others, with no change of its
own (another application on the desktop holding the overlay plane, say). On the test monitor the
composed runs report DWM's 59.951 Hz and those on an overlay plane 59.869 Hz, and composed runs miss
about twice as many refreshes (2.1 to 2.9 % of moved pictures against 1.0 to 1.3 %) and have two to
four times the stall jank (late-game colony, 15 fps cap: 64 to 225 against 24 to 40 a minute).
Compare runs with the same share.

The ideal path is a quadratic least-squares fit to the shown positions over 100 ms either side of
each refresh. Input may change the motion at once, so no fit crosses an input event (a key, a
button, a wheel turn, a drag) and the 120 ms after it; those refreshes count only toward latency.
Nor does one cross the refresh where the view comes to the world's edge: ONI's
`ConstrainToWorld` stops it there from one frame to the next, at full speed. The trace gives the
limits (an `L` line whenever a frame's limits change), and the script works out where the view is held
by them. In the edge case this took the jank of a run from 7.3 to 2.3 % and from 11.0 to 9.9 %.
A game frame landing 500 px or more away after the game set a camera target (the `H` line's flight
flag, or a `camera trace: T` line in Player.log up to 500 ms before: a message focusing the camera,
the Home key) is the game moving the camera itself, eased by design, and the 250 ms after it are
left out. The `T` line covers a target set while a pan key is held: that frame's update cancels
the flight at once, so its flag is off, but the target's zoom goes on (the late-game fixture's
cycle has one, about 15 s in, a 1,200 px glide). One that far away on no flight is the display's own miss and
counts: before this split, the 850 to 1,500 px glides after a right click with a key held at 1 to
2 fps were left out (four in a run that scored 0.7 % jank, 3.5 % with them counted). The flights'
starts are reported apart, in a `game flights` line: the largest step a refresh from such a frame
to 0.1 s after the refreshes left out, and the refreshes that moved over 200 px, which read as a
jump. A zoom counts as the picture's edges'
motion. The metrics, over the refreshes during motion:

| Metric | What it is | What a player notices |
|---|---|---|
| error p99 (px) | The shown position's distance from the ideal path, 99th percentile; p50 and max beside it | Under 2 px: nothing. 5 to 10 px: an occasional nudge. Over 20 px: a visible jump |
| jitter (%) | RMS of each refresh's motion less the ideal path's, over the ideal path's mean motion a refresh (refreshes moving 0.5 px or more) | Under 10 %: an even glide. Over 50 %: judder, the stepping of a low frame rate |
| held (%) | Refreshes that showed the last picture again in the middle of a motion | Each one is a stutter: the view stops for a refresh, then catches up |
| jank (%) and major (/min) | Refreshes whose motion is off the ideal path's by more than 1 px + 25 % of it; major: those off by over 4 px, a minute of motion | A visible hitch; majors are the ones a player points at |
| path and stall jank | Jank split by cause: stall jank at a refresh that got no new picture or the two after it (the display missed a refresh and catches up), or whose picture replaced one that never showed (two presents in one refresh, a step skipped), path jank the rest (pictures on time, drawn off the path: a glide, a late handover) | Stalls come from pacing and load; path jank from the camera's own motion |
| path jank after | Major path jank a minute by the input it came after, within 0.5 s (`pans.log`): a pan key's press, its release, a pointer button's release, none | Points at the handover to fix: a release whose tail steps back shows as key-up jank (101/min against 0 in a try that did) |
| back steps | Refreshes whose step goes back against the view's motion over the 4 refreshes before it, by over 1 px and a tenth of that motion (one per snap); input spans count | Each is the view snapping back, the jump a player reports |
| latency p50/p95 (ms) | From each pan key's press (`pans.log`) to the first refresh that moved the view 0.5 px its way | Under 50 ms feels attached to the key; over 100 ms feels sluggish |
| screen | How many refreshes after its draw each picture reached the screen (1: drawn just after a refresh, shown at the next; 2: queued a refresh behind the one before), and the pictures that never showed: DXGI's statistics never name them, and the read of them during the refresh they would have had (each draw reads them just after its present) still found an earlier picture there. Their refreshes count as held | 2 refreshes is a refresh more latency, steady; a picture replaced is a stutter. Before the check, such a picture was put on its refresh by the present counts alone (two presents over two refreshes), so the report read 0 % jank where 2.5 % of the moving refreshes repeated a picture |
| missed refreshes while moving | Per minute of motion, refreshes that showed a moved picture again because the next one came late: `late draw` when the display thread drew none for that refresh (left out during a posted drag, whose pointer moves every 8 ms), `late flip` when it drew one in time and presented it, and the picture still reached the screen a refresh or more later | Per minute, so it compares across refresh rates where the per-refresh shares do not: at 280 Hz each miss is a 3.6 ms hold and a double step. On the RTX 3090 at 2560x1440: 0/min at 59.9 Hz, 60 to 160/min at 280 Hz, nearly all late flips |
| steady pans | While a pan key is held at full speed (0.3 s after its press to its release, no pointer button down then or 0.5 s before, no game flight), each refresh's step along the key against the mean step of the 3 refreshes either side: the spread (RMS of the differences over the mean step) and the share of uneven refreshes (off by over 1 px + 25 %) | Judder at a near-display frame rate: a game at 50 fps on a 60 Hz display repeats every sixth picture (steps 0, 1.2, 1.2, …); the fit-based jitter blurs that into the ease of the pan, this does not |

Where the numbers come from: frame-time tools rank smoothness by the slow tail (the 1 % lows and
percentile curves of [NVIDIA's stutter analysis](https://developer.nvidia.com/content/analysing-stutter-%E2%80%93-mining-more-percentiles-0),
CapFrameX's stutter rule of a frame over 2.5 times the average), and PresentMon's animation error
compares how far the game moved the scene with how long the picture showed
([PresentMon's metrics](https://github.com/GameTechDev/PresentMon/blob/main/README-CaptureApplication.md),
[Gamers Nexus on animation error](https://gamersnexus.net/gpus-gn-extras-cpus/problem-gpu-benchmarks-reality-vs-numbers-animation-error-methodology-white)).
Here the display thread presents every refresh, so frame times say little; the error and jank
apply the same idea to positions on screen. Judder grows with speed and with lower frame rates
([Daly et al., SMPTE 2015](https://journal.smpte.org/periodicals/SMPTE%20Motion%20Imaging%20Journal/124/7/21/),
[Chapiro et al., 2019](https://achapiro.github.io/Cha19a/cha19a.pdf)), which is why jitter is
relative to speed. Speed discrimination holds at a roughly constant fraction of the speed (5 to
10 %, [McKee and Nakayama](https://pmc.ncbi.nlm.nih.gov/articles/PMC6725555)); a single refresh's
change is harder to see, so jank takes 25 % plus a pixel. On a sample-and-hold display each picture
smears by the distance moved over one refresh ([Blur Busters](https://www.blurbusters.com/persistence-vs-motion-blur/)),
so a few pixels of error at a fast pan hide in that blur, and the same error in a slow pan does not.

Checked on the late-game colony (RTX 3090, 2560x1440 at 59 Hz, speed 3), each a single run of
40 s; lower is better:

| Run | error p99 | jitter | held | jank (major) | latency p50/p95 |
|---|---|---|---|---|---|
| Smooth camera off, 15 fps | 85 px | 203 % | 65 % | 74 % (2,400/min) | 73/121 ms |
| On, 15 fps | 5.1 px | 9 % | 0.3 % | 1.6 % (33/min) | 22/50 ms |
| On, 30 fps | 11.4 px | 16 % | 0.6 % | 1.7 % (52/min) | 29/50 ms |
| `CASES=1` at 30 fps, before 4a2b3ccdf | 34 px | 26 % | 1.4 % | 3.5 % (123/min) | 17/45 ms |
| `CASES=1` at 30 fps, after it | 6.2 px | 5 % | 0 % | 1.2 % (35/min) | 27/55 ms |
| On, 30 fps, every 20th picture dropped (`--drop-every 20`) | 30 px | 40 % | 4.5 % | 9.9 % (315/min) | |
| `RAW=1` at 30 fps, the old test source (held keys seen as taps) | 41 px | 215 % | 0.5 % | 16.7 % (485/min) | 25/477 ms |
| `RAW=1` at 30 fps, its keys held | 22 px | 24 % | 1.0 % | 4.0 % (115/min) | 19/44 ms |

The rows with the smooth camera on at 15 and 30 fps are current master's baseline. The smooth camera
takes the game's frame rate out of the picture: 15 and 30 fps differ less than two runs of the same
setup can, and the 40 s cycle's clicks and drags make single runs noisy, so an A/B of a change to
steady motion is best made with `CASES=1`. Latency follows input, not smoothness: it separates the
smooth camera on from off and nothing else. Most of the jank left comes after the pan button goes up
(a right click or the end of a drag) and around a pan key's press or release: game frames land 10 to
40 px from the view shown and are eased in. Outside the sandbox, with raw input, there is about
twice as much (`RAW=1`), most of it as game frames are handed over.

`RAW=1`'s latency runs from each steered event (the trace's I lines; key releases and wheel turns
too) to the first change in the view's motion.

Near 60 fps, the case most players are in, measured with the smooth camera on and off
(`SMOOTH=off`) in turn on the same colony and seed, both on the overlay plane (59.87 Hz); latency is
the median time from a pan key's press to 2 and to 40 px of motion its way, and the late-game
colony's rows count its paused stretch, where it runs at 60 fps:

| Run | jank | held | steady pans uneven (worst) | latency 2/40 px |
|---|---|---|---|---|
| Early colony, 60 fps, off | 3.0 % | 1.5 % | 4.0 % (31 px) | 61/111 ms |
| On | 3.7 % | 1.5 % | 2.9 % (36 px) | 43/82 ms |
| Late-game colony, 60 fps, off | 3.7 % | 1.6 % | 3.7 % (31 px) | 57/107 ms |
| On | 3.4 % | 1.4 % | 1.9 % (36 px) | 42/88 ms |
| Late-game colony, 60 fps with 3 % of frames 30-80 ms and 0.2 % 150-250 ms, off | 7.2 % | 3.1 % | 8.5 % (300 px) | 51/100 ms |
| On | 3.0 % | 1.3 % | 3.7 % (36 px) | 41/82 ms |
| Early colony, 50 fps, off | 34.8 % | 15.1 % | 40.5 % (39 px) | 29/80 ms |
| On | 3.1 % | 1.7 % | 3.5 % (70 px) | 39/87 ms |

At a steady 60 fps the two look the same; the smooth camera answers a key about 20 ms sooner, as
the game's own pictures wait in the swap chain's queue behind the display's refreshes. A slow
frame shows off as a stop and a jump (300 px for a 200 ms frame) and on as nothing. Below the
display's rate, off repeats a picture every few refreshes (40 % of the steps of a steady pan
uneven at 50 fps) and on stays even; there the game's own pictures go out at once, and on is
about 10 ms later to the first 2 px and level by 40 px. Composed by DWM, either way loses about
twice as many refreshes and a refresh of latency. On the overlay plane both lost a refresh every
1.15 s on the test machine (see "The frame rate with vsync").

Since the display thread presents at sync interval 0 on the overlay plane, on the early colony
(refreshes that showed the last picture again while moving, and steps off their neighbors' mean
by over 1 px and 25 %, from DXGI's statistics; latency to 2 px):

| Run | held | uneven steps | latency 2 px |
|---|---|---|---|
| 60 fps with 3 % of frames 30-80 ms and 0.2 % 150-250 ms, before | 2.0 % | 4.8 % | 42 ms |
| After | 0.3 % | 0.7 % | 26 ms |
| 50 fps, before | 1.8 % | 3.8 % | 38 ms |
| After | 0.3 % | 0.9 % | 25 ms |

With OpenGL or Direct3D 11, or on Windows with Present through Direct3D off, the row is locked
and the option does nothing (`Player.log`: `smooth camera: off (…)`).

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

The smooth camera patches `CameraController.Update`, `ConstrainToWorld` and `OnKeyUp`,
`KInputController.Bind` (a postfix that notes changed bindings),
`PlayerController.UpdateDrag`, `KAnimBatch.Register`, `LightBufferCompositor.OnRenderImage`,
`PropertyTextures.GetVisibleCellRange`, `Grid.GetVisibleExtents` and `SimDebugView.UpdateData`,
rewrites calls in `World.LateUpdate`, `KBatchedAnimUpdater.UpdateVisibility`,
`BlockTileRenderer.Render`, `PropertyTextures.LateUpdate`, `SimDebugView.UpdateData`,
`OverlayScreen.LateUpdate`, and mirrors `CameraController.RenderCameraForTimelapse`,
`LightBuffer.LateUpdate` and `Game.LateUpdate`. It is checked and installed as a tweak is (fingerprints, rewrite counts, all or
nothing).

The camera's rule, which the display thread predicts (`CameraTrajectory`,
`src/OniMoono.NativeHost/async_camera_law.h`), the sandbox's launcher steers by and the game's
frames land on, reproduces the game's own code. Each method it follows has a reviewed
fingerprint: `CameraController.NormalCamUpdate` (pan speed, easing, zoom), `PointUnderCursor`
(the zoom's anchor), `ConstrainToWorld` (the limits), `OnKeyDown` and `OnKeyUp` (which keys
pan, when the camera ignores them), `KInputController.Update`, `UpdateModifiers` and
`UpdateScrollStates` (modifiers, the wheel once a frame), `PlayerController.UpdateDrag` (a
drag's grip) and `PlayerController.Update` (a click's cursor position). So do the patched
methods whose patches rely on what the body then does: `CameraController.Update`,
`PlayerController.OnKeyDown` (a click picks in the view shown) and
`LightBufferCompositor.OnRenderImage`. A game update that changes any of them turns the smooth
camera off until the new body is reviewed: one `game tweak smooth-camera: off, ... changed in
this game version` line, and its Tweaks row grayed out, labeled NOT AVAILABLE.

Between game frames the camera keeps to the limits `ConstrainToWorld` has that frame: the active
world's bounds, or, when another mod patches the method, the limits measured by running the patched
method on the camera pushed past each edge (position restored, the smooth camera's own hooks out of
the way). A clamp a mod skips has none (Bigger Camera Zoom Out, FreeCamera); a probe that throws
turns the smooth camera off. When another mod patches one of the others (any
patch on the camera's input methods, a prefix, transpiler or finalizer on the rest), the async
camera turns itself off for the session, with
one `smooth camera: off (MOD patches Type.Method)` line, and the Tweaks screen lists the overlap on
its row. Its rewrites never throw when a mod's transpiler ran first: the method is left as it is.

## Tests

- `tests/OniMoono.UnityEngine.Tests/AsyncCameraTests.cs`: motion, picking, the stored views.
- [`tests/e2e/async-camera.yaml`](../../tests/e2e/async-camera.yaml): pan, zoom, clicks, building,
  overlays, save and captures with it on.
- [`tests/e2e/async-camera-stall.yaml`](../../tests/e2e/async-camera-stall.yaml): the display
  thread's pictures through a blocking collection and an autosave in a late-game colony.
- `src/OniMoono.NativeHost/async_camera_test.c`: the display model and the motion metrics, run by
  the Linux executable's build.
- `tests/scripts/test_camera_smoothness.py`: `scripts/camera-smoothness.py` ranks held, late and
  stray pictures and a 15 fps game worse than an even pan, and times a key's latency.
- `tests/OniMoono.UnityEngine.Tests/CameraSteerTests.cs` and
  `SandboxCameraFrameTests.cs`: the sandbox launcher's key and wheel steering and its checks of
  the game's frames.
- `src/OniMoono.NativeHost/async_camera_test.c` also tests raw input's steer and matcher
  (`async_camera_input.h`) and the reading of Windows' raw events.
- `scripts/raw-input-delivery.sh` (Windows) and `scripts/raw-input-linux.sh` (Linux): the
  window's events the same with raw input on and off.
- [`tests/e2e/smooth-camera-layout.yaml`](../../tests/e2e/smooth-camera-layout.yaml): the pan keys
  of a French layout, by what raw input steered.
- [`tests/e2e/smooth-camera-unreviewed.yaml`](../../tests/e2e/smooth-camera-unreviewed.yaml) and
  [`smooth-camera-missing.yaml`](../../tests/e2e/smooth-camera-missing.yaml): off, with its row
  grayed out, when a body it follows changed or a member it needs is gone.
- `ONI_ASYNC_CAMERA_THREAD=1` starts the Linux display thread on a software device too (the
  lavapipe test lanes), `0` keeps the presenter's camera for a comparison.
- [`tools/D3d11Native/async-camera-colors.cpp`](../../tools/D3d11Native/async-camera-colors.cpp):
  the Windows shaders under Direct3D WARP (paths, buildings, map edges and glass as the sky
  changes); build and run commands at the top of the file.
