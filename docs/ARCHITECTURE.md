# Architecture

This document fixes the shape of the system: what we replace, what we keep, how the pieces
fit, and the rules each piece follows. `docs/PLAN.md` sequences the work. The evidence behind
every decision is in `docs/research/` (`assets.md`, `unity-usage.md`,
`runtime.md`); section references like *usage §1.3* point there.

## 1. Goal and boundary

Run Oxygen Not Included's **original, unmodified** managed code and data on stock .NET 10
CoreCLR, with Unity's engine replaced by our own implementation.

**What "the Unity layer" is.** Unity ships a game as three things:

1. the native player (`UnityPlayer.so`: object system, serialization, renderer, input, …);
2. the engine's managed API: `UnityEngine.*Module.dll` (thin C# over the native player);
3. the Mono runtime and its class libraries (`MonoBleedingEdge`, `Managed/mscorlib.dll`, …).

We replace **all three**: (1) and (2) with our engine, (3) with .NET 10. Unity's packages the
game ships in `Managed/` (`UnityEngine.UI.dll`, `Unity.TextMeshPro.dll`, `Unity.Timeline.dll`)
are replaced too, by this project's clean-room versions of the same names (`src/UnityEngine.UI`,
`src/Unity.TextMeshPro`, `src/Unity.Timeline`; docs/cleanroom). The host never loads Unity's.

**What we keep, unmodified, as game code:**

| Assembly | Why it stays |
|---|---|
| `Assembly-CSharp`, `Assembly-CSharp-firstpass` | The game. |
| `FMODUnity*.dll`, `com.rlabrecque.steamworks.net.dll`, `ImGui.NET.dll`, `Newtonsoft.Json`, `VYaml`, `LibNoiseDotNet`, `Ionic.Zip`, `ArabicSupport`, … | Third-party game dependencies. |
| Native plugins (`libSimDLL.so`, `libfmodstudio.so`, `libresonanceaudio.so`, `libsteam_api.so`, `cimgui.so`) | The game's own natives, P/Invoked by game code. |
| All data files (`globalgamemanagers*`, `level*`, `*.assets`, `.resS`, `resources.resource`, `StreamingAssets/**`, `Resources/unity default resources`, `Resources/unity_builtin_extra`) | Loaded read-only by our asset layer. |

Nothing from `UnityPlayer.so`, `UnityEngine.*Module.dll`, Unity's packages or Mono is loaded.

The reference install is the Linux build at `~/projects/oni-linux` (Unity 6000.3.5f2,
`m_GraphicsAPIs = [OpenGLCore]`). The target platform is **linux-x64**. The Windows player
runs the Windows build's own natives and data, whose shaders carry OpenGL programs beside the
Direct3D ones (§6).

## 2. Process and assembly structure

```
OniMoono.Host (exe OniMoono)             entry point; ALC setup; main loop; CLI flags
 ├─ UnityEngine.*Module.dll  (generated)  type-forwarding facades, one per Unity module name
 │     └──forwards to──┐
 ├─ OniMoono.UnityEngine.dll             THE engine API: every public UnityEngine.* / UnityEngine.*.*
 │     │                                  type the game, uGUI, TMP, Timeline and FMODUnity reference
 │     ├─ OniMoono.Assets.dll            Unity file formats: SerializedFile, UnityFS, type trees,
 │     │                                  LZ4/LZMA, object readers, managed-layout builder. No engine types.
 │     ├─ OniMoono.Graphics.dll          GL 4.5 core device: buffers, textures, programs, state,
 │     │                                  framebuffers; Unity shader-blob runtime. No engine types.
 │     ├─ OniMoono.Desktop.dll           GLFW window, GL context, input events, clipboard, cursors,
 │     │                                  display modes, timing.
 │     └─ native libraries                GLFW, FreeType, SDL, shaderc, VMA, stb: built from source
 │                                        (OniMoono.NativeLibs)
 └─ game assemblies from Managed/ (unmodified on disk)
```

**Why facades.** Game IL binds to `[UnityEngine.CoreModule]UnityEngine.GameObject`,
`[UnityEngine.UIModule]UnityEngine.Canvas`, and so on. CoreCLR follows `TypeForwardedTo`, so a
facade named `UnityEngine.CoreModule` that forwards to `OniMoono.UnityEngine` binds every
reference exactly as compiled. The implementation lives in one assembly with ordinary
`internal` access between subsystems. (Unity itself relies on `InternalsVisibleTo` between its
modules; we avoid needing that.)

`tools/FacadeGen` **generates** the facade sources from the original module assemblies (to
learn which type lives in which module), intersected with the types we implement. It also
generates a facade `UnityEngine.dll` (forwarding everything) for completeness.

**Assembly identity.** Unity assemblies are referenced as version `0.0.0.0`, no public key.
Our facades carry the same names and version `0.0.0.0`.

**Load context.** The game runs in the **default** AssemblyLoadContext, so its `Type.GetType`,
`Assembly.Load` and `AppDomain` queries behave as under Unity. `src/OniMoono.Host/AssemblyPolicy.cs`
resolves names the framework does not provide:

1. Names in the .NET shared framework always win, so Mono's BCL copies in `Managed/` are never
   loaded. Mono class libraries the framework lacks (`I18N*`, `Mono.Security`, …) are refused.
2. `UnityEngine` and `UnityEngine.*Module` resolve only to our facades in `engine/`; Unity's
   originals are never loaded (a module without a facade is one nothing references).
3. Unity's own support packages (Burst, Collections, Mathematics, MemoryProfiler, Profiling.Core,
   Multiplayer.Center.Common) are not loaded: they implement engine features we replace and no
   game assembly references them.
4. Unity's UI packages (uGUI, TMP, Timeline) are this project's (PLAN M9), from `packages/`
   next to the host, never the shipped ones from `Managed/`; the host stops with an error when
   one is missing.
5. Everything else loads from `Managed/` (game and third-party libraries). Our Steamworks.NET
   port and the engine bridge ship with the host and therefore take precedence.

The scripting assemblies of `ScriptingAssemblies.json` are preloaded before any game code runs,
as the player does.

**Native libraries.** A per-assembly `SetDllImportResolver` (`GamePlugins`) maps the game's
`DllImport` names (`SimDLL`, `fmodstudio`, `resonanceaudio`, `steam_api`, `cimgui`, …) to
`OxygenNotIncluded_Data/Plugins/lib*.so` (Windows: `Plugins/x86_64/*.dll`). It is set on every
assembly but the framework's, so the game's file binds before the runtime's own
probing, as in Unity's player.

- **Why not `ResolvingUnmanagedDll` alone.** The runtime's probing looks in the importing
  assembly's folder, then the system's search (System32, the working directory, PATH,
  LD_LIBRARY_PATH). When only `ResolvingUnmanagedDll` mapped the names, that probing found any
  other copy of the name first. In #74, an older `steam_api64.dll` elsewhere on the Windows
  search bound in place of the game's, and Steam never initialized.
- **`ResolvingUnmanagedDll` remains** for what the resolver leaves (a plugin missing or not
  loading: D59's messages).
- **Vulkan.** `VulkanLoader` loads the system's loader itself: `libvulkan.so.1` first on Linux
  (then the -dev package's `libvulkan.so`), System32's `vulkan-1.dll` on Windows.
  `VkContext.LoaderPresent` looks for it first, so a machine without one falls back to OpenGL
  with the loader named in the log.

**The Windows executable.** On Windows `OniMoono.exe` is our own, not the .NET SDK's apphost,
which can't export data. It is two files:

- **`OniMoono.exe`, the stub** (`src/OniMoono.NativeHost/stub.c`, about 100 lines): the GPU
  exports, the icon, the manifest and fixed version information, and a `wmain` that loads
  `OniMoonoHost.dll` by its full path in its own folder (`LoadLibraryExW` with
  `LOAD_LIBRARY_SEARCH_SYSTEM32` for its imports; never the DLL search path) and calls its
  `moono_host_main` with its module and arguments. At a Workshop item's top, where no DLL may be
  (the original game would load it as a mod's), it loads `windows-x64\player\OniMoonoHost.dll`.
  In a versioned install's ROOT without the DLL (an entry point from before the stub, 2026.12.05.01
  and older, copies in only the new version's `OniMoono.exe`), it loads the one in
  `player\VERSION\`, the version `state\current` names; that version's start then puts the DLL
  in ROOT.
  When the DLL is missing or doesn't load, a message box says so (on standard error instead when
  that is redirected or `ONI_HOST_NO_DIALOG=1`), and the exit code is 1. It is the same file in
  every release: Windows and antivirus software judge an executable by its hash (SmartScreen's and
  the antivirus' reputation, and the settings Windows keeps per executable: graphics preference,
  firewall rules, antivirus exceptions), and a new hash starts all of them afresh.
  `src/OniMoono.NativeHost/stub.lock` records its sources' hash, and per MSVC version the exe's;
  check.sh fails when the sources differ from the record (`scripts/stub-lock.py --update` makes a
  new stub on purpose), and `scripts/build-native-host.sh` fails when a recorded compiler builds
  other bytes. A release ships the previous release's exe while the sources stay the same
  (`scripts/stub-reuse.py`), so a new MSVC on the build machine changes nothing for players.
  `moono_host_main`'s signature is the stub's contract with every later DLL: a change
  takes a new export name and a new stub.
- **`OniMoonoHost.dll`, the native host** (`host.c`, `crash.c`, `crash_dialog.cpp`,
  `sandbox_blocks.c` and the rest), which may change in every release: starting .NET, the crash
  watcher and window with their fonts and picture, the Windows Error Reporting hookup, the
  sandbox's hooks, and the exports the player calls (`moono_crash_*`, `moono_sandbox_blocks_install`,
  `moono_crash_test` in test builds). The player finds them in it (`NativeHost.Exports`: the loaded
  `OniMoonoHost.dll`, else the executable, for a versioned install's entry point from before the
  split). Its own resources come from its module (`__ImageBase`), the icon from the exe's.

- **GPU exports.** The drivers of hybrid-graphics laptops (NVIDIA Optimus, AMD PowerXpress) read
  two DWORD exports of the process's main executable, `NvOptimusEnablement` and
  `AmdPowerXpressRequestHighPerformance`, and pick the discrete GPU when they are nonzero. The
  original `OxygenNotIncluded.exe` exports both with the value 1, so the stub does too; the
  drivers read them from the main executable only, so they can't move to the DLL.
- **Starting .NET.** Otherwise the host does what the apphost did, the documented way (dotnet/runtime's
  `docs/design/features/native-hosting.md`):
  1. It takes `hostfxr.dll` from its own folder when it's there (the self-contained player of
     setups and releases, as the apphost looks first). Else it takes the installed .NET's
     through nethost's `get_hostfxr_path` (the framework-dependent `scripts/build-windows.sh`
     player).
  2. It calls `hostfxr_initialize_for_dotnet_command_line` with `OniMoono.dll` and the
     process's arguments as the C runtime split them, then `hostfxr_run_app` and
     `hostfxr_close`, and returns the app's exit code.
- **Failures.** A failure to start goes to stderr when that is redirected, else to a message box
  and a line in the game's `Player.log`.
- **Resources.** The stub keeps the apphost's resources: the icon as resource 32512
  (`GlfwPlatform.SetClassIcon` loads it), the SDK's manifest (`asInvoker` only; GLFW sets the DPI
  awareness), the version information and the GUI subsystem. The crash window's manifest, fonts
  and picture are the DLL's (`host.rc`).
- **Build.** `build.cmd` builds both with MSVC and the static C runtime (the stub through
  `build-stub.cmd`; `/Brepro` and no debug information, so the same sources and compiler give the
  same bytes), driven from WSL by `scripts/build-native-host.sh` (`build-windows.sh` and
  `release.sh` call it). `build.ps1` builds them when the Visual Studio C++ build tools are
  installed. Otherwise it keeps the SDK's apphost, with a warning: that player starts the same but
  gives no GPU hint.
- **Check.** `scripts/check-windows-host.py EXE [--like OTHER]` checks the built stub and the DLL
  beside it from their PE files alone: the stub's two exports present, writable and 1 and its only
  exports, its icon, manifest, version, subsystem and imports (kernel32 and user32); the DLL's
  entry point, crash and sandbox exports, the crash window's resources and its imports.
- **Crash watcher.** It also starts a second copy of the exe as the crash watcher before the
  runtime starts (`crash.c`; §7, "Native crashes"): the stub, run with `--crash-watch`, hands it
  to the DLL like any start.
- **The sandbox.** With Moono's sandbox on (Windows, [SANDBOX.md](SANDBOX.md)), this process is the
  sandbox's launcher: from Program.Main, after the launch step and the settings, it sets up an
  LPAC AppContainer, starts `OniMoono.exe` again in it, and starts the crash watcher for that
  process itself (`moono_crash_child_prepare`, `moono_crash_child_watch`), as the game in the
  sandbox can start none.

**The Linux executable.** On Linux `OniMoono` is our own too (`src/OniMoono.NativeHost/host_linux.c`,
C only), so a crash in native code can be recorded and shown (§7, "Native crashes").

- **Starting .NET.** As on Windows: `libhostfxr.so` from its own folder (the self-contained
  player), else the installed .NET's, looked for where the apphost looks (`DOTNET_ROOT`,
  `/etc/dotnet/install_location`, `/usr/share/dotnet`, `/usr/lib/dotnet`); then
  `hostfxr_initialize_for_dotnet_command_line`, `hostfxr_run_app`, `hostfxr_close`. hostfxr
  reads the runtimeconfig, so its options (Server GC, the tiering delay) apply as before.
- **GC option.** It sets `System.GC.Server` from `--gc` or the settings file, as `OniMoono.exe`
  does, so the player no longer starts itself again to apply it (`GcMode` still does under the
  SDK's apphost).
- **Exports.** The crash records' functions, in its dynamic symbol table (`exports_linux.list`),
  which the player finds through `NativeLibrary.GetMainProgramHandle`.
- **Failures.** A failure to start goes to stderr and as a line to the game's `Player.log`
  (test runs, `ONI_HOST_NO_DIALOG=1`: to `ONI_HOST_MESSAGES`' file instead).
- **Versioned install.** With no `OniMoono.dll` beside it and a `player/` folder, it is the
  install's entry point ([INSTALL-MODES.md](INSTALL-MODES.md), "The entry point").
- **Build.** `build-linux.sh` builds it with gcc or clang, no C++ runtime. Releases and
  `check.sh` build it in the Steam Runtime's sniper SDK container (Docker, the image pinned by
  its digest; glibc 2.31) through `scripts/build-native-host-linux.sh`, which also checks
  `sdl_min.h` (the crash window's SDL declarations) against SDL's own headers. The host's build
  copies `out/native/linux/OniMoono` over the apphost when it is there. `build.sh` builds it
  with the machine's `cc`; without one the apphost stays, with a line saying so: that player
  plays the same but records no native crash.
- **Check.** `scripts/check-linux-host.py` checks the ELF file: x86-64 PIE for
  `/lib64/ld-linux-x86-64.so.2`, newest glibc symbol version at most 2.31 (2.27 now), only libc's
  own libraries needed, no RPATH or RUNPATH, no C++ runtime or libgcc_s, immediate binding, a
  non-executable stack, and exactly the exports the player looks up.
- **Size.** About 510 KB, 330 KB of it the crash window's fonts, icon and picture. SDL 3 and
  SDL3_ttf (`scripts/build-native-libs-unix.sh`) go beside
  it, loaded only by the crash window.

**The macOS executable.** On macOS `OniMoono` is our own as well: `host_linux.c` with macOS
branches and `crash_mac.c` (§7, "On macOS"), built with clang.

- **Starting .NET.** As on Linux, with `libhostfxr.dylib` (an installed .NET: `DOTNET_ROOT_ARM64`,
  `DOTNET_ROOT`, `/etc/dotnet/install_location_arm64`, `/usr/local/share/dotnet`).
- **Per-user folders.** The GC option's settings file and the failure line's `Player.log` are
  where `Program.ConfigureMac` puts them: `Library/Application Support/unity.Klei.Oxygen Not
  Included` (else `Klei/Oxygen Not Included`) and `Library/Logs/Klei/Oxygen Not Included` under
  the run home or HOME. No `ONI_AFFINITY` (macOS has no affinity masks).
- **Exports.** The crash records' functions and `moono_crash_hang_slot`, the only exported
  symbols (`exports_mac.list`).
- **Build.** `build-mac.sh` (arm64, for macOS 15 and later; the linker's ad-hoc signature),
  through `scripts/build-native-host-mac.sh` on a Mac, which checks the Mach-O file (arm64, the
  exports, only system libraries) and puts our `libSDL3.0.dylib` and
  `libSDL3_ttf.0.dylib` beside it. An osx-arm64 build or publish copies
  `out/native/mac/OniMoono` over the apphost when it is there; the native libraries come from
  `NativeLibs.props`, on a Mac alone (published from Linux, it has none).
  The fonts, icon and picture are in it through `fonts_mac.c` (`.incbin`, as `fonts_linux.S`).
  CI: `.github/workflows/macos-native.yml`.

**The macOS app bundle.** Game Mode turns on only for a process whose bundle Launch Services
records as an application of the games category; an executable outside a bundle is recorded as
BackgroundOnly with no category, whatever its embedded `__info_plist` says (research/macos-metal.md
§19.9). So `scripts/build-native-host-mac.sh` also writes `OniMoono.app` beside `OniMoono`:

```
player/OniMoono                                 what every way of starting Moono names
player/OniMoono.app/Contents/Info.plist         Info-mac.plist with CFBundlePackageType APPL
player/OniMoono.app/Contents/MacOS/OniMoono     the same executable, signed in the bundle
player/OniMoono.app/Contents/MacOS/Restarter    the same executable again, signed on its own
player/OniMoono.app/Contents/_CodeSignature/CodeResources   the bundle's ad-hoc seal
```

- **The hand-over.** `player/OniMoono`, outside a bundle with `OniMoono.dll` beside it, replaces
  itself with the bundle's executable (`enter_bundle`, `execv`: the same process id, arguments
  and environment, so Steam, the versioned install's entry point and the Restarter see no
  difference). That executable maps its folder, `NAME.app/Contents/MacOS` without an
  `OniMoono.dll` in it, to the folder holding the bundle (`moono_player_folder`), and from there
  is the player as before: `libhostfxr.dylib`, `OniMoono.dll` and `AppContext.BaseDirectory` in
  the player's folder, the crash window's SDL beside them. The crash watcher starts the game
  (`posix_spawn`) and the crash window (`execv`) from its own path, the bundle's. The entry
  point (`ROOT/OniMoono`, no `OniMoono.dll` beside it) never hands over; the version's
  `OniMoono` it starts does. Without a bundle (a player from before it, an apphost), or with
  `ONI_MOONO_MAC_BUNDLE=off`, the process stays as it is.
- **Paths from the executable.** `Environment.ProcessPath` and `Process.MainModule` name the
  bundle's executable. The game's `App.Restart` starts the Restarter from that folder, so
  `Contents/MacOS/Restarter` is there: the executable again, which named Restarter runs the
  player's Restarter script with its arguments in its place (`bundle_restarter`). A restart then
  starts the bundle's executable (or the entry point, `RestartEntry`), which needs no hand-over
  (`scripts/check-restart.sh mac`). GLFW's init would change the working folder to the
  bundle's `Contents/Resources`; `GLFW_COCOA_CHDIR_RESOURCES` is off, and the bundle has no
  `Resources`.
- **AppKit's launch.** A bundled application's launch (in glfwInit) offers, after a run that did
  not quit, to reopen its windows in a modal alert, which held the game before its first frame
  until it was killed; and it would take an unknown command-line path for a document to open.
  `GlfwPlatform.MacBundleLaunch` registers `ApplePersistenceIgnoreState` YES and
  `NSTreatUnknownArgumentsAsOpen` NO first (the registration domain, so a user's own setting
  wins).
- **Why a copy, not a link or the whole player in the bundle.** A symbolic link (measured: Game
  Mode follows the link's target) would have to survive the release archive, SteamPipe and the
  installs' copies (`PlayerFiles.Copy` copies plain files); a copy needs nothing of them, and
  costs two more copies of the executable (565 KB each). The whole player inside `Contents/MacOS` would move
  every path relative to it (the installs' manifests, the entry point's `player/VERSION/OniMoono`,
  launch options already pasted), and a bundle is what macOS's first-launch scan reads whole,
  where this one is four small files.
- **Signing.** The bundle is sealed ad hoc (`codesign -s -`, after the Restarter is signed on its
  own), so `codesign --verify --strict --deep` holds for it as for every other Mach-O file of the
  player. Unsealed, the copy of the executable failed it ("invalid Info.plist": its signature
  binds the embedded plist, not the bundle's), though it ran. A seal takes only signed code in
  `Contents/MacOS`, and a script's signature lives in extended attributes that no archive keeps:
  hence the Restarter as a Mach-O file. Seal and signatures are plain file contents, kept by
  every copy. Gatekeeper refuses ad-hoc code from a quarantined download either way; the setup
  script, the item's `OniMoono.sh` and the loader clear a quarantine as before.

**The GPU option** (`GpuChoice`; Moono Tweaks' "Graphics card", settings.json `"gpu"`, `--gpu
default|discrete|integrated`) is applied in `Program.Main` before the window opens, so before
anything loads the OpenGL driver.

On Windows it changes nothing:

- The two exports stay at the 1 they're compiled with, as the original has them. That is the
  documented form: NVIDIA's Optimus guide and AMD's GPUOpen say the driver looks them up in the
  executable. So `default` and `discrete` are the same, and Windows' Graphics settings page
  overrides them.
- `integrated` can't be asked for on Windows' OpenGL. No driver documents seeing a value written
  at run time, and 0 would only withdraw the request, not ask for the integrated GPU. The log
  says to choose it in Windows' Graphics settings.

On Linux:

- `default` sets nothing. Unity's Linux player sets no GPU hints, and `-force-device-index`
  covers Direct3D, Metal and Vulkan only, not ONI's OpenGL build.
- `discrete` asks for PRIME render offload: `__NV_PRIME_RENDER_OFFLOAD=1` and
  `__GLX_VENDOR_LIBRARY_NAME=nvidia` when NVIDIA's proprietary driver is there
  (`/proc/driver/nvidia/version` and a loadable `libGLX_nvidia.so.0`), else Mesa's
  `DRI_PRIME=1`. On a desktop whose display is on the discrete card, `DRI_PRIME=1` may pick the
  integrated GPU.
- `integrated` sets `DRI_PRIME=0`. Mesa's default GPU is "the one used by Wayland/Xorg or the
  one connected to a display", and `DRI_PRIME=N` selects the Nth other one (Mesa's envvars
  documentation, which documents only N > 0). `DRI_PRIME=0` asks for no other GPU, so it gets
  that default, which is the integrated one only when the display runs on it.
- The variables go into the native environment with libc's `setenv`, and into .NET's for
  processes the player starts. (.NET's `Environment.SetEnvironmentVariable` changes only .NET's
  copy on Unix, which libGL never reads.)
- A variable the user set is left alone. Those Moono set are listed in `ONI_MOONO_GPU_ENV`, so
  the run `App.Restart` starts replaces them with its own choice.

The log has a `gpu:` line with what was set, then the `OpenGL:` line naming the renderer.

The Vulkan device (§3.5) picks its GPU itself among those Vulkan lists (`VkContext.Choose`),
never one that lacks a requirement, and a software one only with `--renderer vulkan`.

- `integrated` takes an integrated GPU and `discrete` a discrete one: the first listed of that
  type, else the other kind, then a virtual GPU.
- `default` matches the original on each system. On Windows it takes a discrete GPU, as the
  exports ask the drivers. On Linux, where the original sets nothing and OpenGL draws on the
  driver's default GPU, it takes the first GPU the driver lists.
- Under auto, `default` and `discrete` never move off a discrete GPU to a lesser one. When
  discrete GPUs are listed and none meets the requirements (an old card or driver: Vulkan 1.2, no
  dynamic rendering), Vulkan doesn't start and the next renderer does: Direct3D 11 on Windows
  (its own adapter rule), OpenGL on Linux, which the exports and PRIME variables steer to the
  discrete GPU as they steer the original's renderer. Taking the integrated GPU instead cost
  such a laptop most of its frame rate, and nothing showed it. The log says so (`renderer:
  OpenGL (Vulkan unavailable: GeForce GTX 680 (discrete, the GPU gpu option default asks for):
  Vulkan 1.2.x, 1.3 needed; the next renderer draws on it instead (--renderer vulkan uses
  Intel(R) HD Graphics 4000))`). On Linux under `default` this applies only when
  the discrete GPU is the first listed, since otherwise OpenGL draws on the first one too.
  Another discrete GPU that meets the requirements is still taken, and `--renderer vulkan` and
  `integrated` keep the integrated GPU.
- On Windows the log also names any hardware GPU that DXGI lists and Vulkan doesn't, matched by
  LUID or by vendor and device id. DXGI can list one GPU twice: the RTX 3090 desktop has a
  second entry whose LUID Vulkan never reports. (`vulkan: Windows lists the GPU …, which Vulkan does not; its Vulkan driver may be
  missing or broken`). Without a Vulkan driver, that GPU is invisible to the choice above. It is
  a log line only: DXGI also lists remote, indirect and virtual displays, and DXGI doesn't say
  which adapters are discrete, so it changes nothing. Microsoft's adapters (Basic Render Driver,
  WARP) are left out, and nothing is said when a Vulkan device gives no LUID.
- The log names the devices Vulkan lists and the one taken (`vulkan: using NVIDIA GeForce RTX
  3090 (discrete, gpu option default)`, `…; gpu option integrated prefers an integrated GPU, and
  none is usable`, or on Linux `…: the first GPU the driver lists`).
- The exports and Windows' Graphics settings page do not change the Vulkan device's choice.
  They steer the OpenGL fallback as before.
- On Linux the PRIME variables also reach Vulkan, where they only order the list. Mesa's
  device-select layer puts the `DRI_PRIME` GPU first, and NVIDIA's `__NV_PRIME_RENDER_OFFLOAD=1`
  loads its `VK_LAYER_NV_optimus` layer, which puts NVIDIA's GPUs first (NVIDIA's README, "PRIME
  Render Offload"). That decides `default` on a hybrid laptop, as it decides OpenGL's GPU. The
  other choices pick by type whatever the order.
- NVIDIA's finer `__VK_LAYER_NV_optimus` setting is not set. It applies only with the layer
  loaded, and its values hide the other vendor's GPUs on older drivers and sort them on newer
  ones, neither of which the choice by type needs.

Verified on the Windows desktop: `--gpu integrated` renders on the AMD Radeon iGPU, `default`
and `discrete` on the RTX 3090.

### 2.1 Replacing Mono: runtime compatibility (*runtime §0*)

Binding and JIT are clean: every BCL reference in the game resolves on .NET 10 and all ~82k
game methods JIT. The differences that remain are behaviors Mono's class libraries provided
and .NET 10 ships out-of-band. The host restores them the way .NET documents for
.NET Framework-era code where it can. Beyond that:

- **Game methods are patched at run time** only where they persist or depend on
  runtime-specific values: two serialization paths (D1 state-machine parameter names, D3 a
  local mod's version stamp), mods' loading (D11) and the bubble manager's one use of a
  struct's hash as an identity (D26).
- **The game's IL is rewritten as its assemblies load:** its conversions of floats to integers
  (D29), in the same pass as its directory listings (D30), the double close in 0Harmony's
  MonoMod (D31), its module list on Windows (D71) and its thread aborts (D47).
- **The game's Harmony is adjusted** where patches would run differently on CoreCLR (D12–D14,
  D17–D21, D33, D34, D43, D65).
- **Mods' assemblies are rewritten as they load** where their IL relies on Mono (D11, D22, D23,
  D27–D32, D40, D42, D47, D50, D51, D57, D76).

No other game IL is touched.

| Mono provided | Host provides | Needed by |
|---|---|---|
| CAS types in mscorlib | `System.Security.Permissions` package in the host's deps | Newtonsoft.Json 7 (save header, settings, mods.json, key bindings) |
| In-box BinaryFormatter | `System.Runtime.Serialization.Formatters` package + `EnableUnsafeBinaryFormatterSerialization` | `ObjectCloner.SerializingCloner` (every worldgen settings clone) |
| Code pages via `I18N*` | `Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)` before game code | Ionic.Zip static constructors (IBM437) |
| `System.CodeDom` | `System.CodeDom` package (binding only; never executed) | Ionic.Zip SFX path (dead) |
| Settings classes (`System.Configuration.ApplicationSettingsBase`, in Mono's `System.dll`) | `System.Configuration.ConfigurationManager` package | mods' generated `Properties.Settings` classes (a mod whose types fail to load is dropped by KMod) |
| Reflection writes to `static readonly` fields (and reads that observe them) | Static fields of assemblies from `Managed/` and of mods' assemblies (`ModAccess`; the game's `LocString.CreateLocStringKeys` writes back mods' strings classes) are loaded with `InitOnly` cleared (Field-table flags only; IL untouched; such images load from memory; their `Assembly.Location` still reports the file, as `ModAccess` does for mods, since mods hash it: System Performance Observer) | `Localization.OverloadStrings` (translations of `STRINGS.UI.PERMIT_RARITY`), `LocString.CreateLocStringKeys` |
| Assemblies preloaded by the player | Host eagerly loads every assembly in `ScriptingAssemblies.json` that we serve, before any game type initializes | `App..cctor` / `KSerialization.Manager` assembly snapshots |

**Steamworks.NET.** One explicit-layout union in `com.rlabrecque.steamworks.net` 20.1.0
(`SteamDatagramRelayAuthTicket+ExtraField+OptionValue`, `byte[]` overlapping `long`) is
accepted by Mono and rejected by CoreCLR's type loader; the game's whole-domain
`GetTypes()` scans then crash. This is a third-party library that does not support our runtime,
so we port it: build Steamworks.NET **20.1.0 from upstream source** (MIT) under the same
assembly name and version, with that one union changed to a CoreCLR-valid layout. The port
lives in `src/ThirdParty/Steamworks.NET/` with the upstream commit pinned and the diff
documented. The host serves it instead of the shipped copy.

**Steam itself** is required, as for the original game: `SteamAPI.Init()` failure makes
`SteamManager` call `Application.Quit(2)`, and our `Application.Quit` honors it. Running
past the boot checkpoint needs a Steam client logged in with an account that owns the game.

**Documented deviations**: where Mono and CoreCLR, or Unity's player and ours, differ in ways
game or mod code can notice. Each says how it is resolved, or why it is kept.

- **D1 State-machine parameters in saves.** `StateMachineSerializer` stores and matches
  parameters by their context type's `Type.FullName`, whose generic arguments are
  assembly-qualified (`mscorlib` on Mono, `System.Private.CoreLib` here; Unity modules versus the
  engine assembly). Unpatched, no parameter of a save from the original matched and all loaded
  at their defaults: a large colony (DeCrew, cycle 17628) lost all fifteen Duplicants within
  four cycles, its food and suit docks unreachable, where the original keeps it alive.
  **Resolved by a patch:** the host (`StateMachineSaveNames`) has the serializer use the names
  the original player writes (`OniMoono.Engine.MonoTypeNames`, each type argument's assembly
  taken from the game's own Mono class libraries in `Managed/` or the engine facades), so saves
  load fully in both players in both directions. Saves written by this player before the patch
  carry CoreCLR names; their state-machine parameters load at defaults once. Everything else in
  saves (KSerialization body, Sim blob, header) is runtime-independent.
- **D2 Number formatting.** `double`/`float.ToString()` without a format prints the shortest
  round-trippable string on .NET (Mono printed 15 significant digits), and a negative value
  that rounds to zero keeps its sign ("-0.0" where Mono printed "0.0") — cosmetic, in game
  code's own formatting. Fixed-decimal formats round differently at a half: Mono rounds a
  float's 7-significant-digit form, .NET its exact value, so `67.255f.ToString("F2")` is "67.26"
  on Mono and "67.25" here (`0.005f`: "0.01" and "0.00"). Kept: .NET's is the exact rounding of
  the value the game holds. The engine's own `ToString` methods (vectors, colors, matrices, rects)
  format as Unity's Mono player does.
- **D3 `string.GetHashCode`** is randomized per process (Mono's is stable). Its only persisted
  use is the version stamp of local and dev (unpackaged) mods in `mods.json`
  (`KMod.Local.Subscribe`: `directoryName.GetHashCode()`). Left alone, the stamp differs at
  every launch, so `KMod.Manager` treats the mod as changed, asks for a restart and disables
  it. **Resolved by a patch:** the host (`ModVersionStamp`) uses the game's Harmony to replace
  that one call with Mono's algorithm (`OniMoono.Engine.MonoStringHash`, the .NET Framework
  64-bit hash, checked against the original player with tools/UnityProbe). Stamps are then
  stable and equal to the original player's, so `mods.json` works in both players. Game code's
  other `GetHashCode` calls stay randomized, and none of them is persisted. Mods' string hashes
  are Mono's (D76). A `mods.json`
  written before the patch carries random stamps: each local mod asks for a restart once and has
  to be re-enabled once.
- **D4 `Thread.Abort`** throws on CoreCLR. It is reached during play too, not only at shutdown
  as first thought: D47 has how the host aborts as Mono does.
- **D5 `Process.MainModule`** is the host executable; `App.Restart` relaunches the host (we make
  the host the executable that is relaunched, so this works as intended).
- **D6 Runtime tight sprite meshes.** `Sprite.Create(…, SpriteMeshType.Tight)` traces alpha
  outlines in Unity with an unpublished algorithm; the engine creates the full-rect mesh
  instead. Rendered pixels are identical (the omitted area is fully transparent); only
  `sprite.vertices`/`triangles` differ. Sprites loaded from data keep their baked meshes.
- **D7 `GarbageCollector.GCMode`.** CoreCLR's collector cannot be switched off; Disabled and
  Manual hold a no-GC region (`GC.TryStartNoGCRegion`, budget a quarter of available memory),
  re-entered each frame if the runtime had to end it. Entering may collect once, and an
  exhausted budget collects where Unity's heap would grow. Only the game's scripted-profiling
  path changes the mode.
- **D8 TextMesh scale.** Legacy `TextMesh` geometry comes from the same legacy text generator
  as uGUI `Text`, at 0.1 world units per font pixel times `characterSize`. Unity's exact native
  scale and line-box metrics for TextMesh are unpublished; only TMP's example scripts create
  TextMeshes, so no game screen depends on them.
- **D9 UnloadUnusedAssets and ScriptableObject callbacks.** Unloading probes reachability with
  the runtime's collector (the object table holds candidates weakly for one collection), so a
  reclaimed object cannot run code. ScriptableObjects whose type declares `OnDisable` or
  `OnDestroy` (Unity calls both when it unloads one) are therefore never unloaded. No
  ScriptableObject in the game declares either.
- **D10 JsonUtility digits.** Unity's JSON writer is RapidJSON 1.1.0, whose Grisu2 rounding of
  the last digits of long outputs indexes past a ten-entry table and multiplies by whatever
  bytes follow it in `UnityPlayer.so` (identified by matching 35 observed outputs). The engine
  implements the corrected algorithm, so for such values its last digit can be smaller than
  Unity's (0.2f: …224 here, …225 in Unity); both parse back to the same number. The game writes
  JSON with `JsonUtility` only for its scripted performance capture.
- **D11 Mods built against publicized game assemblies.** Many mods are compiled against copies
  of the game's assemblies with every member made public, and use private members directly. Mono
  does not check member access at run time; CoreCLR throws FieldAccessException or
  MethodAccessException when such a method is compiled. **Resolved by a patch** (`ModAccess`):
  the host replaces the `Assembly.LoadFrom` call in `KMod.DLLLoader.LoadDLLs`, and a mod
  assembly that names a game member or type its code could not reach (private, internal) is
  given CoreCLR's `IgnoresAccessChecksTo` attribute for `Assembly-CSharp`,
  `Assembly-CSharp-firstpass`, the game's `0Harmony` (Mono.Cecil; the Multiplayer Mod reads
  Harmony's private fields) and `Unity.TextMeshPro` (Text Input Hotkeys calls
  `TMP_InputField.Backspace()`) and loaded from memory, its symbols with it. The
  game's own assemblies are not changed (making their members public instead would change what
  KSerialization saves: its default opt-out mode saves every public field and property). The mod
  still sees itself as loaded from its file: `Assembly.Location` reports the file (mods find
  their folders from it), `Assembly.CodeBase` its `file://` URI as on Mono (Unity Explorer
  finds its folder from it; CoreCLR's named the runtime's folder) and its folder is searched for its references. Other mods load as
  before. A protected member counts as reachable only when one of the mod's classes derives
  from its class, as CoreCLR's check has it: Public Cots and Public Luxury Beds read the
  protected `StateMachine.GenericInstance.smi` from a postfix of `SleepChoreMonitor`'s
  `UpdateBed`, which CoreCLR refused (MethodAccessException, the crash screen as the save
  loaded) while the original runs it. `--check-types` loads a mod calling the protected
  `KMonoBehaviour.OnSpawn` from a class of its own (loaded with access checks off, and run) and
  one calling it from a subclass (loaded as it is). A mod whose IL reaches one of its own members
  that the calling class could not (a private member of another class, a protected one of a
  class it does not derive from) is given the attribute for itself too. C# compilers never emit
  such an access, but IL weavers do: the Multiplayer Mod's puts a call to the private
  `RequireExecutionLevelAttribute.CheckExecutionLevel` at the start of each method it marks, so
  CoreCLR refused its `Util.KInstantiate` postfix (MethodAccessException as the main menu loaded
  its prefabs) and no colony loaded, while the original runs it. `--check-types` loads a mod
  calling a private method of another of its classes (loaded with access checks to itself off,
  and run) and one calling it from a class nested in its own (loaded as it is).
- **D12 `callvirt` to a static method.** Mono compiles one as a call; CoreCLR's JIT rejects the
  method ("Method not found: '?'"). C# compilers never emit it, but Harmony transpilers that
  swap an instance call for a static helper and keep the opcode do (Mod Updater's patch of
  `KMod.Manager.Subscribe`). **Resolved by a patch** of the game's Harmony (`TranspiledCalls`):
  the instructions its transpilers produce (`CodeTranspiler.GetResult`) have such calls made
  calls, as Mono would run them, and each is logged.
- **D13 Inlined patches of value types' virtual methods and of shared generic code.** Before
  detouring a method, Harmony's MonoMod marks its MethodDesc not to be inlined, so code compiled
  later calls the patched method. For a value type's override (`GetHashCode`, `Equals`,
  `ToString`), the handle reflection gives is the method's unboxing stub; the JIT inlines the
  unboxed MethodDesc after it, which stays unmarked, so code tiered up after the patch ran the
  original (Fast Track's `AxialI.GetHashCode`: dictionary lookups missed,
  `ClusterGrid.RegisterEntity` threw on every starmap entity). Likewise for a generic method
  instantiated over a reference type: the handle is the instantiating stub, and both the code
  callers run and what the JIT inlines are the shared MethodDesc's (`<__Canon>`) the stub wraps.
  That shared code is also tiered up on its own: when the JIT recompiles a detoured method,
  MonoMod moves the detour onto the new code, finding it by the method compiled
  (`PlatformTripleDetourFactory.Detour.OnMethodCompiled`), and the shared MethodDesc is not the
  instantiation it detoured, so the recompiled code ran unpatched. Fast Track replaces the body
  of `InterfaceTool.GetObjectUnderCursor<KSelectable>` with `return null` and calls it from its
  `SelectTool.OnLeftClickDown` prefix, falling back to its own cycling; about 40 clicks into a
  session the shared code tiered up and the original body ran, which, given no previous
  selection, returns the first object under the cursor, so clicks on a stack stopped cycling
  (issue #48). Before that recompile the detour could miss the shared code too: MonoMod applies it
  where its walk from the instantiation's entry point ends, which is the shared code when the
  instantiating stub only adds the instantiation argument and jumps. When the stub has to move
  arguments to the stack (on Windows x64 with more than four arguments counting that one, as
  `GetObjectUnderCursor`'s three, `this` and it; on Linux in other shapes, such as a static method
  with four), the walk stops at the stub, and code compiled for the instantiation calls the shared
  code without it. The shared code had been compiled when MonoMod prepared the method, before the
  detour existed, so the original ran until the first recompile: tiering counts 30 calls, and with
  the runtime's default only once the JIT has been idle for 100 ms, which after a load can take
  many seconds (Moono now sets that delay to 0, so counting starts at once; see "Tier-up timing"
  under D34). Fast Track's
  click prefix is the method's only caller (its `LateUpdate` replaces the game's), so the first 30
  or so clicks of each session selected the topmost object every time (issue #52, reported with the
  automation overlay open; on Linux the walk reaches its shared code, and clicks cycled from the
  first). Mono has no unboxing stubs or instantiating stubs, and inlines no method that large.
  **Resolved by patches** of MonoMod's `PlatformTriple.TryDisableInlining` and `OnMethodCompiled`
  and of Harmony's `PatchTools.DetourMethod` (`UnboxedMethods`): the unboxed or the shared
  MethodDesc is marked too (CoreCLR 10's layouts); a compile of shared code is reported again for
  each patched instantiation it is the code of, so their detours follow it; and once Harmony has
  detoured an instantiation whose shared code is compiled, a detour MonoMod applied elsewhere is
  moved onto that code, written in place (the JIT's writable alias of the code is gone by then under
  W^X, so writing through it changed nothing). Cost: a table entry per compile of a generic method's
  shared code, and a look at MonoMod's detours per patch of an instantiation. The host's
  `--check-types` patches an emitted value type's `GetHashCode` and fails if dictionary lookups miss
  after tier-up, and prefixes an emitted generic method over a class and fails if code compiled
  after the patch, its first ten calls from tier-0 code (a static method of four arguments, whose
  stub moves arguments on both systems), or calls after its shared code tiered up, skip the prefix.
- **D14 Mono's enum formatting.** Mods that add elements name their `SimHashes` values by
  patching enum formatting: Mono's private `Enum.InternalFormat(RuntimeType eT, Object value)`, or
  `Enum.ToString()`. In Mono's `system/enum.cs`, `ToString()` is
  `InternalFormat(GetType(), GetValue())` (the enum's type and underlying value);
  `ToString(format)` with "G" or none, the obsolete overloads and the IFormattable route
  `string.Format` takes all call the virtual `ToString()`; `Format(type, value, "G")` calls
  `InternalFormat`. CoreCLR has no InternalFormat, and its `ToString(format)` and span formatting
  do not go through `ToString()` (Rocketry Expanded's ElementUtil: the patch failed, element names
  came out as numbers, lookups by name failed). **Resolved by patches** of `AccessTools.Method`
  and `AccessTools.DeclaredMethod` (the latter is how `[HarmonyPatch]` attributes resolve) and of
  Harmony's `PatchProcessor.Patch` (`MonoEnumFormat`): looked up on `Enum`, the name gives a
  stand-in with Mono's signature, and once a mod patches it or `Enum.ToString()` the formatting is
  routed as Mono routes it; without such a mod nothing is patched. `--check-types` patches both
  as mods do and checks each path.
- **D15 A second version of a loaded assembly.** For an assembly without a strong name, Mono
  answers a load of another file with the assembly already loaded under that simple name,
  whatever the versions (`mono_domain_assembly_search` compares names ignoring version, key and
  case). CoreCLR refuses the second version, and KMod then drops the whole mod (a mod shipping its
  own copy of a library another mod loaded first). Mono's binding of a reference to such an
  assembly searches the same way, so a mod built against PLib 4.22 runs with an older PLib another
  mod loaded; CoreCLR fails the reference ("manifest definition does not match"). **Resolved in**
  `ModAccess`: such a file is given the loaded assembly (`LoadFrom`), and a reference CoreCLR cannot
  bind is given the assembly loaded under its simple name (the default context's Resolving event);
  each substitution is logged. `--check-types` loads two versions of an emitted assembly and binds a
  third that references the second. Strong-named assemblies and the rest of the binding order:
  D45.
- **D16 Exceptions nothing catches on other threads.** They end a CoreCLR process; Unity's
  player keeps running (measured with PerfProbe in the original: a thread's exception is logged,
  by UnityEngine's AppDomain.UnhandledException handler calling Debug.LogException; a thread-pool
  item's and an async void method's are dropped silently, with no UnhandledException; Mono passes
  IsTerminating true). Sgt_Imalas' UtilLibs checks for updates from an async void method that
  throws when offline. **Resolved by** .NET 10's `ExceptionHandling.SetUnhandledExceptionHandler`
  (`UnhandledExceptions`): a thread's exception raises UnhandledException (and is logged as
  Unity's are), a thread pool's is dropped, the main thread's still ends the process;
  `--check-types` throws on both kinds of thread.
- **D17 A try block entered with values on the stack.** ECMA-335 requires an empty evaluation
  stack where a try block starts; CoreCLR's JIT refuses a method that enters one with values on
  it (InvalidProgramException when Harmony applies the patch), and Mono compiles it. Harmony
  transpilers that insert a call returning a value nobody uses produce such methods (Better Info
  Cards' patch of `SelectToolHoverTextCard.UpdateHoverElements` leaves a `KSelectable` behind
  before a `foreach`; the mod failed to load). **Resolved by a patch** of the game's Harmony
  (`TranspiledTryEntries`, beside D12's): in the instructions its transpilers produce, values a
  try block is entered with and never consumes are popped before it. They are dead, since `leave`
  and `throw`, the only ways out of a try, empty the stack. A method whose try block does use them,
  or that the analysis cannot follow, is left as it was, and each change is logged.
  `--check-types` transpiles a method so and runs it.
- **D18 Patches of a generic class's shared code.** A method of a generic class instantiated
  over reference types only runs code that every such instantiation shares, on Mono as on
  CoreCLR (with a value type argument too, on CoreCLR only: D38), so
  a patch of one instantiation's method applies to all (Better Info Cards patches
  `HoverTextDrawer.Pool<MonoBehaviour>.Draw`, which the game never instantiates, to see the
  widgets its `Pool<Image>` and `Pool<LocText>` draw). When tiered compilation recompiles that
  shared code, MonoMod moves its detour to the new code only for a recompiled method equal to the
  patched one; the shared code's is the canonical method (`Pool<__Canon>.Draw`), so the patch
  stopped running once the method tiered up (Better Info Cards: NullReferenceException every
  frame after a few seconds of hovering). **Resolved** in `SharedGenerics`, which subscribes to
  MonoMod's method-compiled event and hands MonoMod's handler every patched method of a generic
  class that has the recompiled method's handle (instantiations sharing code share their method
  handle). Code that inlined such shared code before the patch is not rebuilt (D34).
  With several instantiations patched, each detour handed over points the shared code at its own
  replacement, so the last one wins. On Mono, which never recompiles, that is the replacement
  Harmony detoured last. MonoMod's table enumerates in hash-code order, which changes from run to
  run, so once the code tiered up a random one won. Fast Track patches
  `Components.Cmps<T>.GetWorldItems` for each of the game's ~100 lists. When the replacement for
  `Cmps<GameObject>` won, its `(item as KMonoBehaviour)` on an item typed as the sealed
  GameObject compiled to null on CoreCLR (the JIT folds a cast from a sealed class to an unrelated
  one), and every list threw NullReferenceException from about 10 s after a load (IdleTracker,
  PlanScreen, MeterScreen; the crash screen opened). The original keeps Fast Track's last,
  `Cmps<MinnowImperativePOIStates.Instance>`, for good. **Resolved**: `SharedGenerics` numbers
  Harmony's detours (a postfix of `PatchTools.DetourMethod`) and hands them over in that order,
  the latest last. Not covered: when the replacement detoured last is itself typed over a sealed
  class unrelated to what other instantiations hold, CoreCLR still folds its casts where Mono
  checks them at run time; no mod is known to do so. `--check-types` patches an emitted generic
  class's method for one argument and calls it for another past tier-up. A second check patches
  seven instantiations, the sealed `string` first, and fails unless every call past tier-up
  runs the one patched last.
- **D19 Patch methods' frames.** Harmony calls a mod's prefixes, postfixes and finalizers from
  the replacement it builds for the patched method, a dynamic method owned by 0Harmony. CoreCLR's
  JIT inlines a small patch method into it, so what the patch method calls sees 0Harmony as its
  caller (`Assembly.GetCallingAssembly()`): Traffic Visualizer's SquareLib looks for its icons in
  0Harmony's folder, and the game stopped loading. On Mono the patch method keeps its frame (the
  mod works in the original player). **Resolved in** `PatchFrames`: before Harmony builds a
  replacement, each patch method of a mod is marked not to be inlined (MonoMod's
  `TryDisableInlining`, which Harmony applies to the patched method itself); this project's own
  patches are left as they were. `--check-types` calls `GetCallingAssembly` from a helper an
  emitted mod's postfix calls. The replacement's own frame goes too when its last call is a patch
  method: a postfix of a method returning nothing is called right before the replacement's `ret`,
  and the JIT (replacements are compiled fully optimized) makes that call a tail call. Mono makes
  no implicit tail calls. Cold Wheat Seed Drop's postfix of `SeedProducer.CropPicked` names the
  type `Worker`, gone from the game, and throws when a crop is picked in both players (D40); the
  original's trace starts with the replacement (`CropPicked_Patch1`, read as
  `SeedProducer.CropPicked`), ours with the game's lambda that called it, a log signature the
  original lacks. `PatchFrames` therefore follows each call of a mod's patch method that the
  replacement's `ret` follows (past `nop`s) with `ldc.i4.0; pop` (in `FaultBlockRewriter.Rewrite`,
  the last step before Harmony emits the replacement), which the JIT compiles to nothing and
  which takes the call out of tail position. Calls elsewhere keep their tail calls.
  Stack indices inside a patch depend on it: No Minimum Temperature's only postfix of the
  `ElementConverter.OutputElement` constructor reads `new StackTrace(2).GetFrame(0)` for the
  building config that made the element, and found `BuildingConfigManager.RegisterBuilding` there
  before the fix (no minimum temperature reverted; the original reverts 26, as ours does now).
  UnityProbe's `stackdepth` scenario, a second postfix of that constructor, lists the same frames
  in both players: the postfix, the replacement (`ElementConverter+OutputElement..ctor_PatchN`,
  declared by `DynamicMethodDefinition`, D23), the config's `ConfigureBuildingTemplate`, then
  `RegisterBuilding`.
  `--check-types` patches a method returning nothing with a mod's postfix that throws, and finds
  the replacement's frame under the postfix's; and patches an emitted struct's constructor with a
  postfix that reads `new StackTrace(2)`, called from a `ConfigureBuildingTemplate`.
- **D20 Patching a P/Invoke whose export is missing.** MonoMod prepares a method before
  detouring it; for a P/Invoke, CoreCLR then binds the native export, and a missing one fails the
  patch. Mono binds a P/Invoke at its first call, so mods patch one the platform lacks to keep it
  from being called: Debug Buttons and ONI Together skip `KImGuiUtil.SetKAssertCB`, which the
  game's Linux cimgui does not export, and load in the original player. **Resolved in**
  `PInvokePatches`: a missing export or library does not fail the preparation of a P/Invoke; the
  detour goes on the method's own entry, other P/Invokes bind as before, and calling the original
  still fails as on Mono. CoreCLR's JIT also inlines the transition of a P/Invoke that needs no
  marshaling into optimized callers (all game and mod code, even at tier 0; not a debug build's
  own code), which then call the native target directly, never the detour: the prefix was
  skipped, and a missing export threw. `PInvokePatches` marks a P/Invoke prepared for a patch as
  needing marshaling (CoreCLR 10's cached flag on its MethodDesc), so code compiled from then
  on, including a tier-up of a caller compiled before, calls its entry. A caller's code compiled
  before the patch still calls past it until it is recompiled. The host installs `PInvokePatches`
  with its first patches: MonoMod's `Detour.CreateDetour` tiers up after some 60 detours and may
  inline `PlatformTriple.Compile`, so a finalizer added to `Compile` later was skipped from there
  and the patch threw (`--check-types`, which installed it about then, failed now and then).
  `--check-types` patches a P/Invoke
  to a missing export and one to an export libc has, and calls each from a dynamic method
  (compiled optimized in either build); `scripts/check.sh` runs it on the release build too.
- **D21 Patches of methods an earlier replacement calls or inlines.** Harmony compiles a patched
  method's replacement fully optimized, and CoreCLR's JIT inlines methods it calls, and, through
  them, the methods those call; a method patched later is marked not to be inlined from then on,
  but a replacement compiled before keeps its old body inlined and the later patch never runs
  there (True Tiles patches `BlockTileRenderer.GetConnectionBits`, then `MatchesDef`, which it
  calls: no tile connected to its neighbors; Forever Eruption Geyser patches
  `Geyser.GetEmitRate`, then `GetIterationPercent`, which it reaches through `GetOnDuration`: the
  emit rate kept the unpatched share). On Mono the later patch takes effect (both mods work in the
  original player). **Resolved in** `PatchDependents`: the host records the methods each
  replacement's instructions call (from `CodeTranspiler.GetResult`) and reads, once each, the IL of
  every candidate for inlining reachable from them through candidates: a call graph. A candidate
  has IL (not abstract, a P/Invoke or an internal call), is not marked NoInlining or synchronized,
  is not patched yet, and has at most 1024 bytes of IL or is marked AggressiveInlining; a virtual
  one counts, as the JIT inlines one it devirtualizes. 1024 is the JIT's bound
  (`JitExtDefaultPolicyMaxILProf`, its bound with profile data, not the 128 without, and
  measured: a replacement inlines 1024 bytes of straight-line IL two calls down, never 1026). The
  first time a candidate (or a P/Invoke, whose call is inlined too) is patched, the host walks the
  graph back from it through unpatched candidates, 20 calls deep (the JIT's inlining depth), and
  rebuilds the replacements already made that call any method on the way, as Harmony rebuilds one
  when a patch is added. The rule over-approximates (it ignores the JIT's budget and call-site
  heuristics), which costs only time at mod load; replacements run as compiled. Eight
  Harmony-heavy mods together (Fast Save, Ronivans Legacy, Research Manager, Popup Control,
  Duplicant Stat Selector, Sweep By Type, Better Automation Overlay, Favorite Resources) read
  43,600 bodies in 0.6–0.75 s and rebuild 230 times (126 replacements) in 1.2 s; Forever Eruption
  Geyser alone rebuilds 18 times. The graph misses an override the JIT reaches by devirtualizing
  a call to a base method (the call names the base method, whose body is followed instead);
  D34's record of the JIT's own decisions covers it.
  `--check-types` patches a caller, then a method it calls, and calls the caller; and patches A,
  then C, which A reaches through B, with C of 4, 1024 and 1026 bytes of IL, and calls A.
- **D22 Classes missing a method of an interface they list.** A mod built against an older game
  can have a class that no longer implements every method of a game interface (Wireless Power's
  side screen lacks the new `ISliderControl.GetSliderTooltip(int)`). Mono loads the class and fails
  only when it is checked or used through the interface (measured in the original player: "VTable
  setup of type … failed" from `IsAssignableFrom` with an interface; KMod's `GetTypes` and
  `UserMod2` check pass, and Wireless Power runs). CoreCLR refuses the class when it loads, so
  `GetTypes` throws and KMod drops the whole mod. **Resolved in** `MissingInterfaceMethods`:
  before `ModAccess` loads a mod's assembly, it is loaded once in a collectible context that binds
  only to assemblies already loaded, and that context is collected before the real load (until
  then `AppDomain.GetAssemblies` lists its copy, and PLib, which picks its instance from there,
  ran the copy, whose `Location` is empty: Threshold Walls). The methods CoreCLR reports missing
  get an explicit implementation that throws the `TypeLoadException` CoreCLR would have. The class
  loads, and calling the missing method fails. Where Mono fails earlier (an interface check of the class),
  ours goes on. Collecting a probe's context takes two blocking collections. They are gen 1
  ones, as the context is young (a full one follows only if they leave it alive): with 150 mods
  on a first start, full ones paused the Windows player 8.7 s, gen 1 ones 3.7 s (the collector
  still makes some of them full when gen 2's budget runs out). Each probe's verdict is kept in
  the cache folder (`oni-moono/mod-type-probes`) under a key naming its inputs: the image's
  hash, the runtime's and the host's builds, and each loaded assembly the image's references
  reach (outside the runtime's folder) by name, module version id and file size and time; a
  later start with the same mods probes nothing. The file's name starts with the host build,
  so the prune (§6) deletes other builds' verdicts. `--check-types`
  loads a mod built against an older shape of an interface, whose new method takes one of the
  game's own types (Trashcans), and calls the method it lacks; it then completes the image again
  from the cache and checks the bytes and each kept verdict against a fresh probe.
- **D23 Stack frames of patched methods.** Harmony runs a patched method as a dynamic method that
  MonoMod creates with an owner type. On Mono, a frame of it reports a method declared by that
  owner, `MonoMod.Utils.DynamicMethodDefinition` (measured in the original player); CoreCLR's
  `StackFrame.GetMethod` returns the `DynamicMethod`, whose `DeclaringType` and `ReflectedType`
  are null. Customize Plants walks the stack for the class whose `CreatePrefab` made a plant, and
  a null there ended the game's asset setup when another mod had patched a `CreatePrefab` (the
  save never loaded). **Resolved in** `MonoStackFrames`: a mod's calls to `StackFrame.GetMethod`
  (found in its metadata) call the host's instead, which reports a dynamic method with an owner
  as declared by the owner. In a trace's text, Mono names a replacement's frame `(wrapper
  dynamic-method) MonoMod.Utils.DynamicMethodDefinition.T.M_PatchN` and CoreCLR `T.M_PatchN`;
  the test tools' log signatures (`qa-tools.py`) read either as `T.M`, the method patched, since
  the host patches some of Harmony's own methods (D14, D38) that the original runs unpatched:
  Printerceptor Reimagined's refused patches showed `PatchProcessor.Patch_Patch2` in ours alone.
  Writing the rewritten mod resolves its references against the
  assemblies already loaded (an enum default value's type: PLib's mods), and a mod that cannot be
  rewritten loads unchanged. `--check-types` walks the stack from a patched method of a mod
  whose method takes a game enum with a default value.
- **D24 Special folders that do not exist.** On Linux and macOS, Mono's
  `Environment.GetFolderPath` gives a special folder's path (its XDG user directory, or the home's
  `Desktop`, `Documents`…) whether or not it exists; CoreCLR checks unless asked not to and gives
  "" otherwise. Harmony's debug log creates the Desktop folder from that path, so a mod that turns
  the log on (Simple Cheat) failed to load on a machine without `~/Desktop`:
  `Directory.CreateDirectory("")` throws. **Resolved in** `MonoFolderPaths`: the default option
  is answered without the existence check, as Mono answers it; Windows is unchanged.
  `--check-types` asks for the Desktop of a home that has none.
- **D25 Float intermediate precision.** Unity starts Mono with `-O=-float32` (`UnityPlayer.so`;
  Mono's own default is float32 on): float arithmetic is evaluated in double and rounded to
  float32 only where the value is stored (a local, field, array element, parameter or return
  value) or cast. CoreCLR rounds every float operation to float32. So a float expression used
  without being stored first can differ in the last bit: `(int)(0.7f * 10f)` is 6 on Mono and 7
  here, `Math.Round(0.9f * 255)` 229 and 230. In the game this shows as rare off-by-one results
  where a product lands on an integer, such as the germs a ladder passes on (`(int)(count *
  0.005f)`, one fewer on Mono at multiples of 200), and in some UI roundings at a half. Kept in
  play: .NET's results are those the code as written asks for, and emulating Mono everywhere
  (widening every float load and call result in all game and mod IL) would break mods' transpilers
  that match IL patterns. Measured by `tools/UnityProbe` (FloatPrecision.cs,
  `PROBE_SCENARIO=floatprec`); test tools that compare players compute in double, where both
  runtimes agree. **Resolved for worldgen** by the `exact-worldgen` game tweak (on by default;
  `MonoFloatWidening`, in D29's load-time pass): a seed's map depends on the last bit of millions
  of float operations (noise, Poisson-disk sites, the Voronoi relaxation, border widths), so the
  same coordinate drew slightly different biome borders than the original (issue #66). In
  worldgen's code alone (LibNoiseDotNet; firstpass's `ProcGen`, `Delaunay`, `VoronoiTree`,
  `Geometry` and `LibNoiseDotNet` namespaces and the global helpers they call; Assembly-CSharp's
  `ProcGenGame`) every float32 load, constant and call result is followed by `conv.r8`, so the
  arithmetic runs in double and is rounded back where the value is stored, as on Mono. Worldgen
  runs before a game starts, so the doubles cost nothing in play, and worldgen takes no longer (a
  classic-style cluster of eight worlds: 10.5 and 13.0 s with it, 10.6 and 13.7 s without, on
  Linux). Of the mods in the burndown, only Heliconia transpiles a widened method
  (`TerrainCell.ApplyBackground`): it swaps a load of `Element.lowTemp` for a call, which the
  widening's `conv.r8` then follows, so its patch still applies. Checked by the `exact-worldgen`
  spec (a classic-style cluster's eight worlds against the original's) and, while it was built, on
  five coordinates across the base game, classic-style and Spaced Out clusters and Ceres: every
  world's overworld polygons and its cells as they go into the settling simulation are the
  original's bit for bit (without the tweak, nearly every polygon and some 16,000 cells of the
  start world differ). The settling itself does not repeat from run to run in either player (a few
  liquid cells, at times a pocket of frozen gas, differ between two runs of one player), so the
  settled cells are not compared.
  The engine's own versions of Unity's managed math follow Mono where it was measured. `Vector2`,
  `Vector3` and `Mathf` members that round more than once (`magnitude`, `sqrMagnitude`,
  `Distance`, `Dot`, `Lerp`, `LerpUnclamped`, `MoveTowards`, `ClampMagnitude`, `Reflect`, `Cross`,
  `Project`, `Angle`, `InverseLerp` and `==`) are evaluated in double and rounded where Unity's
  would store a value, bit for bit with the original on 2,000 cases each
  (`PROBE_SCENARIO=vecmath`, `vm-check.py`), at no measurable cost. `Matrix4x4`'s products
  (`MultiplyPoint3x4`, `MultiplyPoint`, `MultiplyVector`, matrix × vector and matrix × matrix) sum
  each element in double and round once, as in the original bit for bit (`PROBE_SCENARIO=matmul`,
  `mm-check.py`; ScrollRect's change detection depends on it, `docs/cleanroom/ugui.md`
  "ScrollRect: bounds to the bit"). `Matrix4x4.inverse` is native float code in the original,
  Mesa's Gauss–Jordan inversion; the engine ports it (`MesaInverse`, MIT), bit for bit with the
  original. So are the projection builders (`PROBE_SCENARIO=projection`, `pj-check.py`): `Ortho`
  and `Frustum` are Mesa's (`MesaFrustum`, MIT), `LookAt` is `gluLookAt`'s basis arithmetic in
  Unity's layout (`GluLookAt`, SGI Free Software License B), and `Perspective` and
  `Quaternion.AngleAxis` are float code with the C library's sinf and cosf, which MathF calls too;
  the engine follows all five bit for bit. Neither Mesa's nor GLU's, but measured and followed bit
  for bit too: `Inverse3DAffine` (native float cofactors over a SIMD-shaped determinant), `Rotate`
  (managed: its diagonal is evaluated in double under the Mono, as above, where `TRS` is native
  float), and the camera's rects, `worldToCameraMatrix` and screen conversions (float P·V, a
  whole-pixel viewport, an unprojection at depth 0.95), all but the perspective rays' direction
  (`docs/cleanroom/ugui.md`, "Camera and projection math").
  The transform hierarchy's world matrix, rotation and lossy scale are native float code in the
  original, composed from the leaf up; the engine follows it bit for bit (`HierarchyMath`,
  `docs/cleanroom/ugui.md` "Transform hierarchy to the bit").
- **D26 Hashes of structs without a GetHashCode.** A struct that does not override GetHashCode
  is hashed by `ValueType.GetHashCode`. Mono XORs every field into the hash
  (`ves_icall_System_ValueType_InternalGetHashCode`: an `int` field's value, a string field's
  `mono_string_hash_internal`, any other field's own `GetHashCode`), starting from the address
  of a runtime structure. CoreCLR uses the first field alone when the struct holds floats or
  references, so values that differ only in a later field collide. That is only slower in a
  dictionary, but `BubbleManager.Archetype.GetId` uses the hash as an identity: bubbles are
  filed under the hash of (velocity, element, fade speed), so every bubble rising straight up
  had one id, and the first element registered under it was the one every later bubble released
  (after an Oxy Coral's oxygen bubble, a Thermal Gas Fissure gave oxygen instead of natural
  gas). **Resolved by a patch** (`MonoValueTypeHashes`): that call computes Mono's hash
  (`OniMoono.Engine.MonoValueTypeHash`, starting from 0, so ids equal Mono's up to its
  per-process start).
  **Scanned** (2026-10-23, Mono.Cecil over IL: `constrained.` or `box` before
  `object::GetHashCode`, `EqualityComparer<T>.GetHashCode` and `HashCode` over such a struct;
  a struct as a dictionary key only hashes to a bucket and is left out): every game assembly
  in `Managed/` that is not Unity's or the BCL (Assembly-CSharp, Assembly-CSharp-firstpass,
  ImGui, ImGui.NET, FMODUnity*, Harmony, Newtonsoft.Json, VYaml, Ionic.Zip, LibNoiseDotNet,
  ArabicSupport, Steamworks.NET), and of mods only the Workshop builds in the catalog's
  `out/ws` (archived versions included), 1229 assemblies in all. Mods outside that set are
  not covered. Hits besides `GetId`, neither a collision under CoreCLR: Klei's ImGui object
  drawer (`MemberDrawerCollection.DrawFor`) puts the hash of `MemberDrawContext` (two bools)
  into an ImGui ID, an identity, but CoreCLR hashes a struct of plain values by all its bytes,
  so it tells the four values apart (Mono's XOR does not: (true, false) and (false, true)
  collide there); Antigravity Multiplayer (3635632392) sends the hash of `Random.state` (four
  ints, hashed by all bytes as well) to clients as a random seed, a value, not an identity.
  `--check-types` compares two elements' archetype ids. `tests/e2e/thermal-gas-fissure.yaml`
  checks the fissure's gas.
- **D27 Order of string-keyed concurrent dictionaries.** A `ConcurrentDictionary` enumerates its
  buckets in order, a bucket's newest entry first, in Mono's class library (`Managed/mscorlib.dll`)
  as in .NET's, so the order follows the keys' hashes and the table's size, and both differ for
  string keys: Mono's table has as many buckets as the capacity asked for (at least the
  concurrency level) and hashes with Mono's string hash; .NET rounds the capacity up to a prime
  (32 gives 37) and hashes with its own. PLib's component registry (`PRegistryComponent`, a
  `ConcurrentDictionary<string, …>(2, 32)`) initializes each component while it enumerates the
  registry, and PLib 4.16's `PBuildingManager` registers `PPatchManager` from its `Initialize`:
  Mono's order reaches that key afterwards, ours had passed it, so PLib's stages from
  `Db.Initialize` on never ran (Thermo Sensor Tile's techs were never registered; the original
  logs "Register techs"). **Resolved in** `MonoConcurrentDictionaries`: a mod's
  `new ConcurrentDictionary<string, T>(concurrencyLevel, capacity)` (found in its metadata) calls
  the host's instead, which gives the dictionary a comparer whose hash is the key's bucket in
  Mono's table of that size modulo .NET's table size (the rest of Mono's hash above it), so it
  enumerates in Mono's order until Mono's table would grow (a lock holding more than capacity /
  concurrency level keys). The constructors without a size are left alone: Mono gives them one
  lock per processor and grows their table as soon as a lock holds more than 31 / processors keys,
  so their order in the original depends on the machine. `--check-types` enumerates such a
  dictionary of a mod against Mono's order and adds a key during the enumeration as PLib does.
- **D28 Stack overflows.** Mono turns a stack overflow into a `StackOverflowException` that the
  code below it can catch. Measured in the original player: a test mod whose patch of
  `Telepad.OnSpawn` recursed without end had the game log "Error in
  HeadquartersComplete.Telepad.OnSpawn … System.StackOverflowException: The requested operation
  caused a stack overflow." (`KMonoBehaviour.Spawn` catches every exception), show its error dialog
  and play on. CoreCLR ends the process instead (exit code 134 on Linux, 0xC00000FD on Windows) and
  writes "Stack overflow." and the frames to stderr only, so the player's log just stops where the
  recursion began, as in issue #13's log. **Resolved in** `MonoStackOverflow`: a mod's methods on a
  call cycle among its own methods (from its IL: calls, generic instantiations, methods of its
  generic types, a virtual call reaching every virtual method of that name, and a virtual call on
  another assembly's method reaching the overrides of it in the mod's types that derive from its
  type) start with a probe that throws `StackOverflowException`, with Mono's message, once
  `RuntimeHelpers.TryEnsureSufficientExecutionStack` fails; the probe is hidden from stack traces.
  That check wants 128 KB of stack left, so it always fails on a thread whose stack is 128 KB, as
  the game's JobManager workers (and fast-jobs') are: issue #15's Stats Unlimited threw from its
  options getter on every worker where Mono ran it. On a stack of 256 KB or less (its bounds from
  `pthread_getattr_np` or `GetCurrentThreadStackLimits`) the probe throws only once less than half
  of it is left; 64 KB is enough to throw, and the handler runs at the catching frame. Issue #145's
  mod, decompiled and compiled again, called `((UserMod2)this).OnLoad(harmony)` (how ILSpy shows a
  base call) in its OnLoad: a virtual call that dispatches to the override itself. Measured in the
  original player with a test mod of that shape: DLLLoader.LoadDLLs logged "Exception while loading
  mod" with the StackOverflowException, KMod disabled the mod ("Failed to load mod … disabling")
  and the error was reported at the main menu; ours ended with 0xC00000FD while mods loaded. A
  recursion through game methods or another assembly is not covered, nor one in the game's own
  code. A mod that cannot be rewritten loads unchanged. `--check-types` runs a mod's self and
  mutual recursions without end, and a short recursion and one without end on a 128 KB thread.
- **D29 Float-to-integer conversions out of range.** Mono converts a float to an integer with
  the processor's truncating instruction (cvttsd2si), which gives the target's minimum for NaN,
  the infinities and values whose truncation is out of range; CoreCLR saturates since .NET 9
  (NaN gives 0, +∞ the maximum). Attribute Info Screen shows the bionic Duplicant's experience as
  `Mathf.RoundToInt(GetExperienceForNextLevel())`, which is NaN: "Xp:0/-2147483648" in the
  original, "Xp:0/0" here; `Grid.PosToCell` of a NaN position gave cell 0. Measured in the
  original player (`tools/UnityProbe`, `PROBE_SCENARIO=convert`, `cv-check.py rule`: 1596 of
  1596 lines follow these rules), every unchecked IL conversion of a float32 or float64, the
  float32 widened exactly: conv.i4 is the 32-bit conversion, conv.i1/i2/u1/u2 its low bits (300
  as a byte is 44, NaN 0); conv.i8 is the 64-bit conversion, conv.u4 its low 32 bits (-1 gives
  4294967295); conv.u8 and conv.u convert below 2^63 and otherwise convert the value less 2^63
  and flip the top bit (NaN, +∞ give 0, -∞ gives 2^63); conv.i is the 32-bit conversion
  zero-extended (Mono's amd64 back end; -1 gives 4294967295). Unity's `Mathf.RoundToInt`,
  `FloorToInt`, `CeilToInt` and `Vector2Int`/`Vector3Int`'s follow conv.i4. The checked
  conversions (conv.ovf.*), `Convert.ToXxx` and `Color32` from a `Color` agree in both players.
  **Resolved in** the engine's `Mathf` (`OniMoono.Engine.MonoConvert`: the processor's
  truncating instructions through `Sse2`, an equivalent comparison elsewhere) and in
  `MonoConversions`: as a game assembly from `Managed/` or a mod's assembly loads, each
  unchecked conversion whose operand is a float (found by following the IL's stack types along
  every path, generic instantiations included) calls a helper that converts as Mono does; a
  conversion reached with a float on one path and an integer on another, or a method whose IL
  is not followed, stays as it is. The game has 672 such conversions (Assembly-CSharp 501 in 272
  methods, firstpass 95, LibNoiseDotNet 69, Ionic.Zip 4, FMODUnity 1, 0Harmony 2 and 13 not
  followed), the catalog's 1137 mod assemblies 3502; checked against a local rule (a conversion
  right after a float load) with no disagreement. Costs measured: a conversion in a tight loop
  takes 0.75 ns instead of 0.52 (the float32 is widened first); four U57 runs of `qa.sh perf`
  alternating without and with the rewrite gave 32.9 and 43.8 fps without, 37.5 and 39.7 with
  (another session loaded the machine between runs; the spread between runs of one build is
  wider than any difference); rewriting the game's assemblies at load takes 2.4 s, so the
  images are kept in the player's cache folder (`oni-moono/conversions`, by the image's hash
  and the host build; pruned as §6 describes) and later starts read them. A Harmony transpiler sees the call where the
  IL had the conversion: no mod assembly in the catalog names an unchecked `OpCodes.Conv_*`
  field (`Conv_I4` and the rest), and none of our transpilers does. Not covered: our own UI packages and the
  engine's other code (compiled for .NET; `Mathf` aside), and an arm64 original (not measured;
  ours converts as the x86-64 one there too). `--check-types` loads a mod with conversions of
  floats, products, a generic result and a join of a float32 and a float64, and an integer's
  conversion, and compares them with the measured values.
- **D30 Order of directory listings.** On Linux and macOS, Unity's Mono hands out a folder's
  entries sorted by the bytes of their UTF-8 names (strcmp: Unicode code point order, so "B"
  before "_" before "a", "ﬀ" U+FB00 before "😀" U+1F600); CoreCLR hands them out in readdir order.
  Both class libraries enumerate with corefx's `FileSystemEnumerator` (Mono's
  `mcs/class/corlib/unix_build_corlib.dll.sources`), but Unity's `libmono-native` is built from
  its own `external/corefx-bugfix/src/Native/Unix/System.Native/pal_io.c`, whose
  `SystemNative_ReadDirR` reads the whole folder on the first call and `qsort`s it with strcmp
  (`CompareByName`); upstream corefx and .NET's `pal_io.c` do not sort, and the Linux and macOS
  `libmono-native` of the game import `qsort` and `strcmp`. A recursive listing walks breadth
  first in both (a queue of subfolders, each queued as its entry is read), so Mono's visits the
  subfolders in sorted order too. Measured in the original player (`tools/UnityProbe`,
  `PROBE_SCENARIO=dirorder`): every `Directory` and `DirectoryInfo` `Get*`/`Enumerate*` call,
  with and without patterns, recursive and with `EnumerationOptions`, sorted a folder created in
  another readdir order; an enumeration reads its folder on its first step (a file added after
  the call and before that step is listed, one added after it is not). On Windows both use
  `FindFirstFileEx` and the same corefx enumerator, so nothing differs there. True Tiles finds
  texture packs with `Directory.GetDirectories` and keeps packs of one Order in the order found:
  its settings list and the texture that won differed (True Tiles Material Pack's Aquatic,
  Prehistoric, Misc Tiles in the original; Misc Tiles first here). **Resolved in**
  `MonoDirectoryListing`, in `MonoConversions`' pass (D29) over the game's assemblies from
  `Managed/` (cached with it) and each mod's: every call of those methods (call, callvirt, and
  ldftn of `Directory`'s; a `DirectoryInfo` method's instance becomes the first parameter) calls
  the host's instead, which lists with .NET's own method (the same entries, paths and exceptions,
  thrown as eagerly) and reorders (`OniMoono.Engine.MonoDirectoryOrder`): a folder's results
  are read in full and sorted when first enumerated; a recursive one lists each folder alone (its
  `FileSystemEnumerable` reports the subfolders it would enter and does not), sorts its results,
  and queues its subfolders sorted, skipping one gone before its turn as .NET's walk does. A
  listing with CoreLib's own `MaxRecursionDepth` stays .NET's. Not covered: reflection calls,
  `FileSystemEnumerable` used directly, our own code, and a transpiler that looks for a listing
  call in game IL (no catalog mod names a listing method in a string). The game has 32 such
  calls (Assembly-CSharp 26, firstpass 2, Ionic.Zip 4). Cost: the sort, and on a recursive
  listing one list per folder: a folder of 200 files lists in 109 µs instead of 81 (GetFiles;
  EnumerateFiles 127 instead of 83), a tree of 21 folders and 600 files in 383 instead of 312.
  `--check-types` lists a mod's folders made in another
  order, recursively and through a delegate.
- **D31 MonoMod's helper file closed twice.** On Linux and macOS, Harmony's MonoMod writes its
  native exception helper to a temporary file on its first patch
  (`PosixNativeLibraryDrop.DropLibrary`: mkstemp, then, on CoreCLR,
  `new FileStream(fd, FileAccess.Write)`, which owns the descriptor and closes it when disposed,
  and then its own `close(fd)` once more). The second close fails harmlessly unless another
  thread opened a file in between and was given the same descriptor number: that file loses its
  descriptor. The host makes its first patches on another thread while the main thread opens the
  window, and a QA run's main thread failed to load an assembly
  (FileNotFoundException). Three threads
  opening and reading a file in a loop while the patches go in lost a descriptor (EBADF) in 15 of
  56 starts, each within 6 ms of the helper's last write; none did with the fix, in 40. Mono's
  own path closes the descriptor once, before reopening the file by name. **Resolved in** `MonoModHelperDrop`, in `MonoConversions`' pass (D29) over the game's
  0Harmony (cached with it) and any mod's copy of MonoMod: the FileStream is made with
  `ownsHandle: false`, so MonoMod's own close is the only one. `--check-types` drops the helper
  into a folder of its own and checks that no close failed.
- **D32 Nested types of the game a mod names that the game no longer has.** Mono resolves a
  TypeRef whose scope is another TypeRef in `mono_class_from_typeref_checked`
  (`mono/metadata/class.c`, `MONO_RESOLUTION_SCOPE_TYPEREF`; Unity's fork, branch
  `unity-6000.3-mbe`). When the enclosing class's nested types are loaded already
  (`nested_classes_inited`), it scans that list by name; finding none, its loop variable is left
  on the list's last class, and after the warning "TypeRef ResolutionScope not yet handled" it
  returns that class with no error. When they are not loaded yet, it scans the metadata, returns
  nothing, and the reference fails with a TypeLoadException, as on CoreCLR. The list is the
  NestedClass table's order (`mono_class_setup_nested_types`), and it is loaded only by
  enumerating the class's nested types (`Type.GetNestedTypes`/`GetNestedType`, a nested name
  parsed by `Type.GetType`, Mono's own lookup of an `A/B` name), so in general the result
  depends on what ran before the mod's code. The game's strings are the exception:
  `Global.Awake` calls `Localization.RegisterForTranslation(typeof(UI))` before it loads the
  mods, and its `LocString.CreateLocStringKeys` enumerates the nested types (public and not) of
  every class of the STRINGS namespace in Assembly-CSharp, recursively, in every language.
  U&F-Translate Fix names `STRINGS.ROOMS.CRITERIA.DECOR20`, gone from the game: the original logs
  the warning and binds it to CRITERIA's last nested class, POWERBUILDING (its 20-decor
  constraint reads "电力建筑"), and plays; CoreCLR threw, the mod's type initializer failed and
  the game quit while loading. Mosaic Tile, Marble Tile and Insulated Joint Plate name
  `TUNING.DUPLICANTSTATS.MOVEMENT`, whose class nothing has enumerated by then: they fail in the
  original too. **Resolved in**
  `MonoNestedTypeRefs`, before `MissingInterfaceMethods` as `ModAccess` loads a mod: each nested
  TypeRef of the mod into a class of that STRINGS tree (by the game file's metadata) whose name
  the class lacks is renamed to the class's last nested type in the NestedClass table, and
  references within it are looked up there, as Mono looks them up; a class with no nested types
  fails as on Mono. Every other missing nested type is left to fail, which is Mono's result
  unless something had enumerated its class first (not known when the mod loads; in the catalog's
  `out/ws`, `Artable+Stage`, `ElementLoader+ElementEntry`, `Navigator+PathProbeTask` and
  `DUPLICANTSTATS+MOVEMENT`, among others, are such references). Of the catalog's mods, 19
  current builds name a missing nested type of `STRINGS.ROOMS.CRITERIA` (most of them
  `REFRIGERATOR`, some `DECOR20` and `MESSTABLE`); all bind to POWERBUILDING, as on Mono. A mod that cannot be rewritten loads unchanged. `--check-types` loads a mod naming
  `CRITERIA.DECOR20` (bound to the last nested class, its `NAME` read), a type within it, a
  nested type CRITERIA has, and `DUPLICANTSTATS.MOVEMENT`.
- **D33 Patches of two copies of a library naming a generic type over their own types.** Harmony's
  MonoMod builds a patched method's replacement from the original's IL read with Cecil and turns
  each member it names back into reflection's (`ReflectionHelper._ResolveReflection`), through a
  cache keyed by the member's name and the assembly of its declaring type. For a member of a
  generic type, `IEnumerable<IOptionsEntry>.GetEnumerator`, that assembly is the generic
  type's (mscorlib): the type arguments' are left out, on both runtimes. Mods that merge their
  own copy of PLib have same-named types in different assemblies, and a replacement made from
  one copy was given members of another copy's instantiations, resolved before it. The cache
  holds what it resolves weakly: Mono's reflection objects stay alive in the domain's table, so
  there the second copy always gets the first's; CoreCLR's can be collected in between, so here
  it depends on whether a collection ran (a run of `plib-options-copies.yaml` logged the hits).
  Advanced Mopping by Type and Ultimate Power Tweaks each give their copy's
  `OptionsDialog.FillModOptions` a postfix, and a mod's options open through its own copy: the
  second replacement enumerates its own `ICollection<IOptionsEntry>` through the other copy's
  `IEnumerable<IOptionsEntry>`. A mod that patches the dialog of every loaded copy breaks every
  copy's but the first, as in issue #14 (Better Farming Effects and Tweaks', Mod Updater's and
  Advanced Batteries' dialogs, in `FillModOptions_Patch1`; the reporter's patching mod is not
  known). Mono finds an implementation anyway: for
  `IEnumerable<T>`, `ICollection<T>`, `IList<T>` and `IEnumerator<T>` (its "array special
  interfaces", `class-init.c`), `mono_class_interface_offset_with_variance` (`class.c`; Unity's
  fork, branch `unity-6000.3-mbe`) falls back to any instantiation of the same generic interface
  the object implements, so the call reaches `List<IOptionsEntry>`'s own enumerator and the
  dialog opens. CoreCLR's interface dispatch finds no implementation of the other instantiation
  and throws `EntryPointNotFoundException`. **Resolved in**
  `GenericMemberScopes`, a transpiler of `_ResolveReflection`: when a member's declaring type,
  or a type specification's element (an array of `List<IOptionsEntry>`), is built from a generic
  instantiation, the key also names the assembly and module of every type it is built from, so
  each copy's replacement gets its own types; other keys are left as they were. Where Mono's
  fallback ran the other copy's types (a `List<IOptionsEntry>` constructed in the replacement is
  of the other copy on Mono, and a generic interface outside those four fails there, "doesn't
  implement interface"), ours runs the replacement's own. `--check-types` patches two emitted
  copies' methods that enumerate a collection of their own interface, construct a list of it and
  name an array of such lists, and calls the second copy's; `tests/e2e/plib-options-copies.yaml`
  opens the two mods' options dialogs and two others'.
- **D34 Patches of methods code compiled before had inlined.** CoreCLR's JIT inlines small
  methods into the code it compiles at tier 1, and virtual ones it devirtualizes (by the
  receiver's exact type, or behind a check of the type tiered PGO saw). A patch marks its method
  not to be inlined from then on (D13), but code compiled before keeps the old body, so a patch
  made while the game runs never ran from there. A prefix on `Brain.UpdateBrain` added a minute
  into the early-base colony ran 0 times in a minute: the brain groups' loop, and
  `BrainScheduler.RenderEveryTick` around it, had tiered up with it inlined. The original ran it
  10,482 times, 3.00 per brain group update. Mono inlines only methods of under 20 bytes of IL
  without exception clauses, and a virtual one only if it is final
  (`mono_method_check_inlining`, `INLINE_LENGTH_LIMIT`; Unity's fork, branch
  `unity-6000.3-mbe`), so there a late patch reaches every call but those to the smallest
  methods. Mods rarely patch late: of the 2821 Workshop mods in onimaxxing's decompile cache,
  about 11 make a first patch after the game world exists, and the target of two of them is a
  small method a hot caller inlines (Resource Calculator patches
  `KInputController.UpdateScrollStates`, 44 bytes, which `KInputController.Update` calls every
  frame from boot, on the first `Game.OnSpawn`; Interstellar patches
  `DebugHandler.get_NotificationsDisabled` while it builds new worlds). PLib's stages that can
  run after a colony (`InMainMenu`, `OnStartGame`, `OnEndGame`) apply no patch in any of them.
  Test tools patch late as well (E2eDriver's `seed` and `count`, PerfProbe). **Resolved in**
  `PatchInliners` and `PatchDependents`: Harmony's MonoMod hands the JIT a wrapper of its
  `ICorJitInfo` (managed JIT hook), and the host replaces the wrapper's `reportInliningDecision`
  slot, so it records, for each method compiled, the methods its code inlined, from the JIT's own
  decisions (no IL is read). The first time a method is patched, the code recorded as inlining it
  is rebuilt: a Harmony replacement with its patches (as D21 rebuilds one), and a method of the
  game or a mod as a copy, a Harmony replacement without patches built from its own IL, which
  calls the patched method. The copy is marked not to be inlined, as a patched method is, and
  Harmony replaces it when the method itself is patched. A compile that was under way when a patch
  went in is rebuilt once it has finished. Not covered (logged): type initializers, shared generic
  code (its MethodBase is over `__Canon`), Harmony's and the host's own methods; ReadyToRun code,
  the BCL's precompiled methods, which inline one another without the JIT (a patch of a BCL
  method misses those calls at any time); and macOS, where MonoMod hooks the JIT natively and
  hands it no wrapper. Cost: none measured. The record is made at compile time only: U57 reached
  the main menu in 8.6 and 8.4 s with it, 8.5 and 8.3 s without, and four `qa.sh perf` runs
  alternating with and without gave 30.1 and 39.3 fps with it, 27.4 and 36.1 without (other
  sessions loaded the machine; the spread between pairs is wider than any difference). Nothing
  patches late there, so no copy is made. The late prefix on `Brain.UpdateBrain` found 3 of the
  9677 methods recorded in 1.5 ms. A copy runs as any Harmony replacement does (optimized at
  once, without tiered PGO), and only after a late patch of a method it inlined. `--check-types` runs two loops compiled optimized at once, one
  inlining a static method, the other a sealed class's override through a small method compiled
  only inlined, patches both methods, and checks that the prefixes run, and that a later patch of
  a loop replaces its copy; `tests/e2e/late-patch.yaml` counts the late prefix on
  `Brain.UpdateBrain` against the brain groups' updates.
  **Live frames.** A rebuild serves later calls only: a frame already running keeps the code it
  started in. Mods patch the game while the mod loader runs: each mod's `UserMod2.OnLoad` from
  `KMod.DLLLoader.LoadDLLs`, in `KMod.Manager.Load`'s loop over the mods, and `OnAllModsLoaded` in
  its loop after, all under `Global.Awake`. With the default tiering those frames run at tier 0,
  which inlines nothing. With tiering off (`DOTNET_TieredCompilation=0`), or once a loop goes to
  on-stack replacement (a thousand iterations by default: about a thousand mods in one
  `Manager.Load`, or `Global.Awake`'s loop over its forced atlases' sprites), they run optimized
  code compiled before any mod loaded. There `Manager.Load` had inlined `Mod.PostLoad` (37 bytes
  of IL), which PLib patches from Fast Track's `OnLoad`: the copy of `Manager.Load` was made
  ("KMod.Manager.Load copied"), but the running call kept the inlined body, so PLib's start-up hook
  and its later stages never ran, and Fast Track threw "At least one object must implement
  IComparable" (its `DescriptorSorter.Instance` null) and a NullReferenceException in
  `PropertyTextureUpdater`, found in issue #52's hunt with forced on-stack replacement. **Resolved
  in** `ModLoaderInlining`: before any game code is compiled, the host marks not to be inlined
  (MonoMod's `TryDisableInlining`, as for a patched method) the methods those frames call after a
  mod's code may have run: in `Manager.Load`, `Mod.IsEnabledForActiveDlc`, `Mod.Load`,
  `Mod.PostLoad`, `Mod.loaded_content`'s getter, `Mod.available_content`'s, `Mod.title`'s,
  `Mod.SetCrashed` and `Manager.Save`; in `Mod.Load`, `loaded_content`'s setter; in `DLLLoader`'s
  loops, `UserMod2.OnLoad` and `OnAllModsLoaded` (the base methods); and in `Global.Awake` after
  `Manager.Load(Content.DLL)`, `Manager.Load`, `KSerialization.Manager.Initialize`,
  `Global.InitializeGlobalInput`, `InitializeGlobalSound`, `InitializeGlobalAnimation`,
  `Localization.Initialize`, `KMod.Local`'s constructor, `Global.RestoreLegacyMetricsSetting`,
  `TestDataLocations`, `OnGetUserIdKey`, `KleiAccount.AuthenticateUser`,
  `KleiItems.LoadInventoryCache`, `WorldGen.LoadSettings` and
  `ListenForLoadSettingsErrorRoutine` (U59 744825 and U60 761654 alike). Each is called once per
  mod or once per start; the same methods run in the same order, as at tier 0. Not covered: the
  general-purpose methods those frames call too (`Debug`'s logging, the BCL's lists and
  enumerators, Harmony's own methods, `GlobalResources.Instance`, `DistributionPlatform`'s
  accessors), which stay inlinable for the rest of the game; `DLLLoader.LoadDLLs`'s lambda
  filtering the patched methods (called through a delegate); any other frame running when a
  patch goes in (a mod patching from a game callback, as D34's late patches above, reaches the
  frames after it but not the one under way); and mods' own frames. Mono inlines methods of
  under 20 bytes of IL, so in the original a patch made from `OnLoad` of the smallest of these
  (`Global.TestDataLocations`, 1 byte) misses `Global.Awake` too. Cost: none measured. Marking
  them takes about 2 ms, on the host patches' thread while the window opens; U59 with
  Fast Track and Better Info Cards reached the main menu in 17.6, 16.3, 16.9 and 17.5 s with
  the marks, 17.6, 18.1, 19.3 and 18.0 s without (second launches, alternated on a Linux lane;
  the spread is wider than any difference). `--check-types` checks that every one is found and marked, and runs a
  loop compiled optimized at once whose hook patches the small method it calls next: the
  prefix runs from the running loop on every later call when the method is marked, and on none
  when it is not; `tests/e2e/issue-52-fast-track-no-tiering.yaml` loads a colony with Fast Track
  with tiering off and checks that PLib's later stage made Fast Track's `DescriptorSorter`.
  **Tier-up timing.** The runtime counts a tier-0 method's calls only after a call-counting
  delay, 100 ms by default, which every new tier-0 compile starts again; during a load the JIT
  never idles that long, so nothing tiers up and the colony's first big pass
  (`World.UpdateCellInfo`) runs tier-0 code. `OniMoono.Host.csproj` sets
  `System.Runtime.TieredCompilation.CallCountingDelayMs` to 0 in the runtimeconfig, so a method
  goes to tier 1 from its 30th call (the load 5 to 7 s shorter, its slow frame 3 to 5 times
  faster: [research/tiered-compilation.md](research/tiered-compilation.md)). A
  `DOTNET_TC_CallCountingDelayMs` in the environment (hexadecimal) still wins, and the log's
  `tiering:` line names the delay in effect. Exactness: methods reach tier 1 sooner, some while
  mods load; frames already running keep their code (Live frames above), a late patch
  of a method inlined into tier-1 code takes the copy path above, and tier-1 tail calls are D41's.
  `--check-types`, `late-patch`, the `issue-52-*` specs that run on U60 and ten Harmony-heavy
  mod specs pass with it.
- **D35 Strings of fields and events.** Mono prints a field as its type's full name and its name
  (`RuntimeFieldInfo.ToString`, `String.Format("{0} {1}", FieldType, name)`), an event likewise
  (`RuntimeEventInfo.ToString`, `EventHandlerType + " " + Name`; Unity's fork, branch
  `unity-6000.3-mbe`). CoreCLR prints the type's short name when it is a primitive or a nested
  type, or an array or pointer of one (`Type.FormatTypeName`): `Int32 NO_LIGHT` where Mono prints
  `System.Int32 NO_LIGHT`. Harmony transpilers find the instructions they change by comparing
  `operand.ToString()` with Mono's string. Darkness Not Excluded Relit's patch of
  `Workable.GetEfficiencyMultiplier` (Lit Workspace) looks for `System.Int32 NO_LIGHT`: in the
  original it matches; here it matched nothing, the mod logged an error and the game quit at
  start-up. Methods, constructors, properties, parameters and locals print alike on both
  runtimes. Of the Workshop builds in `out/ws`, three hold such a string: that mod and both builds
  of Delivery Temperature Limit (`int` fields in its transpilers of fetch and status-item code).
  **Resolved in** `MonoMemberStrings`: prefixes on CoreLib's `RuntimeFieldInfo.ToString` and
  `RuntimeEventInfo.ToString` print them as Mono does, for the whole process as on Mono; an event
  without an add method still throws as CoreCLR's does. CoreCLR caches a field's string and
  Mono does not; neither does ours. `--check-types` prints fields of a primitive, a nested type,
  an array, a constant and an event of a nested delegate, and transpiles a method by the field's
  Mono string.
- **D36 Log size.** Unity's `Player.log` has no cap, and a mod throwing on every frame filled one
  player's log to 2 GB (issue #15). Kept on purpose: the engine's log (`CappedLogFile`) keeps its
  first 20 MB as written and, past them, only the last 20 MB or so, behind a banner of dashes
  saying how many bytes were cut there; the file stays under about 60 MB. A single line keeps
  its first 64 KB and a marker saying how many characters were left out, as a mod's 308 MB save
  string, logged whole by the game, hung the main thread (crash-repo #2). `ONI_LOG_FULL=1`
  turns both caps off.
- **D75 Repeated log lines.** Unity's `Player.log` writes every message. A colony with 8,000+
  critters had the game log the same warning 5,549 times in a row (issue #209). Kept on
  purpose: the engine's log (`LogFold`) folds a run of the same message, compared without the
  game's timestamp, into its first copy and one line such as `[06:44:46.548] (previous line
  repeated 5,548 more times since 06:44:44.000)`, stamped with the last repeat's time. Only
  consecutive messages fold, so the order of events is kept; a message with its stack trace
  folds whole. The count is written when another message or a piece of a line comes, after a
  second without a repeat (at least once a minute in a longer run), and when the log closes.
  A native crash can lose the count of the last second's repeats: the watcher writes its
  record without the game. The log callbacks and `ONI_LOG_ERRORS` still get every message.
  `ONI_LOG_FULL=1` turns folding off.
- **D76 A mod's string hashes.** Mono's `string.GetHashCode` gives a string the same hash in
  every process; CoreCLR's is randomized per process (D3). ONI Together (3630759126) sends
  string hashes between players as identities: a sync component's id is the hash of its type's
  full name, its fields' and RPCs' ids the hashes of their names, and some network ids the hash
  of a fixed name. Each Moono player had its own values, so a client dropped every position
  update from the host and its Duplicants stood still, whether the other player was Moono or the
  original. **Resolved by a rewrite:** a mod's calls of GetHashCode that may hash a string
  (`callvirt Object::GetHashCode` without `constrained.`, as C# compiles `s.GetHashCode()`, and
  `String::GetHashCode`) call `MonoStringHashes` as the mod loads, in MonoConversions' pass. A
  string gets Mono's hash (`MonoStringHash`); any other object its own `GetHashCode`, and a null
  receiver still throws. A base call (`call Object::GetHashCode`) and a `constrained.` call keep
  the runtime's. Hashes through `EqualityComparer<string>`, `StringComparer` or a dictionary
  stay .NET's: they stay in the process. The game's assemblies are not rewritten (D3).
  `--check-types` checks a string's hash against the original player's.
- **D37 Exception strings with inner exceptions.** Mono's `Exception.ToString` continues the
  outer message on its line: `Outer: message ---> Inner: message`, then the inner frames.
  .NET's starts ` ---> Inner: message` on a line of its own. A mod that logs
  `"…: " + exception` writes one line in the original's log where ours has two (Reversible
  Heater Clones logs so the two patches that fail in both players). Kept: it is log text, and
  the frames below it differ between the runtimes anyway (Mono's `[0x…] in <mvid>:0`). The
  test tools' log signatures (`qa-tools.py`) join such a line onto the one before it, so the
  two players' logs give the same signature; the load sweep had counted the second line as an
  error only ours logged.
- **D38 Patches of a generic class's code shared over a value type argument.** CoreCLR shares a
  generic class's code among the instantiations whose type arguments differ only in reference
  types, also when other arguments are value types: every state machine's
  `StateMachine<…>.Parameter<float>.Set` runs one body, `Parameter<__Canon, __Canon, __Canon,
  __Canon, float>.Set`. Mono's JIT shares code only when every type argument is a reference type
  (`mono_method_is_generic_sharable_full`, `mini-generic-sharing.c`: partial sharing, over
  primitive and enum arguments, is for full AOT or the `partial-sharing` debug option; Unity's
  fork, branch `unity-6000.3-mbe`), so there each such instantiation has code of its own, and a
  Harmony patch of one runs for that one alone. Harmony builds the replacement for the
  instantiation patched, with that instantiation's types where the shared code looks them up in
  the object's own; detoured onto the shared code, it ran for every other instantiation, whose
  objects fail its casts. Critter Condo Save Fix prefixes the critter condo monitor's
  `Parameter<float>.Set`: every state machine's float parameter then threw InvalidCastException
  (`Context[FetchChore+States,…]` to `Context[CritterCondoInteractMontior,…]`), and loading a save
  failed (issue #16, from `Rottable.Instance`'s constructor). The original loads it.
  **Resolved in** `SharedInstantiations`, a prefix of Harmony's `PatchTools.DetourMethod`: the
  shared code of an instance method of a class instantiated over a value type and a type it
  shares code over is detoured to a dispatcher. An object of the patched instantiation (or of a
  class derived from it) runs its replacement; one of another instantiation runs that
  instantiation's replacement when Harmony patched it too, else a copy of its own IL, made the
  first time it is called (as D34 makes a copy, which D34 rebuilds when a method it inlined is
  patched later). The dispatcher takes `this` as an object: typed as the instantiation, the JIT
  takes the type check for granted. A struct's method, a static method and a generic method take
  their instantiation as a hidden argument, which a dispatcher cannot read: they are left as
  they were, logged. Instantiations over reference types only share code on both runtimes (D18)
  and are left as they were. A call through the dispatcher costs a type check and an indirect
  tail call, and for an instantiation other than the patched one a lookup of the object's type.
  Cost at load: none measured. U57 patches no such method (PerfProbe is its only mod), and the
  prefix looks once at each patched method's type arguments; in alternating runs, while other
  sessions ran 2 to 6 players, U57 reached the main menu in 20.1, 16.7, 20.0 and 19.9 s with it,
  16.6, 15.6, 22.1, 21.2 and 17.9 s without, and loaded in 44.9, 35.6, 40.0 and 39.9 s with it,
  37.0, 25.5, 40.1, 44.4 and 46.8 s without. `--check-types` patches an emitted
  `Outer<string>.Param<float>.Set`, which casts its object to `Ctx<A, V>`, calls it for string, a
  class derived from it, Version and Uri past tier-up, then patches Uri's too;
  `tests/e2e/mods/3773818206-critter-condo-save-fix.yaml` tames a hatch that used a condo,
  saves, loads the save through the Load screen and reads how long its monitor waits.
- **D39 Order of fields and properties.** Mono lists a type's fields and properties class by
  class from the type to its bases, each class's in its metadata order
  (`ves_icall_RuntimeType_GetFields_native` and `GetPropertiesByName_native`, `icall.c`, over
  `mono_class_get_fields_lazy` and `mono_class_get_properties`; Unity's fork, branch
  `unity-6000.3-mbe`). CoreCLR walks the classes in the same order, but lists a class's instance
  fields, then its static fields, then its constants (`RuntimeTypeCache.PopulateFields`). And on
  CoreCLR only, Harmony's MonoMod sorts the cached field and property lists of each type that the
  IL of a method it patches names by metadata token (`ReflectionHelper.FixReflectionCache`, from
  `MethodBodyReader` and `DynamicMethodDefinition`; on Mono it finds no such cache and does
  nothing), across classes and assemblies, so a base class's members can come first, depending on
  what has been patched. Measured in both players (tools/UnityProbe,
  `PROBE_SCENARIO=memberorder`, at the main menu with OniMcp and E2eDriver loaded): of the
  game's 20,700 types (Assembly-CSharp and firstpass), GetFields with every flag listed the same
  fields in another order for 789 (732 within a class, 57 across classes), GetFields of instance
  fields for 114 and GetProperties for 50 (both across classes). Methods, events,
  nested types and constructors come in the same order (for the game's classes; System.Object's
  methods are each class library's). The order matters where the game numbers or creates things
  in it. `StateMachine.CreateStates` numbers a state machine's parameters in its fields' order:
  with Critter Condo Save Fix, whose patch of `CritterCondoInteractMontior.FindCondoTarget` names
  the monitor's fields, its parameters were masterTarget and remainingSecondsForEffect here and
  the other way round in the original. Saves match parameters by name, so they load either way;
  the order they are written in, and a mod reading a parameter by position, differed. Without
  mods, the 216 state machines of the early-base colony number theirs as the original does.
  `MyAttributeManager` finds or adds, and then spawns, the components of a component's `MyCmpAdd`,
  `MyCmpGet` and `MyCmpReq` fields in the fields' order, keeping the first field of a name: with
  only the host's and the test mods' patches, Navigator, SuitLocker and HighEnergyParticle had
  their StateMachineController (their base class's field) found and spawned before their own
  components. KSerialization (one class at a time, instance fields), Db's
  `ResourceSet.ResolveReferences` (by name) and GameComps (one class's static fields) come out
  alike. **Resolved in** `MonoReflectionOrder`: postfixes on CoreLib's
  `RuntimeType.GetFields(BindingFlags)` and `GetProperties(BindingFlags)` reorder each result
  (`OniMoono.Engine.MonoMemberOrder`): class by class from the type to its bases, each class's by
  metadata token; a result already in that order is left as it is. That is for the whole
  process, as on Mono, and covers the overloads that call them (`GetFields()`,
  `TypeInfo.DeclaredFields`, `FindMembers`). The members stay CoreCLR's: where the class libraries
  differ (System.Delegate's properties, the engine's classes' private fields), so do the lists.
  MonoMod's sort is left alone. Not covered: `GetMembers` and `GetMember` (no game code calls
  them). Kept: `GetInterfaces` (Mono walks a hash table of interfaces keyed by type token,
  CoreCLR its interface map; 1981 game types differ) and custom attributes (CoreCLR returns
  pseudo-attributes such as `[Serializable]` first, Mono last; 1432 types), which the game looks
  up by type, never by position. Cost: none measured. Starting, loading U57 (56 s while other
  sessions ran four players) and playing 10 s made 276,000 calls, which spent 20 ms in the
  postfixes all told (timed in them). A list in order is checked and left; one MonoMod sorted is
  sorted again on each call: GetFields of 130 instance fields over five classes takes 2.4 µs
  instead of 0.8. `--check-types` patches a method of a class whose fields and
  properties, and its base's, interleave instance, static and constant ones, and lists them;
  `MonoMemberOrderTests` sorts the probe's types as the original lists them.
- **D40 Methods naming a type its assembly no longer has.** A mod built for an older game names
  types the game has since renamed or removed: Endless Science fix's progress-bar prefix calls
  `Worker Workable.get_worker()`, and `Worker` became `WorkerBase`. Both runtimes fail such a
  method as a whole when it is compiled, at every call, before any of it runs, but report it
  differently (measured in both players with `tools/UnityProbe`, `PROBE_SCENARIO=missingtypes`,
  a library built with a type and run without it). Mono throws a TypeLoadException from the
  caller's frame, the failing method having none in the trace. Its message depends on where the
  JIT meets the type (`mini/method-to-ir.c`; Unity's fork, branch `unity-6000.3-mbe`): where it
  keeps the resolution's error, "Could not resolve type with token 01000071 from typeref
  (expected class 'Worker' in assembly 'Assembly-CSharp, Version=0.0.0.0, Culture=neutral,
  PublicKeyToken=null')" (`mono_class_from_typeref_checked`, `metadata/class.c`): exception
  clauses and locals, read first with the method's header, then calls, newobj, ldftn and jmp on
  a member reference or a generic method's arguments, ldtoken and calli; where it drops it
  (`CHECK_TYPELOAD`), "Failure has occurred while loading a type.": the type operands (castclass,
  isinst, newarr, box and the rest), fields, and a call to the mod's own method whose signature
  names the type. The first such place in IL order decides. CoreCLR's trace starts at the
  failing method, and it says "Method not found: 'Worker Workable.get_worker()'.", "Field not
  found: …" or "Could not load type 'Worker' from assembly …"; a call to the mod's own method
  with such a signature fails in the method called, after the caller has run. Endless Science fix
  fails in both players when a Duplicant starts its work, but ours logged a signature the
  original lacks. **Resolved in** `MonoMissingTypes`, after `MonoNestedTypeRefs` as `ModAccess`
  loads a mod: each method that names, in that order, a top-level type missing from an assembly
  already loaded whose types both players share (a mod's, or the game's own from `Managed/`,
  not Mono's class libraries; of Unity's engine and packages, which ours replace, a type that
  both ours and Unity's copy in `Managed/` lack: Delivery Temperature Limit's copy of PLib names
  `TMPro.FaceInfo`, which TextMeshPro no longer has) gets the body Mono's compilation
  gives it, throwing Mono's exception with the token of the mod's file, and is hidden from stack
  traces (`StackTraceHidden`), so the trace starts at its caller as Mono's does. A caller whose
  call is its last loses its frame to the JIT's tail call (D41): Transit Tube Overlay's overlay
  mode on U60, called last by `OverlayScreen.LateUpdate`, logged each frame a trace with no
  frame of the game's, where the original's names `OverlayScreen.LateUpdate`, and an `[engine]
  engine fault` line, as the trace held the engine's frames alone. So an exception a script's
  message (Update, LateUpdate and the others) lets out names that message after its own frames
  when they lack it (`LogTraces.FromMessage`, at the offset of the message's call right before
  its `ret`), and a hidden frame outside the engine and the class libraries counts as a
  script's, so such an exception is no engine fault. A tail call deeper in the script's code
  still takes its frame. Members missing from a type that exists are D42's. Types the original's copy of an engine or class
  library has and ours lacks are D58's. Not covered: missing nested types (D32 binds
  some of them), and assemblies not loaded yet when the mod loads; a method whose own signature
  names a missing type fails in its callers only. A mod that cannot be rewritten loads unchanged.
  `--check-types` loads a mod whose method calls a game method by a missing return type behind a
  branch not taken, one whose isinst names the missing type, and one constructing
  `TMPro.FaceInfo`.
- **D41 The calling assembly of a patch method.** Harmony calls a mod's prefixes, postfixes and
  finalizers from the replacement it builds for the patched method, a dynamic method owned by
  MonoMod's `DynamicMethodDefinition` (in 0Harmony). Mono's `Assembly.GetCallingAssembly` walks
  past wrapper frames, dynamic methods among them, and past CoreLib's `System.Reflection`
  (`get_caller_no_reflection`, `metadata/icall.c`; Unity's fork, branch `unity-6000.3-mbe`), so a
  patch method that asks is told the assembly of the code that called the patched method.
  Measured in the original player (tools/UnityProbe, `PROBE_SCENARIO=callingasm`: patched
  members of the probe called from an emitted assembly): prefixes and postfixes of a method and
  of constructors, one of them called from the other's replacement and one through
  `MethodInfo.Invoke`, name the caller's assembly; through `Activator.CreateInstance`, mscorlib.
  CoreCLR stops at the replacement and names 0Harmony, unless the JIT made the call to the patch
  method a tail call (a postfix last in a replacement that returns nothing), which leaves no
  replacement frame. Mod Origin Info's postfixes on the constructors of `ComplexRecipe`,
  `GeyserType` and `Spice` look up the mod by that assembly: in the early-base colony with Smol
  Generators and Roller Snakes Reborn they recorded no modded recipe, where the original records
  6, and 17 modded things where it records 23. **Resolved in** `MonoCallingAssembly`: a postfix
  on CoreLib's `GetCallingAssembly`, for the whole process as on Mono, walks the stack as Mono
  does whenever CoreCLR's answer is 0Harmony (the owner of every replacement): past the asking
  method, the first frame that is neither a dynamic method nor in CoreLib's `System.Reflection`,
  nor CoreLib's `RuntimeMethodHandle`, whose `InvokeMethod` calls a method invoked by reflection
  where Mono's runtime-invoke wrapper does (the probe's first `MethodInfo.Invoke` in our player).
  The probe then reports as the original does in every case but the one below.
  `GetExecutingAssembly` names the patch method's assembly on both runtimes (D19 keeps its
  frame), and `new StackTrace()` lists the replacement's frame on both (D23). Not covered: a call
  in a patched method's own body, which runs in the replacement: Mono names 0Harmony there (the
  owner's assembly, measured), ours the caller's; dynamic methods owned elsewhere (a mod's own),
  which Mono walks past too; a caller whose call is a tail call. Once a method is optimized
  (tier 1, or with tiered compilation off), CoreCLR's JIT makes a call right before `ret` a
  tail call, so the caller's frame is gone and its own caller is named, with or without Harmony
  (`--check-types` named the host for `call Who; ret` and for `callvirt Invoke; ret` once they
  tiered up, `DOTNET_TieredPGO=0` or `DOTNET_TieredCompilation=0`). Mono keeps that frame (the
  probe's `CallWho` has that shape). Cost: none measured. With the postfix, a call to a method returning
  `GetCallingAssembly()` takes 400 ns, as without it (release build); the walk, made only for
  Harmony's replacements and 0Harmony's own calls, 9 to 15 µs at 25 frames. `--check-types`
  patches an emitted game's two constructors, one calling the other, and a method, and calls
  them from a third assembly, directly and through reflection, past tier-up, from callers that
  use each result after the call, so none of their calls is a tail call;
  `tests/e2e/mods/3757075889-mod-origin-info.yaml` compares the mod's records with the
  original's.
- **D42 Methods naming a member its type no longer has.** A mod built for an older game calls
  methods or reads fields the game has since removed or retyped: Trapdoors & Floor Hatches' OnSpawn
  calls `SimMessages.SetCellProperties(int, byte)`. As for a missing type (D40), both runtimes fail
  the method naming it as a whole when it is compiled, but word it differently. Mono keeps the
  member lookup's error (`CHECK_CFG_ERROR` in `mini/method-to-ir.c`; Unity's fork, branch
  `unity-6000.3-mbe`) and throws it from the caller's frame: "Method not found: void
  .SimMessages.SetCellProperties(int,byte)" (`mono_error_set_method_missing`,
  `metadata/exception.c`): the return type, the class's namespace, '.' (also when the namespace is
  empty, so a nested class is ".Inner"), its name ("Box`1" for a generic one), '.', the method's
  name, "<!0,…>" for a generic method, and the parameters joined by ',', each as
  `mono_type_get_desc` writes it (`metadata/debug-helpers.c`: int, byte, single, string, int&,
  string[,], `System.Collections.Generic.Dictionary`2<string, int[]>`, Outer/Inner, !0 for a type
  parameter, !!0 for a method's). A field: "Field not found: int .GlobalKeeper.Field Due to: Could
  not find field in class" (`field_from_memberref`, `metadata/loader.c`), a field of the same name
  but another type included. Measured in the original player (`tools/UnityProbe`,
  `PROBE_SCENARIO=missingmembers`: 30 cases, among them static, instance and virtual methods, a
  constructor, a property, a changed parameter type, generic types and methods, nested types,
  by-ref and array parameters and fields; the first missing type or member in IL order decides,
  as in D40). CoreCLR says "Method not found: 'Void SimMessages.SetCellProperties(Int32,
  Byte)'." from the failing method's own frame. The game logs the exception as
  `KMonoBehaviour.Spawn` catches it, with `DebugUtil.LogExceptionCallstack(…, e.ToString(), e)`:
  the message and the exception's frames. On Mono the failing method has no frame, so the trace
  is `at KMonoBehaviour.Spawn ()` alone; ours started with `LadderHatch.OnSpawn()`, which made the
  log signature (message and first frame past the runtime's) one the original lacks.
  **Resolved in** `MonoMissingMembers`, in `MonoMissingTypes`' pass as a mod loads: each member
  reference whose type exists in an assembly the same in both players (D40), but has no member of
  that name and signature in it or its bases (a constructor in the type alone; an interface's
  methods in the interfaces it extends, then System.Object), looked up with reflection over the
  types loaded here, gets Mono's message, and each method naming one gets the body Mono's
  compilation gives it: it throws MissingMethodException or MissingFieldException with that
  message, hidden from stack traces. The engine's Unity-format trace of a logged exception
  (`LogTraces`) now leaves hidden frames out too, as `Exception.StackTrace` does. The probe then
  reports as the original does, but for the trace's format (CoreCLR's "   at A.B()", which the
  log signatures already treat alike). A member of Unity's engine and packages or of the class
  libraries that the original's copy has and ours lacks is D58's; one both lack fails as here.
  Not covered: member references whose signature names a type not resolvable when the mod loads
  (the mod's own, another mod's not loaded yet: they fail as CoreCLR fails them), vararg and function-pointer signatures. A generic argument tagged
  `valuetype` for a class is another type on Mono (D57): a reference naming one is missing. A
  member the lookup finds
  is one the runtime binds: across the 2,119 Workshop mods in `out/ws` (2,890 assemblies, 2.2
  million member references), none of the 2,089 references the lookup reports missing resolved on
  CoreCLR (`Module.ResolveMember`), and those CoreCLR could not resolve that it passed over name
  Unity's or the class libraries' members or a missing type (D40). Cost: the lookup over those
  assemblies took 3.4 s, 1.2 ms an assembly (release build); it reads metadata, and Cecil reads
  only a mod that names a missing type or member.
  `--check-types` loads a mod calling `SimMessages.SetCellProperties(int, byte)` behind a branch
  not taken, a generic game type's instance method by a by-ref array of its parameter, a generic
  method and a nested type's field the game lacks, and two members it has (one on a base class).
- **D43 A join reached with values on the stack from one side only.** ECMA-335 requires every
  path into an instruction to bring the same stack depth; CoreCLR's JIT refuses a method where
  one does not (InvalidProgramException when Harmony applies the patch). Mono's JIT checks only
  the paths that bring values: a block left with an empty stack hands its successors nothing
  (`handle_stack_args` in `mini/method-to-ir.c` returns at once for no values), so a join that
  one path reaches with values and another with none compiles, and the code after it, valid with
  the empty stack, never takes them. Transpilers that insert a test branching back with the
  tested value still on the stack produce such methods: Fixes and Tweaks' patch of
  `Timelapser.SetPostionAndOrtho` jumps to its `foreach`'s head with a `BuildingComplete` left
  over, and the mod failed to load (it loads in the original). **Resolved by a patch** of the
  game's Harmony (`TranspiledStackJoins`, run before D17's pass on the same
  `CodeTranspiler.GetResult`): where the stack depths of the instructions its transpilers produce
  disagree only so, each path bringing values to a join reached with an empty stack elsewhere
  pops them on its way (before an unconditional branch, after the instruction falling through,
  or in a trampoline for a conditional branch). A method whose depths differ otherwise (two
  non-empty depths, a switch, code after the join taking the values) is left as it was, and
  each change is logged. `--check-types` transpiles a `foreach` so and runs it.
  Mono's leniency is narrower than the pass's. `handle_stack_args` keeps the depth the first
  path to bring values sets, so when that path comes first the values flow on past the join,
  and a `ret` they reach fails (`if (sp != stack_start) UNVERIFIED` in `MONO_CEE_RET`); only a
  `leave` empties the stack on the way. The pass evens such methods too, so they load in ours
  where the original refuses them. Better Info Cards [AI FIX] (3843914778) is one: its
  transpiler leaves a `KSelectable` on the stack before `GetComponent<PrimaryElement>()` in
  `SelectToolHoverTextCard.UpdateHoverElements`. In U59 the loop body walked the status items
  with two `foreach` loops, whose `leave` dropped it each pass. U60 made them indexed `for`
  loops over `StatusItemGroup`, so the value now reaches the method's final `ret` and the
  original refuses the patch at start (measured: InvalidProgramException "IL_227b: ret", the mod
  disabled and the game exiting). Ours pops it before the loop's increment and, through D17's
  try-entry pass, before a try block, and the mod loads and draws its cards.
- **D44 Nested types named with '/'.** Mono's lookup of a class by name takes '/' between a
  nested type and its outer type as well as '+' (`metadata/class.c`: the name is split at its
  first '/', and `return_nested_in` follows the rest one '/' at a time), so
  `Assembly.GetType("Outer/Inner")` finds `Outer+Inner`, as ILDasm and Cecil spell it. CoreCLR's
  type name parser takes '+' only and returns null: Delivery Temperature Limit looks up
  `FetchAreaChore/StatesInstance/<>c__DisplayClass17_0` to patch a lambda of the game's, logged
  an error the game reports with its error dialog, and the game quit (it loads in the original).
  **Resolved in** `MonoNestedTypeNames`: a prefix of CoreLib's
  `RuntimeAssembly.GetType(string, bool, bool)`, which every `Assembly.GetType` overload calls,
  spells a '/' as '+' (no CLR type name holds one otherwise). `Type.GetType` is left as it is.
  `--check-types` finds a nested type of a nested type so, ignoring case too, and a missing one
  as before.
- **D45 References to an assembly another mod loaded.** Measured in the original player with
  UnityProbe's binding probe (`AssemblyBinding.cs`, mods built by `tools/UnityProbe/Binding`),
  read with Mono's `metadata/assembly.c` and `appdomain.c` (Unity's fork, branch
  `unity-6000.3-mbe`). A mod's reference binds first to an assembly already loaded, searched in
  load order (`mono_domain_assembly_search`): without a strong name, the first loaded under its
  simple name, ignoring case, whatever the versions (PLib 4.8.1 references bind to another mod's
  PLib 4.22, as D15 has it); with one, the first of the same identity (version and key). Then the
  requesting mod's folder, whose file is taken whatever its version. Then AppDomain's
  AssemblyResolve, whose first handler is one Unity's player registers (UnityEngine's
  `ClassLibraryInitializer`): it loads the simple name, so a strong-named reference to another
  version or key binds to the first assembly loaded under that name too, and failing that the
  event is raised again with the simple name and no requesting assembly, before the other
  handlers see the full name. KMod's `Assembly.LoadFrom` of a strong-named file gives the
  loaded assembly of its identity, and a file of another version of it loads beside it
  (`GetAssemblies` lists both; a reference of that version binds to it); a mod's own
  `Assembly.LoadFrom` behaves as KMod's; `Assembly.Load(byte[])` always loads a new copy, as in
  CoreCLR. CoreCLR fails strong-named references to other versions than the one loaded, refuses
  a second file of a loaded name (KMod then drops the mod, even for a copy of the same version
  but another build), and raises AssemblyResolve once. **Resolved in** `ModAccess`: references
  bind as above (the default context's Resolving event, then an AssemblyResolve handler
  registered before any mod's, which takes the folder, the simple name and then raises the
  event again through `AssemblyLoadContext.OnAssemblyResolve`); a strong-named file of another
  identity loads in a context of its own; a prefix of `Assembly.LoadFrom(string)` gives a mod's
  own loads what KMod's get. Not covered: a strong-named reference whose other version sits in
  the requesting mod's folder while one is loaded binds to the loaded one in ours (Mono loads the
  file); and once a strong-named name has bound to the first loaded version, CoreCLR keeps that
  binding for the default context, so a reference of that name after its own version loads
  beside binds to the first still (Mono binds it to the new one). No mod in the Workshop
  catalog ships such a file: its strong-named libraries at a mod's
  top level are copies of what the game or another mod ships (Newtonsoft.Json 7.0, YamlDotNet 15).
  The load sweep's Stacking bed difference (`s2000`) was not this: ours's batch failed through
  another mod, and bisecting left Stacking bed in a half without a mod that ships PLib.
  `--check-types` loads a strong-named copy, another version beside it, references to both
  versions and to a third, a mod's `Assembly.LoadFrom` of another version, and a reference to a
  missing assembly, and checks the AssemblyResolve events.
- **D46 NativeArray ranges.** Measured in the original player with UnityProbe's range probe
  (`NativeRanges.cs`): nothing on `NativeArray` checks a range or throws for one. The indexer
  reads and writes the memory before or past the array; `GetSubArray` gives views before or
  past it (a negative length gives a negative `Length`); the two-array `Copy`, `CopyFrom` and
  `CopyTo` copy the source's length whatever the destination's, past a managed array's end
  too, and the five-argument `Copy` the length given, before or past either array. A negative
  length writes garbage over a NativeArray and crashed the player into a managed array. The
  game's `RangeVisualizerEffect.OnPostRender` writes past an occlusion texture's
  `GetPixelData` array when a range outgrows the texture (Zoned Auto Sweeper's zone mode), and
  the original carries on. **Kept safe, without exceptions:** an out-of-range write is dropped
  and a read gives `default(T)`; the copies copy only the part within both arrays (nothing for
  a negative length); `GetSubArray` past the end is cut to the array, and one with a negative
  start or length is empty. The first one in a process is logged with its stack. An array that
  is not created or is disposed still throws. In-range access costs what it did (the same
  compare).
- **D47 Thread.Abort.** Read in Mono's `metadata/threads.c` (Unity's fork, branch
  `unity-6000.3-mbe`): an abort of another thread marks it AbortRequested and wakes it, and
  ThreadAbortException ("Thread was being aborted") is raised at its next safe point, a wait or a
  system call included. It is raised again at the end of every catch that takes it until the
  thread calls ResetAbort, finally blocks run, and a thread it ends ends quietly (no
  UnhandledException). An abort of a thread that has ended or is being aborted already does
  nothing; one of a thread not started marks it, and its Start then does not run it; one of the
  current thread throws at once. CoreCLR has none of it: Abort and ResetAbort throw
  PlatformNotSupportedException on the caller. KleiMetrics' StartSession ends a running session
  with ThreadedHttps.End, which aborts the session's HTTP thread when it has not stopped within
  2 s. With Klei's servers out of reach that thread is waiting to retry its post (16, 32 and
  64 s), and KleiAccount, giving up after the same retries, has Global.Update start a session
  again about two minutes in: CoreCLR threw from Global.Update and the game went to the crash
  reporter (issue #28). `scripts/e2e-klei-unreachable.sh` plays it
  (`tests/e2e/klei-unreachable.yaml`, with proxies that refuse connections for the players alone
  and a Steam double that gives a ticket). In the original, loading the colony started the session
  at 12:43:04, and its thread was in the 64 s wait when KleiAccount gave up at 12:44:42; 2.5 s
  later a new thread posted the new session (and gave up at 12:46:37), the old one was not heard
  from again, and play went on. In ours before the fix, the same timeline ended in the
  PlatformNotSupportedException from Global.Update and the crash reporter's screen; the new
  session never started, and the old thread's "Max Retries" never came: past its wait it takes
  Send's `if (shouldQuit) continue`, which posts again at once, with no line in the log and no
  end. **Resolved in** `MonoThreadAbort`: the calls of Thread.Abort, Abort(object) and ResetAbort
  in the game's assemblies and in mods are rewritten as they load (MonoConversions' pass). An
  abort marks the thread and interrupts it (Thread.Interrupt), so its next wait throws
  ThreadInterruptedException; in an assembly that calls Thread.Abort, every exit of a catch that
  could take it (of object, Exception, SystemException, ThreadAbortException or
  ThreadInterruptedException, or with a filter) calls `CatchEnd` first, which throws
  ThreadAbortException while the thread is being aborted, as Mono's re-raise does
  (ThreadedHttps.Send's catch goes back to retry: without it the thread posts again, forever).
  ResetAbort ends the abort and takes back an interrupt not raised yet. The exception that ends
  the thread is dropped quietly (UnhandledExceptions, D16). Aborting the current thread throws
  ThreadAbortException with Mono's message at the call; one of an ended thread does nothing. The
  game has 155 such catch exits (39 in Assembly-CSharp-firstpass, 116 in Assembly-CSharp), each a
  static read when no thread is being aborted. Only direct calls (call, callvirt) are rewritten,
  and catch exits only in an assembly with such a call of Thread.Abort. Load time, measured on the
  game's assemblies: the metadata filter that skips an assembly without such a reference takes
  0.2–7 ms (0Harmony, Assembly-CSharp); the pass over one that has it 7–25 ms for
  Assembly-CSharp-firstpass and 36–56 ms for Assembly-CSharp, once, as the game's rewritten images
  are cached; a mod with such a call is rewritten at each load, as for D29. `--check-types` aborts
  threads waiting in Sleep, a wait handle, Monitor.Wait, Join, a task's Result and an HTTP request
  to a server that never answers (each ends at once, quietly, and the call returns at once), the
  current thread, an ended one and one not started, and a mod's retry loop like Send's and a catch
  that calls ResetAbort. With the fix the spec passes in both players: the session's thread, in
  its 64 s wait, ends at the abort (the engine log's "Thread.Abort" lines, interrupted and then
  ended by its ThreadInterruptedException, nothing between them), and a new thread posts the new
  session 2.3 s after KleiAccount gave up, and gives up after its own retries, as in the original.
  **Differs from Mono:** the exception at the wait is ThreadInterruptedException, so a catch of
  ThreadAbortException alone does not take it there (only the re-raise at a catch's end), and `e
  is ThreadAbortException` is false for it: ONITwitch's connection thread logs "An unexpected
  exception occurred" rather than "Thread aborted", and Truthful Thermal Conductivity's long-click
  thread ends without its empty catch running (it ends either way). A thread that does not wait is
  not stopped: a loop without waits, or a system call (a socket's Receive is measured to go on
  until the socket closes). A catch in an assembly that does not call Thread.Abort is not followed
  by a re-raise, and the one interrupt can land in a wait in a finally block, which Mono's abort
  leaves alone. ThreadState never shows AbortRequested, ExceptionState is null (Abort(object)'s
  state is lost), a thread aborted before its start runs and its first wait is interrupted, and
  the main thread's own abort throws at the call without being followed. A delegate of
  Thread.Abort, or a call through reflection, still throws PlatformNotSupportedException.
- **D48 Serialized delegates.** Read in Mono's `System/Delegate.cs` and
  `DelegateSerializationHolder.cs` (Unity's fork, branch `unity-6000.3-mbe`): Delegate is
  ISerializable, and its GetObjectData (MulticastDelegate's calls it) writes, for each delegate of
  the invocation list, a DelegateEntry chained to the one before it ("Delegate" holds the first;
  private fields type, assembly, target, targetTypeAssembly, targetTypeName and methodName, public
  `delegateEntry`), the target as "target<n>" when there is one, and the method as "method<n>",
  and sets the info's type to DelegateSerializationHolder, which gives the delegate back. A
  RuntimeMethodInfo is ISerializable too, and writes MemberInfoSerializationHolder's entries (Name,
  AssemblyName, ClassName, Signature, Signature2, MemberType, GenericArguments). Newtonsoft.Json
  writes an ISerializable value as an object of its GetObjectData entries, so on Mono an object
  holding a delegate serializes. Measured in the original player with UnityProbe's delegate probe
  (`DelegateJson.cs`, `PROBE_SCENARIO=delegatejson`) through the game's Newtonsoft.Json 7.0.1: a
  holder of `Func<int,int>` writes `"Fn":{"Delegate":{"delegateEntry":null},"method0":{"Name":"Twice",
  "AssemblyName":"…","ClassName":"…","Signature":"Int32 Twice(Int32)","Signature2":"System.Int32
  Twice(System.Int32)","MemberType":8,"GenericArguments":null}}`; an instance method's and a
  closure's add `"target0"`, the target's own serialization (`{"Add":3,"Label":"target"}`, the
  display class's captured fields, `{}` for a lambda capturing nothing); a multicast one nests
  `delegateEntry` once per delegate and writes `method0`, `target1`, `method1`, … in list order; a
  generic method's GenericArguments are its type arguments' assembly-qualified names (mscorlib's).
  The same with Formatting.Indented and ReferenceLoopHandling.Ignore; none throws. Reading the JSON
  back throws (JsonSerializationException: the delegate type has no serialization constructor), and
  BinaryFormatter round-trips a delegate whose targets are serializable. CoreCLR's GetObjectData
  throws SerializationException ("Serializing delegates is not supported on this platform"), and
  its RuntimeMethodInfo is not ISerializable (Newtonsoft fails on one with
  PlatformNotSupportedException): OniExtract's export of game data, a postfix of
  `LegacyModMain.Load`, threw, the game logged it from `Assets.OnPrefabInit` and quit through its
  crash dialog (issue #22). **Resolved in** `MonoDelegateSerialization`: a prefix of
  `Delegate.GetObjectData` and `MulticastDelegate.GetObjectData` writes Mono's entries, with
  Mono's field names and order, and D1's names for types (mscorlib's for the class libraries'
  types, the Unity modules' for the engine's). "method<n>" holds a MethodInfo standing for the
  delegate's method (it reflects as the method and invokes it) that writes Mono's
  RuntimeMethodInfo entries: Signature is `MethodInfo.ToString()`, the same in both runtimes,
  Signature2 the types' `ToString()` with by-ref ones as `T&` and type arguments as ToString
  prints them (`System.Int32 Same[Int32](System.Int32)`, as measured), and GenericArguments the
  type arguments' Mono names as strings, which Newtonsoft writes as it writes Mono's Types. The
  holder types give the delegate back through BinaryFormatter, the targets serialized as before.
  The probe's JSON is then the original's for every case and setting (static, instance and
  generic methods, multicast, closure, lambda; default, indented, loop-ignoring). Cost: none
  elsewhere: two patches on the host's patch thread (about 20 ms, off the main thread), and a
  delegate's serialization takes about 12 µs (release build). Tests: `MonoDelegateSerializationTests`.
  **Differs from Mono:** names a formatter takes from the runtime: with TypeNameHandling, `$type`
  names this runtime's types (`System.Private.CoreLib` for the delegate type, as for every class
  library type, and `OniMoono.Host.DelegateSerializationHolder+DelegateEntry, OniMoono` and the
  stand-in where Mono names `System.DelegateSerializationHolder+DelegateEntry, mscorlib` and
  `System.Reflection.RuntimeMethodInfo, mscorlib`, GenericArguments `System.String[]` for
  `System.Type[]`), the info's FullTypeName and AssemblyName (the host's holder), and
  BinaryFormatter's bytes. Code reading the entries itself gets the stand-in, not a
  RuntimeMethodInfo (`Delegate.CreateDelegate` refuses it), and GenericArguments as strings. A MethodInfo serialized alone (not in a delegate) still throws, as
  does a delegate to a dynamic method (Mono's throws NullReferenceException, its method having no
  declaring type).
- **D49 Type.GetType by a name without an assembly.** Both runtimes look such a name up in the
  caller's assembly, then in CoreLib (mscorlib), but take the caller differently. Mono
  (`type_from_parsed_name` and `get_caller_no_system_or_reflection`, `metadata/icall.c`; Unity's
  fork, branch `unity-6000.3-mbe`) walks past unmanaged frames, wrappers (a dynamic method is one)
  and mscorlib's `System` and `System.Reflection` namespaces to the first other frame; CoreCLR
  takes the method that called `GetType`. In a Harmony replacement, a dynamic method owned by
  MonoMod's `DynamicMethodDefinition`, CoreCLR therefore searches 0Harmony. The game's
  `SaveLoadRoot.LoadInternal` finds a building's optional components with
  `Type.GetType(name)`; Colony Cuisine and Auto Kitchen patch it, and in ours every rocket
  interior's ports then loaded without them ("AddComponent with a null type", 15 times in the
  2minnow colony), the rockets' doors lost their targets and the crash screen opened as the save
  loaded (`ColonyDiagnosticUtility.GetDiagnostic`: KeyNotFoundException); the original loads
  them. **Resolved in** `MonoTypeByName`: a finalizer of `Type.GetType(string)`,
  `(string, bool)` and `(string, bool, bool)`, for the whole process as on Mono, looks the name up
  in the assembly Mono's walk gives when CoreCLR's lookup found nothing (or threw a
  TypeLoadException) and that assembly is not the caller CoreCLR searched; a stack walk is made
  only for a failed lookup. Not covered: a name that both 0Harmony (or CoreLib) and Mono's
  assembly define is found in the former, as CoreCLR finds it; the overloads taking resolvers.
  `--check-types` patches a game method that calls `Type.GetType` for a type of its own assembly,
  and calls it from that assembly: CoreCLR alone threw "Could not resolve type 'CheckPort' in
  assembly '0Harmony'".
- **D50 Mods built for another processor.** An IL-only image whose CLI header has
  `32BITREQUIRED` (an x86 build) loads in Mono's 64-bit player: Mono reads the flag only into the
  assembly name's processor architecture (`mono_assembly_fill_assembly_name_full`,
  `metadata/assembly.c`), and its image loader skips the machine check (`metadata/image.c`).
  CoreCLR refuses it in a 64-bit process ("The assembly architecture is not compatible with the
  current process architecture"), and KMod disabled 气体液体管道装载器 (3280526635, whose
  `TestMod.dll` is so built). **Resolved in** `ModAccess`: such a mod image loads from memory
  with the flag cleared, before its other passes, and its `Location` stays its file's; IL runs the
  same either way. An image with native code is left as it is (it cannot run here).
  An IL-only 64-bit image built for another processor is refused the same way: Customizable
  Speed (2002421412), built with PlatformTarget x64, on Apple Silicon (#240). Its COFF header's
  machine is set to the process's own.
  `--check-types` loads an IL-only image of each kind (CoreCLR alone refuses both) and runs it.
- **D51 Types nested in `<Module>`.** Obfuscators nest types in the module's global type (the
  NestedClass table names TypeDef 1 as their enclosing class). Mono loads them as any nested
  type: `<Module>` is a class like the others. CoreCLR's table of the classes an assembly
  declares leaves `<Module>` out, so such a type, and every type nested in it, fails to load
  ("Enclosing type(s) not found for type … in assembly …", BadImageFormatException), and KMod
  disables the mod (Abyssalite's `Katairite.dll` nests 8 of its 15 types in `<Module>` and 3 in
  those, Refrigerator's `Refrigerator.dll` 8 of 16 and 4). **Resolved in** `ModuleNestedTypes`, before `MonoNestedTypeRefs`
  as `ModAccess` loads a mod: the types nested in `<Module>` become top-level types (public ones
  public, the others internal) with their own nested types, and `<Module>`'s private and
  protected members become internal, so the code that could reach them as nested types still
  can. Kept: those types' names lose their `<Module>+` prefix and their `DeclaringType` is null,
  where Mono's is `<Module>`. `--check-types` loads a mod whose type nested in `<Module>` holds a
  type calling a private method of `<Module>` (CoreCLR alone refuses it as it is), lists its
  types and runs it.
- **D52 Mods' serializable types in Instantiate.** Measured in the original player (UnityProbe,
  `PROBE_SCENARIO=emptycomposite`, `EmptyComposite.cs`): Unity's serializer handles a
  `[Serializable]` class or struct only from an assembly the game was built with
  (`ScriptingAssemblies.json`). As a field of a mod's MonoBehaviour, a mod's class (with or
  without serialized fields or a parameterless constructor), a mod's struct and a `List` of a mod's
  class are not copied by Instantiate: the copy keeps what its constructor gave it (null, the
  struct's default; no constructor of the field's type runs) and the source's field is left as it
  is, null included. The same component's ints, strings and `List<int>` are copied, and a field of
  the game's own class (`AttackEffect`) is copied, a null one given an instance in both (the
  engine's rule for the game's types). The engine had applied the game's rule to every type:
  Rephysicalized's `FueledDietController` keeps its diet, a mod class whose state is in private
  fields and get-only properties, in a public field set on the prefab, and takes it from a
  registry in `OnSpawn` only when the field is null; ours gave every Sea Turtle an empty diet, and
  `TryApplyFuelConversion` threw a NullReferenceException each time one ate. **Resolved in**
  `SerializedLayout.Known`: a field whose composite type (or collection element) is from neither
  the game's assemblies nor the engine is not part of a script's serialized layout, for
  Instantiate as for JsonUtility, which had the same rule measured. Not measured: a mod's enum
  (still copied as its integer).
- **D53 Patches of methods with a filter or fault clause.** MonoMod (inside 0Harmony) builds a
  replacement with a filter (`catch … when`) or fault clause as a MethodBuilder in a new dynamic
  assembly, not the DynamicMethod it builds for every other replacement (.NET Framework's
  DynamicMethod could not hold those clauses). That generator's code references
  `AssemblyBuilder.Save`, which CoreCLR lacks, so here such a patch threw MissingMethodException,
  and the background-save tweak's patch of `LoadScreen.MigrateFile` ended the player. **Resolved
  in** `PatchedFilters`: MonoMod's own switch (AppContext data `MonoMod.DMDType`, which a
  `MONOMOD_DMDType` environment variable still overrides) makes it build every replacement as a
  DynamicMethod, whose CoreCLR IL generator holds both clauses. Harmony 2.4.2 still cannot patch a
  method with a filter clause, on either runtime: it copies the clause with MonoMod's Cecil IL
  generator, which never sets the clause's handler start, so the exception block is ended with
  the filter still open and the IL generator throws InvalidOperationException ("Incorrect code
  generation for exception block"; Mono's `ILGenerator.EndExceptionBlock` checks for an open
  filter, and both of MonoMod's generators emit through `_DMDEmit.Generate`). `Harmony.Patch`
  throws it as on Mono, the method stays unpatched and the game goes on; background-save waits in
  `MigrateFile`'s callers instead. A fault clause patches as on Mono: Harmony's
  `FaultBlockRewriter` turns it into a catch and a finally and drops the fault block's code.
  `--check-types` patches an emitted method with a filter, expects that InvalidOperationException
  and calls the method unpatched, and patches one with a fault with a prefix and a postfix.
- **D54 The Vulkan device runs Unity's Vulkan programs and reports Vulkan.** U60's data carries
  Unity's own Vulkan programs (shader platform 18) for every shader, and the Vulkan device runs
  those, not the GLCore text, with Unity's Vulkan conventions (reversed Z, render textures
  rendered flipped; §3.5). `SystemInfo.graphicsDeviceType` is therefore `Vulkan` there, as on
  Unity's Vulkan player, so code that branches on it sees the conventions it renders with; it
  is `OpenGLCore` under the OpenGL device. `graphicsDeviceVersion` names Vulkan and the driver,
  and `graphicsDeviceName`, vendor and IDs are the Vulkan GPU's. Variants that sample through
  shadow-comparison or multisample textures, XR stereo (multiview) variants and programs with
  stages other than a vertex and a fragment stage are not drawn on Vulkan (logged once per
  shader); the game selects none of them. A shader without Vulkan programs U60's player reads
  (mods' bundles built with other Unity versions; docs/research/mod-bundle-shaders.md) runs its
  GLCore programs compiled to SPIR-V under the same conventions (§3.5, *Programs*). A device
  lost in play, or a window it can no longer present to, ends the game with an error (Unity's
  player does the same when its device is removed) that says how to choose OpenGL; nothing
  switches by itself. A start that never gets its first frames on screen makes auto use
  OpenGL for that GPU, driver and build (§3.5, *Starting*).
- **D55 Instance fields injected into patches of static methods.** A patch method's `___name`
  parameter gets the original's field `name`; Harmony emits `ldarg.0; ldfld name` for an instance
  field even when the original is static, so it reads the field's offset in whatever object the
  first argument is. Neither runtime checks the object's type there, and the two lay fields out
  differently. Fast Track's prefix of the static `IdleStates.MoveToNewCell(Instance smi)` (with
  its ReduceCritterIdleMove option) takes `___loop` and, for a critter off screen, sometimes calls
  `smi.GoTo(___loop)`. Measured in the original player with a probe prefix of the same shape on
  the prehistoric1 save: `___loop` is null for every critter kind there, so GoTo stops the idle
  state machine; ours read the instance's transition stack, GoTo pushed it on its
  `Stack<BaseState>`, and CoreCLR's array store check threw ArrayTypeMismatchException (issue
  #31: Klei's error dialog). **Resolved in** `MonoInstanceFieldInjection`: where Harmony injects
  an instance field into a patch of a static method whose first argument is not of the field's
  type, the object is checked at run time; one of the field's type is read as before, anything
  else gives the field type's default. Not matched: another layout's non-null read (none known),
  and a field taken by `ref`, left as Harmony emits it. `--check-types` patches an emitted static
  method taking another type, and one taking the field's own type.
- **D56 `[Debuggable(DisableOptimizations)]` in development builds.** U60's public test is a
  Unity development build: Assembly-CSharp, -firstpass and the other managed plugins (FMOD,
  ImGui, LibNoiseDotNet, ArabicSupport) carry `DebuggableAttribute(DebuggingModes)` 0x107, with
  DisableOptimizations (U59's carry 0x2). CoreCLR honors it and compiles every method of such
  an assembly without optimization or tiering. Mono's JIT reads only the two-boolean
  constructor's `isJITOptimizerDisabled` (method-to-ir.c, `is_jit_optimizer_disabled`), and only
  stops inlining for it, so Unity's player compiles U60's game code as it compiles U59's.
  Measured on U57 under Linux (2026-10-31, at the same frame rate, the GL thread bound): the
  main thread's frame 84.6 ms with the attribute honored against 53.8 ms without
  (`Game.Update` 47.1 against 27.0), the load 31–36 s against 26 s, an autosave's freeze 3.8 s
  against 2.8 s. **Resolved in** `MonoJitOptimizer`: as a game assembly from `Managed/` or a mod's
  assembly loads, the DisableOptimizations bit of a DebuggingModes attribute is cleared in place
  (the blob keeps its size); the two-boolean form stays. `ONI_KEEP_DEBUGGABLE=1` leaves it, for
  measuring.
- **D57 A type tagged as another kind than its own.** A signature names a type with a tag:
  `valuetype` or `class`. A mod built for an older game tags as a value type what is now a class:
  LogicValueChanged became a pooled class in U57, Crop.CropVal a class in U60 (U59 to U60, the
  only kinds that changed in the game's assemblies are Crop.CropVal and, in firstpass, 397 of the
  Epic Online Services SDK's types, class to struct, which no mod names; in Unity's
  Physics2DModule, `PhysicsWorldRenderer/DrawerGroup`, struct to class). Of the 4,572 assemblies
  in `out/ws` (106 mods, archived versions included), 169 tag Crop.CropVal (159) or
  LogicValueChanged (10) so, 46 of them in a method's locals; 5 copies of PLib tag
  `Steamworks.PublishedFileId_t`, a struct, `class` (an ILRepack fault). CoreCLR
  refuses every such signature: "Could not load type 'LogicValueChanged' from assembly 'ONI
  Mod1, …' due to value type mismatch." Mono (Unity's fork, branch `unity-6000.3-mbe`) reads the
  tag and the class apart: `do_mono_metadata_parse_type` (`metadata/metadata.c`) resolves the
  token and `compare_type_literals` accepts `valuetype` for a class; the type it builds keeps the
  tag, and `mono_metadata_parse_type_internal` replaces it with the class's own type only where
  it is not transient and has no attributes. So method signatures and member references read the
  class, while a method's locals (parsed transient, `mono_metadata_parse_mh_full`), a field the
  mod declares (parsed with its flags as attributes, `mono_field_resolve_type`) and a generic
  instantiation's arguments keep a value type of the class. Its JIT (`mini/method-to-ir.c`) then
  refuses, when it compiles the method, to store an object into such a local
  (`target_type_is_incompatible`) or to pass such a value where an object is expected, or an
  object where it is expected (`check_call_signature`): the method fails as a whole, every call,
  with an InvalidProgramException from the caller's frame, "Invalid IL code in
  Smart_HEP.SmartHEPStorage:OnLogicValueChanged (object): IL_0006: stloc.0   \n\n"
  (`set_exception_type_from_invalid_il`: `mono_method_full_name`, the instruction as
  `mono_disasm_code_one` writes it, a token as 0x%08x). A member reference whose signature has
  such a generic argument names another instantiation than the game's and is not found (D42):
  "Field not found: System.Collections.Generic.List`1<Crop/CropVal> TUNING.CROPS.CROP_TYPES Due
  to: Could not find field in class". A `class` tag for a value type fails the member reference:
  BadImageFormatException "Expected reference type but got type kind 17". Measured in the
  original player (`tools/UnityProbe`, `PROBE_SCENARIO=kindchange`: a library built with a struct
  and run as a class, and the other way round: 28 cases). Unboxing into a local, storing a call's
  result, a static field's or an array element's, `new` into a temporary, and an instance call
  on a call's result through a temporary all fail at the `stloc`; a default local or an `out`
  local passed on, the mod's own static field passed on (its store passes: `stsfld` is not
  checked) and `List<Flip>.Add` fail at the call; a pass-through, a box, a new `List<Flip>` and
  the mod's own method taking one run. A field reached through the address of a static or
  instance field or an array element reads unrelated memory (0 where it holds 3, 4 and 7), and a
  default local's field and a constructor called on a local's address crash the player (an
  assertion, `store_opcode != OP_STOREV_MEMBASE`, and a signal 11). An assembly with
  SkipVerification (C# emits it with unsafe code allowed: 24 of the 174) skips the store check
  (`mini_assembly_can_skip_verification`), and Mono then fails that assertion and aborts.
  Smart Radbolt Storage's OnLogicValueChanged unboxes the event into a local: the original logs
  Mono's InvalidProgramException each time a radbolt chamber's logic port changes, ours logged
  CoreCLR's TypeLoadException, a log signature the original lacks. **Resolved in**
  `MonoTypeKinds`, after `MonoMissingTypes` as `ModAccess` loads a mod: a walk over the mod's
  signature blobs finds TypeRefs tagged against the kind of their type in an assembly the same
  in both players (D40); only then does Cecil read the mod. Each method whose Mono compilation
  fails so (an abstract run over its IL in Mono's order, its unreachable blocks skipped as Mono's
  verifying JIT skips them, the store checks left out for a SkipVerification assembly) gets the
  body Mono's compilation gives it: it throws Mono's exception and message, hidden from stack
  traces. `MonoMissingMembers` treats a generic argument tagged so as another type. Every tag
  then becomes the type's own, so the rest runs as the class; where a method reaches a member
  through the address of a location of such a type, it reaches it through the location's value,
  and a constructor called on an address becomes `newobj` and a store: where Mono reads unrelated
  memory or crashes, ours reads the class's members (3, 4, 7). A token in the message is the
  mod's file's (an earlier pass's Cecil write renumbers member references). The probe then
  reports in ours as in the original but for those three values. Not covered: a method that
  names a missing member (D42) and also fails so reports the missing member, whichever comes
  first in IL order; the player Mono aborts. Cost: the walk over the 4,572 assemblies took 2.5 s,
  0.55 ms an assembly with its PE reader (release build); Cecil reads only the 169, 21 ms each
  on average, 435 ms at most. `--check-types` loads a mod built against a library whose struct is
  now a class, with one method per IL pattern above, and the same mod with SkipVerification.
- **D58 References to what the original has and ours lacks.** A mod names a type or member of
  an assembly ours answers for in place of the original's copy in `Managed/` (Unity's engine
  modules and packages, which ours replace; Mono's class libraries, for which the framework
  answers), and the original's copy has it where ours does not. ONI Boost Kit's
  `GCSentinel.Sentinel.RunChecks` reads `JobsUtility.JobWorkerCount` inside a try of its own;
  Artificial Natural Tiles' `TryLoadSprite` builds a `System.Drawing.Bitmap` (Mono's
  System.Drawing, which .NET's facade forwards to System.Drawing.Common, an assembly the framework
  does not carry) inside one. CoreCLR fails each method as a whole when it compiles it, so the
  catch never sees the exception: the sentinel's notification never appeared (a log signature
  the original lacks), and the tiles' build category was never registered, so
  `PlanScreen.RefreshToolTip` threw ArgumentOutOfRangeException and MOD DIFFERENCES stayed up.
  In the original both methods run. Measured there (`tools/UnityProbe`, `PROBE_SCENARIO=atcall`,
  build 761211, Linux player): what fails to resolve fails the method as a whole on Mono too, as
  D40 and D42 measured, a catch inside it never seeing it (none of the method ran, the caller
  caught it): an assembly that cannot be found gives "Could not load file or assembly
  'ProbeAbsent, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null' or one of its
  dependencies." (FileNotFoundException, FileName the display name) where the JIT keeps the
  error (a call, newobj, a local, a value-type local), and "Failure has occurred while loading
  a type." (TypeLoadException) where it drops it (a static field, isinst); a missing member gives
  D42's message. Mono's `new Bitmap(stream)` compiles and throws inside the try: "The type
  initializer for 'System.Drawing.GDIPlus' threw an exception." (TypeInitializationException;
  inner DllNotFoundException "libgdiplus.so.0"; on Windows GDI+ loads the image), and
  `JobsUtility` has `JobWorkerCount` (get and set, 15 with 16 processors and no
  `job-worker-count` in boot.config; values outside 0 to `JobWorkerMaximumCount`, also 15, throw
  ArgumentOutOfRangeException "Invalid JobWorkerCount -1 must be in the range 0 -> 15"),
  `ResetJobWorkerCount()` and the literals `MaxJobThreadCount` (128) and `CacheLineSize` (64),
  which ours now has. **Resolved in** `MonoApiGaps`, in `MonoMissingTypes`' pass as a mod loads:
  a TypeRef (nested ones included) of such an assembly that ours cannot resolve while the
  original's copy (read as metadata, forwarders followed) has it, and a member reference
  `MonoMissingMembers` finds no member for while the original's copy has one (by name and
  signature, bases and interfaces as D42 walks them), is a gap; one both lack fails the method as
  a whole, as D40 and D42. Each method Mono compiles that names a gap gets its instructions
  naming one replaced, each by pops of its operands and a throw, and its locals of a gap type
  become objects (an enum's, its underlying type, from the original's metadata). The rest of the
  method runs as in the original, and a catch around the instruction sees the exception, as it
  sees Mono's from a call that fails. The exception is the one Mono gives for such a reference
  when it does not resolve, by where its JIT meets it: FileNotFoundException naming the
  assembly ours could not load ("System.Drawing.Common, Version=0.0.0.0, …"), else
  TypeLoadException with D40's message, or D42's MissingMethodException or
  MissingFieldException. The tiles' loader then logs its warning and falls back to its
  placeholder icon, as in the original on Linux; the original's own message (GDI+'s) is not
  reproduced. Not covered: a method whose own signature or catch clause names a gap (CoreCLR
  fails it as a whole or its callers' call to it), fields of a gap type, the original's
  behavior past the gap (System.Drawing on Windows draws the icon; ours falls back), and
  assemblies no player can load (D40's "not loaded yet"). Across the 4,010 mod assemblies in
  `out/ws` (Unity's, the game's and the class libraries' copies left out), 47 name gaps
  (System.Drawing's Image and Bitmap in 20, UnityWebRequest upload handlers, the video and particle modules, `Input.inputString`, IMGUI's SelectionGrid,
  ONI Twitch Integration's copies of Unity's internal marshaling helpers); the 307 methods
  rewritten all compile (`RuntimeHelpers.PrepareMethod`). `--check-types` loads a mod building a
  Bitmap into a Bitmap local and reading a property of its base, testing isinst Bitmap, calling
  a static method of UnityEngine.CoreModule the original has and ours lacks, storing into a
  local of an enum ours lacks, each inside a try, and reading `JobWorkerCount`.
- **D59 A native library that does not load throws Mono's DllNotFoundException.** U60's crash
  reporter shows its "OS Error" popup ("Your operating system is preventing the sim from
  loading") when an error's text holds "DllNotFoundException: SimDLL"
  (`KCrashReporter.IsOperatingSystemBlockedError`), and WorldGen queues the exception its settle
  step throws for that. CoreCLR's message ("Unable to load shared library 'SimDLL' or one of its
  dependencies…") never matches. Measured in Unity's Linux player (761211, e2e
  `u60/p1-sim-blocked`): with `libSimDLL.so` absent the message is "SimDLL assembly:<unknown
  assembly> type:<unknown type> member:(null)", the DllImport's name; with the file there but
  unreadable, the dynamic loader's error stands for the name ("/…/libSimDLL.so: cannot open
  shared object file: Permission denied assembly:…"), so no popup. **Resolved in**
  `AssemblyPolicy.ResolveNative` with `MonoDllNotFound`: for a P/Invoke of game or mod code (an
  assembly not loaded from the host's folder) whose library no file provides, or whose plugin
  file does not load, the resolver throws DllNotFoundException with Mono's message (dlerror's
  text for a file that failed). A plugin file it cannot read is taken to have the process's
  architecture, and so fails at dlopen as in Unity. Windows is assumed to give the name's form in
  both cases (Klei's matcher expects it for a blocked SimDLL.dll); not measured there yet.
- **D60 French digit-group separators.** ICU separates the digit groups of fr, fr-CD, fr-CH,
  fr-CI, fr-CM, fr-FR, fr-HT, fr-MC, fr-ML, fr-RE and fr-SN with U+202F (narrow no-break space,
  CLDR's since version 34); Mono's culture tables (`mono/culture/culture-info-tables.h`, Unity's
  fork) have U+00A0 (no-break space) for each, as number and currency separators (Mono's percent
  one is the number one). So `1234567.891.ToString("N2", fr-FR)` is "1 234 567,89" with U+202F
  here and U+00A0 in the original (UnityProbe's `ns21`, `u60-w1-netstandard-mod.yaml`). The other
  cultures where ICU has U+202F differ otherwise: Mono has no data for 32 French cultures, vec
  and vec-IT, and fr-BE's separator is '.' there. **Kept:** the game formats in the invariant
  culture. `LaunchInitializer` sets the main thread's (`LaunchInitializer.cs:43`,
  `Util.ApplyInvariantCultureToThread`) and worldgen its thread's (`ProcGenGame/Cluster.cs:231`);
  under `LANG=fr_FR.UTF-8` the main thread, a new thread and a pool thread all format in the
  invariant culture in both players, and only `CurrentUICulture` is fr-FR, which no game code
  formats with. The game's fonts draw both characters (NotoSans-Regular and LiberationSans have
  U+202F), so only a mod formatting with a French culture by name shows the other space.
- **D61 GZipStream's compressed bytes.** The same input compresses to other bytes: 4,000 bytes
  ("Oxygen Not Included " 200 times, UnityProbe's `ns21`, `u60-w1-netstandard-mod.yaml`) give
  a 70-byte stream in the original and 85 here. Mono's `GZipStream` and `DeflateStream` call
  the zlib 1.2.11 inside `libMonoPosixHelper` (`support/zlib-helper.c`, `CreateZStream`:
  `deflateInit2(Z_DEFAULT_COMPRESSION, Z_DEFLATED, 31 or -15, 8, Z_DEFAULT_STRATEGY)`); .NET's
  call its bundled zlib-ng. Both compress at level 6 (`CompressionMode.Compress` is .NET's
  `Optimal`), and the gzip header is the same 10 bytes on Linux (no flags, mtime 0, XFL 0, OS 3):
  the deflate data differs, because zlib-ng's levels 2 to 6 match strings otherwise than
  zlib's. Measured: zlib 1.3 gives 70 bytes at levels 4 to 9 and 85 at 1 to 3; .NET 10 gives
  85 at levels 1 to 6 and 70 at 7 to 9 (`ZLibCompressionOptions`). Each player decompresses the
  other's output. **Kept:** only code comparing compressed bytes or their length notices. The
  game's saves do not use it: `SaveLoader.CompressContents` writes through Ionic.Zlib's
  `ZlibStream` at `BestSpeed` and `DecompressContents` reads with `ZlibStream.UncompressBuffer`
  (`SaveLoader.cs:296`, `:310`), managed code in `Managed/Ionic.Zip.dll` that runs the same in
  both players. The game's one use of `System.IO.Compression` is the crash reporter's upload
  (`KCrashReporter.cs:797`, `:807`, a `ZipArchive` at `Fastest`), which it never reads back.
- **D62 Delegates to instance methods with a null target.** Measured in the U59 and U60
  originals with UnityProbe's null-delegate probe (`NullDelegate.cs`,
  `PROBE_SCENARIO=nulldelegate`): Mono refuses such a delegate as CoreCLR does. `new D(x.M)` with
  `x` null (ldftn and newobj, from C# and from emitted IL, for a non-virtual, a generic, a
  virtual and a struct's method) throws ArgumentException as the delegate is built, so the
  method never runs and no such delegate exists to invoke, compare or combine; an ldvirtftn on
  null throws NullReferenceException. `Delegate.CreateDelegate(type, null, method)` and
  `MethodInfo.CreateDelegate(type, null)` make a delegate closed over null in both (Target null,
  Method the method): invoking it runs the method with `this` null, which returns when the
  method does not read `this` and throws NullReferenceException when it reads a field; a virtual
  method runs its own body. `CreateDelegate(type, null, "name")` throws ArgumentNullException in
  both. Every case gives the same result in both players. Only the exception's text differs:
  Mono's message is ArgumentException's default ("Value does not fall within the expected
  range.") and its trace starts at the method building the delegate; CoreCLR's says "Delegate to
  an instance method cannot have null 'this'." under `MulticastDelegate.CtorClosed`. The game's
  `ManagementMenu.OnPrefabInit` builds `clusterMapScreen.TryHandleCancel` with
  `clusterMapScreen` null when a base-game save is loaded into a Spaced Out session without the
  load screen (PerfProbe's `load.txt`): both players log that ArgumentException from
  `OnPrefabInit`, then a NullReferenceException from `ManagementMenu.OnSpawn`
  (`SetNotificationDisplay`), and open the crash reporter. **Kept:** no rewrite, since one
  storing the null target would make ours differ from the original.
- **D63 Uninitialized delegates.** Read in Mono's `formatterservices.cs` (referencesource) and
  `metadata/icall.c` (Unity's fork, branch `unity-6000.3-mbe`): FormatterServices'
  `GetUninitializedObject` and `GetSafeUninitializedObject` call
  `ActivationServices.AllocateUninitializedClassInstance`, which refuses only interfaces and
  abstract classes, so a delegate type gives a delegate with no method; invoking it throws
  NullReferenceException. CoreCLR's (`RuntimeHelpers.GetUninitializedObject`) refuses delegate
  types with ArgumentException "Type is not supported.". The game's serializer makes a field's
  object so when its type has no parameterless constructor
  (`KSerialization.DeserializationMapping.ReadValue`), and a care package saved before it opens
  holds a `CarePackageInfo` whose public `requirement` is a `Func<bool>`: the load stopped there,
  and the half-loaded world then read the grid before it was made, an access violation in
  `DecorProvider.AddDecor` (issue #69). **Kept:** a prefix of both methods answers a concrete
  delegate type with a new delegate of it over a stub that throws NullReferenceException. Unlike
  Mono's, its `Method` is that stub, not null.
- **D64 Delegates passed to native code.** Read in Mono's `metadata/marshal.c` (Unity's fork,
  `unity-main`): `mono_delegate_to_ftnptr`, behind a P/Invoke's delegate argument and
  `Marshal.GetFunctionPointerForDelegate`, compiles a trampoline for the delegate's method and
  records the delegate in `delegate_hash_table` under it. For a delegate to a static method the
  trampoline is shared by every delegate of its type and method, and the table holds a strong GC
  handle that is never freed: the delegate lives for good. A delegate with a target is held by a
  weak handle, as on CoreCLR. CoreCLR keeps a delegate passed to native code only as long as
  managed code does; a call of its thunk after a collection fails fast ("A callback was made on a
  garbage collected delegate"). The game passes SimDLL its message handler as a fresh delegate
  (`Sim.SIM_Initialize(Sim.DLL_MessageHandler)`, `docs/research/runtime.md` R2), which SimDLL
  calls to report an error and from its exception handler when the process crashes: in issue #75
  an unhandled OutOfMemoryException reached that handler, and the process ended with the
  collected delegate's message instead of the exception's. **Kept:** the calls of P/Invokes with
  delegate parameters, and of `GetFunctionPointerForDelegate`, in the game's assemblies and in
  mods (rewritten as they load, MonoConversions' pass) pass a delegate to a static method through
  `MonoMarshalledDelegates.Keep`: the first delegate of its type and method, kept for good, so
  native code gets one thunk that stays valid, as Mono's shared trampoline.
- **D65 Patch parameters of a type their argument is not.** Harmony checks the type of a patch
  method's `__result`, not of its other parameters, so a patch may declare a parameter of a type
  its argument is not. New Skills 2.0.0 prefixes `Navigator.GetNavigationCost(int,
  CellOffset[])` and `CanReach(int, CellOffset[])`, overloads U60 removed: Harmony's lookup
  binds each to the `IReadOnlyList<CellOffset>` overload (an array converts to it), and the
  game passes a `List<CellOffset>` to prefixes that declare `CellOffset[]`. They pass it on to a
  method taking an `IReadOnlyList<CellOffset>`. Mono inlines only methods of under 20 bytes of
  IL, so that method runs on its own and calls the list's interface methods on the list. In the
  original player the mod runs the early-base colony for 120 game seconds without an exception,
  and its array prefix is the one that works: Harmony runs it first, it returns false, and the
  mod's own `IReadOnlyList` prefix of the same method is skipped (a probe mod counted one
  filtered lookup per GetNavigationCost call, about 21,000, nearly all given a `List`). CoreCLR's JIT inlines the method into the prefix, takes the
  declared array type as the argument's, and calls the array's `Count` and indexer on the list:
  an AccessViolationException 2 to 5 s into a colony (issues #101 and #102). **Resolved in**
  `PatchParameterTypes` and `PatchInliners.KeepCalls`: before Harmony builds a replacement,
  each mod patch method's parameters are compared with the arguments Harmony passes them
  (`__instance`, `__N`, the original's names and `[HarmonyArgument]`). For a reference type the
  argument's declared type does not convert to, the host replaces the canInline slot of MonoMod's
  `ICorJitInfo` wrapper (D34) the first time, and the JIT inlines nothing into that patch method
  from then on; patch methods are not inlined themselves (D19). One line in the log names the
  mod's assembly, its Harmony ID and the patch. Mods without such a patch pay the check at patch
  time only: the slot stays MonoMod's. What the patch method's own IL does with the parameter is
  left as it is: array instructions on a list read what they read on Mono too (New Skills' GoTo
  prefix reads its `CellOffset[]` with array instructions; the probe saw the game pass it arrays
  only).
  An attribute scan of the downloaded Workshop mods (U60 764025) finds 57 such patches in 43
  mods, most an `__instance` of a derived type on a base class's method. `___field` parameters
  are compared with the field's type the same way.
  **A field of an unrelated class gets null.** When a `___field` parameter's class and the
  field's share no base class but `object`, no object is both, and the patch gets null for it.
  Pipe Color Overlay (3678142367) postfixes `OverlayModes.ConduitMode.Update` with
  `HashSet<SaveLoadRoot> ___layerTargets`; U60 made the field a `HybridListHashSet<SaveLoadRoot>`,
  a class of its own. In the original player the postfix's `HashSet` calls read the other class's
  fields and throw IndexOutOfRangeException every frame, which Unity logs, and the mod does
  nothing; CoreCLR read past the object and the process died of an AccessViolationException
  (issue #109). With null the postfix throws a NullReferenceException. `PatchParameterTypes`
  postfixes Harmony's `MethodCreatorTools.EmitCallParameter`: for such a patch the values from
  the first such parameter on are stored in locals and loaded back, null in its place; other
  patches' IL is not touched. Everything else keeps the real object, with no method inlined into
  the patch, because the original may work there: arguments (MaterialColor and Big Storage
  declare `Tag[] tags` for the `HashSet<Tag>` of `FilteredStorage.OnFilterChanged` and only
  check its length, which reads non-zero on both runtimes), `__instance` (often a sibling class
  that only uses the common base's members, or not used at all), `ref` fields (WannaPrint's
  `ref CarePackageInfo[] ___carePackages`) and interface or base-class mismatches. A scan of
  the downloaded Workshop mods (U60 764025) finds 4 such patches in 3 mods: Pipe Color
  Overlay, Multi Channel Utilities and Pinned Resource List Extended (which fails to load in the
  original player). Five more take such a field by `ref` and keep it.
  **An array for a class gets an object with no field set.** An argument, or a `ref` one, whose
  declared class is not an array but gets an array gets an object of the declared class made
  with no constructor run and every field zero (`RuntimeHelpers.GetUninitializedObject`), from a
  local for a `ref` one. Default Deconstruct (2798967122) postfixes
  `FilteredDragTool.GetDefaultFilters` with `ref Dictionary<string, ToggleState> filters`; U59
  made the argument a `ToggleData[]`. Mono lays out a class's reference fields first, and the
  first one reads the array's bounds, null for an array of one dimension: the dictionary has no
  buckets, `ContainsKey` is false, and the mod logs that it found no keys. CoreCLR read the
  array's length there as the bucket array, and the process died of an AccessViolationException
  while a colony loaded (issue #128). Our test mod tools/PatchTypesTestMod has a postfix in the
  mod's shape: in both players it finds neither key and the Deconstruct tool keeps the game's
  eight filters (tests/e2e/issue-128-patch-array-as-class.yaml). The patch's writes to a `ref`
  one go to the local, so the game's argument stays its array.
- **D66 The Direct3D 11 device runs Unity's Direct3D 11 programs and reports Direct3D11.** The
  Windows build's data carries Unity's Direct3D 11 programs (shader platform 4, DXBC) for every
  shader, and on Windows the Direct3D 11 device runs those unmodified, with the conventions of
  the original's own Direct3D 11 player as measured (reversed Z, render textures rendered
  flipped, UVs from the top; §3.5, *The Direct3D 11 device*). `SystemInfo.graphicsDeviceType`
  is `Direct3D11` there, and the rest of SystemInfo equals the original's on the same GPU at
  feature levels 11_1 and 11_0 (`graphicsDeviceVersion` `Direct3D 11.0 [level 11.1]`, the
  DXGI adapter's name, vendor, ids and dedicated memory), except where the device does less:
  `supportsComputeShaders` and `supportsSparseTextures` are false, and the texture and
  render-texture formats the engine cannot upload or render (RGB9e5, the Crunched and `_SIGNED`
  formats, YUY2, the integer and XR render-texture formats) answer no. Neither the game nor any
  of the 38 Workshop mods with shaders uses them. This supersedes "No Direct3D renderer, by
  choice" (docs/research/unity-vs-moono.md). A device lost in play ends the game with an error,
  as on Vulkan, whether Present or a resource call (a buffer or texture made after the removal)
  reports it; the log gives `GetDeviceRemovedReason`. A call that returns `E_OUTOFMEMORY` logs
  the process's and the system's memory once.
- **D67 Destroy from the Starts after Update.** Unity's player runs pending Starts again after
  the Update pass, before LateUpdate. A Destroy one of those Starts makes is carried out after
  LateUpdate, not at the destruction point that ends the Update pass: UnityProbe's
  startpassdestroy creates, in a Start, objects without Update whose Starts destroy themselves
  or another object, and both are still there in that frame's LateUpdate and gone the next
  frame; an object with Update, started by the Update pass itself, is gone by LateUpdate. A save
  that fails to load (a building of a mod's element, the mod gone) spawns its loaded starmap
  inventories in that pass, and each destroys itself on finding the one the cluster made first.
  App.LateUpdate then runs `Game.StopBE`, which reads every SaveLoadRoot's `gameObject`, and
  loads the frontend. With them already destroyed it threw every frame, the frontend never
  loaded, and the game scene ran on over the sim grid `Sim.Shutdown` had freed until an
  AccessViolationException ended the process (issue #130). **Resolved in** `PlayerLoop.RunFrame`
  and `Lifecycle.ProcessDestroyQueueBefore`: the requests made before that pass are carried out
  where they were; those its Starts make wait for the point after LateUpdate.
- **D68 Forward rendering draws the first subshader with a forward pass.** Cartoon FX's
  shaders (Portal Network, PortalNetwork+, Spring Festival Pack, The Capsules 2.0) hold a
  ShadowCaster pass alone in their first subshader and the forward pass (BASE) with a
  ShadowCaster in their second. In the original on Direct3D 11 their materials report the first
  (`passCount` 1, pass 0 `ShadowCaster`, the shader's `passCount` 1 of 2 subshaders:
  `particles-portal-shaders`, j0010427), and the effects draw with the second's forward pass
  (`particles-portal-network`, j0010422); Unity's manual has a shader cast shadows from a
  ShadowCaster pass "in any of its subshaders or any fallback". So the material API keeps the
  active subshader, and a renderer's forward rendering (`GlDrawRecorder.Passes`, every device)
  draws `ShaderNative.ForwardSubShader`: the active subshader when it has a forward pass, else
  the first later one within the LOD that has. Ours drew nothing for these effects (no forward
  pass). No other shader in the game's data or the downloaded Workshop bundles has a first
  subshader without a forward pass.
- **D69 MonoMod's own spans over pointers.** The game's 0Harmony is MonoMod's .NET Framework
  build, with its own `Span<T>` and `ReadOnlySpan<T>` (MonoMod.Backports, System.Memory's
  portable code). Their pointer constructor refuses a T that contains references, and the test
  (`SpanHelpers.IsReferenceOrContainsReferencesCore`) counts a pointer-typed field as one (a
  pointer type is neither primitive nor a value type); CoreCLR's
  `RuntimeHelpers.IsReferenceOrContainsReferences` does not. On macOS arm64 MonoMod hooks
  CoreCLR's JIT natively and finds it by walking dyld's image list through such a span of
  `OSX.dyld_image_info` (two pointers), so the host's first Harmony patch threw "Type
  MonoMod.Core.Interop.OSX+dyld_image_info with managed pointers cannot be used in a Span" (the
  first macOS headless run). **Resolved in** `MonoModSpanPointers`, in `MonoConversions`' pass
  over the game's 0Harmony and mods' copies of MonoMod: the test answers false for a pointer
  type first. Linux and Windows never make such a span in MonoMod; `--check-types` makes one.
- **D70 Assembly.LoadFile of Managed/'s class libraries.** UniverseLib (Unity Explorer,
  3849273030) builds its type cache by `Assembly.LoadFile` of every DLL in
  `Application.dataPath/Managed` and then `GetTypes` of every assembly the domain lists.
  Measured in the original player (the assemblies listed after it ran): Mono's `LoadFile` gives
  the assembly already loaded for the class libraries Mono itself loaded from that folder
  (mscorlib, System, System.Core, System.Xml…, read in Mono's `assembly.c`: an image opened
  from the same file returns its assembly), and a second copy of everything the Unity player
  loaded (the game's assemblies, Unity's modules and packages, their libraries). CoreCLR's
  `LoadFile` loads every file again, in a context of its own: Mono's System.dll there fails to
  type-load (a TypeLoadException in `Mono.Net.Security.ChainValidationHelper`), so the type
  cache threw and Unity Explorer never started. **Resolved in** `ModAccess` and
  `AssemblyPolicy.RunsInsteadOf`: `LoadFile` of a file in Managed/ whose name the host answers
  elsewhere (the framework, our engine facades, the UI packages, the host's Steamworks.NET port
  and engine bridge) gives that assembly. One the host never loads and has nothing for (Unity's
  modules ours has no facade for, Unity's support packages, Mono's class libraries the framework
  lacks) throws FileLoadException, where Mono loads a copy: Unity's HierarchyModule bound to our
  facades fails to type-load (it names a UIElements type ours lacks). The game's own assemblies
  and libraries load as copies, as in Mono.
- **D71 MonoMod's module list on Windows.** Harmony's MonoMod finds clrjit.dll, for its JIT
  hook, in the file names of `Process.GetCurrentProcess().Modules`
  (`WindowsSystem.EnumerateLoadedModuleFiles`, on the first patch). .NET builds that list module
  by module and throws `Win32Exception(GetLastWin32Error())` when GetModuleInformation,
  GetModuleBaseName or GetModuleFileNameEx gives nothing for a module and the error is neither
  ERROR_INVALID_HANDLE nor ERROR_PARTIAL_COPY. A module those calls read no name for without an
  error throws Win32Exception(0), "The operation completed successfully". MonoMod keeps no JIT
  object after the throw, so every patch threw it: a player on Windows 10 1809 crashed at the
  host's first start-up patch (crashes#28). Mono's MonoMod path never lists modules. Which module
  that machine's list stopped at is not known (the report holds only Player.log). **Resolved in**
  `MonoModModuleList`, in `MonoConversions`' pass (D29) over the game's 0Harmony and any mod's
  copy of MonoMod: the method calls `LoadedFiles`, which gives .NET's list and, when that throws
  Win32Exception, reads this process's modules one at a time (K32EnumProcessModules,
  GetModuleFileNameW), leaving out the ones with no file name, with one log line.
  `--check-types` checks the rewrite and, on Windows, that the list read one by one holds
  clrjit.dll and only what .NET's holds. `PatchedTiering`, a tweak, also turns itself off with a
  log line when its patch throws, instead of ending start-up.
- **D72 A rewritten assembly's types in its file's order.** `Assembly.GetTypes` lists an
  assembly's types in TypeDef order on Mono and on CoreCLR (the C# compiler writes the top-level
  types, then the nested ones). Cecil's `Write` numbers a type's nested types right after it, so
  every assembly the host rewrites as it loads (a mod's for D28, D29 and the other passes, the
  game's for exact-worldgen) listed its types in another order, and Harmony's `PatchAll`
  applies a mod's patch classes in that order. Colony Cuisine (3799038247) at a U60 build it did
  not support patched its nested `FoodPresentationV2+FoodDescriptorPatch` before
  `FoodSelectionV2`, so it refused to start on another patch than in the original (its log
  named another cause). **Resolved in** `MonoTypeOrder`: `ModAccess.LoadFrom` and
  `AssemblyPolicy.Resolve` record a rewritten image's type names in its file's TypeDef order
  (read with System.Reflection.Metadata, only when the rewrite moved them), and a postfix of
  CoreLib's `RuntimeModule.GetTypes()` and `GetDefinedTypes()` and on `Assembly.GetTypes` and
  `RuntimeAssembly.DefinedTypes`, which call them (their code may hold RuntimeModule's inlined,
  compiled at a tier-up before the patches), sorts such an assembly's types back into it; types the rewrite added come
  last, and a `ReflectionTypeLoadException`'s `Types` are sorted the same way (a finalizer), its
  nulls last. `--check-types` loads a mod whose nested type Cecil moves and checks all three
  lists.
- **D73 A patch of a beforefieldinit class's type initializer.** Mono's JIT, compiling a method
  that reads or writes a static field of a beforefieldinit class (a C# class with static field
  initializers and no static constructor) not yet initialized, runs the class's initializer
  then (mini/method-to-ir.c, `mini_field_access_needs_cctor_run` with `cfg->run_cctors`). When
  a mod patches such an initializer, Harmony compiles the replacement from its code, which stores
  the class's fields: the original initializer runs, and the patched one never does. On CoreCLR
  the class is initialized at its first use, through the patched initializer. OniMulti
  (3851065026) postfixes every declared constructor of the game's `Chore`
  (`AccessTools.GetDeclaredConstructors` with no `searchForStatic`, so `.cctor` too), and its
  postfix calls a method of `__instance`, null there: it logged a NullReferenceException in
  ours and nothing in the original. **Resolved in** `MonoTypeInitializerPatches`, from
  `PatchFrames`' prefix of `PatchFunctions.UpdateWrapper`: before Harmony builds the replacement
  of the type initializer of a non-generic beforefieldinit class whose code touches its own
  static fields, `RuntimeHelpers.RunClassConstructor` runs it. A class with a static constructor
  (not beforefieldinit) is left to run patched at first use, as on Mono. `--check-types` checks
  both kinds.
- **D74 A detour's jump over a short method's unwind info.** MonoMod detours a method by
  writing a jump over the start of its code: 5 bytes (rel32), 6 (rel32 through a nearby slot) or
  14 (absolute). CoreCLR keeps a method's unwind info in the code's own allocation, right after
  the code at the next 4-byte boundary (`CEEJitInfo::allocMem`: code, read-only data, unwind
  block). A patched method whose optimized code is shorter than the jump (an empty method's 1-byte
  `ret`, a 4-byte getter; with `PatchedTiering` MonoMod's own compile is optimized) lost the
  first byte of its UNWIND_INFO to the jump: version 1 became the jump's last byte. Nothing reads
  it while the method only jumps away, until the GC suspends a thread right on that jump: the
  runtime asks whether it is in an epilog (`IsIPInEpilog`), Windows' unwinder raises
  STATUS_BAD_FUNCTION_TABLE, and its dispatch unwinds the same frame again until the stack is
  gone ("Stack overflow", exit 0xC00000FF; crashes#33, a 1-byte method at its jump, the unwind
  info's first byte 0xFF where its neighbors read 0x19). Mono keeps no unwind info beside the
  code. **Resolved in** `DetourRoom`, installed after `MonoModLog`, before any game code
  compiles: the allocMem slot of MonoMod's ICorJitInfo wrapper (D34) goes to a stub of machine
  code that raises a hot code size under 14 bytes to 14 and jumps on to MonoMod's own allocMem,
  so the unwind block follows the padding. Machine code, not a managed method: no frame between
  the JIT and MonoMod's handler, so an exception from the runtime's allocMem passes as before.
  x64 Windows and Linux (macOS hooks the JIT natively). Not covered: code compiled before
  MonoMod's hook and the BCL's ReadyToRun code. Cost: up to 13 bytes of code heap a method under
  14 bytes. `DetourRoomTests` patches an empty method and a getter and reads the unwind info
  through the code header (without the stub: at 4 bytes past a 1-byte method, its first byte
  0xFE).
- **ZEROs (2337612362) patches a method only Mono's class library has.** Its OnLoad patches
  `System.Number.FormatSingle(float, string, NumberFormatInfo)` with a prefix that widens custom
  formats with a '.' ("0.0" becomes "0.0##"), and `StringBuilder.AppendFormat(string, object)`.
  In the original (measured, `PROBE_SCENARIO=atcall`) Mono's mscorlib has that method, every
  `float.ToString` overload calls it (a postfix ran for `ToString()`, "F2", "G" and "N1"; not for
  string interpolation, which formats through the ValueStringBuilder overload), so the mod
  works. CoreLib has no such method: `float.ToString` formats through the generic
  `Number.FormatFloat<TNumber>(TNumber, string, NumberFormatInfo)`, so `AccessTools.Method`
  returns null, Harmony reports "Null method for ZEROs" and the mod is disabled. Structural, not
  shimmed: CoreLib cannot be given a method of Mono's name, so a shim would have to answer
  reflection's lookup of a Mono-internal method with another one (a redirect for this name, not
  an API) and have Harmony patch the float instantiation of a generic, precompiled CoreLib
  method.

## 3. The engine API (`OniMoono.UnityEngine`)

### 3.1 Surface rule

The public surface is **exactly** what the consumers reference, with Unity's names, member
kinds, signatures, `virtual`/`sealed`-ness, and base types, verified by `tools/ApiCheck`
(conformance gate, §9). We do not add public API Unity doesn't have. Internals are free-form.

Mods may call Unity API the game never does:

- Types they are known to need are listed in `engine-required-types.tsv`.
- Running `tools/ApiCheck` over a profile's mod assemblies finds the members they reference
  that the engine lacks.
- `scripts/apisurface.sh` (`ApiCheck --surface`) lists every public type and member of the
  shipped Unity assemblies that the engine and our packages lack, and which of them the
  Workshop builds in `out/ws` reference.

The consumer set is: `Assembly-CSharp`, `Assembly-CSharp-firstpass`, `UnityEngine.UI`,
`Unity.TextMeshPro`, `Unity.Timeline`, `FMODUnity*`, `ImGui.NET`, Steamworks.NET.

Members are implemented **completely or not at all**. A member that is not yet implemented
does not exist; the runtime then fails with `MissingMethodException`, which names it exactly,
and ApiCheck lists it. There are no `throw new NotImplementedException()` placeholders and no
silent no-ops. Where Unity's behavior is legitimately a no-op on this platform (e.g.
`Gizmos.*` in a player, `Handheld.*`), the member is implemented as that no-op with a comment
citing why.

### 3.2 Object model

- **Engine state lives in private fields of the facades and in engine records.** Each
  UnityEngine object is a facade (`UnityEngine.Object` and its subclasses, what the game sees),
  and most have an engine record too (`OniMoono.Engine.NativeObject` and its subclasses, what
  Unity keeps natively: `Engine/NativeObjects.cs`), held in the facade's `m_Native`. The
  records are being merged into the facades (docs/research/facade-merge.md):
  - Every object keeps its own identity and lifetime: its instance id, hide flags, where it was
    loaded from and its destruction flags. Its handle (`m_CachedPtr`) names its `ObjectTable`
    slot, and the table holds the objects themselves.
  - Every component keeps its own state: its GameObject's record and its lifecycle flags; every
    behavior its enabled state, its Awake/Start/OnEnable flags, its script, execution order and
    coroutines. Scripts and plain components have no record. Engine components (renderers,
    colliders, cameras, canvases…) keep their subsystem's state in a record, which reads the
    component's state through properties.
  - Every GameObject keeps its state (its component array, layer, tag, active flags, scene, its
    transform, the canvas system's answers) and has no record.
  - Every Transform keeps its local placement, its world caches and its place in the hierarchy
    (its parent, and its children in a copy-on-write array that worker threads read), and every
    RectTransform its anchoring and its rect; neither has a record. A component's link to
    it is stored untyped, so `m_GameObject` stays the only `GameObject`-typed field.
  - Assets (textures, meshes, materials, shaders, fonts…) keep their state in their records.

  The facades declare only private fields:
  - `Object`: `IntPtr m_CachedPtr`, Unity's only field, here the handle of the object's slot in
    `ObjectTable` (slot and generation packed; zero once destroyed); `NativeObject m_Native`,
    the record; and the identity fields above. There is no `m_InstanceID`, as in Unity 6.
  - `Component`: `GameObject m_GameObject` and `Transform m_Transform`, the cached `gameObject`
    and `transform`, first, then the component's state.
  - `Behaviour`: the behavior's state.
  - `GameObject`: the object's state, none of it `GameObject`-typed.
  - `Transform`, `RectTransform`: the transform's state, none of it `GameObject`-typed; the
    parent is a `Transform` and the children a `Transform[]`, and the object driving a
    RectTransform is stored untyped.
  - `MonoBehaviour`: none. Unity's has `m_CancellationTokenSource`; ours has none.

  Game code reflects over components' fields, so new engine fields on the facades keep three
  rules (`SetFontWalkTests`, docs/research/facade-merge.md, category 5):
  1. Fields on `Object`, `Component`, `Behaviour` and `MonoBehaviour` are private. A derived
     type's `GetFields(Instance|Public|NonPublic|FlattenHierarchy)` does not return them.
  2. No facade but `Component` declares a `GameObject`-typed field. `Localization.SetFont` walks
     a type's fields that way, follows a `GameObject` field into every component of that object,
     and any other field whose type differs from its class into the field's type, with no visited
     set (*runtime §7.4*).
  3. The fields form no cycle such a walk can go round. Two exist today, both reached only from
     a field declared as a base type, which the game's one walk (its confirm dialog) has none
     of: a component walked as `Component` meets `m_GameObject` first (null until the first
     `gameObject` read, which throws; set, it leads round the object's components), and an
     object with a record walked as `Object` meets `m_Native`, whose `Managed` is the object
     again.

  KSerialization's templates take a type's public fields and public settable properties up to
  `object` (OptOut) or its `[Serialize]` members (OptIn), so the facade bases give a template
  exactly what Unity's give (`SaveTemplateTests` compares them with the game's CoreModule).
- A record holds the name of an asset. **Fake-null semantics** follow Unity: `==`, `!=`, `op_Implicit(bool)` and `Equals`
  treat destroyed objects (and C#-created `UnityEngine.Object`s the engine never bound) as null;
  these checks read `m_CachedPtr` only, lock-free, from any thread. A destroyed component drops
  its link to its GameObject, a destroyed GameObject its components and transform, and a
  destroyed transform its parent and children, so one the game keeps holds nothing of its
  hierarchy.
- **The engine compares its objects by reference.** Records have no equality of their own, but
  a facade's is Unity's, under which every destroyed object equals every other. The engine's
  analyzer (`src/OniMoono.Analyzers`, `IdentityAnalyzer`) makes these build errors:
  - `==`, `!=` and `Equals` on the records of game objects and components, anywhere: written
    `is null`, `is not null` or `ReferenceEquals` (MOONO001, MOONO003). These keep their meaning
    should a record merge into its facade.
  - Unity's `==`, `!=` and `Equals` on facades in the engine's own code (MOONO002, MOONO003):
    the OniMoono namespaces of the engine and the desktop platform, and the facades' non-public
    members. Identity is written `is null` or `ReferenceEquals`, liveness as the bool conversion
    (`!obj`, `if (obj)`). The facades' public members, Unity's packages and the host keep
    Unity's operators, as game code does.
  - Hashed collections, `EqualityComparer<T>.Default` and LINQ's set operators keyed by either,
    with the default comparer (MOONO004): they take `ReferenceEqualityComparer.Instance`.
  - `List`/`Array` searches by `Equals` (MOONO005): `ByReference.IndexOf`, `Contains`, `Remove`.

  A site that means Unity's equality says so with `#pragma warning disable` and a reason.
  `IdentityCollisionTests` puts two behaviors whose keys' hashes collide through the phase lists,
  and `DestroyedFacadeRetentionTests` checks that a destroyed facade the game keeps holds nothing
  of its object's hierarchy.
- Value types used by saves keep Unity's exact field shape: `Vector2/3/4` (`x,y,z,w` public
  fields), `Color` (`r,g,b,a`), `Color32` (`r,g,b,a` bytes), `Quaternion` (`x,y,z,w`), and **no
  public settable instance properties** on `Color32`/`Vector4` (KSerialization's OptOut rule
  would serialize them). No full type name we define may also exist in a game assembly.
- `GameObject` owns an ordered component list; `Transform`/`RectTransform` is always first.
  `GetComponent*` matches by assignability, including interfaces, in component order.
  Lookups are cached per (GameObject, Type).
- **Activation and messages** follow Unity's player semantics (*usage §3*):
  - Message methods (`Awake`, `OnEnable`, `Start`, `Update`, `LateUpdate`, `FixedUpdate`,
    `OnDisable`, `OnDestroy`, `OnApplicationFocus/Quit`, `OnRenderImage`, `OnPreCull`,
    `OnPostRender`, `OnRectTransformDimensionsChange`, `OnTransformParentChanged`,
    `OnBecameVisible/Invisible`, `OnValidate` (editor-only: never), `OnGUI`, …) are discovered
    per type **by name, most-derived declaration only, any accessibility**, and bound once into
    open delegates. A base implementation runs only if the derived one calls it.
  - `Awake` runs when a component's GameObject first becomes active in hierarchy (or at
    load/instantiate time if already active), then `OnEnable`. `Start` runs before that
    component's first update callback, at the next Start pass or that callback, whichever
    comes first (§3.3).
  - Activation and deactivation recurse in Unity's order (Awake/OnEnable for the whole subtree,
    parent first; OnDisable children-first when deactivating). Deactivation, and the same step
    of a destruction, walks the subtree: an object's `activeInHierarchy` turns false when the
    walk reaches it, then its children are walked, then its own `OnDisable`s run. While one
    object's `OnDisable` runs, its later siblings still read active, and deactivating one of
    them disables it there and then (UnityProbe's deactorder; the details panel's storage rows,
    issue #23).
  - `Destroy` is deferred to the end of the frame; `DestroyImmediate` is synchronous,
    children first, with `OnDisable` then `OnDestroy`. The GameObject passed to either turns
    inactive itself (`activeSelf` false) before its subtree's callbacks, its descendants keeping
    their own flag, and a component destroyed alone leaves its object active (UnityProbe's
    destroyflags): `KMonoBehaviour.OnDestroy` releases the object's `KObject` event system only
    on `!activeSelf`. A `Destroy` made by an `OnDestroy` while requests are carried out waits for
    the next destruction point (UnityProbe's destroycascade), and one made by a Start of the pass
    after Update waits for the point after LateUpdate (D67).
  - Exceptions in a message are logged through `Debug.LogException` and do not stop the frame,
    as in Unity.
- **Script execution order** comes from `MonoScript.m_ExecutionOrder` in
  `globalgamemanagers.assets`. For a type no MonoScript describes (a mod's), it comes from its
  `[DefaultExecutionOrder]`, inherited, as Unity's player applies it (UnityProbe's execorder).
  Within one order, update order is the order components' activation began (or they were
  enabled later), matching Unity's behavior list. A behavior disabled and enabled again while a
  pass runs counts as enabled later: it gets no callback in that pass and joins its order's
  list at the end (measured in the original: Dynamic Window Height's handler, disabled and
  enabled again by a selection made from `Global.Update`, got no Update in that frame). Pending `Start` calls are not sorted by it:
  they run in the order the behaviors were scheduled (became active and enabled), as Unity's
  delayed-call queue does.
- `ScriptableObject` and `MonoBehaviour` instances are created with
  `RuntimeHelpers.GetUninitializedObject` + the parameterless constructor, as Unity does
  (field initializers run, then deserialization overwrites serialized fields). A class without
  one is created with no constructor run at all, its base classes' and field initializers
  included, and nothing is logged (UnityProbe's missingtypes; Trash Cans' components have only
  a constructor taking a state).
- **Costs at ONI's scale.** A late-game colony holds hundreds of thousands of objects, most of
  them scene roots (buildings, items, critters), and creates, destroys and re-parents them
  constantly (an item stored is parented to its storage). Therefore:
  - Scene roots are an ordered slot list (`SceneRoots`: constant-time removal, compaction into
    a new array, enumeration safe against it).
  - Per-frame walks cache what they look up per GameObject against its copy-on-write component
    array (`UiParts` for the canvas walk).
  - A transform's child list is copy-on-write too, but with spare slots once a parent grows at
    run time. An append fills the next spare slot, which no list read before has. So the
    game's popup texts (a parent of thousands of children, one added per new popup) no longer
    copy the list each time.
  - Searches by type (`FindObjectsByType`) walk the scenes and skip inactive subtrees when
    inactive objects are not asked for.
- **Per-frame allocation.** ONI issues ~1,700 draws a frame (most through `Graphics.DrawMesh`) and
  rebuilds several meshes every frame, so the render path allocates almost nothing per draw:
  - Draw items, draw lists and canvas batches are reused frame to frame
    (`FrameRenderer.NewDrawItem`, `NewDrawList`; valid until `EndFrame`).
  - Queued meshes are values.
  - `DrawMesh` shares the property block's sheet with the queued draw until the frame renders.
    A later change moves the block to a copy (`PropertySheet.SharedEpoch`).
  - The device's per-draw inputs come from the recording frame's arena (`FrameArena.Next`),
    with their command delegate made once.
  - Mesh uploads hold the mesh's own arrays, which are never written once published
    (`MeshNative`).
  - Colors given as bytes stay bytes.
- **Resolved once, not per draw.**
  - Program variants are selected once per material, pass and draw keyword list while keywords
    are unchanged (`MaterialNative.Variants`).
  - What a material and the global properties give a program (uniform values, block bytes,
    sampler textures, pass state) is resolved once per their versions (`MaterialValues`). A
    draw resolves only its per-draw values and what its own block overrides.
  - Render queues and `_ST` property ids are parsed once.

### 3.3 Player loop

One thread, Unity's order (*usage §1.3, §3.5*), driven by `OniMoono.Host`:

```
Initialization  time update (Time.*), pending scene-load completion
EarlyUpdate     platform events → Input state; Screen size changes
                Start pass
FixedUpdate     0..n steps (accumulator, maximumDeltaTime clamp), each followed by a Start pass;
                coroutines WaitForFixedUpdate; Destroy carried out
Update          Update; Start pass (ScriptRunDelayedDynamicFrameRate); Destroy carried out;
                coroutines (null, WaitForSeconds, custom yields).
PreLateUpdate   Animators (DirectorUpdateAnimationBegin/End); LateUpdate; Start pass; Destroy
                carried out
PostLateUpdate  Canvas.willRenderCanvases (uGUI layout/graphic rebuild) → render all cameras
                → screen-space-overlay canvases → WaitForEndOfFrame coroutines → present
```

Quit (`Application.Quit`, closing the window, or `--frames N` in test runs) runs in this order:

1. A requested quit is put to `Application.wantsToQuit` at the end of its frame, after
   WaitForEndOfFrame, each handler in turn. One that answers false cancels it and the rest are
   not asked. One that throws is logged and counts as agreeing.
2. `OnApplicationQuit` goes to every active behavior.
3. `Application.quitting` runs (a handler's exception ends it), and unsaved PlayerPrefs are
   written.
4. Saves still being written in the background are finished. The window answers the system
   meanwhile.
5. The window is hidden, and the graphics device's threads finish what they were handed and
   stop. Nothing is drawn after this.
6. Every scene is unloaded (OnDisable/OnDestroy), as in Unity's player. The null device stands
   in for the graphics device, so destroying an object releases no GPU object.
7. A save one of those callbacks started is finished, then the log is closed.
8. The process ends with `_exit(code)` (`TerminateProcess` on Windows): game threads may still
   be inside native plugins (SimDLL worldgen), and running the plugins' static destructors
   under them crashes or deadlocks.

GPU objects, contexts, swap chains and windows are not released one by one at a quit: the
system takes them back when the process ends, and releasing them only made the quit longer
(the window sat unresponsive meanwhile). The log's `Quit` lines give each step's time, the
callbacks' share and the process's memory (`ONI_QUIT_STATS=1` adds the script types whose
OnDisable and OnDestroy took longest).

The game registers no `ProcessExit` handlers.

Pending Starts run in the order they were queued, as Unity's delayed-call queue does, not by
script execution order. A behavior is queued when its activation begins, before its Awake (or
when it is enabled later). Both were measured in the original player: a large save's World
(order 6) starts before Game (order -10), and an object an Awake creates starts after its creator
although it is enabled first. (Loading a save, Game's Awake creates the screens, among them the
new-colony screen; Game starts first and destroys that screen, whose Start would otherwise name
the colony anew and move its saves to a new folder.)

A Start pass runs the Starts queued before it began; those queued meanwhile (objects a Start
creates) wait. FixedUpdate, Update and LateUpdate start a member whose Start is still pending
just before its first call, so it starts ahead of pending behaviors without that message. A
behavior also takes its place among the update callbacks when its activation begins: a
component that an Awake adds (the game's `MyCmpAdd`) is enabled before its adder but updates
after it. All of this was measured in the original (UnityProbe scenarios 13 to 19). The game
depends on it: SaveLoader loads a save from a Start, so the Duplicants' StandardWorker starts
before their other components and spawns their MinionIdentity before their KPrefabID. A dead
Duplicant thus enters `Components.LiveMinionIdentities` and is removed again once its KPrefabID
restores the Dead tag, and that removal reorders the list.

Destroy is carried out at three points, measured in the original (UnityProbe's destroy phases
and scenario 20): after the fixed steps, after the Start pass that follows Update, and after
LateUpdate's. A call made later in the frame waits for the next frame's Update. The Start pass
comes first, so its Starts still find what Update destroyed, and a pending Start runs on a
descendant that Destroy left enabled before its OnDestroy. Loading a save, Game's Start (just
before its first Update) destroys the new-colony screen, whose CharacterContainers register in
their Start and unregister in OnDestroy.

An Awake that destroys its own GameObject while the object activates leaves nothing of it to
start, measured in the original (UnityProbe's `PROBE_SCENARIO=awakedestroy`):

- That behavior and the ones awake before it get OnDisable at once (the destroying one without
  an OnEnable).
- The ones not awake yet, the object's and its direct children's, still get Awake reporting
  `enabled = false`.
- No OnEnable or Start follows, and all of them get OnDestroy.

An object destroyed while inactive and activated before its destruction gets the same: Awake,
disabled, then OnDestroy. The game depends on it: PlantBranch, from KPrefabID's Awake, destroys
a tree branch whose cell is taken, and a started KPrefabID would start the branch's other state
machines without it (issue #45).

Coroutines are Unity's state machine:

- `StartCoroutine` advances an `IEnumerator` immediately.
- Nested `IEnumerator`/`Coroutine` yields wait for the child.
- `CustomYieldInstruction` is re-polled each frame via `keepWaiting` (the shared cached
  `WaitForSecondsRealtime` instance must behave exactly as Unity's managed implementation
  does).

### 3.4 Serialization and assets

**Readers (`OniMoono.Assets`)** parse SerializedFile v22 (big-endian header, little-endian
data), UnityFS bundles (LZMA, LZ4/LZ4HC block and blocks-info compression), `.resS`/`.resource`
streaming, and resolve PPtrs (`fileID` → externals, `pathID`). Built-in files map to
`OxygenNotIncluded_Data/Resources/`.

**Native classes** (GameObject, Transform, Material, Shader, Texture2D, Sprite, SpriteAtlas,
Mesh, TextAsset, Font, Canvas, CanvasRenderer, Camera, RectTransform, VideoClip, AnimationClip,
AnimatorController, ParticleSystem, …) are read with the **Unity 6000.3.5f2 release type
trees** (`cache/typetree/InfoJson_6000.3.5f2.json`, vendored into the repo as a compressed
resource), because player files strip type trees. A generic type-tree walker produces a typed
field view; per-class "binders" copy fields into engine objects. Every object must consume
exactly its byte size; a mismatch is an error, never ignored.

**Script classes (MonoBehaviour / ScriptableObject payloads)** have no type tree. We build the
layout from the **actual managed type** following Unity's serialization rules:

- Serializable fields are instance fields that are public or `[SerializeField]`, not
  `[NonSerialized]`, not static/const/readonly, and of a serializable type.
- Serializable types are primitives, enums by underlying type, `string`, `UnityEngine.Object`
  subclasses as PPtr, `[Serializable]` non-abstract classes/structs (generic allowed), arrays
  and `List<T>` of these (no nested collections), and Unity's built-in serializable structs:
  Vector2/3/4(Int), Quaternion, Matrix4x4, Color, Color32, Rect(Int), Bounds(Int), LayerMask,
  AnimationCurve, Gradient, RectOffset, GUIStyle, Hash128, ….
- The depth limit is 10.
- `[FormerlySerializedAs]` is irrelevant for reading (names come from our layout, the data has
  none).
- Alignment follows Unity's rules (4-byte align after bool/byte/char/short runs, after strings
  and arrays).

The exact-size check over all ~18.8k MonoBehaviours in the build is the proof that the rules
are right.

The layout builder is shared by three users: **file deserialization, `Object.Instantiate`
cloning, and `JsonUtility`**. Cloning is serialization-shaped, not a shallow copy:

- Only serialized fields are copied. Non-serialized fields of the clone keep their
  constructor/initializer values.
- References to objects inside the cloned hierarchy are remapped to the clones. External
  references are kept.
- The serializer has no null, so a null string, array, list or serializable class is `""`,
  empty or a new instance in the clone (measured in the original player; issue #17).
- `ISerializationCallbackReceiver` hooks run (`OnBeforeSerialize` on the source,
  `OnAfterDeserialize` on the clone).

A script's field copy is compiled once per type, as is the copy of each serializable struct
or class and of each array or list element type (`Cloner.CompositeCopier`, `ElementCopier`).
The game's structs (`Tag`, `HashedString`, `CellOffset`) are copied as values, without the
boxes and reflection the clones of resource chunks spent most of their copying on. A struct's
callbacks are called on the struct itself; the copy keeps their changes and the source does
not, as with the box they used to run on.

**Loading model.** Scenes (`level0..2`) are loaded in full on `SceneManager.LoadScene`.
Other files load objects **lazily by PPtr**: an object is materialized the first time it is
referenced, with its dependencies. `Resources.Load` uses the `ResourceManager.m_Container` map;
`AssetBundle.LoadFromFile(Async)` mounts a UnityFS archive as additional files. Its nodes
(`NodeData`) are windows on the archive's data. A bundle of LZ4 blocks (U60's: 131 KB each) is
read as Unity reads one: its file is mapped and each read decodes the blocks it covers
(`ArchiveBlocks`), a block read whole straight into the reader's buffer, the ends of a read
through one cache of decoded blocks for all bundles (`BlockCache`: 33.6 MB at most, emptied after
10 s without reads). A serialized file's reader copies its object's bytes out; texels are copied
out as before. Any other bundle (LZMA as U59's, every block stored, one block) and
LoadFromMemory/LoadFromStream bundles are decompressed whole into one array. The bytes are the
same either way; `ONI_BUNDLE_BLOCKS=0` decompresses every bundle whole, and
`ONI_BUNDLE_BLOCKS_VERIFY=1` also decompresses the block-read ones whole and compares each read
(`bundle blocks:` lines).
`Resources.UnloadUnusedAssets` releases GPU resources of unreferenced loaded assets.

### 3.5 Rendering

**Devices: Vulkan 1.3 by default, OpenGL 4.5 core as the fallback, Vulkan through
`Vulkan/Vk.Generated.cs` and OpenGL through `Gl/GlNative.cs`, both in GLFW windows; on Windows Direct3D 11 as well.** Every shader ships as GLSL 150 text produced by Unity's HLSLcc,
as SPIR-V for Unity's Vulkan player and, in the Windows build, as DXBC for its Direct3D 11
player, each with per-variant parameter tables (*assets §5*). The OpenGL device runs the GLSL
text, the Vulkan device the SPIR-V (D54) and the Direct3D 11 device the DXBC (D66). No shader is
hand-ported or recompiled, so every Klei visual effect keeps its exact logic, and the Vulkan and
Direct3D 11 devices render the OpenGL device's pixels. Only mods' shaders without SPIR-V U60
reads are compiled from their GLSL (*Shaders without U60's Vulkan programs* below).

The renderer option (`--renderer auto|vulkan|opengl|d3d11`, settings.json's `renderer`, the
Moono Tweaks screen's "Renderer" row, which offers auto, Vulkan, Direct3D 11 (Windows only, an
opt-in) and OpenGL; `Renderers.Open`)
picks one:

- **auto and vulkan** try Vulkan first. Any failure to start it (no loader, no GPU with dynamic
  rendering and synchronization2, no surface or swapchain for the window) releases what was
  made and opens an OpenGL window instead. Player.log names the renderer and why
  (`renderer: Vulkan (auto, default)`, `renderer: OpenGL (Vulkan unavailable: …)`).
- **An old C++ runtime** (Windows) is such a failure too: an MSVCP140.dll older than 14.40,
  when the player's vma.dll imports it. From MSVC 14.40 the `std::mutex` constructor is
  constexpr, and an older runtime faults on VMA's first lock
  (#126). The reason names the version and the Visual C++ Redistributable. The Windows builds
  ship libraries built from source with the static C runtime (`scripts/build-native-libs.sh`), which import no MSVCP140.dll, so the
  check passes there whatever the machine has.
- **On Windows auto also tries Direct3D 11:** Vulkan, Direct3D 11, then OpenGL. Direct3D 11
  comes first when the GPU Vulkan's choice picks (a discrete GPU first, or `--gpu`) is
  VK_PHYSICAL_DEVICE_TYPE_INTEGRATED_GPU: Vulkan then stops before its device and the order is
  Direct3D 11, Vulkan, OpenGL (`Renderers.Open`). The renderer line says which order and why.
  The order is measured ([PERFORMANCE.md](PERFORMANCE.md#direct3d-11-against-vulkan)): Direct3D
  11 is slower than Vulkan on the RTX 3090 and faster on an AMD iGPU (the user's decision,
  2026-11-25). `--renderer d3d11` tries Direct3D 11 first and goes on as auto when it cannot
  start (*The Direct3D 11 device* below).
- **When OpenGL cannot start either** (the last renderer), the game does not start: a message
  box (Windows) or dialog (Linux, macOS) lists each renderer's reason, asks for a working
  graphics driver (a restart after a driver update) and names the log, and the player exits with
  code 1 (`renderer: none could start (…)` in Player.log). oni-moono-crashes#25: an NVIDIA
  driver whose Vulkan driver found no GPU and whose GLX refused every context (`BadValue`, as
  GLX does for an indirect context the X server does not allow) ended in an unhandled exception
  before.
- **auto also refuses** software Vulkan devices (Mesa's lavapipe: the OpenGL driver is hardware
  there, under WSLg Mesa's d3d12), the drivers on a short deny list and a start the guard below
  recorded as crashed. `--renderer vulkan` takes all of them.
- **Unity's launch options** choose too, as the U60 player reads them (measured on 761211,
  Linux, U60 QA spec P2): `-force-glcore` and `-force-opengl` are `--renderer opengl`,
  `-force-vulkan` is `--renderer vulkan`, and `-force-d3d11` ("Force the application to use
  Direct3D 11 for rendering", Unity's Windows player arguments) is `--renderer d3d11`. The later
  of these and `--renderer` wins. `-force-feature-level-11-0` makes the Direct3D 11 device at
  feature level 11_0 alone, as the original's does then.
- **Software devices.** Unity's player also refuses a CPU Vulkan device ("Vulkan detection: 0",
  then OpenGL Core), as auto does. One difference is deliberate: where the only Vulkan device
  is a software one, Unity's player given `-force-vulkan` exits ("Forced renderer 21 is not
  supported, exiting"), while ours runs on that device, as the option asks.

**Starting** (`VkStartGuard`, `VkDenyList`, as Firefox's DriverCrashGuard and Unreal's
DriverDenyList).

- **The guard's line.** Once the GPU is chosen and before its device is made, a line
  `starting KEY` goes into `vulkan-start-guard.txt` in the player's cache folder. KEY names the
  GPU (vendor and device ids), the driver's version and Moono's build (the host's informational
  version).
- **A good start.** When the first 60 frames are presented (the first pipelines built and
  presents done), or the game ends cleanly before that, the key's lines go.
- **A bad start.** A `starting` line found at the next launch is a start that never got there
  (a crash, or a hang the user ended). It becomes `crashed KEY`, and auto starts that key on the
  next renderer (Direct3D 11 on Windows, else OpenGL) with the reason in the log, for as long as
  the GPU, driver and build stay the same.
  Another one tries Vulkan again.
- **What the bad start logged** (crashes#49). Each start logs `start-up guard: starting KEY`.
  When the next launch finds the unfinished line and Player-prev.log holds that log line, the
  log's last 40 lines go into `NAME-last-run.txt` beside the guard's file. Every start the record
  turns away writes them into Player.log, so a crash report on the next renderer still says why
  the first one was skipped. A clean start with the key deletes the file. The same applies to
  each guard file (Vulkan's instance and device, Direct3D 11's).
- **The instance's guard** (#139). A start can also end before any GPU is known: in the loader
  while it makes the instance or lists the GPUs, where it runs the implicit layers (overlays)
  and every installed driver. So from before the loader is touched until the GPUs are listed, a
  second file, `vulkan-instance-guard.txt`, holds `starting instance loader VERSION`
  (System32's `vulkan-1.dll` version), with the same rules: under auto a start that never got
  past it goes on to the next renderer until the loader changes (a Vulkan runtime or driver
  update). Its key leaves out Moono's build (#148): a crash there is an overlay's layer or a
  driver, which a Moono update doesn't fix, and with the build in the key every update crashed
  such players once more. Lines from v2026.11.30.01, `instance loader VERSION build BUILD`,
  count for that loader version whatever the build. To retry sooner, set Moono Tweaks' Renderer
  row to Vulkan (or start with `--renderer vulkan`); a clean start clears the record.
- **`--renderer vulkan`** always tries Vulkan, and its clean start clears the key.
- **A clean fallback** (Vulkan unavailable) leaves no line.
- **Out of video memory.** A run whose device ran out of video memory, at any time, leaves
  `out of memory KEY`, kept when the start is cleared, and auto starts that key on the next
  renderer as for a crash. VMA has tried every memory type the resource allows by then, and on
  Vulkan eviction found no room (*Over budget* below). The failed allocations stay engine faults,
  and the run goes on. (#114: AMD's 25.8.1 driver for Vega iGPUs offered a
  1.9 GB device-local heap, and textures and the back buffer could not be made before the menu.)
- **Later failures.** Otherwise the guard is not consulted for anything that happens later. A device lost
  in play, or presenting that fails for good, quits the game with an error naming Vulkan, Moono
  Tweaks' "Renderer" row and `--renderer opengl` and giving the log's path, and the next start
  tries Vulkan as before.
- **The deny list,** under auto only: Intel's Windows drivers older than 101.5333 (the
  threshold Unreal's DriverDenyList uses; Intel's Windows `driverVersion` is
  `major << 14 | build` of the driver's last two version fields, as vulkan.gpuinfo.org decodes
  it), and Mesa's Dozen (Vulkan over Direct3D 12) on any system.

GL 4.5 is available on Linux drivers and on WSLg hardware via Mesa d3d12 (verified: GL 4.6 core
on an RTX 3090 with `GALLIUM_DRIVER=d3d12`).

**Shader runtime (`OniMoono.Graphics`).**

- **Read from `SerializedShader`:** properties, subshaders, passes, tags, render state
  (blend/ZTest/ZWrite/Cull/ColorMask/Stencil/Offset, each either a constant or a reference to a
  material property, e.g. `[_SrcAlpha]`), keyword space, and the platform-15 program blobs
  (LZ4).
- **Variants.** For each pass, variant selection matches Unity's (local+global enabled keywords
  → best matching subprogram).
- **Programs** are compiled and linked on first use and cached by (shader, pass, variant).
- **Uniform binding** follows the subprogram's `SerializedProgramParameters`: vector/matrix
  params by name and array size, textures by name → sampler unit, constant buffers with member
  offsets, built-in `unity_*`/`hlslcc_mtx4x4*` matrices.
- **Fixed-function GLSL helpers** Unity injects (`#ifdef VERTEX`/`FRAGMENT` sections) are split
  exactly as Unity's GL device does.

**Engine renderer (`OniMoono.UnityEngine`, Rendering namespace).** Unity's built-in forward
renderer, restricted to what the game uses (*usage §1*):

- Cameras render in ascending `depth`; per camera: `OnPreCull` → cull (layer mask, Renderer
  enabled/visible) → sort (opaque front-to-back by queue, transparent back-to-front along view
  Z for `TransparencySortMode.Orthographic`, ties in submission order) → command buffers at
  their `CameraEvent`s → draw → `OnRenderImage` chain (component order, temporary RTs) →
  `OnPostRender`.
- Culling walks the cull candidates (enabled renderers on active objects, one list per layer)
  of the layers in the camera's mask.
  - Beside each candidate the list keeps its world bounds (`CullCache`), made at its first
    visit and kept until something they were made from changes: bounds or local bounds assigned
    to the renderer, the transform's world matrix (marked in `MarkDirty`, so a parent's move
    counts), the GameObject's components (a filter added or removed), the filter's mesh, and
    that mesh's bounds (to other bits) or destruction. Each mesh keeps the renderers that read
    its bounds.
  - Joining the candidates or another layer's list makes them again.
  - Renderers whose geometry does not notify (sprites, particles, lines, text meshes) have
    theirs made at every visit, as before.
  - A pass over kept bounds reads the lists' arrays alone and looks at a renderer (its flags,
    then its draws) only when its box is in view. The same renderers are drawn in the same
    order.
  - `ONI_CULL_CACHE=0` makes every visit make them. `ONI_VERIFY_CULL_CACHE=1` makes them afresh
    at each visit too and logs any difference.
- Per-frame buffers are reused only under an owner's rule, each with a verify mode (qa.sh's
  verify stage runs them):
  - A mesh's channel and index arrays are the mesh's own. One it has published is never written
    until the device has run every upload that could hold it, and only then reused.
    - A setter's array can be longer than the data (a mesh rebuilt each frame with another
      vertex count keeps its larger arrays, new ones at a size class). `VertexCount` and each
      submesh's `IndexCount` say how much is the mesh's, every reader goes by them, and the
      getters copy exactly that many.
    - `ONI_VERIFY_MESH_REUSE=1` checksums each upload's data when it is recorded and again on
      the GL thread before it is copied.
    - A mesh never drawn (uGUI's shared worker mesh, a TextMeshPro text's) keeps up to 32 spares
      for 120 frames, others 16 for 4: its fills alternate between elements of every size.
    - `Clear` keeps the submesh list and its first submesh, emptied as a new one is.
  - A canvas renderer's copy of its mesh (`SetMesh`) is the renderer's. Its UV, normal,
    tangent and index arrays are also its baked mesh's channels.
    - The copy is let go of when the baked mesh moves on to a newer one, and at once when it
      was never baked (so in no upload). The copy the renderer still has is never let go of: a
      later `SetMesh` of the same mesh unchanged takes it again.
    - Its arrays, and the baked positions and colors a rebake replaces, go to a pool every
      canvas renderer shares (`CanvasArrays`, by element type and length). A later copy of that
      length, any element's, takes one once every upload of the mesh it was baked into, posted
      by then, has run. One unused for 120 frames is dropped. Most elements rebuild less often
      than the 4 frames a mesh keeps its own spares, or at another length.
    - A channel whose values all have the same bits (uGUI's unused UV sets, its default normal
      and tangent, a plain image's color) is one array that every copy of its length and value
      shares, and never goes back to the pool.
    - The copy is emptied, so a stale reader fails rather than read reused arrays, and is the
      renderer's next copy (only the renderer's current and baked copies are compared by
      reference).
  - A merged canvas batch (a run of draws of the same state, a nested canvas's shared mesh)
    writes into arrays of its mesh's own, from its spares: every value up to the counts is
    written, zeros where a part lacks a UV set the others have.
    `ONI_VERIFY_MESH_REUSE=1` covers both: the uploads' checksums, and the NaN fill of the
    merged mesh's reused arrays.
  - Instantiate's clone map and the lifecycle walks' lists (activation, destruction) are kept
    for the next call; a call started from a callback of another (Awake, OnEnable,
    OnAfterDeserialize) takes its own.
  - A transform's child list (`ChildList`) is an array and a count; a list read keeps the
    count it was read with. Slots below a count once given out are never written again: an
    append writes the next spare slot, and a removal, insertion or replacement makes a new
    array (a parent that had spare slots keeps some). `ONI_VERIFY_CHILD_LISTS=1` checks at each
    append into a spare slot that it and the slots after it are empty.
  - Upload records (mesh and texture), immediate draws' vertex data and the arena's other
    command data belong to the frame they were recorded in and are reused once the GL thread
    has run it; a record carries a generation its command checks.
  - A property block's sheet that a queued draw shares is retired with its render epoch when
    the block moves to another, and a sprite's or a blit's per-frame sheet at once; a sheet
    retired in epoch E is free once epoch E + 2 begins (queued draws are drawn by the end of the
    next epoch, and only draw recording reads sheets). `ONI_VERIFY_PROPERTY_SHEETS=1` holds free
    sheets back longer, marked, and reports a draw recorded with one. A new property block's
    texture store is made with room for an animation batch's textures.
  - A material's values keep a pass state per pass, kept across value changes that resolve it
    to the same bits; `ONI_VERIFY_PASS_STATES=1` resolves each kept one afresh and compares.
  - Passes over a list their callbacks may change (particle systems, cameras, canvases, moved
    rects, pending Starts) copy it into an array the pass keeps (`ListSnapshot`), cleared after
    it. A pass started from inside one gets its own. Also kept or made once:
    - The phase delegates' invocation lists are made once per delegate.
    - The update phases iterate an array of their execution-order lists.
    - Coroutine waiter lists swap rather than being made anew.
    - A camera's image-effect list, the canvas batcher's run list, the canvas walk's mask
      renderers and a nested canvas's submeshes are kept.
    - `Canvas.willRenderCanvases` and `preWillRenderCanvases` keep their handlers in a list
      (`DelegateList`) with a multicast delegate's rules (append, remove the last matching run,
      call those there were when the call began, stop at an exception). Every TextMeshPro text
      joins the first when enabled and leaves it when disabled, which copied every other text's
      handler each time.
    - `GetTemporary` looks its pool up with a description it keeps, making one only for a
      texture it creates.
    - A render texture's single-target array is its own (`RenderTargetBinding.Of`), and the GL
      device records the same target object again for the same texture or the back buffer at
      the same size: the GL thread only reads them.
- Draw sources: `MeshRenderer`+`MeshFilter`, `SpriteRenderer`, `ParticleSystemRenderer`,
  `LineRenderer` (mods' lines: its strip as Unity's BakeMesh measures it, corners mitered; rounded
  corners and caps are drawn square), `CanvasRenderer` (world-space and screen-space-camera
  canvases), and the per-frame `Graphics.DrawMesh` queue (cleared after the frame; `camera`
  argument restricts it).
- Unity's built-in shader constants are maintained per draw/camera (`unity_ObjectToWorld`,
  `unity_MatrixVP`, `_ProjectionParams`, `_ScreenParams`, `_Time`, `_ZBufferParams`, …) with GL
  clip-space conventions as Unity's GLCore device sets them.
- On Windows the original draws with Direct3D 11, whose projection into a render texture has y
  negated (`_ProjectionParams.x` -1) so that the texture's rows come out in OpenGL's order, and
  whose programs are compiled with UNITY_UV_STARTS_AT_TOP. Measured on Windows (U59 and U60,
  `issue-47-missile-trail`'s world shots), the original on Direct3D 11 and on `-force-glcore`
  differ in 17 % of the pixels by more than 40 levels (56 % by more than 8), and ours on OpenGL
  matched the GLCore one exactly. The two causes, from the game's GLCore programs traced from
  their projection products to what their fragment stages read and compared with the Direct3D
  11 programs (all shaders of U59 and U60, the DLC bundles included):
  - *Clip-space coordinates (drawn as Direct3D does).* `Klei/Stars`, the space and nebula
    background drawn into the base camera's render texture, takes its layers' coordinates from
    clip y, so on Direct3D 11 they sit mirrored about the screen's middle row. It is the only
    program that does: ComputeScreenPos (`_ProjectionParams.x`) and ComputeGrabScreenPos
    (UNITY_UV_STARTS_AT_TOP) come out the same on both, and no fragment stage reads its pixel
    position. On Windows the device draws `Klei/Stars` as Direct3D does (`Direct3DClip`): into
    a render texture its program reads the projection with y negated and `_ProjectionParams.x`
    -1, and after its own main its vertex stage turns gl_Position's y back, so only the
    coordinates change. Ours on OpenGL against the original on Direct3D 11 went from 17 % to
    0.5 % (more than 40 levels) on those shots.
  - *The animations' light row (read as Direct3D does).* `Klei/BatchedAnimation`,
    `Klei/BatchedAnimationHuman` and `Klei/BatchedAnimationConduit` turn their pixel's world row
    into `1 - y / height` in their GLCore text only, from a world position their vertex stage
    gives unturned, so on GLCore buildings, plants, critters, Duplicants and conduits are shaded
    by the light at the world position mirrored about the world's middle row: lights on screen
    there (Beakons in a tank above a farm) make animations far from any light brighten and
    darken as they move (issue #76). On Windows the device drops that turn (`AnimationLight`): a
    building's light-gray parts, which varied by up to 13 levels on `-force-glcore` and in ours,
    vary by none, at the original's Direct3D 11 levels. With the conduits' turn dropped too, the
    pixels more than 40 levels off the original's in `gl-lightpool`'s power overlay went from
    0.41 % to 0.22 %.
  - *GLCore-only `1 - v` (kept: GLCore parity).* About 16 Klei shaders read the property pages
    `Klei/TexturePage` writes, which the two APIs store turned over, at `1 - v` in their GLCore
    text only. The same coordinates also read textures the CPU uploads, whose rows both APIs
    store alike, so GLCore looks those up mirrored about the world's middle row and Direct3D 11
    does not: `_WorldZoneTex` (SubworldZoneRenderData) in `Klei/GasTest`,
    `Klei/PostFX/LightBufferCompositor`, `Klei/Substance` and `Klei/TiledBlock`, and
    `_ExposedToSunlightTex` (an externally updated PropertyTextures texture) in `Substance` and
    `TiledBlock`. OpenGL keeps the GLCore result, which is what the original draws on OpenGL;
    Vulkan runs Unity's own programs and matches Direct3D 11 (Vulkan, Conventions). In those shots it leaves space about 10 % brighter than the original on
    Direct3D 11 (27 % of the pixels by more than 8 levels, 0.5 % by more than 40), tiles and UI
    alike. Still to classify (read at the GLCore `1 - v`, source not yet checked): `Klei/Liquid`'s
    `_LiquidDataTex`, `_MaterialDataTex` and `_SolidLiquidGasMassTex`; `LightBufferCompositor`'s
    `_RadHaze1Tex`, `_BlurredTemperature` and `_RadiationTex`; `_LightBufferTex` in
    `Klei/AnimationSimple`, `Klei/Biome/Unlit Transparent`, `Klei/ConduitBall` and
    `Klei/TiledWall`.

  Linux is unchanged: the original there is GLCore. Metal (a macOS port) also renders into
  render textures with the projection flipped and UVs starting at the top, as Direct3D does, so
  both apply there and are to be measured against the macOS original.
- *Duplicants from 16 atlases (`fix-duplicant-atlases`, a bug of the game's).* A Duplicant drawn
  from more than 13 atlas textures (hat, outfit, a mod's face and hair parts, the animation it
  plays) shows solid red boxes on parts of its body in the original: the game gives the
  Duplicants' material 13 atlases and `Klei/BatchedAnimationHuman` reads `atlas0` to `atlas12`,
  drawing a part of any other red. With the tweak on, every renderer edits the program Unity
  ships for it in place, adding `atlas13` to `atlas15` after the program's last texture and their
  branches before the red one, read with `atlas12`'s sampler (no new sampler): OpenGL the GLCore
  text (`HumanAtlases`, where the driver has 19 texture units a fragment stage and 23 a program),
  Vulkan the SPIR-V (`HumanAtlasSpirv`: disassembled, edited and assembled with SPIRV-Tools,
  validated, checked against the per-stage descriptor limits), Direct3D 11 the DXBC
  (`HumanAtlasPatch.Dxbc`: declarations, instructions, lengths, checksum) and Metal the MSL
  (`HumanAtlasPatch.Msl`); the new textures join the parameter table each device binds by. Only
  when every program of the shader takes the edit does the device answer 16
  (`RenderDevice.MaxHumanAtlases`), which the tweak gives the game; a program of another shape
  keeps the device at 13, logged once. Nothing is compiled that the original does not compile, and
  Duplicants are lit by the shipped programs as before. Measured with the same change made by a
  mod (docs/tweaks/fix-duplicant-atlases.md): a Bionic Duplicant with 13 textures and
  `anim_bionic_absorb` went from up to 16,163 red pixels in four of six frames to none.
- A renderer draws its material's forward passes: those whose LightMode is none, `Always`,
  `ForwardBase` or `Vertex`. A pass keeps its tags in its state (`m_State.m_Tags`, the
  subshader's merged in), and the build stores LightMode upper-case, so values compare without
  case. ShadowCaster, Deferred and ForwardAdd passes are not drawn. The game has no lights, so
  a lit pass (Particles/Standard Surface, the missile smoke trail's) draws dark, as in the
  original (issue #47).
- `RenderTexture` (incl. MRT via `SetTargetBuffers`, temporaries pool, `active`), `Texture2D`
  (CPU copy + `GetRawTextureData<T>` aliasing NativeArray, `Apply`, DXT/BC upload,
  `LoadRawTextureData(IntPtr)`, whose bytes equal to the texture's own make the next `Apply`
  ask for no upload: `RawTextureLoads`), `Texture2DArray`, `Texture3D`, `Mesh` (dynamic buffers,
  submeshes, topologies), `Material`/`MaterialPropertyBlock`/`Shader` globals, `Graphics.Blit`
  (`Hidden/BlitCopy` from `unity_builtin_extra`), `GL` immediate mode, `CommandBuffer`.
- Gamma color space (`m_ActiveColorSpace=0`): no sRGB conversions.

**Textures for sampling.** Two ways, by driver:

- **Bindless handles,** where the driver has `GL_ARB_bindless_texture` (NVIDIA's, for one).
  Sampler uniforms are set to resident handles of (texture, sampler object) pairs and draws
  change no texture bindings. On NVIDIA's OpenGL driver a draw whose vertex stage reads other
  textures than the previous draw's waits for it (the game's animation batches each have their
  own data textures; in a large colony that was ~33 of 46 GPU ms per frame, 2.5 with handles).
  Programs are compiled with `#extension GL_ARB_bindless_texture` and the default
  `layout(bindless_sampler)` qualifier ahead of their uniforms. Sampling state then lives in
  sampler objects, and a texture whose image is specified again is recreated under a new name
  (a handle fixes its layout).
- **Bound to units** elsewhere (Mesa's d3d12 driver under WSL), and on two AMD drivers:
  - AMD's Windows driver (`GL_VENDOR` "ATI Technologies Inc.") lists the extension but charges
    a flat ~0.25 ms of GPU time per draw and per texture upload with handles resident, against
    0.001-0.009 ms bound to units (an RX 9070 XT: 270-570 GPU ms per frame on a loaded colony,
    26-30 with units; issue #27).
  - Mesa's AMD driver (radeonsi, `GL_VENDOR` "AMD") adds every resident handle's buffer to each
    command submission, so the cost grows with the textures ever sampled. A save's colony
    preview, which samples about 4.5 times a normal frame's textures, left an RX 9070 colony at
    20-25 fps from 40-50, paused or not (issue #43).

`--no-bindless` binds on any driver; `--bindless` uses handles on AMD's too. A texture without an
image (zero width or height) is sampled as no texture, (0, 0, 0, 1).

Handle residency (`BindlessResidency`, issue #50):

- A handle is made resident when a draw first samples it, and checked (`glGetError`,
  `glIsTextureHandleResidentARB`). One that fails is never sampled. Its texture is bound to the
  sampler's unit with its sampler object instead (a `bindless_sampler` uniform takes a unit as
  well as a handle), the same pixels. A failure's resident count becomes a cap.
- A texture deleted or given a new name while resident keeps its old name and resident handles
  until a fence placed after the frame has signaled, since the extension leaves open whether
  making a handle non-resident waits for draws already issued.
- Past 8,192 resident textures (`ONI_BINDLESS_MAX_RESIDENT`), the least recently sampled go
  non-resident the same way, after a fence, and resident again when next sampled.
  `ONI_BINDLESS_IDLE_FRAMES=N` also does that to any texture not sampled for N frames.
- `ONI_VERIFY_BINDLESS=1` checks every handle a draw samples and every texture specification
  (`bindless handles:` lines, `qa-tools.py verify`). `ONI_BINDLESS_STRESS` measures the driver's
  residency limit at start-up.
- Measurements: [research/bindless-residency.md](research/bindless-residency.md).

**Render thread, presentation and frame pacing.** Unity's player records rendering on the main
thread and executes it on a render thread (`kGfxThreadingModeClientWorkerJobs` on GLCore), and
presents from there. So GL work and a swap that blocks (vsync, or a display path that reads the
frame back, as Mesa's d3d12 driver does under X11) overlap the next frame's game work. We do
the same (`GlWorker`):

- **Recording.** The device's methods run on the main thread and record commands. A GL thread
  that owns the rendering context (a hidden window's, shared with the visible one) executes
  them. Recording resolves everything a draw reads from engine objects, so the main thread can
  change them while the GL thread works: the program variant, the pass state with its property
  references, every uniform value (into a per-frame arena), the textures each sampler gets, and
  the mesh's layout and submesh range. Changed texels and vertex data are copied when recorded
  (a non-readable texture hands over its memory, as it keeps no CPU copy).
- **One frame in flight.** `Present` hands the frame to the GL thread once the previous frame
  has been executed.
- **Waits.** Work whose result the main thread needs waits for the GL thread: `ReadPixels` and
  captures, compiling a program variant the first time it is used, diagnostics.
  `Shader.WarmupAllShaders` does not wait (`GlWarmup`, below).
- **`AsyncGPUReadback`** of a render texture does not wait (`GlReadback`):
  - Its `glReadPixels` goes into a pixel buffer with the frame's work, a fence after it. Once a
    frame the GL thread looks at the fence, and when the GPU has passed it maps the buffer,
    whose bytes are the request's data (an 8-bit target read as RGBA32; any other read is read
    as floats and converted on a pool thread).
  - A read past 32 MB is first copied on the GPU, the target as it is then, and the copy read a
    band of 32 MB a frame: on Mesa's D3D12 driver the 400 MB of an 8192×12288 timelapse snapshot held
    the GL thread about 230 ms in one piece.
  - The request is done three frames on, as measured in the original, or once the texels are
    there if that takes longer.
- **`ReadPixels`** from an 8-bit target into an 8-bit texture reads bytes, not floats.
- **Errors.** A command that throws is logged and the frame goes on, as an exception in a draw
  used to unwind only that draw.

Presenting:

- **The smooth camera** (an option, off by default) moves the view between game frames: on
  Linux and Windows a native display thread (`async_camera_linux.c`, `OniMoonoAsyncCamera.dll`;
  in the sandbox, in the launcher) draws it from layers each game frame renders; on macOS the
  managed presenter thread moves it. Off, none of this runs
  ([tweaks/smooth-camera.md](tweaks/smooth-camera.md)).
- **The presenter thread.** The GL thread renders into an offscreen back buffer (color texture
  + depth-stencil). At present it fences the frame and hands it to a presenter thread current
  on the window's context. That thread waits for the fence itself (neither context's GPU queue
  waits on the other's), blits to the window, fences the copy and swaps with
  `QualitySettings.vSyncCount` as the interval.
- **Without vSync** up to `QualitySettings.maxQueuedFrames` frames are queued for presentation,
  at most two (2 by default on PC, as the original reads it, though Unity documents it for
  Direct3D 11 and 12 only).
- **With vSync** one is, and it counts as queued until a fence placed after the swap has
  signaled: the driver returned from `SwapBuffers` at once and queued frames of its own on
  top. That fence waiting for the swap is driver behavior, not a GL guarantee. With it a key
  press reached the screen in 50 ms instead of 83, as in the original (19827d58: Windows 11,
  60 Hz, windowed, an RTX 3090 on NVIDIA's driver 610.88; other drivers and compositors
  unmeasured).
- **The queued-frames wait.** With vSync the main thread also waits, after handing a frame
  over, until the frame `QualitySettings.maxQueuedFrames - 1` before it (2 by default, as in
  the original) has been through the presenter (`QueuedFrames`, OpenGL's and Vulkan's alike), as Unity's main thread waits
  before a frame for frame *n − maxQueuedFrames* to appear. Without that wait the main thread,
  the device thread and the presenter each held a frame, and a frame's start reached the screen one
  or two refreshes later than in the original (docs/research/input-latency.md: Vulkan through DXGI 84 ms
  against 49 on a small colony at 60 Hz; 51 with the wait).
- **When the wait is on.** The wait serializes a frame's stages, so it is on only while they
  fit a refresh one after the other, by the pipeline-mode rule of Android's Frame Pacing
  library (Swappy), over a sliding two seconds of frames:
  - On once the stages' mean plus 1 ms, and half again, fits the refresh.
  - Off once more than 10% of the frames miss their refresh.
  - The samples start anew at each change.
  - The stages are the main thread's time to its present, the device thread's on the frame and the
    presenter's until it issues the picture. The refresh is the display's through DXGI, else
    the mean time between frames.
  - Always on, it cost a 200-Duplicant colony at about 50 fps 6-25% of its frames in four runs
    of five.
  - When it turns on, DXGI's next present first waits for one more picture to retire, once,
    shedding the picture DXGI queued while it was off.
- **Back buffers.** Three back buffers rotate. The GL thread waits (on the GPU) for a buffer's
  copy fence before drawing into it again. Back-buffer reads (`ReadPixels` of the screen,
  captures) read the offscreen buffer of the current frame.

Pacing follows Unity's desktop player:

- With vSync the swap paces frames. Otherwise `Application.targetFrameRate` does when set.
  Otherwise nothing does.
- Without a display (`--headless`, `--batchmode`) frames are paced at `targetFrameRate` or
  60 Hz.
- A cap is paced against a running deadline (`FramePace`). Each frame is due a period after the
  one before was due, so a frame over the period is made up for by the next ones, with at most
  one period of debt carried (a cap of 60 ran at 57.0 fps on a late-game colony when each frame
  slept for the rest of its own period; 59.7 now).

The CPU's fence waits (the presenter's for a frame, the one after a vsynced swap, the stream
buffer's for a ring region; on Vulkan, `VkFenceWait`'s for a frame slot, a presenter slot and
the splash's upload) wait 100 ms at a time until the fence signals.

- A wait still going after 10 s is logged, and again each minute, as one `[engine] long wait:`
  line naming the site, the sync object, the frame where known, the thread and its kernel ID
  (`LongWaits`). The wait itself does not change, and one that ends at its first slice costs
  nothing more. A player once stopped in a fence wait on WSL's `/dev/dxg` with no word of
  which.
- `ONI_TEST_STALL_FENCE=1` makes the presenter's wait never end, to see the lines.
- When a SIGTERM's quit misses its deadline (`QuitSignals`), the log gets each thread's state
  before the exit (`ThreadDump`, at most 400 ms): the long waits going on, then each
  `/proc/self/task` entry's name, state and kernel wait channel.

**Frame deltas with vsync.** Unity (2020.2 on) times a vsynced frame by its presentation, so its
`Time.unscaledDeltaTime` is a whole number of refreshes. In the original on Windows (U59 and U60,
windowed at 59.95 Hz, panning a small colony with the keyboard) 98.7% and 99.3% of 1,199 frames
read within 0.05 ms of one, two or three refreshes.

- **Before.** The wall clock between our frames' starts varied by about ±0.5 ms around the
  refresh (sd 0.24-0.46 ms against the original's 0.01-0.09). `CameraController` moves the view
  by `unscaledDeltaTime`, so the pan's steps were uneven (sd 0.6-1.1% of a step in steady
  panning against 0.05-0.3%) over a display that showed every picture for one refresh.
- **Now.** With vsync, `FramePacing` rounds the wall-clock time since the last frame, plus what
  earlier rounding left over, to whole refreshes (at least one). So the deltas still add up to
  the wall clock within half a refresh, and `Time.unscaledTime`, `time` and
  `realtimeSinceStartup` keep the sums the original's do (its `unscaledTime` is the sum of its
  deltas; `realtimeSinceStartup` the wall clock).
- **The refresh period** is that of the current mode of the display the swap chain is on
  (`DxgiSwapChain`, OpenGL and Vulkan alike: its containing output, matched by GDI name in
  `QueryDisplayConfig`'s active paths). It is looked up again every 300 pictures off the
  presenter thread, so a move to another monitor or a mode change is followed within seconds.
  DXGI's frame statistics would give the measured period, but Windows updates them only now and
  then for a windowed swap chain (in some 20 s runs they stayed on one picture throughout).
  Where they did update, the period they gave (16.6807 ms) agreed with the mode's 59.951 Hz to
  0.003%.
- **The wall clock is used as before** in these cases:
  - Without vsync.
  - Without a known period (Linux, OpenGL without DXGI).
  - When nothing has been presented for a quarter second.
  - For a frame over a second (a hitch or a resume keeps its length and drops the rounding's
    remainder; `deltaTime` is capped by `maximumDeltaTime` as before) or under a millisecond
    (vsync off whatever the game asked for), both as Godot's DeltaSmoother does.
  - When eight frames in a row come in under half a refresh (a faster monitor not looked up
    yet).
- **Measured after the change,** the same runs (OpenGL on U59, Vulkan on U60): deltas within
  0.05 ms of a whole refresh in 100% of frames, the pan's steady steps even to 0.00%.
- **Below 60 fps the original's deltas are not a model.** On a 200-Duplicant colony (about
  21-25 fps in U59's original) they read one refresh for most frames of 40-47 ms, so the view
  panned at about 40% of its speed, with deltas of up to 5.9 s now and then (the step capped at
  ten times its size). U60's original, at about 15 fps, gave the wall clock. Ours there (about
  38 fps) keeps whole refreshes adding up to the wall clock.
- **What the delta cannot know.** How long each picture stays on screen still depends on when
  its frame reaches the GPU. A frame's delta and its picture's time on screen differed by a
  refresh or more in 24-31% of the sampled frames before the change and 19-26% after, and the
  on-screen speed was more than 10% off in 53-75% of them before and 35-46% after.
- **Variable refresh** (G-Sync, FreeSync) gets the same rounding. Measured with G-Sync engaged
  on a 144 Hz mode (focused, borderless, the 200-Duplicant colony at 92-103 fps), frames more
  than 10% off the pan's speed fell from 47-53% with the wall clock to 32-37% with rounding,
  and the steady spread from 11-14% to 7%. At a 60 Hz mode the two were within noise
  ([research/frame-timing.md](research/frame-timing.md)). Rounding to the refresh's quanta errs
  by less than our frame starts jitter, so no variable-refresh guard is needed.

**Presentation on Windows (DXGI).** On Windows the Vulkan and OpenGL devices present through a
Direct3D 11 flip-model swap chain (`DxgiSwapChain`), on by default (Moono Tweaks' "Present through Direct3D
on Windows", settings.json `"dxgi"`, `--dxgi on|off`; the Direct3D 11 device has a swap chain of its
own, *The Direct3D 11 device* below). The original (Unity 6 on D3D11) presents
through an 8-bit flip-model DXGI swap chain in the default sRGB color space, so Windows knows
its frames are SDR. OpenGL presents through WGL with no swap chain Windows can see, and a
VkSwapchainKHR is the driver's to implement; NVIDIA's "Vulkan/OpenGL present method" (Auto by
default) may layer either on DXGI, and Auto HDR or RTX HDR can then take the game for HDR content
and push the brightness up (a user's report: fullscreen forced HDR and maximum brightness). The
window is the same in both (a borderless popup the monitor's size, measured); only the
presentation differed. The swap chain: a D3D11 device on the rendering device's adapter (by its
LUID: Vulkan's `VkPhysicalDeviceIDProperties`, OpenGL's `EXT_external_objects_win32`, else
`GL_VENDOR`/`GL_RENDERER` against the DXGI adapters' descriptions; the GPU option's choice is the
device's) and the original's measured settings (`IDXGISwapChain1::GetDesc1` of its swap chain):
`R8G8B8A8_UNORM`, `FLIP_SEQUENTIAL`, two buffers, usage `SHADER_INPUT | RENDER_TARGET_OUTPUT`,
alpha mode `UNSPECIFIED`, the default color space (`RGB_FULL_G22_NONE_P709`),
`DXGI_SCALING_STRETCH`, a frame-latency waitable object at a maximum latency of 2,
`ALLOW_MODE_SWITCH` (inert: the swap chain never enters DXGI's fullscreen state), and
`ALLOW_TEARING` when the system supports it, used only without vsync. Each
device renders the picture into one D3D11 texture of its own, made anew (a quarter larger) only
when the window outgrows it, which `CopySubresourceRegion` copies into the back buffer before
`Present` at `QualitySettings.vSyncCount` (0 to 4); with vsync the presenter then waits on the
waitable object until the picture before it retires, two pictures in flight as Unity's default
of two queued frames (with one, Vulkan on the AMD iGPU lost 7% of its frames at 60 Hz: 55.2 fps
against 59.9 on its swapchain; with two, 59.5). Without vsync it does not wait, as the swapchain
paths do not: retiring a picture can take a frame or two (29 ms
a picture measured on the AMD iGPU, whose picture is copied to a monitor on the NVIDIA card),
which would cap the frame rate; the interop lock or keyed mutex bounds what is in flight.
- *OpenGL* (`DxgiTarget`): the texture is registered with GL once through `WGL_NV_DX_interop2`
  for reading and writing (the splash blends) and locked while the presenter's blit fills it,
  flipped (Direct3D's rows run top-down; the splash is drawn flipped too). The swap chain's own
  buffers are never registered with GL (re-registering them after a resize is suspected of a
  use-after-free in NVIDIA's driver, Godot PR #94503).
- *Vulkan* (`VkDxgiTarget`):
  - The texture has an NT handle and a keyed mutex. Vulkan imports it as an image
    (`VK_KHR_external_memory_win32`, a dedicated allocation).
  - The presenter's submission takes it from queue family EXTERNAL, blits the frame in (both APIs
    store the top row first: no flip), draws the splash and gives it back in `GENERAL` layout.
  - Through `VK_KHR_win32_keyed_mutex` the submission acquires the mutex with key 0 and releases it
    with key 1. D3D11 acquires key 1, copies, releases key 0 and presents.
  - The mutex orders the two APIs' GPU work both ways. D3D11's `AcquireSync` may hold the presenter
    thread until Vulkan's release is done (Microsoft: the calling CPU thread stalls while another
    device owns the surface).
  - No VkSwapchainKHR is made while DXGI presents.
  - Checked before DXGI is chosen (`VkDxgiSupport`; any failure keeps Vulkan's swapchain, with
    the reason in the `present:` line): both device extensions (the reason names the missing
    one); `vkGetPhysicalDeviceImageFormatProperties2` with `VkPhysicalDeviceExternalImageFormatInfo`
    for `D3D11_TEXTURE` (the NT handle we import) at our format, tiling and usage must succeed,
    give `IMPORTABLE` and list `D3D11_TEXTURE` in `compatibleHandleTypes` (creating the image with that handle type is
    valid only then, VUID-VkImageCreateInfo-pNext-00990); `DEDICATED_ONLY` needs nothing, as the import is always a
    dedicated allocation; `vkGetMemoryWin32HandlePropertiesKHR` on the handle and the image's
    `memoryTypeBits` must share a type (device-local first). `VK_KHR_external_semaphore_win32` is
    not used (the keyed mutex orders the two APIs) and only reported.
  - Not knowable by query: whether the keyed mutex works. `VK_KHR_win32_keyed_mutex` has no
    feature or property struct; the extension being there is the whole of the driver's claim, so a
    driver that advertises it and does not honor the acquire or release (#107, below) is found
    only by the first picture's timeout.
  - Logged once per session: `vulkan: driver ID … (N), driverVersion 0x…, conformance a.b.c.d;
    VK_KHR_external_memory_win32 yes|no, VK_KHR_win32_keyed_mutex yes|no,
    VK_KHR_external_semaphore_win32 yes|no (not used)` at device creation, and at the first
    import `present: Vulkan imports the shared texture by D3D11_TEXTURE …` with the query's
    features, compatible and exportable handle types, both memory-type masks, the type chosen
    and whether the image requires or prefers a dedicated allocation.
  - On D3D11's `AcquireSync(1)` timeout, one `present: DXGI handover timed out …` line: the
    picture's number, the keys and timeouts used (Vulkan acquires key 0 within 1000 ms and
    releases key 1; D3D11 waits 1000 ms), the submit's result (`vkQueueSubmit2` throws on any
    other than `VK_SUCCESS`), the batch's fence status at the timeout (`vkGetFenceStatus`:
    `Success`, `NotReady`, or `ErrorDeviceLost`) and after up to 2 s more, then whether key 1 and
    key 0 are free (`AcquireSync` with a zero timeout, handed back at once), D3D11's
    `GetDeviceRemovedReason`, and a verdict: the release came late (key 1 free once the batch
    was done), the driver did not apply the batch's acquire and release (batch done, key 1 never
    released, key 0 free), it took key 0 and did not release key 1 (neither free), the GPU work
    itself is stuck (the fence still unsignalled), or the device is lost. D3D11 calls that fail
    with a removed device add `GetDeviceRemovedReason` to their line; a `D3D11CreateDevice` that
    fails has no device to ask.

A size change calls `ResizeBuffers` before the next picture; between the window's resize and that
picture DXGI stretches the last one. A minimized window keeps its framebuffer size (§3.6), so the
buffers keep theirs. Microsoft documents that a flip-model swap chain never returns
`DXGI_STATUS_OCCLUDED`; should one anyway, the picture is taken as not shown and not waited for.
Exclusive fullscreen stays the window's (GLFW sets the display mode, a monitor-sized window), not
DXGI's `SetFullscreenState`, and DXGI is told to leave the window alone
(`DXGI_MWA_NO_WINDOW_CHANGES | NO_ALT_ENTER`). Microsoft's multithreading notes for DXGI list a
DXGI call on a thread other than the window's as a deadlock risk: `Present` may send the window a
message, which the main thread (which may be waiting on the device thread, which may be waiting
on the presenter) would have to answer; their example is a fullscreen swap chain's mode change,
which never happens here. That `Present` and `ResizeBuffers` send no such message is not
documented; the evidence is measured: the resizes and mode switches below (300 each on Vulkan,
150 on the iGPU and on OpenGL) never hung. After start-up every DXGI, D3D11 and interop object is
used and released on the presenter thread alone. Start-up makes everything that can fail (the
interop extension, the adapter, the D3D11 device, the registration or import, and on OpenGL a
first lock; Vulkan's keyed mutex is first acquired by the first picture's submission, in play)
before it gives the window a swap chain, and a failure there leaves the device's own
presentation in use, with one `present:` log line saying why. A window can have only one
flip-model swap chain at a time (Microsoft's `CreateSwapChainForHwnd` remarks, which list no
error for it); Windows 11 returned `E_ACCESSDENIED` (0x80070005) when it already had one
(`--dxgi-fault occupied`, which gives it a real one of a second D3D11 device first; measured),
and a player's log showed that error at start-up, before any swap chain of ours, on a laptop with
a Ryzen 5600H's iGPU and a GTX 1650, whose built-in screen is most likely the iGPU's, and in
later players' logs on NVIDIA GPUs (#56). The holder was the OpenGL driver presenting through
DXGI itself: with NVIDIA's "Vulkan/OpenGL present method" at "Prefer layered on DXGI swapchain",
set for a test executable alone through an NVAPI driver profile, a window with our OpenGL context
refused our swap chain with that error at start-up on this machine's RTX 3090 too (measured on
U59, 2026-11-05). Vulkan's window never has a context (`GLFW_NO_API`), and Vulkan presented
through DXGI under that profile. So on Windows with DXGI on, OpenGL's visible window is made
without a context or pixel format too and only DXGI presents to it; the presenter thread's
context lives on a hidden 1x1 window instead, shared with the device thread's as before (the
interop registers textures with a context and a D3D11 device, never with a window). The hidden
windows are single-buffered (double-buffered only when the driver has no such pixel format;
nothing presents from them, and OpenGL's SwapBuffers on the visible window stays double-buffered,
the log's `present:` line saying so), and d3d11.dll and dxgi.dll are loaded before them: GLFW
clears and swaps a double-buffered window once as it makes its context, and RivaTuner Statistics
Server takes a process that has called SwapBuffers for an OpenGL one, skips its DXGI presents (its
`IgnoreDXGIInterop` default) and hooks only the Direct3D runtimes loaded when it injects, as
windows are made (measured with RTSS 7.3.7 through its shared memory: before, it attached to
OpenGL on a 120x1 hidden window and showed no overlay, #64; after, to our swap chain at the
window's size; Vulkan, whose window has no context and which loads no OpenGL, was attached to
DXGI before; RTSS then counted OpenGL's DXGI presents and still drew nothing, #86. The cause,
measured with RTSS 7.3.5 on an RTX 3090 (driver 610.88): once `wglDXOpenDeviceNV` has opened our
D3D11 device, the device answers `QueryInterface` for `ID3D10Device` too (`E_NOINTERFACE` before
the call, `S_OK` after); RTSS asks for Direct3D 10 first, takes the swap chain for a Direct3D 10
one (its shared memory's API flag 6, not 7) and draws nothing. `IgnoreDXGIInterop` 0 and 2 changed
nothing; `D3D1xDevicePriority=1` under `[Hooking]` in RTSS's profile for `OniMoono.exe` made it
draw (flag 7). Vulkan's device is never opened for OpenGL, and RTSS draws its overlay there
(measured). The log's `present: DXGI picture N presented on thread` lines, at pictures 1 and
1000, say what a hook can see: the presenting thread, whether an OpenGL context is current on
it, how the picture reaches the swap chain's D3D11 device, whether that device answers as a
Direct3D 10 device, and the graphics and hook modules loaded). With that setting DXGI then started and presented. The window gets a pixel format,
double-buffered, and a context of its own sharing the presenter's (with the hidden window's pixel
format and the presenter's context itself when that window is double-buffered: WGL takes any
window with the context's pixel format, `Win32GlWindow`), only once DXGI is given up: it could not start, or no restart is left.
Not sooner: a window's pixel format cannot be changed once set, and with that setting a
SwapBuffers on the window gave it the driver's swap chain, after which every restart was refused
with `E_ACCESSDENIED` (measured). While restarts are pending OpenGL's pictures go nowhere (paced
by `DwmFlush` with vsync) and the window keeps its last picture. `--dxgi off`, Linux and macOS
keep the context on the visible window, as before. A refused swap chain's log line
names the window's owner thread and process, its styles and size, the adapter showing its monitor
against the device's, and the graphics runtimes and hooks (overlays, capture, a proxy `dxgi.dll`)
loaded before DXGI started. Once the window has a swap chain, a failure (the chain's own set-up at start-up; while running a lost device:
`DXGI_ERROR_DEVICE_REMOVED`/`RESET`/`HUNG`, a failed lock, a keyed-mutex timeout on D3D11's side
(`IDXGIKeyedMutex::AcquireSync`), a failed image view, resize or present) releases everything DXGI
held and starts it anew. Vulkan's side of the mutex is in the submission (`VulkanQueue`,
`vkQueueSubmit2`), which reports no timeout: the registry (`vk.xml`) gives `vkQueueSubmit2` one
success code, `VK_SUCCESS`, and its errors (out of host or device memory, device lost, unknown,
validation failed) end presenting as a lost device does; `VK_KHR_win32_keyed_mutex` gives each
acquire a timeout but does not say what happens when an acquire times out. A Vulkan acquire that
never completes is not known to happen; if one did, the game would freeze (the presenter and the
device thread wait for the queue, which cannot finish the batch), and nothing here handles it.
Restarts come in bursts of ten tries,
1, 2, 4 then 8 s apart (about a minute, outlasting a slow driver reset); a restart that presents
for 60 s ends its burst, so a later failure gets ten tries again. On Vulkan, a keyed-mutex
timeout before DXGI has presented any picture in the session gives DXGI up at once: the
handover does not work on that device (an Intel UHD on driver 101.7092 timed out on each of ten
starts and once failed `D3D11CreateDevice` with `DXGI_ERROR_DEVICE_REMOVED`, #107), and Vulkan's
swapchain presents from then on. Until a restart succeeds
Vulkan's own swapchain stands in and reaches the screen (measured); OpenGL's window keeps its
last picture, and once no restart is left SwapBuffers stands in, which does not reach the screen
on a window whose flip-model swap chain has presented (measured: the window kept DXGI's last
picture while frames went on) unless the driver presents OpenGL through DXGI itself (measured
with NVIDIA's layered present), so on OpenGL a DXGI that cannot restart usually leaves the window
still. In the sandbox, where the launcher presents, Vulkan's swapchain would draw to the game's
hidden window: a restart that fails there gives the launcher's presentation up at once, and the
game shows its own window. The launcher refuses a camera frame it can't take without closing
the presenter's pipe, so a restart can share a texture again; when the pipe does close, the
launcher's display thread stops with it rather than panning on with no game frames. The
`present:` line at start-up names the adapter and the swap chain's settings; `--dxgi-fault STEP`
makes up a failure at one step, for testing the ways back; with `--frame-stats` the frame counts
include the presenter's time per picture and, every 600 frames, the process's video memory on the
adapter as DXGI counts it. Captures and `ReadPixels` read the offscreen back buffers, never the
window, so they are the same either way.

Measured on Windows 11 with an RTX 3090 and an AMD iGPU (U60 761015, 2026-10-30; the monitor
captured through Desktop Duplication): a paused colony on screen differs from the original's by
0.10% of pixels with Vulkan through DXGI and through its swapchain alike, 0.29% and 0.31% with
OpenGL; DXGI's picture and the device's own differ less than two runs of one path do. The
presenter is busy 0.3 to 0.6 ms a picture through DXGI against 0.1 to 0.2 on the device's own
path. A light colony without vsync ran at 115 fps through DXGI against 111 with Vulkan on the RTX
3090, 59 against 60 on the iGPU, and 159 against 102 with OpenGL; with vsync all held 60 Hz
(two pictures in flight, above); start-up differed by less than the spread between launches. 300
resizes, 300 minimize/restore cycles and 300 mode switches (30 exclusive) on Vulkan, and 150 each
on the iGPU and on OpenGL, showed no failure and no growth in video memory. Each
`--dxgi-fault` step that DXGI restarts after (start-up before and after the swap chain, a lost
device, a keyed-mutex timeout, a failed image view of a grown texture) ended with the window
showing new frames on both devices. The keyed-mutex timeout was the made-up one (`lock:N`: D3D11's
`AcquireSync` reported as timed out while Vulkan had in fact released the key); a real one has not
been seen. With every restart failing (`norestart`), Vulkan's swapchain
kept showing new frames; OpenGL's SwapBuffers did when the fault came at start-up after the swap
chain was made but before it presented (`association,norestart`), and did not when DXGI had
presented first (`removed:300,norestart`: the window kept DXGI's last picture, as above).
Minimized with the game's vsync (a paused colony) the original stayed at or under 60 fps and
every path here at 60 (Vulkan's own swapchain path by pacing its pictures, VkPresenter). On a
530-nit HDR monitor, fullscreen at the menu (tools/HdrCheck): with Windows' HDR on (SDR white at 240 nits)
the original, Vulkan through DXGI and through its swapchain, and OpenGL through DXGI all left the
monitor in HDR and reached at most 240 nits, composited as SDR, with no Auto HDR boost; OpenGL
through WGL switched the monitor out of HDR to SDR while fullscreen, a display mode change the
original does not make. With HDR off all five stayed SDR at 80 nits, and Desktop Duplication
(which OBS's display capture uses) lost OpenGL through WGL (`DXGI_ERROR_ACCESS_LOST`) but captured
OpenGL through DXGI. Vulkan's validation layer (1.4.363, synchronization validation included)
reported no error through DXGI or Vulkan's swapchain on the menu, a colony for 2000 to 3000
frames, resizes, minimizing, windowed mode switches, each DXGI fault above and the fallback to the
swapchain; its one warning is Unity's shaders writing fragment outputs no attachment takes. From a
frame's start to its picture's present, with the game's vsync (a paused colony), Vulkan through
DXGI took 28 to 31 ms at either maximum frame latency (1 or 2) and through its swapchain 25 to 32;
the time from the present to the screen, and the original's, need PresentMon, which needs rights
this account lacks. Not measured: Intel GPUs, click-to-photon latency.

Measured with OpenGL's context off the window (U59 744825 and U60 761654, 2026-11-05, the same
machine, NVIDIA's driver 610.88, a test executable under its own driver profile with "Prefer
layered on DXGI swapchain"): before the change OpenGL's DXGI was refused at start-up
(`E_ACCESSDENIED`), after it DXGI presented, as Vulkan's did. Under that profile every start-up
`--dxgi-fault` step ended with SwapBuffers showing frames on the window; `association`,
`lock:200` and `removed:300` restarted DXGI on the first try; a restart after two failed ones (a
one-off build) started too; with `norestart` the window kept its last picture until the tenth
try, then showed SwapBuffers' frames. Without the profile, `removed:300,norestart` left the
window still, as before. Loading a colony, panning, fullscreen and back, resizes and
minimize/restore cycles showed no failure and frames after each, on OpenGL and Vulkan; `--dxgi
off` swapped on the window as before.

Measured with the context off the window (U59 744825 and U60 761654, 2026-11-05, the same
machine, NVIDIA's driver 610.88, a test executable under its own driver profile with "Prefer
layered on DXGI swapchain"): before the change DXGI was refused at start-up (`E_ACCESSDENIED`),
after it DXGI presented (U60's Vulkan, whose window never had a context, presented through
DXGI under the profile too). Under that profile every start-up `--dxgi-fault` step ended with
SwapBuffers showing frames on the window; `association`, `lock:200` and `removed:300` restarted
DXGI on the first try; a restart after two failed ones (a one-off build) started too; with
`norestart` the window kept its last picture until the tenth try, then showed SwapBuffers'
frames. Without the profile, `removed:300,norestart` left the window still, as before. Loading a
colony, panning, fullscreen and back, resizes and minimize/restore cycles showed no failure and
frames after each; `--dxgi off` swapped on the window as before.

**Auto HDR on OniMoono.exe.** Windows' Auto HDR engages only for executables on Microsoft's
title list: measured 2026-11-29 (Windows 11 26200, FP16 Desktop Duplication captures), the global
switch (`HKCU\Software\Microsoft\DirectX\UserGpuPreferences`, `DirectXUserGlobalSettings` with
`AutoHDREnable=1`) engaged it for OxygenNotIncluded.exe and never for OniMoono.exe, and the
Graphics settings page's per-app toggle (`AutoHDREnable=4147` under the exe's path) never did
either. ForceAutoHDR's method (7gxycn08/ForceAutoHDR; undocumented by Microsoft) engaged it from
the first start, 540 nits against SDR white at 240, for the Workshop entry point with Vulkan
through DXGI and with Direct3D 11, windowed and borderless, Steam's overlay on or off:
`AppStatus=1;AutoHDREnable=2097` merged into the exe path's value under `UserGpuPreferences`,
and `HKCU\Software\Microsoft\Direct3D\OniMoono` with `Name` = `OniMoono.exe` and
`D3DBehaviors` = `BufferUpgradeOverride=1;BufferUpgradeEnable10Bit=1`. The Auto HDR option
(`AutoHdr`, Moono Tweaks' "Auto HDR", settings.json `"autoHdr"`, `--auto-hdr follow|on|off`)
writes them at start-up for `Environment.ProcessPath` (the versioned entry point hosts the player,
so it is that one) before the window is made: `follow` while the global switch is on, `on`
always; `off`, and `follow` with the switch off, take away only Moono's exact tokens, the value
when Moono created it (recorded under `HKCU\Software\OniMoono\AutoHdr`) and the Direct3D key
when it holds exactly Moono's values and no other path of that name is forced. An entry with the
user's own AutoHDREnable is left whole. It writes only what differs, logs one `auto hdr:` line,
and a failure never stops the game; tools/HdrCheck/auto-hdr-reg.ps1 is the measured reference.
Tests use `ONI_MOONO_AUTO_HDR_ROOT`, a scratch HKCU key in place of `Software\Microsoft`.

**Repeats while no frame comes (DXGI).** A variable-refresh display (G-Sync, FreeSync)
refreshes when a picture is presented. So while the main thread stalls (an autosave, a load
hitch) its refresh rate falls towards nothing, and such panels flicker or dim as it does (#60).
With DXGI presenting, the presenter shows the last frame again while none comes (`StallRepeats`;
Moono Tweaks' "No screen blinking when saving or loading", settings.json `"stallRepeats"`,
`--stall-repeats on|off`, on by default).

- **When.** The first repeat comes once no frame has been presented for three times the usual
  time between frames, and at least 50 ms. The usual time is a moving average of the intervals
  between frames, each counted up to four times the average, stalls left out. Then one repeat
  comes every usual frame time, kept between 1/60 and 1/30 s, until a frame comes. So the
  display keeps about the rate it had while the game ran.
- **Why those thresholds.** Three times the usual time, and 50 ms, lie beyond the spread of
  frames in play (on a 200-Duplicant colony at about 95 fps 16 of 26,398 frames took longer,
  each a hitch already). So frames that come as usual never meet a repeat, a display's own
  low-framerate compensation covers shorter gaps, and the presenter's wait for the next frame,
  untimed before, is only timed.
- **What a repeat is.** It goes only when the frame-latency waitable says the last picture has
  retired (else it is tried again 2 ms on), so it never queues behind a picture nor blocks in
  `Present`.
  - With OpenGL it is the shown back buffer blitted into the shared texture again.
  - With Vulkan (`VkPresenter`) it is D3D11 copying the shared texture, which still holds the
    last picture, into the back buffer once more. That takes no Vulkan work: `Show` left the
    keyed mutex released with key 0, which D3D11 takes and gives back. A texture made anew or a
    swap chain resized since holds no picture to repeat.

  Either is presented at sync interval 0 without `ALLOW_TEARING`. The flip model discards that when a newer picture is
  queued before it is shown (`IDXGISwapChain::Present`: "discard this frame if a newer frame is
  queued"), so a frame that comes just after a repeat is shown at the vertical blank it would
  have had.
- **Pictures in flight.** Nothing waits after a repeat. The next frame's `Present` counts it as
  in flight while it has not retired, waiting after its own `Present` (at most a refresh) as
  frames wait for their predecessor. So as many pictures are in flight as without repeats.
- **Frames during a repeat.** A frame handed over during a repeat is not held back (a repeat
  does not count as queued). The GL thread only never moves on to the buffer a repeat reads,
  which would take two frames handed over during one (Vulkan's repeats read no back buffer).
- **Kept out of the counts.** Repeats are kept out of frame pacing, `QueuedFrames`, the present
  count, the frame stats' pictures (counted separately as repeats), the present trace's probe
  and the `--dxgi-fault` steps.
- **Timer.** The waits between them need a 1 ms timer resolution (Windows' default is 15.6 ms),
  raised with `timeBeginPeriod` for a run of repeats only.
- **OpenGL's SwapBuffers has no repeat.** A swap there cannot be discarded by the next, so a
  frame right after one would wait a refresh.
- **Vulkan's own swapchain** (`--dxgi off`, or standing in while DXGI restarts) has none
  either. FIFO shows every image presented for at least a refresh and never discards one for a
  newer, so a frame right after a repeat would wait for it, and when an image has been shown is
  known only with `VK_KHR_present_wait`.

Measured on Windows (a 200-Duplicant colony at speed 3, vsync on at 60 Hz, five launches with
repeats and five without, 165 s of play each from 35 s after the load):

- **In play:** no repeat in frames that came as usual, one at most a launch, each in a hitch of
  70 ms or more. Game pictures were 56.6 to 59.0 a second with repeats and 53.7 to 59.1 without
  (one launch in each a slower 53.7), the slowest 1% of frame intervals 33 to 35 ms against 31
  to 34 (42 in both slow launches), and `Present` 0.045 ms either way.
- **Under five forced 1.5 s stalls and three autosaves,** the longest time without a picture
  went from 1.5 s to 55 to 93 ms (repeats every 17 to 28 ms after the first), at vsync 1 and 0
  alike. The first frame after a stall was presented 23 ms after it on average with repeats and
  22 ms without.
- **With Vulkan** (U60, a big colony at speed 3, vsync on at 60 Hz, alternating launches, six
  with repeats and seven without, 165 s of play each from 35 s after the load; a seventh with
  repeats, under heavy load on the Linux side, left out):
  - No repeat in that play (repeats came only in the load's hitches of 60 ms or more), and as
    many presents as game pictures without repeats.
  - Game pictures 59.4 to 59.5 a second either way, the slowest 1% of frame intervals 30 to
    33 ms against 27 to 33, intervals over 25 ms 1.2 to 1.4% against 1.1 to 1.3%, and
    `Present` 0.05 ms either way.
  - Under five forced 1.5 s stalls and three autosaves (up to 2.2 s without a frame), the
    longest time without a picture went from 1.5 to 2.2 s to 50 to 80 ms (repeats every 17 to
    20 ms after the first), at vsync 1 and 0 alike. The first frame after a stall came 11.8 ms
    after it on average with repeats and 12.1 ms without.
- **A garbage collection still leaves a gap,** because it stops the presenter thread too. A
  0.33 s collection in play left a 0.33 s gap, and the load, whose collections pause 3.6 s in
  all, gaps of up to 0.87 s.

**Loading splash (`--splash moo`, on by default; `--splash none` or Moono Tweaks turns it off).**
The player's own presentation, not the game's:

- **The comets.** The presenter thread draws Gassy Moo comets (the game's `meteor_gassymoo`
  kanim, its `fall_loop`, read from `sharedassets0.assets` on a worker thread at start-up) over
  whatever the window last showed. It redraws about 60 times a second while no game frame
  comes, so the window keeps moving while the main and GL threads load.
- **Game frames are not changed.** The comets are drawn into the window after a frame is copied
  there. Once 30 frames in a row arrive within 100 ms of each other (the main menu), the rain
  fades out for good.
- **The bar.** A thin bar under it shows how far start-up is (`StartupProgress`). It passes
  checkpoints: the engine's own (window, first scene, first frame, each content bundle, the
  asset unload, the menu) and the game's, recognized from its log lines (Steam ready,
  `Global`'s start, the mod system, localization). The checkpoint times of each launch are kept
  in the player's cache folder.
- **How the bar moves.** Between two checkpoints the bar eases towards the next at the last
  launch's pace (about 80% of the way by the expected time, then creeping on, never reaching it
  before it is passed). While the first scene loads it moves by the objects loaded. The drawn
  bar follows that with a 0.25 s smoothing, so it never stalls or jumps.

**Loading screen during a save load (game tweak `loading-animation`, in `exact`).** A save load
runs inside one engine frame (the scene, `SaveLoader`, `Game.OnSpawn`, every object's `OnSpawn`),
so no frame is presented for up to half a minute
([research](research/save-load-and-loading-screen.md)).

- **What is shown.** The presenter thread shows the last frame again 30 times a second (kanims'
  own rate; each redraw is a full copy and swap; on Windows the timer resolution is raised
  meanwhile, as for StallRepeats). A progress bar is drawn over it in the start-up bar's place
  and colors, fading in after 0.15 s (`GlLoadAnimation`; a pulse when no scene load follows
  the overlay).
- **The bar** (`LoadProgress`) has seven phases, each weighted by what it took the last time
  the same save was loaded (`LoadTimes`, `oni-moono/load-times.json`). The main thread only
  marks phase starts, each a timestamp and an int: the engine's SceneLoader, and prefixes and
  postfixes on `SaveLoader.DecompressContents` and `SaveManager.Load` that change nothing.
- **Within a phase** the presenter reads engine and .NET state:
  - The zlib stream's position in the compressed bytes (`fast-save-compression`'s
    decompression).
  - The `FastReader`'s position in the decompressed body (not when a mod transpiles
    `SaveManager.Load`).
  - The Start pass's count (`BehaviourManager.RunStarts`, an int written per behavior).
  - Without a count, the time against the expected time.

  The drawn bar eases towards that with a quarter-second smoothing and never goes back.
- **Arming.** It is armed by main-thread frame numbers (`LoadingScreen`). A scene load that
  starts while `LoadingOverlay` is up (`SceneLoader.LoadStarting`, before the old scenes go)
  arms it over every frame from before the load's own. With the overlay up and no scene load, a
  frame that no frame follows for 250 ms starts it. The first frame of the load's own frame or
  later (the colony) ends it, and nothing is ever drawn over a game frame.
- **Kanims.** A kanim the overlay plays (a mod's: Pip Licks Butt) keeps playing. At the scene
  load's start the overlay canvases are drawn once per frame of its anim into tiles of one
  render texture (`CanvasSystem.RenderOverlaysInto`), as the last frame drew them with only the
  frame number in the kanim batch's instance data changed and then put back. So the controller,
  its time, flags and events are untouched. The GL thread renders them in order with the rest,
  a fence follows, and the presenter blits the tile due at the anim's frame rate over the area
  (looping a loop, holding the last frame otherwise). The rendering is bounded (50 ms of
  main-thread time, 64 MB, tiles at a lower resolution past it) and logged.
- **Collections.** A garbage collection still stops the presenter. The log's
  `loading animation:` line gives the redraws, the longest gap between them and how much of the
  long gaps was spent presenting rather than stopped.

On Vulkan (`VkLoadAnimation`, U60's default renderer) the presenter does the same with its own
command buffers:

- **The redraw** copies the last frame into the swapchain image (or DXGI's shared image), blits the
  kanim tile due from the strip after it (both transfers), then clears the bar's rectangles in a
  rendering scope (opaque, as `VkSplash`'s start-up bar; no fade-in).
- **The arming, pacing and bar** are OpenGL's (`GlLoadAnimation.Wanted`, `WatchdogDue`, `Advance`;
  `LoadProgress`).
- **The strip** is the render thread's. `VkDevice.HandOverLoadingFrames` leaves it in
  `TransferSrcOptimal` after the commands that render it, submits that batch, and only then hands it
  to the presenter. The presenter's blits come after it on the one queue: `VulkanQueue` takes a
  lock for every submission and present, so the two threads never submit at once.
- **Handing it back.** Nothing on the render thread touches the strip again. The presenter waits for
  its slots' fences before handing it back, and only then does the main thread release it.
- **Rows.** The strip is a render texture, stored rows bottom first (OpenGL's layout). The blit
  turns it over into the swapchain's rows.

**Window messages during long frames.** The frame polls the window's messages at its start, as
Unity does. But a start-up frame takes seconds, and Windows marks a window that has not taken
its messages for 5 s as not responding.

- Long engine steps (loading an object, instantiating, adding a component, a log line,
  recording uploads, waiting for a bundle's decode) therefore pump them at most every 100 ms on
  the main thread (`MainThreadPump`, `ONI_PUMP_EVENTS=0` turns it off).
- The window takes its messages once as it is shown, and so do the host's steps between then
  and the first frame: waiting for the patches made on another thread and for the tweaks'
  checks, each tweak's install, each Harmony patch and each rebuild of a patch's dependents,
  and each `RuntimeInitializeOnLoadMethod` hook. The log's `start-up:` line gives the longest
  gap without messages from the window's opening to the end of the first frame;
  `ONI_STARTUP_STATS=1` adds where each gap over 250 ms ended.
- Nothing a pump receives reaches the engine or the game within the frame. GLFW's callbacks
  (keys, characters, mouse buttons, movement, scroll, cursor entering, close, framebuffer size,
  window position, monitors) are kept in order and replayed at the start of the next frame's
  poll, just before the messages that came since. So input state, `Event`s, `Screen` sizes and
  focus change only at frame start, as before.
- The pump calls no game code, and no engine code but GLFW's own.
- The game's serializer reading a save (`DeserializationMapping.Deserialize`, every object of
  it) asks the same pump every 256 objects (`pump-during-loads`,
  [tweaks/pump-during-loads.md](tweaks/pump-during-loads.md)).
- Native work inside game code (FMOD loading its banks) cannot be interrupted: those stretches
  stay unpumped.

Textures loaded from asset files are uploaded as part of loading, as in Unity, not on first
draw. First draws of screens with many textures (the research tree) would otherwise hitch for a
second and throw off the game's time-based UI animation.

- **Background uploads.** A non-readable texture loaded on the main thread is handed to the
  background uploads (`GlBackgroundUploads`) as it loads. Worker threads read its texels from
  the asset file, several at once and starting in load order, and the GL thread uploads one
  texture at a time, in the order their reads finish, whenever it has no frame to execute, with
  a fence keeping the GPU no more than 33.6 MB behind. A frame therefore waits at most for one
  texture's upload, and loading goes on meanwhile (the first scene's 2.1 GB of animation
  textures go up while the game starts up; a DLC bundle's while the next bundles load).
- **A texture still queued.** A draw that samples it takes it back and records its upload into
  the frame ahead of the draw, as every upload was recorded before. So does a change to the
  texture, and a release drops it. The texture gives up its texels when queued (a non-readable
  texture keeps no CPU copy once uploaded, and the game cannot read it). The main thread waits
  for such a read taking the window's messages (`MainThreadPump`): a texture no reader has
  started is read on a worker, and one a reader is reading is waited for. From a slow disk a
  draw's reads took 28 s, and Windows ended the game as not responding.
- **Other textures.** Readable textures, and textures loaded on other threads, are uploaded by
  the main thread before the next frame renders. When many are pending at once their texels are
  read on worker threads first and the uploads go to the GL thread in batches.
- **On Vulkan** the queue, the readers and the taking back are the same; the device thread does
  the uploads while it has no frame to execute (`VkDevice.Background`, through
  `IBackgroundUploader`). Each texture is one submission of its own, with its own command
  buffer, host staging and fence, ahead of the frame being recorded: a frame's staging and
  command buffers are recycled only at its end. At most 33.6 MB of these uploads are on the queue
  at once; their fences give the staging back. A frame that samples one comes after its
  submission on the one queue, ordered by its last barrier (to shader reads). Such an upload
  always makes new storage. The storage it replaces (a mipmap limit's change) is destroyed with
  its fence when no batch being recorded uses it, else with the frame. The staging chunks kept
  between uploads are released at a present once none is queued.
- **On Direct3D 11** the device thread makes each texture with its texels as initial data (or
  writes them into its storage), in order with the immediate context's other work, when it has
  no frame to execute and the presenter no picture due (`D3d11Device.Background`). As OpenGL's
  fence, an event query after each 33.6 MB keeps the GPU no further behind.
- `ONI_BACKGROUND_UPLOADS=0` turns the background uploads off.
- **The quality level's texture settings** (`TextureQuality`). The game's Low Res Textures
  option is `QualitySettings.SetQualityLevel(1)`: the project's level "Low", with a global mipmap
  limit of 1 and anisotropic filtering off. Level 0 has limit 0 and per-texture anisotropy.
  - *What the limit applies to.* 2D textures and 2D arrays loaded from asset files, with mips,
    that do not ignore it (`m_IgnoreMipmapLimit`). Textures made by scripts ignore it, as do
    loaded ones whose texels a script replaced (`LoadImage`, `Reinitialize`) or made
    non-readable (`Apply(…, true)`). So do render textures, 3D textures and textures with one level.
  - *What it does.* The device copy starts at level `limit`, and at least one level is kept.
    `width`, `height`, `mipmapCount` and the CPU copy stay the asset's.
    - Both renderers take the uploaded levels from the texels' memory (`TexelUpload.SkipLevels`).
    - The background uploads read only those levels of a 2D texture from its file.
    - The device ledger counts the smaller storage.
  - *Changing the level at run time* uploads every affected texture on the device again. One
    with no CPU copy reads its texels from its asset file again. A changed anisotropic mode
    applies every sampler again.
  - At level 0 none of this runs: `SkippedLevels` returns 0 at its first test, and anisotropy
    passes through.
  - *The level at start-up.* As Unity's player, `SetQualityLevel` keeps the level in PlayerPrefs
    (`UnityGraphicsQuality`), and the player starts at the kept level before anything loads
    (`QualitySettings.RestoreSavedLevel`). With Low Res Textures on, the first scene's textures
    are then uploaded reduced from the start, not at full size and again reduced when the game
    applies its option (a 4 GB card ran out of video memory doing both, oni-moono-crashes#5).
    Ours writes the value at once rather than at quit, so a run that crashes keeps it too.

What scripts make is put on the device ahead of its first draw (`GlAhead`):

- **What.** A script's new texture's storage (`new Texture2D`, up to 16 MB), and the buffers
  and data of a mesh given data that no draw has used yet.
- **When.** On the GL thread while it has no frame to execute, or for a millisecond before each
  frame when it never runs out.
- **Textures.** A texture's first upload then fills that storage (or makes it, if it comes
  first). A texture made ahead records its first upload when the script applies it (as Unity
  uploads at `Apply`).
- **Meshes.** A mesh's first draw posts the queued upload into its frame ahead of the draw when
  it has not run, so it runs once and before any later upload. A released mesh's never runs.
- **Mid-frame hand-over.** With `ONI_UPLOAD_FLUSH=1` (off by default since #82), once 32 MB of
  uploads are recorded the frame so far goes to the GL thread if it has nothing left to
  execute. So a view's first sight of much (a colony preview after a load) uploads while the
  main thread goes on.
- **Usage hint.** Mesh buffers up to 64 KB take the dynamic usage hint: Mesa's D3D12 driver
  took about 0.3 ms to make a small static one.
- `ONI_AHEAD_OF_USE=0` turns making ahead off (PERFORMANCE.md, the first capture after a
  load).

`Shader.WarmupAllShaders` (the game calls it once a load, in `Game.OnPrefabInit`) queues every
variant of every loaded shader for the GL thread and returns (`GlWarmup`):

- The GL thread builds them one at a time while it has no frame to execute, after the uploads
  and the work ahead of use, and the main thread goes on loading the colony.
- Unity's returns once they are built, which no script can observe but by the time it takes.
  With an empty driver cache it held a save load's main thread 1.8 s on Linux.
- A program the warm-up builds is kept apart until the main thread adds it to its shader's
  programs (at the next present, or when a draw finds one missing). So the main thread and the
  draw recorders read a shader's programs while nothing writes them, as before.
- A draw whose program is not built yet builds it at first use, as for any program, and the
  warm-up then skips it.
- `ONI_WARMUP_AHEAD=0` waits for them all, as before. `--check-shaders` always does.
- A finished warm-up logs where its time went (`ProgramBuildLog`): the GL thread's wall and CPU
  time; the preparation before the driver, each stage's compile, the link, the read of the link
  status and the reflection; the three slowest programs; the frames handed over during a build
  and their wait; and the process's CPU time over the warm-up. A third line gives the same split
  for the programs built at first use since the last warm-up. A build at first use of 100 ms or
  more logs a line at once (the first ten of a run). At start, the `OpenGL programs:` line says
  whether the driver offers program binaries and parallel compile, and the `processors:` line
  how many logical processors the process has and the helper threads sized by them.
- `ONI_AFFINITY=HEXMASK` (Windows, tests of small machines) limits the player to those logical
  processors before the runtime starts, as `taskset` does on Linux.

Per-draw uniform blocks are streamed through a ring buffer that stays persistently mapped for the
device's lifetime (`GlStreamBuffer`, ARB_buffer_storage). Data is copied into the mapping, blocks
are bound by range, and a fence per frame keeps a region from being reused before the GPU has
consumed it. The storage is never respecified (no orphaning).

Texture content updates into storage of unchanged size and format (`Apply` on the game's
per-frame property textures) use `glTexSubImage2D` from client memory. Routing them through a
pixel-unpack buffer (orphaned or persistently mapped) halved their cost but corrupted textures on
Mesa's d3d12 driver in long runs (white sprite-atlas pages, world-sized garbage triangles, device
removal), so it is not used.

**The Vulkan device (`OniMoono.Desktop.Vulkan`).** Its main-thread side is the OpenGL device's:

- `GlDrawRecorder` records each draw (variant, resolved pass state, uniform values, textures, mesh).
- `GlTextures.Prepare` and `GlMeshes.Prepare` copy changed data.
- `GlWorker` hands frames to a device thread.

Only the work posted for resources differs (`IResourceWork`).

- *Programs* (`VulkanProgram`, `SmolV`, `VkPrograms`, `SpirvReflection`).
  - **A variant** is one entry of the shader's platform-18 blob. It holds every stage as
    SMOL-V-compressed SPIR-V and a table mapping mesh channels to vertex input locations.
  - **Decoding.** A port of smol-v's decoder decodes the stages and checks each decoded size against
    its header. `tools/ShaderSurvey vulkan` runs all 539 of U60's programs through SPIRV-Tools'
    validator.
  - **Bindings.** The variant's parameter table gives each constant buffer, texture and sampler a
    binding as `stages << 24 | set << 16 | binding`: textures, their separate samplers and storage
    buffers in set 0, constant buffers in set 1.
  - **Values.** `GlUniforms` writes each draw's values into the programs' constant buffers at the
    table's offsets (matrices as four 16-byte columns, arrays at a 16-byte stride: the GLCore
    programs' layout). `GlDrawRecorder` resolves textures and selects variants as for OpenGL, from
    the pass's Vulkan variants.
  - **Variants not drawn,** each logged once per shader: shadow-comparison and multisample textures
    (shadow and frame-debugger variants), XR stereo (multiview) variants and stages other than
    vertex and fragment. The game uses none.
  - **Failures.** A variant that cannot be built (damaged data, a module or pipeline the driver
    refuses) is logged once per shader and kept as a program that draws nothing, so no exception
    reaches the game each frame. One that ran out of memory is logged and tried again at its next
    draw.
- *Shaders without U60's Vulkan programs.* Mods' AssetBundles built with other Unity versions carry
  Vulkan programs in another entry layout, or none (docs/research/mod-bundle-shaders.md: 13 of the
  34 mods with shaders).
  - **The route** is chosen once per shader and logged (`VkPrograms.PlatformOf`):
    1. Unity's Vulkan programs, when every pass with programs has Vulkan variants whose first one
       reads as a U60 entry.
    2. Else, with GLCore programs, those compiled to SPIR-V at run time (`VkGlsl`,
       `VkShaderCompiler`, shaderc, as an OpenGL driver compiles the same text).
    3. Else the shader is not drawn, as on OpenGL.
  - **Layout.** The rewrite lays a compiled program out as Unity's Vulkan programs are:
    - loose uniforms in one std140 block per stage and named blocks in set 1;
    - samplers and storage buffers in set 0, by name and the same in both stages;
    - inputs at their channels' locations;
    - varyings one location map by name.
  - **Clip space.** A compiled program runs in OpenGL's clip space: it reads OpenGL's projection and
    `_ProjectionParams` (x 1). Its vertex stage ends by mapping that clip space onto the target as
    the shipped programs lay it out:
    - depth from [-w, w] to the reversed [w, 0] (the mapping `RenderConventions` puts in the shipped
      programs' projection);
    - y negated into the back buffer and kept into a render texture (`oni_ClipY`, a vertex constant
      set per draw).

    What the camera's projection places lands where the shipped programs put it, so both kinds share
    targets, depth and pipelines.
  - **Depth.** `_ZBufferParams` keeps the reversed form, which linearizes the depth Vulkan stores (1
    - OpenGL's) as OpenGL's form does OpenGL's.
  - **Render textures** hold OpenGL's rows for everything a compiled program draws, including what
    it writes to clip space directly, so the GLCore text's `UNITY_UV_STARTS_AT_TOP` branches read it
    back as on OpenGL.
  - **Before that,** compiled programs ended as the shipped ones do, negating `gl_Position.y` under
    the shipped projection, and with `ONI_VULKAN_ROUTE=glcore` Klei's world came out black:
    - `Klei/TexturePage` copies each page of the world's property textures (light, dig amount, gas,
      liquid; `TextureBuffer.Unlock`) by writing clip space directly (`y = 1 - 2v`, the same in its
      GLCore text and shipped SPIR-V). The negation stored them turned over, as on Unity's Vulkan.
    - The GLCore text of 16 Klei shaders (`Klei/Lightbuffer`, `Klei/PostFX/LightBufferCompositor`,
      tiles, liquids, gases, fog of war) reads them at `1 - v`, as OpenGL needs, where the shipped
      SPIR-V reads `v` (compared in `Klei/Lightbuffer`'s vertex stages).
    - Each cell read the cell mirrored about the world's middle row: the lights discarded themselves
      on unlit cells (the light buffer dumped empty) and the world was drawn unlit.
  - **Where the two kinds still disagree.** Content written to clip space directly: a texture
    written so by one kind and read through such a branch by the other is read turned over (no mod's
    shader met does that). Also still OpenGL's in the compiled text and not matched:
    - `UNITY_REVERSED_Z` branches reading raw depth (Unity's depth-blit and debug shaders, no Klei
      shader);
    - `gl_FragCoord` in the back buffer (y from the top; none of the game's GLCore programs reads
      it);
    - `gl_FragDepth`.
  - **`ONI_VULKAN_ROUTE=glcore`** sends every shader this way: a diagnostic, and the route a build
    with only GLCore programs would take (all 517 of Klei's Linux GLCore programs are in the macOS
    data unchanged). Every QA dogfood scenario then matches OpenGL's references, and the scenario
    `colony-glcore` checks the world that way. Klei's shaders take the shipped route otherwise.
- *Conventions.*
  - **Reversed Z, UVs from the top.** Unity's Vulkan programs are compiled with reversed Z and UVs
    starting at the top, as Unity's manual ("Platform-specific rendering differences") describes.
    The rest was read from the SPIR-V.
  - **The back buffer.** Each vertex stage ends by negating `gl_Position.y`, so with the camera's
    projection the back buffer is stored top row first, as the window shows it, and the presenter
    copies it unflipped.
  - **Render textures.** Into a render texture the projection's y is negated as well
    (`_ProjectionParams.x` -1). That leaves render textures' rows in OpenGL's order, so sampling
    them reads what OpenGL's do.
  - **Cameras drawing to the screen.** A camera with no target texture draws its passes with a
    render texture's projection (`RenderTargetBinding.CameraBackBuffer`) and the viewport turned
    over (a negative height), so the pixels and front faces are the back buffer's. The original
    on Direct3D 11 renders those cameras into a render texture of its own and draws only the UI
    after it into the back buffer (its frame recordings: the overlay camera's last image effect
    writes a screen-sized render texture, with a render texture's front faces, and the
    animations drawn after it go there too). The projection shows where a program reads it outside its position:
    `Klei/BatchedAnimation`, `BatchedAnimationHuman` and `BatchedAnimationConduit` take the light
    buffer at `(MatrixVP · world position).xy · (0.5, -0.5) + 0.5`. The overlays draw the
    buildings and pipes they show with `overlayNoDepth`, a camera to the screen with no image
    effects; with the back buffer's projection they took their light from the position mirrored
    about the screen's middle row. Against the original in a mid-game colony's materials overlay,
    the pixels more than 40 levels off went from 1.6 % to 0.01 % (`gl-lightpool`); what is left
    in the other overlays is status icons and pipe contents, which move with real time.
  - **`Klei/Stars`.** A program that derives texture coordinates from its clip-space position
    therefore reads them turned over in a render texture. `Klei/Stars` (the space and nebula
    background, drawn into the base camera's render texture) takes its UVs from clip y, so its
    layers sit mirrored about the screen's middle row compared with GLCore. The original shows the
    same on Direct3D 11 and Vulkan (measured on Windows: its shots match ours on Vulkan and differ
    from the Linux GLCore original by 12 % of the pixels). Vulkan lanes compared with the Linux
    original therefore differ in space (OpenGL draws `Klei/Stars` so on Windows: §3.5, Engine
    renderer).
  - **Projection and depth.** The projection the programs read (`UNITY_MATRIX_P` and the products
    with it; `RenderConventions`) maps depth to [1, 0], near to far. `_ZBufferParams` takes the
    reversed form, and `unity_CameraProjection` keeps the camera's matrix. Depth tests compare the
    other way (Less and Greater, LessEqual and GreaterEqual swapped), depth offsets are negated,
    clears write 1 - the value asked for, and new depth surfaces start at 0.
  - **Rectangles.** Viewport and scissor rectangles keep OpenGL's bottom-left origin: unchanged in a
    render texture, turned over in the back buffer, as are `ReadPixels` of the screen.
  - **Front faces.** Unity's front faces are clockwise on screen, which Vulkan calls clockwise in
    the back buffer and counter-clockwise in a flipped render texture.
  - **Absent mesh channels** read OpenGL's constant attributes (white color, position (0, 0, 0, 1),
    zero otherwise) from a stride-0 buffer.
  - **The OpenGL device** keeps its conventions; the game sees a Vulkan device (D54).
- *Execution.*
  - **Passes.** A target is a dynamic-rendering pass. Its first draw or clear begins it (a clear
    with nothing drawn yet is the pass's load op). It ends when the target changes, a copy must run
    outside it, or the frame ends.
  - **Pipelines** are made on first use per program, resolved pass state, vertex layout, topology
    and target formats. Each draw's key is hashed once, and the last draw's pipeline is tried first.
  - **The pipeline cache.** The driver's pipeline cache is kept in the player's cache folder
    (`vulkan-pipelines.bin`; `VkPipelineCacheFile`):
    - Shutdown writes it to a new file moved over the old.
    - The file holds the driver's data behind our header with its length and SHA-256.
    - It is read back only when it is whole and its Vulkan header names this GPU (vendor, device)
      and driver (pipelineCacheUUID). Otherwise it is discarded and logged, so a damaged or foreign
      file never reaches the driver.
    - `ONI_VK_PIPELINE_CACHE=0` leaves it unread.
    - On Windows (NVIDIA) a mid-game load's first frames make about 80 pipelines in 67 ms with the
      cache empty and 10 ms with it read. lavapipe keeps nothing in it.
  - **Set 0** reaches a draw one of two ways:
    - Pushed (`VK_KHR_push_descriptor`), when the program's bindings fit the device's push limit (32
      on NVIDIA and Mesa), through an update template made with the program: one image or buffer
      info per slot, no writes built per draw.
    - For programs with more (Klei's batched animation shaders bind 39, on about half a colony's
      draws), taken from a cache of sets kept across frames (`VkDescriptorCache`). A set is kept by
      the images (by a serial number never reused) and samplers it names. A draw naming what a set
      already names binds it, found by those identities alone; descriptor writes are built only for
      a new set. Sets unused for 60 frames are freed.
  - **Ready textures.** A texture a draw found ready to sample (no attachment of the pass, in its
    sampling layout, nothing to resolve) is stamped with the pass's number, so the pass's later
    draws check it with one compare (`VkReadyStamps`).
  - **Vertex buffers.** A draw's vertex buffers are bound in one call (binding i feeds the program's
    i-th input).
  - **Constant buffers.** A draw's constant buffers are written together to the frame's uniform
    stream (4.2 MB chunks kept for the device's life) and bound by dynamic offsets into a set 1 made
    once per program and chunk.
  - **Streams.** Immediate geometry goes through a host-visible stream per frame, and copy sources
    (texels, staged meshes) through a staging stream in host memory, both in 8.4 MB chunks. The
    first two chunks of each frame slot are kept and the others released once unused for eight
    frames, so a save's burst of uploads does not stay resident.
  - **Why staging is in host memory.** The per-frame stream's memory may be device memory the CPU
    maps (resizable BAR, where VMA puts it on NVIDIA), written across the bus. Texels written there
    took 1.8 ms a frame on a late-game colony against 0.7 in host memory (RTX 3090).
    `ONI_VULKAN_STAGING=device` stages in that stream again.
  - **Memory** comes from VMA, and the first image or buffer of each use logs the memory type it
    got. VMA moves on to the next memory type when one is full, and says nothing: a resource the
    GPU reads that ends up outside device-local memory is logged (the first eight, then each
    power of two) and counted in the `video memory:` line as its kind "in system memory". The
    memory line at start says whether resizable BAR is on (#115).
  - **Over budget** (#162, `VkDevice.Eviction`). A colony can need more texture memory than a small
    GPU's budget: a 4 GB GTX 1650 Ti had 3.18 GB of budget for 3.5 to 3.7 GB of textures, and the
    original was over it too (its counter said 3.25 GB). D3D11 pages the surplus out to system
    memory. On Vulkan VMA spills to system memory instead, and on that card's driver (551.86,
    Optimus, 97 % of system memory in use) the spill failed too: 55 images were never made.
    TexturePagePool's property-texture pages, made per zoom size and used on alternate frames,
    then sampled black on every other frame, and liquids, gases and solids flickered while zoomed
    out. So textures that do not fit make room by eviction:
    - **When.** Every 30 frames the largest device-local heap's use is checked against its budget
      (the driver's with `VK_EXT_memory_budget`) less 128 MB, the room descriptor pools are made
      in, and an image that runs out of device memory tries again after an eviction. AMD's
      Windows driver reports a full heap's budget as its use, never less (#196), so a check
      against the budget alone never fired there. A GPU within its budget pays one budget query every 30
      frames. An integrated GPU's memory is system memory already: only failed allocations
      evict there.
    - **What.** The least recently used textures that no draw, upload or binding used for 120
      frames (within 128 MB of the budget or over it, down to 128 MB and 5 % under it, at most
      256 MB at a time), or for 3 frames (a failed allocation or a descriptor pool needed
      without room, at least 64 MB). Use is the batch stamps textures already carry
      (`LastUsedBatch`, set where a draw binds the texture; the upload's; the storage's) against
      the batch each of the last 256 frames began with, so nothing is counted per draw. The
      pages of zoom sizes not in use, and off-screen animation batch textures, are such textures.
    - **How.** Their levels are copied into a host buffer by a command buffer of eviction's own,
      submitted ahead of the batch being recorded (which does not use them), and the queue
      waited for. A host buffer that cannot be had is asked for again in quarters, down to one
      texture at a time. The texels go into native memory the system may page out (never host-visible
      video memory), and the images and views are destroyed.
    - **Back.** A draw that samples an evicted texture makes its image again and copies the
      texels back ahead of the batch's rendering, as an upload, and frees the CPU copy. An upload
      into an evicted texture makes new storage and drops the copy, so a page that comes back
      into use is never copied back.
    - **Render textures** are never evicted: their contents are the GPU's own (each eviction
      would need a readback), they are few and drawn into every frame, and they have memory of
      their own at the highest priority.
    - **Last resort.** An image that still does not fit: a texture that had one keeps it (as
      before). A new one keeps its uploaded texels as an evicted texture would, a restore is
      tried every 30 frames, and draws that sample it meanwhile are skipped, so their target
      keeps what the previous frame drew there. That is the old data Unity's D3D11 player shows
      in practice, as it pages rather than fails. Black on every other frame is what a missing
      texture gave. This also notes the run as out of video memory for the start-up guard;
      an allocation that eviction made room for does not.
    - The log names each eviction (the first eight, then each power of two) with what it freed,
      and `--frame-stats` counts evictions, restores and skipped draws. The `video memory:`
      line gives the uploaded textures' allocations against their texels, the evicted textures'
      CPU memory, and the texels kept for partial uploads.
    - `ONI_VULKAN_EVICT=off` turns it off.
  - **Barriers.** Each image tracks its layout and last access, and each use makes the barrier it
    needs (a render target's color writes before it is sampled; transfers before and after copies).
  - **Failures.**
    - A pipeline the driver refuses is logged once per program and remembered, so draws with that
      state are left out without trying again. Out of memory is not remembered: the next draw tries
      again.
    - A command that throws ends the open pass and is logged once per kind.
    - A texture's new storage is made before the old one is retired, so a failed allocation leaves
      the texture as it was.
    - A mesh whose new buffer cannot be made draws nothing until its next upload (its submeshes'
      ranges are the new ones). Its old buffer is retired rather than destroyed under recorded
      draws.
- *Frames and uploads.*
  - **Frames in flight.** Two frames are in flight, each with its command pool, fence, stream,
    descriptor pools and the resources released while it was recorded (destroyed once its fence has
    signaled).
  - **Descriptor pools ahead of need** (`PoolReserve`). AMD's Windows driver aborts inside
    `vkCreateDescriptorPool` when video memory is out rather than returning an error
    (oni-moono-crashes#5). The frames' and the descriptor cache's first pools are made with the
    device, each with a spare; a pool that fills takes the spare, and spares are made again at a
    present only while every device-local heap is 128 MB or more under its budget. A pool needed
    with no spare left and no such room first evicts idle textures; the descriptor cache first
    frees its sets that no frame in flight names (unused for 3 frames). On AMD's drivers, with
    still no room, no pool is made (#196: the spare was gone and the next pool aborted): the draw
    is left out, as one whose texture could not be made is, and the log says so once. Other
    drivers make the pool and return an error if it fails. VMA already frees an empty block when
    its heap is over budget, so no release of empty blocks is added.
  - **Batches.** A frame is submitted in batches: at present, and when the main thread needs a
    result. `ReadPixels` is one: it then waits for the queue, a band of about a million pixels at a
    time.
  - **`AsyncGPUReadback`** of a render texture copies it into a host buffer with the frame's work
    and waits for nothing. The frame's fence covers the copy, and when the device thread recycles
    that frame (two frames on) the buffer holds the request's data.
  - **Uploads.** Each batch has an upload command buffer submitted ahead of its rendering. A texture
    the batch has not used yet is updated there, as are new render surfaces (cleared, as OpenGL's
    device clears them) and staged mesh copies. A texture the batch already sampled is updated at
    its place in the rendering, ending the pass.
  - **Mesh uploads.** A mesh upload never writes a buffer that recorded draws read, so they read
    their data without waiting. It goes to one of the mesh's spare buffers when one is large enough
    (at most two: the buffers it replaced, once their frames are done), else to a new one, made an
    eighth larger once the mesh has changed. A mesh changed every frame therefore takes turns
    between a few buffers.
  - **Mesh memory.** On a discrete GPU mesh buffers are device memory the CPU does not map, written
    by a copy from the staging stream ahead of the batch's rendering (0.16 ms of mesh uploads a
    frame on a late-game colony against 0.74 written across the bus). An integrated GPU's are
    written directly. `ONI_VULKAN_MESHES=staged|mapped` decides.
  - **Render target memory.** Color and depth targets get memory of their own (a dedicated
    allocation) at the highest priority when the driver has `VK_EXT_memory_priority`. Textures
    share VMA's blocks. A shared block the system moves out of video memory would take the
    targets in it along, and every pass would then read and write them across the bus (#115).
    With `VK_EXT_memory_budget` the heap budgets in the video memory line are the driver's.
    `ONI_VULKAN_TARGETS=pooled` puts the targets back in the shared blocks.
  - **Partial re-uploads.** Re-uploads into unchanged storage send only the changed rows, as on
    OpenGL.
  - **Replaced storage.** A burst of uploads waits for the queue once its staging passes 64 MB.
    The texture storage it replaced is destroyed there, not at the frame's end, so the textures
    made next reuse its place in VMA's blocks. A mipmap limit's change (Low Res Textures) uploads
    every loaded texture again. Its old storage held to the frame's end left blocks that the
    surviving textures beside it kept: 2.9 GB of video memory and 4.7 GB of commit at the menu
    on an RTX 3090, 2.3 GB and 4.1 GB now (OpenGL 0.9 GB and 2.7 GB, the original 0.9 GB and
    2.5 GB). The rest is VMA's partly used blocks (#114).
- *Presentation.* `VkPresenter` keeps `GlPresenter`'s design:
  - three offscreen back buffers;
  - at most two frames queued (one with vsync);
  - the last frame shown again when one drew nothing or the window's contents were damaged;
  - the splash drawn over the window on the presenter thread (`SplashRain`, shared with `GlSplash`);
  - a minimized window keeping its size (issue #29) while nothing is presented to its 0x0 surface.

  Vulkan's side of it:
  - **One queue.** Both threads submit to the one graphics queue in order (a frame before the copy
    that reads it), so no semaphores pass between them. The presenter leaves the back buffer as a
    color attachment.
  - **The swapchain** is made again when the surface's size or the present mode changes or it
    reports itself out of date. Vsync uses FIFO, no vsync IMMEDIATE (else MAILBOX).
  - **`vSyncCount` 2 to 4** presents each frame that many times under FIFO, an image per vertical
    blank, so the game runs at a half (or a third, a quarter) of the refresh rate as OpenGL's swap
    interval makes it.
  - **Retries.** A swapchain that cannot be made (out of memory during a resize) is tried again
    after 0.1 s, the delay doubling up to 2 s, with no frames shown meanwhile. Presenting is given
    up only after five failures in a row spanning ten seconds. The old swapchain is destroyed either
    way.
  - **Format.** The swapchain format is B8G8R8A8 or R8G8B8A8 UNORM in sRGB non-linear color space,
    written as OpenGL's default framebuffer is (no sRGB encoding).
  - **Windows.** DXGI presents instead when it starts (*Presentation on Windows* above).
- *Device loss.*
  - **At start-up** any failure falls back to OpenGL (*Starting* above).
  - **In play** a lost device cannot be recovered in place: every texture, mesh and program would
    have to be made again, and the non-readable textures have no CPU copy. Switching to OpenGL would
    need the same. So the device thread stops recording, the log names the loss, and the game quits
    with an error. The error says that Vulkan stopped working, that OpenGL can be chosen under
    Renderer in Moono Tweaks or with `--renderer opengl` if it keeps happening, and where the log
    is. Once the window has left the screen, the error stays up until the player closes it, then
    the quit goes on: a message box on Windows, on Linux a desktop dialog when stderr is not a
    terminal (zenity, kdialog or notify-send), as for start-up failures. Test runs
    (`ONI_HOST_NO_DIALOG=1`) show none; the log's `Quit: the error for the player:` line says
    which was shown.
  - **Presenting that fails for good** (a lost surface, a swapchain still not made after its
    retries, a swapchain format that takes no copies) quits the same way rather than running on with
    a black window.
  - **The next start.** Neither leaves a mark for it.
  - **Test faults.** `ONI_VULKAN_FAIL` takes a comma-separated list of faults for tests (`VkFault`):
    - `context`, `device`, `presenter` and `presenter-create` fail start-up at that step;
    - `present-after:N` fails presenting at frame N;
    - `present-oom-after:N` makes three swapchain creations run out of memory from frame N;
    - `alloc-every:N`, `pipeline-every:N` and `program-every:N` make every Nth texture or mesh
      allocation, pipeline or program build run out of memory;
    - `heap-limit:MB` caps VMA's device-local heaps at MB (a small iGPU heap, #114: 1,879 MB);
    - `device-full:MB` fails any texture image past MB of texture images in all, whatever memory
      type VMA picked, so the spill to system memory fails as well (#162), and makes 95 % of MB
      the textures' budget for the over-budget check;
    - `crash-at:N` ends the process at presented frame N as a crash would;
    - `crash-in-instance` ends it before the instance is made, its guard's line written;
    - `guard-build:X` keys the start-up guard to build X.
- *Diagnostics.*
  - **Validation.** `--vulkan-validation` (or `ONI_VULKAN_VALIDATION=1`) enables the Khronos
    validation layer, its messages in the log. `ONI_VULKAN_VALIDATION=sync` adds its synchronization
    checks, `ONI_VULKAN_VALIDATION=best` its best-practices checks (performance warnings; the
    vendor-specific ones are the layer's own settings, such as `VK_LAYER_VALIDATE_BEST_PRACTICES_AMD=true`; the layer has none for Intel).
  - **The layer.** Without an installed one, `scripts/get-vulkan-validation.sh` fetches a pinned
    release (Vulkan-ValidationLayers vulkan-sdk-1.4.363.0 from LunarG's SDK packages, checked by
    SHA-256; on Linux the distro's `vulkan-validationlayers` is used when installed) into the
    gitignored out/local-tools/vulkan-validation/{linux,windows}. The player finds it there (or in
    `vulkan-validation/` beside its executable, where `scripts/run-windows.sh` copies it) and points
    the loader at it through `VK_ADD_LAYER_PATH`.
  - **Counts.** `--frame-stats` counts draws, pipeline binds, render passes, passes ended by uploads
    and submits. GPU frame time comes from timestamp queries. With `--gpu-profile` too, a
    `gpu by pass` line gives each pass's GPU time (timestamps at every pass's start and end), by
    target and the program of its first draw, with the work between passes as `outside passes`
    (VkGpuProfile; #115).
  - **`--check-shaders`** on Vulkan builds every variant and a pipeline for its pass's state, and
    counts what fails.
  - **`ONI_VK_ALT=NAME,...`** (measurement only, with `--frame-stats`; `writes-first`,
    `prepare-every-texture`, `push-writes`) runs the named draw-path changes as before them in every
    other 60-frame window. Each window's counts end in `variant=0` (before) or `variant=1`, so one
    run compares both under the same load (`VkDrawAlternation`,
    docs/research/vulkan-draw-binding.md).
  - **`ONI_VERIFY_VK_DRAWS=1`** (`VkDrawVerify`, qa.sh's verify stage) runs each draw's full work
    beside the draw path's shortcuts and counts where they part:
    - textures skipped as found ready in the pass;
    - set 0's identities against those built with its writes;
    - the cached set against the one kept for them;
    - the pipeline lookup's last-key shortcut against the pipeline kept for the key.

    It logs a `vulkan draws:` summary every 600 frames, and any non-zero count fails `qa-tools.py
    verify`.
  - **`ONI_VERIFY_RAW_LOADS=1`** (`RawTextureLoads`, qa.sh's verify stage) checks each
    `LoadRawTextureData` against a full copy and each upload it skipped against the texels last
    uploaded (`raw texture loads:` summary, every 3,000 loads).
  - **`ONI_RAW_LOADS_ALT=1`** (measurement only, with `--frame-stats`) runs every other 60-frame
    window as before (a full copy and an upload at every `Apply`). Its `raw texture loads` line ends
    in `variant=0` or `variant=1`.
  - **`ONI_CAPTURE_TWICE=full-uploads`** renders each super-sized capture again after every texture
    loaded this way is uploaded in full.

**The Direct3D 11 device (`OniMoono.Desktop.D3d11`, Windows).** It runs the game's shipped
Direct3D 11 programs (D66) with the conventions of the original's own Direct3D 11 player, as
measured in it (`tools/UnityProbe`, an in-process recorder of its frames;
docs/research/d3d11-unity-probes.md and d3d11-captures.md). The work's record, with every
measurement and decision, is [research/d3d11-plan.md](research/d3d11-plan.md). Its main-thread
side is the Vulkan device's (`GlDrawRecorder`, `GlTextures.Prepare`, `GlMeshes.Prepare`,
`GlWorker`); only the work for resources and the device thread differ.

- *Programs* (`D3d11Program`, `Dxbc`, `D3d11Bindings`, `D3d11Variants`, `D3d11Programs`).
  - **An entry** of the shader's platform-4 blob is Unity's header and a 38-byte prefix (bytes 1–3
    the texture, constant-buffer and sampler counts) around one DXBC container. The reader checks
    the container's checksum and signatures as vkd3d-shader reads them, and decodes only the
    declarations the data has (constant buffers, resources, samplers, global flags; models 4.0 and
    5.0); anything else is refused, not decoded untested. Each token value it uses is checked
    against DirectX-Headers by a generated C++ file MSVC compiles in the Windows build
    (`dxbc_check.cpp`). The DXBC bytes reach `CreateVertexShader` and the other stages unmodified.
  - **Bindings.** Unity's parameters (the stage's common ones and the entry's) give each texture,
    sampler and constant buffer its t#, s# and b#; they are checked both ways against the DXBC's
    declarations (kind, dimension, size) and the prefix's counts. `tools/ShaderSurvey d3d11`
    checks all 960 of U60's entries; `--check-shaders` builds every one of the 1,070 subprograms
    with the debug layer on. 68 programs no draw of the game can reach are refused (counted apart).
  - **Mods' bundles** built with Unity 2020.3 carry another entry layout (two keyword lists, the
    parameters in the entry's tail), read too; each pass takes the highest hardware tier per
    keyword set. Unity 2018's table is not read: the original cannot use those bundles' shaders
    either. Programs with inline sampler states are refused (no reachable one exists).
  - **Constant buffers** are one DYNAMIC buffer per stage, slot and size, bound whole and written
    with `Map(WRITE_DISCARD)` when a draw's bytes differ, as the original's are. Matrices are
    column-major, one register per column.
- *Resources* (`D3d11Resources`, `D3d11Formats`).
  - **Textures** take the original's DXGI formats where measured (RGBA32, ARGB32, RGB24 and
    RGBA4444 as R8G8B8A8, Alpha8 as A8, BC1/BC3/BC7, the half and float formats). They are made
    DEFAULT with their texels as initial data. A re-upload into the same storage sends only the
    rows that changed (`UpdateSubresource` with a box), as the other devices do.
  - **Render textures** are a color texture with render-target views per level, and depth as the
    original's: D32_FLOAT_S8X24 above 16 bits (`SystemInfo`'s default depth-stencil format is
    D32_SFloat_S8_UInt), D16 at 16 or less. New surfaces are cleared.
  - **Meshes** are one DYNAMIC vertex buffer and a 32-bit index buffer. An input layout per program
    and mesh layout gives a channel the mesh lacks OpenGL's constant attribute from a small
    buffer stepped never (`InstanceDataStepRate` 0).
  - **Readbacks** copy into a STAGING texture and map it; `AsyncGPUReadback` maps it later without
    a wait.
- *Conventions.* Reversed Z (comparisons reversed, depth cleared to 1 − the value asked for),
  render textures rendered upside down with their rows in OpenGL's order, the screen upright;
  viewport and scissor rectangles turned over in the back buffer; `FrontCounterClockwise` 1 into
  a render texture and 0 into the screen; depth bias −units and −factor; blend color factors in
  the alpha slots as their alpha forms. `D3d11StatesTests` checks the state tables against the
  original's recorded ones.
- *Threads.* A `GlWorker` ("Direct3D 11"): the device thread alone uses the immediate context and
  the swap chain, as Microsoft's multithreading guide asks of DXGI calls; one frame in flight. No
  deferred contexts or command lists (the original uses none). On a late-game colony the main
  thread is the bottleneck and waits for the device under 0.1 ms a frame.
- *Presentation* (`D3d11SwapChain`, `D3d11Present`, `D3d11Exclusive`, `D3d11LoadAnimation`). The
  device's own flip-model swap chain on the player window, made on the rendering device, with
  the original's measured settings (2 buffers, FLIP_SEQUENTIAL, R8G8B8A8_UNORM, ALLOW_MODE_SWITCH
  | FRAME_LATENCY_WAITABLE_OBJECT | ALLOW_TEARING, maximum frame latency 2; `Present(1, 0)` with
  vsync, `Present(0, ALLOW_TEARING)` without). The DXGI presenter of the other devices is not
  used.
  - **The screen** is drawn into one of two typeless screen textures, as the original draws its
    screen, and copied (or stretched) into the back buffer at present. The device thread waits on
    the frame-latency waitable once a frame, as the original's main thread does.
  - **Between frames** it shows the last frame again: under the start-up splash, under the
    loading animation during a save load, and as repeats while no frame comes, as the DXGI
    presenter does (*Repeats while no frame comes*). Frame deltas with vsync follow the
    presentation (*Frame deltas with vsync*). These pictures use small programs of the player's
    own (`scripts/gen-d3d11-present.py`, checked against fxc's output); the game's draws use
    only the shipped programs.
  - **Exclusive full screen** is the original's: a second, blt-model DISCARD chain taken into
    DXGI's full-screen state (`ResizeTarget`, `SetFullscreenState`, `ResizeBuffers`). Losing the
    focus, the window goes windowed, as the original's does; a refused switch
    (DXGI_ERROR_NOT_CURRENTLY_AVAILABLE) leaves a fullscreen window. While a chain may be full
    screen, the main thread's waits for the device thread answer sent window messages, as DXGI's
    documentation asks. HDR displays compose it as SDR, as the original.
- *Starting* (`D3d11Context`, `Renderers.Open`).
  - **The adapter** follows the original: `--gpu default` takes `EnumAdapters1(0)`, the adapter
    of the desktop's primary output and `D3D11CreateDevice`'s own default, which the exe's
    NvOptimus and PowerXpress exports steer on hybrid laptops; `discrete` and `integrated` take
    `EnumAdapterByGpuPreference`'s first. Every adapter is logged. A device at feature level 11_1
    or 11_0 (11_0 alone with `-force-feature-level-11-0`), BGRA support on.
  - **auto** refuses a software adapter (the Basic Render Driver), which `--renderer d3d11` takes.
    No driver deny list: none is known to need one.
  - **The guard** is Vulkan's (*Starting* above) with its own file, `d3d11-start-guard.txt`, keyed
    by the adapter's ids, the user-mode driver's version (`CheckInterfaceSupport`) and the build;
    honored under auto only.
  - **A failed step** releases what was made and the next renderer is tried, the reason logged.
    `ONI_D3D11_FAIL` fails a named step for tests (`factory`, `adapter`, `device`, `debug`,
    `swapchain`, `presenter`, `screen`; `removed-after:N`, `mode-changed-after:N`,
    `exclusive-refused`, `crash-at:N`).
- *Device loss.* DXGI_ERROR_DEVICE_REMOVED, _RESET, _HUNG or a driver error from `Present` or
  `ResizeBuffers` logs `GetDeviceRemovedReason`, stops the device's work and quits with an error
  that says how to start on another renderer, as Vulkan's does; the error stays on screen until OK. The device does
  not recreate itself: non-readable textures have no copy to make again (as on Vulkan). Observed
  with a real GPU reset (`dxcap -forcetdr`). DXGI_STATUS_MODE_CHANGED makes the buffers again.
- *Checks.* `--d3d11-debug` turns the debug layer on: each message is counted by its ID and the
  draw that made it, logged in full the first time, and the counts every 600 frames while they
  grow. Only the RENDERTARGETVIEW_NOT_SET warning (an unbound extra target, which the original
  leaves unbound alike) is denied in the storage filter. Every COM interface, method slot and signature, struct, enum, IID and
  DLL export the device declares (`D3d11.cs`, `DxgiInterfaces.cs`, `Gl/Dxgi.cs`) is checked
  against the Windows SDK headers: `tools/ComCheckGen` writes `com_check.cpp` from the built
  assembly, which MSVC compiles in the Windows build and `scripts/com-check.sh` (check.sh). Every
  other native import of `OniMoono.Desktop` must say why it is outside the check.
- *Not done.* No compute shaders, tiled resources or the texture formats the engine cannot upload
  (`supportsComputeShaders` false, as on the other devices).

**Super-sized captures.** `ScreenCapture.CaptureScreenshot(path, superSize)` renders the frame
again as a screen `superSize` times larger would show it (`FrameRenderer.Capture`), superSize
clamped to 16 as the Unity player does (the game's Alt+4 asks for 32 and the original writes 16x
captures; issue #175), the cameras
only: the original's super-sized captures leave out the overlay UI and IMGUI, even when they fit
one render target.

- **Screen-sized textures.** The game renders its world into render textures it makes the
  screen's size (the MRT camera's `MRT0`/`MRT1` and their copies, the light buffer, `_LitTex`).
  For the capture each such texture gets a device texture of the capture's size (its own is
  kept aside and put back afterwards). The cameras still see the screen's size
  (`RenderTextureNative.CaptureLogicalSize`), so the world is drawn at the capture's resolution.
- **Windows.** A capture larger than the GPU's textures or than `WindowPixels` renders in
  windows: bands of the capture's width a few hundred rows tall. Each window's cameras are
  rendered with their projections narrowed to it (`CaptureWindow.Clip`), and the screen-sized
  textures are the window's size. 64 pixels around each window are rendered and cropped, so
  that kernels reading neighbors (bloom, the water's refraction, bilinear reads) see what one
  target would give them. A band is read into one buffer and written through `PngWriter` (at
  level 6: a capture is written in the frame it is taken) before the next.
- **Shaders.** What the windows need from the game's shaders is in `CaptureTiles`:
  `oni_ScreenTile` maps the whole capture's texture coordinates to the window's.
  - `Klei/Liquid`, which reads `MRT0_Copy`/`MRT1_Copy` where its world position,
    `_CameraZoomInfo` and the camera put it on the screen, reads them through it.
  - The programs that derive screen-space patterns or pixel sizes from their clip position
    (`Klei/Stars`, `Klei/Substance`, `Klei/BatchedAnimationShine`,
    `Klei/PostFX/LightBufferCompositor`'s noise, TextMeshPro, `UI/Default`) place their vertices
    in the whole capture and move them into the window after their own main.
- **The light buffer** is rendered once for the whole capture (at most `LightPixels`), since
  kanims read it at their anchor, which can lie far outside the window drawing them. Every
  `_LightBufferTex` read is moved into it.
- **Full-screen passes.** The game's screen-to-world vectors of its full-screen passes
  (`_WsToCs`, `_WsToCcs`) are narrowed to each window.

On Vulkan, Direct3D 11 and Metal, the shipped programs cannot take these changes
(`RenderDevice.CaptureTileShaders`), and the GLCore programs compiled instead read the world's
property textures, which the Vulkan programs draw, turned over. So:

- A capture is one render target up to the GPU's texture size.
- Past that size it is interleaved (`RenderInterleaved`): k x k renders of the whole screen, each k
  times smaller (k the smallest divisor of the scale that fits), the window's origin moved by
  `((i + 0.5) / k − 0.5, (j + 0.5) / k − 0.5)` of a pixel in render (i, j), so that its pixel
  (x, y) is the capture's (k·x + i, k·y + j). Every render is the whole screen, so the stars, the
  light buffer, the water's reads and the full-screen passes need no change. The renders are made
  again for each band of rows, which holds every render's share of it: 128 MB, or up to 1 GB when
  smaller bands would take more than 256 renders (Alt+4, 16x of 2560x1440 under a 16384 limit:
  256 renders of 10240x5760 in 16 bands). Windows without the changes squeezed the space
  background into each band of rows and left black columns at the window edges (issue #175);
  they remain only for captures that would take more than 4,096 renders.
- **Mipmaps.** The GPU picks a texture's level for the render's pixels, each k of the capture's,
  so the world's minified textures came out log2(k) levels coarser than in a render of the
  capture's size (8x was softer than the original's, issue #175). While the renders are made,
  every mipmapped texture other than the render textures takes -log2(k) more bias
  (`BiasMipmaps`). Metal's samplers have no bias.
- `ONI_CAPTURE_MAX_TEXTURE=N` (diagnostics, tests) takes the texture size limit down to N.
- **Long captures.** Between renders the window takes its messages (`MainThreadPump`), so a capture
  of minutes is not "not responding", and the log gives the renders made every 10 s. On Vulkan
  each readback, which waits for the GPU, takes the frame's transient memory again from its
  start (`VkFrames.ReuseFrame`: command buffers, stream and uniform chunks, descriptor sets);
  until it did, a frame of thousands of renders held every render's share until its end. An
  8-bit target is read back as bytes, not converted through floats.

`ONI_CAPTURE_TWICE=tiles:WxH` renders each super-sized capture again in windows of that size,
for a pixel comparison of the two.

**PNG encoding.** `EncodeToPNG`, `EncodeArrayToPNG` and captures write through `PngWriter`
(`Engine/PngWriter.cs`):

- **Filter.** Each row gets libpng's filter choice (the filter whose output, its bytes taken
  signed, sums to the least in absolute value).
- **Deflate.** The rows are deflated with zlib's filtered strategy, at level 9 for `EncodeTo*`
  and 6 for captures. Captures are written as RGB, their alpha dropped, as the original's are.
- **Bands.** The rows are cut into bands of about 2 MB, each filtered and deflated on its own
  pool thread (half the cores, at most 8) and written as one IDAT ending in a sync flush, so a
  band's output follows the last one's in the zlib stream. The Adler-32 is combined from the
  bands' and written in a last IDAT. Bands fall by the image's width alone, so the same texels
  give the same bytes on any machine and thread.
- **Opaque images.** An 8-bit RGBA texture or array whose every alpha is 255 is written as RGB
  (color type 2). The original writes RGBA there, but `LoadImage` gives the same texels for
  both, as does any other reader.
- **No copy.** `EncodeArrayToPNG` reads the caller's rows where they are (pinned), with no copy
  of the image.

**UI rendering.** `Canvas` implements Unity's canvas batching: per root canvas, walk
`CanvasRenderer`s in hierarchy order, apply `CanvasGroup` alpha, `RectMask2D` clip rects
(`_ClipRect` + `UNITY_UI_CLIP_RECT`) and stencil masks (materials from uGUI's own
`StencilMaterial`), and merge draws of the same state into one mesh.

An overlay canvas's draws are first reordered as Unity's batcher orders them, where it cannot
change a pixel (`CanvasLayering`):

- **The order.** Each draw gets a layer above the earlier draws of other states whose pixel
  centers it shares, or the layer of an earlier draw of its own state it overlaps. Then comes a
  stable sort by layer and by the state's first appearance in it, then the merge.
- **Why it is safe.** Two draws that share no pixel can swap, since blending, depth and stencil
  act per pixel. Two that share one keep their order.
- **A draw's pixels** are its baked mesh's bounds on the screen (pixel centers, an eighth of a
  pixel of slack). A draw off the screen reaches none and joins the first draw of its state.
- **What may move.** Only shaders whose vertex programs place each vertex where the mesh puts
  it: UI/Default, Klei's UI/Default Desat and chart lines, and TextMesh Pro's, read in the
  game's programs (TextMesh Pro's `_VertexOffsetX/Y` set makes a barrier). A stencil write (a
  `Mask`'s graphic), a pop and any other shader are barriers that nothing crosses. Draws in a
  nested canvas's space join only each other.
- **Cost.** Overlap tests go through a grid of 64-pixel cells, and the order is kept on the
  canvas while every draw's mesh bounds, material, sheet and transform stand.
- **Not reordered.** Camera and world-space canvases, and super-sized captures, keep the
  hierarchy order.
- **Switches.** `--no-ui-reorder` or `ONI_CANVAS_REORDER=0` turns it off.
  `ONI_VERIFY_CANVAS_ORDER=1` checks every pair of draws that share a pixel by their vertices,
  every 60th order a canvas uses, and that a kept order matches a new one.
  `ONI_VERIFY_CANVAS_PIXELS=1` draws the overlay canvases again into a target of their own, in
  hierarchy order and reordered, every 120th frame, and compares every pixel (with merged
  meshes made for the check: a kept mesh made again for another order within a frame changes
  under the draws already queued).

An overlay canvas draw whose pixels are known from its mesh (the shaders that may move, above,
without a vertex offset) and whose baked bounds lie wholly beyond one edge of the screen is left
out before the ordering: it would change no pixel's color, depth or stencil. That holds for a
`Mask`'s stencil write and pop too, so the stencil the screen holds, and every test of it, is
the same; the barriers left out no longer divide the draws between them, which is exact for the
same reason. A late-game starmap at its default zoom leaves out about 1,900 of 3,000 draws. Draws
that follow the pointer layer, super-sized captures and `RenderOverlaysInto` keep every draw.
`ONI_CANVAS_OFFSCREEN=0` draws them all; `ONI_VERIFY_CANVAS_OFFSCREEN=1` checks each draw left
out vertex by vertex and compares every pixel of the overlays drawn with and without them every
120th frame. An element whose shader reads no vertex position (Klei's `BatchedAnimationUI`) is
baked in its own space, as its positions are never read: one that moves is not baked and
uploaded again (`ONI_CANVAS_BAKE_UNREAD=1` bakes it as before). `ONI_CANVAS_CENSUS=1` logs the
overlay draws by kind, on and off the screen.

A renderer with `cullTransparentMesh` on (the default for one added at run time) whose mesh has
every vertex alpha below 0.001 is not collected, as measured in the original
(`docs/cleanroom/ugui.md`, "CanvasRenderer.cullTransparentMesh"). It is still numbered and still
takes raycasts, but its geometry is neither baked nor batched. Each geometry `SetMesh` copies
answers the test once. `ONI_CANVAS_CULL=0` turns it off. `ONI_VERIFY_CANVAS_CULL=1` tests every
vertex again at each build and logs any difference.

**UI raycasts.** A `GraphicRaycaster` tests every raycast target of its canvas each frame: its
flags, whether it sits under a closed screen, its rect at the pointer, then its raycast filters.
It keeps the graphics that reach the filters and reuses them while nothing read before the
filters has changed (`RaycastInputs`):

- The pointer position.
- The canvas's graphic list, camera mapping and far plane.
- The canvas object's hierarchy version, RectTransform moves and resizes at or below it
  (counted in `MarkDirty`) and world matrix.
- Each object above it (its own changes and the walk's closed-screen mark).
- The numbering of each sort root above it.
- A global version for `raycastTarget`, `raycastPadding`, `cull` and the like.

Keys are per canvas because the game keeps all its UI under one object that changes every frame.
A reuse still asks those graphics' filters, which may read anything, and sorts by depth as
before. `ONI_RAYCAST_CACHE=0` turns it off. `ONI_VERIFY_RAYCAST_CACHE=1` makes each reused pass
afresh too and logs any difference.

### 3.6 Platform

`OniMoono.Desktop` runs on GLFW, through its own binding (`Glfw/`: the declarations, checked
against GLFW's headers by `scripts/c-header-check.sh`, and `GlfwWindow`, which keeps the window's
state):

- **Window:** one window, with a GL 4.5 core context or for a Vulkan surface (made again for
  OpenGL when Vulkan cannot start on it), vsync, resize, fullscreen/windowed modes
  (`Screen.*`), monitors/resolutions, DPI.
- **Keyboard:** GLFW key → Unity `KeyCode`. Character keys go through the active layout, as the
  game's Input Manager has "Use Physical Keys" off (`KeyboardLayout`, measured on AZERTY).
- **Text input:** whole code points from GLFW's character callback.
- **Mouse:** buttons, position (bottom-left origin) and scroll, and hardware cursors from
  `Texture2D`.
- **Clipboard and focus events.**
- **Legacy Input Manager** axes/buttons come from `globalgamemanagers` `InputManager` settings,
  with Unity's gravity / sensitivity / dead-zone smoothing.

On X11 a hardware cursor keeps its texture's size, as in Unity's Linux player: with Klei's 32x32
`cursor_arrow`, XFixes read the shown cursor in both players as 32x32 with its hotspot at (2, 2),
the same pixels, with `XCURSOR_SIZE` unset, 48 or 64 and with `Xcursor.size: 48` in the display's
resources (on Xvfb). On Windows `Win32Cursor` scales it with the pointer size, as the original
does (issue #18); Wayland compositors are unmeasured.

On Windows the window takes IME input only when `Input.imeCompositionMode` asks for it
(`ImeInput`): `On`, which a focused TextMeshPro or uGUI field sets, or `Auto` with an IMGUI text
field focused. Otherwise its input context is taken away, so an IME such as Microsoft Pinyin
leaves the game's hotkeys alone (issue #30).

- **The original,** measured with the Chinese layout on its window and UnityPlayer.dll's imm32
  calls logged: `ImmAssociateContext(hwnd, NULL)` outside text fields,
  `ImmAssociateContextEx(hwnd, NULL, IACE_DEFAULT)` in one, applied at the window's next focus,
  layout or key message.
- **Ours** applies a changed mode at the start of the next frame's event poll, before the
  messages since are read. It applies it again, changed or not, when the window gains the focus
  or its input language changes (`Win32Ime`: `WM_SETFOCUS`, `WM_INPUTLANGCHANGE`). Applied only
  as it changed, a player with a Chinese IME reported W, A, S and D doing nothing until Caps
  Lock was toggled. The original's re-applying at key messages is not copied.
- **Composition,** as in the original: the text being composed is `Input.compositionString`
  (`WM_IME_COMPOSITION`), which TextMeshPro and uGUI fields show at the caret, and the composed
  text arrives as typed characters. The IME draws no composition window of its own (measured in
  the original with Microsoft Pinyin on its thread and `ImmSetCompositionString`: the string,
  and no new window; ours showed the IME's window at the screen's top left before). The
  candidate list is the IME's window, placed at `Input.compositionCursorPos`, which a focused
  field sets to its caret's bottom left, through the input context's composition and candidate
  forms. The original sets neither form nor a system caret by then, so where it places the list
  is unmeasured; for the same caret in the same field its `compositionCursorPos` was 8 pixels
  right of and 31 below ours (unexplained: the text's layout and rect were the same).
- **The main thread** is a single-threaded COM apartment, as the original's is (`MainApartment`;
  measured with `CoGetApartmentType`: ours was MTA, as .NET makes it). Text Services Framework,
  which current IMEs such as Microsoft Pinyin use, is apartment-threaded. The runtime still
  treats the thread as MTA, so its waits never dispatch window messages, as Mono's never do.
  `ONI_MAIN_APARTMENT=mta` leaves it MTA. An IME takes keys only for the foreground window,
  which test runs never are, so this was checked by hand on U60, windowed with Vulkan, with
  Microsoft Pinyin in Chinese mode: in the build menu's search the composition showed
  underlined in the field, the candidate list opened just under it, and the chosen characters
  were typed; in play W, A, S and D panned the camera. Borderless fullscreen and OpenGL with
  DXGI were not tried by hand, nor was the MTA build, so that the apartment was the cause is
  not confirmed.
- **X11 input methods** are untouched (none was available to measure).

A minimized window keeps the size it had, as in Unity's player: Windows reports its framebuffer
as 0x0, but `Screen.width`/`height`, `Display.renderingWidth`/`Height` and the cameras' pixel
sizes stay what they were, and frames go on rendering at that size until the window is restored
(measured in the original, windowed and fullscreen; issue #29, where the game's
`LightBufferCompositor` asked for a temporary of `Screen.width / 8` pixels). Minimized, a
Windows window sits at -32000,-32000, on no monitor; it keeps the monitor it was on. While no
monitor is connected at all (Windows takes every display away while a graphics driver installs
or restarts, and GLFW then lists none), the desktop mode and DPI are the last ones read and
`SetResolution` does nothing: GLFW's monitor functions read a null monitor without checking, which
crashed in `ntdll` (#87). At start-up the window waits up to 2 s for a monitor to come back, then
opens without one: at the size asked for (else 1920x1080) at 0,0, exclusive fullscreen as a
fullscreen window (crashes#29; `ONI_TEST_NO_MONITOR=1` opens it so, for
tests/e2e/no-monitor-at-start.yaml).

**Start window.** The window opens in the mode and size it had at the last run, as Unity's player
does (`ScreenManagerPrefs`), then the game applies the resolution in its own settings
(`GraphicsOptionsScreen.SetResolutionFromPrefs`). Opening from PlayerSettings alone (borderless at
the monitor's size for this game) showed a fullscreen window for a moment before a windowed one.
- **The original's keys** (measured: its Linux `prefs` file, and on Windows its registry key
  `HKCU\Software\<company>\<product>`, each value name suffixed `_h<hash>`, the 32-bit
  `h = h * 33 ^ byte` hash from 5381 of the name, values REG_DWORD): `Screenmanager Fullscreen
  mode` (the `FullScreenMode` value: 0 exclusive, 1 fullscreen window, 3 windowed), `Screenmanager
  Resolution Width`/`Height`, `Screenmanager Resolution Use Native` (1 when the size was the
  monitor's), and the PlayerSettings defaults they were saved under (`… Default`: 1024, 768,
  native 1, mode 1 for this game). Windows also holds `Screenmanager Window Position X/Y`,
  `Screenmanager Resolution Window Width`/`Height`, `Screenmanager Native RefreshRate
  Numerator`/`Denominator` and `Screenmanager Stereo 3D`.
- **Ours** writes the first set through PlayerPrefs, to the same store (§6), at each
  `Screen.SetResolution` and at quit (Screen.width/height, the
  window's mode), and opens from them: a saved native size opens at the monitor's size, and a
  saved window with other `… Default` values (a build with other PlayerSettings), an invalid
  mode or a size not above 0 is ignored for PlayerSettings'. `-screen-width`/`-height`,
  `-screen-fullscreen` (0 windowed; 1 makes a windowed start a fullscreen window) and
  `-window-mode` (over `-screen-fullscreen`) take precedence over either. A windowed size larger
  than the work area opens maximized, as at a `SetResolution`. The log's `window: opens` line names
  the start window and where it came from.
- **Not handled:** the saved position (ours centers the window), the windowed size kept while
  fullscreen (`Resolution Window Width`/`Height`) and the refresh rate. The two players share
  the values, so Moono opens in the mode and size the original saved last.

A fullscreen window (`FullScreenWindow`, the game's Fullscreen option) at a resolution smaller
than the monitor's renders at that resolution and stretches it over the window, as Unity's player
does.

- **Measured in the original Linux player** on a 1280x720 Xvfb screen (`Screen.SetResolution`,
  and the Graphics options' Apply):
  - At 960x720 `Screen.width`/`height` and `Display.renderingWidth`/`Height` are 960x720,
    `systemWidth`/`Height` and `Screen.currentResolution` stay 1280x720, and
    `Screen.resolutions` is unchanged. So were 1024x576 and 800x600.
  - A size larger than the monitor is cut per axis (1600x600 gave 1280x600).
  - The picture fills the whole screen, its aspect not kept (no bars), bilinearly filtered (the
    screen at 1024x576 matched a bilinear stretch of the capture to a mean of 0.04 per channel,
    nearest-pixel 1.26).
  - The pointer maps into the rendered frame by the same stretch (`Input.mousePosition` was
    (120.75, 718) with the pointer on the screen's pixel 161,1 at 960x720).
  - Captures and `ReadPixels` of the screen return the rendered size.
- **Ours** keeps the window the monitor's size (`GlfwPlatform.WindowFramebufferWidth`/`Height`,
  what the presenter fills) and renders at the size asked for (`FramebufferWidth`/`Height`,
  which `Screen` and `Display` report). The presenter's copy to the window (OpenGL's blit, into
  DXGI's shared texture too; Vulkan's `vkCmdBlitImage`) stretches it with linear filtering, as it already did for a frame
  drawn before a resize, and `ToPixels` maps the pointer with `WindowToRendering`.
- **On Windows** (a 2560x1440 second monitor, `SetResolution(1280, 720, FullScreenWindow)`) the
  original kept its window 2560x1440 and reported 1280x720 for `Screen.width`/`height` and
  `renderingWidth`/`Height`, 2560x1440 for `systemWidth`/`Height`, and, unlike on Linux,
  1280x720 for `Screen.currentResolution` (`GlfwPlatform.CurrentResolutionOf`). Ours matches,
  through DXGI and SwapBuffers.
- **At start-up** a fullscreen window renders at the monitor's size, also when a smaller size was
  saved (the game applies its saved resolution on its first frames).
- **Not measured:** the pointer's mapping on Windows; exclusive fullscreen (on Linux the
  original reported `ExclusiveFullScreen` with a centered 960x720 window; ours keeps a
  fullscreen window there); and whether Unity scales a hardware cursor with the picture (ours
  does not).

Off Windows a fullscreen window asks the window manager for fullscreen, as the original does: it
is the monitor's window in GLFW (`glfwSetWindowMonitor` at the monitor's current video mode, which
changes no mode), and GLFW sets `_NET_WM_STATE_FULLSCREEN` on X11 and xdg_toplevel's fullscreen on
Wayland, so it covers the desktop's panels.
- **The original** runs on SDL 2 (bundled in its `UnityPlayer.so`, Unity 6000.3) as an X11 client,
  XWayland under a Wayland compositor; native Wayland only with `-force-wayland` ("Activate
  experimental Wayland support", Unity's player command-line reference). Its Fullscreen option asks
  the window manager for `_NET_WM_STATE_FULLSCREEN` (measured under the model below, and taken off
  again for a window). Ours prefers GLFW's X11 backend too (DISPLAY set).
- **Before (issue #108)**, the window was only undecorated and monitor-sized: KDE Plasma 6 on
  Wayland kept it above its panel, 1920x1004 on a 1920x1080 monitor, and the game rendered at that
  size. `tests/e2e/issue-108-fullscreen-over-panel.yaml` plays the Fullscreen option under
  `scripts/e2e-wm.py`, a model of that desktop (EWMH, a 76-pixel panel, undecorated windows kept
  above it), in both players. KDE itself is not measured.
- GLFW minimizes a monitor's window when it loses the focus; that is off (`GLFW_AUTO_ICONIFY`), as
  SDL leaves a fullscreen-desktop window up.
- At start a fullscreen window is shown before it takes the monitor (GLFW maps it then anyway), so
  for a moment a window manager may still keep it above its panel.
- **On Windows** the fullscreen window stays a monitor-sized popup, which covers the taskbar.

Known limitations, not handled:
- X11 layouts with several groups (us,ru and a group switch) are unmeasured in the original;
  ours maps keys through the group in effect at each press.
- Wayland has no window positions (`-monitor`, centering and restore placement do nothing there),
  no window icons, and a layout's first level only for key codes; the original's Wayland app ID
  is unmeasured.
- Outside the window the pointer is read each frame (`FollowCursorOutside`); over another window
  that covers ours it is inside our client area, where GLFW reports no movement, so
  `Input.mousePosition` stays where the pointer was last over ours.
- At start a windowed window's client area is centered on its monitor (not its frame, as for a
  restored window: about 11 pixels higher at 100% scaling). The original on Windows starts where
  it saved its window last (its registry key's `Screenmanager Window Position X/Y`: measured with
  the U59 copy, which held 0,0, as a 1024x768 client at 2561,31 on a second monitor at 2560,0);
  ours saves the mode and size but no position (*Start window* above), and the original's first start, with none saved, is unmeasured.

### 3.7 Text and fonts

TMP runs as shipped. The engine provides what it needs: `Font`, `TextCore` data types,
`FontEngine` used only for dynamic atlases, and `TextGenerator` for the legacy `UI.Text`
(debug/mod screens).

- **FreeType** is `libfreetype.so`, `freetype.dll` and `libfreetype.dylib` (our builds),
  through our own P/Invokes (Unity links FreeType statically; the game ships none). Its
  records' C `long` fields are `CLong`, 64-bit on Linux and 32-bit on Windows. OpenType layout
  data FreeType does not expose (GPOS `kern`/`mark`/`mkmk`, GSUB `liga`, GDEF classes, legacy
  `kern`, OS/2) is read from the sfnt tables in managed code.
- **Atlases**: Unity's MaxRects packer over TMP's free/used rect lists (glyph + padding on each
  side). SDF modes rasterize the outline (×8/16/32 supersampled for `SDF8/16/32`) and run
  Gustavson's anti-aliased EDT. The field is 0.5 on the outline with spread = padding + 1
  (TMP's `_GradientScale`), measured against the game's own SDF atlases.
- **Legacy fonts** (class 128) render glyphs on demand into the font's own `Font Texture`
  (Alpha8, from 256², packed on a skyline, grown when a rebuild with the current frame's glyphs
  still overflows) and raise `Font.textureRebuilt` on rebuilds.
  - **Faces.** Glyphs come from a chain of faces, each glyph from the first face that has it
    (`FontNative.Chain`, docs/cleanroom/ugui.md "Legacy Text glyph placement"): a font's own
    data, else (the built-in `LegacyRuntime`, fonts from `CreateDynamicFontFromOSFont`) the
    first installed OS font of `m_FontNames`, then on Linux FreeSans, DejaVu Sans and
    Liberation Sans, as measured; with real bold and italic faces. Off Linux (unmeasured) the
    last link is the built-in Liberation Sans from the game's own font asset, which the
    TextCore font engine also loads for data-less fonts.
  - **Rendering.** Glyphs are rendered unhinted at whole-pixel sizes, with whole-pixel advances
    and a one-pixel padded box. The generator rounds line metrics, line starts and the block's
    top to whole pixels, and kerns by the font's serialized `m_KerningValues`.
  - **Arial.** `Resources.GetBuiltinResource<Font>("Arial.ttf")`, the font's name before Unity
    renamed it (LegacyRuntime's `m_FontNames` is still `["Arial"]`), gives LegacyRuntime. It is
    the only font in `unity default resources`, and the original gives mods that ask for Arial
    (the only built-in name the Workshop builds in `out/ws` ask for) a font without an error.
  - **Size.** A dynamic font is laid out at the text's size times the canvas scale, rounded
    down to whole pixels (measured in the original: a 10-point Text on the game's 0.86 canvas
    is as wide as at 8 pixels).

### 3.8 Audio, video, other modules

- Audio: FMOD through the game's own `FMODUnity` + native `libfmodstudio.so`. The engine
  supplies what FMODUnity needs (paths, Transform, components, Timeline/Playables types). One
  game tweak guards it:
  - **`fmod-steal-fix`** patches FMOD's own write to a freed instance (a bus steal of an
    instance still loading) in memory, after `RuntimeManager.Initialize`, only for the FMOD
    version, file hash and bytes it was written for (docs/tweaks/fmod-steal-fix.md).
  - `fix-released-sounds`, which cleared the handles of instances the game had released, was
    retired with U60 764961: the game clears them itself. `fmod-quarantine`, FMOD's allocations
    from a heap in Moono's executable that held freed blocks back and checked them (the heap
    corruption of issues #72, #73, #58 and #78), left with it.
- Video: `VideoPlayer` decodes VP8 WebM from `resources.resource` with our own EBML demuxer and
  our own VP8 decoder (`Video/Engine/Vp8`, a port of RFC 6386's reference decoder) on a decode
  thread per player, so no codec library is needed on either platform.
  - VP8 decoding is exact by specification, and every frame of the game's 18 clips decodes to
    the same planes as libvpx, which the tests use as reference.
  - Frames are converted to RGBA on the CPU with the exact formula of the build's own
    `Hidden/VideoDecode` shader (BT.601 limited range, bilinear chroma) into a CPU `Texture2D`
    that the device uploads. A GPU path running that shader on the planes can replace the
    converter.
  - The game's clips have no audio tracks (and the game sets `audioOutputMode = None`). Video
    audio is not played.
- `Animator`: AnimatorController state machine + AnimationClip curve evaluation for the
  properties the game animates (UI).
- `ParticleSystem`: the modules the prefabs actually enable, and for systems mods build by
  script `Emit(EmitParams, count)`, the velocity limit and z rotation over lifetime, as
  measured (`tools/UnityProbe`, `particleemit`). Decor Pack S's snow machine (issue #164)
  brought the single-sided edge shape, linear velocity over lifetime and its speed modifier,
  plane collision, rotation by speed, single-row texture sheets (a random or set row) and 3D
  start rotation on billboards, as measured (`particlesnow`, j0013390; `ParticleSnowTests`):
  the module's velocity moves a particle without becoming its velocity, and the speed modifier
  scales both; a particle stops where its radius (size × radius scale / 2) meets a plane, its
  total velocity then losing the normal part times (1 - bounce) and scaled by (1 - dampen).
  Noise is a smooth field of Unity's strength and scale (damping divides the strength by the
  frequency), not Unity's own field; its size amount is not applied. The original on Linux
  (GL under WSL) draws these flakes, whose "UI/Default" shader writes only the first of the
  world camera's two targets, with a bloom halo, larger and brighter; the original on Windows
  (Direct3D 11) and the reporter's screenshot draw them crisp, as ours does (run
  20261202-131031-0723dbff: median flake 49.5 pixels against ours' 51, the Linux original's
  69.5). `BloomEffect` masks the frame by the second target (`_MRT1`), so a halo there is
  likely that GL stack's value for a target the shader leaves unwritten (not measured). Other features no game
  data uses (in mods' bundles: clamp velocity, rotation, world collision, orbital velocity,
  lights, sub emitters, other shapes and texture-sheet or trail variants…) are not simulated.
  The system loads without each and logs it once (`[engine] particles: … is not simulated`).
  Play on a playing system, looping or not, emitting, stopping or past its duration, starts it
  over: time 0 and the start delay again, its live particles kept (`particleplay`, j0010510,
  j0010533; Portal Network's fire thrower replays its smoke so at each boom, and without the
  delay its smoke rose dark above the fire).
- `ParticleSystemRenderer`: billboards, stretched particles and mesh particles, with the custom
  vertex streams, the custom data module and flipping that Cartoon FX effects use (Portal
  Network, PortalNetwork+ and Spring Festival Pack), as `BakeMesh` gives them in the original
  (`tools/UnityProbe`, `particlestreams`, j0010421, j0010424, j0010426, j0010438; `ParticleGeometryTests`):
  - *Custom vertex streams.* Position, Normal, Tangent and Color go to their own attributes;
    the other streams are packed in order into TEXCOORD0.xyzw, TEXCOORD1.xyzw, …, a stream
    running on into the next register when it does not fit, the last register as wide as the
    components it holds. UV2 is UV without a texture sheet and the next frame with one;
    AnimBlend is the frame's fraction. Stable random numbers are the particle's own (Unity's
    generator is not reproduced). Streams the geometry does not fill (varying random, noise,
    rotation, vertex id…) read 0 and are logged.
  - *Custom data.* Custom1 and Custom2 are the module's curves (vector mode, components past its
    count 0) or gradient (color mode) at the particle's normalized age; 0 with the module off.
    `SetCustomParticleData` is not implemented.
  - *Flipping.* That proportion of the particles, picked at random, mirrors its texture
    coordinates (x the u, y the v) on billboards and stretched particles, and its mesh's x on
    mesh particles.
  - *Stretched particles.* The quad trails the particle: u runs from the head (0) to the tail
    (1), v across (1 on the side `cross(toward the camera, velocity)`); the particle's rotation
    is not applied; the pivot moves it by pivot.x widths across and pivot.y lengths along.
  - *Mesh particles.* Each vertex of the renderer's mesh is scaled by the particle's 3D size,
    moved by the pivot (in units of the mesh's bounds, z toward -z), turned by
    `Quaternion.Euler` of the particle's rotation and then by the alignment (View: the camera,
    Local: the emitter, World: none), and placed at the particle. Normals and tangents turn
    with it; colors are the mesh's times the particle's; UV and UV2 are the mesh's first two,
    mapped into the texture sheet's frame and next frame; what the mesh lacks reads 0. Facing and Velocity alignments draw world-aligned, and flips on
    y or z are not drawn (logged).
  - A shader whose active subshader has no forward pass draws the forward pass of the first
    later subshader that has one (D68).
- `UnityWebRequest` → `HttpClient`; `ImageConversion` → stb_image / stb_image_write
  (`Core/StbImage.cs`); `JsonUtility` → the shared layout builder; `Physics.Raycast` → the
  colliders present in data; IMGUI → clipboard and the event/GUI surface the code paths touch.
- 2D physics is not simulated: no step moves a `Rigidbody2D` and no contact or trigger message
  (`OnTriggerEnter2D`…) is sent.
  - The game creates no 2D bodies. For mods that do, the bodies' and colliders' settings are
    kept as given (`bodyType`, `mass`, `gravityScale`, the dampings, `isTrigger`,
    `CircleCollider2D.radius`, `Physics2D.IgnoreLayerCollision`'s matrix…), so their prefabs
    build (Twitch Integration's glitter pufts, Chaos Events for Twitch Integration's Omega
    Sawblade).
  - `Rigidbody2D.AddForce`, which only a step could honor, is not implemented: Chaos Events'
    sawblade fails with MissingMethodException once its event homes in.
- Unity's internal binding attributes (`UnityEngine.Bindings.NativeHeaderAttribute` and the
  like, in `SharedInternalsModule` and `CoreModule`) exist with Unity's constructors. So a mod
  that merges copies of Unity's modules into its own assembly (Twitch Integration carries
  `InputLegacyModule` and `TextRenderingModule`) has its types' attributes resolve. Before, the
  first one stopped Harmony's `PatchAll` (TypeLoadException) and KMod disabled the mod.

## 4. Threading

The game relies on release-player leniency (*runtime §6*): worker, path-prober, worldgen,
HTTP and FMOD threads call into the engine. Our rules:

1. **Free-threaded:** math/value types; `Application` path and platform getters (immutable
   after startup); `Object ==`/`!=`/`bool`/`name`/`GetInstanceID`; `Component.transform` /
   `gameObject`; `GetComponent(s)`; `Transform.position` and other transform **reads**;
   `TextAsset.text`/`bytes`; `Resources.Load` (loading is serialized by a lock and completes
   on the calling thread, as the game's lazy `Db.Get` needs); `Debug.Log*`.
2. **`Debug.Log*` from other threads** invokes `logMessageReceivedThreaded` alone, on the
   caller, and never `logMessageReceived`, later or queued. That was measured with UnityProbe's
   `logthreads` scenario in the original, for a `Thread`, a thread-pool item and a `Task`. It
   holds too for an exception nothing catches on a thread, which D16 logs there.
   - A message logged on the main thread invokes `logMessageReceived` and then
     `logMessageReceivedThreaded`, at once.
   - The callbacks run before the text is written.
   - A handler's exception ends the call (the handlers after it, and after a
     `logMessageReceived` handler's the threaded event too). It is written as a logged
     exception's text, ahead of the message's, and reaches no callback.
   - A message logged inside a handler is written and reaches no callback.
   - KCrashReporter listens on `logMessageReceived`, so worldgen's errors on its threads open no
     error dialog.
3. **Main thread only** (asserted in all builds, the failure is an exception with a clear
   message, as Unity's "can only be called from the main thread"): structural mutation
   (`Instantiate`, `AddComponent`, `Destroy`, `SetParent`, transform setters, activation),
   rendering and GPU resource APIs, scene loading.
4. Worker-thread writes into `GetRawTextureData` arrays are allowed (plain CPU memory until
   `Apply`). GL calls happen only on the GL thread, apart from the presenter thread's copy
   and swap on the window's own context (§3.5); the device records them on the main thread.
5. Reverse P/Invoke: SimDLL's error callback is created by game code per call; exceptions
   crossing it are fatal on CoreCLR, which matches Unity's crash behavior on that path.
6. **Frame helper threads wait without spinning for long.** Two pools run work the main thread
   waits for:
   - `fast-jobs`' `KFastWorker` threads, for the game's `JobManager.Run`
     (`src/OniMoono.GameTweaks/FastJobs.cs`, `WorkerWakes.cs`, `RunPlans.cs`). A run is handed
     to as many workers as it has items beyond the caller's first, and the caller wakes them.
     Where signaling a blocked worker costs over 4 µs (under WSL2), the caller wakes two and
     each worker that takes the run wakes two more, so the main thread's signals don't grow
     with the workers.
     - The caller claims items too.
     - A worker blocks on its wake count's address: futex on Linux, WaitOnAddress on
       Windows, a monitor on macOS.
     - After a run, workers spin 20 µs only when that call site's next run usually follows
       that soon.
     - Measurements: `ONI_FAST_JOBS_STATS=1`. Why it is built this way:
       [research/worker-wake.md](research/worker-wake.md).
   - The draw recorder's `ForkJoin` helpers (`src/OniMoono.Desktop/Gl/ForkJoin.cs`), which
     sleep on a monitor between runs while the main thread claims chunks itself.

## 5. Numerics

`Vector2/3/4`, `Quaternion`, `Matrix4x4`, `Color`, `Mathf`, … are implemented with Unity's
formulas (including `Mathf.Approximately`, `RoundToInt` banker's rounding, `Random.Range`
inclusive/exclusive rules, `Quaternion.Euler` order ZXY). Results follow the original bit for
bit where that was measured and matters (D25 lists them); elsewhere the aim is algorithmic
equivalence. The runtime's float rounding differs from Unity's Mono (D25) and so does its number
formatting (D2).

## 6. Configuration and paths

`Application.dataPath` = `<game>/OxygenNotIncluded_Data`, `streamingAssetsPath` =
`<dataPath>/StreamingAssets`, `isEditor` = false, `isPlaying` = true.

- **Linux:** `persistentDataPath` = `~/.config/unity3d/Klei/Oxygen Not Included` (Unity's Linux
  rule: `$XDG_CONFIG_HOME/unity3d/<company>/<product>`) and `platform` = `LinuxPlayer`.
- **Windows:** the player is the Windows one. `platform` = `WindowsPlayer`,
  `persistentDataPath` = `%USERPROFILE%/AppData/LocalLow/<company>/<product>` (the LocalLow
  known folder), `temporaryCachePath` under `%TEMP%`, all paths with forward slashes as Unity
  reports them. The game itself keeps saves, mods and its settings under
  `Documents\Klei\OxygenNotIncluded` (`Environment.GetFolderPath`).
- **macOS** (M10; the game's `.app` bundle, Apple Silicon, on the .NET SDK's apphost):
  `platform` = `OSXPlayer`, `SystemInfo.operatingSystemFamily` = `MacOSX`; `dataPath` = the
  bundle's `Contents`, the data in `Contents/Resources/Data`; `persistentDataPath` =
  `~/Library/Application Support/<company>/<product>`, or `unity.<company>.<product>` there when
  that older folder exists (Unity's rule: the oldest folder with data wins; players' reports
  put the game's Mac saves there). The game's saves, mods and settings are in
  `persistentDataPath` itself (`Util.RootFolder`, as on Linux). Caches go to
  `~/Library/Caches/<bundle identifier>`, the player log to
  `~/Library/Logs/<company>/<product>/Player.log` (`MacUserFolders`). `SystemInfo` reads
  sysctl: `processorType` `machdep.cpu.brand_string`, `deviceModel` `hw.model`,
  `systemMemorySize` `hw.memsize`; `operatingSystem` = `Mac OS X 15.7.2`. System fonts come
  from `~/Library/Fonts`, `/Library/Fonts` and `/System/Library/Fonts`. All of it to verify
  against the original on a Mac; CI runs it headless on macos-latest (§9).
- **Moono's caches** are under `temporaryCachePath`, in `oni-moono` (Linux
  `~/.cache/Klei/Oxygen Not Included/oni-moono`, Windows `%TEMP%\Klei\Oxygen Not Included\oni-moono`,
  or the sandbox's own temporary folder): `conversions` (the game's rewritten images, D29, keyed by
  the image's hash and the host build), `mod-type-probes` (mods' probe verdicts,
  D22, keyed by their inputs and led by the host build), the Vulkan pipeline cache and the start-up guards and checkpoints (one file
  each). A host build reads only its own entries, so each update, mod update and game build adds
  entries that later builds never read (a development machine's `conversions` reached 130 GB, about
  190 MB per host build: each build's images of up to 23 game builds). `CachePrune` prunes the two keyed folders once
  start-up reaches the menu, on a background thread: entries of a name format no build reads
  (probe verdicts from before the host build led the name) at once, another host build's entries
  unused for a day (a player's previous version, the day after the update; development checkouts
  side by side keep theirs), this build's entries unused for 30 days, then the least recently used
  over a cap (2 GB for `conversions`, 100 MB on disk for `mod-type-probes`), and unfinished writes
  an hour old. An entry used this session, or written since it started, is never deleted. Use
  costs no I/O on the load path: a hit or write records the entry's name, and the prune sets
  that entry's time to now, so an entry's time is its last use. One `cache: pruned ...` line
  in Player.log says what went.
- **PlayerPrefs** live where Unity's player keeps them, so ours and the original read and write
  the same values (`PlayerPrefsStores`, measured in the original with a probe mod):
  - Windows: the registry key `HKCU\Software\<company>\<product>`. Each value is named
    `<name>_h<hash>`, the hash the 32-bit `h = h * 33 ^ byte` from 5381 over the name's UTF-8
    bytes. Ints are a REG_DWORD; floats a REG_DWORD of 8 bytes holding a double (regedit calls
    it an invalid DWORD); strings a REG_BINARY of their UTF-8 bytes and a NUL. A save writes
    only the values that changed. Values of other names are left alone.
  - Linux: the XML file `<persistentDataPath>/prefs` (`<pref name="…" type="int|float|string">`,
    strings as base64 UTF-8, floats with six significant digits).
  - macOS: the user defaults of the bundle identifier (`~/Library/Preferences/unity.Klei.Oxygen
    Not Included.plist`), read and written through CFPreferences (`CFPreferencesStore`; the
    defaults daemon caches the file, so it is never written directly): ints as integers, floats
    as reals, strings as strings (data and booleans are read too). A save writes only what
    changed. A test run (`--run-home`) keeps them in an XML property list under its run home
    (`PlistPrefsStore`), never in the user's defaults.
  - Changes are written by `Save` and at quit. A key set with another type replaces the old
    value. Reading one as another type gives the default. The original reads a string's first
    bytes as `GetInt` (`"now"` gave 7827310); ours does not.
  - With `--run-home` (test runs) the key is
    `HKCU\Software\OniMoonoTests\<the run home's full path>\<company>\<product>`, so a test
    never reads or writes the game's key. runq deletes its jobs' keys with their Windows
    folders. Unit tests use the file, or an in-memory key.
- **The Windows build** is the same game build as the Linux one (ChangeList 744825). Its
  shaders carry OpenGL programs next to the Direct3D ones, so the same device runs its data.
- **Natives** resolve per platform (`GameLayout`, which tells the layout from the install's
  files):
  - Windows: `Plugins/x86_64/<name>.dll`, then `Plugins/<name>.dll`.
  - Linux: the first `lib<name>.so` anywhere under `Plugins/` in ordinal path order, as Unity's
    Linux player loads and binds them. So a folder Steam left of another branch's build hides
    nothing (#49).
  - The macOS bundle: the executable of `Contents/PlugIns/<name>.bundle` (its Info.plist's
    `CFBundleExecutable`), then `Contents/PlugIns/lib<name>.dylib` and `<name>.dylib` (cimgui).
    Every plugin of the U60 Mac build is universal, so the arm64 process loads Klei's own
    (`docs/research/macos-metal.md`).
- **Steamworks.NET** is built per runtime identifier (library name and callback packing
  differ). FreeType is our build on both.
- **Company/product/version** come from `globalgamemanagers` PlayerSettings.
- **The host** takes `--game <dir>` (default `~/projects/oni-linux`), `--headless` (no window,
  no GL: logic-only frames for tests), `--frames N`, `--capture FRAME:PATH` (§7), and
  `--log <file>`.

The host directory carries a `Restarter` (`Restarter.exe` on Windows, a .NET program), as Klei's
player directory does: `App.Restart` (language change, the mods screen, Moono Tweaks' "Restart to
apply") starts `Restarter.exe` (Linux: `Restarter`) from the folder of
`Process.GetCurrentProcess().MainModule`, with that executable's path, and quits. U59's and
U60's are the same in this; from U60-761654 they also pass the arguments (below).

- **Ours** waits for the player to exit and starts it again with the arguments it was started
  with (recorded by the host in `ONI_MOONO_RESTART_ARGS`, shell-quoted, and
  `ONI_MOONO_RESTART_ARGV`, JSON, with `ONI_MOONO_RESTART_PID`).
- **From U60-761654** `App.Restart` also passes the player's arguments
  (`Environment.GetCommandLineArgs()[1..]`, each in quotes as it is, so one holding a quote or
  ending in a backslash does not survive), on Windows and Linux. Klei's 761654 `Restarter.exe`,
  measured, starts the executable with them at once (no wait for the old process), in the
  executable's folder, with .NET's quoting (`ArgumentList`).
- **Once per process.** However often `App.Restart` is called, only the first call starts a
  Restarter; later ones only quit (`RestartOnce`, a prefix on `App.Restart`; a call whose
  Restarter failed to start counts for nothing). Ours waits for the player to exit, so each call
  used to leave one more game to start: ONI Together asks for a restart after each Steam mod KMod
  installs (its postfix of `KMod.Manager.Install`), so a start that installed 30 subscriptions
  started 30 games at once, each of which installed them again and asked again. In the original,
  Klei's Restarter starts each at once and the single-instance check (below) ends all but one.
- **Ours takes `EXECUTABLE [ARGUMENT...]`.** The recorded arguments win, and the command line's
  are used without them (`RestartCommand`, quoting as Klei's does). It keeps the player's
  working folder, so a relative `--game` still resolves.
- **Which arguments.** Since the game's `GetCommandLineArgs()` gives the game's arguments
  (below), the arguments `App.Restart` passes are those. The recorded ones, the host's whole
  command line, start the player again with the same options and the same game arguments.
- **Which executable**, per install mode ([INSTALL-MODES.md](INSTALL-MODES.md)):
  - Launch options and standalone: the player's own executable, with the Restarter beside it.
  - The versioned install on Windows: the entry point `versioned\OniMoono.exe` hosts the
    player in its own process, so `MainModule` is the entry point and `App.Restart` looks for
    `versioned\Restarter.exe`. The install puts the version's stub there under that
    name too, with the version's `OniMoonoHost.dll` beside both (`PlayerFiles.InstallWindowsEntry`,
    from the installer and the loader mod). Named
    `Restarter.exe`, the native host runs `player\<state\current>\Restarter.dll` with its
    arguments, and that Restarter starts the entry point again, which chooses the version
    again. Before this, the restart failed with "The system cannot find the file specified".
  - The versioned install on Linux: the entry point (our `OniMoono`, or for a version built with
    the SDK's apphost a script) starts `player/<version>/OniMoono` as a child, which
    `App.Restart` names, beside its `Restarter`. The host
    records the entry point in `ONI_MOONO_RESTART_EXE` (`RestartEntry`, for a version folder
    of the install, not a bootstrap copy), and both Restarters start it in place of the
    executable they are given.
- **A copy not from Steam on Windows** (Epic's, `Launch.StandaloneLaunch.IsSteamCopy` false)
  restarts with Moono's `App.Restart`, the Steam build's code (`RestartOnce.RestartHere`): the
  `Restarter.exe` beside the process's executable, then `App.Quit`. Klei builds each store's
  `App` separately, and an Epic player's restart started Epic's Oxygen Not Included without
  Moono (issue #181). An Epic copy was not at hand to read its `App.Restart`.
  `ONI_MOONO_OWN_RESTART=1` uses Moono's on a Steam copy too (`check-restart.sh`).
- **A start with Epic's login code** (`-AUTH_TYPE=exchangecode`: Legendary's `--wrapper`) is not
  started again (`RestartOnce.OneTimeEpicLogin`): the code works for one start, and a restart
  with the same command line failed Epic's login (`AuthExchangeCodeNotFound`) and started the
  game with every DLC off (#181). The game quits, and once its window has left the screen the
  player is told to start it again (`StartText.EpicRestart`, through `PlayerLoop.QuitError`).
  The buttons that restart say Quit: `RestartOnce.SwapRestartLabels` gives the game's
  `MOD_DIALOGS.RESTART.OK` (the mod dialogs', and Moono's update and Moono Tweaks dialogs'),
  `TRANSLATIONS_SCREEN.RESTART` and `METRICS_OPTIONS_SCREEN.RESTART_BUTTON` the text of
  `MAINMENU.QUITTODESKTOP` (the main menu's Quit) in the game's language, at install and after
  each `Localization.OverloadStrings`. They said `MOD_ERRORS.CLOSE` first, which beside the
  dialogs' CONTINUE or LATER read as closing the dialog, not the game. Where the game asks stays the original's: the Mods screen asks once, when it
  closes (`ModsScreen.Exit`), after every toggle, and its CONTINUE keeps the game running with
  the changes saved for the next start; the Spaced Out toggle restarts at once after its own
  confirmation (`DlcManager.SetContentSettingEnabled`), as it is one change
  (`tests/e2e/epic-restart-mods.yaml`); Moono Tweaks' apply button says `CLOSE_TO_APPLY`, and the GitHub update's ready dialog
  `GITHUB_READY` (no "The game restarts now").
  The game's Epic layer (Klei's, in the Epic build only) was not at hand to see whether it takes
  another credential, such as EOS's `PersistentAuth`.
- **Test.** `ONI_TEST_APP_RESTART=FRAME` calls the game's `App.Restart` at the first frame from
  FRAME with `App.instance`; the host clears it, so the restarted player plays on.
  The log's `restart:` line names what a restart starts and the recorded arguments.
  `scripts/check-restart.sh linux|windows` runs it in a temporary versioned install and in a
  player folder started directly, both made from the build output and started as Steam starts
  them (`-- GAME_EXE GAME_ARGS`, the executable under a `Program Files (x86)` path, game
  arguments with a space, a quote and a trailing backslash), and checks from both runs' logs
  that the second run started from the right executable with exactly the same arguments.

**One game at a time.** The game's PlayerSettings have `forceSingleInstance` on (U60, Windows and
Linux builds alike), and Unity's players act on it:
- **Windows.** A named mutex, per session, for the player's executable. A second start finds the
  first one's window, restores it when minimized, brings it to the front and ends. When it
  cannot, it ends with a fatal error ("Another instance is already running").
- **Linux.** A write lock on `unity.lock` beside the executable, holding the first one's process
  id. A second start ends at once ("Player is already running").
- **macOS.** No check of the player's: Launch Services brings a running app bundle to the front
  when the Finder or Steam starts it again.

Ours (`SingleInstance`) does the same on Windows and Linux, for the user and session: the mutex
`Local\OniMoono.Running`, or a lock on `OniMoono.Running.lock` in `XDG_RUNTIME_DIR`. A second
start brings the running game's window to the front (Windows) and ends with exit code 0, before
its log opens, so the running game's log stays as it is.
- **Who takes it.** The process the player starts, after the launch step (a Steam hand-off or a
  versioned install's Linux entry point has ended or started the version's player by then). In
  the sandbox ([SANDBOX.md](SANDBOX.md)) its launcher holds it for the game it runs, which skips
  it. The crash watcher and the crash window are the native host's and never reach it.
- **Restarts.** The Restarter starts the game again only after this process exits, and the system
  lets go of the mutex or the lock at exit, so a restart passes it. Steam may start the game
  while our quit still runs (seconds, saves among them), as after the DLC screen's
  `steam://rungameid` restart. So a game whose quit is agreed marks itself quitting
  (`PlayerLoop.QuitAgreed`: a flag beside the mutex on Windows, `OniMoono.Running.lock.quitting`
  on Linux). A start that meets a quitting game waits for it to exit, up to 15 s, and then
  plays. A start that meets a game that is not quitting ends at once, as Unity's.
- **Test and tool runs skip it,** as they run several players at once: a run home (`--run-home`),
  a process of `scripts/contain.sh` or of runq, made-up Steam installs (`ONI_MOONO_STEAM_ROOTS`),
  headless or batch mode, a check or dump, and a run that ends by itself (`--frames`). The log
  says which (`single instance: not checked (...)`).
- **`--allow-multiple`** (or `ONI_MOONO_ALLOW_MULTIPLE=1`) skips it for any start.
- **Tested** by `scripts/check-restart.sh linux|windows`. `ONI_MOONO_SINGLE_INSTANCE=NAME` turns
  it on in a test run, as a check of its own named NAME that never meets the player's game. The
  player layout calls `App.Restart` three times in a row (`ONI_TEST_APP_RESTART=FRAMEx3`). The
  check then counts the starts (`ONI_TEST_APP_RESTART_STARTS`): the first and one more, which
  passed the check. A second start while a game runs must end at once with exit 0, leaving the
  running game and its log as they are. A start while a game quits slowly
  (`ONI_TEST_QUIT_DELAY_MS`, Linux) must wait for it and play.

**The game's command line (#53).** In the original player `Environment.GetCommandLineArgs()`
gives the game's executable (its full path) followed by every argument the player was started
with, in order: Unity's own (`-screen-width`, `-logFile`) and ones it does not know (`-foo bar
--baz=1 -moddev`) alike. So mods read their own flags there (measured with
`tools/CommandLineTestMod` in the 761654 Linux and Windows players,
`tests/e2e/issue-53-command-line.yaml`). Neither 744825's nor 761654's Assembly-CSharp reads it;
761654's firstpass reads it for `App.Restart` only.

Ours used to give the host's: `OniMoono.dll` and our own options, `-- %command%` included, and
stopped at an unknown `--` option after the game's executable. Now the host sets the runtime's
command line (`GameCommandLine`, through Environment's `s_commandLineArgs`, which
`Environment.CommandLine` is built from too) to the game's before any game code runs
(`Options.GameArguments`):
- the executable: the one Steam's command names after `--`, else the game folder's
  (`OxygenNotIncluded.exe`, `OxygenNotIncluded`, or the Mac bundle's);
- in the Steam form, every argument after the game's executable, as it is. Unity's among them
  are read (but `-logFile`); ours are not (Steam appends a friend's join string there, their
  game's rich presence `connect`, so it could hold any option), and no `--` option there stops
  the player;
- before `--` and in the direct form, Unity's player arguments and stray words with their
  values (anything that does not start with `--`), and each `--game-arg ARG` (any argument,
  `--baz=1` too). Our own `--` options never reach the game, and an unknown one there still
  stops the player with "Unknown option", so a mistyped option of ours is not silently passed on.

The log has a `game arguments:` line with the list.

**Player options (Moono Tweaks).** The game tweaks (`GameTweakNames`), the loading splash, frame
stats and the log's paths come from three places, later ones winning:

1. Built-in defaults: every tweak but `ChangingBehaviour`'s, as `--game-tweak exact`; the moo
   splash; no frame stats; personal paths hidden in the log.
2. The settings file `<persistentDataPath>/oni-moono/settings.json` (`PlayerSettings`). It holds
   only the choices that differ from the defaults, so a default changed by an update reaches
   everyone who has not chosen otherwise. A run home has its own.
3. The command line (`EffectiveOptions`). Any `--game-tweak` value sets the whole set of tweaks
   for the run (`exact`, `all`, `none`, names, `-NAME`), `--splash moo|none` the splash,
   `--frame-stats` the frame stats, `--log-paths hidden|full` the log's paths.

They are read before the log opens, which needs the last. The start of the log names the file
and each option with where it came from.

The main menu's **Moono Tweaks** button, directly below Mods, opens a screen
(`src/OniMoono.GameTweaks/MoonoTweaksMenu.cs`) made of the game's own UI: the Mods screen's prefab
instantiated inactive, its `ModsScreen` swapped for `MoonoTweaksScreen` before it wakes, and the
menu's button prefab and style for the button.

- It lists every option from that list with a toggle and a line on what it does, the tweaks
  that change gameplay labeled so, and rows the command line set dimmed and fixed.
- "Restart to apply" writes the file and restarts through `App.Restart` (the Restarter above),
  and the restarted player reads it with the same command line.
- `--no-tweaks-menu` leaves the button out, as in the original's menu (e2e runs compared with
  it).
- Test runs pin the options: `scripts/run.sh` and `scripts/run-windows.sh` pass `--game-tweak
  none --splash none --log-paths full` first, so a run has exactly the tweaks, splash and log
  paths its own arguments name (`--log-paths full`: the test tools read the run home's paths in
  log lines).

**How game tweaks install** (`src/OniMoono.Host/GameTweaks/TweakInstall.cs`, `TweakChecks.cs`).
A tweak written for one game version must not crash another's start-up or misbehave in it. So
each is checked against the game before it patches anything, and one that fails is off for the
run:

- It is a no-op, and the game's own code runs.
- The log says why in one line (`game tweak NAME: off, `Type.Method` changed in this game
  version`).
- The others install.
- Its Moono Tweaks row is grayed out with "Not available on this game version", its setting
  left as the file has it.

How the checks work:
- *Declarations.* Each tweak's class declares the game members it relies on with
  `[GameMember(use, "System.Void KAnimBatch::UpdateDirty(System.Int32)", fingerprints…)]`
  (`GameMemberAttribute.cs`, one source compiled into the host and `OniMoono.GameTweaks`): each
  method it patches (prefix, postfix, transpiler, finalizer; a prefix that can skip the method
  also `Replaces`), each it reimplements (`Mirrors`) and each member it reaches by name,
  `nameof` included (`Uses`), with the full signature as the metadata spells it; a type it
  takes by name is declared by its name alone (`[GameMember(GameUse.Uses, "PathFinder/Cell")]`).
  `Optional = true` marks a member only some builds have. The code that reimplements a game
  method carries `[MirrorsGame("signature")]`, and a site that reaches game members by names the
  IL does not give, once reviewed, `[NameLookupReviewed("why")]` (both in
  `GameMemberAttribute.cs`).
- *Checks, from metadata alone* (`System.Reflection.Metadata` over the game's files as they are
  on disk, before any load-time rewrite, and over the tweak assemblies; nothing is JIT-compiled or
  run):
  - (1) Every declared member is there with that signature.
  - (2) Every type and member reference from the code of a tweak's classes into an assembly the
    game ships (Assembly-CSharp, firstpass, FMODUnity, Harmony…) resolves. References are
    attributed per tweak by following the code from the class whose `Name` constant is its name
    through every class it uses, nested ones (lambdas, closures, iterators) included.
    `OniMoono.GameTweaks` is built against the game's types, and a changed member would
    otherwise throw only when its code first runs in play.
  - (3) Every member it transpiles, replaces or mirrors has a body whose fingerprint is one it
    declares as reviewed. A fingerprint is a hash of the method's IL with every token written
    as the member or type it names (tokens renumber between builds), branches as instruction
    counts, and its locals and exception clauses by type (`Fingerprints.Of`). Each build with
    another body adds its hash, with the builds' names after it.

  The checks run on a worker from start-up (tens of ms) and the tweaks' install waits for them.
  compact-nav-links and paged-path-grids, whose rewrites run as the assemblies load, take the
  verdict at their first grid (`Decide`): off, the session keeps the game's flat arrays behind
  the rewritten accesses, as when a mod's access can't be rewritten.
- *All or nothing* (`TweakInstall.Guarded`): each tweak patches under its own Harmony ID. When
  its install throws, every patch of that ID is taken back.
  - (4) Each transpiler reports the sites it rewrote (`TranspilerCounts`) and declares how many
    (`Rewrites`). More fails. Fewer passes only when another owner transpiles the method too,
    its transpiler having run first (#41, `CallSiteReroute`). An undeclared transpiler fails.
    The counts are checked at install, when no mod has patched yet; a mod's later patch reruns
    the transpilers without a check.
- *The Moono Tweaks menu* (`OniMoono.GameTweaks.MoonoTweaksMenu`, `GameTweakNames.Menu`) is
  checked and installed the same way, though it is no tweak (no row, no `--game-tweak` name):
  - **Declared.** Its class declares its postfix of `MainMenu.OnPrefabInit` and the fields it
    reads by name (MainMenu's button prefab, parent and style, the Mods screen's parts; the
    Supply Closet's search field `Optional`, as the screen leaves its search box out without
    it). 1 and 2 run on its code with the tweaks', and its install is all or nothing under its
    own Harmony ID.
  - **Apart from the tweaks.** Its reference scan stops at the tweaks' classes, which it
    reaches only to read what each guards (`ModOverlaps.Guards`, each in its own try). A tweak
    that fails turns off that tweak, not the menu.
  - **At run time.** What it takes by name at run time is checked when the first main menu is
    made, before the button is (`MoonoTweaksMenu.Problem`): the main menu's parts, the Mods
    screen's prefab and parts, and its rows' references (`BG`, `Title`, `Description`,
    `EnabledToggle`, `Version`, `ManageButton`), each of its type. The sprites and text style
    it looks up by name are left out of that, as a missing one only leaves an icon blank or the
    body text in the label's style.
  - **Off either way,** the main menu has no Moono Tweaks entry (nor the overlap and update
    badges beside it), one log line says why (`Moono Tweaks menu: off, …`), and the game and
    the tweaks run as without it. The settings file and the tweaks it chose are read before,
    without the menu.
  - **Tests.** `ONI_TWEAK_TEST_MISSING=NAME` (test runs) takes the declared members of a tweak
    or the menu as gone; `ONI_TWEAK_TEST_MENU_MISSING=PART` a part the menu takes at run time
    (`tests/e2e/moono-tweaks-menu-off.yaml`, `moono-tweaks-menu-ui-off.yaml`).
- *The declarations against the code* (`TweakDrift.cs`, offline only: they hold for the code
  whatever the build, so start-up does not pay for them). The code is each tweak's classes and
  what they use, as in 2, stopping at other tweaks' classes.
  - (5) Each game member it reaches by name is declared: `AccessTools.Field/Method/Property/
    PropertyGetter/PropertySetter/Inner/TypeByName/FieldRefAccess` (the `"Type:member"` form
    too), `Traverse`, `Type.GetField/GetMethod/GetProperty/GetNestedType/GetMember`,
    `Type.GetType` and `Assembly.GetType` with a game type's name, and `[HarmonyPatch]`
    attributes. A name is no member reference, so 2 misses it and a rename would fail only as
    the code runs.
    - **How names are followed.** The IL is followed from each `ldstr` and `typeof` through
      the stack, locals, fields (one holding one value wherever it is stored, closures'
      captures included), constant arrays of names (a `foreach` over them) and `string.Concat`,
      to the lookup's arguments. `Traverse.Create(x)` and `x.GetType()` take `x`'s static type.
    - **What must hold.** A lookup with a game type and a constant name must find the member in
      this build and be declared: any declaration of it, on the type that has it (a base type's
      member there), a type by any declaration naming it. Its failure names the site
      (`Type.Method (src/…:LINE)`, from the PDB) and the line to paste, with each overload when
      the name has several.
    - **`nameof`.** A name spelled `nameof(…)` compiles to the same constant and needs the same
      declaration. The compiler checked only that the name exists in the build it compiled
      with, not the member's signature or what it does.
    - **Warnings.** A lookup whose type or name the IL does not give, or a walk over a game
      type's members (`GetFields`, `GetDeclaredMethods`), is a warning listing the site, a note
      once its method or class is `NameLookupReviewed`.
    - **Not followed:** names built any other way, a lambda's parameters, tuples,
      `Expression.Field(x, "name")`.
  - (6) Each `MirrorsGame` marker in that code has a `Mirrors` declaration of the member, with
    its fingerprint for each build (the failure prints the line with this build's), and each
    `Mirrors` declaration a marker.
- Nothing is checked in play: no patch carries a guard or a finalizer for this.
- *Offline* (`OniMoono --game DIR --check-tweaks check|review|declare`, `TweakCheckTool.cs`;
  `scripts/check-tweaks.sh`, run by check.sh over the frozen builds in `/mnt/e/oni-builds`):
  - **check** runs 1–3, 5 and 6 on a build of this branch's game update, then installs every
    tweak and the menu as in play (4, and every patch made must be declared). It fails on any
    tweak or the menu off or anything undeclared (5's warnings do not fail it).
  - **review** runs 1–3, 5 and 6 on any build (a newly downloaded one) and prints each body to
    review with the fingerprint to add once it is. `--tweak-listings DIR` writes the normalized
    bodies for diffing two builds.
  - **declare** prints each tweak's patches as `GameMember` lines
    (`ONI_TWEAK_DESCRIBE=Type::name,…` adds members it reaches by name).
  - `ONI_TWEAK_TEST_UNREVIEWED=NAME` (test runs) ignores a tweak's reviewed fingerprints, as on
    a build nobody reviewed.

Test runs (not the product):

- `--run-home DIR` keeps a run's per-user data under DIR (Unity's paths, and on Windows the
  Documents and local application data folders the game asks .NET for). On Windows its
  PlayerPrefs go to a registry key of DIR's own, on macOS to a property list file under DIR
  (§6).
- `--audio-wav DIR` sends the game's audio to `DIR/fmodoutput.wav` (FMOD's WAV writer) instead
  of the sound device.
- The offline Steam double (`tools/SteamStub`: an ELF library, a PE DLL written directly, or
  on a Mac an arm64 dylib assembled with clang) stands in for the Steam client.

`scripts/run-windows.sh` uses all three.

## 7. Logging and diagnostics

`Debug.Log*` and the logger/handler surface behave as Unity's (the game replaces the handler).
Our engine logs through `EngineLog` into the same Player.log-style file
(`~/.config/unity3d/Klei/Oxygen Not Included/Player.log`), with engine messages tagged
`[engine]`. GL debug output is enabled in debug builds. Unlike Unity's, the file is capped at
about 60 MB (D36), and runs of the same message are folded into one line counting them (D75).

**The hardware facts** (`Engine/Platform/HardwareFacts.cs`). At start-up a background thread
logs the memory sticks for crash triage (memory run above its JEDEC standard by an XMP/EXPO
profile is the commonest cause of crashes nothing else explains):

```
[engine] ram: 32 GB in 2 of 4 slots: 2 × 16 GB DDR4 at 3600 MT/s, 1.35 V (rated 3600; above the standard 3200 MT/s and 1.2 V: XMP/EXPO or overclocked), Corsair CMK16GX4M2B3600C18
```

- **Windows** reads the firmware's SMBIOS memory device records (type 17) through
  `GetSystemFirmwareTable('RSMB')`, which needs no administrator rights: size, type, rated and
  running speed, running voltage, maker and part number per stick. The line flags a running
  speed above the type's top JEDEC bin (DDR3 2133, DDR4 3200, DDR5 6400: DDR5's bins go on to
  8800, but desktop JEDEC modules stop at 6400) or a voltage over 50 mV above its standard
  (DDR3 1.5 V, DDR4 1.2 V, DDR5 1.1 V, which catches DDR5 EXPO at 6000), and mixed sticks
  (sizes, speeds, makers or part numbers differ). LPDDR is not judged. The crash window gets the
  short form after the RAM size (`NativeCrashes.Describe("hardware", ...)`).
- **Linux** needs root for the sticks (dmidecode), so the line gives the total, the EDAC
  driver's DIMMs when one is loaded, and says so.
- **macOS** logs nothing.

**The memory line** (`Engine/MemoryLine.cs`, always on). While a colony is loaded, a minute
after each load and then every 10 minutes of real time, Player.log gets two lines, so a crash
zip after hours of play shows which part of memory grew:

```
[engine] memory: cycle 1,991, game time 1,194,793 s, up 2 min, 2 min since load 1; process private 6.8 GB, working set 9.0 GB; system committed 18.5 GB of 50.9 GB, RAM 53.6 GB free; managed heap 3.0 GB (committed 3.4 GB, fragmented 756 MB; gen0 3 MB, gen1 152 MB, gen2 1.4 GB, LOH 1.2 GB, POH 286 MB); native: texels 623 MB, native arrays 0 KB, FMOD 331 MB; other native (SimDLL, mods, drivers, code) 2.4 GB; GPU asked for 3.8 GB (texture DXT5 2.4 GB, texture RGBAFloat 515 MB, texture RGBA32 357 MB)
[engine] memory counts: collections 93/64/53, GC paused 2.1 s, allocated 10.0 GB; last GC gen2 promoted 2.9 GB; finalizers pending 228, pinned 0; fd table 512, threads 115; engine objects 1,000,230, game objects 94,227, colony loads 1; duplicants 50, other brains 599, pickupables 7,037, entombed 0, falling 4, notifications 96, report days 1,991, partitioner entries 127,802, anim updates 1,190; taken in 0.04 ms on the main thread, 0.34 ms on a worker
```

- **Context.** The cycle and game seconds (GameClock), real time since the engine started and
  since the last load, and which load of the session it is.
- **Process.** Private bytes and working set: Linux `/proc/self/status`'s VmData and VmRSS,
  Windows GetProcessMemoryInfo's PrivateUsage and WorkingSetSize. The system's commit and
  free RAM as MachineStats reads them.
- **System (Windows).** The kernel's paged and nonpaged pool (GetPerformanceInfo, ~25 µs), and
  the three other processes using the most commit, so a log shows memory that grows outside
  the game (oni-moono-crashes#21: commit climbing 5.6 GB an hour to its limit on a hybrid-GPU
  laptop, the game's own flat): `kernel pool 1.5 GB paged / 2.5 GB nonpaged; most commit
  besides ours: another program 2.5 GB, another program 2.3 GB, another program 2.0 GB (288 of
  443 processes readable, 2.18 ms)`; the walk took 1.6 to 3.7 ms (median 2.3) on a loaded
  test machine, 1 ms on a quiet one. The line's worker lists the processes (K32EnumProcesses),
  opens each with PROCESS_QUERY_LIMITED_INFORMATION and reads GetProcessMemoryInfo's
  PrivateUsage; one that refuses to open (protected, another user's) is left out. A process is
  named only when its executable's file name is on a fixed list of Windows' system and
  graphics-stack processes (`MachineStats.SystemProcesses`: dwm.exe, svchost.exe, csrss.exe,
  NVIDIA's, Intel's and AMD's driver services, ...); any other is "another program", with no
  name, path or window title, as crash zips are uploaded and their issues are public. Past 5 ms
  the walk is left (`other processes left out (their walk passed 5 ms)`). In the sandbox's
  AppContainer no other process opens, so the part is left out; the refusals are plain
  OpenProcess failures, no exception, so the block log sees nothing. Lines only: the
  OutOfMemoryException's report, which may run on the main thread, leaves it out. Linux's commit
  and limit are in the system part already; Linux and macOS have no other part.
- **Managed.** GC.GetGCMemoryInfo: heap size, committed, fragmented, each generation's size
  after the last collection (gen0-2, LOH, POH), what the last collection and the last gen2
  promoted, pinned objects and objects waiting for finalization; collections per generation,
  the total pause time and the bytes allocated since start.
- **Native.** Running totals of what the engine allocates outside the managed heap: texel
  memory (PixelMemory, which also holds the upload pool's buffers), NativeArrays the engine
  allocated and their owner has not disposed, and FMOD's allocations
  (`FMOD.Memory.GetStats`, non-blocking).
- **Other native** is private bytes less the managed heap's commit and the native parts above:
  SimDLL, mods' libraries, the drivers' CPU-side memory, the runtime and code.
- **GPU.** The device memory the OpenGL or Vulkan device asked for (VideoMemoryLedger, from
  the formats and sizes asked for), with its three largest kinds. Direct3D 11 keeps no ledger,
  so its lines have no GPU part. On a discrete GPU this memory is not in private bytes; on an
  integrated one, or Vulkan's host-visible staging, part of it is, inside "other native".
- **Counts.** Handles on Windows (GetProcessHandleCount), with the process's GDI and USER
  objects (GetGuiResources, `handles 1,555, GDI objects 31, USER objects 32`); on Linux the fd table's size
  (`/proc/self/status`'s FDSize, which grows as files open: counting the open files walks
  `/proc/self/fd` in the kernel, about 1 µs a file), named `fd table`; threads (Linux only: Windows
  counts them only in a snapshot of every process), the engine's object table and the
  GameObjects in it, and the game's lists (OniMoono.GameTweaks' MemoryCounts): live
  Duplicants, other brains (critters and robots), Components.Pickupables, entombed items,
  falling objects (GameComps.Gravities), notifications, report days, scene partitioner entries
  and the controllers KBatchedAnimUpdater updates. A count whose member this game version
  lacks is left out for the session.
- **Engine objects by type.** The counts line ends with the object table's eight largest types
  and up to three others that grew most since the last line, each with its change (`engine
  objects by type: Material 147,586 (+48,603), GameObject 140,698 (+69), ...`), so a log shows
  which kind of object piles up. The table keeps a counter per type, changed under its lock as
  an object is registered, destroyed or unloaded (one dictionary lookup each); the line's
  worker copies and sorts the counters (ObjectTable.CountsByType), it never scans the table.
- **Not counted.** SimDLL's, the drivers' and the mods' native allocations by themselves (only
  inside "other native"), the GL driver's own copies of textures, and EventSystem subscriptions
  (the game keeps no total, and counting them would walk every object).
- **Cost.** Counters only: no heap walk, no collection, no object table scan. The one
  enumeration is Windows' walk of the other processes, on the worker (above). The lines end
  with what each thread took.
  - The main thread compares a timestamp once a frame. When a line is due it reads the
    time, the object table's two counts and the game's Counts into an array (0.04 ms in a
    50-Duplicant colony on Linux).
  - A pool thread does the rest and writes both lines in one call (0.35 ms on a busy test
    machine; 0.03 ms in a test process; 1 to 4 ms with a late colony's few thousand object
    types to sort). Most of it is `/proc/self/status` and
    `/proc/meminfo`, read into one buffer and parsed as bytes.
  - Each load runs both parts once without a line, so the first line's frame compiles none
    of their methods (it took 3 ms before).
  - "Last gen2 promoted" is left out when the last collection was that gen2.
- **Out of memory.** The same two lines go before the line an OutOfMemoryException adds
  ("memory at an OutOfMemoryException: ..."), so the last sample is always there; logged off
  the main thread they leave out the game's counts.
- **Tests.** `ONI_MEMORY_LINE_EVERY=S` makes both intervals S seconds.

Stack traces follow the original release player (UnityProbe's logging scenario):

- **Messages.** A message of any type (Log, Warning, Error) is written with no stack trace, and
  its callbacks get an empty one, although `Application.GetStackTraceLogType` reports
  ScriptOnly for each type.
- **Exceptions.** An exception gets its own frames, innermost exception first, in Mono's format
  (`  at A.B (System.String s) [0x0001f] in <mvid>:0`), then the managed frames of the
  `LogException` call in Unity's (`A:B(String)`), the engine's frames left out where the
  original's are native (`Engine/LogTraces.cs`).
- **The call's frames** are the original's: Unity's logging frames (`DebugLogHandler`, the
  handler's, `Logger:LogException`), and for an exception the player caught (from Update or a
  coroutine) `Debug:CallOverridenDebugHandler` when the game replaced the handler, none with
  the default one.
- **Coroutines.** A coroutine step's exception ends at Unity's stepper
  (`UnityEngine.SetupCoroutine.InvokeMoveNext`), and a first step's has StartCoroutine's frames
  and its callers after it.
- **Callbacks** get the same frames without each UnityEngine frame called by another
  (UnityProbe's cotraces scenario).

Personal paths (`--log-paths hidden`, the default; `LogScrubber`). What goes to Player.log and
to stdout has these replaced:

- **Paths.** The profile folder by `%USERPROFILE%` (Windows, any case and slash) or `~`, the
  Documents folder outside it by `%DOCUMENTS%`, and the user name as a path segment by `<user>`.
- **SteamIDs.** Any individual account's SteamID64 standing as a whole number by `<steam id>`
  (17 digits, 76561197960265729 to 76561202255233023, so no mod or Workshop ID; a save path's
  folder, a multiplayer mod's other players).
- **The login line.** In the game's login line (`Logged into Steam with ID:…, NAME:…`, Global)
  the ID and the persona name by `<steam id>` and `<name>`. The name is replaced nowhere else,
  since it can be any word.
- **KleiAccount's lines.** The Klei user ID (`[Account] Got login for user <klei id>`) and the
  auth ticket of a failed login (`for ticket=<ticket>`).
- **The Epic copy's lines** (`[EPIC] …`, #234). The account's ID (`<epic id>`) and name (`<name>`) and
  the login code (`<token>`). Moono's lines show the same login arguments as `(hidden)` (`EpicLogin`).

The original writes them all as they are. How it works:

- **Rules.** The path rules are built at start-up from those known values (~2 ms; a Regex of
  them cost ~10 ms). The account rules hold no state, so every thread shares them, and need no
  Steamworks call (the format covers the lines before `SteamAPI.Init` and other players).
- **Cost.** A line is scanned only for the rules whose words it has: a slash and a folder's or
  the user's name, or `76561`, `Logged into ` or `[Account] `. The searches are vectorized. On
  WSL, release build: ~25 ns a line without a slash, ~55 ns one with a path that names no one,
  ~750 ns one with a save path replaced, against ~5, ~40 and ~420 ns before the account rules.
- **Callbacks.** The log callbacks (`Application.logMessageReceived*`) get the text as logged:
  mods and the game's crash reporter read it there.
- **Partial lines.** The console writer holds a partial line until its line break (or a flush,
  or other output, which writes it first, so the order stays), so a path written in pieces is
  replaced too.
- **Start.** The settings are read before the log opens, so its first lines are covered.

**Native crashes** (`src/OniMoono.NativeHost`: `crash.c` on Windows, `crash_linux.c` on Linux,
`crash_mac.c` on macOS;
`NativeCrashes.cs`). A crash in native code (the GPU driver, Klei's SimDLL, a mod's library, the
runtime) has no managed exception, so before this the log just stopped. Now Player.log ends with
what crashed, the native stack (module+offset frames, runs of managed code counted), the
runtime's own text, how the process ended and a dump beside the log. On Windows:

```
[engine] native crash: 0xC0000005 access violation (writing 0x0) in OniMoonoHost.dll+0x41FE (1.0.0.0, %USERPROFILE%\...\OniMoonoHost.dll) on thread 65064 "Test worker"
[engine] native crash stack: OniMoonoHost.dll+0x41FE, 2 frames of generated code, System.Private.CoreLib.dll+0x3C5A1B, 1 frame of generated code, coreclr.dll+0x188BE3, ..., KERNEL32.DLL+0x2DDA7, ntdll.dll+0x7EE4C
[engine] native crash: runtime: Fatal error.
[engine] native crash: runtime: 0xC0000005
[engine] native crash: runtime:    at OniMoono.TestHooks.NativeCrashTest.Fault(System.String)
[engine] native crash: the process ended with 0xC0000005 (access violation)
[engine] native crash: system commit 124.3 of 191.7 GB, kernel pool 1.5 GB paged / 2.5 GB nonpaged, 279,617 handles at the end
[engine] native crash dump: %USERPROFILE%\AppData\LocalLow\Klei\Oxygen Not Included\crash-20261105-100100.dmp (3795 KB)
```

The `system commit` line is the system's memory as the watcher saw the end
(GetPerformanceInfo, ~25 µs; when that fails, as it may at the commit limit, since it allocates,
NtQuerySystemInformation into the stack, without the handles): memory that grew outside the
game, such as a driver's commit climbing to the limit (oni-moono-crashes#21), shows there. The
watcher runs outside the sandbox, so the line is the same in it. On Linux it is
`/proc/meminfo`'s Committed_AS and CommitLimit only (`system commit 12.3 of 40.1 GB at the
end`); macOS has none.

The thread is `(main)`, or named as .NET names its threads (`"GL"`, `"Presenter"`, the game's
`"KFastWorker3"`); SimDLL's and the drivers' own threads have no name. What sees a crash, measured
with .NET 10 (`--test-native-crash`):

| Crash | In the process | The record |
|---|---|---|
| Fault in native code called from managed code (a P/Invoke: the GL driver on the main or GL thread, SimDLL) | the runtime's vectored handler leaves it; its personality routine prints `Fatal error.` and calls TerminateProcess: no unhandled-exception filter, no Windows Error Reporting | the line and stack (noted at first chance), the runtime's text with the managed stack, the exit code, a dump |
| Fault on a thread with no managed frames (a native thread: SimDLL's, a mod's library's) | our vectored handler, then the unhandled-exception filter (ours, then the runtime's; SimDLL's and other modules' set aside, below) | line, stack, exit code, dump |
| Native stack overflow on such a thread | the same | line, stack (`(x95)` for the recursion), dump |
| A fault native code catches and raises again (a C++ `throw;`, as SimDLL's around a part of its messages) | our vectored handler twice, the second time in KERNELBASE.dll's `RaiseException` with the same code and parameters | the first fault's line, stack and dump exception; the second is left out (`--test-native-crash raised-again`) |
| Heap corruption (0xC0000374) | raised to the vectored handlers just before the heap ends the process | line, stack, dump |
| `__fastfail`, a /GS check, `abort()`, an invalid parameter to the C runtime (0xC0000409) | nothing in the process; Windows Error Reporting records it (its Application Error event 1000) and calls our helper in WerFault.exe before the process ends | the line from that record (module, offset and the fast fail's code, as `0xC0000409 fast fail 5 (an invalid parameter to the C runtime) in SimDLL.dll+0x9F1CB`; its values by name on Windows 11, by position on Windows 10, whose event leaves them unnamed, #139), the exit code, a dump through the helper (`--test-native-crash fastfail-reported`, `gs`, `abort`; `fastfail` turns Windows Error Reporting off, and with it the helper: no dump) |
| `TerminateProcess` by another module, or from outside (`taskkill /F` ends a game with 1) | nothing | the exit code, `by TerminateProcess: from outside ... or from native code`; no crash window unless a hang dump came with it, as for -1 below (`--test-native-crash terminate`) |
| `ExitProcess` from native code (a C runtime's `exit()`) | our DLL's detach at the process's end (`DllMain`), which `TerminateProcess` never makes | the exit code, `ExitProcess from native code` (`--test-native-crash exit`) |
| A fault noted at first chance (a native stack overflow its thread handles), then an end with another code that no handler saw: a second fault on a thread with no stack left to run handlers on, or `TerminateProcess` (#117) | our vectored handler, for the first fault only | the first fault's line and stack as an earlier fault, with how long before the end it was; then as when nothing saw the end (Windows Error Reporting's record, if it has one; the exit code with `; no handler saw it`); no dump, as nothing asked for one before the process was gone (`--test-native-crash earlier-fault`) |
| `Environment.FailFast`; a stack overflow on a managed thread (in managed code or native code it called) | the runtime's text (`Process terminated.`, `Stack overflow.`), which it handles first | that text with the managed stack, the exit code, a dump (a stack overflow's with its exception, from our first vectored handler) |
| A file Windows' application control refuses (Smart App Control, #135): .NET's FileLoadException for a player assembly, uncaught | the runtime's text (`Unhandled exception.`) | that text, `Windows blocked NAME (...)`, the exit code; the crash window's page for a blocked file (`--test-native-crash blocked`) |
| An access violation in managed code above the first 64 KB (oni-moono-crashes#4) | our first vectored handler copies it; the runtime's turns it into an AccessViolationException, prints `Fatal error.` and ends the process | the runtime's text with the managed stack, the exit code, a dump whose exception is the fault, on its thread, with its context (`--test-native-crash managed-av`) |
| An access violation in the runtime's own code, as a background GC thread's read through a null method table (`Fatal error.` `Internal CLR error. (0x80131506)`) | our first vectored handler copies it (an access in the first 64 KB too, as the fault is in coreclr.dll); the runtime's ends the process from inside its handler | the runtime's text, the exit code, a dump whose exception is the fault, on its thread, with its context (`--test-native-crash runtime-null`, a clone of an object whose method table is null) |
| A managed null reference, caught or not; the mods' stack probes | the runtime's vectored handler handles it (ours before it returns after two compares; one in the runtime's helpers, a write barrier's, after a copy) | nothing (the managed exception is logged as before) |

**Ours stays the top-level filter.** Klei's SimDLL makes its own filter the top-level one on every
`SIM_Initialize` (each load; `crashdump.cpp` in its PDB), without chaining to the one before. For a
fault on a native thread it writes `SimDLL_CRASH_*.dmp` to the working folder, hands the game's
message handler the stack (`Sim.DLL_MessageHandler`, which opens Klei's crash screen a frame
later) and then yields on the faulting thread for good: the game ends only when the player quits
from that screen, and a fault on the main thread outside a P/Invoke would freeze it. Replacements
of SimDLL do the same (Multithreaded Simulation's Rust SimDLL, which its mod loads with
LoadLibrary from its own folder as `SimDLL_RS.sim`). So once our filter is installed, every
module's import of `SetUnhandledExceptionFilter` (kernel32's, or an `api-ms-win-core-errorhandling`
API set's) points at `keep_ours` (crash.c): the modules loaded then, and each one loaded later
(`LdrRegisterDllNotification`, whatever loads it, from any folder and with any extension). A
module's filter is recorded and never installed or called; the runtime's own calls still change
the filter ours passes on to. kernel32's export calls through its own import, so a caller that
found it with GetProcAddress is covered too; one calling KERNELBASE's export directly is not. The
crash test kinds log which modules asked (`crash filters set aside, ours first: SimDLL.dll 1`).
Linux and macOS have no such step: their SimDLL (and the Rust one) only ignores SIGPIPE
(`signal(SIGPIPE, SIG_IGN)` in a static initializer), and installs no handler for a fault.

**The one difference from the original:** a native fault after SimDLL has loaded shows no Klei
crash screen and writes no `SimDLL_CRASH_*.dmp`; the game ends with our record and dump, and shows
our crash window instead. (The original shows Klei's screen and leaves the game running behind
it until the player quits; measured with a fault on a mod's native thread during play, runq jobs
j0015058 and j0015062.) Klei's managed reports are unchanged: SimDLL's own assertions
(`KCrashReporterReportMessage`, `SIM_DebugCrash`) and the game's logged errors still open Klei's
crash screen.

NVIDIA's OpenGL driver ends a process it cannot go on with (a TDR, more GPU memory asked for than
there is, a kernel exception, a lost display driver) with `abort()`: a fast fail 7 in
`nvoglv64.dll`, which says nothing of why (#77). It writes the reason first, with its `Error
code: N`, as an `NVIDIA OpenGL Driver` event in the Application log, as it does its warnings (out
of GPU memory, residency limits overflowed), the text ending in `(pid=N ...)` (read from the
512.72 driver's code and its events on this machine). The record adds the driver's last four
events for the game's process from the last 10 minutes, oldest first, after any crash:
`native crash: NVIDIA's OpenGL driver, S s before the end: TEXT`.

The record is written by a watcher. OniMoono.exe starts a second copy of itself
(`--crash-watch`, which the stub hands to OniMoonoHost.dll like any start; with inherited
handles: no paths on its command line, so `win-run.ps1 -Match RUN_HOME` finds only the game) before the runtime, sharing a page of memory
with the game.

- **When it writes.** The watcher waits for the game to end. When it ends without the player's
  own exit (`Player.ProcessExit`, `Main`'s return and `AppDomain.ProcessExit` say so, with their
  exit code) it appends the record. It writes after the end because the log's own writer writes
  at its own offset and would write over lines added while the game runs.
- **Noting a fault.** In the game, a vectored handler added after the runtime's notes a fault
  the runtime left alone (so not one in managed code). Native code may still handle it then, so
  the note explains the end only when the game then ends with that fault's code. When it ends
  with another, the note is written as an earlier fault, before the end's own record:

  ```
  [engine] native crash: an earlier fault, 0.0 s before the end (native code may have handled it):
  [engine] native crash: 0xC00000FD stack overflow in OniMoonoHost.dll+0x7B73 (1.0.0.0, %USERPROFILE%\...\OniMoonoHost.dll) on thread 25012
  [engine] native crash stack: OniMoonoHost.dll+0x7B73, OniMoonoHost.dll+0x7B8A (x95), ...
  [engine] native crash: the process ended with 0xC0000005 (access violation); no handler saw it
  ```

  The unhandled-exception filter, set over the runtime's once it is up, notes a fault and calls
  the runtime's after.
- **Faults the runtime ends the process for.** A fault in managed code reaches no handler of
  ours after the runtime's: its vectored handler moves the thread on to throw an
  AccessViolationException (an access above the first 64 KB), which ends the process with
  `Fatal error.`, or ends it with `Stack overflow.`. By then the fault's record and context are
  only copies on the thread's stack, so the dump had no exception and a debugger opened it on
  the wrong thread (oni-moono-crashes#4). A fault in the runtime's own code, as a background GC
  thread's read through an object whose method table is null, ends the process from inside the
  runtime's handler (`Internal CLR error. (0x80131506)`), so no handler after it runs either. A second
  vectored handler, first in the list, copies an access violation above 64 KB, one in the first
  64 KB in coreclr.dll's code, or a stack overflow into the shared page (record, context,
  thread, time), and the watcher gives it to MiniDumpWriteDump as the dump's exception when the
  runtime's text follows within 10 s (5 s for a null access in coreclr.dll, whose helpers' ones
  become NullReferenceExceptions code catches), or the fault noted after the runtime's handler
  when that one is newer. A null reference in managed code (an access in the first 64 KB, which
  code may catch) and every other exception cost it two compares, a managed throw nothing (it
  never reaches the vectored handlers); a fault it keeps costs a copy of about 1.4 KB, and no
  wait. `moono crash` finds the fault of a dump without one (one written before this, or by
  another path) on the faulting thread's stack, in KiUserExceptionDispatcher's frame, and reads
  the stack from its context.
- **Dumps.** The watcher writes a dump only while the game is still there: when the game's
  handlers ask for one (a fault nothing handled, a heap failure), when Windows Error
  Reporting's helper asks (below), when the runtime's `Fatal error.` text starts, or when
  Windows calls the game's window hung (Hangs, below). A fault noted at first chance asks for
  none, as native code may handle it, and once the game has ended its memory is gone, so an
  end no handler saw has no dump.
- **Windows Error Reporting's helper** (`wer_helper.c`, `OniMoonoWer.dll` beside the player;
  #77, #137). A fast fail skips every handler of the game's, but Windows Error Reporting still
  sees it while the game exists, and calls the runtime exception helpers the process
  registered (`WerRegisterRuntimeExceptionModule`, as Chrome's Crashpad does). Ours runs in
  WerFault.exe: it reads the registration from the game's memory, copies the exception and its
  context into the shared page, sets the event the game's filter sets and waits for the
  watcher's dump (10 s at most, 60 s with `--crash-dumps full`). It never claims the crash, so
  Windows Error Reporting goes on as without it and writes its event 1000, which the record
  still reads. The dump is the usual one (same kind, name, runtime data and crash window); the
  record says `a fast fail skips every handler, so its dump came through Windows Error
  Reporting` and the dump line ends in `KB; through Windows Error Reporting)`. It adds about
  0.4 s to the end of a fast fail.
  - **What reaches it** (measured on Windows 11 26200 with a test program): fast fails 2 (/GS),
    5 (an invalid parameter, `__fastfail(5)`), 7 (`abort()` of the static C runtime,
    `__fastfail(7)`), heap corruption (0xC0000374) and an access violation nothing handled; it
    acts on fatal ones only. Nothing reaches it under `SEM_NOGPFAULTERRORBOX` (which turns off
    Windows Error Reporting for the process), or when the registry value is missing.
  - **Registration.** Windows Error Reporting loads only helpers named in its registry list. The
    game writes the value under HKCU (`Software\Microsoft\Windows\Windows Error
    Reporting\RuntimeExceptionHelperModules`: the DLL's full path, DWORD 0), which works without
    admin rights as HKLM's does (measured; Mozilla found the same, bug 1752696). Each version
    lives in a folder of its own, so at start-up the game writes the value when it is missing,
    removes values naming `OniMoonoWer.dll` in a folder that no longer has it, and touches
    nothing else in the key. Then it registers the helper with a pointer to its handles (the
    shared page, the two dump events, the watcher).
  - **Off.** `ONI_MOONO_WER_HELPER=off`, `--crash-dumps off`, no watcher, or no
    `OniMoonoWer.dll` beside the player: no helper, and a fast fail is recorded as before,
    without a dump. A failure costs only that, and the start-up line says why (`no dump for a
    fast fail (...)`).
  - **Tests.** A run with a run home of its own writes the same value (Windows Error Reporting
    reads no other), and its watcher removes it at the end when its game added it.
- **Hangs** (#136). Windows calls a window hung when its thread has not taken its messages for
  5 s. It then ghosts it as not responding, and the player's "Close the program" ends the game
  with 0xCFFFFFFF. Once a second the watcher asks Windows the same question
  (`IsHungAppWindow`, which sends the game nothing). It skips a window that is gone, hidden or
  not the game's, a game under a debugger, and the quit (the player clears the window before
  it hides it).
  - **The dump.** On the first tick that sees the window hung, about 5-6 s after the last
    message, the watcher writes one triage dump, `hang-YYYYMMDD-hhmmss.dmp`, even with
    `--crash-dumps full`, as a full one would suspend a colony for a long time. Its comment
    stream names the main thread, the frame and the breadcrumb (below). One a session: the
    game stays suspended while it is written, and on a laptop that had paged the game out (#222)
    each took 7 to 15 s, so every 5 s stall became an 18 s one and the player closed the game on
    the third. Later episodes (an episode ends after two ticks not hung) are logged with "no dump
    (one already this session)". The two newest are kept apart from the crash dumps.
  - **During a colony load** (from `SaveLoader.Load`'s start to the next frame,
    `Breadcrumbs.LoadBegin`) the dump waits while the load moves. A late-game colony's own
    deserialization kept the window from its messages for 6 s while it worked, and the dump
    paused it 1.9 s more. The game keeps a load progress count in the breadcrumbs' record,
    moved every 256 objects the serializer reads (`pump-during-loads`). The dump is written
    once nothing has moved for 15 s (that count, the main thread's callback and their count,
    its phase, the frame), or once the window has not answered for 60 s whatever moves (a load
    that loops). An uncounted step (a full collection, the sim's own load) takes seconds, far
    under 15 s. The lines say "during a colony load", and an episode that ends while the load
    moved says why it has no dump:

    ```
    [engine] hang: the window did not answer Windows for 5 s (from 02:01:28, after frame 3) during a colony load; the main thread was in SaveLoader.Start for at least 4,672 ms (save load: objects); no dump (the load went on)
    ```

    A game ended in such an episode says "no dump yet (the load was still going)". The dump's
    comment says how long the load had stood still. `--test-native-crash hang-load` checks both.
    At the load's end the log gives its longest gap without window messages (`colony load: the
    longest gap without window messages was 5017 ms (115 pumps)`).
  - **A triage dump** is what the runtime's `createdump --triage` writes: a small dump with
    dbghelp's privacy filters (`MiniDumpFilterTriage`, `MiniDumpFilterMemory`,
    `MiniDumpFilterModulePaths`, `MiniDumpWithoutOptionalData`), and the runtime's data
    access library asked for its triage set (`CLRDATA_ENUM_MEM_TRIAGE`: the threads' managed
    stacks without the heap's objects). The watcher writes it itself, with the handles and
    `coreclr.dll`'s statics as a crash dump has them: createdump.exe on Windows takes no
    process ID since .NET 10 (only the runtime starts it, for its own crash), and dbghelp asks
    only a runtime registered under `MiniDumpAuxiliaryDlls` for data, which a self-contained
    player is not. Measured on a late-game colony on Windows (`ONI_TEST_HANG_DUMP=both`
    writes the small dump beside it): 6.7 MB and a 2.1 s pause, against 6.7 MB and 1.8 s for
    the small dump; SOS reads the main thread's managed stack from both. Module paths come
    without their folders and handles without their names: the user name appeared twice in
    it (pieces of stack memory) against 296 times in the small dump.
  - **Unreadable memory.** dbghelp leaves out memory it cannot read without a word: one hang
    dump in oni-moono-crashes#2 had the threads' registers and stack ranges but no stacks. So
    the watcher reads the top of the main thread's stack itself after the write, and counts
    the reads dbghelp reports failed (`ReadMemoryFailureCallback`, the dump still written).
    The hang lines then end in "; the game's memory could not be read (the main thread's
    stack: error N), so it holds no stacks" or "; reading the game's memory failed N times
    (first 0x…), so it holds less of it". `ONI_TEST_DUMP_NO_READ` writes through a handle
    without `PROCESS_VM_READ` for `check-native-crash.sh`. Measured on Windows 11: the game
    cannot end while the watcher holds it suspended (`TerminateProcess` from inside the write
    left it running for 5 s), and a handle without `PROCESS_VM_READ` gives a 57 KB dump without
    stack ranges or thread names, unlike that one, whose cause is still open.
  - **Its pause.** The game stays suspended for the whole write. A quit to the main menu in a
    large colony paused it 18.7 s, with 115,171 failed reads (#192). So a hang dump adds the
    runtime's memory for at most 3 s from the suspend, or until 1,024 reads have failed: after
    that, the data library's reads fail, it is given no more regions, and dbghelp none either.
    The threads, their stacks and registers and the handles are dbghelp's own and stay. The
    hang lines then add "; it stopped adding the runtime's memory after 3 s or 1024 failed
    reads, to keep the pause short". The runtime's regions are also cut to committed memory
    that can be read (`VirtualQueryEx`) before they go to dbghelp, so a region the data
    library names in memory that is only reserved is no failed read. Which reads failed in
    #192 is not known: the dump does not say. A crash's dump has no limit: the game is ending anyway.
    `ONI_TEST_DUMP_ADD_MS` sets the limit for `check-native-crash.sh`.
  - **The file it is stuck on.** When the main thread is inside `NtWriteFile`, `NtReadFile`,
    `NtFlushBuffersFile` or `NtLockFile`, the hang lines name the file, before the dump's part:
    "; the main thread was stuck writing 4120 bytes to %USERPROFILE%\Documents\…" (#241, a stuck
    write whose dump had the handle and no name). The watcher reads the thread's registers and
    copies its handle, once a hang. Asking a busy handle for its name waits as long as the stuck
    call, so the file is opened again through the handle and that one is asked, on a thread
    waited for 1 s. A pipe has no name to give ("a pipe"), but the game's standard error, which the
    watcher itself reads, is told apart. x64 only.
  - **The game answers again.** The watcher may not write the log while the game runs, so it
    leaves the line in the shared page and the game logs it after its next frame (one load a
    frame):

    ```
    [engine] hang: the window did not answer Windows for 12 s (from 14:03:05, after frame 1234); a dump was written 5 s in: %USERPROFILE%\AppData\LocalLow\Klei\Oxygen Not Included\hang-20261128-140310.dmp (4870 KB; the game paused 811 ms for it)
    ```
  - **The game ends during a hang,** or up to 10 s after one: the record says so before the
    end's line, and the hang dump is the crash's dump when it has none (the record's dump line,
    the crash window and its zip):

    ```
    [engine] native crash: the window stopped answering Windows 10 s before the end (main thread 41228, after frame 300); a dump was written 5 s in (4870 KB; the game paused 811 ms for it)
    [engine] native crash: the process ended with 0xCFFFFFFF (ended by Windows as not responding (a hang))
    [engine] native crash dump: %USERPROFILE%\AppData\LocalLow\Klei\Oxygen Not Included\hang-20261128-135340.dmp (4870 KB)
    ```
  - **The session's hang dumps** go with any crash the window reports, not only one that ends
    during an episode or up to 10 s after it. So a colony that hung five times and was ended in
    a sixth, with no dump left for it (one a session), still reports the first one's. The watcher keeps the paths of the hang dumps it wrote and names the ones that are
    not the crash's dump after the end's lines, newest first:

    ```
    [engine] native crash: earlier hang dumps this session: %USERPROFILE%\AppData\LocalLow\Klei\Oxygen Not Included\hang-20261130-204025.dmp (6044 KB), %USERPROFILE%\AppData\LocalLow\Klei\Oxygen Not Included\hang-20261130-203724.dmp (2646 KB)
    ```

    The window takes them as it takes the dump (`cw_pick_hang_dumps`): newest first, at most 3,
    each while the dumps stay within 96 MB together, never one that is gone or the crash's dump
    a second time. Dumps of earlier sessions beside them are never taken: only the paths this
    watcher wrote count.
  - **Ended from outside.** An end with 0xFFFFFFFF (`Stop-Process`, `Process.Kill`) shows no
    crash window, unless a hang dump was written in that episode: then there is something to
    report. So does an end with a small code (below 0x10000) that nothing explains and that
    came without `ExitProcess`: `taskkill /F` ends a game with 1 (measured), and such ends
    were reported as "exit code 1" crashes with nothing in them (oni-moono-crashes#14).
    `EndTask(window, FALSE, TRUE)` on a hung window, the call Task Manager's End task was
    built on, ends the game with 0 (measured), an end without the player's own exit and
    without `ExitProcess`: no crash window unless its hang dump came with it. End task on a
    window that answers asks it to close instead.
  - **False positives.** Any unpumped stretch over 5 s counts: native work in game code (FMOD
    loading its banks) and long managed steps with no engine call (Window messages during long
    frames, §3). Windows offers "Close the program" for those too, and their dump shows what
    ran. During a colony load the dump waits for a stall (above).
  - **Cost.** One `IsHungAppWindow` call a second in the watcher; in the game one store and
    one load a frame, and the suspension only while it is already hung.
  - **The breadcrumbs** (`Engine/Breadcrumbs.cs`, `crash_crumbs` in crash_common.h). A hang
    dump can be cut short or missing (`--crash-dumps off`, 3 a session), so the hang line
    itself names what the main thread is in: the script callback (the type and message, from
    `ScriptInfo`'s thunks and the coroutines), the frame's phase (`PlayerLoop`: "frame:
    Update", "frame: render", "between frames"; the start-up and load steps), and the
    renderer's device thread's last operation (below). The game writes ids into the shared
    page; each name is written there once, when it is first used, with its id. The watcher
    reads the record 4 times a second; a callback whose id and entry count have not changed
    since the last read is the same call, so it says "for at least" the time since it first
    saw it:

    ```
    [engine] native crash: hang: the main thread was in OniMoono.TestHooks.HangingScript.Update for at least 4,984 ms (frame: Update)
    [engine] native crash: breadcrumbs: the device thread's last operation started: device: waiting for work (thread 62692, operation 17353)
    ```

    The recovered hang's line ends with the same breadcrumb, and every crash record (Windows, Linux, macOS) has the
    breadcrumbs line before the end's line. After a crash it names the callback without a time
    ("the main thread was in Game.LateUpdate when the game crashed (frame: LateUpdate)"): the
    time would count on while Windows Error Reporting or a crash reporter holds the process,
    seconds that read as a stall. A kill or an exit keeps the time; Linux, which has no hang
    watch, gives none. The watcher decodes the record defensively (the
    game may have written anything there): ids and offsets are bounds-checked, names pass
    through the record's printable filter. Game systems the scripts run (the sim's updaters,
    the brains) are not recorded: they run inside one callback (`Game.Update`), and naming
    each would cost a store per updater. Cost: an Enter/Leave pair is a load and three stores
    with no allocation or formatting. On a late-game colony on Windows, over the 120 frames after
    the load: 5,675 callbacks a frame at 1.3 ns a pair, about 7 µs of a 31 ms frame (0.02%).
    `--test-native-crash hang-update` logs these numbers before it spins.
  - **The device thread** (GlWorker, every renderer's: GL, Vulkan, D3D11, Metal) records the
    operation it starts: waiting for work, a batch, Metal's command buffer, render and blit
    encoders, commit, wait, next drawable, present and readback, Vulkan's queue submit and
    fence wait, D3D11's and GL's present. On a crash or hang in the driver the line names the
    last one, and its thread, which a dump's thread list matches.
  - Linux has no hung state the system acts on (a compositor's "not responding" dialog ends
    the game with SIGKILL, which the record names), so hangs are Windows' and macOS's (below).
- **Formatting.** A note copies the fault into the shared page and a thread made at start
  formats it there (the faulting thread may have no stack left; nothing allocates; a structured
  exception handler covers a broken stack).
- **Standard error** goes to the watcher through a pipe with no buffer and from there to where
  it went before, if anywhere. When the runtime's `Fatal error.` text starts, the watcher
  suspends the game, writes the minidump and lets it go on (the runtime's next write waits for
  the watcher's next read, so the game can't end first). A player started from a terminal keeps
  its console, so a P/Invoke fault there gets no runtime text and no dump.
- **Cost.** The watcher costs about 5 ms at start and 1.8 MB (7 MB working set).
  `ONI_MOONO_CRASH_WATCH=off` leaves it out.
- **Steam.** To Steam it is a child process that ends with the game. The game is still the
  process Steam started.

The dump is MiniDumpNormal with thread information, unloaded modules and indirectly referenced
memory, with the runtime's data for SOS: about 4.9 MB at the main menu, written in under a
second (811 ms with the game suspended, 655 ms without the runtime's data). Before the runtime's
data it was about 0.6 MB at start-up, 3.6-4.6 MB at the main menu and 5.7 MB in a
200-Duplicant colony.

- **What it holds.** The threads' registers and stacks, the module list with full paths and
  1 KB of memory around each value on a stack that points into memory, so the heap blocks and
  objects the threads were using are in it. For a heap corruption (0xC0000374) it also holds
  ntdll's record of the failure, which the exception points at, with 1 KB around the damaged
  block it names and the start of its heap.
- **Managed stacks.** A small dump holds the threads' stacks but not the runtime's records of
  them (its thread store, the methods' descriptions, the generated code's headers), so SOS
  reads no managed stack from it ("Failed to request ThreadStore", measured on a hang dump).
  dbghelp asks the runtime's data access library for that memory when the runtime is
  registered under `MiniDumpAuxiliaryDlls`, which an installed .NET is and a self-contained
  player is not. So the watcher asks it itself: it loads `mscordaccore.dll` from beside the
  game's `coreclr.dll`, gives it a data target over `ReadProcessMemory`, and adds the regions
  `ICLRDataEnumMemoryRegions::EnumMemoryRegions(..., CLRDATA_ENUM_MEM_MINI)` names (about
  1 MB, 150 ms at the main menu) through the dump's memory callback, with
  `MiniDumpWithoutAuxiliaryState` so dbghelp doesn't ask too. A full dump has that memory
  already. `ONI_MOONO_DUMP_DAC=off` leaves it out and `=system` leaves it to dbghelp, for
  comparing. In the versioned install the watcher is the entry point, `ROOT\OniMoono.exe`, and
  the runtime is in `ROOT\player\VERSION\`: the watcher takes the version folder whose
  `coreclr.dll` is the one mapped in the game. Before, it looked beside itself only, so every
  dump from a versioned install (the Workshop's) lacked the runtime's data and SOS read no
  managed stack from it (oni-moono-crashes#2's busy hang).
- **The runtime's statics.** A small dump also holds `coreclr.dll`'s writable sections whole
  (`.data` with its zero-filled tail, where a `.bss` would be), so a debugger with the
  runtime's symbols reads its globals: the server GC's join state (`SVR::gc_t_join`), its heap
  count data and history. #174's dump of a GC deadlock in `change_heap_count` had none of
  them. The watcher reads the sections from the image's headers in the game (left out when they
  don't add up) and adds them through the memory callback, at most 8 MB: 88 KB in three
  sections, about 10 ms more of the pause. A full dump has every module's data sections
  already.
- **The handles.** Every dump holds the game's handle table (`MiniDumpWithHandleData`): each
  handle's value, type, name, access and counts, and an event's kind and state (manual or
  auto reset, set or waiting), a mutex's owner, a thread's or process's id. So `!handle VALUE f`
  names what a waiting thread waits on. In the start-up GC-join hangs (#174,
  oni-moono-crashes#23) a server GC thread waited forever on a manual-reset event that the
  join's `restart()` had already set; the handle data shows whether that value still was an
  event, and whether it was set, or whether a stray `CloseHandle` had closed it and the value
  now named something else. About 70 bytes a handle: 24 KB at start-up (330 handles), about
  120 KB after a save has loaded (1,600). The counts include dbghelp's own copy of the handle
  (an event only the game holds shows `HandleCount 2`). Some handles have no type and access 0
  (90 at start-up, 250 after a save has loaded): dbghelp could not open them. The watcher's
  handle to the game has `PROCESS_DUP_HANDLE`, which dbghelp needs to copy each handle and ask
  it, in the sandbox too (the watcher is outside).
- **Reading it.** `dotnet-dump analyze DUMP` then `clrthreads` and `clrstack -all` on Windows
  (the data access library is Windows code). Frames in ReadyToRun code need the build's own
  DLLs (`setsymbolserver -directory FOLDER`), which give the method names and source lines.
- **Privacy.** These are small pieces of the game's memory, so the dump can hold whatever the
  game had in them: parts of file paths, names, text. The handles' names include the paths of
  the files and registry keys the game has open. A hang's triage dump leaves out the handles'
  names, the modules' folders and memory dbghelp's filters drop (above). The rest of the heap is left out. It is
  written only on a crash or a hang and never sent anywhere. It is on by default, as a player
  sends it only by attaching it to a report, and `--crash-dumps off` leaves it out.
- **Kept dumps.** The watcher keeps the two newest dumps of each kind, full ones included:
  before it writes one, it deletes all but the newest of the older `crash-*.dmp` (or
  `hang-*.dmp`) files beside the log. It never deletes the session's own hang dumps, so all 3
  of a session stay for its crash's zip.
- The watcher's lines hide personal paths as the log's own are hidden (`--log-paths`): module
  and dump paths, the runtime's text, the user name as a path segment (`crash_scrub`,
  crash_common.c, with the folders and name the player gives it).

`--crash-dumps full` (or `ONI_CRASH_DUMPS=full`, which takes the place of the option for test
runs) writes a dump with memory, for diagnosing heap corruption (issue #56):

- **What it holds.** The process's private read-write memory, which holds every heap (the
  game's, the drivers', the runtime's managed heap), with the modules' data sections (ntdll's
  heap globals and its record of the heap failure, which `!heap` needs to decode the heaps) and
  the layout of all memory (`!address`).
- **What it leaves out.** Mapped images and files (the debugger reads them from disk), which is
  what makes it smaller than a full-memory dump. Private read-only regions are left out too
  (two 24 KB heaps at start-up).
- **Reading it.** `!heap -s` then names the damaged block, the failure's type and its stack,
  and `!heap -x` the block's heap and segment (`--test-native-crash heap`: 20 MB at start-up).
- **Size and privacy.** Its size is about the game's private memory, several GB in a colony,
  and it holds everything the game had in memory (the colony, text, file paths and whatever
  else the process read). So it is for test runs and for a player who agrees to send it. The
  default stays the small dump.

**On Linux** our `OniMoono` (§2, "The Linux executable") records the same, the other way round:
it forks the game before any runtime loads and stays its parent, the watcher. Only a parent
learns how a process ended (the signal, an end by SIGKILL), and only an ancestor may read its
memory under the kernel's default ptrace rule (Yama scope 1).

```
[engine] native crash: SIGSEGV invalid memory access (address not mapped, reading 0x1) in libc.so.6+0x19BC5C (build-id 8cebda42…, /usr/lib/x86_64-linux-gnu/libc.so.6) on thread 208715 "Test worker"
[engine] native crash stack: libc.so.6+0x19BC5C, 5 frames of generated code, libcoreclr.so+0x458835, …
[engine] native crash: managed:    at OniMoono.TestHooks.NativeCrashTest.Fault(System.String)
[engine] native crash: the process ended with SIGSEGV (invalid memory access)
[engine] native crash: system commit 12.3 of 40.1 GB at the end
[engine] native crash dump: ~/.config/unity3d/Klei/Oxygen Not Included/crash-20261121-214530.dmp (10740 KB)
```

- **Seeing a fault.** The game installs our handlers for SIGSEGV, SIGBUS, SIGILL, SIGFPE and
  SIGABRT before the runtime starts. The runtime's own handlers keep them as their previous
  action and call them only for a fault they don't turn into a managed exception, so a managed
  null reference never reaches them. Ours copy the fault (signal, address, registers, the top
  64 KB of the stack) into a page shared with the watcher, wake a thread made at start that
  formats it (module and offset from `/proc/self/maps`, the module's build id, the thread's
  name), and set the signal back to its default action: the runtime then writes its dump and
  returns, and the fault, run again, ends the process with its signal.
- **The stack** comes from the runtime's crash report (createdump's `.crashreport.json`): the
  crashing thread's frames from the fault on, native ones as module+offset, runs of managed
  ones counted, and the managed methods by name (`native crash: managed:`). With no report, it
  is a scan of the copied stack for return addresses (`native crash stack (scanned):`).
- **Standard error** goes to the watcher through a pipe and on to where it went (a terminal
  keeps it). The watcher keeps the runtime's text (`Fatal error.`, `Process terminated.`,
  `Stack overflow.`) and glibc's lines before an `abort()` (`free(): double free detected in
  tcache 2`, `*** stack smashing detected ***`, assertions). A player App.Restart starts
  inherits the first game's pipe; `ONI_MOONO_STDERR` names a copy of the original standard
  error the game kept, which it takes instead.
- **How it ended.** The watcher waits for the game and appends the record when it ended without
  the player's own exit: a signal, or an exit code from native code (`_exit`). For SIGKILL the
  cgroup's `memory.events` tells the out-of-memory killer (its `oom_kill` count went up) from
  `kill -9`. SIGTERM, SIGINT, SIGHUP and SIGQUIT end it as before. Its exit status is the game's
  (128 + the signal), so a shell sees 139 or 134 as it did.
- **The watcher** is the process Steam started; the game is its child, in the same process
  group. It ignores SIGINT and SIGQUIT (a terminal's Ctrl+C reaches the game too, which handles
  it) and passes SIGTERM and SIGHUP on. Its command line reads `OniMoono --crash-watch`, so
  scripts that find the game by its run home find the game only. It costs a fork and about
  2.5 MB, nothing measurable at start. `ONI_MOONO_CRASH_WATCH=off` leaves it out.
- **The game's exec.** The forked game starts our executable again (`execv`, the same pid),
  with the shared page as a memory file whose descriptor it inherits (`ONI_MOONO_CRASH_PAGE`).
  A library preloaded into both processes then starts afresh in the game. Steam's overlay
  (`gameoverlayrenderer.so`) needs it: finding itself forked at the first frame presented, it
  tears down its input channel and makes it again on the presenting thread. Meanwhile its
  `XPending` hook on the main thread sends on that channel, and the game crashes reading
  address 0 in `gameoverlayrenderer.so`. When the exec fails, the game goes on without it.

| Crash | In the process | The record |
|---|---|---|
| Fault in native code called from managed code (libc, the GL driver, SimDLL) | the runtime calls our handler, then writes its dump | the line, the stack and managed frames, the end (139), the dump |
| Fault on a native thread | the same | the same, the thread's name when it has one |
| Native stack overflow on a thread with an alternate stack | the same | the stack with the recursion counted (`(x121)`) |
| A stack overflow on the main thread | the runtime's `Stack overflow.` or `Fatal error.` text, then `abort()` | that text, SIGABRT (134), the dump |
| `abort()`, glibc's checks (double free, stack protector), `assert` | glibc's line, then SIGABRT | the line, the reason (`runtime: free(): double free…`), 134, the dump |
| `Environment.FailFast` | `Process terminated.` and the managed stack, then SIGABRT | that text, 134, the dump |
| An access violation in managed code above the first page (`--test-native-crash managed-av`) | the runtime's `Fatal error.` with the AccessViolationException, then `abort()` on the faulting thread | that text, 134, the dump, whose crash report marks the faulting thread as the crashed one (an ELF core has no exception stream) |
| `_exit` from native code | nothing | the exit code, "without the player's own exit" |
| SIGKILL | nothing | the signal, and whether the out-of-memory killer sent it |
| A managed null reference, caught or not; an exception on a thread | the runtime handles it (the player logs it and plays on, as Mono did) | nothing |

The dump is the runtime's own (createdump), which it starts from the crashing process; the
launcher sets it up before the runtime starts, through `DOTNET_DbgEnableMiniDump`,
`DOTNET_DbgMiniDumpType`, `DOTNET_DbgMiniDumpName` and `DOTNET_EnableCrashReport`:

- **Kinds.** `--crash-dumps on` (`ONI_CRASH_DUMPS` takes its place): Mini, the threads, their
  stacks and the modules, about 10.7 MB at start-up and 67 MB in a 204-Duplicant colony, written
  in 1.5 s there. `full`: Heap, all memory but the mapped images, 98 MB at start-up. `off`: the
  crash report alone, for the stack.
- **Where.** Written as `crash-PID.dmp` in the game's folder of per-user files, then renamed by
  the watcher to `crash-YYYYMMDD-hhmmss.dmp` beside `Player.log` (moved there with `--log`),
  with its report as `crash-YYYYMMDD-hhmmss.crashreport.json`. The two newest are kept.
- **The user's own.** A `DOTNET_DbgEnableMiniDump` set by the user wins, with all its settings,
  and the log says so; the launcher marks its own (`ONI_MOONO_DUMP_ENV`), so a restarted player
  sets them again.
- **System cores.** While our dump is on, the game's soft `RLIMIT_CORE` is 0, so no core of the
  kernel's comes on top (systemd-coredump heeds it; a piped core handler may not).
- **No dump.** createdump needs ptrace on the game: with `kernel.yama.ptrace_scope` 2 or 3, or a
  sandbox that blocks ptrace, there is none, and the record says why.
- **Reading one.** `dotnet-dump analyze crash-….dmp` (`clrstack -all`, `pe`, `threads`) on
  Linux or Windows; `lldb --core crash-….dmp …/OniMoono` with SOS for mixed frames; `gdb` for
  native frames, with the libraries' build ids for debuginfod.
- **Privacy.** As on Windows: stacks and nearby memory, module paths with the home folder,
  written only on a crash and never sent.

**On macOS** our `OniMoono` (§2, "The macOS executable"; `crash_mac.c`) records the same as on
Linux. The process Steam started stays the watcher, the game's parent, but the game is the same
executable started again (`posix_spawn`), not a fork: a forked child may not use CoreFoundation
or Cocoa without an exec, and the game's window needs both. They share a page (an unlinked
file, its descriptor inherited, `ONI_MOONO_CRASH_PAGE`) and two pipes.

```
[engine] native crash: SIGSEGV invalid memory access (address not mapped, reading 0x1) in libsystem_platform.dylib+0x1234 (uuid 0A1B…, /usr/lib/system/libsystem_platform.dylib) on thread 3456789 (main)
[engine] native crash stack: libsystem_platform.dylib+0x1234, 4 frames of generated code, libcoreclr.dylib+0x…, …
[engine] native crash: managed:    at OniMoono.TestHooks.NativeCrashTest.Fault(System.String)
[engine] native crash: the process ended with SIGSEGV (invalid memory access)
[engine] native crash dump: ~/Library/Logs/Klei/Oxygen Not Included/crash-20261130-231502.dmp (… KB)
```

- **Seeing a fault.** Our handlers for SIGSEGV, SIGBUS, SIGILL, SIGFPE, SIGTRAP and SIGABRT go
  in before the runtime's, which call them for a fault not in managed code, as on Linux. They copy
  the fault into the shared page (the registers, the exception syndrome for reading, writing or
  executing, the thread's name) and a thread made at start formats it: the image and offset
  (`dladdr`), the image's `LC_UUID` (what Apple's crash reports and `dsymutil` match on), and a
  stack walked by the frame records (arm64 code keeps its frame pointers), `native crash stack
  (frame pointers):`. The crash report's stack takes its place when it reaches the fault's frame;
  its managed frames are kept either way. Thread numbers are `pthread_threadid_np`'s, as
  createdump's and lldb's.
- **The dump.** The handler asks the watcher for one through a pipe and waits (3 min at most,
  15 with `--crash-dumps full`). The watcher can run the runtime's createdump on the stopped
  game (`createdump PID --normal --crashreport --crashthread TID --signal SIG`, from beside the
  game's `libcoreclr.dylib`): a Mach-O core (`MH_CORE`) with the runtime's data for SOS, and its
  crash report, whose managed frames the record adds. createdump reads the game through
  `task_for_pid`, which macOS grants a debugger only with Developer Tools access (an admin's
  `DevToolsSecurity -enable` and the user in the `_developer` group, or a prompt): without it
  macOS asks the player for a password ("Developer Tools Access is trying to take control of
  another process"), and on a real Mac it never finished even with Developer Tools access on
  (research note §4.5). So createdump is not used unless `ONI_MOONO_CRASH_CREATEDUMP=1` asks for
  it; then the watcher first evaluates those rights (`system.privilege.taskport` and `.debug`)
  with `AuthorizationCopyRights` and no interaction allowed, which shows nothing, and runs
  createdump only when they are granted. A createdump that still has not started reading the
  game after 10 s is given up on, for the rest of the session. Otherwise, the default, the game
  writes its
  own core (`crash_core_mac.c`; a process may always read itself), on its record thread with
  the others suspended: every thread's registers (the crashed one's from the fault), each stack
  from its stack pointer up (1 MB at most), 1 KB around each register value that points into
  memory, dyld's record of the images and each image's header, and an `all image infos`
  `LC_NOTE` (each image's path, UUID and load address), the way lldb finds the binaries on disk.
  No runtime data: native frames only. About 6 MB at start-up, written in under 0.1 s. On the
  macos-latest runner those rights are granted unasked, and createdump still waits before
  reading the game until it is ended (macos-native run 46856522376), as on the rented Mac: the
  rights do not predict that createdump works, so the game's own core is the default. Named
  `crash-YYYYMMDD-hhmmss.dmp` beside `Player.log` (createdump's report beside it as
  `crash-YYYYMMDD-hhmmss.dmp.crashreport.json`); the two newest are kept. `--crash-dumps full`:
  createdump's `--withheap`, or all the game's writable memory in its own (250 MB at start-up);
  `off`: createdump's crash report alone, when it may read the game. A
  `DOTNET_DbgEnableMiniDump` set by the user leaves the dump to the runtime, as on Linux.
- **Reading one.** `lldb --core crash-….dmp` (the images load from their paths; `bt all`), with
  SOS for a createdump core (`dotnet-sos install`, then `clrstack -all`), or `dotnet-dump
  analyze` for those.
- **Standard error.** The runtime's text before an `abort()` is kept from standard error, which
  goes through the watcher as on Linux (libmalloc writes its reason to the system log instead).
- **Fast fails.** A trap instruction (`__builtin_trap`, Swift's and the system libraries'
  checks) is SIGTRAP, `trap (a fast fail)`, recorded and dumped as a fault. The runtime takes
  breakpoint exceptions through its Mach exception port (for a managed debugger) and restarts a
  native one at the same instruction, so the game spun there forever; the watcher starts the
  game with `PAL_MachExceptionMode=2`, which leaves breakpoints to the system (no managed
  debugger then; a value the user set wins).
- **Abort reasons.** For SIGABRT the record adds what the system libraries left for Apple's crash
  reports (each image's `__DATA,__crash_info`), libmalloc's over `abort()`'s own:
  `native crash: reason (libsystem_malloc.dylib): OniMoono(4119,0x…) malloc: *** error for
  object 0x…: pointer being freed was not allocated`.
- **Stack overflows.** The runtime's SIGSEGV and SIGBUS handlers (which call ours) are set to run
  on a thread's alternate stack, as ours do, so an overflow on a native thread that has one is
  recorded (`(x60)`) instead of ending with SIGILL.
- **SIGKILL** is Force Quit, `kill -9`, or the system when memory ran out (macOS tells them
  apart nowhere a parent can read): `from outside`, no crash window, unless it came during a hang
  with a dump (below).
- **Hangs**, as on Windows. macOS calls an app not responding (the spinning wait cursor, "Not
  Responding" in Force Quit) when its main thread has not taken its events for a few seconds.
  The game marks each pass of its main run loop in the shared page (a `CFRunLoopObserver` on the
  main run loop, added by `moono_crash_install`: one store a pass), and once a second the watcher
  compares that with the clock. After 5 s without a pass it writes one dump (as above: createdump's
  `--normal`, else the game's own, which pauses it about 0.1 s),
  `hang-YYYYMMDD-hhmmss.dmp`, with Windows' rules: one an episode, 3 a session, the wait during
  a colony load, an episode over
  after two ticks with passes, the game logging the line once it goes on, the record naming the
  episode when the game ends during it or up to 10 s after it, and the session's hang dumps in
  the crash zip:

  ```
  [engine] hang: the game did not take macOS's events for 12 s (from 14:03:05, after frame 1234); a dump was written 5 s in: ~/Library/Logs/Klei/Oxygen Not Included/hang-20261130-140310.dmp (… KB; the game paused … ms for it)
  [engine] native crash: the game stopped taking macOS's events 31 s before the end (main thread 3456789, after frame 300); a dump was written 5 s in (… KB; the game paused … ms for it)
  [engine] native crash: the process ended with SIGKILL (killed); Force Quit, or the system, ended it while it did not answer
  ```

  A game whose run loop never ran (headless) is never hung; nor one exiting, after a fault, or
  under a debugger (`P_TRACED`). The watcher reads the breadcrumbs 4 times a second and adds
  the hang and breadcrumbs lines as on Windows. Reading a core: `scripts/moono crash` lists its
  threads with a frame-pointer walk of each stack, named by the `all image infos` note's images
  (generated code shows as frames outside every image).
- **Standard error, the watcher, Steam.** As on Linux: standard error through the watcher,
  `ONI_MOONO_STDERR` for a restarted player, the watcher's command line `OniMoono
  --crash-watch`, SIGTERM and SIGHUP passed on, SIGINT and SIGQUIT left to the game, its exit
  status the game's. `ONI_MOONO_CRASH_WATCH=off` leaves it out.

**The crash window** (`crash_window.c`, with each platform's canvas and window:
`crash_dialog.cpp` on Windows, `crash_window_linux.c` on Linux and macOS). Once the watcher has written a
crash record it shows a window, the onimaxxing site's dialog in its light or dark palette. It
has:

- A sad Gassy Moo left of the heading: the game's `gassy_moo` kanim, `death` frame 24, as a PNG
  in the exe's resources (`crash-moo.png`, resource 105), scaled by WIC (Fant) into an 88 x 56
  DIP box (on Linux SDL's PNG loader, as for the icon, and its scaling). The heading and the
  error line wrap beside it.
- The heading "The game closed unexpectedly".
- The error line taken from the record: the fault's code, its name and module, as
  `0xC0000005 (access violation) in nvoglv64.dll`, a fast fail's module from Windows Error
  Reporting as `0xC0000409 (fast fail) in SimDLL.dll`; an unhandled managed exception's type,
  method and message; or the exit code and its name, as `0xC0000409 (fast fail)`.
- **Show details:** Moono's release, the game's build, Windows, the GPU and its driver,
  installed memory with its type and running speed on Windows (`32 GB DDR4-3600 (XMP/EXPO or
  OC)`, from the hardware facts, HardwareFacts), the session's length, the enabled mods, the files.
- A box for what the player was doing.
- A check box to include the dump and the session's hang dumps (their size together; left out
  when there are none, grayed when the dump is over 96 MB).
- **Close** and **Report on GitHub**, and under Report a smaller text button, **Send without a
  GitHub account** (shown whenever there can be an upload).

Assistive technology. Windows' controls are the system's, so screen readers read them as they
are. On Linux, where every control is drawn, `crash_a11y_linux.c` gives the parts to AT-SPI
(Orca and others) over the system's libdbus (`dlopen`), only while `org.a11y.Status` says
assistive technology is on: texts as labels (the headline a heading), the buttons and the zip as
push buttons with a `click` action, the check box, the note as an editable text, the window's
focus and their screen extents, with focus, check, text and children events. The parts come from
one description (`crash_a11y.h`) that macOS's elements share (below). Without the bus or the
library the window is as it was. The choice of this over AccessKit or ATK:
[research/crash-window-a11y.md](research/crash-window-a11y.md).

Reporting. Nothing is sent before the player picks one of the two:

- **Report on GitHub** packs and uploads the zip (1, 2) and opens the issue form (3, 4).
- **Send without a GitHub account** packs and uploads the zip the same way, then files the issue
  through onimaxxing (5), with no browser.
- One upload serves both: after either choice, the other reuses its crash ID. While one runs,
  the other is grayed.

1. It packs `Player.log` (a log over 32 MB keeps its first 4 and last 28 MB, with a line
   between), the dumps if ticked (the crash's, then the session's hang dumps, newest first) and
   the save into `OniMoono-crash-YYYYMMDD-hhmm.zip` beside the
   log (our own deflate; the save stored, as it is compressed inside). The save is the one the
   game last loaded or wrote:
   - `NativeCrashes.DescribeGame` patches `SaveLoader.Load(string)` (a prefix, so a crash while
     loading has it) and `SaveLoader.Save(string, bool, bool)` (a postfix), the two places the
     game sets `KCrashReporter.MOST_RECENT_SAVEFILE`. Each gives the file's full path to the
     watcher as `moono_crash_describe("save", path)`, kept in the shared record.
   - The window takes it only when its header reads as `SaveGame.GetHeader` reads it (the
     endpoint's check): a build of 5 to 7 digits, a header of 1 byte to 1 MiB, a compression flag
     of 0 or 1, a JSON header. Under 900 MB.
   - Its name in the zip is its own when that is the endpoint's printable ASCII (letters, digits,
     space and `._()'+,-`, ending `.sav`, no `..`), else `save.sav`.
2. It uploads the zip privately (`crash_upload.c`), in three requests to
   `https://onimaxxing.com/api/moono` (onimaxxing's `functions/api/moono/README.md`), with no
   Origin, no cookies and no redirects followed:
   - `POST crash-upload/start` with `{"size", "version", "gameBuild"}`: the release
     (`YYYY.MM.DD.NN`) and the game's build, `null` before the game has given it (a crash before
     the main menu). It answers `{"id", "putUrl", "expires"}`.
   - `PUT putUrl`, the zip streamed from its file with exactly its `Content-Length` and
     `Content-Type: application/zip` (both signed into the URL, which is used as it is: no
     escaping). The URL must be `https://`.
   - `POST crash-upload/finish` with `{"id"}`. It answers `{"id", "name", "parts"}`; the window
     takes the ID only when it is the one start gave, of the form `YYYY-MM-DD-xxxxxxxx`, and the
     name is `OniMoono-crash-<id>.zip`.

   The endpoint keeps the zip as one asset of the month's release `crashes-YYYY-MM` in the
   private `tigin-backwards/oni-moono-crashes`, or in parts (`<name>.001`, `.002`, ...) above
   95 MiB. Meanwhile Report reads "Uploading…" (for Send, the link reads "Sending…") and is
   grayed; the window stays responsive and Close works (the upload runs on a thread of its own, polled every 100 ms on Windows, at each
   pass of the event loop on Linux). The bounds, by the zip's size:
   - 10 s to connect, for each request;
   - start and crash-report: 30 s;
   - the PUT: 60 s plus 2 s per MB (a 4 Mbit/s uplink; 25 MB: 110 s, 500 MB: 17 min);
   - finish: 30 s plus 0.5 s per MB (the server copies the zip into the release).

   Past the sum the window gives up and tells the thread to stop. Transports:
   - Windows: WinHTTP from System32 (never a `winhttp.dll` beside the game), the system's proxy
     settings and TLS (1.2 or 1.3).
   - Linux: libcurl by `dlopen` (`libcurl.so.4`, else Debian's `libcurl-gnutls.so.4`), HTTPS
     only, no new dependency: without it there is no upload.
   - No upload (the zip is offered as before): for a build that is no release (`commit …`),
     with `ONI_MOONO_CRASH_UPLOAD=off`, or when the zip couldn't be written.
3. It opens the crash issue form (`.github/ISSUE_TEMPLATE/crash.yml`) in the default browser,
   `issues/new?template=crash.yml`, with its fields filled in from the link: the title
   `Crash: <error>`, `details` (the error line and the English details, shown as a code block)
   and `doing` (the note). After an upload, also `zip`: "Uploaded privately for Moono's
   maintainers (crash ID <id>)", never a URL. The link stays under 7,500 characters; a long note
   is cut with "…".
4. Uploaded: no zip is shown, and the player submits the issue. Report's upload not done (any
   status but 200 from any of the three, an answer that isn't what it should be, a network or
   TLS failure, the time bound): the manual flow, as with no upload at all (a build that is no
   release, `ONI_MOONO_CRASH_UPLOAD=off`). A line says the upload didn't work, the form's `zip`
   field is left empty (it is required, so GitHub takes no report without the zip), and the zip
   shows as a chip to drag into it (a shell data object, as Explorer drags a file; clicking it
   shows it in Explorer). Linux has no drag: see below. The zip shows only in this manual flow.
5. **Send without a GitHub account** uploads the zip when there is no upload yet (after a failed
   Report, the zip shown as it is), then posts `crash-report` with `{"id", "title", "details",
   "doing", "signature"}`, within the hour after finish. The link reads "Sending…" through
   both, then "Sent ✓", or that it didn't work: then it takes another click, which uploads
   again when the upload failed and else sends the report alone (a 503 frees the ID). The
   fields, cut to the endpoint's caps (counted in UTF-16 units as it counts them; CR dropped):
   - `title` (200): the form's title, `Crash: <error>`.
   - `details` (8,000): the error line, the English details, then the crash record's lines from
     the log's last 256 KB (`[engine] native crash…`, without `[engine] `: the fault, the native
     stack, the runtime's text with a managed exception's stack), the last of them that fit.
   - `doing` (4,000): the note.
   - `signature` (300): the fault's code and `module+offset` from the record's first line
     (`0xC0000005 nvoglv64.dll+0x1a2b3c`, Linux's `SIGSEGV libX.so+0x…`); else an unhandled
     managed exception's type and top frame (`System.NullReferenceException at
     Type.Method(args)`); else the error line. The endpoint opens an issue per signature and
     counts repeats on it.

Before a click nothing is sent. The zip goes to onimaxxing.com, which keeps it where only
Moono's maintainers can open it; the window shows no line about it. The player submits the
issue, sends it without an account, or neither.

The uploaded zip always holds the save, up to the endpoint's 1 GiB. The zip for GitHub (no
upload, or a failed one) stays under 24 MB, as GitHub takes files up to 25 MB: each dump only
if it fits beside what is in already (the crash's, then the hang dumps newest first), then the
save only if it fits too. The uploaded zip holds every dump: hang dumps are small (2-6 MB each
in a colony), and the endpoint splits a large zip into parts. After a failed upload of a larger zip
the window writes it again that way (`cw_upload_done`).

Maintainers fetch a zip by its ID with `scripts/crash-zip ID [DIR]`: `gh release download
crashes-YYYY-MM -R tigin-backwards/oni-moono-crashes` of `OniMoono-crash-ID.zip` into DIR
(default `out/crash-zips/ID`), or of its parts `OniMoono-crash-ID.zip.001`, `.002`, ..., joined
in order into the zip and then deleted. It checks the ID's form first and never extracts the
zip.

**A file Windows blocked** (#135). An error line that holds HRESULT 0x800711C7
(ERROR_SYSTEM_INTEGRITY_POLICY_VIOLATION, 4551) means Windows' application control refused one of
Moono's unsigned files: Smart App Control on a consumer machine, or another app control policy.
That isn't a bug, so the window shows a different page in place of the report:

- The Gassy Moo, as in the crash window.
- The heading "Windows blocked one of Moono's files" and the file's name: the last `.dll` or
  `.exe` the error names before the code.
- What happened and what to do: "Smart App Control or another app control policy has blocked
  one of Moono's files. You can turn Smart App Control off in Windows Security > App & browser
  control > Smart App Control."
- **Show details**, with the error line first.
- **Close** and **Read more on GitHub**, which opens the README's "Unsigned releases" section. No
  note, dump, zip or issue.

`cw_blocked_file` tells it apart from the error line alone, once the game has crashed: nothing is
checked on a normal start. The code reaches it three ways:

- .NET's FileLoadException, BadImageFormatException or DllNotFoundException for a player
  assembly or native library, uncaught (the runtime's `Unhandled exception.` line, as any
  managed error line). The record then adds `[engine] native crash: Windows blocked NAME (...)`.
- hostfxr's reasons, when the runtime's files are refused.
- The host's LoadLibrary or CreateProcess failing with 4551. The host then shows this page in
  place of its message box.

Linux lays the page out the same way.

Where the details come from: the game gives the watcher what only it knows through
`moono_crash_describe` (`NativeCrashes.Describe`): its release, its window (the crash window opens
centered on that monitor), the GPU's renderer string, and from the main menu the game's build, its
language (English, or Simplified Chinese, Korean, Russian, German, Brazilian Portuguese, Japanese,
French or Spanish for a code starting `zh`, `ko`, `ru`, `de`, `pt`, `ja`, `fr` or `es`; before the
main menu, Windows' display language or the Linux locale) and the mods' count. The watcher adds Windows'
version, the driver version (DXGI) and the memory itself; on Linux the distribution (the host's
`os-release`, inside Steam's container too) and the kernel, NVIDIA's driver version from its
kernel module, and the memory.

How it is drawn on Windows (Linux: "The Linux crash window", below):

- **Without the GPU,** as the driver may be what crashed: Direct2D into a WIC bitmap through a
  software render target, with DirectWrite text in Gabarito and Red Hat Mono (the site's fonts,
  SIL OFL 1.1, embedded and loaded from memory; CJK and other missing characters fall back to
  the system's fonts).
- **Controls** are standard ones (buttons, a check box, an edit box, through comctl32 v6 in an
  activation context of its own, so the process's manifest is unchanged), each painting its
  part of the drawing. So Tab, Enter (Report on GitHub), Esc and screen readers work as in any
  dialog. Tab goes Close, Report, then the Send link; a button grayed while a choice runs
  passes the focus to Close.
- **Selectable text.** The error line and the details are read-only rich edit controls over
  their drawn text, in the same fonts, colors and line spacing, so they can be selected and
  copied with the mouse or the keyboard and read by screen readers (rich edit also picks a font
  for characters ours lack). Where rich edit wraps a line more than DirectWrite, the box grows.
- **Accessibility.** Each control's MSAA role and state come from a Dynamic Annotation server
  that reads them when asked (button, check box and whether it is checked, focus, enabled, the
  default button, and for "Show details" expanded or collapsed, whose name is "Hide details"
  when open).
- **Theme.** It follows Windows' app mode (high contrast: the system's colors), with a dark or
  light title bar colored as the palette's on Windows 11.
- **Scaling.** Every size is in DIPs times the monitor's scale, the watcher's thread
  per-monitor DPI aware (v2), relaid out on `WM_DPICHANGED`; lines are whole pixels. Text and
  what holds it (lines, buttons, the check box, the icons) also scale by Windows' text size
  (Accessibility > Text size, `TextScaleFactor`, 100 to 225%), re-read on `WM_SETTINGCHANGE`;
  the window widens by half as much and grows as the text wraps. The executable's manifest
  still declares no DPI awareness, so the game's process is as before (GLFW sets its own).

When it shows:

- `--crash-dialog off` or `ONI_MOONO_CRASH_DIALOG=off` leaves the window out (the record and
  the dump stay), and so does `ONI_MOONO_CRASH_WATCH=off`, which leaves out the watcher.
- A run with `--run-home` (every test run) shows none unless `--crash-dialog on`, so a crash in
  a test never leaves a window waiting.
- `ONI_HOST_NO_DIALOG=1` (test runs: runq's jobs, e2e) shows none either, on every platform: the
  watcher records the crash and ends with the game's code. `ONI_MOONO_CRASH_DIALOG` wins over it.
- On Linux the window gives up at once when neither `DISPLAY` nor `WAYLAND_DISPLAY` is set
  (SDL would otherwise reach WSLg's `wayland-0`, where it never shows), and in the test slice
  (`ONI_CONTAINED`) it closes itself after 2 minutes (`ONI_MOONO_CRASH_WINDOW_SECONDS` sets
  the time, on macOS too).
- `ONI_MOONO_CRASH_DIALOG=inactive` shows it without taking the focus (to look at it in a test
  run).
- An end by Ctrl+C, by Windows shutting down or from outside with exit code -1 shows none.
- Three failures Moono sees itself open the window too, with no crash (`NativeCrashes.Failure`,
  the native `moono_crash_failure`, `cw_report.failure`): the sandbox could not start for a
  reason Moono doesn't know (the launcher starts its records then, `SandboxFailure`), no renderer
  could start, and, on Linux and macOS, a refused write in the game's settings folder. Each has a
  headline of its own and what to do under the error; the report is a crash's, without a dump. The
  record holds the failure's number, not its headline, so a sandboxed game can't choose the
  words. The first two end the process with its own exit code and the watcher then shows the
  window; the write leaves the game running, so its window opens at once, a process of its own.
  Where no window can show, the message dialog does instead. Causes with a known fix (a folder's
  permissions, a drive without them, a link, a kernel without Landlock, ransomware protection)
  keep their messages.
- While it is open the watcher is still running, so Steam counts the game as running until it
  closes.
- On Linux the same rules apply (an end by SIGTERM, SIGINT, SIGHUP, SIGQUIT or a SIGKILL that
  was not the out-of-memory killer's shows none; for that one the error line says the system
  ran out of memory). Test players (`run.sh`, e2e) set `ONI_MOONO_CRASH_DIALOG=off`.

`OniMoono.exe --crash-dialog-render OUT.png [--theme light|dark] [--scale S] [--text-size T]
[--sample gpu|managed|fastfail|blocked|sandbox|graphics|write] [--language zh] [--details-open] [--reported]
[--upload-state uploading|uploaded|failed] [--send-state sending|sent|failed]` draws it to a PNG from sample
facts, with a drawn title bar, showing nothing (on Linux `OniMoono --crash-dialog-render`, the
same, its samples' errors and paths Linux's; its title bar in Gabarito, as Segoe UI is Windows'). `check-native-crash.sh` checks such renders (on Windows the blocked file's page too, with its
README link), the zip (with Python's `zipfile`) and the issue link, and that no
crash case leaves a watcher running.

The upload's tests never reach onimaxxing:

- `ONI_MOONO_CRASH_UPLOAD_URL=URL` stands in for the API's root (`.../api/moono`), taken only
  as `http://127.0.0.1[:PORT]/...` or `http://localhost[:PORT]/...` (any other value turns the
  upload off); start's PUT URL must then be such a local one too.
  With it only, `ONI_MOONO_CRASH_UPLOAD_TIMEOUT=SECONDS` (1 to 60) bounds each request and
  `ONI_MOONO_CRASH_UPLOAD_VERSION` stands in for the release (the live Linux test's commit
  build).
  `ONI_MOONO_CRASH_UPLOAD=off` turns the upload off for players and tests alike, and
  `check-native-crash.sh` sets it for everything it runs.
- `--crash-dialog-render ... --zip OUT.zip --log FILE [--save FILE] [--game-build none]
  [--upload|--send]... --url OUT.txt` clicks the two choices in the order given, each waited
  for: `--upload` as Report (its upload, or the crash ID of the one before), `--send` as the
  link (the upload when there is none yet, then crash-report). It writes the link Report
  would open, and refuses (exit 2) unless the URL is such a local one. Without a click, `--zip`
  writes the zip for GitHub.
- `ONI_MOONO_TEST_SAVE=FILE` gives a `--test-native-crash` run that save, as SaveLoader would.
- `check-native-crash.sh` runs a stub of the endpoints on 127.0.0.1 (Windows reaches it through
  WSL's localhost forwarding). The test URL's path picks its answers: all 200; start 413, 503,
  HTML or silence; a PUT URL off this machine; the PUT 403; finish 400 or a name not the ID's;
  crash-report 503; the PUT or crash-report failing once, then not. For each, on both platforms:
  - start's JSON (the size, the release, the build or `null`);
  - the PUT to the URL start gave, as it is, with the zip's exact bytes, Content-Type and
    Content-Length; finish with the ID; nothing after a failed step;
  - no Origin, Cookie, Referer, Expect or chunked encoding;
  - the crash ID in the issue's `zip` field and no URL after the 200s, the link without it after
    the others, the silent one given up on within the shortened bound.

  The saves: a small one in the uploaded zip by its own name; a 26 MB one whose name isn't ASCII
  as `save.sav` (stored), and after a failed upload the zip for GitHub without it; a file that is
  no save left out; without an upload the small one in the zip and the large one not.
  crash-report's fields after an upload (the signature from the log's record) and its 503.
  Send on its own (the upload, then the report), Report after it (no second upload), a failed
  upload (no report), the retries (the upload again, or the report alone) and Report after a
  failed send. Live on Linux, a second crash as a release sends through the link, then reports
  with the same crash ID. Then
  that a render without the local URL, with one off this machine, or with the upload off sends
  nothing, and the states drawn.

**The Linux crash window.** The watcher starts itself again in place as
`OniMoono --crash-window FD` with the report in a memfd: a fresh image, no game libraries,
Steam's overlay dropped from `LD_PRELOAD`. It looks as Windows' does (the same layout, palette,
fonts, strings and measures):

- **Drawing.** Into memory, with no GPU: a small coverage-accumulating rasterizer of ours for
  the shapes (antialiased as Direct2D's are) and SDL3_ttf's text (FreeType and HarfBuzz,
  unhinted as DirectWrite's natural rendering is) in the embedded Gabarito and Red Hat Mono, with
  fontconfig's fonts for what they lack after them: CJK (looked up for the window's language,
`lang=zh-cn`, `lang=ko` or `lang=ja`, for its glyph forms), Cyrillic (`lang=ru`; Gabarito has Latin only) and
symbols. Without a font for the language's text, the English strings. On Windows DirectWrite's
fallback finds them by the text's locale. The
  image is copied to an SDL 3 window surface (`SDL_FRAMEBUFFER_ACCELERATION=0`: X11's XShm; on
  Wayland through XWayland, else Mesa's software OpenGL). SDL 3 and SDL3_ttf load from beside the
  player only here; `sdl_min.h` declares what of them it uses.
- **Controls** are drawn and handled by the window: the focus ring (after a key press, not a
  click), hover and press, the check box, Tab order, Enter (Report on GitHub), Esc (Close);
  selection in the error line and the details (drag, double and triple click, Shift+arrows,
  Ctrl+A, Ctrl+C); the note's own editing (caret, selection, Ctrl+X, Ctrl+V, Ctrl+Enter for a
  new line, input methods through SDL's text input).
- **The zip.** Uploaded as on Windows when the system has libcurl. When Report's upload isn't
  done, no drag and drop: after reporting, **Show in folder** (the file manager's
  `FileManager1.ShowItems`, else the folder through `xdg-open`) and **Copy path**, and a copy of
  the zip in Downloads (`xdg-user-dirs`), where a browser's file picker looks first. The issue
  opens through `steam-runtime-urlopen` inside Steam's container, else `xdg-open`, with the
  user's library path and preloads (Steam keeps them as `SYSTEM_LD_*`).
- **Desktop.** The theme from SDL (the desktop portal's color scheme); high contrast from
  GNOME's setting or a high-contrast GTK theme; the scale from the display (`Xft.dpi`, the
  compositor's), the text size from GNOME's text-scaling-factor (100 to 225%).
- **Steam Deck, Gaming Mode** (gamescope: `XDG_CURRENT_DESKTOP=gamescope` or
  `GAMESCOPE_WAYLAND_DISPLAY`): the window names a Steam game (`STEAM_GAME`), as gamescope shows
  no other; the issue opens in Steam's browser (`steam://openurl/`); the zip's line says to
  attach it from Desktop Mode or another device; the gamepad moves the focus (A presses, B
  closes). Gamescope stretches the window to fill the screen, so it is drawn at the largest
  quarter-step scale at which its tallest state still fits (1.5 on a Deck's 1280×800), not
  blurred up from scale 1. Tried with gamescope's environment under Xvfb, not on a Deck.
- **Tests.** `ONI_MOONO_CRASH_OPEN=FILE` records what would be opened instead of opening it,
  `ONI_MOONO_CRASH_WINDOW_AT=X,Y` places the window, `ONI_MOONO_CRASH_THEME`,
  `ONI_MOONO_CRASH_WINDOW_SCALE` and `ONI_MOONO_CRASH_TEXT_SIZE` set what the desktop would;
  `ONI_MOONO_CRASH_DECK=1` makes `--crash-dialog-render` draw Gaming Mode's variant.
- **Not yet:** screen readers (AT-SPI), and placing the window on the game's monitor (it opens
  centered on the primary display).

**The macOS crash window** is the Linux one through SDL's Cocoa backend (`crash_window_linux.c`
with `#ifdef __APPLE__` for what differs): the watcher starts itself again in place with the
report in an unlinked file, Steam's `DYLD_INSERT_LIBRARIES` dropped. The same drawing, copied to
the window through SDL's renderer (Cocoa has no window surface of its own). The fonts for what
Gabarito lacks come from the system's files (Hiragino Sans GB, Apple SD Gothic Neo, Hiragino Sans,
Arial, Apple Symbols), each taken only when it has the language's glyphs. The issue and Show in
folder go through `open` (`open -R`: the zip selected in Finder); the copy for the browser goes
to `~/Downloads`; Command works as Control does on Linux (A, C, X, V); high contrast is
Accessibility's Increase contrast. VoiceOver and other Accessibility clients get the parts as
AppKit accessibility elements (`crash_a11y_mac.c`): static texts, buttons, the check box and the
note's text area, with their frames, values, enabled state and focus, and AXPress, AXFocused and
the note's value going to the window's own handling (research/macos-metal.md §26). Not yet: the
game's monitor.

`scripts/check-native-crash.sh` (in `check.sh`) runs every case above on Windows, as Steam
starts the player and with standard error redirected, and every Linux case headless in its own
run home (with the SDK's apphost, only the runtime's own dump recipe:
`DOTNET_DbgEnableMiniDump=1 DOTNET_DbgMiniDumpType=1 DOTNET_EnableCrashReport=1`). On both it
checks the window's renders, zip and link offscreen; on Linux also live under Xvfb, driven by
key presses (XTest): the window shows, a note, Enter writes the zip and its Downloads copy and
opens the issue, Esc ends the watcher with the game's status. The debug player is a commit
build, so with the upload pointed at the stub nothing is sent and the zip is offered as before,
with the save `ONI_MOONO_TEST_SAVE` gave. Then on an accessibility bus of its own (a session bus,
at-spi2-core's launcher and registry, settings in memory; skipped without at-spi2-core): the
window stays off the bus while assistive technology is off and joins it once a screen reader is
on; through libatspi it reads the tree, presses Show details, the check box and Close, sets and
reads the note, and sees the focus, check and text events.
On macOS (`.github/workflows/macos-native.yml`, on every push to master) it runs the Mac cases
(`scripts/check-native-crash-mac.sh`): the debug player with our executable over its apphost on
the stripped Mac bundle, each crash, fast fail, abort and hang above with its record and
createdump's core, then the window's renders, zip, link and upload offscreen and the window live
(shown, drawn in its palette when the runner lets `screencapture` read the screen, closed by
SIGTERM with the game's status).

**The sim data check** (`src/OniMoono.GameTweaks/SimDataCheck.cs`, always on, #91). The game
reads element and building temperatures through `Game.simData`, five pointers into the sim's
game data that only `Game.StepTheSim` assigns, and #91 crashed reading a stale one. The check
records what each step got from the sim, and compares `simData` with it before `Game.Update`
and before `Infrared.Update` (the temperature overlay), about 0.6 µs a check with nothing
allocated. It changes nothing the game reads. Its first mismatch writes one
`[Moono] sim-data-check: MISMATCH (#91)` line with the frame, the game time, the last step (and
any exception from one), the save and Timelapser state, the sim's last cell message and the
pointers; later ones are only counted (every 10 minutes, at the next colony and at the quit).
It stands down for the session, with a line, when another Harmony owner patches `StepTheSim`
with anything but a postfix. With `ONI_TWEAK_VERIFY=1`, `ONI_TEST_SIMDATA_SKIP=N` puts the
previous step's pointers back after the Nth step, to see the line.

**The sim after a failed load** (`src/OniMoono.GameTweaks/FailedLoadShutdown.cs`, always on,
#150). A save that fails after the sim started (`SaveLoader.mustRestartOnFail`) shuts the sim
down in `SaveLoader.Load` and `SaveLoader.OnSpawn`, and the rest of that frame (the loaded
objects' spawns, `Game.StopBE`'s third shutdown, World's ground drawing through
`BackwallManager`) reads Grid's and BackwallManager's pointers into the freed sim memory. On
Windows the original's heap kept the freed pages committed and ours decommitted them (an access
violation ended the process). From that first shutdown on, `Sim.Shutdown` is skipped, and the
sim's memory is freed once at `SceneManager.sceneUnloaded` (or the quit). `Grid.mass` stays on
the live array until then (#211): the game's null one made a dig errand's spawn
(`Diggable.OnSpawn` through `Grid.Mass`) read far past the first page, which ends the original
with a segmentation fault and ours with an AccessViolationException. Until then `SimMessages.NewGameFrame` keeps only its
assert and `Sim.HandleMessage` returns null, as from a shut-down sim. Leaving a colony
(`LoadScreen.ForceStopGame`) waits the same way: the colony-lost screen's quit calls it from
`EventSystem.Update`, and the critters' `CreatureSimTemperatureTransfer.Update` after it read
`Game.simData.elementChunks` in the freed memory (crash report #19). At a quit the memory is
freed at once, so the path probe thread is stopped first (`AsyncPathProber`'s own `Shutdown`): a
mod's path abilities read `Grid.mass` on it (crash report #64)
([design note](tweaks/defer-failed-load-shutdown.md)).

**The main menu after a failed load** (`src/OniMoono.GameTweaks/FailedLoadDialog.cs`, always on,
#150). In the original, that failure's first error opens `KCrashReporter`'s error screen in the
game scene, the scene change destroys it, and its `OnDestroy` quits the game
(`terminateOnError`). A prefix on `KCrashReporter.HandleLog` holds back the Error and Exception
logs while `SaveLoader.OnSpawn` runs: they go through `HandleLog` when the load succeeds (or
falls back to the world-gen file), and are dropped when it fails with the main menu to follow,
with every Error and Exception after them until the next scene has loaded. `MainMenu.OnSpawn`
then shows the game's confirm dialog with the prefab IDs `SaveManager.Load` could not find.
Once that scene has loaded, `StateMachine.Instance.error`, `JobManager.errorOccured` and
`RestartWarning.ShouldWarn` go back to their values before the load: the broken colony's state
machine exceptions would otherwise stop every state machine of the next colony
([design note](tweaks/failed-load-dialog.md)).

Development diagnostics (host options, never needed by players):

- `--trace-exceptions` logs every first-chance exception with per-frame IL offsets (the game
  ships without symbols; the offset and `ilspycmd -il` locate the throwing instruction).
- `--capture FRAME:PATH[:SCALE]` writes a screenshot through `ScreenCapture.CaptureScreenshot`.
- `--input FRAME:ACTION[:ARGS]` feeds scripted mouse/keyboard/wheel/text input through the
  window's input path (held keys for chords such as Ctrl+F4); `--input-file PATH` reads the
  steps from a file. A pointer position is a pixel (`X,Y`, top left origin, as in captures) or a
  UI element, `@PATH[:ANCHOR][+DX,DY]` (`move`, `click`, `press`, `release`, `burst`):
  - PATH is a pattern over `--dump-ui` keys (`DetailsScreen#0/TitleBar#1/**/RenameButton#2`).
    A segment is a name with `*` and `?` wildcards, then `#N` (the sibling index), `#*` or
    nothing (any index), and optionally `[text=VALUE]`: the element's own TextMeshPro or uGUI
    text, exact, or a case-insensitive substring with `[text=~VALUE]`; `[contains=VALUE]` takes
    that text on the element or any active element under it (a settings row by its label:
    `Prefab_Checkbox[contains=Sandbox Mode]/Checkbox`). `**` stands for any
    number of levels. A path that starts with `/` starts at the scene root; any other may start
    at any level. Sibling indices move as screens open and close (the options screen is
    `OptionsMenu#5` or `#4`), so names and texts hold better than indices.
  - It is resolved at its frame to the center of the element's screen rectangle, or to ANCHOR
    (`top`, `bottom`, `left`, `right`, `topleft`, `topright`, `bottomleft`, `bottomright`: two
    pixels inside that edge or corner), moved by DX, DY pixels (y down; `+-4,2` for a negative
    DX). A click's release goes to the point of its press.
  - Only active elements under an enabled canvas, with a rectangle on screen, count. Exactly one
    must match, and EventSystem's raycast at its point must hit it or an element inside it.
    Otherwise the log gets a `ScriptedInputError` line naming the candidates (or the elements of
    that name, or the hits on top) and the action is dropped: no move, press or release, so a
    test fails instead of clicking the world. A resolved action logs `input fN ACTION @PATH: KEY
    at X,Y`.
  - Only our player runs `--input`. The original is driven by E2eDriver (tools/E2eDriver), whose
    `ui.find` queries (its own path syntax, `[n]` ordinals) and `click_element` in
    `scripts/e2e.py` already click elements by path with the same raycast check; an `--input`
    script for it would need such a driver mod.
- `--dump-render-textures FRAME:DIR` writes the screen and every live render texture as PNG at
  the end of a frame.
- `--dump-shader NAME:DIR` writes a shader's GLCore variants and pass state.
- `--frame-stats` logs per-phase frame times and the GPU time per frame (timer queries), any
  frame over 250 ms with its own breakdown, and every 600 frames the process memory and the
  managed heap, the game's speed, sim step and update parts (patches of the game's methods made
  only with frame stats on), the main thread's waits, the runtime's counts and the machine's
  state (PERFORMANCE.md, "Frame stats in a player's log").
- `--max-frame-rate N[:FRAMES]` bounds the frame rate (for the first FRAMES frames) so scripted
  schedules that count frames hold on unpaced displays. Without FRAMES it is the FPS limit setting
  (TWEAKS.md, "FPS limit") for one start; `--background-max-frame-rate N` is the lower one while
  another window has the focus. The frames it holds under vsync are timed in whole periods
  of the limit rather than whole refreshes (`FramePacing.Limited`).
- `--probe-ui FRAME:X,Y` logs the canvas elements drawn at a window point with their hierarchy
  path, material, texture, color and group alpha.
- `--dump-hierarchy FRAME:PATH` logs a subtree's active flags, rects and components.
- `--dump-component FRAME:PATH|TYPE` logs a component's serialized fields.
- `--report-builtin-assets FILE` writes the objects a run loaded from Unity's built-in resource
  files (docs/LICENSING.md).
- `--check-*` run the corpus gates.
- `ONI_OBJECT_CENSUS=N[:MARK]` logs every N frames the live render textures (how many, how many
  allocated on the device, their estimated bytes), textures, meshes, materials and sprites,
  each against the census at frame MARK. With `ONI_OBJECT_SITES=1` it also lists the creation
  sites (the game or mod methods) holding most of the objects made since then: what piles up
  until Resources.UnloadUnusedAssets (ObjectCensus). Each census also logs the types that grew most since MARK,
  every object type counted (components split into orphaned, prefab and inactive ones), and
  with `ONI_OBJECT_PATHS=1` the paths of the inactive canvas renderers.
- `ONI_OBJECT_DESTROYED=1` keeps a weak reference to each destroyed object, so that
  ObjectCensus.Probe counts by type the destroyed objects something still references. The leak
  windows' probe (tools/LeakProbeTestMod, scripts/leak-report.py) reads it beside its census.

CPU profiles:

- **perf:** `perf record -e cpu-clock:u -g` (user-mode sampling needs no privileges at the
  default `perf_event_paranoid` 2) with `DOTNET_PerfMapEnabled=1`. The runtime maps JIT code
  twice (W^X), so samples fall in a `memfd:doublemapper` mapping and are resolved against
  `/tmp/perf-PID.map` by address.
- **dotnet-trace** is not used for self time. Its thread-time sampling stops threads at GC safe
  points and charges the time before a safe point to the method that reaches it (it showed lock
  and GC-poll time that perf does not). Locks show worst: while
a suspension is pending, CoreCLR's Monitor.Enter fast path declines (CatchAtSafePoint) and the
thread stops in Monitor.Enter_Slowpath, so a frequently taken uncontended lock looks like
spinning (U57 on U60, Windows: 4.5 s in 30 s under the game's Singleton.Instance, which perf puts at 0.1 ms
a frame and the runtime's contention events at none). Real contention is in the
ContentionStart/Stop events (`Microsoft-Windows-DotNETRuntime:0x4000:5`), with the owner's
thread.

## 8. Repository layout

```
docs/                     PLAN.md, ARCHITECTURE.md, research/, decisions are recorded inline
src/OniMoono.Assets/     file formats and readers
src/OniMoono.Graphics/   GL device and Unity shader runtime
src/OniMoono.Desktop/    window, input, GL device and presenters
src/OniMoono.UnityEngine/ engine API implementation (namespaces mirror Unity's)
src/OniMoono.Host/       executable
src/Facades/              generated UnityEngine.*Module facade projects (do not edit)
src/Unity.InternalAPIEngineBridge.004/  engine-side bridge that the shipped TMP calls into
src/ThirdParty/Steamworks.NET/          upstream 20.1.0 source port (see §2.1)
tests/                    xunit: OniMoono.Assets.Tests, OniMoono.UnityEngine.Tests, …
tools/Inventory, tools/ApiCheck, tools/FacadeGen
cache/ (ignored)          decompiled code, inventories, type trees
```

Build settings in `Directory.Build.props`: `net10.0`, nullable, `AllowUnsafeBlocks`,
`TreatWarningsAsErrors` for our projects, central package versions in `Directory.Packages.props`.

## 9. Verification

The switches and probes only tests use (`--test-native-crash`, `--dxgi-fault`, `--audio-wav`,
the `ONI_TEST_*`, `ONI_TWEAK_TEST_*` and `ONI_*_FAIL` variables, the sandbox probes) are the
test hooks' ([DEVELOPMENT.md](DEVELOPMENT.md), "Test hooks"): a test build's
`OniMoono.TestHooks.dll`, which release packages never hold. Where this document names one, it is
there only in test builds.

1. **Conformance:** `tools/ApiCheck` over the consumer set; the count of missing members only
   goes down. Each milestone states which areas must reach zero.
2. **Asset corpus test:** every object in every data file (and in bundles) deserializes to
   exactly its byte size, natives and MonoBehaviours alike.
3. **Unit tests** for math, serialization rules, cloning, lifecycle ordering, coroutine
   semantics, layout of uGUI (via the shipped DLL), shader variant selection.
4. **Headless boot runs** asserting the scene/bootstrap sequence reaches defined checkpoints
   with zero logged exceptions. On macOS (no e2e harness there) `scripts/headless-smoke.py`
   does it in the macOS workflow: the menus to a new colony through worldgen (E2eDriver's
   synthetic input), then a fixture's load (the game's `devQuitAfterLoadingSave`).
5. **Visual checks:** `--capture` screenshots at checkpoints, reviewed against reference
   screenshots of the real game.
6. **Gameplay soak:** new colony → N cycles → save → reload → continue, no exceptions.
7. **Offline Steam test double** (`tools/SteamStub`, `scripts/run-offline.sh`). The game
   requires a logged-in Steam client (`SteamAPI_Init`). On machines without one, test runs
   load a generated stand-in for `libsteam_api.so` (`libsteam_api.dylib` on macOS) through the host's dev-only
   `--native-override steam_api=PATH`. Every entry point Steamworks.NET binds exists and
   returns zero, except a small table describing a logged-in owner of the base game (no DLC,
   no Workshop items, English). No callback is ever delivered. It is test infrastructure,
   not part of the product. It lets M4–M6 engine behavior be exercised. Steam-specific game
   behavior (DLC ownership, Workshop mods, achievements, cloud) is verified only with the
   real client.
8. **Original-player comparisons on Windows** (`scripts/original-windows.sh`). The original runs
   from a renamed copy of the install where Unity Doorstop starts `tools/OriginalIsolation`
   before the game's assemblies load.
   - It patches with the game's own 0Harmony (BepInEx's HarmonyX, used before, replaced it and
     broke mods built against the game's Harmony).
   - It redirects the known folders our host's `--run-home` does, and sends FMOD's output to a
     WAV file.
   - The launcher ends the player when the isolation does not confirm itself 3 s after Unity's
     log appears.
   - Each run sets the copy's product name (PlayerSettings) to its own of the same length. So
     Unity's registry key and LocalLow folder are the run's, moved into the run home afterwards.
   - The Steam double stands in for Steam.
   - Both players load `tools/PerfProbe`, a game mod that keeps the colony at speed 3 and logs
     the frame rate from the real-time clock. Both resume the save through the game's own
     `AutoResumeSaveFile` setting (`scripts/windows-run-home.sh`), so the same code measures
     both.
