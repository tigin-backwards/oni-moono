# The Steam overlay for the sandboxed game, presented by the launcher (2026-12-07)

The question: can the Steam overlay (and Remote Play, and other overlays) work for a game in
Moono's sandbox, if the launcher, which Steam starts and which runs outside the sandbox,
presents the game's frames and owns its window? Steam's overlay would then load into the
launcher and hook the launcher's present and window, unchanged, and nothing of Valve's would run
next to mod code.

Status: on by default in the sandbox since 2026-12-07 (the user's decision: not a mode). The
launcher presents the game's pictures whenever the sandbox runs, with Vulkan or Direct3D 11 on
Windows, Vulkan on Linux and Metal on macOS; OpenGL and `--sandbox-present-game` leave the game
presenting itself ([SANDBOX.md](../SANDBOX.md#how-the-game-is-shown)). Measured, 2026-12-07:

- **Windows:** the sandboxed game's Vulkan pictures go through a texture the launcher makes, and
  the launcher presents them in its own window, at the same frame rate. Input, the cursor, the
  window's modes and hangs are handled ([Implementation](#implementation)).
- **Windows, with the user's Steam:** with `--sandbox-present-launcher` in the launch option,
  Shift+Tab opened Steam's overlay over the sandboxed game's main menu, F12 took a Steam
  screenshot, and Steam's FPS counter and notices drew in the launcher's window. But Steam's
  `gameoverlayrenderer64.dll` was also loaded in the sandboxed game ([below](#steams-overlay-dll-in-the-sandboxed-game-windows)).
- **Linux:** the same through Vulkan memory the launcher exports; the game then needs no
  display at all.
- **Linux, with the signed-in test Steam:** Steam's overlay sits in the launcher and not in the
  game. With `--sandbox-present-launcher` in the launch option, Shift+Tab opened the overlay over
  the sandboxed game's main menu in the launcher's window, through Steam's Vulkan layer in the
  launcher, and closed it again.
- **macOS, on the GitHub runner:** 1,800 pictures through memory the launcher shares, presented by
  the launcher's Metal layer.

## Implementation

Off by default. `--sandbox-present-launcher` (or `ONI_TEST_SANDBOX_PRESENT=launcher` in a test
run) at a sandboxed level turns it on; the launcher passes the setting to the game. Code:
`src/OniMoono.Host/Sandbox/SandboxPresent.cs` (the launcher's server, the game's client),
`src/OniMoono.Desktop/Gl/RemotePresent.cs` (the wire records, the launcher's window),
`VkDxgiTarget` (Windows), `VkRemoteTarget` and `LauncherVkPresenter` (Linux).

**What crosses the launcher's pipe or socket.**

| Way | What | Checked by the launcher |
|---|---|---|
| game → launcher, `present-window` (JSON) | the hidden window's handle (Windows: kept only when the running game's), place, size, mode flags, title | sizes 1..16384, positions ±32767, the title cut to 100 characters |
| game → launcher, `present-control` (28-byte records, fire and forget) | cursor mode; cursor image (at most 256x256 RGBA); default cursor; the IME's state and caret; the window's place, size and mode after `Screen.SetResolution`; hide at the quit; title; clipboard text (Linux, at most 1 MB) | each kind's ranges and payload length before reading the payload (`RemoteControl.PayloadLength`); one out of range ends the connection |
| game → launcher, `present` (binary, the presenter thread) | Windows: a texture (LUID, size); Linux: an image (device and driver UUIDs, size, whether it can import semaphores); a picture (size, sync interval) | sizes, the interval 0..4, the picture inside the texture |
| game → launcher, `present-clipboard` (Linux) | a read of the clipboard | at most 1 MB back |
| launcher → game, `present-input` (40-byte records) | GLFW's events of the launcher's window: keys, characters, buttons, cursor, scroll, focus, size, position, maximize, iconify, close, the IME's composition (at most 512 characters) | (the game's side reads them) |

The launcher never maps or parses the game's memory: it makes the GPU objects itself, from these
integers, and only copies the GPU image.

**Windows, measured** (RTX 3090, 1600x900 windowed on monitor 2, unfocused, sandbox at Standard,
the `early-base` colony with the Steam double that owns the DLCs, 4,800 frames, one run each on a
loaded machine):

| | game presents (today) | launcher presents |
|---|---|---|
| vsync | 58.4 fps | 59.9 fps |
| no vsync | 205.3 fps | 200.8 fps |
| the launcher's work a picture | — | 0.1-0.3 ms waiting for the game's GPU work; 0.2-0.3 ms copy and Present without vsync |
| a key from the launcher's window to the game's poll | — | median 11.1 ms, at most 16.7 (the wait for the next frame's poll) |

Measured working on Windows: the game's custom cursor (32x32) on the launcher's window;
`Screen.SetResolution` to 1280x720 windowed, a borderless fullscreen window (2560x1440 on monitor
2), maximized and back, each followed by the launcher's window; a hang (`ONI_TEST_HANG`): the
crash watcher, which now also watches the hidden window (`window-hidden`), wrote its hang dump
after 6 s, and the launcher's close button ended the game with 0xCFFFFFFF as Windows' "not
responding" box does (a box asks first, outside test runs). The IME follows the game's text
field on the launcher's window (`Win32Ime`, the same code), not measured: no input can be typed
into a test window here. Restarts reuse the launcher's window.

**Linux, measured** (lavapipe on Xvfb, the only Vulkan driver here): the launcher makes the
image's memory on a device of its own matched by device and driver UUID, exports it as an opaque
descriptor, and presents through a swapchain on its GLFW window; the game imports it. lavapipe
offers `VK_KHR_external_memory_fd` but not `VK_KHR_external_semaphore_fd`, so both sides wait for
their GPU work on the CPU there (hardware drivers share two semaphores instead; written, not
measured). 3,000 pictures went through the launcher on the fixture save, the launcher's copy and
present 2.4-3.0 ms a picture; the game ran at the same 6 fps as presenting itself (lavapipe's
rendering is the limit). The game has no display: GLFW's null platform, no X11 socket, `DISPLAY`
or `XAUTHORITY` in the sandbox, and its clipboard is the launcher's.

**Linux with Steam, measured** (the signed-in test Steam on Xvfb, the release player built by
`build.sh`, launch option `… OniMoono --sandbox standard --sandbox-present-launcher --renderer vulkan -- %command%`):
`gameoverlayrenderer.so` and Steam's Vulkan layer (`steamoverlayvulkanlayer.so`) were mapped in
the launcher only; the game had neither, and no X11 window of its own (the display held one
window, the launcher's). Shift+Tab in that window opened Steam's overlay over the game's main
menu, and a second Shift+Tab closed it, the menu showing again. Steam Cloud stayed "Up to date".

**macOS, measured on the GitHub runner** (`macos-sandbox.yml`, case `present`, the Apple
Paravirtual device, 960x540 windowed, Standard): 1,800 frames, the launcher's copy, present and
wait 3.6-4.7 ms a picture (the game's frame rate there was not compared with it presenting
itself). A second run (3,600 frames, run 47891990955) screenshot the runner's screen: the
launcher's window ("Oxygen Not Included", fitted to the 1024x768 screen) showed the fixture
colony with the runner's stripped textures. How it works:
IOSurface and `MTLSharedEvent` travel as Mach ports, which the launcher's Unix socket can't carry
and the game's Seatbelt profile gives no service to fetch them from. So the launcher shares memory
instead (a file's pages, sent as a descriptor as Steam's ring is), which both sides wrap in a
Metal buffer without copying (`newBufferWithBytesNoCopy`; Apple silicon's memory is the GPU's).
The game draws its picture into a linear BGRA8 texture over that buffer and waits for it; the
launcher copies the buffer into its `CAMetalLayer`'s drawable (`framebufferOnly` off), presents,
and waits for the copy before it answers. The game runs on GLFW's null platform (no window, no
`NSApplication`); the launcher's window needs AppKit's main thread, so the launch then runs on
another thread while the main thread runs the window (`MainDispatcher`).

**The default, measured** (Windows, the same setup as above, one run each):

| Case | Result |
|---|---|
| Vulkan (auto) | the launcher presents, 59.7 fps with vsync |
| Direct3D 11 (`--renderer d3d11`) | the device's back buffer copied into the launcher's texture (opened with `OpenSharedResource1`, keyed mutex); the launcher presents, 60.6 fps |
| OpenGL (`--renderer opengl`) | the launcher leaves it to the game before the start (`sandbox: the game presents its pictures itself (OpenGL draws to the game's own window)`), 57.2 fps |
| Vulkan's import failing (`--dxgi-fault import`) | the game gives up on the launcher (`present: the sandbox's launcher can't present …`), shows its own window, presents through Vulkan's swapchain |
| `Screen.SetResolution` exclusive | a borderless window over monitor 2 (2560x1440), no display mode changed; windowed again after |
| Started from Steam on Windows, Vulkan and Direct3D 11 | Shift+Tab opens Steam's overlay over the game, F12 takes a screenshot (its toast shown), both renderers; the game quits normally and Steam Cloud stays in sync |
| `sandbox-check-windows.sh all` | 431 passed, 0 failed |
| `sandbox-check-linux.sh all` | 211 passed, 0 failed (lavapipe as auto: the game presents itself there, the launcher saying why) |

**The IME, as far as a test run goes:** `tools/ImeProbe` ran in both modes (Microsoft Pinyin
selected for the game's thread). The game's side behaves alike: the same fields selected, the
same composition mode (`Auto`), no IME wanted. In a test run the game is never focused, so no
text field turns the IME on in either mode, and the launcher's IME (`Win32Ime` on its window,
the same code as the game's) logged no change. What is left: a focused game with a CJK IME,
typing into a text field (a person, or a test machine whose window may take the focus, with
a CJK input method installed: the Steam check's machine has none, so it wasn't driven there).

**Not done:** exclusive full screen (a borderless monitor-sized window in the sandbox, by
design: no display mode is changed from it); the Linux IME's composition (GLFW reports none);
OpenGL (the game presents itself, without the overlay).

**Windows with Steam, measured** (2026-12-07, the user's Steam, approved for one run; the launch
option `"…\host\OniMoono.exe" --sandbox standard --sandbox-present-launcher -monitor 2 -- %command%`,
set and put back with the keyboard alone through `steam://gameproperties/457140`): the launcher
presented the game fullscreen at 2560x1440 on monitor 2 (6,600 pictures, 16.4 ms a picture with
vsync); Steam's FPS counter and its "Access Steam features" notice drew in the launcher's window;
Shift+Tab opened the overlay over the main menu and closed it; F12 took a Steam screenshot; Alt+F4
quit the game normally (exit 0), and Steam Cloud uploaded nothing ("Skipping un-modified" for
every file, "Up to date" after).

### Steam's overlay DLL in the sandboxed game (Windows)

The same run found `gameoverlayrenderer64.dll` loaded in all four of Moono's processes: the
launcher, its crash watcher, the sandboxed game and the game's crash watcher (`tasklist /M`).
Steam's overlay follows `CreateProcess` into the processes the game it hooked starts, the
AppContainer game among them. In the sandbox it can't reach Steam (the container's object
namespace), so it draws nothing there, but Valve's code and its hooks run next to mod code. This
holds for every sandboxed start from Steam, launcher presentation or not: SANDBOX.md's "Valve's
libraries don't load in the game" was measured with the offline Steam double, which Steam does
not inject. Open: keep it out (the launcher starting the game through a path Steam doesn't hook,
or the game refusing the module before any mod loads), and what it can do from inside the
container. NVIDIA's capture hook (`nvspcap64.dll`) also loaded in both the launcher and the game.

## Summary

- **It works where it could be measured.** On Linux, from a real Steam, the overlay is loaded
  into the launcher (and its crash watcher) and not into the sandboxed game. The moment the
  launcher presented a window of its own, Shift+Tab opened the overlay there and closed it again
  (the launcher's window saw Shift but never Tab: the overlay took it). `ActivateGameOverlay`
  called in the launcher (where the broker forwards the game's call) opened it too.
- **Windows: the hand-off works, the overlay is not measured.** The prototype runs the sandboxed
  game (LPAC, Standard) with its pictures presented by the launcher.
  - The texture is the launcher's D3D11 texture, shared by NT handle and keyed mutex, which the
    game's Vulkan imports.
  - Input is GLFW's events, forwarded from the launcher's window.
  - The frame rate is the same as the sandboxed game presenting itself, within noise: 60.0
    against 59.5 fps with vsync, 258 against 230 without.
  - The launcher spends 0.2-0.5 ms a picture without vsync.
  - A key took 0.1-16.7 ms (median 8.6) from the launcher's window to the game's poll: the wait
    for the next frame's poll, as for a key in the game's own window.
  - Whether Steam's overlay hooks the launcher's swap chain needs the user's own Steam
    ([below](#what-the-user-needs-to-try)): every test run here uses the offline Steam double.
- **Prior art:** the shape is Chromium's (sandboxed renderer, another process presents), and
  Steam's overlay attaches to whichever Steam-started process presents. A lighter variant, a
  transparent "decoy" window of the launcher's over the game's window, draws the overlay without
  moving the game's presentation ([Prior art](#prior-art)).
- **Security:** the full hand-off narrows the sandbox. The game would no longer need a window
  of its own, and on Linux it would no longer need the X server, whose hole (keylogging, XTEST)
  the Linux sandbox accepts today. The new surface in the launcher is a handful of bounded
  integers per request.
- **Effort:** about 2 weeks each for Windows and Linux and about 3 for macOS for the full
  hand-off; 2-4 days a system for the decoy.
- **Recommendation:**
  1. Have the user try the prototype once with their Steam on Windows (5 minutes, below). It
     answers the one open question for Windows.
  2. If the overlay draws, build the full hand-off on Windows first, from the prototype. It
     likely also brings Remote Play, RTSS and OBS's game capture to the sandbox (not
     measured). On Linux it closes the X11 hole, which makes Linux next.
  3. Try the decoy window only if the hand-off's input and window work proves too large: it is
     a few days, but it leaves exclusive fullscreen, Remote Play and captures without the
     overlay.

## Prior art

Searched on the web on 2026-12-07; "[doc]" is a primary source (Valve's or a vendor's
documentation, upstream code), "[forum]" an issue thread or forum post.

- **Valve's overlay attaches to whichever eligible process presents.** Steamworks: the overlay
  hooks DirectX 7-12, OpenGL, Metal and Vulkan, is injected into games Steam launches, and is
  loaded by `SteamAPI_Init`, which must come before the device is made [doc:
  <https://partner.steamgames.com/doc/features/overlay>]. On Windows it also hooks
  `CreateProcessW` and follows child processes [forum:
  <https://steamcommunity.com/groups/SteamClientBeta/discussions/0/591769371817367894/>]; launchers
  that start the real game often show the overlay in the launcher and not the game [forum:
  <https://github.com/WombatFromHell/OriginSteamOverlayLauncher>]. How it hooks DXGI (wrapping
  `IDXGISwapChain::Present` in process): <https://fredemmott.com/blog/2022/05/31/in-game-overlays.html>.
- **Its Vulkan part is an implicit layer**, `VK_LAYER_VALVE_steam_overlay`
  (`SteamOverlayVulkanLayer64.json` on Windows, `steamoverlay_x86_64.json` on Linux), enabled by
  `ENABLE_VK_LAYER_VALVE_steam_overlay_1`, disabled by `DISABLE_VK_LAYER_VALVE_steam_overlay_1`
  [forum: <https://steamcommunity.com/app/1222140/discussions/0/5757294878574251106>,
  <https://github.com/flathub/com.valvesoftware.Steam/issues/1591>]. On Linux the layer draws
  (X11 surfaces only, not Wayland) and `gameoverlayrenderer.so` hooks glX and Xlib's event reads
  [forum: <https://github.com/ValveSoftware/steam-for-linux/issues/8020>,
  <https://github.com/ValveSoftware/steam-for-linux/issues/13812>]. So a launcher that presents
  through Vulkan or DXGI, started by Steam (or after `SteamAPI_Init`), is enough: nothing has to be
  loaded in the game.
- **Containers pass the overlay in; none keeps it out.** pressure-vessel (the Steam Linux
  Runtime) rewrites `LD_PRELOAD` so the host's `gameoverlayrenderer.so` loads inside the
  container (`--remove-game-overlay` opts out) and shares the host's `/dev/shm` and X socket
  [doc: <https://gitlab.steamos.cloud/steamrt/steam-runtime-tools/-/blob/main/pressure-vessel/wrap.1.md>];
  Flatpak Steam misses the Vulkan layer's manifest and users add it by hand (issue 1591 above).
  That is the opposite of what we want: Valve's code next to the sandboxed code. No public report
  of a sandbox (Sandboxie, AppContainer, bubblewrap, firejail) keeping the overlay working was
  found [doc: <https://sandboxie-plus.com/sandboxie/knownconflicts/>; forum:
  <https://github.com/netblue30/firejail/issues/7019>].
- **Gamescope (Steam Deck's Game Mode) composites the overlay instead of injecting it.** Its
  compositor (`steamcompmgr`) stacks windows marked `STEAM_OVERLAY` or
  `GAMESCOPE_EXTERNAL_OVERLAY` (the Steam client's own UI, a separate X client) above the game
  and routes input to them (`STEAM_INPUT_FOCUS`) [doc:
  <https://github.com/ValveSoftware/gamescope/blob/master/src/steamcompmgr.cpp>]. Games there
  still get `gameoverlayrenderer.so` preloaded [forum:
  <https://github.com/overload-development-community/olmod/issues/315>]; whether the in-game hook
  or gamescope draws Shift+Tab's overlay is reported as gamescope plus the client (issue 13812).
  If so, a sandboxed Moono on a Deck in Game Mode may already show the overlay: **not measured**
  (no Deck here).
- **Chromium and Electron are the closest precedent for the full hand-off.** The renderer is
  sandboxed and the GPU process presents; on Windows the GPU process makes a child window and the
  browser parents it, since DirectComposition draws only to a window of the calling process [doc:
  <https://chromium.googlesource.com/chromium/src/+/main/ui/gl/child_window_win.cc>,
  <https://codereview.chromium.org/1538803004>]. Steam's overlay then needs the presenting process
  to be the one Steam hooked: Electron games pass `--in-process-gpu` [forum:
  <https://github.com/ceifa/steamworks.js/issues/95>, <https://github.com/JamesMoulang/electron-steam-notes>].
  WebView2's out-of-process rendering has no answer yet
  [forum: <https://github.com/MicrosoftEdge/WebView2Feedback/discussions/4019>].
- **A "decoy surface" is the lightest known pattern** (Windows only, one public project:
  <https://github.com/PSG-Team/tauri-steam-overlay-surface>): the Steam-hooked process keeps a
  transparent, click-through, borderless window over the app's window, with a swap chain that
  presents empty frames at vsync. Steam draws into it, and the untouched pixels stay transparent.
  The app forwards Shift+Tab and F12. Its documented limits: a click is needed after Alt+Tab, the
  overlay's dimming blends a little differently, screenshots lack the overlay, and a frozen
  picture is shown behind the open overlay.
- **Cross-process frame transport is routine.** OBS's game capture passes a DXGI shared handle
  from its hook in the game to OBS (named pipe, shared memory; a Vulkan layer; a CPU fallback)
  and opens AppContainer games' objects in the container's own namespace
  (`\Sessions\N\AppContainerNamedObjects\SID`) [doc:
  <https://github.com/obsproject/obs-studio/blob/master/plugins/win-capture/app-helpers.c>];
  `IDXGIResource1::CreateSharedHandle` [doc:
  <https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_2/nf-dxgi1_2-idxgiresource1-createsharedhandle>].
  Moonlight and Sunshine capture and present in another process too; a Steam-started client of
  theirs gets the overlay as any game does.

**Verdict.** Presenting from the process outside the sandbox is the established shape: it is
Chromium's (renderer sandboxed, GPU or browser process presenting), and Steam's overlay is known
to attach to whichever Steam-started process presents. Nobody has published it for a sandboxed
game with Steam's overlay. Two variants follow from the prior art, and the prototype covers the
first, the probe the part both share:

1. **Full hand-off** (Chromium's shape): the launcher owns the window and presents every frame.
   The overlay, Remote Play, screenshots, RTSS, OBS and the NVIDIA overlay all see one ordinary
   swap chain. Cost: a copy and a hop per frame, input forwarding, the window's code in the
   launcher.
2. **Decoy surface** (gamescope's idea on a desktop, tauri's code): the game keeps its window and
   swap chain; the launcher keeps a transparent window over it whose empty frames the overlay
   draws into, and takes input only while the overlay is open (`GameOverlayActivated_t`, which
   the broker already passes). Cost: one more always-composited window (DWM can no longer flip
   the game's swap chain directly: independent flip and its latency gain are lost while it
   covers the game), Shift+Tab detected by the game and passed to the launcher (or the game's
   `ActivateGameOverlay`, already in the broker's table), and no overlay for exclusive
   fullscreen, Remote Play or captures. Far less code, and the game's frame path is untouched.

The decoy is the cheaper first step and the full hand-off the complete one. Both need the same
thing proven first: that the overlay in the launcher draws once the launcher presents. That is
what the Linux probe below tests (its window is, in effect, a decoy: the launcher's own window
beside the game's).

## Why the overlay is off today

- The overlay is Valve's `GameOverlayRenderer64.dll` (Windows), `gameoverlayrenderer.so`
  (Linux) or `gameoverlayrenderer.dylib` (macOS) inside the process that presents. It hooks the
  graphics API's present and the window's input, and talks to the Steam client over named shared
  memory and events.
- Windows: the AppContainer puts the objects the game makes into the container's own namespace,
  where Steam doesn't look (SANDBOX.md, "What doesn't work in it").
- Linux and macOS: the launcher takes the overlay out of the game's `LD_PRELOAD` /
  `DYLD_INSERT_LIBRARIES`, as Steam's client runs in the launcher's broker.
- And we don't want it in the sandbox: it is a direct channel to Steam (a web browser among it)
  next to mod code, around the broker's table.

## Q1. Which process gets the overlay today

| System | Where Valve's overlay loads with the sandbox on | How we know |
|---|---|---|
| Windows | The launcher: Steam injects it into the process it starts (`OniMoono.exe`, the launcher), and Valve's `steam_api64.dll`, which the Steam broker loads in the launcher, loads it again at `SteamAPI_Init` if it is missing (Steamworks: "the overlay is loaded when you call SteamAPI_Init"; call it before the graphics device is made). The game (AppContainer) loads no library of Valve's (the sandbox's probe checks it). | By design and Valve's documentation; **not measured**: every Windows test run uses the offline Steam double, and runq stops a run whose game the user's Steam tracks. Needs the user (below). |
| Linux | The launcher: Steam's launch puts `gameoverlayrenderer.so` in `LD_PRELOAD` of the launch option's command, which is the launcher; the launcher takes it out of the game's environment. | **Measured** 2026-12-07 with the signed-in test Steam (native Steam, Xvfb), launch option `… OniMoono --sandbox standard -- %command%`: `gameoverlayrenderer.so` (both of Steam's, 64- and 32-bit, in `LD_PRELOAD`) mapped in the launcher and its crash watcher, not in the game or the game's watcher (`/proc/PID/maps`, `environ`). Steam's Vulkan layer was mapped nowhere: the launcher made no Vulkan instance | |
| macOS | The launcher (`DYLD_INSERT_LIBRARIES`): measured from Steam in SANDBOX-MACOS.md ("the overlay ... loads in the launcher, outside the sandbox, which has no window"). | measured 2026-12-0x on the rented Mac |

So on every system the overlay is already in the right process and idle because the launcher
has no window and presents nothing. Whether it hooks the launcher once the launcher presents:
**yes, measured on Linux.** With `ONI_TEST_SANDBOX_PRESENT=probe` the launcher opens a 1280x720
OpenGL window of its own (GLFW, `glXSwapBuffers`, a solid color) beside the sandboxed game's
window, started from Steam as above:

- Shift+Tab pressed in the launcher's window (XTEST on the test Xvfb only): the overlay opened
  over the launcher's window, full size (its friends list, the game overview, "Back to Game"). The
  window's key callback saw Left Shift down and up and no Tab: the overlay's input hook took it.
- Shift+Tab again: the overlay closed, the probe's color showed again.
- `ActivateGameOverlay("Friends")` called in the launcher through Valve's library (the broker's,
  already started), as the broker forwards the game's own call: the overlay opened.
- The game's own window, beside it, got no overlay (the game has no overlay library).
- The run ended at its frames; Steam Cloud stayed "Up to date"; the test launch option was put
  back to empty.

Windows: not measured (needs the user's Steam). Every piece the overlay needs is in the launcher
by design: Steam started it, the broker called `SteamAPI_Init` before any device was made, and
the prototype's launcher presents through a D3D11 flip-model swap chain, the most common case
the overlay hooks.

## The design

```
 Steam ──starts──▶ launcher (medium integrity / unconfined)          game (AppContainer / Landlock+seccomp / Seatbelt)
                   ├ Steam broker (Valve's steam_api, overlay DLL)    ├ renders (Vulkan / Metal) into an image it imported
                   ├ the visible window  ◀── overlay hooks input        │   from the launcher (D3D11 NT handle / dma-buf fd /
                   ├ swap chain + present ◀── overlay hooks present    │   IOSurface), signals "picture ready"
                   │      ▲ copy from the shared image                 │
                   │      └──────────── keyed mutex / semaphore / shared event ──┘
                   └ input: window events ──── typed records ──────────▶ the game's platform layer (as GLFW's own)
```

- The launcher owns the visible window and its swap chain. The game renders as today into its
  own back buffers, then blits the picture into one shared image instead of into a swap chain of
  its own.
- The launcher copies the shared image into its swap chain's back buffer and presents. That is
  exactly what our DXGI path does today within one process (`VkDxgiTarget`: Vulkan fills a D3D11
  texture with a keyed mutex, D3D11 copies it and presents), split across the two processes at
  the keyed mutex.
- The window's events go to the game as typed records (GLFW's own events: key, scancode, action,
  mods; character; button; cursor position; scroll; focus; size; close), not as raw window
  messages. The game's platform layer takes them as its own window's (`GlfwPlatform`).
- The game keeps a GLFW window, hidden, for what GLFW still does there (its event loop,
  monitors, the cursor modes); in a final version it would need none.

## Q2. The frame hand-off per system

### Windows

- **Image.** The launcher makes the D3D11 texture (`MISC_SHARED_NTHANDLE | SHARED_KEYEDMUTEX`)
  on its own D3D11 device, on the adapter the game's Vulkan device names by LUID, and duplicates
  its NT handle into the game (`DuplicateHandle` into the process it started; it holds that
  process's handle). Vulkan imports it as `VkDxgiTarget` imports its own
  (`VK_KHR_external_memory_win32`, `D3D11_TEXTURE`, dedicated allocation). No grant or object
  name is needed: a handle in the game's table, given by the launcher. The game needs no D3D11
  device at all any more.
- **Sync.** The keyed mutex works across processes as it does across devices: Vulkan's
  submission acquires key 0 and releases key 1 (`VK_KHR_win32_keyed_mutex`), the launcher's
  D3D11 acquires key 1, copies, releases key 0 and presents. A D3D12/Vulkan fence shared by NT
  handle (`VK_KHR_external_semaphore_win32`, `ID3D11Fence`) would be the alternative where a
  driver's keyed mutex is unreliable (#107); our existing checks for the keyed mutex apply as
  they are.
- **Who waits.** The prototype keeps today's pacing: the game's presenter thread sends "picture
  N, w x h, interval" over a pipe and waits for the answer; the launcher does the AcquireSync,
  copy, Present and the frame-latency wait, then answers with the refresh period and its wait,
  and the game feeds `FramePacing` with them as `DxgiSwapChain` does. The cost is one pipe round
  trip a picture (measured below). A production version would put the request and answer in
  shared memory with an event each way.
- **Resize.** The game renders at the launcher's window size (the size event resizes the
  hidden window, whose framebuffer size the game reads as today). A larger picture asks for a
  new texture (the old one is released once the game's queue is idle, as today); the launcher
  resizes its swap chain to each picture's size; DXGI stretches in between, as today.
- **Fullscreen.** Ours is a borderless or a monitor-sized window with the display mode changed
  (never DXGI's fullscreen state), which the launcher can do to its window as GLFW does now.
  The game's `Screen.SetResolution` would become a request to the launcher (not in the
  prototype). D3D11's exclusive mode (`D3d11Exclusive`) would move to the launcher with the swap
  chain.
- **Alt+Tab, focus, minimize.** Window events of the launcher's window, forwarded (focus and
  iconify are in the prototype); the game's "lost focus" behavior is unchanged.
- **Display changes.** The swap chain's output and refresh period are read in the launcher
  (`DxgiSwapChain.MeasureRefresh`) and passed back with each answer. HDR/Auto HDR entries apply
  to the launcher's executable (the same `OniMoono.exe`).
- **Device loss.** The launcher's D3D11 device can be removed independently of the game's
  Vulkan device; both sides already restart DXGI on failure (`DxgiRestarts`); a restart asks
  the launcher for a new texture.

### Linux

- **Image.** Vulkan external memory: the game exports (or imports) a `VkDeviceMemory` as an
  opaque fd (`VK_KHR_external_memory_fd`) or a dma-buf (`VK_EXT_external_memory_dma_buf`, with
  `VK_EXT_image_drm_format_modifier` for a layout both agree on). Opaque fds are valid only
  between devices with the same `deviceUUID`/`driverUUID`, which both processes check; dma-buf
  with explicit modifiers also works with an OpenGL or another API's consumer.
- **Sync.** An exported semaphore (`VK_KHR_external_semaphore_fd`, a sync fd or a timeline
  semaphore's opaque fd) each way: "picture ready" from the game, "copied" from the launcher.
- **Across the sandbox.** The descriptors go over the launcher's Unix socket with `SCM_RIGHTS`,
  as the Steam ring's memfd already does (`UnixDescriptors`). Landlock governs opening paths, not
  using a descriptor already received; seccomp allows `recvmsg`. The game already opens the DRM
  render node (`/dev/dri/renderD*`, a `dev` rule) for Vulkan. Nothing new to open in the plan.
- **The launcher's present.** A Vulkan device and a `VkSwapchainKHR` on its X11/Wayland window
  (GLFW), where Steam's overlay hooks through its Vulkan layer (`steamoverlayvulkanlayer.so`,
  `ENABLE_VK_LAYER_VALVE_steam_overlay_1`) and `gameoverlayrenderer.so`'s X11 hooks for input;
  or OpenGL (`GL_EXT_memory_object_fd`, `GL_EXT_semaphore_fd`) and `glXSwapBuffers`, which the
  overlay hooks through `LD_PRELOAD`.
- **The display.** The game no longer needs the X server at all (no window): the X11 hole the
  sandbox accepts today (SANDBOX-LINUX.md, "X11": keylogging, XTEST, screen reading) **closes**
  for the game, as the launcher holds the only connection. This is a security gain the overlay
  work brings for free, the largest of the whole design.

### macOS

- **Image.** An `IOSurface` made by the launcher, sent to the game as a Mach port
  (`IOSurfaceCreateMachPort`) over the launcher's socket's Mach-port side channel, or by its
  global ID (`kIOSurfaceIsGlobal` is deprecated and visible to every process: no). The game's
  Metal device makes a texture on it (`newTextureWithDescriptor:iosurface:plane:`).
- **Sync.** `MTLSharedEvent` with `MTLSharedEventHandle` (an XPC-encodable object) passed once;
  the game signals value 2N+1 after its blit, the launcher's command buffer waits on it, copies,
  and signals 2N+2.
- **The launcher's present.** A `CAMetalLayer` in the launcher's `NSWindow`; the overlay
  (`gameoverlayrenderer.dylib`) hooks Metal/OpenGL presentation and AppKit's events there.
- **The sandbox.** The Seatbelt profile allows `IOSurfaceRootUserClient` already (Metal). The
  game would no longer need the window server's Mach service: like Linux, a narrower profile.
- **Effort is larger** than Windows: no shared code with the D3D11 path, AppKit's main-thread
  rules in the launcher (which today has no NSApplication), and the full-screen Space logic
  (`MacFullScreen`) would move to the launcher.

### Latency and frame pacing

Measured with the Windows prototype on 2026-12-07. Setup:

- The RTX 3090, windowed 1600x900 on monitor 2 at 60 Hz, unfocused.
- The sandbox at Standard, 4,800 frames each.
- Both fixture saves tried (`early-base`, `vanilla-base`) failed to load on this machine's game
  in both modes (a `MeteorShowerEvent` exception, unrelated to the prototype). The scene measured
  is the game's crash screen, a light scene, so these are presentation costs, not a colony's
  frame rate.
- The machine was loaded by other jobs (12 of 14 cores reserved): one run each, not a quiet
  perf run.

| Mode | Frame time (sum of the phases' medians) | fps | The launcher's work a picture |
|---|---|---|---|
| Sandboxed, the game presents (today), vsync | 16.81 ms | 59.5 | — |
| Sandboxed, the launcher presents, vsync | 16.66 ms | 60.0 | AcquireSync 0.2-1.9 ms (waits for the game's GPU work), copy + Present + frame-latency wait 14.3-15.9 ms (the vsync wait, which today's path makes in the game) |
| Sandboxed, the game presents, no vsync | 4.35 ms | 230 | — |
| Sandboxed, the launcher presents, no vsync | 3.87 ms | 258 | AcquireSync 0.08-0.32 ms, copy + Present 0.10-0.24 ms |

- **Frame rate.** No cost was measured. The free-running run was faster with the launcher
  presenting, within the noise of a loaded machine. The game's presenter thread no longer
  drives a D3D11 device. It waits for the pipe's answer instead.
- **Picture latency.** The picture takes the same steps as today's path: the keyed mutex,
  D3D11's copy, Present, the frame-latency wait. Two hops on the launcher's pipe are added (the
  request and the answer, a few tens of microseconds each, not timed apart). Pacing is unchanged:
  the launcher sends back the refresh period, and the game feeds `FramePacing` with it as
  `DxgiSwapChain` does in process. End-to-end key-to-display latency (the latency probe of
  research/input-latency.md) was not run: its DXGI hook lives in the game's process, and here
  the swap chain is the launcher's.
- **Input latency.** 20 F12 presses, posted to the launcher's window with `PostMessage` (no
  focus, no pointer), reached the game's poll 0.1-16.7 ms after the launcher's GLFW reported them
  (median 8.6 ms at 60 fps). That is the wait for the game's next poll, which a key in the game's
  own window waits too. The hop itself is under the smallest reading, 0.13 ms.
- **Frame pacing.** The game's presenter thread waits for the launcher's answer, so the
  launcher's vsync wait paces the game as today's in-process wait does. A production version
  would replace the pipe's round trip with shared memory and an event each way. That saves the
  hops but changes nothing in the pacing.
- **Resize** works as today (the launcher's window's size goes to the hidden window, and the
  game's next picture takes it). Maximize, fullscreen, monitor moves and Alt+Tab were not tried
  in the prototype.

## Q3. Input

- **What arrives where.** Every window message lands on the launcher's window: keyboard,
  mouse, raw input, IME, focus, size, close, drag and drop, display and DPI changes.
- **What goes to the game.** GLFW's events as typed fixed-size records (40 bytes: kind, four
  integers, two doubles), one way, launcher to game. The game never sends the launcher a window
  message, a handle or a pointer for input; the launcher never reads a structure from the game
  for it. The prototype covers keys, characters, buttons, cursor, scroll, focus, size, iconify
  and close.
- **What the prototype doesn't carry yet**, each needing a message the other way (game to
  launcher), each a small, bounded request:
  - the cursor's shape: the game's custom cursors (`Win32Cursor`, GLFW's `CreateCursor`) as a
    bounded RGBA image (at most 256x256) the launcher makes a cursor from; visibility; the lock
    and confine modes (`ClipCursor` and raw mouse motion in the launcher);
  - IME: the composition's position (the caret rectangle) and on/off, so the launcher's input
    context follows the game's text field (`Win32Ime` and `MacContentView` move to the
    launcher), and the composed text comes back as characters;
  - the window's title, `Screen.SetResolution` (size, mode, monitor), maximize/restore;
  - the clipboard is already the game's own on Windows (left open, SANDBOX.md); unchanged.
- **Raw input.** The game reads none (GLFW's raw motion only in the disabled cursor mode).
- **The broker's attack surface.** The new messages from the game are: a texture request (a
  LUID and two sizes), a picture (two sizes, an interval), and the window requests above. Each
  is a handful of integers bounded in the launcher (sizes 1..16384, interval 0..4, the cursor
  image's size, the title's length). The launcher creates GPU objects of its own choosing from
  them; it never maps or parses game memory except the GPU texture, which it only copies (the
  copy is the GPU's; a texture's content cannot steer the launcher). What a malicious mod gains:
  - it can draw anything in the launcher's window (it can draw anything in its own window
    today);
  - it can resize or re-title the window, set a cursor image (bounded);
  - it can make the launcher's D3D11 device do one copy a request (a busy loop of requests is a
    GPU denial of service the game could cause anyway).
  - The overlay itself stays out of the game: Steam's browser and IPC run in the launcher, never
    in a process mod code runs in. The game reaches the overlay only through `ActivateGameOverlay*`
    in the broker's table (below).
- **What the game loses**, by design: it can no longer read the real pointer's position over
  other windows (`GetCursorPos` outside the window gives the hidden window's frame of
  reference), and on Linux it loses the X server.

## Q4. The overlay's own needs, Remote Play, other overlays

- **Shift+Tab** is seen by the overlay in the launcher's thread (its input hooks run before our
  window procedure or GLFW's X11 event read), which swallows the keys while the overlay is open,
  so nothing reaches the game. Measured on Linux: the launcher's window never saw the
  Tab of Shift+Tab, and the overlay opened and closed over it. In the decoy variant the keys go
  to the game's window instead, so the game must ask for the overlay itself: through
  `ActivateGameOverlay` in the broker, measured to open it from the launcher. That needs Steam's
  configured hotkey, which only `ISteamUtils` knows (not in the table), or a fixed Shift+Tab.
- **The game's calls.** `ActivateGameOverlay`, `ActivateGameOverlayToWebPage`,
  `ActivateGameOverlayToStore` and `ActivateGameOverlayInviteDialog` are already `check`/`forward`
  in the broker's table (only Steam's documented dialogs, web pages only on `openHosts`); they
  run in the launcher, where the overlay now is, so they would start working with no change to
  the table. `GameOverlayActivated_t` already passes in the callback list, so the game pauses as
  it does today when the overlay opens. `ActivateGameOverlayToUser` and the connect-string
  invite stay refused.
- **Remote Play.** Steam's Remote Play captures through the same overlay library's present
  hook and injects the remote player's input into the hooked process's window. With the
  launcher presenting and forwarding input, both would happen in the launcher: likely to come
  back with the overlay, **not measured**. `SteamGameStream_PID_mem` would be the launcher's
  PID's. Remote Play Together's invites stay refused in the table (a connect string).
- **NVIDIA's overlay, RTSS, OBS game capture, Discord.** They inject into the process that
  presents through DXGI; for an AppContainer process their injection or their IPC fails as
  Steam's does. With the launcher presenting, they hook a medium-integrity D3D11 swap chain, the
  case they are built for. The RTSS findings in ARCHITECTURE (no OpenGL context on the
  presenting thread) hold: the launcher has none.

## Q5. Effort, risks, what breaks

Rough sizes for a mergeable version (agent-days of work plus review and QA; the prototype is
about 800 lines of code across both sides):

| Piece | Windows | Linux | macOS |
|---|---|---|---|
| Decoy surface only (overlay drawn in a launcher window over the game's) | 2-3 days: a DirectComposition swap chain with premultiplied alpha in a layered, click-through, topmost window that follows the game's window; input taken only while `GameOverlayActivated_t` says open; the game passes Shift+Tab (or calls `ActivateGameOverlay`) | 2-3 days: an ARGB X11 window over the game's (needs a compositing window manager; none under gamescope, where the overlay is gamescope's anyway); Vulkan or glX presents | 3-4 days: a borderless transparent `NSWindow` child of nothing, ordered above the game's window (the launcher has no NSApplication today) |
| Full hand-off: frames | 2 days from the prototype: shared memory instead of a pipe round trip, the texture's lifetime across restarts, device loss on either side, the iGPU/dGPU adapter rule | 4-6 days: a Vulkan device and swap chain in the launcher, external memory and semaphores across the socket, the UUID checks, X11 and Wayland surfaces | 6-8 days: IOSurface, MTLSharedEvent, a `CAMetalLayer` in the launcher, the main-thread rules |
| Full hand-off: window and input | 4-6 days: cursor images and modes, IME (Win32Ime to the launcher), SetResolution, fullscreen modes and D3d11Exclusive, the window's title and icon, DPI changes | 3-4 days (GLFW on both sides; IME through XIM in the launcher) | 5-7 days: MacContentView's text input, MacFullScreen's Spaces |
| Tests | the sandbox checks' menu case through the launcher's window, input through PostMessage to the launcher (no focus, no pointer), the fps comparison | sandbox-check-linux.sh's cases on Xvfb | the rented Mac |
| Total, full hand-off | about 2 weeks | about 2 weeks | about 3 weeks |

**Risks.**

- **The overlay's behavior is Valve's, undocumented and changing.** Everything here rests on
  "the overlay hooks whichever Steam-started process presents". The Linux probe measures it
  once (above); Windows is not measured. A Steam update could tie the overlay to the process
  that called `SteamAPI_Init` and created the device, which the launcher is in both designs.
- **Latency.** The hand-off adds the copy (already done today, in the game) and the round
  trip, measured below in the prototype; a desynchronized launcher (its present late for the
  game's picture) would cost a refresh. The decoy adds nothing to the game's path but takes away
  independent flip while its window covers the game.
- **Two processes must stay alive together.** Today a hung game leaves its window "not
  responding" and the hang watcher reports it; with the hand-off the launcher's window keeps
  answering Windows while the game's pictures stop, so the hang watcher's notion of "the window
  stopped answering" has to come from the game's main thread (the frames it sends), not the
  window.
- **Driver interop bugs move**: the keyed mutex (#107) and NT-handle import, now across
  processes; the same checks apply (`VkDxgiSupport`).

**What breaks or changes.**

- **Mods that touch the window** (Win32 calls on the game's HWND, `SetWindowText`,
  `ShowWindow`, a borderless-window mod, `GetForegroundWindow` checks): they act on the hidden
  window. Most use Unity's `Screen` API, which would be forwarded.
- **Screenshots.** Steam's F12 screenshot is the overlay's, in the launcher: works. The game's
  own (`--capture`, ONI's in-game screenshot to a file) reads its own back buffer: unchanged.
  Windows' Game Bar and OBS window capture see the launcher's window: works.
- **The crash reporter's window** is the watcher's, outside the sandbox already: unchanged,
  but it should name the launcher's window as its owner so it comes up above it.
- **The hang watcher** (above): has to tell a game that stopped sending pictures from a window
  that stopped answering.
- **Exclusive fullscreen and display-mode changes** move to the launcher with the swap chain.
- **Restarts** (App.Restart, the DLC screen): the launcher's window can stay up across the
  game's restart (no flash), but the game must find it again (the window request is idempotent).

## What the user needs to try

Steam's overlay on Windows can't be tried here without the user's own Steam: runq stops any
run whose game the user's Steam tracks, and every test run uses the offline Steam double. A
prototype player is in `%USERPROFILE%\Downloads\sandbox-overlay\host` (built from the branch
`sandbox-overlay`). It needs the .NET runtime installed, as for any test build. To try it (about
5 minutes; nothing outside the run changes, and clearing the launch option undoes it):

1. In Steam, set Oxygen Not Included's launch options to
   `"C:\Users\NAME\Downloads\sandbox-overlay\host\OniMoono.exe" --sandbox standard --sandbox-present-launcher -- %command%`
   with the folder's full path (Steam doesn't expand `%USERPROFILE%`).
2. Play. Moono's sandbox starts at Standard as usual (a first start at that level asks whether
   to keep it; either answer is fine). The window you see is the launcher's; the game's own is
   hidden.
3. At the main menu:
   - Press Shift+Tab. The overlay should open over the game, and Shift+Tab again close it.
   - Press F12. Steam's screenshot should be taken (the overlay's corner notice).
   - Move the mouse, click a menu button and type in a text field (a colony's name): the game
     should answer.
4. Quit, clear the launch option (or put back your usual one), and send
   `%USERPROFILE%\AppData\LocalLow\Klei\Oxygen Not Included\Player.log`. The lines with
   `PROTOTYPE` say what the launcher did.

Known gaps in the prototype: the pointer is always the arrow (the game's custom cursors are not
forwarded), IMEs don't work, `Screen.SetResolution` (the options screen's resolution and
fullscreen) doesn't reach the launcher's window, and the window can't go exclusive fullscreen.
