# macOS with a Metal renderer: verified facts and a sized plan (2026-11-30)

**Scope.** A feasibility check before a long goal: what the current macOS game build (764961)
is, what our dependencies give us on macOS, what the host would need, what GitHub's macOS
runners can test, and what the port would cost. Nothing in the player changed. This builds on
the October studies, [macos-feasibility.md](macos-feasibility.md) ("the study", build 744825)
and [metal-backend-design.md](metal-backend-design.md) ("the design"), and corrects them where
U60 changed the facts.

**Inputs.**
- The macOS build, downloaded with DepotDownloader (app 457140, `-os macos`, public branch,
  8 depots, 4.3 GB) to `E:\oni-builds\oni-mac-764961\OxygenNotIncluded.app`, read only.
- The frozen Windows and Linux 764961 builds (`E:\oni-builds\oni-win-764961`,
  `~/projects/oni-linux-764961`).
- The repository's own tools: `tools/ShaderSurvey`, `tools/AssemblyDiff`, the host's
  `--check-natives`, and a new `tools/MacProbe` run on GitHub's runners by
  `.github/workflows/macos-probe.yml`.
- Mach-O headers read with a small Python parser (`python3 -I`), not `file` or `lipo`.

## 0. Summary

| Question | Answer |
|---|---|
| Build | 764961 (`KleiVersion.ChangeList` in all three builds' Assembly-CSharp), branch `release`, Unity **6000.3.17f1** (`Info.plist`, `globalgamemanagers`), `LSMinimumSystemVersion` 12.0. |
| Architecture | **Universal (x86_64 + arm64) throughout**, Klei's SimDLL included. The study's central problem (SimDLL x86_64 only, hence onimaxxing-sim for arm64) is gone since U60: 761015's Mac build is universal too. |
| Managed code | Byte-different from Windows and Linux, but **Assembly-CSharp has the same shape as Linux's (0 differences)**: the ImGui dev tools are no longer compiled out, and cimgui ships. Firstpass differs only in the EOS library name. |
| Shaders | Platforms **14 (Metal) and 15 (GLCore) only**, on all 122 shaders. No SPIR-V, no DXBC. Metal programs are **MSL source text**, not metallib: 1067 subprograms (527 vertex, 540 fragment), 848 distinct MSL texts. Reflection checks 1067/1067 consistent. |
| BRUTAL | Every native package we use ships **osx-arm64 only** (thin arm64, minos 15.0, ad-hoc signed). No osx-x64. **No Metal package** on the feed (74 Ahwoo packages listed). |
| .NET 10 | Runs on both runner architectures; the host already cross-publishes osx-arm64 and osx-x64 in `check.sh`. The SDK ad-hoc signs the apphost on Linux. |
| Harmony | **Harmony 2.4.2 patches work on CoreCLR 10 on macOS arm64**, x64 under Rosetta and Intel (probe, §5): before first call, after tier-up, prefix skip, unpatch. |
| Runner Metal | `macos-latest` (macOS 26.7, M1 virtual, 3 CPUs, 7.5 GB) has the **Apple Paravirtual device**: families Apple1–5, Mac2, Common1–3, no Metal3; BC textures supported. An MSL pair in Unity's form compiles, draws, reads back pixel-exact. GLFW 3.5.1 (BRUTAL's) opens a window, a CAMetalLayer presents 120 frames. The Intel runner does the same (Mac1/Common2 family). |
| Estimate | **About 9–15 engineer-weeks** to a tested Apple Silicon build, down from the study's 21–29: no sim port, D3D11 already solved Unity's top-left conventions, the device seam is shared, Harmony is verified. Riskiest: no Mac hardware in the loop, Steam's launch on macOS, Gatekeeper for the Workshop item. |

## 1. The build

### 1.1 Identity

- `Contents/Info.plist`: `CFBundleGetInfoString` "Unity Player version 6000.3.17f1
  (cf0352b38e81)", `UnityBuildNumber` cf0352b38e81, `CFBundleIdentifier`
  `unity.Klei.Oxygen Not Included`, `CFBundleExecutable` "Oxygen Not Included".
- `globalgamemanagers` header: 6000.3.17f1, as Linux 764961.
- `KleiVersion` constants, read from metadata (as `Install/GameBuild.cs` does): ChangeList
  **764961**, BuildBranch `release`, in the Mac, Windows and Linux Assembly-CSharp alike.

### 1.2 Mach-O files

| File | Slices | minos | Install name |
|---|---|---|---|
| `MacOS/Oxygen Not Included` | x86_64 + arm64, executable | 12.0 | links `@executable_path/../Frameworks/UnityPlayer.dylib` |
| `MacOS/Restarter` | x86_64 + arm64 | 13.0 | |
| `Frameworks/UnityPlayer.dylib` | x86_64 + arm64 | 12.0 | |
| `Frameworks/libmonobdwgc-2.0.dylib`, `libmono-native`, `libMonoPosixHelper` | x86_64 + arm64 | 10.12 / 11.0 | |
| `PlugIns/SimDLL.bundle/Contents/MacOS/SimDLL` | **x86_64 + arm64** | 10.13 / 11.0 | `@rpath/libSimDLL.dylib`; links libc++ and libSystem |
| `PlugIns/fmodstudio.bundle/…/fmodstudio` | x86_64 + arm64 | 10.13 / 11.0 | `@rpath/libfmodstudio.dylib` |
| `PlugIns/fmod_haptics.bundle/…/fmod_haptics` | x86_64 + arm64 | 11.5 | `@rpath/fmod_haptics.dylib` |
| `PlugIns/resonanceaudio.bundle/…/resonanceaudio` | x86_64 + arm64 | 10.7 / 11.0 | `@rpath/resonanceaudio.dylib` |
| `PlugIns/steam_api.bundle/…/libsteam_api.dylib` | x86_64 + arm64 | 10.10 / 11.0 | `@loader_path/libsteam_api.dylib` |
| `PlugIns/cimgui.dylib` | x86_64 + arm64 | 11.0 | `cimgui.dylib` |

All Klei and third-party code carries a Developer ID signature (CMS blob) with the hardened
runtime flag. 761015's Mac build is universal as well, so this is U60's state, not a hotfix.

**Counterparts.**

| Mac | Windows (`Plugins/x86_64`) | Linux (`Plugins/x86_64`, `AnyCPU`) |
|---|---|---|
| `SimDLL.bundle` | `SimDLL.dll` | `libSimDLL.so` |
| `fmodstudio.bundle` | `fmodstudio.dll` | `libfmodstudio.so` |
| `resonanceaudio.bundle` | `resonanceaudio.dll` | `libresonanceaudio.so` |
| `fmod_haptics.bundle` | — | — |
| `steam_api.bundle` (`libsteam_api.dylib`) | `steam_api64.dll` | `AnyCPU/libsteam_api.so` |
| `cimgui.dylib` | `cimgui.dll` | `cimgui.so` |
| — | `sdkencryptedappticket64.dll` | `libsdkencryptedappticket.so` |

**Our native check agrees.** `OniMoono --game <the .app> --check-natives --native-arch arm64
--native-dir out/publish/osx-arm64` (the host as it stands): SimDLL **32 of 32** from Klei's
arm64 slice, fmodstudio 571/571, cimgui 609/609, steam_api 924/930 (the 6 missing on Linux too),
BRUTAL's glfw 138/154 (the 16 are other platforms' accessors), freetype 15/15, stb 17/17,
glad 2/2; "every entry point of the install's plugins is exported, or its absence expected".
`--native-arch x86_64` finds Klei's slices complete and BRUTAL's dylibs without x86_64 code.

### 1.3 Managed assemblies

Of 134 files in `Contents/Resources/Data/Managed`, 2 are byte-identical to both Windows and
Linux, 13 more to Linux alone (0Harmony, Newtonsoft.Json, Ionic.Zip, VYaml, …), and 119 differ
from both. The differences are compile defines, measured with `tools/AssemblyDiff`:

| Assembly | Linux against Mac | Linux against Windows |
|---|---|---|
| Assembly-CSharp | **0** | 1 (a Windows-only field) |
| Assembly-CSharp-firstpass | 1274: the 637 EOS P/Invokes name `libEOSSDK-Mac-Shipping` | 1432 |
| UnityEngine.CoreModule | 0 | 7 (Windows input and webcam) |
| FMODUnity | 0 | 0 |
| Steamworks.NET | 0 | 2302 (`steam_api64`) |

The Mac adds `UnityEngine.ARModule` and `InsightsModule` (the study's note stands). So mods built
against the Linux or Windows Assembly-CSharp bind on the Mac's, dev-tool types included.

### 1.4 Data

1048 MB of the data folder is byte-identical to Linux 764961, 2.4 GB differs (the serialized
files with shaders, `sharedassets0.assets.resS` atlas packing, `hires_base_bundle`'s platform
tag), and 733 MB is Mac-only: the DLC audio banks, which the frozen Linux copy lacks (the Mac
download took all 8 depots). Texture formats match (the study, §1.6).

## 2. Shaders

`ShaderSurvey summary` over the Mac data folder:

- **122 shaders, every one with platform 14 (Metal, 6.79 MB) and 15 (GLCore, 6.32 MB) only.**
  No platform 18 (Vulkan SPIR-V) and no 4 (D3D11 DXBC): the Vulkan device's and the D3D11 device's
  program sources do not exist in this build.
- Subprograms: GLCore 528 + 1 + 66 (types 6, 7, 8), Metal 527 vertex (23) and 540 fragment (24).
- `ShaderSurvey dump '*' … 14`: 955 MSL blobs per shader, **848 distinct texts**, all starting
  `#include <metal_stdlib>`. No `MTLB` (metallib) magic anywhere. Unity compiles them at run time
  with `newLibraryWithSource`, as a Metal device in the player would.
- `ShaderSurvey check-metal`: **1067 Metal subprograms checked, 0 inconsistent** (bindings and
  vertex attribute tables against what the MSL declares).
- `ShaderSurvey compare-metal`: "every difference is explained" (the same classes as in the
  design §2).
- `ShaderSurvey bundles`: `expansion1_bundle`'s two shaders (Klei/Substance, LiquidSubstance)
  carry 14 and 15, Unity 6000.3.17f1.

Example, `Klei/PostFX/FullScreen` (blob 2, fragment):

```
xlatMtlMain
#include <metal_stdlib>
#include <metal_texture>
using namespace metal;
constant uint32_t rp_output_remap_mask [[ function_constant(1) ]];
constant const uint rp_output_remap_0 = (rp_output_remap_mask >> 0) & 0xF;
struct Mtl_FragmentIn
{
    float2 TEXCOORD0 [[ user(TEXCOORD0) ]] ;
};
struct Mtl_FragmentOut
{
    float4 SV_Target0 [[ color(rp_output_remap_0) ]];
};
fragment Mtl_FragmentOut xlatMtlMain(
    sampler sampler_MainTex [[ sampler (0) ]],
    texture2d<float, access::sample > _MainTex [[ texture(0) ]] ,
    Mtl_FragmentIn input [[ stage_in ]])
```

The vertex stage passes its UV unchanged, where GLCore's flips it: the Metal programs expect
Unity's "UV starts at top" conventions, **the same ones the DXBC programs expect**, which the
D3D11 device already implements (`D3d11Device.cs`, `D3d11Execute.cs`: `_ProjectionParams.x`
−1 into render textures, top-left viewports, flipped winding).

The repository already reads all of this: `src/OniMoono.Assets/Shaders/` decodes Metal entries
and parameter blobs, `ShaderPrograms.Load(shader, 14)` selects per-stage variants, and
`src/OniMoono.Desktop/Metal/MetalConstantBuffers.cs` packs constant buffers (design §1).
`check.sh` runs the Metal checks and both native checks against `ONI_MAC_APP`, by default the
frozen 764961 copy on E:.

## 3. Dependencies

### 3.1 BRUTAL

Every Ahwoo package with natives in `~/.nuget/packages` has `runtimes/{linux-x64,osx-arm64,win-x64}`
and no osx-x64. The osx-arm64 dylibs (glfw 3.5, freetype with png and zlib, stb, glad, SDL3,
SDL3_ttf, shaderc, VulkanEx, vma) are thin arm64, minos 15.0, `@rpath` install names with
`@loader_path` rpaths, ad-hoc signed. The NuGet search for owner Ahwoo lists 74 packages, none
for Metal. Consequences:

- An Apple Silicon build needs nothing new from BRUTAL; its minimum macOS is **15.0** (BRUTAL's
  minos), above the game's 12.0.
- An Intel build needs x86_64 glfw, freetype, png, zlib and stb from elsewhere (built by us, or
  asked of BRUTAL's maintainers). Homebrew's glfw 3.5.1 worked on the Intel runner.
- VulkanEx links `@rpath/libvulkan.1.dylib`: Vulkan on macOS would need MoltenVK/KosmicKrisp,
  and the Mac build has no SPIR-V to run anyway. Not a path (study §2.4).

### 3.2 .NET 10 and the runtime setup

- .NET 10.0.13 ran natively on the arm64 runner (macOS 26.7.2), as x64 under Rosetta there
  (`sysctl.proc_translated` 1), and on the Intel runner (macOS 15.7.9).
- `check.sh` already publishes the host self-contained for osx-x64 and osx-arm64 and checks the
  apphosts' CPU types. The published apphost carries an ad-hoc signature made on Linux by the
  SDK; the runtime's dylibs carry Microsoft's Developer ID signature with the hardened runtime.
- **What the host does to the runtime is not OS-specific.** `PatchedTiering` writes a
  MethodDesc flag by CoreCLR 10's layout (same on 64-bit arm64 and x64); `GcMode` and
  `MonoStackOverflow` have Windows and Linux branches (libc, pthread attributes) that need a
  macOS case (pthread_get_stacksize_np, sysctl). No runtime fork is in use.
- **W^X.** CoreCLR on Apple Silicon always maps JIT code with `MAP_JIT` and toggles write
  protection per thread; Harmony's detours worked under it in the probe (§5). The player's own
  game patches (D1, D3, D11 and the tweaks) still need a run on a Mac with the game.
- `Matrix4x4` and `MonoConvert` use Avx2/Sse2 with scalar fallbacks: correct on arm64, slower
  until AdvSimd paths exist (a perf item, not a blocker).
- **Worldgen parity (D25).** `MonoFloatWidening` reproduces Mono's `-O=-float32` evaluation.
  Klei's Mac player on Apple Silicon is arm64 Mono, so the reference for "the same seed draws
  the same map" on a Mac is arm64 Mono with macOS's libm. To verify with the `exact-worldgen`
  spec on a Mac.

## 4. Host audit

### 4.1 What is Windows- or Linux-only today

| Area | Code | Lines | macOS needs |
|---|---|---|---|
| Native host (Windows) | `NativeHost/host.c`, `crash.c`, `crash_window.c`, `crash_dialog.cpp`, `wer_helper.c`, `crash_wer.h`, `dxbc_check.cpp` | 534 + 2170 + 1390 + 1560 + 88 + 38 + 105 | — |
| Native host (Linux) | `host_linux.c`, `crash_linux.c`, `crash_window_linux.c`, `crash_linux.h`, `sdl_min.h` | 445 + 1484 + 1902 + 23 + 197 | **Done (M11, §4.5):** `host_linux.c` with macOS branches, `crash_mac.c` (signal handlers, createdump run by the watcher, hangs), the SDL crash window through Cocoa. |
| Shared crash code | `crash_common.c/.h`, `crash_dialog.h`, `crash_window.h` | 98 + 56 + 66 + 275 | reused |
| Managed crash side | `NativeCrashes.cs` | 323 | a macOS branch |
| Win32 windowing | `Win32Cursor.cs`, `Win32Ime.cs`, `Gl/Win32GlWindow.cs`, `Gl/Dxgi.cs`, `Gl/DxgiWindowReport.cs`, `Vulkan/VkDxgiSupport.cs`, `VkDxgiTarget.cs`, `WindowsConsole.cs`, `MainApartment.cs` | 194 + 298 + 253 + 461 + 226 + 106 + 362 + 72 + 48 | — (GLFW's Cocoa cursors; the input method through `MacContentView`, §25.3) |
| X11 | `X11Errors.cs`, the Xrandr parts of `GlfwPlatform.cs`, `KeyboardLayout.cs` (201, X11 and Win32 layouts) | 103 + parts | a Cocoa keyboard-layout query (TIS) if the game's key names need it |
| D3D11 | `Desktop/D3d11/` | 7217 | — |
| Platform values | `SystemInfo.cs`, `Application.cs`, `MachineStats.cs` (555), `PlayerPrefsStores.cs` (320, registry and file), `SystemFonts.cs` (197), `FontNative.cs` | | `OSXPlayer`/`MacOSX`; machine stats from sysctl; Unity's Mac PlayerPrefs are a plist in `~/Library/Preferences` (to verify which keys the game reads); system font paths |
| Paths and layout | `GameLayout.cs` (249), `Program.cs` `ConfigureMac`, `AssemblyPolicy.cs`, `GamePlugins.cs` | | **Mostly done** (the study's groundwork): `.app` layout, `Contents/Resources/Data`, bundle plugin resolution by `CFBundleExecutable`, Mac user folders. Needs a run on a Mac. |
| Launch | `Launch/` (SteamLibrary, StandaloneLaunch, SteamClient, DesktopDialog, StartText, Vdf, LaunchStep) | 1197 | Steam root `~/Library/Application Support/Steam`, `open -a Steam` or `steam://` to start it, `osascript` dialogs instead of zenity |
| Install and updater | `Install/` (1254), `UpdateCheck.cs` (314), `src/OniMoono.Restarter`, `src/MoonoLoader` (746) | | the versioned install's entry point on macOS; the loader mod's install step; quarantine and signing (§6) |
| GPU choice | `GpuChoice.cs` (149) | | nothing to set on Apple Silicon; `MTLCopyAllDevices` on Intel Macs with two GPUs |
| Scripts | `setup.sh` (263), `scripts/contain.sh` (41, systemd slice), `run.sh`, e2e lanes | | a Mac branch of `setup.sh`; contain.sh has no macOS equivalent and is not needed on CI runners |

`Steamworks.NET.csproj` needs osx RIDs with `UNITY_STANDALONE_OSX` (the study §5.4; `check.sh`'s
osx publishes already build it).

### 4.2 Loading the game's plugins on macOS

- The game P/Invokes bare names (`SimDLL`, `fmodstudio`, `steam_api`, `cimgui`). `GamePlugins`
  maps them per assembly; on a bundle the file is `Contents/PlugIns/<name>.bundle/Contents/MacOS/<CFBundleExecutable>`
  or `Contents/PlugIns/<name>.dylib` (cimgui). `NativeLibrary.Load` of an MH_DYLIB by full path
  needs no rpath set-up: SimDLL, fmodstudio and resonanceaudio link only system libraries, and
  steam_api's `@loader_path` id is self-relative.
- FMOD loads `resonanceaudio` and `fmod_haptics` itself from its plugin folder.
- Library validation: our process (ad-hoc signed, no hardened runtime) may load Klei's
  Developer-ID dylibs. A hardened-runtime host would need the `disable-library-validation`
  entitlement to load them and BRUTAL's ad-hoc ones (to verify on a Mac, see §6).
- Every slice the arm64 process needs exists, so **no replacement SimDLL is needed**. The
  `plugins/` replacement rule (`GameLayout.Native`) stays as a fallback only.

### 4.3 Steam's launch on macOS

- Steam's library on macOS is `~/Library/Application Support/Steam/steamapps`, the game in
  `common/OxygenNotIncluded/OxygenNotIncluded.app` (to verify on a Mac).
- Launch options with `%command%` exist on macOS: BepInEx documents `"<dir>/run_bepinex.sh"
  %command%` for Mac Unity games ([steam_interop](https://docs.bepinex.dev/articles/advanced/steam_interop.html)).
  Its script ([run_bepinex_mono.sh](https://github.com/BepInEx/BepInEx/blob/master/Runtimes/Unity/Doorstop/run_bepinex_mono.sh))
  accepts either a `.app` path, resolving `CFBundleExecutable` with `defaults read`, or a
  `Contents/MacOS/…` executable, so our launcher should take both.
- The same script records two macOS-specific facts: Steam's `DYLD_INSERT_LIBRARIES` (its overlay
  and loader) is stripped when a platform binary like `/bin/sh` runs in between, and Steam
  repeats it as `STEAM_DYLD_INSERT_LIBRARIES`; and a universal executable runs as x86_64
  whenever its parent does. Our player is arm64-only, so the second doesn't apply to it; the
  first decides whether the Steam overlay appears in Moono.
- `SteamAppId=457140` in the environment works as on Linux (`StandaloneLaunch`).

### 4.4 Phase 1: what the port does (2026-11-30)

Phase 1 ran on the SDK's apphost (no native host, so no crash watcher until M11, §4.5: the log
says "native crashes: recorded on Windows and Linux only"). What changed for it, each to verify
against the original on a Mac:

| Area | macOS behavior |
|---|---|
| `Application.platform`, `SystemInfo` | `OSXPlayer`, `MacOSX`; `processorType` from `machdep.cpu.brand_string`, `deviceModel` from `hw.model`, `systemMemorySize` from `hw.memsize`; `operatingSystem` "Mac OS X 15.7.2" |
| Paths | `dataPath` the bundle's `Contents`; `persistentDataPath` `~/Library/Application Support/Klei/Oxygen Not Included`, or `unity.Klei.Oxygen Not Included` there when that folder exists (Unity's "oldest folder with data" rule; players' reports put the Mac saves there). The game's saves, mods and settings live in it (`Util.RootFolder` is `persistentDataPath` off Windows). Caches `~/Library/Caches/<bundle id>`, log `~/Library/Logs/Klei/Oxygen Not Included/Player.log` |
| PlayerPrefs | the user defaults of `unity.Klei.Oxygen Not Included` through CFPreferences (integers, reals, strings); a run home's in an XML plist under it |
| Natives | `Contents/PlugIns/<name>.bundle/Contents/MacOS/<CFBundleExecutable>`, then `lib<name>.dylib` and `<name>.dylib` (unchanged from the groundwork) |
| Runtime | `MonoStackOverflow`'s small-stack limit from `pthread_get_stackaddr_np`/`pthread_get_stacksize_np`; `GcMode` already relaunches the apphost for low-memory |
| Harmony | D69: the game's 0Harmony is MonoMod's .NET Framework build, whose own `ReadOnlySpan` refuses a span over `dyld_image_info` (its test counts pointer fields as references); MonoMod makes one on macOS arm64 to find CoreCLR's JIT, so the first patch threw. Rewritten at load. The probe (§5) used the NuGet build, with .NET's spans, and never met it |
| Fonts | `~/Library/Fonts`, `/Library/Fonts`, `/System/Library/Fonts` |
| Launch | Steam in `~/Library/Application Support/Steam` (libraries, `registry.vdf`), a library's game folder holding `OxygenNotIncluded.app`; Steam started with `open -g -a Steam`, links opened with `open`; messages and the install chooser through `osascript` |
| Tests | the Steam double as an arm64 dylib (`tools/SteamStub/build.sh` with clang); `scripts/headless-smoke.py` |

**The headless run on macos-latest**
([46560696040](https://github.com/tigin-backwards/oni-moono/actions/runs/46560696040)): the
osx-arm64 player on the stripped bundle, with Klei's arm64 SimDLL and FMOD, the host's Harmony
patches and the Steam double, went from the main menu through New Game, Standard, Classic and
the coordinate `V-SNDST-C-12345-0-0-0` to the Duplicant selection (worldgen and the new colony's
load in 15 s), then loaded the early-base fixture and quit through `devQuitAfterLoadingSave` with
exit code 0; no exception or error in either log. **Worldgen parity on arm64**: all 8 worlds'
polygon, cell, mass and temperature hashes equal exact-worldgen's, which are the x86-64
original's (§3.2, D25). Whether the Mac original on arm64 Mono draws the same maps is still to
measure on a Mac. The first run before the port stopped at the host's first Harmony patch (D69).

### 4.5 The native host and crash watcher (M11)

The Mac player's `OniMoono` is our own executable (ARCHITECTURE §2, "The macOS executable"; §7,
"On macOS"), built with clang by `scripts/build-native-host-mac.sh` and checked on macos-latest by
`.github/workflows/macos-native.yml`. What the audit above planned, and what was chosen:

- **Signals, not Mach exception ports.** .NET 10's PAL on macOS takes hardware exceptions through
  Mach exception ports, but it also installs signal handlers (SIGSEGV, SIGBUS, SIGILL, SIGFPE,
  SIGABRT) and calls the previous one for a fault outside managed code, as on Linux; ours go in
  before the runtime starts (measured on the runner: faults on the main thread, a managed thread
  and a native one all reach ours). Its breakpoint port restarts a native trap forever, so the
  game runs with `PAL_MachExceptionMode=2`.
- **No fork.** The game is the executable started again (`posix_spawn`) under the watcher, as
  CoreFoundation and Cocoa may not be used in a forked child that did not exec.
- **The dump.** createdump (beside `libcoreclr.dylib`), run by the watcher, needs `task_for_pid`:
  on the runner it waited on that until killed, though `DevToolsSecurity -status` says developer
  mode is on (the runner's user is not in `_developer`, so it is a prompt nobody answers), as it
  would on most players' Macs. So
  the game writes its own Mach-O core, with lldb's "all image infos" note: native frames, no
  runtime data, about 6 MB. The same two ways make the hang dumps.
- **No password prompt (M13).** On the rented Mac (macOS 27.2.1, DevToolsSecurity off, the user
  in `_developer`) a hang dump's createdump raised "Developer Tools Access is trying to take
  control of another process" (SecurityAgent) with a password field, in the middle of the perf
  run. The watcher now asks first: `AuthorizationCopyRights` for `system.privilege.taskport` and
  `.debug`, the rights taskgated checks for `task_for_pid`, with no interaction allowed, which
  shows nothing. Then the `dumps` part showed createdump never finishing on that Mac, with
  DevToolsSecurity off or on and the user in `_developer` (no authd evaluation logged with it on):
  it waited before reading the game until the watcher ended it after 10 s, three runs of three,
  while the game's own core took 0.1 to 0.4 s (about 21 MB). So createdump is no longer used on
  macOS: only `ONI_MOONO_CRASH_CREATEDUMP=1` asks for it, and even then it runs only when those
  rights are granted unasked. The game's own core is written at once, for crashes and hangs
  alike. `check-native-crash-mac.sh` checks that no createdump starts by default, nor on a
  refusal. On the runner the rights are granted unasked, and createdump asked for still waited
  until the watcher ended it (macos-native run 46856522376).
- **Hangs.** A run loop observer on the main run loop; 5 s without a pass, as Windows' rule.
- **The crash window** is Linux's SDL one, with the system's fonts in place of fontconfig's.

## 5. The probe (approved, committed bc934fb7d)

`tools/MacProbe` (one C# file, no bindings package: `objc_msgSend` function pointers, as a
device in the player would use) and `.github/workflows/macos-probe.yml` (workflow_dispatch; three
jobs: arm64 on macos-latest, the osx-x64 build under Rosetta on the same image, x64 on
macos-15-intel; no secrets, no game files).

**Run [46539959947](https://github.com/tigin-backwards/oni-moono/actions/runs/46539959947):
all three jobs passed every check.**

| | arm64 (macos-latest) | x64 under Rosetta | x64 (macos-15-intel) |
|---|---|---|---|
| OS, machine | macOS 26.7.2, Apple M1 (Virtual), VirtualMac2,1, 3 CPUs, 7.5 GB | same image, `proc_translated` 1 | macOS 15.7.9, i7-8700B, Macmini6,2, 4 CPUs, 15 GB |
| Metal device | Apple Paravirtual device, unified memory, working set 5010 MB, argument buffers tier 2 | same | Apple Paravirtual device, not unified, 1073 MB, tier 1 |
| GPU families | Apple1–5, Mac1, Mac2, Common1–3 (no Apple7+, no Metal3) | same | Mac1, Common1, Common2 |
| BC textures | yes | yes | yes |
| MSL compile (one small library, first compile) | 505 ms | 478 ms | 1380 ms |
| Pipeline state | 22 ms | 38 ms | 44 ms |
| Draw + readback | pixel-exact: BC3 texel × FGlobals = (255, 128, 0), clear (0, 0, 255) below and in the corner | same | same |
| GLFW | BRUTAL's 3.5.1 Cocoa; window 640x360, framebuffer 640x360, scale 1; CAMetalLayer, 120 frames presented in 2.5 s, no nil drawable, last drawable read back exact | skipped: no x86_64 GLFW (BRUTAL) | Homebrew's 3.5.1; same checks pass, 120 frames in 4.5 s |
| Harmony 2.4.2 | postfix before first call, postfix after tier-up, prefix skipping the original, still patched after more calls, unpatch: all pass | all pass | all pass |

What it shows:

- **The Metal path the design describes works as designed on a runner**: an MSL pair in
  HLSLcc's form (stage_in with a vertex descriptor at buffer 1, `VGlobals`/`FGlobals` via
  `set*Bytes`, a sampled texture and sampler at slot 0, the `rp_output_remap_mask` function
  constant specialized to identity, `invariant` position with `preserveInvariance`), private
  render target, blit to a shared buffer, readback. The first texture row is clip-space top:
  the convention the Metal programs assume (§2).
- `MTLCreateSystemDefaultDevice` returned a device before CoreGraphics was loaded explicitly in a
  .NET process, on all three, so that documented caveat costs nothing here.
- The runners' paravirtual GPU is enough for compile, pipeline and correctness tests. It is not
  a performance reference, and lacks Apple7+/Metal3 features, which the shipped MSL does not use.
- A window server is running on the runners: GLFW windows and CAMetalLayer presentation work, so
  rendered-frame tests can run there.
- Rosetta is installed on macos-latest.

## 6. Signing, Gatekeeper and distribution

Measured on macos-latest (M11, 2026-12-01) by `.github/workflows/macos-package.yml`, run
[46635796671](https://github.com/tigin-backwards/oni-moono/actions/runs/46635796671):
`scripts/macos-gatekeeper.sh` gives the archive a browser download's quarantine
(`0083;<time>;Safari;<UUID>`, and Chrome's `0081;…;Google Chrome;…` for one program), extracts and
starts it every way below, and writes its tables to the run's summary.

**The archive is signed as Apple Silicon needs, and no more.** `oni-moono-<version>-osx-arm64.tar.gz`
(309 files, 46 MB) has 36 Mach-O files, all arm64 and signed (`scripts/check-macos-archive.py`,
`codesign --verify --strict` on each): `player/OniMoono`, Moono's own host
(`scripts/build-native-host-mac.sh`, 540 KB), and BRUTAL's dylibs ad-hoc (`Signature=adhoc`, no
team), the .NET runtime's by Microsoft. `spctl --assess --type execute` rejects every ad-hoc
program, quarantined or not ("rejecting due to lack of matching active rule" in syspolicyd's log):
only a Developer ID signature with notarization passes it.

**The runner is not a stock Mac.** SIP is disabled there (`csrutil status`), and a direct exec of a
quarantined program runs: ad-hoc and also unsigned arm64 code ran (`hello`, exit 0), and a clean
program `dlopen`ed a quarantined ad-hoc dylib, while syspolicyd logged its rejection each time. A
stock Mac kills unsigned arm64 code at exec, so the runner's exec results don't carry over; what
does is the extraction, the writers, spctl's verdicts and Launch Services' behavior below.

| What | Result on the runner |
|---|---|
| Extracted by bsdtar (`tar -xzf`), `ditto -x -k`, Archive Utility (`open -a`, as a double-click) | quarantine on 309 of 309 files, the archive's value |
| Extracted by Python's `tarfile` | 0 of 309 |
| `open player/OniMoono` (Launch Services, as Finder and Steam's helpers start an app), quarantined copy | `open` did not return in 30 s and no player process started; syspolicyd rejected it and CoreServicesUIAgent (the Gatekeeper prompt) was asked: the launch waits for a "can't be opened" decision nobody can give |
| `open player/OniMoono`, unquarantined copy | `open` exit 0 at once |
| `./setup.sh` on the quarantined extraction (a script; run through its interpreter) | runs (exit 0) |
| `bash setup.sh` on the quarantined extraction | quarantine on 309 files before, 0 after; it says it removed it |
| Copies of a quarantined file by `cp`, `cp -R` (306 of 306), `ditto`, `copyfile(3)` with metadata (`shutil.copy2`, as Mono's `File.Copy`) | quarantine kept |
| A process reading and writing the bytes (as `PlayerFiles.Copy` does, in Moono's installer and in the loader mod) | no quarantine |
| The loader mod's install of a Workshop item (`ItemInstall`, `LoaderTests.InstallsARealItem`) | 0 quarantined files in `~/Library/Application Support/oni-moono/versioned`; its entry point loads a colony headless |
| Steam.app (Homebrew's `steam` cask, never started) | no `LSFileQuarantineEnabled` in its Info.plist, no App Sandbox entitlement ([46650017388](https://github.com/tigin-backwards/oni-moono/actions/runs/46650017388)); Developer ID (team MXGJJ98X76), hardened runtime; one executable, `steam_osx` |

Klei's Mac game (764961, read from the build) is not sandboxed and has no
`LSFileQuarantineEnabled`: its entitlements are `allow-jit`, `disable-library-validation`,
`allow-dyld-environment-variables` and `disable-executable-page-protection`, with the hardened
runtime. macOS quarantines what an app writes only when the app opts in with that key or runs in
the App Sandbox, so files the loader mod writes from the game process carry none, whatever they
were copied from (and `PlayerFiles.Copy` writes bytes, which carries no attribute anyway).

**Per distribution path:**

- **GitHub archive, downloaded by a browser:** every file is quarantined, by any of the user's
  extraction tools. Steam would start a quarantined player, and Gatekeeper refuses ad-hoc code
  under quarantine (spctl's verdict; Launch Services held the launch on the runner). Two ways out:
  `setup.sh` removes the quarantine from the extracted folder (`xattr -dr`), which the user approves
  by running it (approved by the user for Moono, 2026-12-01), and the measured result is 0 of 309
  files left; or a Developer ID with notarization, with the hardened runtime and the entitlements
  a JIT host loading Klei's and BRUTAL's libraries needs (`allow-jit`, `disable-library-validation`,
  as Klei's game has). **Not required** with setup.sh; it would be for a double-click start
  without setup.
- **Workshop item via Steam:** Steam.app does not opt into quarantine and is not sandboxed. What writes the Workshop files is the Steam client it downloads on first
  start (`steamclient`), which needs a signed-in Steam: **not measured**. The first start, `sh OniMoono.sh`,
  copies the player with `cp -R`, which keeps a quarantine (306 of 306 measured), so the script
  removes it from its copy on macOS; the copy then installs the version with `PlayerFiles.Copy`,
  which carries none. **No Developer ID needed** either way.
- **Loader-installed (the loader mod in Klei's Mac game):** no quarantine (an unsandboxed game
  process without `LSFileQuarantineEnabled`, writing bytes; 0 files measured), so ad-hoc
  signatures are enough and Steam's launch option starts the entry point. **No Developer ID
  needed.** Measured inside Klei's running Mac game too (§14.2, run [47047277935](https://github.com/tigin-backwards/oni-moono/actions/runs/47047277935)): the
  loader's install has 0 quarantined files, and its entry point loads a colony.

- **Size.** The osx-arm64 player is 46 MB packed (309 files), about 120 MB installed, with SDL3
  and SDL3_ttf for the crash window. A Workshop item with it would grow by about that.
- **SLSA and releases.** `release.yml` would gain a macos-latest job building this archive
  (`MOONO_PLATFORMS=macos`, as macos-package.yml does), attested the same way; `attest.yml`'s
  platform names would need `osx-arm64`. Not done: publishing for Mac is a later decision.

## 7. The game build for CI, privately

Uploaded 2026-11-30 (M10 phase 0) as release `game/764961-mac-cfc508d283f1565d` of
`tigin-backwards/oni-moono-refs`, named by the `macos` entry of `ci/game-content.json` and
fetched by `scripts/fetch-game-content.py` with the refs-reader app's short-lived token, never
cached or uploaded (docs/DEVELOPMENT.md, "The Mac build in CI"):

| Tier | Contents | Size | Used for |
|---|---|---|---|
| A. Shader pack | `shaders-764961-mac.pack`: every Shader object of the data folder and its bundles as stored (`ShaderSurvey pack`): 122 + 2 shaders, each platform's programs (14 Metal, 15 GLCore), parameter blobs and pass state. ShaderSurvey's modes take it in place of a data folder. | 1.78 MB (the objects keep their LZ4 blobs) | `tools/MetalCheck run`: every Metal program compiled and each pass's pipelines built on the runner |
| B. Stripped bundle | `oni-764961-mac.tar.zst`: `tools/GameStrip` on the `.app`: Info.plist, Resources (data stripped as Linux's: no texture or video payloads, no bank samples; no streamed payload is readable, as on Linux), PlugIns whole; no MacOS, Frameworks, MonoBleedingEdge or bundle signature. 1,619 files, 4.21 GB to 843 MB. | 115.2 MB with zstd -19 (Linux's 764961 copy: 115.7 MB) | the host's `--check-natives` on the runner now; the headless player in phase 1 |
| O. Original player's bundle | `oni-764961-mac-player.tar.zst`, release `game/764961-mac-player-525539bf98031ec9`: `GameStrip strip-player` on the `.app`, every file as shipped (Unity player, Mono, plugins, every texture and video) but the FMOD banks without their samples and no bundle signature. 1,642 files, 4.29 GB to 3.35 GB | 770 MB with zstd -19 | Klei's own player on the runner (§11) |
| C. Full build | everything | 4.3 GB | nothing CI needs |

The Mac Assembly-CSharp has the Linux one's shape (§1.3), so `ci/game-refs.json`'s reference
assemblies serve the Mac build's compile as they are.

### 7.1 The macOS workflow

`.github/workflows/macos.yml` runs on every push to master, on macos-latest:

- **osx-arm64 build and unit tests**: the host published for osx-arm64 (an arm64 Mach-O
  apphost), then `scripts/ci-unit-tests.sh` as on Linux.
- **Mac game data, natives and Metal programs**: tiers A and B fetched and checked against
  their hashes; the host's `--check-natives --native-arch arm64` run on the runner against the
  stripped bundle; `MetalCheck run` over the pack.

First run ([46549238948](https://github.com/tigin-backwards/oni-moono/actions/runs/46549238948),
Apple Paravirtual device, 3 CPUs):

- The published host started on macOS and its native check passed: SimDLL 32 of 32, cimgui
  609/609, fmodstudio 571/571, steam_api 924/930 (the 6 missing on Linux too), BRUTAL's
  freetype 15/15, glad 2/2, glfw 138/154, stb 17/17.
- **Every Metal program compiles and every pipeline builds**: the data folder's 1,067 programs
  and the bundles' 12 (1,079: 533 vertex, 546 fragment), 522 distinct MSL sources, 577
  pipelines, 0 failures. Libraries 20.3 s on 3 threads (per library median 102 ms, 90th
  percentile 219 ms, max 464 ms, 60.4 s in all); functions 1.1 s; pipelines 1.5 s (median
  1.6 ms, max 21 ms). Default MSL language version, `preserveInvariance` on.

Both jobs green from [46554343398](https://github.com/tigin-backwards/oni-moono/actions/runs/46554343398)
on: the unit suites pass on macOS arm64 once five classes stopped assuming x86 and Linux (x86's
negative default NaN in expected float bits, a case-sensitive file system, glibc's dlerror
wording, Linux's rename(2) error over a folder) and the background-upload order test stopped
racing its two readers (commit 5d99e9468).

What MetalCheck's pipelines cover, and what is left to the device (phase 2): each pass's
vertex program for each fragment variant and the reverse, paired by `VariantSelection` as the
player does; function constants `rp_output_remap_mask` = identity and
`has_base_vertex_instance` = false; a vertex descriptor with channel *c* at buffer 30 − *c* in
the format of the MSL's declared type; color attachments by output type (RGBA8Unorm, RGBA32Sint,
RGBA32Uint); a Depth32Float depth attachment; the triangle topology class for the 13 layered
vertex programs. Not covered: blend state and write masks, MSAA sample counts, stencil formats,
the meshes' real vertex formats (UNorm8 colors and the like), `has_base_vertex_instance` = true,
and MRT gaps that need a non-identity remap.

## 8. Plan and estimate

Calibration from this repository's own renderers:

| Device | Lines | Commits | Calendar |
|---|---|---|---|
| OpenGL (`Desktop/Gl`) | 12,675 | 140 | from the start |
| Vulkan (`Desktop/Vulkan`) | 9,206 | 101 | 2026-10-30 to 11-25, the first second backend: the device seam, shared recording and presentation patterns |
| Direct3D 11 (`Desktop/D3d11`) | 7,217 | 65 | 2026-11-22 to 11-26 (merged 28d484bff): reuses GL's draw recorder and worker, Vulkan's pipeline and presentation shapes, a Windows machine to test on |

A Metal device is closest to D3D11: the same Unity conventions (top-left, z in [0, 1], RT flip),
shipped programs with offline reflection (parameter blobs, like DXBC's), an explicit API. It
differs in having no test hardware here: each iteration is a CI run of minutes, not a local
launch.

| Phase | Work | Lines (est.) | Weeks |
|---|---|---|---|
| 0. CI and data | Tier A and B game data in the refs repository; a macos-latest job in `build.yml` (osx-arm64 publish, unit tests); `check.sh`'s Mac checks on 764961 | 300 | 0.5–1 |
| 1. Platform port | Host on macOS with the SDK apphost: paths (mostly done), plugin bundles, `SystemInfo`/`Application.platform`, machine stats, PlayerPrefs plist, fonts, `GcMode`/stack sizes, Steamworks.NET osx, Mach-O Steam double, launch and Steam library on macOS. **Milestone:** the headless player loads a save and runs N frames on the arm64 runner with Klei's SimDLL and the host's Harmony patches. | 1,500–2,500 | 2–3 |
| 2. Metal device | Objective-C layer (about 150 selectors, autorelease pools); GLFW `NO_API` window with CAMetalLayer, Retina sizing, vsync; `MetalDevice`: caps, textures and samplers (BC native), render textures, MSAA resolve, meshes and vertex descriptors, constant-buffer ring from parameter blobs, pipeline and depth-stencil caches, passes and clears, readback and async readback, splash and loading animation, GPU timing; the D3D11 convention code shared rather than copied. **Milestone:** menu and a colony render on the runner, compared loosely with Linux GL captures. | 6,000–8,000 | 4–6 |
| 3. Shader compile and cache | Off-thread MSL compile per variant, `MTLBinaryArchive` in the cache folder, warm-up; a Metal `--check-shaders` over all 1067 programs on CI | 800–1,200 | 1–2 |
| 4. Mac-only polish and packaging | Native host with crash watcher (Mach exceptions, createdump, SDL window), `setup.sh` Mac branch, release archive and Workshop item with an osx-arm64 player, ad-hoc signing, quarantine checks, the loader mod's macOS install, full screen and multi-monitor | 2,000–3,000 | 2–3 |
| **Total** | Apple Silicon, macOS 15+ | **10,600–14,700** | **9–15** |

Out of the total: an Intel build (x86_64 BRUTAL natives, a second runner lane: about 1 week),
mod parity sweeps on macOS, and performance tuning, which needs a real Mac.

### 8.1 Riskiest unknowns

1. **No Mac in the loop.** Runners give a paravirtual M1-class GPU at 3 CPUs: fine for
   correctness, useless for frame rates, HDR, Retina, full screen or input feel. Someone has to
   run builds on real Apple Silicon before any release. Biggest schedule risk: every Metal bug
   found by pixel diffs costs a CI round trip.
2. **Steam's launch path.** The exact `%command%` form, the overlay's `DYLD_INSERT_LIBRARIES`,
   and how Steam starts a non-bundle arm64 executable need a Mac with Steam (§4.3).
3. **Gatekeeper for the Workshop item and the archive** (§6). If Steam- or loader-written files
   are quarantined, the in-game install needs a notarized build (a paid Developer ID) or a manual
   step.
4. **MSL compile cost at load.** 505 ms for one tiny library on the runner (the compiler's first
   start included); 848 distinct programs. Unity pays the same, but the device must compile off
   the main thread and keep an `MTLBinaryArchive`, or loading stalls.
5. **Worldgen parity on arm64** (§3.2): against which original (arm64 Mono with macOS libm),
   and whether D25's widening still gives the same maps there.
6. **The game's own Harmony use under arm64 W^X at scale.** The probe patched a handful of
   methods; the host patches hundreds and mods thousands, some with transpilers. Expected to work
   (MonoMod.Core supports macOS arm64), first thing to confirm in Phase 1.
7. **Original-player probes.** The D3D11 goal measured the original's behavior on the frozen
   build. Klei's Mac player does run on the runner, with the Steam double in its bundle, in
   batch mode and drawn on Metal with the stripped data (§11), so SystemInfo, folders,
   PlayerPrefs and captures are measured there; drawing every texture loses the runner.

### 8.2 How CI would test it

On `macos-latest` (arm64, paravirtual Metal), private data from the refs repository:

- the osx-arm64 publish and the unit tests, on every push to master;
- a Metal `--check-shaders`: compile all 1067 programs and build their pipelines (tier A);
- the headless player on the stripped copy with the push list's specs that need no pixels
  (tier B);
- a short rendered run (`ONI_NO_CONTENT`, captures) with loose comparisons against Linux GL, in
  the nightly;
- MacProbe stays as the canary for runner image changes.

Avoid MSAA on the Intel image, which the study found faulting there; on arm64 it is untested.

## 9. Corrections to the October study

| Study said | Now |
|---|---|
| Klei's Mac SimDLL is x86_64 only; arm64 needs onimaxxing-sim | Universal since U60; Klei's arm64 slice passes 32/32. The port, its speed gap and its update lag are off the critical path. |
| Mac Assembly-CSharp lacks the ImGui dev tools; no cimgui | Same shape as Linux; cimgui ships, universal. |
| 120 shaders, 1057 Metal subprograms, 945 distinct MSL texts (744825) | 122 shaders, 1067 subprograms, 848 distinct texts (764961). |
| Unity 6000.3.5f2 | 6000.3.17f1. |
| The repository has no CI | It has CI and a private refs repository; Mac data fits the existing scheme (§7). |
| Hosted runners' Metal "fragile" | Compile, draw, readback and CAMetalLayer presentation pass on arm64 and Intel runners (§5). |
| 21–29 weeks | 9–15 weeks, for the reasons above. |

## 10. Phase 2: the Metal device

`src/OniMoono.Desktop/Metal/` (`--renderer metal`, and `auto` on macOS). Built as the Direct3D 11
device is: `GlDrawRecorder` and `GlWorker` on the main side, the device thread encoding.

- **Interop**: `ObjC.cs` (objc_msgSend cast per signature, selectors registered once, autorelease
  pools), `MetalApi.cs` (the structs passed by value, the enumerations used). No package.
- **Programs**: one `MTLLibrary` per distinct MSL source (`newLibraryWithSource`,
  `preserveInvariance`), functions with `rp_output_remap_mask` the identity and
  `has_base_vertex_instance` false; stages selected per stage (`ShaderPrograms.SelectStages`);
  constants at the blob's offsets with MSL strides, set with each draw (`setVertexBytes`,
  `setFragmentBytes`). Programs with structured buffers or multisample textures are built and not
  drawn, as on Direct3D 11.
- **Pipelines**: per program, keyed by mesh layout, the pass's color formats, depth and stencil
  formats, sample count and blend state; vertex channel *c* at buffer 30 − *c*, inputs no channel
  feeds from a constants buffer (stepped never). Depth-stencil states by the pass state.
- **Conventions**: Direct3D 11's (`RenderConventions(Vulkan: true, Flipped)`): reversed Z, render
  textures upside down, viewports and scissors turned over in the back buffer.
- **Resources**: private textures written by blits in the command buffer's order (OpenGL's
  semantics: a draw before an upload reads the old texels), a new buffer per mesh upload (the
  command buffer keeps the old one), BC formats native, render textures with depth (Depth32Float
  with Stencil8) and multisampling resolved at each pass's end. One command buffer per frame, two in
  flight; readback blits into a shared buffer and waits. Background uploads commit every 32 MiB.
- **Presentation**: a `CAMetalLayer` on GLFW's Cocoa view; the frame's screen texture drawn
  over the next drawable.

Verification on the runner (`.github/workflows/macos.yml`, `metal-device`):

- `--check-shaders --renderer metal`: every Metal program compiled by the device and a pipeline
  built for each program it makes (`MetalDevice.WarmupShaders`).
- `--device-scenes DIR` (`src/OniMoono.Host/DeviceScenes.cs`): eleven scenes drawn with the game's
  shaders from inputs the host makes (clears, RGBA32 and DXT1 uploads, `Hidden/BlitCopy` and
  `Klei/PostFX/FullScreen`, GL.Begin, meshes with byte colors, blending, depth, culling into a
  texture and into the back buffer, `UI/Default`'s stencil and color mask, render textures read as
  textures), each checked against expected pixels and compared
  (`scripts/device-scenes-compare.py`) with the OpenGL device's pictures of the same Mac bundle on
  Linux (Mesa's llvmpipe), made in the `scenes-reference` job. The pictures hold no game content,
  so they go between the jobs as an artifact.
- `scripts/render-smoke.py`: the player drawn, at 960x540 (the game's resolution prefs set), in
  no-content mode with the game's clocks fixed at 1/60 s a frame: the main menu, an early colony
  and a mid-game Spaced Out colony (cycle ~2,000, 50 Duplicants), each captured through
  E2eDriver. The reference is our OpenGL device on Linux with the Linux build of the same game
  build (the Mac bundle's plugins cannot run on Linux; the data differs only in shader platforms
  and atlas packing, and no-content mode draws placeholders for the dropped textures on both). The
  captures go to the Mac job encrypted (a key derived from the refs app's secret), and are
  compared at the e2e `shot` level (a channel past 40) within the dogfood tolerance (6%).

First green run, [46569252577](https://github.com/tigin-backwards/oni-moono/actions/runs/46569252577):
577 programs and pipelines, 0 failures (67 programs with structured buffers or multisample
textures built and not drawn, as on Direct3D 11); scenes 14 of 14 (largest difference 1); menu
0.41%, early colony 0.01%, Spaced Out colony 0% of pixels past 40; no new signature in any run.
The shader check counts 967 distinct subprograms (shader, blob); MetalCheck's 1,079 counts them
per pass.

## 11. M11: Klei's own Mac player on the runner

`.github/workflows/macos-original.yml` (push to master and workflow_dispatch) runs the original
Unity player of build 764961 on macos-latest from tier O (§7): `scripts/fetch-game-content.py
player OUT` unpacks it as `OUT/OxygenNotIncluded.app`, and `scripts/mac-original.py prepare` puts
the Steam double (`tools/SteamStub/build.sh --dlc`) in place of `steam_api.bundle`'s
`libsteam_api.dylib` and signs the bundle again ad hoc (the copy no longer matches Klei's
signature, and the hardened runtime's library validation would refuse the double). Klei's hosts
(metrics, crash reports, MOTD, accounts) go to 0.0.0.0 in `/etc/hosts`, as a fresh profile has
data collection on. `mac-original.py run` drives both players through E2eDriver, a stage a step,
with `report.json` (the runner's values, no game content) uploaded after each step; the players
run on the runner's own home (Unity's Mac player takes its folders from the user's home, not
`$HOME`), so the script refuses to run outside CI without `--scratch-mac`. It fails, listing
`DIFFERS` lines, where ours differs from the original in folders, PlayerPrefs or captures.

**What runs.** In batch mode without graphics (`-batchmode -nographics`) the original reaches
the main menu in about 22 s with the Steam double, E2eDriver loaded from its profile, and an
error dialog over the menu ("This custom render path shader needs to have at least 1 passes",
from `MainMenu.SpawnVideoScreen`: no video shaders without a device), which the script continues
past. Drawn on the runner's Metal device with the full data, it lost the runner every time
(runs 46573881062, 46584542472, 46623705692: "The hosted runner lost communication with the
server", no log left), and so did ours drawing every texture on Metal (46656828121); the memory
watchdog (1.5 GB floor, twice a second) never fired, so the likely cause is the full texture set
on the paravirtual GPU rather than the VM's RAM as `vm_stat` sees it (not measured further). With the stripped bundle's data
(tier B's `Contents/Resources/Data` in tier O's bundle: no texel payloads) both players draw on
Metal without trouble, so the captures use that bundle, ours in no-content mode as `macos.yml`
draws it.

First complete run: [46667394963](https://github.com/tigin-backwards/oni-moono/actions/runs/46667394963);
with the fixes below and worldgen drawn, every stage green and no `DIFFERS` line:
[46681248542](https://github.com/tigin-backwards/oni-moono/actions/runs/46681248542).

**(a) Worldgen.** The worldgen stage drives the original in batch mode through New Game,
Standard, Classic and exact-worldgen's coordinate `V-SNDST-C-12345-0-0-0`, then compares its
worlds' hashes (E2eDriver's `Worldgen::Lines`) with `tests/e2e/exact-worldgen.yaml`'s, which are
the x86-64 original's and which our arm64 player draws to the bit (§4.4). In batch mode the original never got past the
launch (15 minutes at a flat 1.5 GB), so the stage runs it drawn on the bundle with the stripped
data: worldgen and the colony's load to the Duplicant selection in 41 s, and **all 8 worlds'
polygon, cell, mass and temperature hashes equal the spec's**. Klei's arm64 Mono with macOS's
libm draws the same maps as the x86-64 original and our arm64 player (D25 holds on Apple
Silicon); a world that differs is a `DIFFERS` line.

**(b) Folders.** `Application.persistentDataPath` (and `Util.RootFolder`, which is it off
Windows), by what exists before the player starts:

| Before the start | Original | Ours before the fix |
|---|---|---|
| neither folder | makes and takes `~/Library/Application Support/unity.Klei.Oxygen Not Included` | took `…/Klei/Oxygen Not Included` |
| `unity.Klei.Oxygen Not Included` only | that one | that one |
| `Klei/Oxygen Not Included` only | that one | that one |
| both | `Klei/Oxygen Not Included` | took `unity.Klei.Oxygen Not Included` |

So the rule is "`<company>/<product>` when it exists, else `unity.<company>.<product>`", and a new
home gets the latter, the folder players report as the Mac saves'. `temporaryCachePath` is
`$TMPDIR/unity.Klei.Oxygen Not Included` (`/var/folders/…/T/…`), where ours used
`~/Library/Caches/…`. The log without `-logFile` goes to `~/Library/Logs/Klei/Oxygen Not
Included/Player.log`, as ours; `consoleLogPath` is the `-logFile` path when one is given (ours
reports the default path under `--log`). Fixed in `MacUserFolders.For` (commit c55c341d5) with
the four cases and the cache folder as unit tests.

**(c) PlayerPrefs.** The original wrote ints, floats and strings (ASCII, Latin-1, CJK with an
en dash and an emoji, empty) through `PlayerPrefs.Set*` and `Save`, ours read them back, wrote
its own, and the original read those: every value of the four reads exact, both ways. In the
user defaults' binary plist (`unity.Klei.Oxygen Not Included.plist`, written by `cfprefsd`), by
object marker:

| Value | Original | Ours before the fix |
|---|---|---|
| int 42, -7, 2147483647 | int8, int64, int32 (CoreFoundation's smallest; a negative one is 8 bytes) | the same |
| float 0.1, 1.5, 123456.789 | **real32** (`setFloat:forKey:`) | real64 |
| string, ASCII or empty | ASCII string | the same |
| string, non-ASCII | UTF-16 string | the same |

Strings are never stored as data. Ours now writes floats as `kCFNumberFloat32Type` (commit
c55c341d5); a run home's XML plist keeps `<real>` with the widened float's digits.

**(d) SystemInfo.** Read in the main menu by both players (batch mode and headless for the CPU
and OS values, on Metal for the graphics ones):

| Value | Original and ours |
|---|---|
| operatingSystem, family | "Mac OS X 26.7.2", MacOSX |
| processorType, count | "Apple M1 (Virtual)", 3 |
| systemMemorySize, deviceModel, deviceType | 7168, "VirtualMac2,1", Desktop |
| Application.platform, unityVersion, systemLanguage | OSXPlayer, 6000.3.17f1, English |
| graphicsDeviceType, Name, Vendor, Version | Metal, "Apple Paravirtual device", "Apple", "Metal" |
| graphicsDeviceID, VendorID, MemorySize, ShaderLevel | 0, 0, 9557, 50 |
| maxTextureSize, supportedRenderTargetCount, npotSupport, copyTextureSupport | 16384, 8, Full, Basic/Copy3D/DifferentTypes/TextureToRT/RTToTexture |

Differences on Metal, and what became of them:

- `graphicsMultiThreaded` true and `GetGraphicsFormat(LDR)` B8G8R8A8_UNorm in the original;
  ours said false and R8G8B8A8_UNorm. Fixed (`MetalCaps`, commit bde547a55; equal in run 46681248542).
- `supportsComputeShaders` true; ours false on purpose, as on Direct3D 11 (no device of ours
  dispatches compute). `supportsSparseTextures` true in the original, false in ours.
- `SupportsTextureFormat` true in the original for ASTC, ETC/EAC, PVRTC, the crunched formats,
  RGB9e5, YUY2 and the signed 8/16-bit formats; `SupportsRenderTextureFormat` for ARGBInt,
  RGInt, RInt, RGBAUShort and the two XR formats. Ours says false for each: the device does not
  upload or render them (the game uses none).
- `Screen.dpi` 38.0 in the original, 38.02573 in ours (left as is: one display measured).
- `Screen.currentResolution` equal (1024x768 at 60 Hz) but for the obsolete `refreshRate` member,
  which our `Resolution` lacks.
- Members the facade lacks, which no game code calls (`processorFrequency` 2400,
  `graphicsUVStartsAtTop` true, `usesReversedZBuffer` true, `maxCubemapSize` 16384,
  `supportsMultisampledTextures` 1, `supportedRandomWriteTargetCount` 8, `supportsMotionVectors`
  false, `Application.identifier`): listed for a mod that would read them.

**(e) Captures.** The main menu, the early-base colony and the cycle-2,000 Spaced Out colony,
each by both players on Metal at 960x540 with the game's clocks at 1/60 s a frame
(`Time.captureFramerate` 60 in the original), on the bundle with the stripped data. The
original draws a missing texel payload as a flat gray, as our no-content mode's placeholders,
and its fonts' atlases are stripped as ours, so the pictures are comparable. Ours against the
original's at the e2e `shot` level (a color channel past 40) within the dogfood tolerance (6%),
`scripts/device-scenes-compare.py --rgb`: menu 0.00% (largest difference 14), colony 1.95% (the
original's pointer tooltip and the resource list's open state), late colony 0.00% (largest 34).
`macos.yml` keeps comparing ours with our OpenGL device's captures of the Linux build as the
second check.

## 12. M11: the e2e release list and a soak on the runner

`.github/workflows/macos-e2e.yml` (nightly, on pushes to its own files, and by hand with
`only`): `tests/e2e/release.txt` and `macos/metal-gate` (the Metal counterpart of
`u60/vk-gate`) with our player alone on Metal, split over six macos-latest runners, through
`scripts/e2e-macos/run.py` (e2e.py with the Mac bundle, the Mac profile under the run home, one
lane, no Xvfb, systemd or runq); and a soak job (`scripts/soak.py`).

- **Reference.** Ours alone against the build's signature budget, as CI's Linux game tests run
  (`--budget-refs`): each spec's own expectations hold, and no exception or error signature
  outside `ci/game-tests/budget/764961.txt`. Shots are taken (OniMcp and E2eDriver captures on
  Metal, kept on the runner) and `varied` shots must not look blank; with no reference picture
  they are not compared. The original Mac player now runs on the runner too
  (`macos-original.yml`), but it reads its folders from the runner's real home, which the e2e
  per-run homes would have to be copied into: not done yet.
- **The display.** The runner starts at 1024x768, smaller than the specs' 1280x720 window, which
  the host then maximizes to the work area (`TooLargeForWorkArea`); the game's UI laid out for
  that size covered sandbox-search's filter field. The display offers 640x480 to 1920x1080;
  `scripts/e2e-macos/display.py` takes 1280x960 for the session, and the game's screen is then
  1280x720 in every spec.
- **Input.** Real: CGEvents posted at the HID event tap by `tools/MacInput`, aimed at the window
  from its frame (`scripts/macos-input.py`'s helper; the runner grants event posting:
  `CGPreflightPostEventAccess` true). The window is activated and its title bar clicked first.
  Keys are the US layout's; Ctrl+A/C/V/X/Z in a text field are Cmd's; a character no US key types
  (Chinese) goes as a key event carrying it. With synthetic input (E2eDriver `input.*`, the
  Windows runs' way) sandbox-search's filter was never selected and scroll-zoom's wheel never
  reached Input; with real input both pass.
- **Mods.** The list's Workshop mods (7) are downloaded on the runner by SteamCMD for macOS,
  anonymously, and every one passes the mod gate against onimaxxing's 764961 data before it is
  installed. SteamCMD's first start (its self-update) sometimes ends with exit code 134 and
  nothing downloaded; the second start downloads them. A spec skipped for any reason but its
  Mac skip fails the run.
- **Runs.** First green run of the whole list and the soak:
  [46623816292](https://github.com/tigin-backwards/oni-moono/actions/runs/46623816292).
- **Harmony at scale.** The specs patch through the host's own patches, OniMcp, Jlib, E2eDriver
  (prefixes added at run time, `late-patch`'s patch reaching tier-up code), our test mods
  (SelectCycleTestMod's transpiler, OverlapTestMod, SlotWrapTestMod, TimelapseProbeTestMod,
  CommandLineTestMod) and the Workshop mods (PLib options in four mods, Better Info Cards with
  Blueprints, a translation). No Harmony failure on arm64 in any of them.

| Spec | macOS | |
|---|---|---|
| late-patch, early-base, u60-start-aquatic, u60-a1-templates | pass | |
| paused-overlays, issue-47-missile-trail, issue-57-colony-summary-charts, gas-view | pass | |
| issue-52-click-cycle-patched, issue-52-automation-overlay, plib-options-copies, issue-32-better-info-cards-blueprints, translation-screen, issue-53-command-line | pass | |
| unreachable-materials, sandbox-search, consumables-scroll, issue-23-storage-row-click, scroll-zoom, issue-48-click-cycle, build-menu-search, geyser-title, menu-tiles | pass | |
| overlap-manual | pass | |
| fix-table-scroll | pass | the late-game sandbox colony (150 MB) loads in 252–398 s on the 7.5 GB runner; e2e.py's status reads time out meanwhile, and OniMcp's lines for those late replies (`Broken pipe`) are left out of the signatures |
| update-badge-states, fix-sound-piles, fix-timelapse-snapshots, partitioner-slot-quarantine, mod-overlaps-en/zh/badges/none, moono-tweaks-en/zh, moono-tweaks-search-en/zh, update-badge, update-badge-none, menu-button-states | pass | |
| macos/metal-gate | pass | renderer Metal, SystemInfo Metal, no shot blank, no signature |
| u60/vk-gate | skip | no Vulkan device on macOS; macos/metal-gate in its place |
| keyboard-layout-text | skip | switches the X server's keymap to AZERTY and presses X keycodes |
| screen-dpi | skip | the DPI is an Xvfb option (`display_dpi: 144`) |
| fullscreen-window-resolution | skip | picks 960x720, a mode of the lane's Xvfb, which the Mac display lacks (its modes above); fullscreen on macOS is macos-input.yml's |
| issue-108-fullscreen-over-panel | skip | a model X11 window manager's panel |
| path-probe-repair | skip | the late-game base-game colony needs about 15 GB: loaded in 716 s, then an OniMcp request timed out at 120 s within 30 of its 180 game seconds (run 46572814997) |
| issue-52-fast-track-no-tiering | skip | Fast Track's build runs on U59 only, as on Linux |

Fixed on the way (CI scripts): the Steam form's executable is the bundle's
`CFBundleExecutable` ("Oxygen Not Included"), not `OxygenNotIncluded`, which the host read as
an executable in `Contents/MacOS` and so took that folder for the game's.

**Soak** (`soak.py`, the cycle-2,000 Spaced Out colony with 50 Duplicants, 30 MB, the largest
fixture that fits: the two 145–150 MB late-game colonies need about 15 GB; 20 minutes at speed 3
on Metal, at 960x540, the users' default tweaks), three runs:

| | run 1 | run 2 | run 3 |
|---|---|---|---|
| load | 57 s | 70 s | 61 s |
| played | 2.23 cycles, 6,677 frames | 1.82 cycles, 5,449 frames | 1.43 cycles, 4,284 frames |
| footprint (resident + compressed) | 5.41 → 6.30 GB, peak 6.48 | 5.66 → 6.29 GB, peak 6.53 | 5.45 → 6.47 GB, peak 6.48 |
| resident | 1.1–2.1 GB (the rest compressed) | 1.7–2.1 GB | 1.8–2.1 GB |
| managed heap | 4.35 → 5.12 GB, peak 5.79 | 4.35 → 4.79 GB, peak 5.80 | 4.35 → 5.59 GB, peak 5.59 |
| collections | gen0 4, gen1 1, gen2 1; 3.4 s paused | the same; 5.0 s | gen0 2; 4.9 s |
| frames over 1 s | 17 | 17 | 20 |
| saves | 2 autosaves, 6.1 s | 2, 6.7 s | 2, 7.8 s |
| signatures | none new | none new | none new |

The long frames fall in the same places in both runs: at each new cycle (frames ~730 and
~3,730: the autosave, 5.6–10.1 s, then 1.1–4.8 s), at each half cycle (frame ~2,222, 4.7–5.4 s),
and at each collection (1.1–3.8 s: on 3 CPUs, with the heap partly compressed). The heap grows
between full collections and falls back after the gen2 (5.8 → 4.7 GB); 20 minutes is two
cycles here, too short to call the footprint's 0.6–0.9 GB rise a leak.

## 13. M11: real input and window modes (items 4 and 5)

`.github/workflows/macos-input.yml` drives the player on the runner with events posted as a mouse's
and a keyboard's are, never with the player's scripted input or E2eDriver's synthetic input:
`tools/MacInput` (Swift, a command a line) makes them with Quartz Event Services and posts them at
the HID event tap; `scripts/macos-input.py` aims them and reads back what they did through
E2eDriver (`ui.find`, `state.get`, `keys.log`, `screen.capture`).

**Posting events on GitHub's runners works.** The image's TCC databases grant Accessibility to
`/bin/bash` and to the hosted-compute agent that starts the jobs, and PostEvent to `/bin/bash`
(`actions/runner-images`, `configure-tccdb-macos.sh`); SIP is disabled. A process started from a
step reads `AXIsProcessTrusted`, `CGPreflightPostEventAccess` and `CGPreflightListenEventAccess`
true with no prompt, and its events reach other applications at both the HID and the session
tap: TextEdit, clicked into, took "Hello, Moono! 123" typed key by key (Shift for the capitals and
`!`) and saved it with Cmd+S. `CGEventPostToPid` was not needed.

**The display.** One screen, "Apple Virtual", 1024x768 points at a backing scale of 1, the menu
bar 31 points and the Dock below 705. Its twelve modes (640x480 to 1920x1080) all have as many
pixels as points: no HiDPI mode, so a content scale of 2 cannot be shown on the runner (below).

**Aiming.** A window's frame comes from `CGWindowListCopyWindowInfo` (the player's pid, its
largest on-screen window). A decorated window's content is the frame below its 28-point title
bar; a fullscreen window's is the whole frame, the rendered frame stretched over it when the game
renders smaller (Screen.width/height). Input.mousePosition read back after a move lands within 1
pixel at three places, in every mode.


**Keys** (the main menu, `keys.log`: Input.GetKeyDown's codes, the IMGUI KeyDown events' codes and
the characters typed). Each of 77 keys alone: the letters, the number row, the punctuation, Space,
Return, Tab, Backspace, forward Delete, Home, End, Page Up and Down, the arrows, F1 to F15, the
keypad's digits, operators, Enter and `=`, and each modifier on either side. Two of ours were
wrong and are fixed (`KeyMap`, unit tests in `KeyboardLayoutTests`):

- **Cmd** came as LeftWindows/RightWindows (311/312), GLFW's Super keys as on Windows and Linux.
  Unity's Mac player reports Command as KeyCode 310/309 (LeftCommand, which LeftApple and
  LeftMeta share); ours does now, and Event.modifiers carries Command as before. The game itself
  binds no Command key (KInputController polls Control, Alt and Shift only; its Ctrl shortcuts
  are the physical Control key on a Mac, as in the original), but TMP and uGUI text fields take
  Cmd as their shortcut modifier on macOS.
- **F13** came as KeyCode.Print: GLFW's Cocoa table names kVK_F13 Print Screen. F13 to F15 are
  now named by their virtual keys. F14 and F15 reached no key code on the runner (macOS's
  default shortcuts give them the display's brightness); F11 is the system's Show Desktop and
  was not pressed.

Printable keys now follow the active input source through GLFW's key names (UCKeyTranslate), as on
Wayland: the game's Input Manager has Use Physical Keys off, so Unity reports the layout's keys.
The runner's layout is US, where names and positions agree, so this is unmeasured beyond US.

Shift types the shifted characters; Cmd+K gives Command and K down and no character; a
modifier pressed twice in a row is a system shortcut on a Mac without a Globe key (Control twice
starts dictation), so the test presses the left and right ones far apart.

**Text.** The coordinate field of a new game's destination screen, clicked into, took a typed
coordinate; Cmd+A, Cmd+C, Right, Cmd+V doubled it through the system clipboard (TMP_InputField
takes Command on macOS); Ctrl+A selected nothing; Backspace and Return. In the colony, a building's
rename field took "Mac Box " and Option+U, U (the US layout's dead key) as "ü", saved with Return.

**Mouse and wheel.** Clicks on the intro video's close button, the menus and the Graphics
options; a click on a building selects it and a right click deselects it. One wheel line up and
two down read Input.mouseScrollDelta 0,1 and 0,-1 (the axis ±0.1) and IMGUI ScrollWheel deltas
0,-1 and 0,1, Linux's values; in the colony three lines down zoom the camera out (orthographic size
10 to 19).

**The game's keys in a colony** (early-base, after clicking away the load's mods dialog): Space
pauses and resumes, Keypad - and + slow and restore the speed, F1 opens the oxygen overlay, H
moves the camera home, Ctrl+1 keeps the camera's place and Shift+1 returns to it. Cmd+Q quits the
game through GLFW's application menu (exit code 0) in every run.

**Window modes.** The game offers Windowed and Fullscreen (FullScreenWindow) in its Graphics
options; Unity documents ExclusiveFullScreen as Windows-only (other platforms fall back to
FullScreenWindow) and MaximizedWindow on macOS as "a full-screen window with a hidden menu bar and
dock". Ours, clicked through the Graphics options (Fullscreen toggle, Apply, the confirmation's
OK), in the menu and from the colony's pause menu:

- FullScreenWindow is GLFW's monitor window: a borderless 1024x768 window at layer 25 over the
  menu bar and the Dock (not a separate Space); a 960x540 request renders at 960x540, stretched
  over it, the pointer mapped into the rendered frame. The prefs: KPlayerPrefs FullScreen 1 and
  Screenmanager Fullscreen mode 1.
- Windowed: a titled 960x568 frame (28-point title bar), Screenmanager mode 3. Windowed at
  1024x768 (the display's size) gives a 1024x649 window, as macOS keeps a window within the
  visible frame; going fullscreen again from there keeps rendering at 1024x649 stretched over the
  display (the dropdown takes the current size), as the game asks.
- Resized by dragging its edges, at 1024x640 (the largest window the visible frame holds; at
  960x540 the main menu's OPTIONS, the way to the Graphics options, is mostly below the window):
  the right edge grabbed 1 point inside the frame, the top edge 3 points outside (2 points inside
  the rounded corner, and 2 outside the right edge, went to the desktop; the bottom edge is
  behind the Dock). 1024x640 to 960x580 and back, drawn at each size, the pointer still mapped to
  1 pixel, no mouse button left down, and the game's ResolutionWidth/Height prefs follow the
  window. While macOS tracks the drag the player draws no frame and E2eDriver gets no answer:
  the main thread is in AppKit's live-resize tracking loop until the button is up (a test paced
  by the game's frames deadlocked there).
- Starts from the prefs: the second run of the menu stage started fullscreen from the first's
  prefs (no window arguments), went windowed, and the third started windowed.
- Each mode's capture is drawn (no blank frames); the windowed menu after a fullscreen round trip
  matches the first at the e2e shot level with 0.00% of pixels past 40, and no run logged a new
  signature.

First run with both jobs green: [46670007801](https://github.com/tigin-backwards/oni-moono/actions/runs/46670007801)
(the menu's input run 14 of 14 checks, its three window-mode runs 23, 8 and 5, and the colony).

Open: MaximizedWindow
as a macOS full-screen Space (ours zooms the window; the game never asks for it), and the
original player's own answers.

**The original player.** The workflow's `original` stage runs Klei's own Mac player
(`scripts/mac-original.py`'s bundle and home) through the same input and window modes, to keep its
key table as `ci/macos/keys-original.json` and hold ours to it key for key. Every job that ran it
lost its runner ("The hosted runner lost communication with the server"), 46 to 48 minutes after the
job started, with no log kept: three of this workflow's (runs 46579330271, 46595691354 and
46605654336) and both jobs of macos-original.yml's run 46584542472. A fourth (46626748783) had its
input step run 30 minutes past the step's 15-minute timeout without being stopped and was canceled;
the jobs running only ours, on the same runners, never failed this way. The stage runs by hand only
(workflow_dispatch); until it completes once, ours is held to Unity's documented key codes.

## 14. M12: sound, updates and crash reports (items 5 and 7)

### 14.1 Sound

`.github/workflows/macos-sound.yml` (run by hand, `scripts/mac-sound.py`) takes both players to the
main menu on Metal. Each runs on the original's bundle with the stripped data (as §11's captures),
with the Mac build's 55 FMOD banks laid over it with their samples (975 MB). The banks are a
private refs release of their own (`ci/game-content.json`'s macos `banks`,
`fetch-game-content.py banks`), byte-identical to the Linux build's. The game's volumes are at
their defaults (1). Runs:
[46725242459](https://github.com/tigin-backwards/oni-moono/actions/runs/46725242459) and
[46727934656](https://github.com/tigin-backwards/oni-moono/actions/runs/46727934656), both green.

**The runner has sound devices.** macos-latest comes with two output and input devices: "Apple
Virtual Sound Device" (the default, built in, 48 kHz, its input a microphone) and "Null Audio
Device" (`NullAudio.driver`), and the `ParrotAudioPlugin.driver` HAL plug-in. Neither can be
removed, so "no output device" is made by stopping the audio server: `launchctl disable` and
`bootout` of `com.apple.audio.coreaudiod` (SIP is off on the runner). With it stopped,
`system_profiler` and SwitchAudioSource list no device at all. It is started again before
BlackHole.

| Case | Original | Ours |
|---|---|---|
| The runner's own devices | main menu in 21-38 s; `KFMOD.didFmodInitializeSuccessfully`, `RuntimeManager.IsInitialized` and `HaveAllBanksLoaded` true | the same, 22-39 s |
| No audio server (no device) | main menu in 25 s; the three values true; no FMOD or audio line in its log | the same, 25 s; no FMOD error line |
| BlackHole the default output | menu music recorded: RMS -19.1 dBFS, peak -4.2 dBFS, 20 of 20 s above -60 dBFS | RMS -19.2 dBFS, peak -3.9 dBFS, 20 of 20 s above -60 dBFS |

- **No device.** With no device, neither player logs FMOD's "defaulting to no-sound mode" line
  (FMODUnity's retry after a failed `Studio::System::initialize`): FMOD's CoreAudio output
  initializes with no device, and each player plays on silently to the menu. Ours behaves as
  Klei's original does.
- **A virtual device installs.** BlackHole installs through Homebrew (`brew install --cask
  blackhole-2ch`, its HAL plug-in loaded by restarting coreaudiod), and SwitchAudioSource makes it
  the default output.
- **The capture works.** A 440 Hz tone of our own played by `afplay` was recorded from
  BlackHole's input by sox at -18.1 dBFS RMS. The microphone permission needed no TCC change: the
  runner's image grants it.
- **Sound plays.** The menu's music in both players: about -19 dBFS, never silent. The two
  per-second RMS series are the same music: ours follows the original's within a dB, offset by
  about a second of start time (run 46725242459: original -21.0, -17.6, -18.2, -23.0, -21.6,
  -16.7 …; ours -17.6, -18.1, -22.9, -21.6, -16.7 …).

The artifact keeps the report and the tone's recording; the game's audio stays on the runner.

Seen on the way: `fmod-steal-fix` logs "not applied, FMOD Studio's library was not found in the
process" on macOS. The tweak knows only the Windows and Linux FMOD binaries, so Mac FMOD runs as
shipped. Not changed here.

### 14.2 The Workshop loader updating a Mac install

The `update` job of `.github/workflows/macos-update.yml` (run by hand) builds the Mac archive
(`release.sh`, as macos-package.yml) and lays it out as two Workshop items, `2026.12.01.01` and
`2026.12.01.02` (`workshop-item.py --platforms osx-arm64`). It checks two update paths on a
made-up home with the stripped bundle in its Steam library. Run
[46735892578](https://github.com/tigin-backwards/oni-moono/actions/runs/46735892578), the job
green:

- **The loader over an older install** (`ItemInstall`, `LoaderTests.InstallsARealItem`). The older
  item is installed: `player/2026.12.01.01`, `state/current` 2026.12.01.01, the source the item.
  The entry point, started as Steam's launch option starts it, loads early-base with "playing
  version 2026.12.01.01". The newer item then has all 318 of its files quarantined (a browser
  download's attribute, the worst a copy can carry) and is installed over it. Result:
  `player/2026.12.01.01` and `player/2026.12.01.02`, `state/current` 2026.12.01.02, the source the
  newer item. The entry point (an arm64 Mach-O) is unchanged, as the native launcher picks the
  version from `state/current`. The install has 0 quarantined files, the newer player's signature
  verifies, and the next start loads early-base with "playing version 2026.12.01.02".
- **Steam's copy updated in place.** An install made from a copy of the older item, which
  `state/source` records, has that copy replaced by the newer version, as Steam updates an item.
  The next start logs "version 2026.12.01.02 installed from …/steam-item (game build 764961, its
  minimumSupportedBuild 763796)", "switching to version 2026.12.01.02" and then "playing version
  2026.12.01.02". `state/current` is 2026.12.01.02, with 0 quarantined files.

Both items carry the same build's bytes: the versioned install tells versions by their folders and
`moono.json`.

**The loader inside Klei's running Mac game.** The `loader` job of `.github/workflows/macos-package.yml`
(every push to master) lays out an item from the Mac archive (`workshop-item.py --platforms
osx-arm64`, version 2026.12.01.01) and installs it as a Local mod in the profile of Klei's own Mac
player (the bundle of §11 with the stripped bundle's data, drawn on Metal, the Steam double in
place). `scripts/mac-original.py`'s loader stages drive it through E2eDriver, with no OS input:
the dialog's buttons are clicked by synthetic input. Run [47047277935](https://github.com/tigin-backwards/oni-moono/actions/runs/47047277935), the job green:

- **The install** (`loader`). At the main menu the dialog asks "Play with Moono?". Player.log has
  `[MoonoLoader] loaded from ~/Library/Application Support/unity.Klei.Oxygen Not
  Included/mods/Local/Moono (osx-arm64)`, so Unity's Mono gives Arm64 and the loader takes
  `osx-arm64`. Install & copy launch option took about 4 s, and the log says `Moono 2026.12.01.01
  installed in ~/Library/Application Support/oni-moono/versioned; launch option copied:
  "~/Library/Application Support/oni-moono/versioned/OniMoono" -- %command%`. The entry point and
  `player/2026.12.01.01/OniMoono` are executable, `state/current` is 2026.12.01.01, and
  `state/source` is the item's folder. The install has 0 quarantined files. `pbpaste` reads the
  same line (the game's `GUIUtility.systemCopyBuffer` reaches the Mac pasteboard).
- **That install as Steam's launch option starts it** (`headless-smoke.py --launch-option`, the
  stripped bundle's game after `--`). It loads early-base and logs "playing version
  2026.12.01.01".
- **Errors** (`loader-errors`, the loader's test hook). A permission error has OK and Try again.
  Try again gives a version without this platform's files, whose details say "has no osx-arm64
  player", with OK alone. The Mods screen's Play with Moono button shows the dialog again, and
  the third install succeeds.
- **An item without `osx-arm64/`** (`loader-no-player`). No dialog, and nothing installed; the
  log says `no Moono player for osx-arm64 in this version: nothing to do`.

Not measured: the item as a Steam subscription in the Mac game (the Steam double's Workshop part,
`tools/SteamStub/ugc.s`, is x86-64 Linux only, so the item is a Local mod here; the Linux e2e
specs run the original with it as a Local mod too), and Steam's own download.

### 14.3 The crash window's Report to staging

`ONI_MOONO_CRASH_UPLOAD_URL`, the crash window's test override, took only a server on this
machine. It now also takes exactly `https://staging.onimaxxing.pages.dev/api/moono`
(`cu_staging_endpoint`; over https, with `ONI_MOONO_CRASH_UPLOAD_VERSION` standing in for the
release). A look-alike host still turns the upload off, and renders still send nowhere off this
machine; check-native-crash.sh checks both through a render's refusal. Staging is onimaxxing's
Preview build, which files into `tigin-backwards/oni-moono-crashes-staging`. No secret is needed:
the bypass cookie only lifts the rate limits, and a run sends one or two uploads.

The `crash-report` job (`scripts/mac-crash-report.py`) crashes our player on purpose
(`--test-native-crash main`, headless, the debug player with our executable). The watcher shows the
crash window, and real key presses (tools/MacInput; event posting allowed, the window frontmost)
type a note, press "Send without a GitHub account" (the private upload, then crash-report) and then
"Report on GitHub".

- **With the Mach-O core** (run
  [46735892578](https://github.com/tigin-backwards/oni-moono/actions/runs/46735892578), then
  [46750568573](https://github.com/tigin-backwards/oni-moono/actions/runs/46750568573)'s second
  step): start and the PUT succeed, and `crash-upload/finish` answers HTTP 400. The endpoints'
  zip rules take a `*.dmp` starting with `MDMP` (Windows) or `\x7fELF` (Linux) only, and the Mac
  dump is a Mach-O core (`cf fa ed fe`), "not a crash dump". **Every Mac crash zip with its dump
  fails to upload today, on production too**; the window then falls back to the zip for GitHub,
  as designed. The fix is onimaxxing's: a third signature in `functions/api/moono/_zip.ts`, with
  a test zip. It landed on onimaxxing's main as 3079e1a1fb (2026-12-01, "moono: crash-upload
  also accepts macOS Mach-O core dumps") and is deployed on production: a test zip of a `Player.log` and a Mach-O dump
  sent straight to production's start, PUT and finish got 200 on 2026-12-03 (id
  2026-12-03-a194eb73). Staging is not redeployed and still refused the dump on 2026-12-03 (run
  [47049516026](https://github.com/tigin-backwards/oni-moono/actions/runs/47049516026): HTTP 400;
  without the dump, crash ID 2026-12-03-dd2f42ec).
- **Without the dump** (the dump's box cleared, run
  [46750568573](https://github.com/tigin-backwards/oni-moono/actions/runs/46750568573), the job
  green): the upload finished as crash ID `2026-12-01-85dfcbae`. The zip holds `Player.log` alone
  (1.7 KB) and went to the staging repository's release `crashes-2026-12`. The report filed staging
  issue #3, labeled `anonymous`:
  - title "Crash: SIGSEGV (invalid memory access) in libsystem_platform.dylib";
  - signature `SIGSEGV libsystem_platform.dylib+0xAC4` (a Mac module and offset, hashed as sent);
  - details "macOS 26.7.2 (arm64) · 7 GB", the fault line with the image's UUID and path, the
    frame-pointer stack (libsystem_platform, generated code, libcoreclr, libhostpolicy,
    libhostfxr, OniMoono, dyld), the user's name hidden as `<user>`, and the note;
  - "Moono 2026.12.01.99" (the forced test release).

  Report after it opened the issue form with "Uploaded privately for Moono's maintainers (crash
  ID 2026-12-01-85dfcbae)" and no second upload. Production was not touched.

The details' "Files:" line names the crash's files on disk (the log and the dump) even when the dump
was left out of the zip. This is the same on every platform, and not changed here.

## 15. Where a frame goes on Metal (2026-12-01)

**Question.** Absolute frame rates on macos-latest mean nothing (a virtual M1, 3 CPUs, the Apple
Paravirtual GPU). What can be read there is the split of a frame's CPU time, held against our
other renderers, and anything Metal-specific that costs out of proportion.

**Method.**
- **Runner:** `.github/workflows/macos-profile.yml`, by hand. Two launches of the cycle-2,000
  Spaced Out colony (2minnow, 50 Duplicants) at 960x540, speed 3, the default tweaks,
  no-content mode, through `scripts/soak.py`:
  - One with `--frame-stats` and `ONI_RENDER_TIMING=1`, 6 minutes.
  - One profiled at 2 minutes in, with macOS's `sample` of every thread for 30 s (as root:
    the runner's user gets no task port without a prompt) and a dotnet-trace CPU sample trace
    for 45 s (converted for speedscope).
- **Metal timings:** the Metal device's frame counts now give the device thread's time by kind
  of work, as the Vulkan and Direct3D 11 devices' do. The waits are named apart: `nextDrawable`,
  and the oldest frame in flight. The counts add the MTLBuffers made a frame, and the frame
  stats' `gpu` column is each finished command buffer's GPUEndTime − GPUStartTime, which the
  paravirtual device reports. `scripts/frame-split.py` turns the frame stats lines into the
  tables below, each value the median over the 60-frame windows after the first ten.
- **Linux:** the same `soak.py` launch on this machine, under runq (`linux-perf`), on a lane's
  Xvfb with Mesa's d3d12 driver, the release build of the same commit, the DLC game and Steam
  double. Linux lanes show CPU-side direction only: WSL's GPU path makes Vulkan GPU-bound there
  (147 ms of GPU time a frame), and the Linux machine runs game code about four times faster
  than the runner.
- **Runs:**
  - Before the fix:
    [46735054254](https://github.com/tigin-backwards/oni-moono/actions/runs/46735054254).
  - After it:
    [46752393124](https://github.com/tigin-backwards/oni-moono/actions/runs/46752393124).
  - Linux: runq j0012681 (Vulkan) and j0012682 (OpenGL).

**The three renderers, same colony** (ms a frame; percentages of the sum of the main thread's
phases; device rows are the device thread's own time; Metal before the fix):

| | Metal (runner) | Vulkan (WSL) | OpenGL (WSL) |
|---|---|---|---|
| frame (sum of phases) | 238 | 174 | 20.1 |
| main: update + late (game code) | 155 (65%) | 27.6 (16%) | 11.9 (59%) |
| main: render (draw recording, culling) | 18.5 (8%) | 4.8 (3%) | 2.4 (12%) |
| main: present (waiting for the device) | 62.9 (26%) | 141 (81%) | 5.4 (27%) |
| GPU a frame | 57.3 | 155 | 14.5 |
| device thread busy | 219 | 176 | 20.0 |
| device: draws (about 1,450 a frame in each) | 24.8 | 3.0 | 3.9 |
| device: texture uploads (about 230 a frame in each) | 78.4 | 2.8 | 13.4 |
| device: mesh uploads | 102 | 0.2 | 0.2 |
| device: targets (render pass set-up) | 6.7 | 0.01 | 0.03 |
| device: present | 1.0 | 170 (GPU wait) | 2.1 |
| render passes a frame | 254 (and 219 blit passes) | 45 (4 broken by uploads) | — |
| MTLBuffers made a frame | 332 | — | — |
| main thread waits for the device frame | 66.4 | 145 | 5.6 |

The main thread's game-code share differs because the runner hits the game's limit of 200 ms of
game time a frame at 4 fps; per game second, the runner runs the same game code about four
times slower than this machine. The main-thread render phase (draw recording) is the same code
on every renderer and scales with the CPU.

**What was out of line: making buffers.** The Metal thread was busy 219 ms a frame, more than
the main thread's own work, so the main thread waited 66 ms a frame for it. The managed trace
put 48% of the thread's time in `CopyMesh` and 34% in texture `Upload`, mostly
`UploadChanged`. `sample` named the cause: 4,592 of the Metal thread's 10,877 samples (42% of
its time, about 63% of its busy time) were in `IOGPUResourceCreate`'s kernel call, under
`-[IOGPUMetalBuffer init…]`. Every mesh upload made two new MTLBuffers, and every texture upload
and GL.Begin draw made a staging buffer of its own: 332 buffers a frame. On the paravirtual
device a buffer costs about 0.3 ms. On a real Mac it is still a kernel call and a VM mapping,
likely tens of µs each, so a few ms a frame for nothing. The Vulkan device suballocates staging
and keeps a mesh's earlier buffers as spares.

**The fix** (dd882b345, "metal: reuse mesh buffers and stage uploads in shared chunks"):
- A mesh keeps one buffer for its channels and indices. An upload goes into a spare (an
  earlier buffer of the mesh that the GPU has finished with) or a new buffer with an eighth to
  grow, as VkMesh does.
- Texture uploads' texels and GL.Begin's vertices and indices go into 4 MB shared chunks.
- Command buffers carry a serial, and finished ones are taken back at each commit without
  waiting.

**Before and after on the runner** (one pair, same workflow, ms a frame):

| | before | after |
|---|---|---|
| Metal thread busy | 219 | 123 |
| mesh uploads | 102 | 32.2 |
| texture uploads | 78.4 | 27.1 |
| GL.Begin draws | 0.86 | 0.14 |
| MTLBuffers made a frame | 332 | 6.8 |
| main thread waits for the device frame | 66.4 | 22.0 |
| main: present phase | 62.9 | 18.0 |
| main: update + late | 155 | 228 |

In the profiled launch after the fix, buffer creation fell to 3% of the Metal thread's samples
(release 2%). The thread waits for work 68% of the time, and for the GPU (the oldest frame in
flight) 11%. The main thread is now the limit. Its game code ran 47% slower in this run than in
the run before (`update` and `late`, code the fix does not touch, and the runs' JIT and GC lines
differ as much). That is the runner's spread between two jobs, which is why the frame rates of
the two runs say nothing. The device rows are this change. No new log signature in either run.

**Second pass: uploads ahead of the passes, unchanged constants kept** (eeca0aa8d, "metal:
uploads ahead of the frame's passes, unchanged constants kept"):
- **Uploads.** Each texture upload used to end the open render pass: 254 render passes and 219
  blit passes a frame. Now an upload of a texture that the command buffer being encoded has not
  used yet goes into an uploads command buffer committed just before it, as
  `VkDevice.ForUpdate` does. "Used" means sampled, drawn into or read back. An upload of a texture
  already used keeps its point of the frame (OpenGL's order). Only the frame's own command buffer
  frees staging chunks and mesh spares when it finishes, never its uploads' buffer.
- **Constants and state.** A draw sets a constant block only when its bytes differ from what the
  encoder holds at that slot (`MetalBoundBytes`). The viewport and scissor are set only when they
  change.
- **Present.** Frame stats now split the Metal thread's present into the `commit`, the
  autorelease pool, the next command buffer and the picture drawn over the drawable.

Before and after on the runner (one pair: run 46752393124, the first fix's "after", against
[46761162076](https://github.com/tigin-backwards/oni-moono/actions/runs/46761162076); ms a
frame):

| | before | after |
|---|---|---|
| frame (sum of the main thread's phases) | 271 | 97.2 |
| frames in the 6 minutes | 1,147 | 3,380 |
| Metal thread busy | 123 | 15.5 |
| draws (about 1,480 a frame) | 26.0 | 7.5 |
| texture uploads | 27.1 | 5.5 |
| mesh uploads | 32.2 | 0.7 |
| targets (pass set-up) | 8.1 | 0.8 |
| present (less its waits) | 35.5 | 1.3 |
| render passes a frame | 250 | 41 |
| blit passes a frame | 214 | 1 |
| passes broken by uploads a frame | (all) | 0 |
| constant blocks set a frame | every one (about 8,400) | about 2,560 (5,830 unchanged) |
| GPU a frame | 56.3 | 31.5 |
| main thread waits for the device frame | 22.0 | 0.3 |
| main: update + late | 228 | 84.6 |

- **The present gap.** After the first fix, 25–45 ms a frame of the Metal thread's present was
  not covered by its measured waits. After this change, present is 1.3 ms. Its parts: `commit`
  0.0–0.06, the autorelease pool 0.1, the next command buffer 0.03, the picture 0.07, the
  drawable's wait 0.15. The gap went away with the 400-odd encoders a frame. It was most likely
  the driver's work for them at `commit` and the pool's release, but it was never measured
  directly: the split came with the change.
- **The main thread.** The game code ran faster in this run too (`update` and `late`, 228 →
  85 ms). The fix does not touch that code. On 3 CPUs, a Metal thread busy 123 ms a frame, most
  of it kernel calls into the hypervisor's GPU, competed with the main thread, the sim and the
  workers. The size of that effect is the runner's.
- **Where the frame goes now.** Game code is 87% of the frame, render recording 11%. The Metal
  thread is busy 16%, and the main thread does not wait for it. The split now matches the other
  renderers, with the runner's slower CPU.
- **Signatures.** No new signature in either run.

**Third pass: draw encoding** (e0ca26a6f, "metal: draws bind constants by offset into the
frame's staging"). The second pass's profile had 60% of the Metal thread's busy samples in
managed code, and the managed trace put 45% of `DrawNow` in `SetBytes`
(setVertexBytes/setFragmentBytes, about 1.4 µs each on the runner). `objc_msgSend` itself was
6.5% of the busy samples. Two strings a draw were made for the "fewer targets" message's text
(`AllocateString` under `Bind`, 20% of the draw method's samples), and the target's textures
were a HashSet asked once per sampler and walked once per draw.
- **Constants.** A changed constant block is copied into the frame's staging chunk (256-byte
  aligned, Metal's rule for `constant` buffers) and bound with `setVertexBuffer:offset:atIndex:`,
  or only `set…BufferOffset:atIndex:` when the chunk is already bound at that slot
  (`MetalBoundBuffers`). Unchanged blocks still bind nothing.
- **Messages.** The render encoder's per-draw messages go through the implementations of the
  encoder's class (`class_getMethodImplementation`, looked up again only when the class
  changes), typed, without the GC transition (`MetalEncoderCalls`).
- **The rest.** The message's text is made once per target, the target's textures are an
  array, the pipeline and depth-stencil state are kept from the last draw when its key repeats
  (as `VkPipelines.Get`), and staging chunks, mesh buffers and the constant inputs are
  untracked (§16.2: the CPU alone writes them, and they are reused only after their command
  buffers finish).

Before and after on the runner (one pair: run 46761162076, the second pass's "after", against
[46787296272](https://github.com/tigin-backwards/oni-moono/actions/runs/46787296272); ms a
frame, medians of the 60-frame windows):

| | before | after |
|---|---|---|
| draws (about 1,465 a frame) | 7.49 | 4.44 |
| a draw | 5.1 µs | 3.0 µs |
| Metal thread busy | 15.5 | 11.2 |
| texture uploads | 5.46 | 4.78 |
| main: render (draw recording) | 10.6 | 9.5 |
| main: update + late | 84.6 | 68.3 |
| GPU a frame | 31.5 | 22.1 |
| frame (sum of the main thread's phases) | 97.2 | 79.4 |
| constant blocks set a frame | 2,524 | 2,540 |

The draws row is this change; the main thread's game code and the GPU's time moved as much
between runs before (the runner's spread, §15's first pass). The after run's frame stats
launch came after two `--check-shaders` launches (below), so its libraries were in macOS's
cache: its load took 60 s against 79 s. No new log signature.

**Load and store actions** (counts in b5da36c53). The frame counts now give what a frame's
passes load into and store from tile memory, by bytes, and what could be left out. On the
runner's colony frame (medians):

| | a frame |
|---|---|
| render passes | 41 |
| attachments loaded | 73 MB |
| attachments stored | 104 MB |
| depth stores nothing read before the next clear | 15.6 MB |
| passes with a depth attachment no draw touched | 2.4 (7.3 MB loaded or cleared, and stored) |
| passes ended by a clear after draws | 0 |
| multisampled passes, multisampled textures | 0, 0 |

- **What the counts rule out.** The game makes no multisampled render texture, so §16.1's
  resolve-only store with memoryless samples has nothing to act on. No clear ends a pass after
  draws, so no pass's stores are overwritten by the next one's clear within a target.
- **What is left needs lookahead.** The 15.6 MB of depth stores never read and the 7.3 MB of
  untouched depth attachments could go (DontCare stores, memoryless depth, or no depth
  attachment), but which store is never read is known only when the texture's next pass
  starts. The device thread runs a frame's commands as closures, one after another, with no
  view of what comes; acting on what earlier frames did would not be exact. The back buffer's
  depth is one 2.6 MB of it a frame.
- **Loads.** A pass that does not clear loads, as Unity's Metal player does. Loads that a
  full-screen opaque draw then covers cannot be told from the rest without the same lookahead.
- **On the runner.** The paravirtual GPU's time a frame does not follow tile traffic, so a
  change here could not be measured there.
- **On a real Mac.** At 960x540, 23 MB of the frame's 177 MB of attachment traffic could be
  saved: a few tenths of a ms a frame at the bandwidth of an M1 (about 60 GB/s), four times
  that at 1920x1080. Not worth a command lookahead for now. §16's validate-load/store-actions
  check stays useful for any later change.

**Shader cache across launches.** `macos-profile.yml` with `shader-cache` runs two
`--check-shaders` launches before the colony (each compiles all 522 distinct MSL sources and
builds 577 pipelines):

| | first launch | second launch |
|---|---|---|
| the 522 libraries | 18.8 s | 0.1 s |
| the whole launch | 34 s | 3 s |

macOS's own shader cache keeps the compiled libraries, and evidently the pipelines, between
launches: the second launch compiles nothing. A colony launch compiles 77 libraries (34 ms
with the cache warm) and makes 70 pipelines (759 ms) by its first minute. A binary archive
(`MTLBinaryArchive`) or a disk cache of our own would save only the first launch after an
install or update, which the system cache misses too, and an archive is per device, so it
cannot ship. Not worth it. The colony's own first launch on a cold cache was 79 s to load in
run 46761162076 and its second 69 s.

**Recording: the arena's clearing** (21ba364c7, "gl: frame arena bytes are not cleared before
recording writes them"). In the second pass's managed trace, 73.5% of `GlDrawRecorder.Record`
on the main thread was `ZeroMemory` (about 7% of the main thread's samples): `FrameArena.Bytes`
cleared each draw's block bytes, and `GlUniforms.Record` then copied the material's whole block
bytes over them (or cleared them itself without a material). The arena no longer clears; a test
records over bytes the arena held and compares with a fresh recording. The code is every
renderer's, and the bytes recorded are the same. The Vulkan share was not measured: the Linux
trace (runq j0012855) stopped at once on a missing fixture in its worktree. The runner pair is
[46796827909](https://github.com/tigin-backwards/oni-moono/actions/runs/46796827909) against
46787296272.

**Runner-specific and likely real.**

| Finding | On the runner | On a real Mac |
|---|---|---|
| Buffer creation per upload (fixed, dd882b345) | 42% of the Metal thread | Likely a few ms a frame: still a kernel call each |
| Render passes broken by uploads (fixed, eeca0aa8d): 254 render and 219 blit passes a frame against Vulkan's 45, now 41 and 1 | The Metal thread's targets and present, 40 ms a frame | The largest likely gain on a real Mac. On Apple's tile-based GPUs every pass break stored and reloaded the attachments; the runner's GPU time a frame fell from 56 to 32 ms with it |
| Draw encoding: 18 µs a draw, then 5 µs (eeca0aa8d), now 3 µs (e0ca26a6f: constants by offset in a shared buffer, typed IMPs, no strings a draw), against Vulkan's 2 µs on WSL | `setVertexBytes` was inflated by the paravirtual driver | Likely about 1 µs a draw. Argument buffers for textures and samplers were not tried: 2,500 changed blocks a frame are the larger part, and textures and samplers are already bound only when they change |
| Load and store actions (counted, b5da36c53): 177 MB of attachment traffic a frame, 23 MB of it depth never read or untouched; no MSAA, no clears after draws | Not measurable: the paravirtual GPU's time does not follow tile traffic | A few tenths of a ms a frame at 960x540; exploiting it needs a lookahead over the frame's commands |
| GPU time a frame (32 ms) | Paravirtual GPU | Meaningless here |
| MSL compiled at run time | 0 ms a frame in steady state; all 522 sources 18.8 s on a cold cache, 0.1 s on the second launch | macOS's shader cache keeps libraries and pipelines between launches: a first-launch cost only, which a binary archive would not remove |
| `GlDrawRecorder.Record` clearing each draw's constant blocks (73.5% of `Record`, about 7% of the main thread; removed, 21ba364c7) | Shared code | Shared by every renderer, larger where the blocks are larger (Metal's); the Vulkan share was not measured |

## 16. What Metal and macOS change for the renderer (survey, 2026-12-01)

**Question.** What about Apple's Metal and macOS graphics stack should the Metal device account
for or take advantage of, beyond what §10 and §15 cover, and where does our code stand against
it? A survey of Apple's documentation and engine write-ups, and an audit of
`src/OniMoono.Desktop/Metal/` at c35e6211b. Nothing in the player changed. Draw encoding cost,
load and store actions, memoryless depth and shader and pipeline caching are another agent's
work in progress; they appear here where the survey adds something, and are marked
**(in progress)** in the table.

**Inputs.**
- Apple's documentation, read from its JSON endpoints (`developer.apple.com/tutorials/data/…`),
  and the Metal Feature Set Tables, edition of 2026-10-23 (it lists Apple2 to Apple11; the
  Mac2 family of Intel and AMD GPUs is no longer in it). WWDC sessions' transcripts. Sources at
  the end of the section, cited as [S1] and so on.
- Klei's Mac player, Unity 6000.3.17f1 (`Contents/Frameworks/UnityPlayer.dylib` of 764961): a
  string search for the Objective-C selectors and environment variables it names. A selector's
  name in the binary says the player can send it, not when or with what value; nothing was
  traced.
- The game's Metal programs: `ShaderSurvey dump` and `params` over all 121 shaders of the Mac
  data folder (1,379 MSL blobs, 3,781 constant buffer declarations), searched for what Metal
  treats differently.

### 16.1 Tile-based deferred rendering

**What differs.** Apple GPUs bin a pass's geometry into tiles (32 x 32 pixels without MSAA) and
shade each tile in on-chip memory. Attachments are loaded into tile memory at the pass's start
and written out at its end, so every pass boundary costs a store and a load of every attachment,
which immediate-mode GPUs (desktop Vulkan, D3D11, GL on NVIDIA and AMD) do not pay
[S29][S30][S31]. Load and store actions say which of those happen; memoryless textures live in
tile memory and are never stored [S10]. Apple GPUs also offer programmable blending (a fragment
function reads the attachment's current value, Apple2 and later) and tile shaders (Apple4 and
later) [S8]. Hidden surface removal works for opaque fragments; `discard_fragment` and blending
take a draw out of it [S30].

**Our code.**
- Passes: §15's second pass brought a colony frame from 254 render and 219 blit passes to 41
  and 1. That was the largest TBDR item.
- Load and store: every pass stores color, depth and stencil (`MetalExecute.cs:286–294`,
  `MetalResources.cs:297–310`), and a pass started again loads. The back buffer's depth
  (`MetalExecute.cs:339`) is never read after the frame. **(in progress)**
- Multisampled render textures: their sample texture is private memory and every pass ends with
  `StoreAndMultisampleResolve` (`MetalExecute.cs:288–293`, `MetalResources.cs:253`), so the
  samples are written out whole each time. The resolve alone (`MultisampleResolve`) with a
  memoryless sample texture is the TBDR form when no pass resumes the target [S31]. Whether the
  game makes multisampled render textures at all is not counted yet; the frame stats could count
  them. **(in progress, with memoryless)**
- 204 of the game's 1,379 Metal blobs `discard_fragment`, and most of a 2D frame blends: hidden
  surface removal saves little here, and programmable blending and tile shaders would mean
  rewriting Unity's programs. Not worth it.

**Intel and AMD.** None of this exists on Mac2 GPUs: no memoryless storage, no tile memory.
Memoryless textures must be gated on the device (`supportsFamily` Apple-anything, or
`hasUnifiedMemory` as a proxy [S27]) if an Intel build ever comes.

### 16.2 Memory: storage modes, uploads, hazard tracking

**What differs.** On Apple silicon CPU and GPU share memory: `Shared` buffers are read by the
GPU where the CPU wrote them, and `Private` resources are the GPU's (with lossless compression
for textures) [S11]. On Intel Macs with a discrete GPU, `Shared` resources sit in system memory
and the GPU reads them over PCIe; `Managed` keeps a CPU copy and a video-memory copy and needs
`didModifyRange` after each CPU write; it is the default for textures there [S12][S11b]. Metal
tracks hazards per resource by default; resources made `Untracked` skip that bookkeeping, and
the app synchronizes them with fences, events or barriers [S13]. Apple's guidance for ported
games: read-only resources in heaps, untracked; writable ones left to Metal [S32]. Vulkan and
D3D12 track nothing; D3D11 and GL track everything.

**Our code.**
- Textures are private, filled by blits from 4 MB shared staging chunks
  (`MetalResources.cs:187`, `:364–405`); mesh buffers and the constants buffer are shared
  (`MetalResources.cs:518`, `:129`). This is right for Apple silicon. Writing a shared texture
  with `replaceRegion` would save the blit but lose OpenGL's ordering, which the blits keep; not
  worth it.
- Every buffer and texture is tracked (no hazard tracking option anywhere). The staging chunks,
  mesh buffers and constants buffer are written by the CPU and never by the GPU, and their reuse
  already waits on command buffer serials (`MetalExecute.cs:55–64`). They can be made
  untracked (`MTLResourceHazardTrackingModeUntracked` in the options) at no risk; textures stay
  tracked, since blits write them and passes read them. The saving is CPU time per bound
  resource per encoder, not measured. Unity's player names `setHazardTrackingMode:`. Part of
  draw encoding cost. **(in progress area; coordinate)**
- Intel later: shared mesh buffers on a discrete GPU would be read across PCIe every draw. A
  mesh uploaded once and drawn for minutes should go private through a blit, or managed. Unity
  names `didModifyRange:` and `synchronizeResource:`, so it uses managed resources on Intel.

### 16.3 Formats and color

**What differs.**
- BC: every Apple7 and Apple8 Mac GPU supports BC formats, and from Apple9 every Apple GPU does
  (`supportsBCTextureCompression`) [S8][S28]. Intel and AMD Macs always did. ASTC, ETC and PVRTC
  are on Apple GPUs alone.
- Depth: `Depth24Unorm_Stencil8` is not on Apple GPUs; `Depth32Float_Stencil8` is everywhere
  [S30].
- 32-bit float textures: filtering them is a device feature (`supports32BitFloatFiltering`)
  [S28b]; the feature tables' footnote leaves Apple7 and Apple8 per device [S8].
- Color: a `CAMetalLayer`'s `colorspace` is nil by default, and nil means the content is not
  color-matched [S1]. Every Apple silicon laptop, iMac and Studio Display is a wide-gamut (P3)
  panel, so unmatched sRGB content shows over-saturated next to other windows. Vulkan and D3D11
  on Windows hand sRGB to a compositor that assumes sRGB.
- EDR: `wantsExtendedDynamicRangeContent` and an extended-range pixel format let values above
  1.0 reach XDR displays [S26][S33]. The game is SDR.

**Our code.**
- BC: native when the device says so (`MetalDevice.cs:128–129`), decoded on the CPU otherwise
  (`MetalFormats.cs:61–63`, `MetalResources.cs:343`). Correct.
- Depth: `Depth32FloatStencil8` above 16 bits, as the comment says (`MetalFormats.cs:87–90`).
  Correct.
- 32-bit float sampling: samplers take the texture's filter whatever its format
  (`MetalResources.cs:459–474`). On a device without 32-bit float filtering, a bilinear sampler
  on an R32Float, RG32Float or RGBA32Float texture is invalid use. Whether the game samples such
  a texture with a linear filter is not known; API validation (§16.8) would say. The fix is a
  nearest sampler for those formats when the device lacks the feature. Unity names
  `supports32BitFloatFiltering`.
- sRGB render textures map to UNORM (`MetalFormats.cs:68`), as on Direct3D 11. The game draws
  in gamma space, so this matches.
- Packed 16-bit formats are widened to RGBA8 (`MetalFormats.cs:36`, `:81`): needed for Intel
  and AMD, a little memory on Apple GPUs. Fine.
- **The layer has no color space** (`MetalPresent.cs:113–122` sets device, pixel format,
  contents scale and drawable size, nothing else), so on a P3 display ours shows the game's sRGB
  colors unmatched. Unity's player names `setColorspace:` and `kCGColorSpaceSRGB` (and
  `kCGColorSpaceExtendedLinearSRGB`, for its HDR output). Setting the layer's color space to
  sRGB is a few lines and makes the colors the original's. The runner's virtual display cannot
  show the difference; it needs a Mac with a P3 screen, or a capture through the window server.
- EDR and wide gamut output: no use for this game. Not recommended.

### 16.4 Presentation and pacing

**What differs from DXGI and Vulkan swap chains.**
- `nextDrawable` blocks until one of the layer's drawables is free, up to one second, then
  returns nil (`allowsNextDrawableTimeout`, default on) [S2]. The pool holds 3 drawables by
  default, 2 at the least (`maximumDrawableCount`) [S3]. `displaySyncEnabled` is the Mac's
  vsync switch [S4].
- **Occluded windows.** When a window is fully covered, drawables presented while it was visible
  wait for a vsync that does not come, and `nextDrawable` hangs for its full second. wgpu skips
  acquiring a drawable while the window's `occlusionState` lacks the visible bit, after the
  window has been visible once [S40]; Dolphin's Vulkan (MoltenVK) backend dropped to single-digit
  frame rates when covered [S41]; Apple's D3DMetal hangs on present in the same case [S42].
  GLFW tracks the occlusion state but uses it just to sleep in place of NSGL's swap interval
  [S43].
- App Nap throttles timers of a process whose windows are hidden, unless the process holds an
  activity (`beginActivityWithOptions:`) [S44]. Unity's player names
  `beginActivityWithOptions:`.
- Pacing: `presentDrawable:afterMinimumDuration:` holds a present until the previous drawable
  has been on screen for a duration, which caps a 120 Hz ProMotion display at 60 without a
  sleep [S23]. `CAMetalDisplayLink` (macOS 14) calls the app when it should render a frame, with
  a preferred frame rate range and latency [S22]. Unity's player names `CAMetalDisplayLink`,
  `setPreferredFrameLatency:` and the environment variable `UNITY_USE_METAL_DISPLAY_LINK`, which
  suggests it is opt-in there.
- `presentsWithTransaction` presents in step with a Core Animation transaction (resizing without
  a stretched frame) at the cost of waiting until the command buffer is scheduled [S5]. Unity
  names it.
- Changing `drawableSize` can make the next `nextDrawable` take about a second [S45].
- Low Power Mode (macOS 12) reduces CPU and GPU performance and posts
  `NSProcessInfoPowerStateDidChange` [S24]; the thermal state posts
  `NSProcessInfoThermalStateDidChange`. Unity names neither.
- **Full screen and direct-to-display.** An opaque `CAMetalLayer` with RGB content, in a window in
  macOS's full-screen mode (`toggleFullScreen:`, a separate Space), on Apple silicon, goes
  direct-to-display in most cases: the display hardware scans the drawable out and scales it
  when its size differs, with no compositing pass [S6]. Apple's sample sets `opaque = YES` for
  this. A drawable smaller than the screen is scaled by the display hardware at no cost
  [S6]. Unity names `setOpaque:` and `toggleFullScreen:`.

**Our code.**
- `nextDrawable` is called late, at present, on the device thread (`MetalPresent.cs:206`); a
  nil drawable skips the picture and the frame still commits (`:208`). Good. Two frames in
  flight (`MetalExecute.cs:79`) and the default 3 drawables: fine; 2 drawables would cut a frame
  of latency with vsync on and risk stalls, not worth it now.
- `displaySyncEnabled` follows the swap interval (`MetalPresent.cs:169–174`). Good.
- **No occlusion check: likely a real bug on a real Mac.** A colony left running behind another
  window (common for this game) would wait up to a second in `nextDrawable` each frame. The game
  caps a frame's game time at 200 ms, so the colony would run at about a fifth of its speed while
  covered. The runner has never covered the window, so §13 never saw it. The fix is wgpu's: read
  the window's `occlusionState` at present (one message), skip the drawable while it is not
  visible after having been visible once, and pace those frames as DXGI's occluded presents are
  paced (`DxgiSwapChain.cs:391–415`, `FramePacing.UnpacedPresent`). With it, hold an activity
  against App Nap (`NSActivityUserInitiatedAllowingIdleSystemSleep`) while the game runs, as
  Unity's player appears to. A runner test can cover the window (TextEdit in front, or minimize)
  and assert frames keep their pace.
- **The layer is not opaque** (no `setOpaque:` in `MetalPresent.cs:113–122`). Ours writes
  alpha 1 (`:86`), so it looks right, but the compositor must still treat the layer as
  translucent, which rules out direct-to-display. One line.
- Full screen is GLFW's monitor window, a borderless window above the menu bar, not a full-screen
  Space (§13). Apple ties direct-to-display and, by forum reports, Game Mode to the full-screen
  mode [S6][S19c]. Moving FullScreenWindow to `toggleFullScreen:` is a GLFW-side change (GLFW
  has no such mode) with input and window-state tests to redo; worth it after the opaque layer,
  measured with the Metal HUD's direct or composited indicator (§16.8).
- The picture is drawn into the drawable by a separate pass every frame
  (`MetalPresent.cs:203–226`): the screen texture stretched over a drawable the window's size.
  When the sizes match this is a full-screen copy; when the game renders smaller, the display hardware could do the
  scaling for free with `drawableSize` set to the rendering size [S6]. The copy is what lets a
  frame that drew nothing show the last one (`GlPresenter.Choose`), so dropping it needs care.
  Small on GPU time (one textured triangle), worth it mainly on 5K and XDR displays.
- Contents scale is set once, at the layer's creation (`MetalPresent.cs:117`). GLFW updates the
  scale of the layer it made itself when the window moves to a screen of another backing scale,
  but ours is not GLFW's (`window->ns.layer` stays nil) [S43]. The drawable size does follow the
  framebuffer (`MetalPresent.cs:190–195`), and the default contents gravity stretches it over
  the layer, so the picture stays right; a stale scale costs a resample. Set the scale again on
  GLFW's content-scale event (`GlfwPlatform.cs:306` already handles it).
- Pacing on ProMotion: with vsync 1, ours presents at the display's 120 Hz, as Unity does with
  `vSyncCount` 1. A 60 fps cap through `presentDrawable:afterMinimumDuration:` and a lower cap
  in Low Power Mode would save battery on laptops; the game's frame-rate options decide
  whether players want it. Low priority until someone plays on a Mac.

### 16.5 Retina

**What differs.** AppKit sizes windows in points; a Retina screen has 2 pixels a point. GLFW
gives a framebuffer in pixels when `GLFW_SCALE_FRAMEBUFFER` (formerly `COCOA_RETINA_FRAMEBUFFER`)
is on, its default [S43]. Apple's game-window guide lets the drawable be any size, the
compositor scaling it, and suggests UI at the backing size and the 3D scene at a lower one [S6].
Unity has a "Mac Retina Support" player setting [S46]; which way Klei's build has it, and what
`Screen.width` then reports, is not readable from the build (the player settings carry no type
tree).

**Our code.** Measured on a rented Mac with a 2x virtual display (§19.7): Klei's player keeps the
game's sizes in pixels (a 960x540 window is 480x270 points and renders 960x540) and reports the
display in pixels. Ours did the opposite (a 960x540 request rendered 1920x1080) and now does as
the original.

### 16.6 Shaders

**What differs.**
- MSL source is compiled by the OS at run time (`newLibraryWithSource`), and pipelines are
  compiled again for the GPU. The system keeps a shader cache across launches that speeds up
  making pipelines that were made before [S34]; `MTLBinaryArchive` gives an app explicit control
  of that cache (macOS 11) [S15][S35].
- `MTLCompileOptions.fastMathEnabled` is on by default and allows optimizations that break IEEE
  754 [S14]; macOS 15 replaced it with `mathMode` and `mathFloatingPointFunctions`, with the
  same default [S14b]. GLSL compilers and D3D's FXC make other choices, so the last bits of a
  result can differ between our renderers anyway.
- Position invariance must be asked for (`preserveInvariance`): without it, two pipelines that
  compute the same position can differ, which breaks depth-equal passes [S30].
- Function constants specialize a library's functions when a pipeline is made, in place of
  preprocessor variants [S35].

**Our code and the game's programs.**
- `preserveInvariance` is on (`MetalPrograms.cs:353–356`), as Unity's player does (it names
  `setPreserveInvariance:`). Good.
- Fast math is left at its default (on). Unity's player names `setFastMathEnabled:`, so it sets
  the option to something, possibly off. Which one decides how close ours can come to Klei's
  pictures in the last bits; a disassembly of the call site, or our device scenes run both ways
  against the original's captures, would tell. Low priority: §10's comparisons pass at the e2e
  `shot` level.
- Function constants: Unity's two (`rp_output_remap_mask`, `has_base_vertex_instance`) are
  fixed per program; variants come from keywords, already compiled per variant. Nothing to gain.
- Half precision: no game blob uses `half` (0 of 1,379): Unity's compiler emitted `float`
  everywhere for these shaders. Using half would mean rewriting Unity's programs; not ours to
  change.
- Compile cost: 0 ms a frame in steady state (§15). What a second launch costs is unmeasured.
  Unity's player names `newLibraryWithData` but not `newBinaryArchiveWithDescriptor`. A cheap
  measurement first: two `--check-shaders --renderer metal` runs in one runner job, comparing
  `MetalPrograms.CompileTicks`; if the second is not much cheaper, the system cache does not
  cover source compiles and an archive is worth it. **(in progress: shader and pipeline
  caching)**

### 16.7 Encoding models

**What Metal has.** Argument buffers (tier 2 on every Apple silicon Mac) put a draw's textures,
samplers and buffers in one buffer bound once [S8][S36]. Indirect command buffers record draws
once and replay them, from the CPU or the GPU [S37]. Parallel render encoders split one pass
across threads. Command buffers themselves are one-shot: there is no reusable secondary command
buffer as in Vulkan; an ICB is the reuse mechanism.

**Fit for this renderer.** The game's draws change textures, samplers and constants nearly every
draw, and the recorder already skips unchanged state (§15's second pass). §15 estimates 1–2 µs a
draw on a real Mac, about 2–3 ms for 1,450 draws on the device thread, which runs in parallel
with the main thread and is no longer waited for.
- Argument buffers: the next step if encoding cost matters, per §15. **(in progress: draw
  encoding cost)**
- ICBs: draws would have to be the same frame to frame; the game re-records everything each
  frame. No.
- Parallel render encoders: 41 passes, most small, one device thread with spare time. No.
- Encoding limits checked against the game's programs: the most constant data a program binds
  is 1,088 bytes (`Hidden/Internal-Loading`'s `UnityStereoGlobals`), under `setVertexBytes`'s
  4 KB [S7][S8]; the highest texture slot is 15 and sampler slot 15, within 16 samplers a stage;
  no program declares an inline `constexpr` sampler, which would count toward the 16 [S8].

### 16.8 Validation, capture and the runner

**What Apple offers without Xcode** (environment variables, macOS 14 and later for capture):
- API validation: `MTL_DEBUG_LAYER=1`, with `MTL_DEBUG_LAYER_ERROR_MODE` and
  `MTL_DEBUG_LAYER_WARNING_MODE` choosing what an error does.
  `MTL_DEBUG_LAYER_VALIDATE_LOAD_ACTIONS=1` turns `DontCare` loads into a fuchsia clear and `MTL_DEBUG_LAYER_VALIDATE_STORE_ACTIONS=1`
  writes a red and white checkerboard where a store was `DontCare`, which makes a wrong
  load or store action visible in a picture [S16].
- Shader validation: `MTL_SHADER_VALIDATION=1` (out-of-bounds access, NaN and infinity checks,
  texture usage), reporting to stderr with `MTL_SHADER_VALIDATION_REPORT_TO_STDERR=1` [S16b].
- The Metal Performance HUD: `MTL_HUD_ENABLED=1`, and `MTL_HUD_LOG_ENABLED=1` to log its numbers
  once a second. The HUD shows whether presentation is direct or composited and whether Game
  Mode is on [S17].
- GPU capture: `MTL_CAPTURE_ENABLED=1` and `MTLCaptureManager` with a `.gputrace` destination
  write a replayable trace of chosen command buffers [S18]. Replaying needs Xcode on a Mac.

None of these was used by our workflows at the survey; §16.14 says what runs now.

**Proposed CI additions** (`.github/workflows/macos.yml`, the `metal-device` job; each a step or
an environment line):
1. `MTL_DEBUG_LAYER=1` on `--check-shaders --renderer metal` and `--device-scenes`, the run
   failing on any `-[MTLDebug…]` validation message in stderr. It catches invalid API use
   (sampler-format mismatches such as §16.3's float filtering, wrong usage flags, setBytes
   sizes) on every push. The paravirtual device may not support every check; to try first.
2. The same with `MTL_DEBUG_LAYER_VALIDATE_LOAD_ACTIONS=1` and `…_STORE_ACTIONS=1` on
   `scripts/render-smoke.py`: with these set, any load or store action made `DontCare` that a
   later pass still needed shows up as fuchsia or a checkerboard, and the existing comparison
   against the OpenGL captures fails. This is the check the load and store work needs.
3. `MTL_SHADER_VALIDATION=1` on `--device-scenes`, if the paravirtual device runs it.
4. The shader cache measurement of §16.6 in `macos-profile.yml`.
5. `MTL_HUD_LOG_ENABLED=1` in `macos-profile.yml`, reading back from the unified log whether
   frames are composited and the HUD's frame times; and an occlusion step (§16.4).
6. A capture switch (`ONI_METAL_CAPTURE=FRAME`, `MTL_CAPTURE_ENABLED=1`) writing one frame's
   `.gputrace` as an artifact. Without a Mac in the loop nobody can open it, so last.

### 16.9 MetalFX

**What it is.** Spatial and temporal upscalers (macOS 13); the temporal one needs depth and
motion vectors, the spatial one a color texture [S21][S38].

**Fit.** The game is 2D, draws text and sharp tile edges, and its GPU work is light; an upscaler
would blur the UI and save little. Where a low-power Mac struggles at a 5K backing size, rendering
at a lower drawable size and letting the display hardware scale it (§16.4) costs nothing and
keeps the code simple. Not recommended.

### 16.10 Game Mode and the app bundle

**What it is.** Game Mode (macOS 14) gives a full-screen game priority on the CPU and GPU, lowers
background work. The system
decides a process is a game from its bundle: `LSApplicationCategoryType` set to
`public.app-category.games`, and on macOS 26 `LSSupportsGameMode` (without it, "Game Mode might
not turn on") [S19][S19b][S19c]. It turns on when the game is in full-screen mode; it cannot be
asked for from code [S19c]. A child process does not inherit its launcher's keys (FB18026957)
[S19d].

**Klei's build** has `LSApplicationCategoryType` `public.app-category.games` in its Info.plist and
no `LSSupportsGameMode`.

**Ours** ships `player/OniMoono` as a bare executable (§6): no bundle, so no Info.plist, so no
Game Mode, whatever the window does. Two ways: a minimal `OniMoono.app` around the host (the
setup script and Steam's launch option would start it), or an `__info_plist` section linked into
the native host (`-sectcreate __TEXT __info_plist`), which macOS reads for unbundled tools;
whether Game Mode honors an embedded plist is unverified. Either way Game Mode also wants the
full-screen Space of §16.4. Worth doing together with that item; medium effort, and the HUD
(§16.8) can tell whether it took. **Done (§19.9):** the embedded plist is not enough; the player
hands over to `player/OniMoono.app`, and Game Mode turns on as for Klei's player. **Measured (§19.9):** the embedded plist does not do it
(gamepolicyd never takes the bare executable for a game); the bundle does, launched directly or
through a symbolic link to its executable, and ours' fullscreen is now a Space.

### 16.11 Intel Macs

Our build is arm64 (BRUTAL's natives have no osx-x64, §0), so this is for later. What would change:
- Storage: shared buffers on discrete GPUs (§16.2); managed or private mesh buffers.
- No memoryless, no tile memory, no programmable blending (§16.1); BC, Depth32Float_Stencil8
  and the formats above are fine; packed 16-bit formats are missing on some, which our widening
  already covers.
- GPU choice: on a MacBook Pro with two GPUs, `MTLCreateSystemDefaultDevice` gives the discrete
  one and switches the machine to it. `NSSupportsAutomaticGraphicsSwitching` governs OpenGL apps
  [S20]; a Metal app picks a device with `MTLCopyAllDevices` and `isLowPower` [S25]. For this
  game the integrated GPU would do and save battery. Unity names `MTLCopyAllDevices`,
  `isLowPower` and `isRemovable` (eGPUs).
- The feature tables no longer list Mac2 [S8]; Apple's Metal 4 needs Apple7.

### 16.12 Conventions and gotchas from GL and Vulkan, audited

| Gotcha | Metal | Ours |
|---|---|---|
| NDC depth | 0..1, as D3D and Vulkan | Reversed Z, viewport depth 0..1 (`MetalExecute.cs:457–464`), clears at 1 − value (`:296`). Correct. |
| Texture origin, viewport and scissor Y | Top left [S30] | D3D11's conventions, rectangles turned over in the back buffer and screen-rows targets (`MetalExecute.cs:455–496`). Correct, and verified by §10's scenes. |
| Winding | Set per encoder | Flipped with the target (`MetalExecute.cs:705–712`). Correct. |
| Depth bias | `setDepthBias` in units of the format's resolution | Negated for reversed Z (`MetalExecute.cs:713–718`), as Direct3D 11's. Not exercised by a scene. |
| Point size | A point list needs `[[point_size]]` from the vertex function, or the size is undefined [S9]; at most 511 [S8] | `MeshTopology.Points` maps to `PrimitivePoint` (`MetalExecute.cs:635–642`) and no game program writes `point_size` (0 of 1,379). A points mesh would draw at an undefined size. Unused by the game as far as known; log it once when it happens. |
| Line width | Always 1 pixel; no wide lines | Lines and line strips drawn 1 pixel wide (`MetalExecute.cs:598–605`), as core-profile GL and D3D11. Matches. |
| Triangle fans | Not supported | Unity has no fan topology; quads (meshes and GL.Begin) become two triangles (`GlMeshes.cs:407–414`, `MetalDevice.cs:322–332`). Nothing to do. |
| Primitive restart | Always on for indexed strips (0xFFFF or 0xFFFFFFFF) | Indices are 32-bit (`MetalExecute.cs:562`), and Unity's 16-bit indices widened never reach 0xFFFFFFFF. No accidental restart. |
| Clip distances | `[[clip_distance]]` | No game program declares one. |
| Samplers | 16 a stage, inline samplers counted [S8]; no LOD bias in the sampler | Highest slot 15, no inline samplers; the bias is dropped (`MetalResources.cs:449–451`). Matches the limits; a mip bias the game sets would be lost (Unity's Metal path has the same constraint; not checked). |
| Buffer slots | 31 a stage [S8] | Programs 0–5, constants 18, vertex channels 19–30 (`MetalExecute.cs:27–29`). Within the limit; a mod shader binding constants at 18 or above would collide, and `MakePipeline` would fail and log. |
| `setVertexBytes` size | Under 4 KB [S7][S8] | Every constant block goes through `setVertexBytes` or `setFragmentBytes` with no size check (`MetalExecute.cs:731–733`, `MetalDevice.cs:86–87`). The game's largest is 1,088 bytes, so this holds today; a mod shader with a larger buffer (instancing arrays) would be invalid use. Route blocks over 4,096 bytes through a staging chunk and `setVertexBuffer`. |
| 32-bit float filtering | Per device [S28b] | Not checked (§16.3). |
| Depth24Stencil8 | Not on Apple GPUs | Not used (`MetalFormats.cs:90`). |

### 16.13 Ranked recommendations

Value is for players on Apple silicon Macs; effort is rough. "(in progress)" marks items within
the other agent's work.

| # | Recommendation | Why | Value | Effort |
|---|---|---|---|---|
| 1 | **Done (§16.14).** Skip `nextDrawable` while the window is occluded (after it was visible once), pace those frames as DXGI's occluded ones; hold an App Nap activity | A covered window waits up to 1 s a frame in `nextDrawable` [S2][S40]: the colony would run at about a fifth of its speed. A runner step can test it | High | Low |
| 2 | **Done (§16.14).** Layer: `opaque = YES`, `colorspace` sRGB, contents scale on scale changes | Colors unmatched on every P3 Mac display [S1]; a translucent layer cannot go direct-to-display [S6]. Unity sets the first two | High | Low |
| 3 | **Done (§16.14); store validation left out, the runner ignores it.** API validation on the runner: `MTL_DEBUG_LAYER=1` on the shader check and device scenes; load and store validation on the render smoke | Catches invalid use on every push; makes wrong load and store actions visible in the comparison the load and store work relies on [S16] | High | Low |
| 4 | Load and store actions, memoryless depth and MSAA (`MultisampleResolve` with memoryless samples) | Bandwidth on TBDR [S30][S31]. Gate memoryless on an Apple-family GPU | High | Medium — **(in progress)** |
| 5 | **Done (§19.9): `player/OniMoono.app`, Game Mode on in a full-screen Space.** Game Mode: an app bundle or embedded Info.plist with `LSApplicationCategoryType` games and `LSSupportsGameMode`; full screen as a macOS full-screen Space | No bundle today, so no Game Mode; GLFW's monitor window is not full-screen mode, which direct-to-display and Game Mode expect [S6][S19] | Medium | Medium |
| 6 | Measure the second launch's MSL compile time on the runner; a binary archive if the system cache does not cover it | First-launch and every-launch stalls; unmeasured (§15) [S34][S15] | Medium | Low to measure — **(in progress: caching)** |
| 7 | Untracked hazard tracking for staging chunks, mesh buffers and the constants buffer | CPU cost per bound resource; our serials already order their reuse [S13][S32] | Low to medium | Low — **(coordinate with draw encoding)** |
| 8 | **Done (§16.14).** Nearest samplers for 32-bit float formats where `supports32BitFloatFiltering` is false | Invalid use otherwise; validation (#3) tells whether the game hits it [S28b] | Low to medium | Low |
| 9 | **Done by the draw encoding work (§16.14).** `setBytes` guard: constant blocks over 4 KB through a staging chunk | Correct for mod shaders; the game's largest block is 1,088 bytes [S7] | Low | Low |
| 10 | **Done (§19.7): pixels, as the original.** Retina: decide window sizing in points or pixels against Klei's player on a HiDPI display | Up to 4x the pixels, and `Screen.width` as the original reports it (§13) | Medium | Medium (needs HiDPI) |
| 11 | Present by setting the drawable to the rendering size and letting the display scale it; skip the copy pass when sizes match | One full-screen pass a frame, larger on 5K and XDR displays [S6] | Low | Medium |
| 12 | Frame pacing: a 60 Hz cap via `presentDrawable:afterMinimumDuration:` on ProMotion; lower caps in Low Power Mode | Battery on laptops [S23][S24] | Low | Low |
| 13 | Fast math: find Unity's setting, match it | Last-bit parity with the original [S14] | Low | Low to medium |
| 14 | GPU capture switch writing a `.gputrace` artifact; HUD logging in the profile workflow | Debugging, once someone has a Mac [S17][S18] | Low | Low |
| 15 | Argument buffers | Draw encoding if it ever matters again (§15) [S36] | Low now | High — **(in progress area)** |
| — | Not recommended: MetalFX, EDR or P3 output, ICBs, parallel render encoders, programmable blending or tile shaders, half precision | §16.1, §16.3, §16.6, §16.7, §16.9 | — | — |

**Possible bugs in our code, for the owners to confirm** (each settled in §16.14):
- No occlusion handling in present (`MetalPresent.cs:203–208`): a covered window likely stalls
  each frame for up to a second on a real Mac. Not seen on the runner, never tested. *Fixed.*
- The `CAMetalLayer` keeps a nil color space and is not opaque (`MetalPresent.cs:113–122`):
  colors differ from Klei's player on P3 displays. *Fixed.*
- Constant blocks go through `setVertexBytes`/`setFragmentBytes` with no 4 KB check
  (`MetalExecute.cs:731–733`); safe for the game, not for any shader a mod brings. *Gone: blocks
  are bound from staging by offset now.*
- Linear samplers on 32-bit float textures are not checked against
  `supports32BitFloatFiltering` (`MetalResources.cs:459–474`). *Fixed.*
- Points draw at an undefined size (`MetalExecute.cs:639`); no game program writes
  `point_size`. *Not reached: the game draws no points.*
- The layer's contents scale is not updated when the window changes screens
  (`MetalPresent.cs:117`). *Fixed.*

### 16.14 The presentation fixes on the runner (2026-12-01 and 02)

What §16.13's presentation and correctness items became, and what the runner showed. Commits:
988512a9e (the Info.plist), 85d13bfcd and 73bf551db (occlusion, the layer), 367e452e0 (float
filtering), 478e8a8df and e69fac9f6 (validation in CI), 16859b259 (the occlusion stage aimed at
the game's process).

**Covered windows** (`MetalWindow.cs`, `MetalOcclusion`):
- The main thread reads the window's `occlusionState` at each present (AppKit's thread) and hands
  it to the device thread with the frame. Once the window has been visible, a frame whose state
  lacks `NSWindowOcclusionStateVisible` asks for no drawable: it is drawn and committed, and
  nothing is shown. With vsync it sleeps to a 60 Hz period after the last such frame; without,
  not at all. FramePacing gets an unpaced present, as DXGI's occluded presents give it.
- An `NSProcessInfo` activity (`NSActivityUserInitiatedAllowingIdleSystemSleep`) is held from the
  layer's creation to shutdown, against App Nap.
- Frame stats name the covered frames and their sleep apart (`covered … (N frames)` in the
  waits). `ONI_METAL_NO_OCCLUSION=1` turns the skipping off, to measure the old way.
- **Runner check**: `scripts/macos-input.py occlusion` in `macos-input.yml`. The main menu at
  960x540; `tools/MacInput cover` puts an opaque borderless window of its own over every screen
  (above normal windows, without the focus); `uncover` takes it away. E2eDriver reads the
  device's counters. Run
  [46818797840](https://github.com/tigin-backwards/oni-moono/actions/runs/46818797840):

  | | visible | covered | uncovered |
  |---|---|---|---|
  | frames a second | 60.0 | 37.7 | 59.2 |
  | `nextDrawable` calls | 369 | 0 | 363 |
  | frames without a drawable | 0 | 384 | 0 |

  The log says "the window is covered or minimized" and "visible again". The capture after
  uncovering is drawn. The first run (46794993811, GLFW's sleep to the clock's next tick) gave
  34 fps covered against 59 visible, so the pacing's form was not the cause. What holds covered
  frames under 60 was not found; a sleep longer than asked (timer coalescing for a covered
  window's process) is the likely suspect, unmeasured. Game time follows the wall clock, so the
  colony's speed does not change.
- **The stall itself does not happen on the runner.** With the skipping off, the covered window
  ran 108 fps, its drawables handed out at once: the virtual display does not hold them back as
  a real display does for a covered window (§16.4's reports, [S40]–[S42]). The fix is checked to
  skip `nextDrawable` and keep frames going; that it removes a stall needs a real Mac.

**The covering frame on a real Mac** (§19.8): the frame that covers the window can still be
handed over with the window visible, and its `nextDrawable` then took the layer's full second on
an M2. Since a64dcea2f drawables are fetched on a thread of their own and the device thread waits
at most 100 ms for one (`MetalDrawableFetch`); a frame whose drawable is late goes without a
picture and the drawable is the next frame's. On the M2: the fetch took 1,028 ms, the device
waited 100 ms. The occlusion stage checks the device thread never waits more than 150 ms.

**The layer**: opaque, color space sRGB (`kCGColorSpaceSRGB` from CoreGraphics), contents scale
set again when GLFW's content scale changes (read on the main thread at each present). The device
scenes still match OpenGL's (14 of 14 at 0 differing pixels) and the render smoke's captures are
within tolerance (menu 0.41%, colony 0.01%, late 0%). The runner's virtual display cannot show
the color space's effect (§16.3).

**Correctness guards:**
- 32-bit float filtering: `supports32BitFloatFiltering` is read at start-up (in the start-up
  line). Without it a sampler on R32Float, RG32Float or RGBA32Float gets the nearest filter, the
  default sampler of such a texture too (`MetalFormats.Filter`). Unity samples RGBAFloat
  textures nearest where the GPU cannot filter them (Unity issue 755344, closed "By Design").
  The runner's paravirtual device filters them, and validation found no invalid sampler.
- Constant blocks over 4 KB: the draw encoding work (e0ca26a6f, "draws bind constants by offset
  into the frame's staging") binds every block from staging with `setVertexBuffer`/
  `setFragmentBuffer`, so no block goes through `setVertexBytes` any more. A guard of ours
  routing larger blocks to a buffer was dropped in the rebase as no longer needed.
- Points: the game draws none. Its one points mesh is `Klei.MeshCreator.MakePlane`, which nothing
  calls (U60-764961); no `DrawProcedural` anywhere. No point size is set.

**Validation in CI** (`macos.yml`, the `metal-device` job):
- `MTL_DEBUG_LAYER=1` with `MTL_DEBUG_LAYER_ERROR_MODE=nslog` (errors logged, so one run lists
  them all) on the shader check, the device scenes and the render smoke.
  `scripts/metal-validation.py` fails the step on any `-[MTLDebug…] failed assertion`, and when
  no output says "Metal API Validation Enabled". Result: on in every launch, **0 errors and 0
  warnings** across the 1,379-blob shader check, the device scenes and the three render-smoke
  launches (menu, colony, late colony).
- Load and store action validation, measured with `tools/MetalProbe` (a 16x16 texture cleared
  to dark green, then loaded as `DontCare`, then cleared and stored as `DontCare`), run
  46808929085:
  - Load validation works: the `DontCare` load came back fuchsia (255, 0, 255) on all 256 texels.
    `MTL_DEBUG_LAYER_VALIDATE_LOAD_ACTIONS=1` is on the render smoke.
  - Store validation does nothing on the paravirtual device: the `DontCare` store left the
    texture as it was (fuchsia), no checkerboard. `MTL_DEBUG_LAYER_VALIDATE_STORE_ACTIONS` is left
    out of the render smoke; the probe step keeps measuring it.

**Game Mode and the Info.plist:**
- `src/OniMoono.NativeHost/Info-mac.plist` is linked into the player's executable
  (`-sectcreate __TEXT __info_plist`; `build-native-host-mac.sh` checks the section): a bundle
  identifier (`io.github.tigin-backwards.OniMoono`, a placeholder until packaging decides),
  `LSApplicationCategoryType` `public.app-category.games` and `LSSupportsGameMode`.
- CFBundle reads it: `NSBundle.mainBundle`'s identifier in the player is the plist's (logged at
  the layer's creation, checked by the occlusion stage).
- **Launch Services does not.** `NSRunningApplication` gives the process no bundle identifier,
  and `lsappinfo info -long` lists no `CFBundleIdentifier` and no application category: the
  process is registered as a bare executable (`CFBundlePackageType` "????"). Game Mode decides
  from Launch Services' record, so an embedded plist will very likely not turn it on. Whether it
  does needs a real Mac in full screen (the HUD shows it, §16.8); unverified.
- **What an app bundle would add** (not built; packaging is the user's decision):
  `OniMoono.app/Contents/{Info.plist, MacOS/OniMoono, Frameworks or MacOS/ for the .NET files}`.
  Launch Services registers a bundle's Info.plist, so the category and `LSSupportsGameMode`
  would count, as would `NSHighResolutionCapable`, `LSMinimumSystemVersion` (dyld's refusal
  replaced by the Finder's message), a Dock icon and name of our own, and a stable identity
  for TCC prompts and the user defaults domain. It needs the setup script and Steam's launch
  option to start the bundle (or its executable inside it: a child process does not inherit its
  launcher's keys, [S19d]), the native host's crash watcher and update paths to find their
  files inside it, and a signature over the whole bundle. Game Mode also wants the full-screen
  Space of §16.4, which GLFW's monitor window is not.

### 16.15 Sources

Apple documentation:
- [S1] [CAMetalLayer.colorspace](https://developer.apple.com/documentation/quartzcore/cametallayer/colorspace)
- [S2] [CAMetalLayer.nextDrawable()](https://developer.apple.com/documentation/quartzcore/cametallayer/nextdrawable()), [allowsNextDrawableTimeout](https://developer.apple.com/documentation/quartzcore/cametallayer/allowsnextdrawabletimeout)
- [S3] [CAMetalLayer.maximumDrawableCount](https://developer.apple.com/documentation/quartzcore/cametallayer/maximumdrawablecount)
- [S4] [CAMetalLayer.displaySyncEnabled](https://developer.apple.com/documentation/quartzcore/cametallayer/displaysyncenabled)
- [S5] [CAMetalLayer.presentsWithTransaction](https://developer.apple.com/documentation/quartzcore/cametallayer/presentswithtransaction)
- [S6] [Managing your game window for Metal in macOS](https://developer.apple.com/documentation/metal/managing-your-game-window-for-metal-in-macos)
- [S7] [setVertexBytes(_:length:index:)](https://developer.apple.com/documentation/metal/mtlrendercommandencoder/setvertexbytes(_:length:index:))
- [S8] [Metal Feature Set Tables](https://developer.apple.com/metal/Metal-Feature-Set-Tables.pdf), edition of 2026-10-23
- [S9] [MTLPrimitiveType.point](https://developer.apple.com/documentation/metal/mtlprimitivetype/point)
- [S10] [MTLStorageMode.memoryless](https://developer.apple.com/documentation/metal/mtlstoragemode/memoryless)
- [S11] [Choosing a resource storage mode for Apple GPUs](https://developer.apple.com/documentation/metal/choosing-a-resource-storage-mode-for-apple-gpus); [S11b] [for Intel and AMD GPUs](https://developer.apple.com/documentation/metal/choosing-a-resource-storage-mode-for-intel-and-amd-gpus)
- [S12] [MTLStorageMode.managed](https://developer.apple.com/documentation/metal/mtlstoragemode/managed)
- [S13] [MTLHazardTrackingMode.untracked](https://developer.apple.com/documentation/metal/mtlhazardtrackingmode/untracked)
- [S14] [MTLCompileOptions.fastMathEnabled](https://developer.apple.com/documentation/metal/mtlcompileoptions/fastmathenabled); [S14b] [mathMode](https://developer.apple.com/documentation/metal/mtlcompileoptions/mathmode)
- [S15] [MTLBinaryArchive](https://developer.apple.com/documentation/metal/mtlbinaryarchive)
- [S16] [Validating your app's Metal API usage](https://developer.apple.com/documentation/xcode/validating-your-apps-metal-api-usage); [S16b] [Validating your app's Metal shader usage](https://developer.apple.com/documentation/xcode/validating-your-apps-metal-shader-usage)
- [S17] [Monitoring your Metal app's graphics performance](https://developer.apple.com/documentation/xcode/monitoring-your-metal-apps-graphics-performance)
- [S18] [Capturing a Metal workload programmatically](https://developer.apple.com/documentation/xcode/capturing-a-metal-workload-programmatically)
- [S19] [LSSupportsGameMode](https://developer.apple.com/documentation/bundleresources/information-property-list/lssupportsgamemode); [S19b] [GCSupportsGameMode](https://developer.apple.com/documentation/bundleresources/information-property-list/gcsupportsgamemode); [S19c] Apple Developer Forums, [How to Enable Game Mode](https://developer.apple.com/forums/thread/782343) and [What triggers Game Mode?](https://developer.apple.com/forums/thread/764575); [S19d] [child processes and LSSupportsGameMode](https://developer.apple.com/forums/thread/787774)
- [S20] [NSSupportsAutomaticGraphicsSwitching](https://developer.apple.com/documentation/bundleresources/information-property-list/nssupportsautomaticgraphicsswitching)
- [S21] [MetalFX](https://developer.apple.com/documentation/metalfx)
- [S22] [CAMetalDisplayLink](https://developer.apple.com/documentation/quartzcore/cametaldisplaylink)
- [S23] [MTLDrawable.present(afterMinimumDuration:)](https://developer.apple.com/documentation/metal/mtldrawable/present(afterminimumduration:))
- [S24] [ProcessInfo.isLowPowerModeEnabled](https://developer.apple.com/documentation/foundation/processinfo/islowpowermodeenabled)
- [S25] [MTLDevice.isLowPower](https://developer.apple.com/documentation/metal/mtldevice/islowpower)
- [S26] [CAMetalLayer.wantsExtendedDynamicRangeContent](https://developer.apple.com/documentation/quartzcore/cametallayer/wantsextendeddynamicrangecontent)
- [S27] [MTLDevice.hasUnifiedMemory](https://developer.apple.com/documentation/metal/mtldevice/hasunifiedmemory)
- [S28] [MTLDevice.supportsBCTextureCompression](https://developer.apple.com/documentation/metal/mtldevice/supportsbctexturecompression); [S28b] [supports32BitFloatFiltering](https://developer.apple.com/documentation/metal/mtldevice/supports32bitfloatfiltering)
- [S29] [Tailor your apps for Apple GPUs and tile-based deferred rendering](https://developer.apple.com/documentation/metal/tailor-your-apps-for-apple-gpus-and-tile-based-deferred-rendering)

WWDC sessions:
- [S30] [Bring your Metal app to Apple silicon Macs](https://developer.apple.com/videos/play/wwdc2020/10631/) (WWDC20): TBDR, load and store actions, position invariance, memoryless depth
- [S31] [Optimize Metal Performance for Apple silicon Macs](https://developer.apple.com/videos/play/wwdc2020/10632/) (WWDC20): pass merging, memoryless and DontCare attachments
- [S32] [Bring your game to Mac, Part 3: Render with Metal](https://developer.apple.com/videos/play/wwdc2023/10125/) (WWDC23): batching copies ahead of rendering, load and store actions, untracked read-only heaps
- [S33] [Explore HDR rendering with EDR](https://developer.apple.com/videos/play/wwdc2021/10161/) (WWDC21)
- [S34] [Build GPU binaries with Metal](https://developer.apple.com/videos/play/wwdc2020/10615/) (WWDC20): the system-wide shader cache and binary archives
- [S35] [Bring your game to Mac, Part 2: Compile your shaders](https://developer.apple.com/videos/play/wwdc2023/10124/) (WWDC23)
- [S36] [Improving CPU performance by using argument buffers](https://developer.apple.com/documentation/metal/improving-cpu-performance-by-using-argument-buffers)
- [S37] [Indirect command encoding](https://developer.apple.com/documentation/metal/indirect-command-encoding)
- [S38] [Boost performance with MetalFX Upscaling](https://developer.apple.com/videos/play/wwdc2022/10103/) (WWDC22)
- [S39] [Bringing OpenGL Apps to Metal](https://developer.apple.com/videos/play/wwdc2019/611/) (WWDC19): storage modes on macOS

Engines and reports:
- [S40] wgpu, [`wgpu-hal/src/metal/surface.rs`](https://github.com/gfx-rs/wgpu/blob/trunk/wgpu-hal/src/metal/surface.rs): skips acquisition while occluded (issue gfx-rs/wgpu#8309)
- [S41] Dolphin, [issue 11617](https://bugs.dolphin-emu.org/issues/11617): Vulkan on macOS slows to single-digit frame rates when the window is covered
- [S42] Apple Developer Forums, [D3DMetal: present hangs when the game window becomes occluded](https://developer.apple.com/forums/thread/852816)
- [S43] GLFW 3.4, [`src/cocoa_window.m`](https://github.com/glfw/glfw/blob/3.4/src/cocoa_window.m) (`viewDidChangeBackingProperties`, `windowDidChangeOcclusionState`) and [`src/nsgl_context.m`](https://github.com/glfw/glfw/blob/3.4/src/nsgl_context.m)
- [S44] Apple, [Energy Efficiency Guide for Mac Apps: App Nap](https://developer.apple.com/library/archive/documentation/Performance/Conceptual/power_efficiency_guidelines_osx/AppNap.html)
- [S45] Apple Developer Forums, [After updating drawableSize, nextDrawable frequently takes ~1s](https://developer.apple.com/forums/thread/773229)
- [S46] Unity, [macOS Player settings](https://docs.unity3d.com/Manual/PlayerSettings-macOS.html)
- Klei's Mac player 764961, `UnityPlayer.dylib` (Unity 6000.3.17f1): selector and variable names
  found by string search, as cited above.

## 17. M12: saves across platforms and a long soak (items 3 and 8)

### 17.1 Saves between the Mac and Linux players

`.github/workflows/macos-saves.yml` (by hand) drives Klei's Mac player and ours on Metal through
`scripts/mac-original.py`'s `saves-make` and `saves-load` stages. Both run on the original's
bundle with the stripped data, as §11's captures do; ours runs in no-content mode. The Linux half
runs locally through runq with e2e.py, both players at 764961:

- `tests/e2e/macos/xplat-save.yaml` makes the Linux saves.
- `tests/e2e/macos/xplat-load-mac-{original,ours}.yaml` load the Mac ones.

Every save starts from the `early-base` fixture played for 300 game seconds at speed 3. The four
saves are fixtures now: `xplat-linux-original`, `xplat-linux-ours`, `xplat-mac-original` and
`xplat-mac-ours`. Runs:
[46735847414](https://github.com/tigin-backwards/oni-moono/actions/runs/46735847414) (the saves and
loads) and
[46755939368](https://github.com/tigin-backwards/oni-moono/actions/runs/46755939368) (also the new
colony and its layout).

**Every save loads in every player.** Each of the four saves was loaded in all four players: Klei's
Mac player, ours on Metal, Klei's Linux player and ours on Linux. Each load gave back the facts
read before the save:

- the clock to the bit (for example 594.5602 s of cycle 0);
- 3 Duplicants and 35 or 36 buildings;
- the colony's name and id;
- save version 7.39 once loaded.

The one exception, fixed since, is described at the end of this section. The Linux loads check the same facts against
the Mac values with `== original` between the two Linux players; all four passed (e2e run
`xload1`).

| | Klei's Mac player | Ours on Metal |
|---|---|---|
| saving early-base (1.36 / 1.57 MB) | 1.2–4.1 s | 1.6–2.0 s |
| loading it, to the first answer | 13–21 s | 8–15 s |

Ours writes the larger files with `fast-save-compression` (.NET's zlib in place of Ionic's, the
same format), and the original loads them.

**The colonies match in the save editor.** Each player saved the loaded colony again at once,
paused, and the oni-save tools diffed each re-save against its input (copies only). The original's
re-saves on both platforms and ours on Linux differ from the input only in what a load rebuilds:

- the 32 `StarmapHexCellInventory` objects are made again under new ids;
- the printing pod's two state machines are saved in the other order;
- the Duplicants' body temperatures settle at 310.15 K;
- a few critter amounts and plant wilt flags are updated;
- the bed's use count goes up by one.

Not one cell changed, and no object was lost or added. These are the same changes whichever player
saves and whichever platform made the input.

**The save folders are laid out alike.** Each player started a new colony from exact-worldgen's
coordinate on a fresh home and embarked; a forced autosave followed. Both wrote the same files
under `~/Library/Application Support/unity.Klei.Oxygen Not Included` (the folder M11 fixed, §11
(b)), with the colony's random name as COLONY and the Steam double's user as USER:

```
cloud_save_files/USER/COLONY/COLONY.sav, COLONY.png
cloud_save_files/USER/COLONY/auto_save/COLONY Cycle 1.sav, COLONY Cycle 1.png
RetiredColonies/COLONY/COLONY.json, RetiredColonies/COLONY/00000/DUPLICANT_cycle_0000.png
```

`SaveLoader` reports the same paths in both players:

- cloud prefix `…/cloud_save_files/USER`, local prefix `…/save_files/`;
- Steam Cloud saves on by default and available;
- the active save in the colony's folder and the autosaves in `auto_save`.

The Proceed click on the Duplicant selection missed in both players on the runner (synthetic
input on the drawn Mac player), so the stage embarks through `MinionSelectScreen.OnProceed` when
the screen is still up a minute later.

**Fixed: ours stepped the simulation once while loading on Metal.** In the first runs, ours on
the runner resumed each save one 1/60 s simulation step after its saved state. The clock was
1/60 s ahead at the first answer after the load, and the re-save held 2,051 cells' gases and
temperatures one step on. Klei's Mac player and ours on Linux kept the saved state exactly.

E2eDriver's load watch (`E2E_LOAD_WATCH=1`) recorded the frames around the colony's spawn in both
players. The frame that loads the colony runs the colony's `OnSpawn` (which pauses and sets
`Time.timeScale` 0) and then its first `Game.Update`:

| First `Game.Update` after the load | Klei's player (Linux and Mac) | Ours on Linux before | Ours on Metal before |
|---|---|---|---|
| frame 5 (the load's) deltaTime | 0.02 | 0.09–0.11 | 0.32–0.33 |
| frame 6 | 0.02 | 0 | 0 |
| frame 7 on (paused) | 0 | 0 | 0 |

`Game.SimEveryTick` turns deltaTime (at most 0.2 s) into 1/60 s sub-ticks, and the clock moves on
the twelfth. On Metal the long load frame gave 12 sub-ticks; on Linux it gave fewer, so no step
showed there. Unity gives `deltaTime` 0.02 s times the timeScale of the load for the frame that
completes a load over a level and for the next, whatever real time they took:

- 0.02 and 0.02 resuming from the main menu at timeScale 1;
- 0 and 0 loading from a paused colony;
- the real, capped times for the main menu over the launch scene.

Ours now does the same (`Time.ResetAfterLevelLoad`, called by the scene loader; commit 5e67dbefa,
with a unit test). Time itself runs on, so the load's frame keeps its FixedUpdate step, in which
both players spawn the colony. With the fix, all eight loads on the runner give back the saved
clock to the bit, and the load watch shows 0.02, 0.02, then 0 in ours as in the original (run
[46816776722](https://github.com/tigin-backwards/oni-moono/actions/runs/46816776722), no `DIFFERS`
line).

### 17.2 Two hours with saves and loads (item 8)

`.github/workflows/macos-soak.yml` (by hand) runs `scripts/soak.py --segments 6 --minutes 20
--save-load` on macos-latest. The colony is the cycle-2,000 Spaced Out one with 50 Duplicants
(`2minnow`, 30 MB), the largest fixture that fits the 7.5 GB runner: the two late-game colonies
need about 15 GB (§12). It plays at speed 3 on Metal, ours in no-content mode, at 960x540, with
the users' default tweaks. After each 20-minute segment the soak:

1. pauses, as the pause menu does;
2. saves to a new file and times it until the file is whole on disk;
3. loads that file as the Load button does (E2eDriver's `game.load`: `LoadingOverlay`, then
   `LoadScreen.DoLoad`) and times it until the new colony answers;
4. plays on for a minute, then takes a sample, and another after a full blocking collection
   (`GC.GetTotalMemory(true)`), the managed heap's live size.

The soak runs in the background of its job; each segment's summary is uploaded as it ends.
Green run: [46770498056](https://github.com/tigin-backwards/oni-moono/actions/runs/46770498056)
(2 h 8 min played, 37.3 cycles, 259,769 frames).

| Segment | 1 | 2 | 3 | 4 | 5 | 6 |
|---|---|---|---|---|---|---|
| footprint while playing (GB) | 5.25–7.05 | 6.74–7.45 | 6.71–7.56 | 7.03–7.89 | 6.87–8.02 | 7.05–8.17 |
| managed heap while playing (GB) | 4.36–6.77 | 4.44–6.59 | 4.74–6.59 | 5.12–7.21 | 5.60–7.52 | 5.70–7.62 |
| full collections while playing | 1 | 0 | 0 | 0 | 0 | 0 |
| GC pause while playing | 3.8 s | 3.0 s | 2.5 s | 3.2 s | 3.3 s | 3.4 s |
| frames over 1 s while playing | 4 | 1 | 0 | 1 | 1 | 2 |
| autosaves | 6, 3.9 s | 6, 2.9 s | 6, 2.7 s | 6, 2.7 s | 6, 2.7 s | 6, 3.0 s |
| save: returns / file whole | 0.58 / 0.59 s | 0.50 / 0.95 s | 0.51 / 0.85 s | 0.50 / 0.97 s | 0.53 / 0.95 s | 0.57 / 0.92 s |
| load | 13.6 s | 11.9 s | 12.0 s | 13.0 s | 13.0 s | 13.8 s |
| footprint after the load (GB) | 6.75 | 7.09 | 7.04 | 6.88 | 7.07 | 7.27 |
| live managed heap after the load (GB) | 4.44 | 4.73 | 5.12 | 5.60 | 5.70 | 4.93 |

- **Memory.** The peak footprint was 8.17 GB, above the runner's 7.5 GB, as macOS compresses the
  idle heap. Resident memory stayed at 2.0–2.8 GB, and the machine never had less than 1.37 GB
  available.
- **GC.** While the colony plays, the runtime almost never runs a full collection. The heap grows
  by about 2 GB a segment through gen0 and gen1 collections, and each load's own full collections
  bring it back (UnloadUnusedAssets twice and App's `GC.Collect`: about 8 a load, 5–6 s of pause).
  Over the run that was 64 full collections and 66.6 s of pause in all, with 5.5 s at most in one
  frame.
- **Stalls.** The 17 frames over a second were the loads' first frames and the soak's own full
  collections: 1.0–2.9 s, each with up to 2.5 s of the driver's own work.
- **Signatures.** None new.

**Leak verdict: no leak in ours, and nothing like the original's.** After each of the six loads,
the footprint and the live heap stay within a band: footprint 6.75–7.27 GB, live heap 4.44–5.70
GB. The live heap ends at 4.93 GB against 4.44 GB at the start, while the colony played 37
cycles and its history grew.

Loads with almost no play between them separate the loads from the colony's growth:

- **Ten loads on the runner, 30 s of play each**
  ([46790009988](https://github.com/tigin-backwards/oni-moono/actions/runs/46790009988)): the
  footprint stays at 6.57–6.94 GB, and the live heap moves between 4.53 and 5.12 GB, with no
  trend.
- **Thirty loads on Linux, with no play between them** (the same soak with ours on Linux): the
  live heap grows by about 6 MB a load, 3.02 → 3.18 GB, and the footprint is flat.
- **Thirteen loads in each Linux player:**

| Load | 1 | 3 | 5 | 7 | 9 | 11 | 13 |
|---|---|---|---|---|---|---|---|
| ours: live heap (GB) | 3.03 | 3.13 | 3.14 | 3.16 | 3.17 | 3.18 | 3.19 |
| ours: load | 6.6 s | 6.2 s | 6.8 s | 7.7 s | 8.4 s | 7.7 s | 7.8 s |
| Klei's original: `GC.GetTotalMemory(true)` (GB) | 6.4 | 10.3 | 13.6 | 16.8 | 20.6 | 23.9 | 26.8 |
| Klei's original: load | 40 s | 44 s | 46 s | 48 s | 53 s | 53 s | 57 s |

Klei's original keeps about 1.6 GB of every colony it loads, and each load is slower than the one
before. Ours keeps about 6 MB. Heap dumps of ours after loads 3 and 13 (`dotnet-gcdump`) place
that growth in the game's own containers: `ConduitFlow.GridNode` arrays and a dictionary's entries
in Assembly-CSharp-firstpass. It is not in the engine.

**Loading while the game runs never loads, in either player.** The first soak's third load did
not finish. LoadScreen.DoLoad had been called through `setup.call` while the game ran, and the
player then logged a NullReferenceException every frame from `Scheduler.Update` and the old
Game's `StopBE`, tearing the colony down again each time. On Linux Klei's original did the same on
its first such load. With the game paused, as it always is in the pause menu's Load, six loads in
a row passed in both Linux players, and so did five through OniMcp's load
(`tests/e2e/macos/repeated-loads.yaml`). So this is the test's doing, not ours. The soak now pauses
first and loads through `game.load`.

Paused loads in a row on Linux (the same colony, 6 of them):

| | Klei's original | Ours |
|---|---|---|
| save | 8.4–9.4 s | 0.32–0.66 s |
| load | 41–51 s | 6.2–7.1 s |

Fixed on the way, all in the CI scripts:

- `soak.py` stops a player whose log and stdout pass 500 MB, as a player logging every frame
  fills the runner's disk.
- `soak.py` gives a load after a segment 15 minutes, prints the first exceptions with their frames
  when there are new signatures, and writes its own exit code.
- `headless-smoke.py` reads only a stdout's last 4 MB, as reading one of gigabytes whole hung the
  runner.

## 18. M12: real art and CJK text on the runner (items 2 and 6)

`.github/workflows/macos-real-art.yml` (by hand) draws both players on Metal on the original's
bundle through `scripts/mac-original.py`, as §11 does, with inputs for what is drawn:

- `quality`: the Unity quality level both players start at. 1 is the game's Low Res Textures: the
  script writes the `UnityGraphicsQuality` user default, which Unity's player and ours restore
  before loading anything, and the game's `LowResTextures` pref.
- `mipmap_limit`: `QualitySettings.globalTextureMipmapLimit`, set in either player as soon as
  E2eDriver answers.
- `keep` and `keep_names`: draw on a stripped copy of the data (`tools/GameStrip` strip on the
  runner) that keeps the payloads of those classes (`GAMESTRIP_KEEP`) or of the objects whose
  names match (`GAMESTRIP_KEEP_NAMES`); ours then runs in no-content mode. Empty, both draw the
  full data.
- `no_bc`: ours decodes BC textures on the CPU (`ONI_METAL_NO_BC=1`), as on a GPU without BC.
- `parts`: `textures` (the main menu, the early-base colony and the cycle-2,000 Spaced Out
  colony), `text` (per language: the main menu, and a colony's HUD with the load's MOD
  DIFFERENCES dialog, its priorities screen and its research screen) or `probe` (the original's
  menu in English, then in Chinese).

Each player's run is a step with the report uploaded after it, so a lost runner leaves what ran
before it. A failed run's report keeps the player's exit code, its log's last 60 lines and the
crashed thread's frames from macOS's crash report.

### 18.1 Real textures (item 2): not on the free runner

No setting let both players draw the real textures on the runner. Every attempt either lost the
runner or crashed a player:

| Run | Data, setting | Ours | The original |
|---|---|---|---|
| [46724033681](https://github.com/tigin-backwards/oni-moono/actions/runs/46724033681) | full, Low Res | menu and colonies: exit code 1 after 31–51 s | menu and colonies: crash after 20–24 s |
| [46726343377](https://github.com/tigin-backwards/oni-moono/actions/runs/46726343377) | full, Low Res | runner lost | not reached |
| [46737170231](https://github.com/tigin-backwards/oni-moono/actions/runs/46737170231) | full, Low Res, limit 2 | runner lost | not reached |
| [46757881958](https://github.com/tigin-backwards/oni-moono/actions/runs/46757881958) | textures kept, meshes, audio and video stripped; Low Res | runner lost | runner lost (text job) |
| [46776993628](https://github.com/tigin-backwards/oni-moono/actions/runs/46776993628) | full, Low Res, ours without BC | **menu drawn**; early-base: Metal objects refused, then a crash; late colony: killed at 1.4 GB free | menu and colonies: crash after 26–33 s |
| [46781032908](https://github.com/tigin-backwards/oni-moono/actions/runs/46781032908) | full, Low Res, limit 2, ours without BC | runner lost | not reached |
| [46811038623](https://github.com/tigin-backwards/oni-moono/actions/runs/46811038623) | full, Low Res, limit 3, ours without BC | runner lost | not reached |

What each says:

- **The original crashes at Low Res Textures.** Each of its runs at quality level 1 on the full
  data ended 20–33 s after the start, in the main menu, with a SIGSEGV in one of
  UnityPlayer.dylib's worker threads (frames in `unity_operator_delete_dealloc`), Mono's native
  crash report ending "Exiting early due to double fault", exit code 255. At level 0 it loses the
  runner (§11). So no capture of the original with real textures exists to compare ours with.
- **Ours draws the real menu at Low Res Textures** when its BC textures are decoded on the CPU
  (run 46776993628), with the right quality level and limit read back (1, 1). The other runs of
  ours lost the runner: with BC uploaded as BC at limits 1 and 2, and without BC at limits 2 and
  3. One run in five drew; a higher limit did not help.
- **The paravirtual device runs out.** In the same run, loading the early-base colony, the
  device refused to create a 96x32 texture (`newTextureWithDescriptor` returned nil) and a
  depth-stencil state, and ours then crashed (SIGSEGV in `objc_release`, the device thread). The
  late colony's load was stopped by the script's memory floor (1.4 GB available, the runner has
  7.5 GB). Ours reported the device's resource refusals as engine faults before the crash; the
  crash after them is fixed (below).
- **A partly stripped copy breaks the original.** With some non-readable textures kept
  (`keep_names` `SDF|Atlas`, the font atlases), the original logged "async texture load: failed
  to load error_message from sharedassets0.assets.resS (unable to read texture data, read
  operation returned value 4)" and crashed in the same worker thread, in English and in Chinese
  (run [46807131644](https://github.com/tigin-backwards/oni-moono/actions/runs/46807131644)). On
  the copy that keeps only the readable textures, as tier B does, it drew both menus (run
  [46807135220](https://github.com/tigin-backwards/oni-moono/actions/runs/46807135220)).

Fixed in ours on the way: `QualitySettings.globalTextureMipmapLimit` and its old name
`masterTextureLimit` were missing from the facade (the game sets the limit only through its
quality levels; a mod or test may set it directly). Commit f09fd69bf, with a unit test.

Left for a Mac with a real GPU: the three scenes with real textures in both players. The
comparison on the runner stays §11's, on the stripped data.

**The crash after a refusal (fixed 2026-12-02).** The run's crash report (filed under the
original's menu stage by the script, but its process is `OniMoono`) has `objc_release` called
from managed code on the device thread, at a bad address: a release of an object already freed,
not of nil (which `objc_release` ignores). One path did that: when the staging (`MetalStaging`)
retired a full chunk and Metal then refused the next one, the staging kept the retired chunk as
its current one and retired it again at the next `Take`, so it came back twice and was released
twice. Beyond that, a nil from Metal threw from the draw or upload that asked, one log line per
size, and a nil read-back buffer or command buffer would have been written through or stopped
rendering for good. Now every creation call goes through `MetalRefusals`: a nil (or one injected
with `ONI_METAL_FAIL`, e.g. `texture-every:3`) is counted, logged once per kind with the device's
allocated memory, and the device goes on as the Vulkan device does out of memory: a texture
keeps its storage (a new one samples as unbound), a render texture without storage takes no
draws, a draw without its pipeline (nil without an error), depth-stencil state, render pass or
constants is left out, a sampler falls back to the default, a frame without a command buffer or
drawable shows nothing new, and nothing refused is remembered. Start-up still fails on a refusal
(another renderer or the crash window takes over). `macos.yml` runs the device scenes with each
kind refused every few creations, then all at once: each run must end with its summary and pass
API validation. In run [46834084314](https://github.com/tigin-backwards/oni-moono/actions/runs/46834084314)
all ten ended (exit 1 by design: failed checks and counted refusals), with no validation error.
The first version of that step aborted at once (run
[46822100973](https://github.com/tigin-backwards/oni-moono/actions/runs/46822100973)): the
injection dropped a refused render encoder open, which Metal's own nil never does; it now ends
it. The sampler refusals changed nothing in the scenes (their samplers are made at start-up).

### 18.2 Chinese, Japanese, Korean and Russian (item 6)

Each language is set as the e2e specs set it: the game's own translations through
`SelectedLanguageType: Preinstalled` and `SelectedLanguageCode` `zh_klei`, `ko_klei` or
`ru_klei`. Japanese is the Japanese Language Pack (928606476), fetched by SteamCMD on the runner,
passed by the mod gate and installed as a Local mod listed disabled in mods.json, with
`SelectedLanguageType: UGC` and `InstalledLanguage`. Missing glyphs are counted from TextMeshPro's
"The character with Unicode value … was not found in the [font] font asset or any potential
fallbacks" warnings in each player's log.

**Against the original** (run
[46808776760](https://github.com/tigin-backwards/oni-moono/actions/runs/46808776760), green):

- **Setup.** Both players on the copy that keeps only the readable textures, as §11's captures.
  The CJK fonts' atlases are dynamic (made from the font files at run time), so Chinese, Japanese
  and Korean text, and the Latin text set in those fonts, are drawn with real glyphs in both.
  Roboto's static atlases are stripped, so Russian and the English strings around it show as
  blocks in both.
- **Locale.** Each player reports the locale asked for: zh, ja, ko, ru.
- **Missing glyphs.** No warning in either player, in any language or screen.
- **Pictures.** All 16 scenes (4 languages × menu, colony, priorities, research) are within the
  e2e `shot` tolerance (a channel past 40, at most 6% of pixels):

  | | menu | colony | priorities | research |
  |---|---|---|---|---|
  | Chinese | 0.00% | 0.76% | 0.87% | 4.11% |
  | Japanese | 0.00% | 0.77% | 0.87% | 4.14% |
  | Korean | 0.00% | 0.64% | 0.81% | 4.07% |
  | Russian | 0.00% | 1.85% | 1.10% | 4.37% |

  What differs:
  - The original's pointer tooltip at the top left, and the resource list's open state, as in
    §11.
  - On the research screen, the tree's resting place, a few pixels off. It pans by the frame's
    time, as `tests/e2e/mods/928606476-japanese-language-pack.yaml` notes.
  - The text itself does not differ.

**Ours with every font atlas** (run
[46800723844](https://github.com/tigin-backwards/oni-moono/actions/runs/46800723844),
`keep_names` `SDF|Atlas`):

- **Results.** Ours draws all four languages with the static atlases too, Cyrillic included: the
  right locale, no missing glyph.
- **The original.** It could not draw on that copy (§18.1, a partly stripped copy).
- **No fix needed.** Ours differs from the original in no language.

## 19. A rented Mac for a day: the runbook (2026-12-02)

**Why.** What the runners cannot answer needs a real Mac (§11–§17, PLAN.md M11 and M12): frame
rate, the full texture set drawn (it loses the runner), Retina, a covered window on a real window
server, P- and E-cores, createdump with DevToolsSecurity, and anything with a signed-in Steam. A
Scaleway Mac mini M4 (`M4-S`: 10 cores, 16 GB, 256 GB, in `fr-par-1`; 24 hours is the shortest
lease) answers them in one session. `scripts/real-mac/` prepares and drives it from this machine
so the lease is spent on tests. Nothing in the player changed; `scripts/soak.py` gained
`--content`, `--size` and `--fullscreen` for these runs.

**The machine.** On 2026-12-02 `scw apple-silicon server-type list zone=fr-par-1` showed `M4-S`
at "low stock". Take the `macos-tahoe-26` image: it matches the runners' macOS 26, and Scaleway
lists Xcode 26 with it, which would give `xctrace` (check with `real-mac.sh check`). The admin
user is `m1`; its password is on the server's page in Scaleway's console, and it is also the VNC
password. Scaleway puts the project's SSH keys on the server when it is made, so add yours to
the project first. These scripts never create or delete a server.

### 19.1 The scripts

| File | Runs on | What it does |
|---|---|---|
| `scripts/real-mac/real-mac.sh` | this machine | Every part below, over SSH (one shared connection), `--dry-run` to print the commands instead |
| `scripts/real-mac/on-mac.sh` | the Mac | Set-up, unpacking, the build, jobs in the GUI session, `status`, the virtual display, DevToolsSecurity, `wipe` |
| `scripts/real-mac/mac-runs.py` | the Mac | The measurements: `perf`, `memory`, `retina`, `fullscreen`, `placement`, `appnap`, `dumps`, `qos`, `profile`, `machine` |
| `scripts/real-mac/results.py` | both | The parsers (PerfProbe windows and frame times, start-up, powermetrics plists, pass traffic, dump lines) and `summary DIR` |
| `scripts/real-mac/content.py` | this machine | The private game content, fetched with your `gh` login into `~/.cache/oni-real-mac` |

- **Config.** `REAL_MAC_HOST` and `REAL_MAC_USER` (and optionally `REAL_MAC_PORT`,
  `REAL_MAC_KEY`, `REAL_MAC_CACHE`) come from the environment or `out/real-mac.env` (KEY=VALUE
  lines, read, never sourced). Nothing about the server is in the repository.
- **Results.** Each part writes `out/real-mac-results/DATE/PART/`: the Mac's `report.json`,
  `summary.md`, the job's log, captures and frame stats. Saves, dumps and run homes stay on the
  Mac. DATE is fixed by `prepare` for the whole session.
- **Jobs.** A part runs on the Mac as a job in the logged-in user's GUI session (`launchctl
  asuser`, where windows and Metal layers reach the window server), detached from SSH. A dropped
  connection loses nothing: `real-mac.sh attach PART` follows it again.
- **The players.** Ours is the osx-arm64 publish with our native host over its apphost, as
  `macos-native.yml` builds it. Klei's is the `player` bundle of `ci/game-content.json` (every
  texture), with the full FMOD banks laid over it and the Steam double put in by
  `mac-original.py prepare`. Both draw that bundle's textures (ours without `ONI_NO_CONTENT`).
  The runs that drive both players use the Mac user's home, as `mac-original.py` does. They
  delete the game's folders there, so they refuse to run once Steam has signed in (Steam Cloud
  syncs those folders). This is why the hands-on Steam part comes last.

### 19.2 Order and time plan

Before the lease (no cost): `python3 -I scripts/real-mac/content.py fetch ~/.cache/oni-real-mac`
downloads the 1.8 GB of archives, the reference assemblies and the fixtures (early-base, 2minnow,
U57). Run `real-mac.sh --dry-run prepare` to read what will happen. The onimaxxing fix for Mac
dumps (§14.3) is on its main since 2026-12-01.

| # | Part | Who | Time | What runs |
|---|---|---|---|---|
| 1 | `prepare` | you type the Mac's password once | 1–1.5 h | sudo without a password for the lease, HEAD copied, `on-mac.sh setup`, content copied (1.8 GB: 5 min at 50 Mbit/s up, 25 at 10), unpacked, built (10–15 min), machine facts |
| 2 | hands-on A | VNC | 10 min | below |
| 3 | `perf` | automated | 2–3 h | 2minnow and U57, both players back to back |
| 4 | `real-art` | automated | 1–1.5 h | captures at full textures, then zh, ko, ru, ja text |
| 5 | `profile` (`--xctrace` with Xcode) | automated | 45 min | frame stats, sample, dotnet-trace, Metal System Trace |
| 6 | `qos` | automated | 30–45 min | one or two 12-minute soaks with powermetrics |
| 7 | `occlusion` | automated | 25 min | `macos-input.py occlusion`, then App Nap in both players |
| 8 | `memory` | automated | 1 h | 2minnow for 20 minutes in each player |
| 9 | `dumps` | automated | 30 min | three crashes, DevToolsSecurity off, then on |
| 10 | `retina` | automated; VNC if BetterDisplay asks | 45 min | a 2x virtual display, three window modes in both players |
| 11 | hands-on B | VNC | 2–3 h | Steam, below (the game's download is about 4.3 GB) |
| 12 | `wipe` | automated | 15 min | below |

Steps 3–10 are `real-mac.sh auto`, about 8 hours unattended. With prepare and the hands-on parts
the plan takes 12–14 hours. That leaves about 10 hours for reruns: a fix made here goes over with
`real-mac.sh sync --build`, then the part runs again. A second perf pass, or `memory --save U57`,
fits as well.

```
cat > out/real-mac.env << EOF
REAL_MAC_HOST=<the server's IP, from Scaleway's console>
REAL_MAC_USER=m1
EOF
scripts/real-mac/real-mac.sh prepare          # --autologin: a GUI session after any reboot
scripts/real-mac/real-mac.sh check            # console_user=m1, sudo_nopasswd=yes, dotnet, built
scripts/real-mac/real-mac.sh auto             # or one part: perf, real-art, profile, ...
scripts/real-mac/real-mac.sh attach perf      # after a dropped connection
scripts/real-mac/real-mac.sh shell            # for the hands-on checks' commands
scripts/real-mac/real-mac.sh wipe
```

`--fetch token` in place of the default copy fetches the content on the Mac itself. You paste a
read-only token, which goes to the fetch on SSH's standard input and is never written there. Use
it when your uplink is slow.

### 19.3 Hands-on checklist (VNC)

**A, right after prepare (10 min):**
- [ ] `check` says `console_user=m1`. If not, log in at the login window over VNC. (Or use
  `prepare --autologin` and reboot: macOS then keeps the password in `/etc/kcpassword` until
  wipe.)
- [ ] Approve what macOS asks: Accessibility and Screen Recording for `sshd-keygen-wrapper` (the
  jobs come through SSH) and for `oni-real-mac/tools/macinput`. `prepare` wrote the helper's
  `access` answer to `prepare/tcc.txt`. Unverified: which process macOS names for jobs started
  with `launchctl asuser`.
- [ ] **Do Not Disturb** on for the lease (Control Center > Focus > Do Not Disturb): macOS has no
  command for it, and a banner (Xcode's "Multiple Extensions Added" on the first day) shows in
  screen captures. Each job also clears the banners on screen and parks the pointer in the
  bottom right corner (`on-mac.sh quiet`, with macinput's Accessibility grant).
- [ ] The display: `prepare/machine.json` lists it. Perf runs fullscreen at 1920x1080, so the
  display should be at least that. If it is smaller, set it in System Settings > Displays.

**B, after `auto` (2–3 h), in this order:**
- [ ] **Steam sign-in.** Install Steam (`brew install --cask steam` from `real-mac.sh shell`, or
  the installer), sign in, pass Steam Guard. Install Oxygen Not Included.
- [ ] **Klei's game** once from Play to the main menu, then quit (the reference).
- [ ] **Subscribe to the Moono Workshop item** in Klei's Mac game. Start the game: the loader's
  install dialog shows (OK). Note what it says and the launch-option line it copies.
- [ ] **Quarantine.** Check Steam's download and the install for the quarantine attribute (§6):
  `xattr -lr ~/Library/Application\ Support/Steam/steamapps/workshop/content/457140 | grep -c quarantine`,
  then the same on the installed `player/` folder (expected: 0), and `spctl -a -vv` on its
  `OniMoono`.
- [ ] **The launch option via Play.** Paste the line into the game's Properties > Launch Options
  and press Play. Moono starts, and its log says "playing version …" (§4.3).
- [ ] **The overlay.** Shift+Tab in ours opens Steam's overlay. Note how it draws over the Metal
  layer.
- [ ] **Steam Cloud.** Start a new colony, save, quit. Steam's cloud status for the game shows a
  sync, and `cloud_save_files/<steam id>/` holds the save (§17.1).
- [ ] **Game Mode.** Go fullscreen in ours (Graphics options) and in Klei's game. In Console.app,
  filter on `GameMode` or `gamepolicyd` and note whether it turns on (§16.10). The launch option
  `MTL_HUD_ENABLED=1 %command% …` shows the Metal HUD with the Game Mode and composited or
  direct indicators.
- [ ] **A deliberate crash with Report.** Add `--test-native-crash main` to the launch option,
  and `ONI_MOONO_CRASH_UPLOAD_URL=https://staging.onimaxxing.pages.dev/api/moono` in front of
  `%command%` to send to staging. Press "Send without a GitHub account": the upload with the
  Mach-O core must finish with a crash ID (staging lacks onimaxxing's 3079e1a1fb; production has it, §14.3).
  Then remove both from the launch option.
- [ ] **Sign out of Steam** (Steam > Sign Out…, which also revokes its login token), then quit
  Steam. `wipe` refuses while Steam runs and asks for this.

**Wipe.** `real-mac.sh wipe` removes `~/oni-real-mac` (the game, the content, the builds, the
results there), the game's folders, preferences, caches and logs, Steam and its data (the game's
install too), BetterDisplay, the NuGet and .NET caches, and our crash reports. It undoes the
caffeinate job, the hosts entries, DevToolsSecurity, Spotlight's switch and auto-login
(`/etc/kcpassword`). Last, it removes the sudoers entry. It then lists what is left, into
`wipe/left.txt`. Homebrew and Xcode stay, with no game or private data. Delete the server in
Scaleway's console afterward.

### 19.4 What each part settles, and where it is written up

| Part | Settles | Written up in |
|---|---|---|
| `perf` | The frame rate, p50 and p99 frame and 1% low of ours against Klei's Mac player at 1920x1080 and speed 3 (PerfProbe, 12 windows of 600 frames, first 3 left out, vsync off, no autosaves); start-up to the main menu (second and later launches, the median of three); the load. Both U60 764961, the default tweaks | PERFORMANCE.md (a Mac section; release notes give no fps tables), PLAN.md M12 |
| `real-art` | M12 item 2 at full textures (quality 0, no mipmap limit): menu, early-base and the cycle-2,000 colony against the original at the e2e shot level; item 6: zh, ko, ru, ja menus and colony, and each player's missing glyphs | §11 (e), PLAN.md M12 items 2 and 6 |
| `profile` | §15's split on a real GPU at 1080p with textures: the Metal thread, GPU time, pass traffic (§15's load and store counts, now at real bandwidth), a Metal System Trace when Xcode is there (else "skipped", with its cost: about 10 GB, an hour to install) | §15, §16.13's ranking |
| `qos` | With a build that has `ONI_THREAD_QOS` (since 32d20be65, and `sched_mac.c` for .NET's threads): its classes against all-default, per-cluster activity and the game's CPU time from powermetrics, `ps -M`; without one, the default recorded | §22 |
| `occlusion` | §16.4's covered window on a real window server: no `nextDrawable` stall, drawables again when uncovered, and App Nap in both players (frames a second over 2 minutes covered, `pmset -g assertions`) | §16.4 |
| `retina` | Window sizing at a backing scale of 2: Screen.width/height, currentResolution, dpi and mode, the window's points and the capture's pixels, ours against the original, windowed and fullscreen. Decides §16.13 #10 | §13, §16.5 |
| `memory` | 20 minutes of the cycle-2,000 colony: the footprint of ours against the original's on a real Mac | §17.2 |
| `dumps` | createdump `--normal` on a 16 GB Mac: size and time with DevToolsSecurity on, and the game's own core with it off | §4.5, §14.3 |
| hands-on | Steam's launch option and Play, the overlay, Cloud, the Workshop loader in Klei's Mac game, quarantine on Steam's files, Game Mode, the crash report with its dump | §4.3, §6, §14.2, §14.3, §16.10, PLAN.md M12 item 7 |

**Unverified until the lease.** These were written without a Mac to try them on: `launchctl
asuser` reaching the window server from SSH, and which process macOS asks about for TCC;
BetterDisplay's `-main=on` (if it fails, make the virtual display the main one in System
Settings); the field names of powermetrics' plist beyond the clusters' `idle_ratio` and
`freq_hz` (`results.py` keeps any `qos*` field it finds); and `setup.call` reaching
`NativeCrashes.Test` (`dumps` falls back to a SIGSEGV from outside). Each one fails visibly in its
part's log.

### 19.5 Secrets

- No token, password or key is stored on the Mac or in the repository.
- The content is fetched on this machine with your `gh` login and copied over. In token
  mode, the token you paste goes to the fetch's standard input over SSH, lives in that process's
  environment only, and is never written to disk or printed (`--dry-run` shows `<token>`).
- The Mac's password is typed at the Mac's prompts alone: `sudo`, once, and `sysadminctl`,
  with `--autologin`. The scripts never see it. What the lease keeps is a sudoers entry
  (`/etc/sudoers.d/oni-real-mac`) and, with auto-login, macOS's `/etc/kcpassword`. Wipe removes
  both.
- Steam's login is yours, typed over VNC. Signing out before wipe revokes its token. Wipe then
  deletes Steam's folder.
- Game files stay on the Mac and in the private refs repository. `fetch` leaves saves, dumps and
  run homes on the Mac. Captures and logs come back to `out/` here, which git ignores, as CI's
  artifacts do.

### 19.6 First hour of the session (M13, 2026-12-02)

- **A password prompt from a hang dump.** The hang below got a dump whose createdump raised
  macOS's "Developer Tools Access" password dialog (authd: "Validating session owner m1 for
  system.privilege.taskport", then SecurityAgent), with DevToolsSecurity off and the user in
  `_developer`; with it on, createdump still never finished (`dumps`). Fixed: createdump is not
  used on macOS unless asked for, and then only when those rights are granted unasked (§4.5). The same check from a small program over SSH
  answers -60007 (`errAuthorizationInteractionNotAllowed`) and shows nothing.
- **The hang: Gatekeeper's scan of Klei's bundle, not the load.** It came on ours' first launch
  (the warm-up of the start-up timings), after frame 0, at `LaunchInitializer`'s first plugin
  load: dlopen of `fmodstudio` from the bundle's PlugIns. syspolicyd scanned the whole
  `OxygenNotIncluded.app` (`GK performScan` 09:24:45.504 to `evaluateScanResult` 09:24:56.320,
  10.8 s), the bundle being changed since Klei signed it (`mac-original.py prepare`), and dlopen
  waited for it. The FMOD start-up that follows took its usual 2.8 s (13.7 s from the DLC lines
  to `Loading Expansion1 assets`, against 2.8 s on the next launches). Klei's player meets the
  scan when its executable starts, before any window. Ours now loads Steam's, FMOD's and the
  simulation's plugins on a worker as it starts (`GamePlugins.Preload`), and a DllImport that
  needs one before it is done waits for it while pumping the window's events.
- **Ours at 60.08 fps on 2minnow is not a cap.** The display runs at 120 Hz (an AOC, 1920x1080),
  so no vsync gives 60. The colony's frames (frametimes.csv) spread from 12 to 29 ms with no step
  at 8.3 or 16.7 ms and a positive lag-1 correlation (0.11), where a pacer that keeps 60 on
  average would give a negative one; the same launch's first window, right after the load and
  before PerfProbe unpaused the game, drew about 50 frames in a row at 9.4 to 11 ms (about
  100 fps). PerfProbe logs vSyncCount 0, which sets `displaySyncEnabled` NO on the layer. The log now
  says so (`metal: display sync off`). Klei's player ran the same colony at about 21 fps.
- **Klei's player measured behind MOD DIFFERENCES.** PerfProbe closed the load's dialogs only when
  the game was paused or at another speed; the dialog changes neither (paused False, game time
  at three times real time in every window), so it stayed over the colony. PerfProbe now closes
  the load's dialogs 60 and 300 frames into the colony at any speed (inside the 1,800 frames the
  windows leave out) and logs what it closed. Klei's numbers from this run need a rerun.
- **The same dialog over real-art's colony captures and profile's run, in both players.** Every
  colony these parts load opens it: E2eDriver is enabled where the save had none, OniMcp is
  missing, and the late save lists 15 mods. The mods cannot match the save, so the dialog is
  closed with its OK right after the load (`soak.close_load_dialogs`, as e2e.py's
  `dismiss_load_dialogs`): mac-original.py's colony captures (then paused, as captures are),
  soak.py (profile, qos) and memory, which then fail unless the colony runs unpaused at speed 3
  with no dialog left (`soak.start_playing`).
- **real-art's Japanese run.** The pack was copied to `~/oni-real-mac/ws`, but the mod gate looked
  in `src/out/ws` and answered "not downloaded", and `install_translation` raised. The gate now
  reads the folder it is given; the pack is fetched on the Mac with SteamCMD and the gate, as the
  macos-real-art workflow does (`on-mac.sh jpack`, from prepare, and from real-art when it is
  missing); without it Japanese is skipped with the reason, and the other languages run.
- **profile: the GPU is not the limit, and ours draws a frame in less GPU time than Klei's
  player.** On 2minnow at 1920x1080, speed 3, ours ran 76 fps with the main thread's game code
  as the limit (`update` and `late` 9.9 ms of a 12.8 ms frame). The GPU was busy 9.5 ms a frame,
  against 10.7 ms for Unity's own Metal renderer on the same colony; no pass of ours costs more
  than its counterpart there. The pass traffic counts came back empty because the device thread
  wrote decimals in the Mac's French locale (fixed). §20 has the trace and what was changed.

### 19.7 Retina: ours sized as the original (M13 item 8, 2026-12-02)

`real-mac.sh retina` on a BetterDisplay 2x virtual display, "OniRetina" (1920x1080 points,
3840x2160 pixels, 60 Hz, the main display), then `retina --display 1x` on the Mac's own 1x
display (1920x1080 at 120 Hz). The part now also reads Screen.resolutions, Input.mousePosition
with the pointer put 40 and 120 points above the window's bottom, and a capture of the window with
Metal's HUD on (`MTL_HUD_ENABLED=1`), whose second line is the layer's drawable size.

**What differed (2x, ours at 5f8bb6285).** Klei's player takes the size the game asks for in
pixels and reports the display in pixels; ours took it in points and reported points.

| Run | Screen | currentResolution | dpi | Display system | Window points |
|---|---|---|---|---|---|
| ours windowed 960x540 | 1920x1080 | 1920x1080 | 92.0 | 1920x1080 | 960x572 |
| ours windowed 1600x900 | 3200x1800 | 1920x1080 | 92.0 | 1920x1080 | 1600x932 |
| ours fullscreen 1920x1080 | 1920x1080 | 1920x1080 | 92.0 | 1920x1080 | 1920x1080 |
| original windowed 960x540 | 960x540 | 3840x2160 | 184.0 | 3840x2160 | 480x298 |
| original windowed 1600x900 | 1600x900 | 3840x2160 | 184.0 | 3840x2160 | 800x478 |
| original fullscreen 1920x1080 | 1920x1080 | 1920x1080 | 184.0 | 3840x2160 | 1920x1080 |

- **Fullscreen.** The original renders 1920x1080 and its HUD shows a 3840x2160 drawable: the
  frame is scaled to the screen's pixels before it is presented, as ours does (the presenter's
  copy into a drawable of the window's framebuffer). Nothing to change there.
- **Resolutions.** The original lists the display's modes in pixels, up to the desktop's, each
  size once at the desktop's refresh rate: 48 sizes from 640x480 to 3840x2160 at 60 on the 2x
  display; at 1x 16 sizes from 640x480 to 1920x1080, all at 120, with 640x480, 720x480 and
  720x576, which GLFW leaves out (not usable for the desktop). Ours listed GLFW's modes, in points
  and at every rate: up to 5120x2880 at 2x, 95 entries up to 3840x2160 at 1x.
- **Pointer.** The original counts from the bottom edge in whole pixels: 40 points above the
  bottom read y 40 at 1x and 80 at 2x, and 33 in a 1600x900 fullscreen window on the 1x
  1920x1080 display (33.3 unrounded). Ours gave 39, 79 and 32.33, the Windows and Linux players'
  row convention. x matched.
- **dpi.** Whole numbers in the original: 184 at 2x, 79 at 1x, where ours read 92.02 and 79.04.

**Changed (the host, macOS only).** The size asked for (start-up arguments, SetResolution) is
pixels, the window `size / backing scale` points; the desktop mode (Display.systemWidth/Height,
currentResolution) is the monitor's mode times its backing scale; currentResolution in a
fullscreen window is the rendering size, as on Windows; dpi is the physical DPI per pixel,
rounded; Screen.resolutions come from CoreGraphics (`MacDisplayModes`: every mode's pixel size,
low-resolution duplicates included); Input.mousePosition is `height - y`, floored. The layer's
contents scale and drawable size were already the window's backing scale and framebuffer. At 1x
the scale is 1 and only the resolutions, dpi and pointer change, each to the original's.
Unit tests: `RetinaSizeTests` (the point and pixel math, the list, the pointer).

**After (this change, run as its WIP commit c21557c08; `2026-12-02b/retina` and `retina-1x`).**
Every value read matches the original's in all five runs: Screen, currentResolution, dpi, Display
system and rendering sizes, the capture's pixels, the window's content in points, the resolution
list (the same 48 and 16 entries) and the pointer at both points. The HUD shows the same drawables
(960x540, 1600x900, 3840x2160).

**Left, not Retina.**
- **The title bar** is 32 points high in ours and 28 in the original (window frames 480x302 and
  480x298). The captures show why: ours has macOS 26's new window style (white, title on the
  left), Klei's the old one (gray, centered), which macOS keeps for apps built against an older
  SDK. `UIDesignRequiresCompatibility` did not change it; recording SDK 13.1 did (§19.9).
- **Fullscreen is a full-screen Space in the original** (window layer 0, a capture of 3840x2248
  with the hidden title bar above the screen) and a borderless window at layer 25 in ours. The
  HUD shows Game Mode on for the original's and off for ours (§16.10). Measured in §19.9.

### 19.8 Occlusion and focus on the real Mac (M13 item 5)

**The first run failed two checks, and neither was the player.** `occlusion` (results
`2026-12-02/occlusion`) found ours frontmost (lsappinfo Foreground, the menu bar showing
OniMoono) with `KInputManager.isFocused` False, the intro video left open in the run with the
skipping off, and Cmd+Q not quitting (no exit in 120 s). The covered and uncovered drawables and
the App Nap activity passed. The diagnosis captures showed why: two "OniMoono quit unexpectedly"
alerts (UserNotificationCenter) from the `dumps` part's deliberate crashes at 10:14 to 10:16,
and the "Developer Tools Access" password prompt (SecurityAgent) from createdump's hang (§19.6),
still on screen at 12:53, centered on the display.

A probe with MacInput's new `focus` command (Accessibility's focused application, besides the
frontmost one) settled it, ours and Klei's player launched the same way, dialogs still up:

| Step | Ours | Klei's |
|---|---|---|
| Launched from the job | keyboard at ours, isFocused True | keyboard at Finder (not activated), isFocused True |
| `activate` | keyboard at ours | keyboard at Klei's |
| Click on the title bar's middle | **keyboard at UserNotificationCenter**, isFocused False | keyboard at Klei's |
| Covered, then uncovered | unchanged | unchanged |
| Cmd+Q | quits in 0.4 s (exit 0) after `activate` alone; nothing with the alert holding the keyboard | quits in 0.3 s (exit 0) |

The focus step clicks the middle of the window's title bar. Ours' 960x540 window is centered on
the display (title bar at y 238 to 270 points), so that point, 960,254, was on the alert (830 to
1090 by 183 to 535), and the click gave the alert the keyboard. Klei's player puts the same window
at y 50, above the alerts. The menu bar keeps showing the app made frontmost while the alert has
the keyboard, which is why `front` agreed with the player. Cmd+Q then went to the alert. Neither
player shows a confirmation on Cmd+Q: both quit at once (U60 has no `Application.wantsToQuit`
handler), and so does ours. Nothing changed in the player.

**Fixes (runner).** `on-mac.sh quiet`, which every job runs first, turns the crash alerts off for
the lease (`com.apple.CrashReporter DialogType none`, undone by `wipe`) and closes
UserNotificationCenter's and SecurityAgent's windows left on screen. SecurityAgent ignores
SIGTERM while its prompt is up, so it gets SIGKILL, which cancels the request. `macos-input.py`'s
focus check now also requires the keyboard (the Accessibility focused application) at the
player, and it and the Cmd+Q check print who has the keyboard when they fail. The macOS input
workflow builds the helper from the tree, so the runners check the keyboard too.

**After** (`2026-12-02b/occlusion`, the same build plus these scripts): the occlusion stage passes
10 of 10 checks, the run with the skipping off 4 of 4. The focus check finds the keyboard at
ours with isFocused True, a click closes the video, and Cmd+Q quits with exit code 0 both times.
Visible 120.0 fps, covered 60.3 fps with 0 drawables asked for (609 skipped), uncovered 120.0 fps.
With the skipping off, covered stays at 120.0 fps. App Nap: ours 119.6 fps visible, 60.3 to 60.9
covered (vsync's 60 Hz pace) and 120.0 uncovered. Klei's player runs 112.3 to 115.3 fps covered.

**Open.** In both reruns that covered the window, the longest `nextDrawable` went from 13 to
18 ms visible to 1,028 ms at the moment the helper covered the window, before `occlusionState`
lost its visible flag (in the first run it stayed at 17 ms). The skipping then holds, but the
frame that covers the window waits out the layer's one-second timeout. Window placement differs
too: ours centers a 960x540 window on the display, and Klei's player puts it near the top (y 50).

**The covering frame, fixed** (a64dcea2f, results `2026-12-02m/occlusion`). The device thread now
asks for drawables through a thread of their own (`MetalDrawableFetch`) and waits at most 100 ms;
when none has come by then, the frame is committed without a picture and the drawable is the next
frame's. On the M2 the covering frame's `nextDrawable` still took 1,028 ms, on the fetch thread,
and the device thread's longest wait over the whole run was 100 ms (the log's "no drawable within
100 ms", once). The occlusion stage passed 11 of 11 checks, the new one being that the device never
waits more than 150 ms: visible 120.0 fps with a 12 ms longest wait, covered 60.3 fps with no
drawable asked for (611 skipped), uncovered 120.0 fps. With the skipping off, covered stays at
120.0 fps. App Nap: ours 60.2 to 61.0 fps covered, Klei's player 112.1 to 114.4.

### 19.9 Fullscreen and the window's style, ours as the original (M13, 2026-12-02)

`real-mac.sh fullscreen` (new): per player, a launch windowed at 1280x720, then
`Screen.SetResolution` to FullScreenWindow, MaximizedWindow and ExclusiveFullScreen at 1920x1080
(Windowed 1280x720 between them), Finder brought to the front and the game back while in
FullScreenWindow, the green button pressed twice (Accessibility's `AXFullScreenButton`),
Cmd+Ctrl+F twice and Cmd+F twice; then a launch that starts fullscreen from the prefs, with Finder in front and
back again. Each step reads the game's Screen values, its NSWindows from inside the process
(E2eDriver's new `mac.window`, the same code in both players: style mask, collection behavior,
level, title bar, the application's presentation options, the menus), the window server's view
(MacInput `windows`: layer, frame), Accessibility's (MacInput `ax`: AXFullScreen, the title-bar
buttons), whether the menu bar and Dock are on screen (MacInput `chrome`), and in a Space whether
the menu bar comes down with the pointer at the top of the screen, the front application and the
frames a second over 5 s. gamepolicyd's and GamePolicyAgent's log streams through the part
(`log stream --level debug`), which says when Game Mode turns on: "Found game ... labelReason=Plist
category type" when the game starts, then "Game mode status is now on" and "paused". The Mac's own
display, 1920x1080 at 120 Hz (1x). Klei's player and ours at 3fa117d45 in `2026-12-02c/fullscreen`.

**What Klei's Mac player does** (UnityPlayer.dylib built against the macOS 13.1 SDK; it names
`toggleFullScreen:`, `window:willUseFullScreenPresentationOptions:`, `setPresentationOptions:`):

| Step | Screen.fullScreenMode | Window | Presentation options | Menu bar, Dock | Game Mode |
|---|---|---|---|---|---|
| windowed 1280x720 | Windowed | titled (style 15), level 0, 1280x748 points (title bar 28), collection behavior 128 | 0 | shown | paused |
| FullScreenWindow | FullScreenWindow, 1920x1080 | a full-screen Space (style 16399), level 0, zoomed | 1034 | hidden | on |
| Finder in front | FullScreenWindow | its Space stays; the desktop's Space shows | (system 0) | shown | paused |
| back | FullScreenWindow | the Space again | 1034 | hidden | on |
| MaximizedWindow | MaximizedWindow, 1920x1080 | a full-screen Space, not zoomed | 1029 | hidden, shown at the pointer | on |
| ExclusiveFullScreen | ExclusiveFullScreen, 1920x1080 | as FullScreenWindow | 1034 | hidden | on |
| Windowed again (each) | Windowed, 1280x720 | its windowed frame back, at the same place | 0 | shown | paused |
| green button | MaximizedWindow, 1920x1080 | a full-screen Space | 1029 | hidden, shown at the pointer | on |
| green button again | Windowed | windowed | 0 | shown | paused |
| Cmd+Ctrl+F | Windowed | nothing happens: the menu bar has no Enter Full Screen item | 0 | shown | paused |
| Cmd+F (Window > Fullscreen) | FullScreenWindow, 1280x720 (the size it had) | a full-screen Space | 1034 | hidden | on |
| Cmd+F again | Windowed, 1280x720 | windowed | 0 | shown | paused |
| starts fullscreen | FullScreenWindow | a full-screen Space from the first frame | 1034 | hidden | on |

Presentation options 1034 are FullScreen, HideDock and HideMenuBar: the menu bar does not come
down when the pointer reaches the top of the screen (checked: none on screen with the pointer at
the top; in MaximizedWindow it comes down). 1029 are the system's own for a Space
(FullScreen, AutoHideDock, AutoHideMenuBar). Every fullscreen mode is a Space at level 0; no
window above the menu bar, no display capture. The game itself only asks for FullScreenWindow and
Windowed (GraphicsOptionsScreen); MaximizedWindow and ExclusiveFullScreen come from mods, `-window-mode`
or the green button. With Finder in front the game keeps drawing (111 to 114 fps at the menu, its
Space hidden) and stays FullScreenWindow; coming back is the Space again, without an animation
through the windowed frame. Game Mode followed the Space each time, within a second.

**The Window menu** is Unity's: Minimize (Cmd+M), Fullscreen (Cmd+F, Unity's `ToggleFullscreen:`),
Bring All to Front and the window; no Zoom, no Enter Full Screen. The system adds its tiling items
(Fill, Center, Move & Resize, Full Screen Tile) to both players' after a while.

**Where a window opens.** `real-mac.sh placement` (new): fresh profiles windowed at 960x540,
1600x900 and 1280x720, each quit through Application.Quit; then the 960x540 window moved to
200,300 (Accessibility's AXPosition), quit, opened again, and opened once more with
`-screen-width 1280 -screen-height 720`. Klei's player opens a window centered across the display
with its frame's top 20 points below the menu bar's bottom: 480,50, 160,50 and 320,50 (frames
960x568, 1600x928, 1280x748) on the 1920x1080 display with its 30-point menu bar. It saves no
position until the window is moved; then `Screenmanager Window Position X/Y` (200, 300: the
frame's top left in global points) in its user defaults, and the next launch opens there. A saved
frame that would end below the work area (the Dock's top, 990) is moved up to end at it: the
1280x748 frame opened at 200,242, which it saved again. (The game then applied its own saved
960x540 there, and the window went to 360,262, centered across its old frame; ours keeps the top
left on a resize, 200,242: not matched.) A second display was not tried. Ours centered the window
on the whole display (960x540 at 480,242) and saved no position (`ScreenManagerPrefs` left it out
on every platform).

**Ours before** (`mac-retina`, §19.7): FullScreenWindow and ExclusiveFullScreen were GLFW's
monitor window (borderless, level 25, over the menu bar), reported FullScreenWindow for both;
MaximizedWindow a zoomed window (1920x928 under the menu bar, measured at 3fa117d45, whose first
take on this left it alone); the title bar 32 points, collection behavior 132; Cmd+Ctrl+F
entered a Space through GLFW's Window menu, where AppKit adds Enter Full Screen.

**Changed (the macOS host).**
- Every fullscreen mode is a full-screen Space (`MacFullScreen`: `toggleFullScreen:` on the GLFW
  window, which stays titled): FullScreenWindow and ExclusiveFullScreen with presentation options
  1034 (the window delegate's `window:willUseFullScreenPresentationOptions:`, added to GLFW's
  delegate class; `setPresentationOptions:` when the window is already in a Space), and rendering
  at the size asked for, as before; MaximizedWindow with the system's 1029. ExclusiveFullScreen is
  reported as asked. A start in any of them opens the window where a windowed one would, then
  enters the Space. Leaving one waits for AppKit's animation back to the windowed frame, then
  applies the size asked for.
- A Space entered or left from outside the game (the green button)
  is a mode change: MaximizedWindow in, Windowed out, as the original reports.
- The collection behavior is FullScreenPrimary alone (128, GLFW's 132 had Managed).
- The Window menu is the original's: GLFW's Zoom and AppKit's Enter Full Screen items removed
  (again each poll when AppKit adds them back, a count check otherwise), Fullscreen (Cmd+F)
  added; it toggles a fullscreen window at the size rendered and the window it was.
- The title bar: the executable records SDK 13.1, Klei's player's (`vtool` after the link in
  `build-mac.sh`, checked in `build-native-host-mac.sh`), and AppKit gives it the window style from
  before macOS 26: 28 points, as the original's. `UIDesignRequiresCompatibility` in the embedded
  Info.plist changed nothing, in a bundle either (32 points both ways).
- Placement: centered across, 20 points below the menu bar, or at the saved position moved up
  above the Dock, which is saved once the window has moved (`Screenmanager Window Position X/Y`,
  macOS only).

**After (ours at 0fc258549, `2026-12-02h/fullscreen` and `placement`, Klei's in the same run).**
Every row of the table above reads the same in ours: the mode, Screen size, style mask, level 0,
collection behavior 128, the title bar (28 points, frame 1280x748 at 320,50), the presentation
options (1034 and 1029), the menu bar and Dock on screen or not, the menu bar at the pointer in
MaximizedWindow only, the Window menu (with the system's items later), Cmd+Ctrl+F doing nothing
and Cmd+F toggling a 1280x720 fullscreen window. The placement steps read the same windows and
saved positions, but for the resize noted above. Left: `currentSystemPresentationOptions` reads
1024 in ours where the original's reads 1034 (the menu bar still stays up), and AppKit's
`isZoomed` is false for ours' Space window. With Finder in front ours drops to 60 fps (61 against
the original's 111 to 114): its occluded window paces at 60 (§16.13 #1), the original keeps
drawing.

**Game Mode needs a bundle.** gamepolicyd decides at the process's birth from its Launch Services
record. Klei's player is "Found game ... labelReason=Plist category type". Ours, an executable
outside any bundle, is registered as BackgroundOnly with no category: the embedded
`__info_plist` (§16.10) gives the bundle identifier to CFBundle but nothing to Launch Services,
and Game Mode never turned on, Space or not. The same build copied into an `OniMoono.app`
(`Contents/MacOS/` the publish, `Contents/Info.plist` the embedded one with `CFBundlePackageType
APPL`) is "Found game ... labelReason=LSSupportsGameMode (Info.plist)", and Game Mode goes on and
off with the Space as the original's (`2026-12-02e`). It does when launched through a symbolic
link to the bundle's executable too (`2026-12-02g`): the kernel's path is the bundle's. So a
`player/OniMoono.app` with `player/OniMoono` a link to its executable would keep every path that
starts ours (Steam's launch option, the setup scripts, the loader) and give Game Mode; the
release archive, the Workshop item and the loader's copy would have to keep the link (or the
launch option name the bundle's executable). Done since without the link (below).

**The bundle, shipped (M13 follow-up).** `scripts/build-native-host-mac.sh` writes
`player/OniMoono.app` beside `player/OniMoono` (ARCHITECTURE §2, "The macOS app bundle"):
`Contents/Info.plist` (the embedded one with `CFBundlePackageType APPL`), `Contents/MacOS/OniMoono`
and `Contents/MacOS/Restarter` (both our executable) and the ad-hoc seal. `player/OniMoono`, which
every way of starting ours still names, replaces itself (`execv`) with the bundle's executable at
its start; that one takes the folder holding the bundle as the player's. Why this layout:

- No symbolic link anywhere, so nothing depends on what the release archive (Python's tarfile),
  SteamPipe or the installs' copies (`PlayerFiles.Copy`, plain files by the manifest) do with
  links. The four files are plain files with their signatures inside them; the copies' lost
  executable bits come back as the player's own do (the loader and installer mark every Mach-O
  file, `OniMoono.sh` the bundle's two).
- The player stays where it was: launch options already pasted, the entry point's
  `player/VERSION/OniMoono`, `AppContext.BaseDirectory`, the libraries beside `libhostfxr.dylib`
  and the crash window's SDL are unchanged. The whole player inside `Contents/MacOS` would have
  moved all of them, and would have given macOS's first-launch scan a 230 MB bundle to read.
- `execv`, not a child: the process id, arguments and environment stay, so Steam, the entry
  point's wait and the crash watcher see the process they started; the kernel's path is the
  bundle's, which is all gamepolicyd reads, as through the link in `2026-12-02g`.
- The game's `App.Restart` starts the Restarter beside the process's executable, now
  `Contents/MacOS`. A script there cannot be sealed (its signature would live in extended
  attributes, which archives drop), and unsealed the bundle failed `codesign --verify` ("invalid
  Info.plist": the copy's signature binds the embedded plist), though it ran. So the Restarter in
  the bundle is our executable too, which named Restarter runs `player/Restarter` in its place,
  and the bundle is sealed: `codesign --verify --strict --deep` holds for it and each file.

**Checked on the Mac** (`real-mac.sh bundle`, scripts/real-mac/bundle.sh with
scripts/mac-bundle-check.py; `2026-12-02l`, `o`, `p` and, with the launch fix below, `v`). The bundle: the four files, no
extended attributes, the seal valid; Launch Services' record (`lsregister -dump`) an application
(`kLSBundleClassApplication`, item flags `application`, not BackgroundOnly) of category
`public.app-category.games`, more flags `supports-game-mode`. Each start below, 1920x1080 in a
full-screen Space but the last: the game's process runs from `OniMoono.app/Contents/MacOS`
(`proc_pidpath`; `Environment.ProcessPath` the same), lsappinfo has it as a Foreground application
with our bundle identifier, gamepolicyd "Found game ... labelReason=LSSupportsGameMode
(Info.plist)" for its pid, then "Game mode status is now on":

| Start | Game Mode |
|---|---|
| `player/OniMoono` directly | on |
| Steam's form, `/bin/sh -c '"…/player/OniMoono" … -- "…/Oxygen Not Included"'` | on |
| a release's layout after `setup.sh`, by the launch option it printed | on |
| a versioned install's entry point (`ROOT/OniMoono`, `player/VERSION`, `state/current`) | on |
| the bundle's executable itself, windowed | found a game; off (windowed, as the original) |

App.Restart (`scripts/check-restart.sh mac`, new: a player folder and a versioned install,
started as Steam starts them, the game under a "Program Files (x86)" path, game arguments with a
space, a quote and a backslash): 25 of 25, the Restarter found in `Contents/MacOS`, the second run
from the bundle (the version's, chosen again, for the entry point) with the same arguments. The
crash watcher from the bundle (`2026-12-02p`): a native crash in the game recorded in Player.log,
the watcher (the bundle's executable) became the crash window with SDL from the player's folder,
SIGTERM closed it and the watcher ended with the game's 139. `check-native-crash.sh mac` on the
debug player with its bundle (`real-mac.sh bundle --crash`, `2026-12-02o`): 135 checks passed
(crashes, fast fails, hangs, dumps, the offscreen windows); its upload stub, a local Python HTTP
server, did not start on this Mac, which ended the script before its live window step, the one
covered above. Steam itself is not tried (the hands-on test with the user is later).

**AppKit's launch of a bundled application.** The first perf runs from the bundle never reached
their first frame (`2026-12-02s`, `t`, `w`), where the same build without the bundle loaded the
colony (`x`). `sample` of the stuck main thread: glfwInit, `-[NSApplication run]`, the launch's
open-application Apple Event, `_reopenWindowsAsNecessaryIncludingRestorableState`,
`runModalForWindow:`: after runs that ended killed, AppKit asked whether to reopen the windows of
the application that "quit unexpectedly", in a modal alert, and waited there. An executable
outside a bundle never gets that. The player now registers `ApplePersistenceIgnoreState` YES
before glfwInit (and `NSTreatUnknownArgumentsAsOpen` NO, as SDL does, so a path on the command
line is never a document to open), and the runs after it start as before (`2026-12-02v` with the
state of the killed runs still there; `real-mac.sh bundle` now also starts the game once right
after its crash test).

**Frame rate**, the same `perf` as above from the bundle (the rebased build with the fixes,
`2026-12-02w`; Game Mode on): 63.51 fps, p50 15.49 ms, p99 21.23 ms, 1% low 47.1 fps, load 5.8 s,
start-up 8.29 s. No worse than the rows above (61.03 fps from the morning's bundle; this build
also has §22's thread classes).

**Thread classes (§22) from the bundle** (`real-mac.sh qos`, `2026-12-02u`): the game a foreground
application with our bundle identifier, full screen; powermetrics still counts no time at
user-interactive (main and Metal threads ask for it): 3,139 ms a second at user-initiated, 0 at
user-interactive (with the classes off, 99 and 0). So the bundle is not what caps it.

**Frame rate.** `perf --saves 2minnow --windows 8 --startup-launches 1 --players ours`, fullscreen
1920x1080 at speed 3, five windows of 600 frames after three left out, the 120 Hz display:

| Ours | fps | p50 ms | p99 ms | 1% low fps | load s | start-up s |
|---|---|---|---|---|---|---|
| GLFW's fullscreen window (`2026-12-02/perf`, the morning's build, 12 windows) | 60.14 | 16.42 | 22.25 | 44.9 | 6.0 | 8.37 |
| a full-screen Space, no Game Mode (0fc258549, `2026-12-02h/perf`) | 60.97 | 16.07 | 22.15 | 45.1 | 6.0 | 8.19 |
| a full-screen Space from the bundle, Game Mode on (0fc258549, `2026-12-02i/perf`) | 61.03 | 16.12 | 22.32 | 44.8 | 5.7 | 8.29 |

No worse in a Space; Game Mode (on through the measured launch: gamepolicyd "Game mode status is
now on" at 16:17:54, paused at the quit) changes nothing measurable for this colony on an idle
Mac, as expected: it lowers background work, of which there is little here.

### 19.10 Shipping master measured again (2026-12-03)

The first numbers (§19.6, `2026-12-02/perf`) came before the Metal pass merge (§20.1), the
display check, the input-method and modifier-key changes and the render-path caching. The same
`perf` on master e4af855b1, ours only, the late-game colony (cycle 17,077, 22 Duplicants) at 1920x1080 full screen,
speed 3, 9 windows of 600 frames kept (`2026-12-03k/perf`):

| Ours | fps | p50 ms | p99 ms | 1% low fps | load s | start-up s (second launch, 3) |
|---|---|---|---|---|---|---|
| 2026-12-02, the morning's build | 53.09 | 17.30 | 30.21 | 33.1 | 13.7 | 8.24 |
| e4af855b1 | 57.52 | 16.05 | 28.85 | 34.7 | 13.4 | 8.25–8.27 |
| e4af855b1, started as an app (§22) | 57.82 | 15.93 | 28.68 | 34.9 | 13.1 | 8.16–8.26 |

No regression: 8.3% more frames, the p99 frame 1.4 ms shorter, load and start-up unchanged.
The windows spread from 55.9 to 58.4 fps. One run each; Klei's player was not run again (9.34
fps on this colony, §19.6).

**Snow in Klei's Mac player (#164).** Decor Pack S's snow machine as in
`tests/e2e/mods/3390581599-decor-pack-s-snowfall.yaml` (early-base, the machine powered, 25
seconds at speed 1, the camera at cell [114, 208], orthographic size 3), both players on Metal
at 960x540, four captures each (`2026-12-03k/snow`). Klei's player on Metal draws the flakes
crisp, with no halo, as its Windows (Direct3D 11) player does, and ours matches it: the same
flake shapes and brightness, 24 particles in each. The bloom halo is the Linux original's
alone (GL, docs/ARCHITECTURE.md's particle notes).

### 19.11 Steam on the Mac, hands-on (M13 item 8, 2026-12-03)

The user signed in to Steam on the Mac (Homebrew's Steam cask, over VNC and then the Steam
Mobile App's QR code) and Oxygen Not Included installed from the library. The rest was driven
from here: games started with `steam://rungameid/457140`, keys through `tools/MacInput`, the full
screen button through Accessibility. Evidence is in `out/real-mac-results/2026-12-03-steam/`
(local only: the overlay capture shows the account's friends).

| Check | Result |
|---|---|
| Klei's game from Play | Reached `-- MAIN MENU --`, with the account's 36 subscribed Workshop items downloaded and installed by the game. |
| Workshop item and quarantine | Steam's downloads under `steamapps/workshop/content/457140` (712 files, the Moono item included) carry no `com.apple.quarantine`, and neither does the game; they carry only `com.apple.provenance`, which Gatekeeper does not act on. A Mac player in the item would start without a prompt. The public item has no `osx-arm64` folder yet, so the player came from `setup.sh` on a source copy. |
| Launch option via Play | `setup.sh` printed `"…/out/player/OniMoono" -- %command%`; set in `localconfig.vdf` with Steam closed, Play started ours. Steam expands `%command%` to the game's `.app` bundle (not its executable); ours logs "launch: from Steam's launch options" and restarts itself with the bundle. This settles §4.3's open question. |
| Overlay | `gameoverlayrenderer.dylib` from Steam's bundle is loaded into ours; Shift+Tab opens the overlay over the Metal window (friends, game overview, Back to Game) and closes it again. |
| Steam Cloud | The account's cloud saves were downloaded to `cloud_save_files/<steam id>/` and ours offered "Resume Game" from them. A test save added while ours ran was uploaded when it quit: "Upload OK … result OK" in `cloud_log.txt`, and `remotecache.vdf` lists it with its SHA-1. The test save was deleted afterwards. |
| Game Mode | Ours started from Play and switched to full screen: `gamepolicyd` logged "Game mode enabled" and "Game mode status is now on", and the power log "Sent game mode notification to submodules: 1". |
| Crash report with its dump | `--test-native-crash main` from the Steam install: the crash window showed "SIGSEGV (invalid memory access) in libsystem_platform.dylib" with the dump offered (7.0 MB), and `crash-20261203-032355.dmp` (7,200 KB) was written beside Player.log. "Send without a GitHub account" is not shown for a build from source (`cu_target_for`: not a release); the upload with a Mach-O dump was not tried here (production accepts it, §14.3). |

**Sign-out.** Steam's Account → Sign Out… was opened through Accessibility (its menu bar is
native AppKit), but its confirmation is in Steam's Chromium window, which took neither the
synthetic keys nor Accessibility. The account's device page lists the Mac under the signed-out
devices; Steam was then quit and its saved login (`config/loginusers.vdf`, `config/config.vdf`,
`local.vdf`) deleted. The full wipe was dropped by the user (nothing private on the Mac).

Two things learned on the way:
- Restarting Steam after a TERM signed it out; the second sign-in, with "Remember me", kept the
  session. Edit `localconfig.vdf` only with Steam closed, or Steam writes its copy back.
- Synthetic mouse events stopped reaching the window server partway through the session (the
  pointer stayed put; `macinput access` still reported every permission), while key events
  reached the frontmost application. Accessibility actions kept working, which is part of why
  the crash window gained Accessibility elements (§26).

## 20. M13: the real-GPU profile (item 3, 2026-12-02)

**Question.** What a frame costs the GPU on a real Apple GPU (M2, macOS 27, 1920x1080 at
120 Hz), pass by pass, and whether any of it is Metal-specific waste in our device: the
"main: gpu 9.49" row, texture uploads at 2.17 ms a frame, drawable waits, redundant encoders,
load and store actions, memoryless candidates.

**Method.**
- `real-mac.sh profile --xctrace` (§19) on 2minnow, ours, fullscreen 1920x1080, speed 3: a
  6-minute frame stats launch, a launch with `sample` (30 s) and dotnet-trace (45 s), and a
  launch with a 15 s Metal System Trace a minute into play.
- A rerun (`--date 2026-12-02b profile --xctrace --xctrace-original --no-sampled`) with the
  encoders labeled by their pass (`ONI_METAL_PASS_LOG=1`, 2925fdda4: the encoder's label is
  `#index 'target'`, and every 600th frame's passes are logged with their attachments, draws,
  indices and programs), and a Metal System Trace of Klei's player on the same colony
  (`--xctrace-original`).
- The traces' `metal-gpu-intervals` tables, exported on the Mac with `xcrun xctrace export
  --xpath` and summed by encoder label and channel (vertex, fragment, compute) over the frames
  of the 15 s.

**What "main: gpu" is.** Each finished command buffer's GPUEndTime − GPUStartTime, summed
and divided by the frames presented: the GPU's busy time, not a wait of the main thread. It
comes in the main thread's frame stats line, so `frame-split.py` listed it as a main phase; it
is now "gpu: command buffers". The main thread waited 0.07 ms a frame for the device. The trace
agrees: ours' encoders took 7.4 ms of fragment, 2.0 ms of vertex and 0.06 ms of compute time a
frame (the stages overlap), and the GPU sat in its maximum performance state for 13.6 s of the
15 s. At 76 fps the GPU is busy about 70% of the time and the main thread nearly all of it, so a
GPU change does not move this colony's frame rate at 1080p.

**Where the GPU's time goes, ours against Klei's player** (ms a frame, the labeled trace; one
frame's passes are 42 render passes and one uploads blit encoder; Klei's player labels its
encoders by Unity's own stages and ran the colony at 21 fps):

| Pass | ours: vertex | ours: fragment | Klei's player |
|---|---|---|---|
| `MRT0`, the world (1,239 draws, 1.56 million indices; BatchedAnimation 828, TiledBlock 102, Substance 100) | 1.65 | 2.81 | RenderForward.RenderLoopJob: 1.76 vertex, 3.20 fragment |
| `MRT0` again, Klei/Liquid (one full-screen draw) | 0.01 | 1.32 | CommandBuffer.BeforeForwardOpaque: 1.35 fragment |
| LightBufferCompositor into `TempBuffer 2` | 0.01 | 0.63 | (in Graphics.Blit) |
| about 13 one-draw full-screen passes (BlitCopy, FullScreen, bloom, FogOfWar, ClusterCover, color correction) | 0.08 | 1.9 (0.07 to 0.17 each) | Graphics.Blit, 21 a frame: 0.19 vertex, 2.34 fragment |
| `LightBuffer` (50 draws) | 0.01 | 0.13 | |
| the back buffer's UI (status items, text) | 0.02 | 0.30 | Drawing: 0.13 |
| the 12 simulation textures (722x304) and FlowOffsetTexture | 0.04 | 0.10 | |
| three clear-only passes | 0.05 | 0 | Drawing (Clear), Graphics.Blit (Clear): 0.05 |
| the drawable (the picture drawn over it) | 0.01 | 0.08 | |
| texture uploads (blits) | | 0.06 (compute) | 1.4 (compute, about 20 upload encoders a frame) |
| **all** | **2.0** | **7.4 + 0.06** | **2.0 vertex, 7.1 fragment, 1.6 compute** |

The world pass is the GPU's largest cost in both players, with the same vertex load (the batched
animation's 1.56 million indices) and less time in ours. Unity's labels do not name the
other passes one by one; where its stages can be matched (the full-screen blits, the clears),
ours costs the same or less.
Unity spends 1.4 ms a frame of GPU compute on its texture uploads, where ours' blits from shared
staging take 0.06 ms.

**Texture uploads, 2.17 ms a frame of the Metal thread.** About 245 uploads a frame, 240 of them
of changed rows (`UploadChanged`, as every device: rows compared with the copy kept, the changed
ones copied to staging and to the copy, one blit). The game writes them each frame: the batched
animation's data textures (`KAnimBatch.UpdateDirty`, 1.9 s of the main thread's 45 s in the
trace) and `PropertyTextures.LateUpdate` (2.0 s). In `sample`, uploads were 1,040 of the Metal
thread's 2,475 busy samples; about three quarters of those are managed compares and copies, a
quarter (249) AGX encoding `copyFromBuffer:…toTexture:`. Not a cost that holds the frame: the
Metal thread is busy 5.2 ms of 13 ms on its own core, and the main thread does not wait for it.
Shared-storage textures written with `replaceRegion` would save the blit encoding (about 0.5 ms
of the Metal thread) but need a texture per frame in flight to stay safe, so the copies stay.

**Drawable waits.** `nextDrawable` took 0.03 ms a frame. The trace's `ca-client-buffer-wait`
table has three intervals in 15 s, all at its start. None in the steady state.

**Load, store and memoryless.** The pass traffic counts, parsed now: 264 MB loaded and 384 MB
stored a frame, 62 MB of depth stores never read, 2.8 passes a frame with depth attached and
unused (29 MB). The bytes overstate the cost: the clear-only passes store 8 to 18 MB each in
0.01 to 0.03 ms (Apple's GPUs compress a cleared surface), and the one-draw full-screen passes
take 0.07 to 0.17 ms each with their loads. Leaving out the loads of the full-screen blits that
overwrite every pixel would save part of those 1.9 ms, at most about half. It needs proof that
the draw covers the target (viewport, scissor, no blending, a full color mask and no
`discard_fragment` in its program), and the GPU is not the limit at 1080p, so it was not done.
No memoryless candidate: `MRT0`'s depth is loaded again by `MRT0_Copy` and the Liquid pass,
`TempBuffer 1`'s by the passes after its clear, and the game makes no multisampled texture.

**Redundant encoders.** One render pass a target change and one uploads blit encoder a frame;
the three clear-only passes (an unnamed 1920x1080 target and `TempBuffer 1` twice) cost 0.05 ms
in all and keep the game's clears.

**Changed** (1202d29e8, 2925fdda4, ce075798c):
- The Metal, Vulkan and Direct3D 11 frame counters are formatted in the invariant culture. The
  Metal thread is ours and took the Mac's locale (French on the rented Mac), so the counts read
  "passes with depth unused 2,8", and `results.py`'s pass traffic found 0 lines. `results.py`
  also reads the comma form.
- `ONI_METAL_PASS_LOG=1`: encoders labeled by pass, a frame's passes logged every 600 frames.
- `real-mac.sh profile --xctrace-original` traces Klei's player too; `--no-sampled`; dates with
  a letter for reruns; frame-split's GPU row renamed.

**Before and after on the Mac** (6-minute frame stats launches, ms a frame, medians of the
60-frame windows; the after launch is the same build with the changes above, the pass log off):

| | first run | rerun (2026-12-02b) |
|---|---|---|
| frames in 360 s | 27,474 | 25,019 |
| frame (sum of the main thread's phases) | 12.83 | 14.14 |
| main: update + late | 9.86 | 10.90 |
| main: render | 2.71 | 2.95 |
| gpu: command buffers | 9.49 | 9.99 |
| Metal thread busy | 5.21 | 5.46 |
| texture uploads | 2.17 | 2.21 |
| pass traffic lines parsed | 0 | 407 |

Nothing in the changes touches the game's code or a pass, and every main-thread phase moved by
the same 10%: the two launches' spread on the Mac. During the rerun's trace, WindowServer drew
3 ms of GPU work a frame against 0.6 ms in the first, so something else was on screen. No
frame-time change was made, so no perf comparison was run.

**On a 2x display.** The retina part's BetterDisplay display ("OniRetina": 1920x1080 points,
3840x2160 pixels, 60 Hz, made the main one), with `real-mac.sh perf --display 2x --frame-stats`
and `profile --display 2x --size 3840x2160 --xctrace --xctrace-original` (session 2026-12-02g).
2minnow at speed 3, fullscreen, PerfProbe's 12 windows of 600 frames, the first 3 left out:

| Fullscreen size | ours: fps, p50, p99, 1% low | Klei's player: fps, p50, p99, 1% low | ours' limit |
|---|---|---|---|
| 1920x1080 (scaled to the 3840x2160 drawable, as the original) | 63.2, 15.6 ms, 22.0 ms, 45.5 | 20.6, 47.0 ms, 69.2 ms, 14.5 | the main thread (15.6 ms a frame; GPU 9.75 ms) |
| 3840x2160 | 37.5, 26.2 ms, 55.9 ms, 17.9 | 19.3, 51.0 ms, 71.4 ms, 14.0 | the GPU |

At 3840x2160 the GPU is busy 99% of the time in the trace (991 ms a second, all channels), the
Metal thread waits 18.7 ms a frame for `nextDrawable` and the main thread 9.2 ms in `present`.
The frame stats' "gpu: command buffers" reads 35 ms a frame there, more than the frame: the
command buffers' GPU times overlap once the GPU is full, so the sum stops being the GPU's time.

GPU time a frame at 3840x2160, from the labeled trace (ours 577 frames in 15 s, Klei's 249):

| | ours | Klei's player |
|---|---|---|
| the world (`MRT0`; RenderForward.RenderLoopJob) | 2.97 vertex, 9.74 fragment | 1.72 vertex, 10.0 fragment |
| Klei/Liquid (BeforeForwardOpaque) | 4.70 | 4.65 |
| the rest: full-screen post passes, UI, the picture to the drawable | 11.4 fragment | 9.4 fragment (Graphics.Blit 8.35, Drawing 0.45) |
| all | 25.8 fragment, 4.05 vertex | 24.1 fragment, 2.55 vertex |

Both players also show about 2 ms of compute a frame for their upload blits: the uploads'
command buffer runs beside the previous frame's fragment work, and its time stretches with it
(0.06 ms at 1080p). Ours spends about 3 ms a frame more of the GPU than Unity here: 1.25 ms of
vertex time in the world pass (equal at 1080p, so the tiling of the 4K pass, not the vertex
shaders) and about 2 ms in the full-screen passes and UI, of which 0.29 ms is our picture drawn
into the drawable, a pass Unity does not make.

**The full-screen blits' loads, tried and not kept.** Two changes, both exact:
- A pass that `Graphics.Blit` starts left its colors unloaded (DontCare) when the draw provably
  writes every texel: the quad over the whole target with the viewport all of it and no
  scissor, a vertex position that is Unity's UnityObjectToClipPos and nothing else (checked on
  the MSL), no `discard_fragment`, an output per color, no blending, every channel written, no
  culling, no depth or stencil test, one sample.
- A pass whose first draw does not use depth, with the depth to be loaded, left the depth
  attachment out (a later draw that uses it would end the pass and load it).

At 3840x2160 the first applied to 6 passes a frame (`MRT1_Copy`, `TempBuffer 2` and `4`,
`bloom_source`; about 200 MB of loads a frame), the second to none: the passes that load depth
(`MRT0_Copy`, `TempBuffer 1`, `CameraScreen`, the back buffer) draw with a depth test. Same build,
`ONI_METAL_LOAD_ALL=1` for the other side:

| 3840x2160 on the 2x display | loads skipped | every load (as before) |
|---|---|---|
| fps | 37.54 | 37.46 |
| p50, p99 | 26.26 ms, 55.79 ms | 26.25 ms, 55.85 ms |
| 1% low | 17.9 | 17.9 |
| gpu: command buffers | 35.3 | 36.1 |

No measurable gain: the cost of these passes is their shading, not their loads, on a GPU that
compresses and caches the attachments. The change is parked on the local branch
`metal-load-skip` and not merged.

**What is left.** On a Retina display at its full resolution ours is GPU-bound at about twice
Klei's player's frame rate (the original is held by its main thread). Unity's own renderer
spends 3 ms a frame less of the GPU there. The places to look: the 4K world pass's vertex
(tiling) time, which may depend on its attachments' bytes a pixel (two colors and
Depth32Float_Stencil8), and the separate pass that draws the picture into the drawable, which
could be the back buffer's last pass when the sizes match.

### 20.1 Unity's passes against ours at 3840x2160 (2026-12-02s)

**Question.** Where ours spends about 3 ms a frame more of the GPU than Unity's player at
3840x2160 on the 2x display, and what Unity's Metal renderer does differently pass by pass:
formats, storage modes, sample counts, load and store actions, attachments, draws.

**Method.** Metal System Trace exports no attachments, so a small `DYLD_INSERT_LIBRARIES`
library on the Mac (never committed; Klei's player is ad hoc signed without the hardened runtime)
swapped `renderCommandEncoderWithDescriptor:`, `endEncoding`, the draw calls, the encoders'
deferred `set…StoreAction:` calls, `newTextureWithDescriptor:` and the drawable's `present`,
and logged every pass of a 0.2 s window (a file the job touched after three PerfProbe windows)
in both players, 2minnow at speed 3, fullscreen 3840x2160. The traces' GPU intervals were
averaged per pass over the frames whose pass sequence is the most common one.

**What Unity's player does** (Unity 6000.3, the frame's 38 render encoders):
- Formats: the same as ours where it counts. The world's `MRT0`, `MRT1` and every depth
  surface are RGBA8 and **Depth32Float_Stencil8 in one texture** (fmt 260, private), as ours;
  the light buffer RGBA16Float at the drawable's size, as ours. Its default render textures are
  BGRA8 where ours are RGBA8. No memoryless texture, no multisampling, one sample everywhere.
- Storage: its color render textures are **shared**, depth private; ours are all private.
  Tried in ours (`ONI_METAL_RT_SHARED=1`, the same build): 38.14 fps against 38.02, the same.
  Not kept.
- Loads: `DontCare` for the colors of most Graphics.Blit passes (the 4K `ImageEffects Temp`
  targets, bloom), as the parked `metal-load-skip` branch did, without a gain (§20).
- Stores: every store action is left to the pass's end (`MTLStoreActionUnknown`) and set
  then; every attachment is stored, except the back buffer's depth and stencil at the frame's
  last pass (`DontCare`).
- **Passes**: the cameras that draw into `CameraScreen` after the cluster cover share one
  encoder (126 to 136 draws), and the back buffer is one encoder (the blit of the camera's
  picture, then the UI, about 160 draws). Ours made three passes of the first (the cluster
  cover's blit, then a pass started by a depth clear with no draws, then the status items and
  UI with another depth clear) and two of the second (the blit, then the UI after a depth
  clear). Each extra 4K pass stores and loads a color and a 5-byte depth surface again.
- The back buffer is a texture of its own (`DrawableProxy`, BGRA8, shared) copied to the
  drawable by a blit encoder (about 0.6 ms of compute at 4K, beside the next frame's work). So
  Unity pays for the copy as ours does with its 0.29 ms draw over the drawable: drawing the last
  pass into the drawable would go further than Unity and was not done.

**The vertex time was the GPU being full.** At 3840x2160 ours' world pass took 2.97 ms of
vertex time against Unity's 1.72, equal at 1080p. Ours is GPU-bound there and Unity's player is
not (19 fps, held by its main thread), so ours' tiling ran beside the previous frame's
fragment work and was stretched by it. Ours capped at 19 fps (`--max-frame-rate 19`) took
1.63 ms, Unity's 1.67. The world pass's attachments cost nothing extra.

**GPU time a pass, ms a frame at 3840x2160** (fragment unless noted; ours' passes as the pass
log names them; Unity's matched by order and draws):

| Pass | Unity's player | ours before, uncapped | ours after, uncapped | ours after, capped at 19 fps |
|---|---|---|---|---|
| the world (`MRT0`), vertex | 1.67 | 3.10 | 4.11 | 1.63 |
| the world (`MRT0`), fragment | 9.47 | 9.75 | 9.84 | 9.43 |
| Klei/Liquid into `MRT0` | 4.65 | 4.70 | 5.00 | 4.62 |
| `LightBuffer` (50 draws, RGBA16Float) | 0.43 | 0.70 | 0.46 | 0.49 |
| LightBufferCompositor (`TempBuffer 2`) | 1.85 | 2.03 | 2.04 | 1.98 |
| `MRT0_Copy`, `MRT1_Copy` | 0.40, 0.19 | 0.51, 0.20 | 0.49, 0.19 | 0.42, 0.19 |
| four full-screen blits (FogOfWar and copies) | 0.41 each | 0.41 each | 0.45 each | 0.38 each |
| `CameraScreen` after the cluster cover | 0.79 (one pass) | 1.22 (three passes) | 0.95 (one) | 0.75 (one) |
| the back buffer | 1.12 (one pass) | 1.60 (two passes) | 1.13 (one) | 1.09 (one) |
| the picture into the drawable | (a blit, compute) | 0.35 | 0.34 | 0.29 |
| **all** | **23.6 fragment, 2.5 vertex** | **25.9, 4.1** | **25.7, 5.2** | **23.6, 2.4** |

The uncapped columns are of a GPU that is full: every pass stretches with what runs beside it,
so they compare with each other loosely and not with Unity's. Capped, ours spends the GPU time
Unity's player spends, pass for pass.

**Changed** (`MetalPassMerge.cs`; `ONI_METAL_PASS_MERGE=0` turns all three off):
- A render pass stays open when the target changes, until something else is encoded (a draw
  or clear into another target, a blit, an upload into a texture the frame used, a readback,
  the present); a target set back to the same attachments (textures, levels, resolve targets,
  depth, samples, size, row order) takes it back. Nothing is encoded in between, so the order
  of the GPU's work is the same.
- A depth-only clear into an open pass whose depth is Depth32Float or Depth32Float_Stencil8 is
  a draw over the whole target (a triangle at the reversed clear depth, depth Always and
  written, stencil replaced with 0, no color written, no depth bias, viewport and scissor the
  whole target and set back after): what the clear load action leaves. A float depth from the
  vertex stage is stored as it is; a Depth16Unorm one would be rounded, and a color clear
  still ends the pass and goes in as the next pass's load action.
- The back buffer's depth and stencil are stored unless the present ends the pass (their store
  action set at the pass's end, as Unity's player does).

42 render passes a frame became 38; the frame counts' attachments loaded went from about
1,020 to 850 MB a frame and stored from 1,500 to 1,205 MB. A device scene
(`depth-clear-between`) draws a depth and stencil clear between draws into one target; the
scenes pass with Metal's API validation, merged and not, and match each other pixel for pixel
on the Mac. `render-smoke.py` (menu, colony, late colony) passes with API and load action
validation both ways, and its captures match within CI's level (the animated menu and colony
differ between any two launches).

**Before and after on the Mac** (the same build, `ONI_METAL_PASS_MERGE=0` for before; PerfProbe's
12 windows of 600 frames, the first 3 left out; 2minnow at speed 3, fullscreen):

| | merged | before |
|---|---|---|
| 3840x2160 on the 2x display: fps, p50, p99, 1% low | 38.02, 25.97 ms, 54.42 ms, 18.4 | 36.87, 26.83 ms, 56.64 ms, 17.7 |
| 1920x1080 on the 2x display (scaled): fps, p50, p99, 1% low | 64.40, 15.30 ms, 21.35 ms, 46.8 | 63.87, 15.42 ms, 21.72 ms, 46.0 |
| 1920x1080 on the 1x display: fps, p50, p99, 1% low | 62.52, 15.69 ms, 22.61 ms, 44.2 | 61.41, 15.99 ms, 22.64 ms, 44.2 |

At 3840x2160 the frame is 0.86 ms shorter at the median (3%); at 1920x1080 the main thread
holds the frame and the change is within the launches' spread; native 1920x1080 on the 1x display is not worse.

**What is left.** Capped to the same frame rate, ours and Unity's player spend the same GPU
time a frame at 3840x2160, so the 4K frame rate is now Unity's renderer's cost: about 26 ms of
the M2's GPU a frame, 38 fps. Going lower means less work than Unity does: the 0.29 ms
picture into the drawable (rendering the back buffer into the drawable when the sizes match),
and the blits' DontCare loads (no gain measured).

## 21. arm64 fast paths (2026-12-02)

**Question.** Which of our hand-vectorized paths are x86-only, so scalar on Apple Silicon, and
which of them pay to port?

**The sweep.** `System.Runtime.Intrinsics.X86` (Sse*, Avx*, Bmi*, Popcnt, Lzcnt, Fma), and
Vector256 or Vector512 paths without a 128-bit fallback, in `src/`:

| Where | x86 path | arm64 before | Hot? | Now |
|---|---|---|---|---|
| `Matrix4x4` × `Matrix4x4` | scalar | scalar | no: `op_Multiply` 0.02% of the colony's main thread | two rows at a time in Vector128<double> with fmla, x64 too |
| `Matrix4x4` MultiplyPoint, MultiplyPoint3x4, MultiplyVector, × Vector4, the canvas's MultiplyPoints3x4 | AVX2, four rows in Vector256<double> | scalar | no: `CanvasSystem.BuildMesh` (the batch) 0.07%, `TransformExtensions.SetPosition` 0.36% with everything under it | scalar: the Vector128 form measured no faster, the batch slower (below) |
| `MonoConvert.ToInt32`/`ToInt64` (D29: every float-to-integer conversion in the game and mods) | Sse2 cvttsd2si | two compares and fcvtzs | called everywhere, inlined, too short to show in a sample profile | one compare: CoreCLR's conversion saturates, so below the range it already gives the minimum |
| `PngDecode` filters, `ImageConversion` alpha scan | Vector128, Vector<T> | portable already | load time | nothing to do |
| BRUTAL (`Brutal.Numerics`) | generic Vector128/256/512 in the package | its own | we build `float4` clear colors only | not ours |

No native code in `src/` or `tools/` uses SSE or NEON intrinsics. The KAnim batch work
(`KAnimBatchManager.UpdateDirty`, 3.5% of the main thread) writes instance data and does no
matrix math of ours.

**Exactness.** The Matrix4x4 products must have Unity's Mono bits (D25: each element's sum of
products in double, left to right, rounded to float once; ScrollRect's bounds depend on it). A
product of two floats is exact in double (at most 48 significant bits, no overflow or underflow
in double's range), so only the adds round. That is how the AVX2 path keeps the bits, and it
makes fusing exact too: fmla's single rounding of `sum + c·v` equals the rounding of the add
after an exact multiply. The pair product widens each column with fcvtl/fcvtl2, takes the
first product with fmul by element, fuses the next ones with fmla by element in Dot's order,
and narrows once with fcvtn/fcvtn2. Without AdvSimd (x64) the same code multiplies by a
broadcast element and adds; Linux CI tests that form, the macOS runner's unit tests the fused
one. `MatrixProductTests.EveryPathHasTheScalarArithmeticsBits` compares every path the process
has with the scalar arithmetic on 100,000 random cases (UI-like values, random bit patterns, NaN
payloads, signaling NaNs, infinities, subnormals, huge and tiny values) and on every pairing of
24 special values, across a whole matrix and in each element. NaN results compare as NaN, as
before: which payload wins when two NaNs meet already depends on the JIT's operand order.

**Micro benchmark** (`MatrixProductTests.Bench`, Release, ns a call, best of 7). On the runner
through `macos-profile.yml`'s `matrix-bench` input
([46854506907](https://github.com/tigin-backwards/oni-moono/actions/runs/46854506907)); x64 on
this machine (AVX2):

| | arm64 scalar | arm64 pair | x64 scalar | x64 pair | x64 AVX2 |
|---|---|---|---|---|---|
| matrix × matrix (operator) | 73.7 | 7.5 | 44.7 | 13.5 | — |
| MultiplyPoint3x4 | 5.35 | 2.74 | 1.24 | 2.27 | 1.40 |
| MultiplyPoint | 3.04 | 3.16 | 2.02 | 2.55 | — |
| MultiplyVector | 1.77 | 2.40 | 1.04 | 1.91 | — |
| matrix × Vector4 | 2.02 | 2.49 | 1.35 | 2.27 | 1.61 |
| 64-point batch, per point | 3.63 | 13.8 | 2.85 | 7.61 | 3.11 |
| MonoConvert.ToInt32, two compares → one | 0.87 → 0.76 | | 0.63 → 0.52 | | 0.29 (SSE2) |

- **Matrix × matrix** gains about ten times on arm64 and three on x64. The rest of the x64
  operator's time is copying the 64-byte arguments (7.3 ns called with `in` operands).
- **Points and vectors** gain nothing on arm64. MultiplyPoint3x4's scalar 5.35 was the first
  row timed, against 3.04 for MultiplyPoint, which does more. The batch was four times slower,
  most likely the per-point lane inserts and extracts. So on arm64 these stay scalar
  (4786f9fbd). On x64 they keep AVX2.

**Frame profile.** One pair of `macos-profile.yml` runs on the colony (2minnow, 6 minutes, ms a
frame, medians of the 60-frame windows): before
[46807638744](https://github.com/tigin-backwards/oni-moono/actions/runs/46807638744) (b4c3bb3dc),
after 46854506907 (586a1b537, with the pair point paths still on).

| | before | after |
|---|---|---|
| main: update | 54.8 | 50.6 |
| main: late | 25.0 | 22.8 |
| main: render | 10.4 | 9.9 |
| GPU a frame | 25.4 | 27.3 |
| Metal thread busy | 13.0 | 12.8 |
| `Matrix4x4.op_Multiply`, main thread | 0.02% | not sampled (inlined) |
| `TransformExtensions.SetPosition` and below | 0.36% | 0.43% |

The differences are the runner's spread between jobs (§15). Matrix math was under 0.1% of the
main thread before, so the frame could not show this change. The gain is per call, for the
transform hierarchy's products and mods that multiply matrices.

**Commits.** 586a1b537 (the pair product, the MonoConvert compare, the tests and the benchmark
input), 4786f9fbd (points and vectors back to scalar on arm64).

## 22. Thread scheduling classes on macOS (2026-12-02)

**Question.** Every thread of ours ran without a QoS class: .NET's runtime gives each thread it
starts a legacy priority (below), and the main thread had the default. On Apple Silicon the quality-of-service (QoS) class decides which
threads get the performance cores first and which go to the efficiency cores. What should each
of our threads get, and what does Klei's player do?

**What we do now.** Each thread sets its own class when it starts
(`pthread_set_qos_class_self_np`, `OniMoono.Engine.ThreadQos`, 32d20be65), on macOS only, and
the native host keeps the runtime from opting them out first (`sched_mac.c`).
`ONI_THREAD_QOS=0` turns both off for an A/B run. The log names each kind of thread once:
`[engine] thread QoS: Metal user-interactive`, and says whether the host's hook is in place.

| Thread | How it is made | Role | Class (base priority) |
|---|---|---|---|
| main (player loop) | the process's main thread | Frame | user-interactive (47) |
| Metal (device thread, `GlWorker`) | `Thread` | Frame | user-interactive (47) |
| KFastWorker0..n (`fast-jobs`) | `Thread`, AboveNormal | FrameHelper | user-initiated (37) |
| Draw recording 1..3 (`ForkJoin`) | `Thread` | FrameHelper | user-initiated (37) |
| the game's path-probe thread (`path-probe-repair`'s prefix, first probe) | the game's `Thread` | FrameHelper | user-initiated (37) |
| pool threads running frame work (`WorkerLoop` helpers, texel copies) | .NET thread pool | FrameHelper, set once a thread (a TLS check an item) | user-initiated (37) |
| Host patches (start-up), fast-load-screen reads, Video decode | `Thread` | Loading | user-initiated (37) |
| Texel reader (background uploads) | `Thread`, BelowNormal | Background | utility (20) |
| Bundle prefetch | `Thread`, BelowNormal | Background | utility (20) |
| background save writer, colony summary | pool continuations | Background, for the write only, then back | utility (20) |
| crash watcher's hang and dump threads, the game's Crash record thread | native `pthread_create` | Background | utility (20) |
| the watcher's main thread (waits, then shows the crash window), its stderr pass-through | native | unchanged | default |
| the game's KWorker threads (idle under `fast-jobs`), worldgen, the runtime's own (GC, finalizer, tiering) | the game's or the runtime's | unchanged | default |

- **Background QoS is not used.** It throttles disk I/O hard, and the save writer and the
  watcher's dumps write hundreds of MB. Utility still prefers the efficiency cores.
- **Pool threads.** A per-item system call was not needed: a pool thread is raised the first
  time it runs frame work and stays raised, so later work on it (a save's continuation) runs
  at user-initiated unless it lowers itself, as the save writer does for its write.
- **Not covered: priority inversion.** A quit or load waits for a save being written at utility
  (`BackgroundSave.WaitAll`); macOS does not raise a thread a `Monitor` or `Task` wait is
  blocked on. `pthread_override_qos_class_start_np` could raise the writer while someone waits.

**Klei's player.** `UnityPlayer.dylib` (arm64 slice of build 764961, read with capstone) calls
no QoS function. Its thread class creates each thread with `SCHED_RR` (2) and a fixed
priority from a table by Unity's thread priority: 15, 20, 38, 38, 39, 47 (low to real-time
audio); a thread whose priority changes later gets `pthread_setschedparam` with the same
table, clamped to `sched_get_priority_min`..`max`. Its `thread_policy_set` calls are
`THREAD_AFFINITY_POLICY` (flavor 4) tags from an affinity mask, which Apple Silicon ignores. A
second creator, Unity's built-in FMOD, uses `SCHED_FIFO` at 90, 94 or 99 for its mixer
threads. Klei's Mono (`libmonobdwgc-2.0.dylib`) maps a managed `Thread.Priority` linearly over
`sched_get_priority_min`..`max` of the thread's policy (15..47 for `SCHED_OTHER`), so the game's
AboveNormal JobManager workers ran at 39 there. On macOS a thread given a priority this way
leaves the QoS system (its QoS reads unspecified); the scheduler places it by priority alone.
Our classes keep the same order (frame threads above their helpers above background work), so
nothing of Unity's needed copying; its fixed `SCHED_RR` priorities were not, as they opt the
threads out of QoS.

**The runtime's priorities.** .NET's runtime (its PAL's `SetThreadPriority`, the one call of
`pthread_setschedparam` in libcoreclr 10.0) sets every thread it starts to its
`Thread.Priority` scaled over `SCHED_OTHER`'s range: 31 for Normal, 32 for AboveNormal, 29 for
BelowNormal. On macOS that opts the thread out of QoS for good. A test program on the real Mac
(M2, macOS 27.2.1): after `pthread_setschedparam(SCHED_OTHER, 31)` the thread's QoS reads
unspecified, `pthread_set_qos_class_self_np` returns EPERM, and neither the Mach
`THREAD_QOS_POLICY` (KERN_INVALID_ARGUMENT) nor `THREAD_STANDARD_POLICY` first brings it back.
So with 32d20be65 alone every class but the main thread's was refused, which the runner's VM did
not show. The native host now points libcoreclr's import of `pthread_setschedparam` (its
`__got` entry, found through the indirect symbol table) at a function that ignores
`SCHED_OTHER` requests and passes other policies on, set from dyld's add-image callback when
libcoreclr loads, before the runtime starts a thread. `Thread.Priority` then changes nothing on
macOS, and each thread's class decides instead: the game's AboveNormal KWorkers (idle under
`fast-jobs`) run at the default class rather than at 32 outside QoS, and a game or mod
setting `Thread.Priority` on a running thread changes nothing either (the same call). The
redirect covers only libcoreclr's import: a `SCHED_RR` or `SCHED_FIFO` request through it
still applies, and libraries that set their own threads' policies (FMOD's and Core Audio's
real-time threads, 63R and 97R below) call `pthread_setschedparam` through their own imports,
which are left alone.

**On the real Mac** (M2, 4 P and 4 E cores, macOS 27.2.1; `real-mac.sh qos` with the hook: 12
minutes of the cycle-2,000 colony at speed 3, 1920x1080, powermetrics alongside; one pair):

| | classes (default) | `ONI_THREAD_QOS=0` |
|---|---|---|
| game CPU time, ms a second | 3,482 | 3,580 |
| at user-initiated | 3,068 | 105 |
| at default | 230 | 1,176 |
| outside QoS ("disabled") | 182 | 2,299 |
| at utility | 2 | 0 |
| at user-interactive | 0 | 0 |
| threads by priority (`ps -M`) | 27 at 37, 3 at 20, 38 at 31 | 14 at 32, 6 at 37, 2 at 29, 44 at 31 |
| frames in 720 s | 57,183 | 54,448 (−4.8%) |
| frame (sum of the main thread's phases), ms | 12.34 | 13.05 |
| main: update + late, ms | 9.38 | 9.96 |
| main: render, ms | 2.68 | 2.80 |
| Metal thread busy, ms | 4.66 | 5.29 |
| P-cluster, E-cluster active | 100%, 65% | 100%, 66% |

- **User-interactive shows as user-initiated.** The main and Metal threads set user-interactive
  and the log says so, but powermetrics counts no time there and `ps -M` shows none at 47,
  most likely because macOS caps a process that is not a foreground app's at user-initiated.
  Ours is an unbundled executable started by the test's driver (§16.10's bundle would also be
  needed for Game Mode). **Not the cause** (§19.9): from the bundle, a foreground application in
  full screen with Game Mode on, the same run counts 0 ms a second at user-interactive and 3,139
  at user-initiated. The cause is how the test runs start the player (below, "Why").
- **What stays outside QoS** (182 ms a second): threads that set a real-time or fixed policy
  themselves, FMOD's and Core Audio's among them (`ps -M` shows 8 at 63R and 97R in both runs).
- **The P cores were full in both runs**, so the classes decide who waits; the frame rate gain
  (4.8%, one pair; the earlier pair with the classes refused showed 3.5%, both within a
  measurement's spread) needs more pairs before it is a number for release notes.
- **The runner** (runs 46808993649 and 46892496047, before and after 32d20be65): the VM's 3
  virtual CPUs are alike and its game code varies by tens of percent between jobs (§15), so the
  pair says nothing either way; `ps -M` there reads its own priorities (44 threads at 20).

**Why user-interactive did not show (2026-12-03).** The kernel caps a process's threads by the
process's type, which a child inherits from its parent and which only a spawn can set
(`posix_spawnattr_setprocesstype_np`; XNU's `task_policy.c`). Applications (type
`APP_DEFAULT`, which Launch Services gives them and their children inherit) have no ceiling
in the foreground and get the urgent priority 47 for user-interactive; any other process (a
daemon's type) is capped at user-initiated, 37, whatever its role, bundle or window. Our test
runs start the player from SSH through `launchctl asuser`, so it inherits a daemon's type. A
player started by Steam (an application), from Finder or with `open` is an application's child
and gets the full class. Measured on the Mac with a small probe and both players
(`2026-12-03k/qos-launch`, base priorities from `proc_pidinfo`, 35 s after the start):

| Started | ours: main, Metal | Klei's: main, `UnityGfxDeviceWorker` |
|---|---|---|
| as the test runs do (a daemon's type) | 37, 37 | 47, 47 |
| as an application's child (type `APP_DEFAULT`, as from Steam) | 47, 47 | 46, 47 |
| `open` (Launch Services) | not tried (the bundle needs the player's arguments) | 47, 47 |

- A probe with no window started as an application's child ran at 31: an application with no
  role (no NSApplication) is capped at the default class. Ours always has one (GLFW), so this
  does not arise.
- Klei's player reaches 47 either way: Unity gives its main and graphics threads fixed
  priorities (above), which leave QoS and so its ceiling. In the test runs its frame threads ran
  above ours (47 against 37); users see both at 47.
- **No fix is needed in the player.** Ours started as an application (the late colony's `perf` through a
  launcher that spawns it with `APP_DEFAULT`, main and Metal at 47) ran 57.82 fps against 57.52
  as the test runs start it (§19.10): within a run's spread, as the P cores serve both
  classes first. The test runs keep their launch; a launcher like the probe's would make them
  match a user's start exactly.

**Still to measure on a real Mac.**
- More pairs, and one with a build or a browser busy beside the game.
- Whether the draw-recording and `fast-jobs` helpers, which the main thread waits for every
  frame, would do better at user-interactive (measured in a run started as an application).
- The save writer at utility: the save-then-quit time of a large colony.

## 23. CPU and energy at rest, against Klei's player (2026-12-02)

**Question.** What do ours and Klei's Mac player cost in CPU, wakeups and energy when nothing
much happens: the main menu, a colony paused and at speed 1, the window in the background,
minimized and covered? Where ours costs more for nothing visible, fix it without changing the
game.

**Method.** `.github/workflows/macos-idle.yml` (by hand), `scripts/mac-idle.py`: each player in
turn on the macos-latest runner, windowed 960x540 on Metal, the original from its bundle with the
stripped data and ours in no-content mode (§11). The colony is the early-base fixture, its first
state a minute after the load. Each state 2 minutes after 10 s to settle:

- **background:** Finder frontmost, the window visible;
- **minimized:** Accessibility's AXMinimized (MacInput `minimize`);
- **covered:** MacInput's opaque window over it, focus kept.

All three at speed 1. Per state:

- CPU: the processes' CPU time over the wall time (`ps`), 100% is one core;
- frames: E2eDriver's frame watch, each frame's interval (`E2E_FRAME_WATCH=1`);
- `powermetrics --samplers tasks`: interrupt and idle wakeups a second, energy impact;
- `pmset -g assertions`, `ps -M`, and a 3 s `sample` of ours.

Runs: before, both players,
[46826563397](https://github.com/tigin-backwards/oni-moono/actions/runs/46826563397); after the
fix below, ours,
[46935348566](https://github.com/tigin-backwards/oni-moono/actions/runs/46935348566).

**What the game asks for.** Both players read the same settings: `QualitySettings.vSyncCount` 1,
`Application.targetFrameRate` -1, `runInBackground` true (PlayerSettings), quality level 0. The
game sets neither a frame cap nor a background cap of its own besides
`GenericGameSettings.sleepWhenOutOfFocus` (true): while the application has no focus,
`App.LateUpdate` sleeps each frame up to the next of 8.3, 16.7 or 33.3 ms since the last
(`App.sleepIntervals`). Vsync paces the menu and a paused colony in both players. Neither stops
or slows the game in the background.

**What the runner measures.**

- **Package power:** not exposed. `powermetrics`' cpu_power and gpu_power samplers fail in the VM
  ("cannot find the IO registry entry for IODeviceTree:/arm-io/pmgr"). The task sampler works:
  its energy impact is the number given below.
- **Klei's player:** GPU-bound at 17 to 21 fps on the paravirtual GPU in every visible state (28
  covered, with no drawable to wait for). Ours holds 60. So CPU a second compares a third of
  the frames with all of them. The "ms a frame" column (CPU time over frames) is the fairer one,
  and there ours costs a half to two thirds of the original.
- **On a real Mac** the original runs at the display's rate too (§19.8: 112 to 120 fps on an
  M2's 120 Hz display, covered included).

**The tables** (CPU in % of a core; frames: fps, then p50 / p99 / longest in ms; wakeups:
interrupt / package idle a second):

Main menu, focused:

| | CPU | fps | p50 / p99 / max | CPU ms a frame | wakeups | energy |
|---|---|---|---|---|---|---|
| original | 11.2 | 19.8 | 61 / 74 / 142 | 5.7 | 168 / 58 | 12.4 |
| ours before | 19.1 | 59.8 | 16.7 / 20.4 / 37 | 3.2 | 89 / 47 | 20.1 |
| ours after | 17.8 | 58.7 | 16.7 / 29.1 / 647 | 3.0 | 84 / 23 | 18.3 |

Colony paused, focused:

| | CPU | fps | p50 / p99 / max | CPU ms a frame | wakeups | energy |
|---|---|---|---|---|---|---|
| original | 44.8 | 21.2 | 43 / 89 / 530 | 21.1 | 392 / 167 | 48.0 |
| ours before | 79.3 | 59.4 | 16.7 / 20.2 / 463 | 13.4 | 278 / 106 | 81.5 |
| ours after | 92.0 | 57.3 | 16.7 / 35.6 / 89 | 16.1 | 233 / 56 | 92.9 |

Colony at speed 1, focused:

| | CPU | fps | p50 / p99 / max | CPU ms a frame | wakeups | energy |
|---|---|---|---|---|---|---|
| original | 44.4 | 19.2 | 50 / 91 / 103 | 23.1 | 388 / 171 | 47.9 |
| ours before | 57.0 | 59.9 | 16.7 / 20.5 / 36 | 9.5 | 229 / 102 | 59.0 |
| ours after | 73.5 | 56.7 | 16.7 / 36.8 / 183 | 13.0 | 233 / 72 | 75.0 |

Background (Finder frontmost, window visible), speed 1, no focus:

| | CPU | fps | p50 / p99 / max | CPU ms a frame | wakeups | energy |
|---|---|---|---|---|---|---|
| original | 43.2 | 16.7 | 65 / 125 / 153 | 25.9 | 388 / 183 | 46.9 |
| ours before | 37.0 | 37.0 | 24.8 / 54.1 / 146 | 10.0 | 262 / 135 | 39.6 |
| ours after | 53.5 | 38.7 | 21.4 / 86.4 / 152 | 13.8 | 263 / 114 | 55.8 |

Minimized, speed 1, no focus:

| | CPU | fps | p50 / p99 / max | CPU ms a frame | wakeups | energy |
|---|---|---|---|---|---|---|
| original | 39.6 | 18.1 | 44 / 144 / 946 | 21.9 | 381 / 197 | 43.5 |
| ours before | 48.7 | 33.7 | 23.2 / 114 / 398 | 14.5 | 262 / 112 | 50.8 |
| ours after | 45.4 | 34.3 | 22.9 / 111 / 154 | 13.2 | 259 / 126 | 47.8 |

Covered, speed 1, focused:

| | CPU | fps | p50 / p99 / max | CPU ms a frame | wakeups | energy |
|---|---|---|---|---|---|---|
| original | 52.9 | 28.2 | 31 / 82 / 94 | 18.8 | 458 / 181 | 56.5 |
| ours before | 53.3 | 33.3 | 17.6 / 115 / 248 | 16.0 | 236 / 104 | 55.4 |
| ours after | 52.4 | 32.7 | 17.9 / 118 / 140 | 16.0 | 234 / 113 | 54.6 |

**Reading them.**
- **Interrupt wakeups.** Ours has fewer than the original in every state, a half to two thirds.
- **Paused costs more than speed 1, in both players.** A paused colony steps the native sim
  with no time every frame (`Game.SimEveryTick` calls `UnsafeSim200ms(0)`; the `sim-step-pace` tweak
  keeps that call so tools used while paused show at once). The sim threads then rebuild the
  property textures each frame: `UpdateExposedToSunPropertyTexture`, `UpdateLiquidPropertyTexture`
  and `UpdateFlowTexture` were 17% of a sim thread's samples paused. At speed 1 a frame of
  1/60 s has a sub-tick and makes no such call. The same on Linux (main thread 34 to 40% of a
  core paused against 25% at speed 1, early-base at 60 fps). It is the game's design, kept.
- **Background, minimized:** the game's own `sleepWhenOutOfFocus` with vsync gives ours 34 to
  39 fps, the colony at full speed.
- **Covered and minimized:** the device skips its drawables (§16.4) and paces skipped frames
  with `Thread.Sleep` to 60 Hz. On the runner those sleeps run long (the Metal thread asleep
  87% of the covered sample, 33 fps). On the M2 the same pace gives 60.3 fps covered (§19.8),
  where Klei's player draws 112 to 115 for a window nobody sees.
- **Before and after.** Between the two runs, 40-odd other commits landed, among them §22's
  QoS classes. The runner's spread between jobs is large (§15: game code 47% slower in one run
  than in the run before, same code). So the totals' rise from before to after is not this
  change. The thread rows below are.

**What burned for nothing: the fast-jobs workers' spin** (eb847dc81, "fast-jobs: workers spin
20 µs, then block, in place of SemaphoreSlim"):
- **The cause.** `sample` of ours found the two `KFastWorker` threads in `swtch_pri` (a yield)
  for nearly all of their time: running, 7.1% of KFastWorker0's 7.9% of the samples; in the
  paused state right after the load, about 70% each. Klei's JobManager blocks on a semaphore.
  The fast-jobs scheduler (`docs/TWEAKS.md`) woke each worker through a `SemaphoreSlim`, whose
  Wait spins 140 rounds of `SpinWait` before it blocks, most of them yields. Measured on Linux,
  that is about 0.11 ms of CPU each time a worker goes back to wait, after every job and
  between frames (0.065 ms for `ManualResetEventSlim`'s default spin).
- **The fix.** `WorkerWakes` gives each worker a wake count of its own. A worker spins 20 µs on
  it (`Thread.SpinWait`, no yields), which still catches the next job of a frame's burst, then
  blocks on a monitor until woken. Unit tests: a worker blocked past its spin is woken, and
  every wake reaches a waiting worker with no spin, 20 µs and 1 ms.
- **After, on the runner:** the workers fell out of `sample`'s busy threads, at 0.5% and 0.1%
  paused (from about 70%) and under 0.9% at speed 1 (from 7.9% and 7.7%). Package idle wakeups
  fell from 106 to 56 a second paused and from 102 to 72 at speed 1.
- **Linux A/B** (runq j0013116, OpenGL on a lane, one build against the other in one job):
  - early-base capped at 60 fps, the workers' CPU: 12% to 5.4% of a core paused, 10.5% to 5% at
    speed 1;
  - the cycle-2,000 colony at speed 3 uncapped, two interleaved launches each: 39.5 and 35.1 fps
    before, 36.4 and 37.3 after. The frame rate did not move beyond the lane's noise, and the
    workers' share fell by a quarter.

**Checked, nothing to fix.**
- **Uncapped frames.** None in the menu or paused: vsync in both players. Ours paces each frame
  at the display (`nextDrawable` was 88% of the Metal thread's samples at speed 1).
- **The Metal thread.** It sleeps when it has no work: in `nextDrawable`, the device queue's
  monitor wait, or the covered pace's sleep. Its busy share was 2% at the menu and 11 to 13% at
  speed 1.
- **Timer resolution.** Ours changes none on macOS (`timeBeginPeriod` is Windows-only).
- **The crash watcher.** It wakes once a second (`hang_watch`).
- **The .NET thread pool.** Its workers still yield in their own spin, 1 to 3% of the samples
  each at speed 1. Our code's parallel loops use them (27 to 35% of a core at speed 3 on Linux),
  so their spin limit stays as it is.

**Assertions: the display kept awake, as the original** (27061d166, "metal: keep the display
awake while the game runs, as Klei's player").
- **The difference.** Klei's player holds `PreventUserIdleDisplaySleep` named "disable screen
  saver" in every state, from its start: Unity's player keeps the display awake while it runs.
  Ours held no power assertion. Its App Nap activity (`NSActivityUserInitiatedAllowingIdleSystemSleep`,
  §16.4) prevents neither display nor system sleep, and `pmset` does not list it. So a colony
  left running untouched let the display sleep in ours and not in the original.
- **The fix.** Ours now holds the same assertion type and name (`IOPMAssertionCreateWithName`)
  from the layer's set-up to shutdown. It logs it with the App Nap activity ("display sleep
  prevented"). A macOS unit test finds it in `pmset -g assertions` while held and not after.
- **The check.** `mac-idle.py` fails when a player measures a state without it. Run
  [46960016536](https://github.com/tigin-backwards/oni-moono/actions/runs/46960016536) (both
  players, 30 s a state) passed: "every state held the display assertion, as Klei's player does".
- **The real Mac** (the M2, results `2026-12-02a/occlusion`, covered 2 minutes):
  - ours: `pid 4256(OniMoono): … PreventUserIdleDisplaySleep named: "disable screen saver"`;
  - Klei's: `pid 4961(Oxygen Not Included): … PreventUserIdleDisplaySleep named: "disable screen
    saver"`;
  - ours ran 60.1 to 61.1 fps covered against Klei's 112.0 to 113.4, and 119.5 visible against
    119.7.

## 24. Non-ASCII colony names on macOS (2026-12-02)

**Question.** macOS file systems can hold a name in decomposed Unicode (NFD), while Linux and
Windows keep the string as written, which typed text makes composed (NFC). Steam Cloud or a
manual copy can bring a save to the Mac under either form. Do Klei's Mac player and ours list,
show, load and save again such colonies alike, and does either make a second folder in the other
form?

**How.** `.github/workflows/macos-names.yml` (by hand) drives both players on Metal through
`scripts/mac-original.py`'s names stages, on the original's bundle with the stripped data, as §17:

- **New colonies.** One per name, typed into the Duplicant selection's name field (E2eDriver's
  `input.text`, then Enter): `Café Niño Glück`, `Thành phố Ước Mơ`, `한국 기지`, `家园`, `ニュー拠点`.
  Each was embarked from exact-worldgen's coordinate, saved by the game's initial save and
  autosaved, all in one profile. A last launch then read SaveLoader's list and the Load screen,
  and loaded each colony from that list as the Load button does. Each was saved again under its
  own path, then autosaved.
- **Saves made on Linux.** `tests/e2e/macos/xplat-name-vi.yaml` and `xplat-name-ko.yaml` rename
  early-base to the Vietnamese and the Korean name (`SaveGame.SetBaseName`, as the name field
  does) and save it, in both Linux players: the fixtures `xplat-name-{vi,ko}-{original,ours}`. On
  the Mac each pair was copied in as Steam Cloud lays it out
  (`cloud_save_files/USER/NAME/NAME.sav`), with the folder and file named in NFC and, in another
  profile, in NFD. Each player then listed, loaded and saved them again. It also saved them under
  the name typed in NFC, as the Save screen does when the player types the colony's name over an
  NFD file. Last came an autosave.

After each step the stage recorded every name under the save folders as bytes, with its form.
Ours ran with the users' default tweaks, so with `background-save`, which writes beside the save
and renames over it.

Runs: [46914428626](https://github.com/tigin-backwards/oni-moono/actions/runs/46914428626) (the
Linux saves; the typing failed there in both players, see below) and
[46936632764](https://github.com/tigin-backwards/oni-moono/actions/runs/46936632764) (the new
colonies).

**Ours matches the original in every step.** Same names on disk, same bytes, same forms, same
lists, same texts on the Load screen. Neither player made a duplicate folder or file.

| | Both players |
|---|---|
| a name typed on the Duplicant selection | kept as typed (NFC): `SaveGame.BaseName`, the active save path, the folder, `NAME.sav`, `NAME.png`, `auto_save/NAME Cycle 1.sav`, `RetiredColonies/NAME/NAME.json` |
| `家园`, `ニュー拠点` | no decomposition, so the same bytes in either form |
| SaveLoader's list of an NFD copy | the paths as stored (NFD); neither runtime composes them |
| `Directory.Exists`, `File.Exists` with the other form | true: APFS looks names up without regard to form |
| loading an NFD save | loads; facts (clock to the bit, Duplicants, buildings, name) as in the NFC copy |
| saving again under the active (NFD) path | the file keeps its NFD name |
| saving under the name typed in NFC over the NFD file | the file keeps its NFD name (ours' rename onto it as well); the active save path becomes the NFC string |
| the autosave after that | `auto_save/NAME Cycle 1.sav` in NFC inside the NFD colony folder |
| `RetiredColonies/NAME` | NFC in every case: it is made from the save's colony name, not from the folder |

The Load screen shows the colony's title from the save's header, so in NFC whatever the folder.
The file name lines (`File: 'NAME.sav'` and the save list) show the name as stored. An NFD Korean
name is then eight conjoining jamo (U+1100–U+11AB), which the game's fonts lack: both players
draw them as missing glyphs. TextMeshPro's warnings name `NotoSansCJKsc-Regular` and `GRAYSTROKE
REGULAR SDF` in the original's log and only the former in ours. That is a difference in the
log, not in the characters; it was left as is. An NFD Vietnamese or Latin name draws, as the
base letters and combining marks are in the fonts.

**Runtime differences, none reached by the game here.**

- `Directory.GetDirectories` called through reflection gives readdir's order in ours and Mono's
  byte order in the original. The game's and mods' own calls are rewritten to Mono's order
  (ARCHITECTURE D30, `MonoDirectoryListing`), and SaveLoader's lists came out alike.
- Culture-sensitive `String.Compare` of the NFC and the NFD form gives 0 in ours (ICU treats them
  as canonically equivalent) and 1 in the original (Mono's managed collator does not).
  `String.Equals` is false in both. None of the save code paths above depends on it: SaveLoader
  and the Load screen group saves by the colony's GUID and compare paths only as the file system
  does. A mod that compares an NFD path with an NFC name through a culture-sensitive comparison
  would see them equal in ours only.

**Fixed on the way, in the CI script.** The first run's click on the name field left no field
selected in either player (synthetic input on the drawn Mac player), so `input.text` refused.
The stage now selects and activates the field through the event system when the click misses.
The probes compare the folder list as a set and record `String.Compare` without comparing it.

No change to the player was needed.

## 25. Trackpad scrolling and input methods against Klei's Mac player (2026-12-02)

`macos-input.yml`'s by-hand `parity` job (dispatch with `parity: true`, `player: false` to skip
the other player jobs) runs the early-base colony fullscreen at 1024x768 in ours and in Klei's
own player (its bundle with the stripped data, as in §11), and sends both the same events from
`tools/MacInput` at the HID event tap. `scripts/macos-input.py scroll` and `ime` read back what
each player reports and fail on a difference. The events job's probe also posts the scroll
events into a window of MacInput's own and prints what AppKit's NSEvent makes of them.

### 25.1 What the posted scroll events are

MacInput's `gesture DY DX PHASE MOMENTUM [line]` posts one continuous scroll event:
`kCGScrollEventUnitPixel`, `kCGScrollWheelEventIsContinuous` 1, and the scroll and momentum phase
fields. The gestures, one event a game frame at the screen's middle:

- line wheels: 1 line up, 3 down, 1 left, 2 right;
- a two-finger swipe up (began, five changed events of 3 to 12 pixels, ended with no delta);
- a swipe down and a fling (began, changed, ended, then momentum begin, seven continue events
  from 14 pixels down to 1, momentum end);
- a swipe left; a slow swipe of 1 pixel an event;
- precise deltas without phases: four events of 5 pixels down, and four right.

What NSEvent reports for them (`nsevent` lines of the events job):

| Posted | `deltaY` | `scrollingDeltaY` | precise | phase, momentumPhase |
|---|---|---|---|---|
| 1 wheel line | 1 | 1 | no | none |
| 3 pixels | 0.299988 (16.16 fixed point of pixels / 10) | 3 | yes | as posted |

The phases map as Quartz defines them: scroll phase 1, 2, 4 to NSEventPhase began (1), changed
(4), ended (8); momentum 1, 2, 3 to began, changed, ended. The probe drains its queue after a
whole gesture, so AppKit coalesces each run of changed events into one; the players read their
events every frame and see one an event.

### 25.2 Scrolling: what each player reports

Run [46909992116](https://github.com/tigin-backwards/oni-moono/actions/runs/46909992116) (after
the fix), against the first run
[46873062724](https://github.com/tigin-backwards/oni-moono/actions/runs/46873062724):

| Gesture | Original: `mouseScrollDelta` per frame (axis) | Ours before the fix |
|---|---|---|
| 1 wheel line up | 0,1 (0.1) | the same |
| 1 wheel line left | 1,0 (0) | the same |
| swipe up, 3 to 12 pixels | 0,0.15 … 0,0.6 (0.015 … 0.06) | 0,0.3 … 0,1.2 |
| fling down, 18 pixels | 0,-0.9 (-0.09) | 0,-1.8 |
| 1 pixel | 0,0.05 (0.005) | 0,0.1 |
| 5 pixels right, no phase | -0.25,0 (0) | -0.5,0 |

- **Scale.** The original reports a precise event's pixels times 0.05; GLFW's Cocoa backend
  gives `scrollingDeltaY` times 0.1. Wheel lines are one each in both.
- **Sign and axis.** The same in both: up and left positive in `mouseScrollDelta`, IMGUI's
  `ScrollWheel` delta the opposite sign, the scroll axis 0.1 per unit of y and nothing for x.
- **IMGUI.** The original's `ScrollWheel` deltas for precise events are the same values rounded
  through 16.16 fixed point (0.1499939 for 0.15, 0.6000061 for 0.6, at most 1.2e-5 off); ours
  give the exact ones. Left as is: the game reads no IMGUI scroll, and the check allows 1e-4.
- **Momentum.** Both report every momentum event, one a frame (the fling: 12 frames each); no
  phase is filtered and none ends a scroll early.
- **The camera.** The colony's zoom steps were already equal (6 in for the swipe up, 7 for the
  slow swipe): KInputController fires a zoom step each frame the axis is not zero, whatever its
  size. The scale shows where the game uses the size: uGUI scroll views (`scrollDelta` from
  `mouseScrollDelta`) and the starmap's zoom (`mouseScrollDelta.y * 25`) moved twice as far in
  ours with a trackpad.

**Fix** (`MacContentView`, commit f86b488cb): the content view's `scrollWheel:` runs through ours
first and notes `hasPreciseScrollingDeltas`; GLFW's scroll callback then reports half its offset
for a precise event. Every gesture equals the original's since (`PASS scroll: 0 differences`).

### 25.3 Input methods: in text fields, as on Windows

Klei's Mac player takes Chinese, Japanese and Korean through the input method while a text field
edits, and only then. The first measurement, on the runner, said it took none; that was the
runner's input method never reaching the game, not the original.

**How the input source is switched.** MacInput's `enable` turns a source on
(TISEnableInputSource, with its input method) and `select` picks it (TISSelectInputSource).
Selected from the helper's process while another application is active, the switch often never
reaches that application's text input context: in TextEdit on the M2 (macOS 27.2.1), Pinyin and
Japanese Romaji typed their plain letters after one selection, and composed once TextEdit was
activated again or the source selected a second time; Korean 2-Set composed either way, except
once. The runner's results were this: Pinyin composed in one run of several, Japanese never, and
Korean reached the original as its keyboard layout's letters. The `ime` stage now selects, brings
Finder to the front and the game back (`switch`), reads TISCopyCurrentKeyboardInputSource back,
and clicks the field again before typing. The candidate window belongs to the application it
types into (IMKCandidates draws in the client's process, at window layer 20), so the stage looks
for it among the game's own windows too: the first stage left the game's windows out, so it
could not have seen one.

The original then, on the M2 (`real-mac.sh` session 2026-12-03i, ime5, ime8 and ime10, keys
posted at the HID event tap, the same at the session's tap in ime9), in the Ration Box's rename
field, Input.imeCompositionMode On:

| Typed | Input.compositionString, key by key | The field after | Candidate window |
|---|---|---|---|
| Korean 2-Set: gksrmf Space, twice | ㅎ 하 한 ㄱ 그 글, empty after Space | "한글 한글 " | none (Korean composes in place) |
| Pinyin: nihao, Backspace, o, Space | n, ni, ni h, ni ha, ni hao, ni ha, ni hao, empty | "你好" | under the field, at the composition's start |
| Japanese Romaji: nihongo, Space, Return, ka, Escape | n, に … 日本語, 日本語 (Space and Return change nothing), 日本語k, 日本語か, empty | "" (Escape dropped it all) | under the field |

- **The composition** is Input.compositionString; the TextMeshPro field shows it underlined at
  the caret, committed text is typed into it (Input.inputString).
- **Keys.** Every key is a key down (Input.GetKeyDown). Letters and Space keep their IMGUI
  KeyDown events while the input method takes them; Backspace, Return and Escape pressed while it
  composes have none, so the field does not delete, submit or cancel as well. Backspace with
  nothing composed deletes a character as usual.
- **Escape** drops the composition; Return does not commit Kotoeri's conversion here (in TextEdit
  it does). Switching the input source commits it: the stage's first run saved "日本語版".
- **Kotoeri learns.** On the runner Space first converted "nihongo" to 日本語版 in the original and
  日本語 in ours (run 46984178349): what it converts to depends on what earlier runs committed.
  Before each player the stage now turns off live conversion and predictions
  (`JIMPrefLiveConversionKey`, `JIMPrefPredictiveCandidateKey`), removes learned files and
  restarts Kotoeri's processes. Then both players give the same steps on the runner (run
  46993644690): にほんご, Space 日本語, and Return commits it there, leaving 日本語 in the field.
  The original logs an IMGUI KeyDown for that committing Return, yet its field neither types a
  newline nor ends the edit; ours sends none (the field would end the edit). The stage compares
  Japanese IMGUI events without Return for this reason.
- **The candidate window** sits under the field, its left edge 16 points left of the caret where
  the composition began (Input.compositionCursorPos). Reading compositionCursorPos back gives
  its y from the bottom (618.7 in a 900-pixel window for a caret 281.3 pixels from the top,
  which TextMeshPro set): the player keeps it flipped.
- **Outside a field** (the mode Auto) the input method sees no key: with Korean 2-Set selected,
  G and K are key downs G and K (the ASCII-capable layout's names, as a1157d068 had it) typing
  "ㅎㅏ", the event's own characters, nothing composed. Under U.S., Option+U types nothing and
  the U after it "u": no dead key composes.
- **Modifier keys** (session mods3): Shift, Control, Option and Command, left and right, are key
  downs without IMGUI KeyDown events; Caps Lock (its flagsChanged events on, then off) is not
  even a key down. Ours sent an event for each and a key down for Caps Lock; now neither
  (`KeyMap.HasKeyEvents`, `KeyMap.Reported`, macOS only: the Windows and Linux players send
  them), and the menu stage expects no event for a modifier.

**Ours** (MacContentView, replacing 47201c0a0's and a1157d068's typed characters; 6fb4fb64a had
the composition and the candidate window but sent every key to the input method): while
ImeInput.WantedNow (the mode On, as on Windows) keys go through `interpretKeyEvents:` to the
input method; its marked text is Input.compositionString, its committed text typed, and
`firstRectForCharacterRange:` gives the caret from Input.compositionCursorPos. An editing key
(Return, Tab, Backspace, Escape, Forward Delete, Home, End, Page Up and Down, the arrows, the
keypad's Enter) pressed while something is composed reports its key down without IMGUI events,
and Escape drops the composition itself. Outside a field each key types its event's characters
through GLFW's `insertText:` and the input method never sees it; a composition left when the
field lets go is dropped, as in the original (a click on the world mid-composition: in both,
compositionString empties, nothing is typed, the field closes with its old name and the
candidate window stays on screen; letgo, same session). Key codes still come from the
ASCII-capable layout. The overrides go on GLFW's view class alone: `interpretKeyEvents:`, which
it inherits, was replaced on NSResponder before.

After the fix (ime10): `PASS ime: 0 differences from the original`, every key's composition,
the field's text, the key downs, IMGUI events and characters, the candidate window's place
(Pinyin at 1135,355 in ours, 1133,355 in the original; Japanese 1143,353 and 1141,353) the keys outside a field and the
modifier keys alone. GLFW's own text input (`ONI_MAC_GLFW_TEXT_INPUT=1`, for the record) typed
the same CJK text with an empty compositionString, the candidate window at the window's bottom
left, Backspace sent to the field as well, and Return ending the rename mid-composition.

The runner's `ime` stage keeps its fullscreen 1024x768 (the runner's display). On the M2's
1920x1080 display a 4:3 fullscreen game is drawn pillarboxed in the original and the
notification banners cover the screen's top right, so the rented Mac runs it with `--windowed
1440x900` (the window put at the top left), `--players` and `--scratch-mac`.

### 25.4 What was not measured

- A real trackpad's events: the gestures are posted, with the fields a trackpad's events carry,
  but no gesture events (NSEventTypeGesture, magnify) and no natural-scrolling inversion
  (`isDirectionInvertedFromDevice` is false for posted events). Both players read the deltas
  AppKit gives, so an inverted device reaches both alike.
- A Retina display: the runner has no HiDPI mode (§13), so whether either player scales scroll
  deltas by the backing scale is unmeasured.

## 26. The crash window through Accessibility (2026-12-03)

The crash window on macOS (§14, ARCHITECTURE §7) draws every part itself into an SDL window, so
VoiceOver and other Accessibility clients found a window with a title and nothing in it.
Windows' crash dialog uses real Win32 controls and needs nothing.

**What it has now.** `crash_a11y_mac.c` gives the window AppKit `NSAccessibilityElement`s,
through the Objective-C runtime from C (no AppKit linked; SDL loads it):

| Part | Role | Title or description | Value | AXPress |
|---|---|---|---|---|
| Headline, error line, details (when open), the upload's line, a blocked file's line | AXStaticText | | the text | |
| Show details | AXButton | "Show details", "Hide details" when open | | opens or closes |
| The note | AXTextArea | its placeholder as AXDescription and AXPlaceholderValue | the note (settable) | |
| Include the crash dump (N MB) | AXCheckBox | the label | 0 or 1 | toggles |
| Close, Report on GitHub, Send without a GitHub account, the zip, Show in folder, Copy path | AXButton | the label | | as a click |

- Each getter asks the window at each call, so the frames follow the layout and the window's
  place on the screen, and enabled mirrors the window's own `focusable()` (`cw_send_live()`,
  `cw_report_live()`, the dump's box).
- AXPress, AXFocused and the note's AXValue go to the window's own paths (`activate`,
  `set_focus`, the note's text) on the main thread, inside SDL's event pump, where AppKit
  serves Accessibility's requests. A press is a click (the focus, then what the part does). A
  focus set from Accessibility (VoiceOver's cursor) shows the focus ring, as Tab does.
- The note also gives its selection and caret, so VoiceOver can follow editing:
  AXNumberOfCharacters, AXSelectedTextRange (settable: as Shift+arrows select), AXSelectedText and
  AXInsertionPointLineNumber, in UTF-16 units as Accessibility counts them.
- After each drawing, `cw_ax_sync` posts what changed: AXCreated and AXUIElementDestroyed for
  parts shown or hidden, AXLayoutChanged when anything moved, AXFocusedUIElementChanged,
  AXValueChanged, AXSelectedTextChanged (the note's caret or selection) and AXTitleChanged.
- The content view's and the window's classes (SDL3View, SDL3Window) get
  `accessibilityChildren`, `accessibilityFocusedUIElement` and `accessibilityHitTest:`. The
  first try swapped a subclass in under the window, as key-value observing does; SDL observes
  the window with KVO, and `SDL_DestroyWindow` then threw (`Cannot remove an observer ... for
  the key path "visible"`), so the methods are added to the classes instead.
- The drawing and the keyboard are unchanged. Linux has no equivalent yet (AT-SPI).

**On the rented Mac** (M4, macOS 27.2.1, session 2026-12-03l, `out/real-mac-results/2026-12-03l/a11y/`):
`scripts/mac-crash-a11y.py` crashed ours (`--test-native-crash main`, the upload pointed at
staging with a release's version so that Send shows; nothing sent) and drove the window with
`tools/MacInput`'s new `axtree`, `axpress` and `axset` (AXUIElement calls, no mouse or keys).
The tree at the start, the window's children (frames in global points):

```
0.0 AXStaticText 'The game closed unexpectedly'                 244,140 296x21
0.1 AXStaticText 'SIGSEGV (invalid memory access) in libsystem_platform.dylib'  244,165 296x38
0.2 AXButton     'Show details'          AXPress                140,215  78x18
0.3 AXTextArea   desc 'What were you doing? (optional)', value '', AXValue settable, focused  140,249 400x57
0.4 AXCheckBox   'Include the crash dump (7.0 MB)'  value 1  AXPress   140,318 188x18
0.5 AXButton     'Close'                 AXPress                332,365  57x30
0.6 AXButton     'Report on GitHub'      AXPress                397,365 143x30
0.7 AXButton     'Send without a GitHub account'  AXPress       376,405 164x18
0.8-0.11         the title bar's buttons and title (AppKit's)
```

Then, each checked in the next tree and the captures: AXPress on Show details (the details
appear as one more static text, everything below moves down 104 points, the button reads Hide
details); AXPress on the check box (1 to 0) and again (back to 1); the note's AXValue set to
"Typed through Accessibility" and read back (drawn in the note); AXFocused on Close (the
application's AXFocusedUIElement is Close, the ring drawn); AXPress on Close (the watcher ended
with the game's status, 139). 22 checks, all passed. VoiceOver itself, started from a job
(`open /System/Library/CoreServices/VoiceOver.app`) and moved with VO-Right key presses
(MacInput's `key`, Control and Option held), read the window as its own controls: "OniMoono
What were you doing? (optional), window, What were you doing? (optional), edit text, has
keyboard focus", then "Include the crash dump (7.0 MB), ticked, checkbox", and its cursor went on
through Close, Report on GitHub and Send without a GitHub account (the application's
AXFocusedUIElement after each press: VoiceOver's cursor moves the keyboard focus, and the window
drew its ring there). Its rectangle sat on the drawn parts (captures in `voiceover2/`). Driving
VoiceOver through AppleScript instead (`SCREnableAppleScript`) waits on macOS's Automation
prompt ("sshd-keygen-wrapper wants access to control VoiceOver"), which needs a person at the
screen; it was answered Don't Allow through Accessibility.

**In CI.** `macos-update.yml`'s crash-report job runs `scripts/mac-crash-a11y.py` before the
staging upload: the elements, their roles, labels, values and frames, the focus, each action
above, and the note's caret after its value is set and a selection set through
AXSelectedTextRange (read back as AXSelectedText). Its first run on a runner (macOS 26,
2026-12-03) passed the 22 checks the rented Mac did.

## 27. arm64 CPU profile and a one-hour soak (2026-12-03)

**Question.** At 1080p the main thread, not the GPU, limits ours on the Mac (§20). What on that
thread, and on the workers, costs relatively more on arm64 and macOS than on x64? And does a
long session on the real GPU stay healthy?

**Method.** Ours at master 13ba594d6, built on the rented M2 (macOS 27) into a private folder;
the late colony of §19.10 (cycle 17,077, 22 live Duplicants), 1920x1080 full screen, speed 3,
default tweaks. One `soak.py --frame-stats` launch of 4 minutes with `DOTNET_PerfMapEnabled=1`;
a minute into play, `xctrace record --template 'Time Profiler' --attach PID --time-limit 60s`;
the trace's `time-profile` table exported with `xctrace export --xpath` and summed per thread
(self time by leaf, inclusive time by function, leaf binary), JIT frames named from the run's
`perf-PID.map` (a one-off parser, kept with the results). 54.6 fps during the trace (frames
3,311 to 6,590 in 60 s), so 3,276 frames; ms a frame below are sampled CPU over that. Evidence:
`out/real-mac-results/2026-12-03n/profile/` (`run/tp.json`, `run/frame-stats.txt`,
`scripts/`). The x64 reference is the U57 inventory (docs/research/frame-inventory-2026-11.md:
the same colony, Linux perf, every tweak); Windows has no function-level profile, so the
comparison is of runtime-level costs, whose size does not depend on the tweaks.

**The frame.** Main thread busy 17.94 ms of an 18.3 ms frame (98%), frame stats' split 18.11 ms:
update 8.28, late 7.23, render 1.87, post-late 0.58; the Metal thread busy 2.34 ms, the GPU 7.9
ms, drawable waits 0.04 ms. The process used 2.26 cores. By player-loop entry the main thread
looks like the x64 inventory's: `Game.Update` 6.0 ms (33%), `Game.LateUpdate` 3.6 (20%; brains
2.7), `Global.LateUpdate` 2.1 (11.5%; `KBatchedAnimController.UpdateAnim` 1.7), rendering 1.8
(10%), canvas 1.0. Of the main thread's samples, 15.0 ms a frame are JIT code; the rest are
native leaves, and that is where arm64 and macOS differ.

**Main-thread costs that are larger on arm64/macOS** (self time, ms a frame):

| Cost | arm64, M2 | x64 (inventory) | Why | Fix idea |
|---|---|---|---|---|
| `Stopwatch.GetTimestamp` (`clock_gettime_nsec_np` → `mach_absolute_time`) | **1.07** (6.0%) | not in the perf runs | 0.96 of it is `BehaviourManager.PhaseList.Run`'s per-script timing, which only `--frame-stats` turns on; each read is a libSystem call, `mach_absolute_time` itself 0.77 | none for players. For measurements: frame stats inflate the Mac's main thread by about 1.1 ms (§19.10's untimed perf run: 57.5 fps, 17.4 ms; this run 54.6 fps); time every Nth frame per script, or read `mach_absolute_time` directly (saves the 0.31 ms conversion) |
| `fmodf` (libsystem_m) | **0.54** (3.0%) | inside "native 0.60" with memcpy, free, SimDLL and FMOD | the game's `elapsedSeconds %= totalTime` for looping animations (`KAnim.Anim.GetFrameIdx`, inlined in `UpdateAnim`, 0.46) and `FastAnimEvents.Update` (0.07). `elapsedTime` is never wrapped, so the operands' exponents are far apart, which makes a bitwise `fmodf` slow (likely why it shows here) | an exact managed float remainder in the tweaks (the remainder is exact by definition: a quotient from double division, fixed up once, with `%` kept for large gaps, zero, infinities and NaN); about 0.4 ms. Needs bit-exact proof against `fmodf` and a Windows timing to show it is not also a Windows cost |
| write barrier (`JIT_CopiedWriteBarriers`) | **0.41** | 0.12 | the same out-of-line barrier costs about three times x64's (likely its ordered store and the card checks on arm64; not traced further); callers spread across the state machines, canvas and animation code | none cheap (a runtime fork could try a cheaper barrier variant) |
| jump stubs | **0.26** | none listed | a direct `bl` reaches ±128 MB on arm64 (x64's rel32: ±2 GB), so calls into code farther away (Harmony's patched methods, the stubs' heaps) go through a stub | none cheap: keeping JIT code and its callees within range is the runtime's (`CodeHeapReserveForJumpStubs`) |
| method-call thunks, virtual stub dispatch | 0.21, 0.21 | –, 0.07 | precode and VSD stubs; VSD is three times x64's | none |
| `Monitor` fast path (+ `_tlv_get_addr`) | **0.24** + 0.03 | 0.07 | 0.17 of it from `Singleton<T>.Instance`, which takes a lock on every read, called per conveyor item in `SolidConduitFlow.RenderEveryTick`; on macOS the owner's thread comes from a `__thread` read, a call into dyld | a transpiler that reads the singleton once per call of `RenderEveryTick` (main thread only, so exact): about 0.2 ms |
| `RuntimeHelpers.GetHashCode` (`ObjectNative::TryGetHashCode`) | 0.24 | not itemized | `UnityEngine.Object.GetHashCode` → `object.GetHashCode` from the `KAnimBatch.SetDirty` set (0.10), behavior lists and `FastSmiLookups` | not arm64-specific as far as can be told; none |

Together these native leaves are about 3.2 ms a frame (18%) on arm64, 2.1 ms without the frame
stats' timing, against about 1.4 ms (6%) of CoreCLR and native leaves on x64. No ObjC bridging
on the main thread (`objc_msgSend` 0.001 ms), P/Invoke small (`libSystem.Native` 0.05, SimDLL
0.06), GC on the main thread 0.06 (`InlinedMemmoveGCRefsHelper`), JIT waits 0.15.

**Off the main thread** (CPU ms a frame):

| Thread | arm64, M2 | x64 (inventory) | Notes |
|---|---|---|---|
| Path probe | 3.86 | 4.8 | `PathProber.Run` 1.16, `ProbeRepair.Flood` 1.11 |
| KFastWorker ×7 | 8.90 | 14.3 (×15, 1.57 of it spinning) | fetch scan 4.7 (`GatherReachablePickups` 2.59, `GatherPickupablesWhichCanBePickedUp` 1.74), transfer arms 0.8, amounts 0.45, conduits 0.34; no spinning in the samples (`__psynch_cvwait` 0.18) |
| SimDLL (2 threads) | 2.71 | 3.5 | Klei's arm64 build; `_platform_memmove` 0.26 |
| Metal | 2.35 | (GL thread 9.0) | managed 0.99 (`Bind` 0.26, `DrawNow` 0.26), AGX encoding 0.66, kernel 0.20, IOGPU 0.10 |
| FMOD (2 threads) | 1.68 | 2.8 | |
| Draw recording ×2 | 1.34 | 2.2 (×3) | |
| .NET thread pool | 1.12 | 0.9 | |
| dispatch threads in `mach_msg2_trap` (×4) | 1.00 | none | Metal's and AppKit's work queues, completion handlers; macOS-only, off the frame's path |
| Server GC | 0.22 | 0.3 | one gen0 collection in the 4 minutes, 110 ms |
| JIT | 0.19 | 0.3 | |

Nothing off the main thread is relatively worse on arm64; the workers are not the limit.

**Verdict.** No change landed. The two arm64/macOS costs worth a game-side tweak are the
looping animations' `fmodf` (about 3% of the frame) and the locked `Singleton<T>.Instance` in
conveyor rendering (about 1%); neither is a one-line exact fix (the first needs a proven-exact
remainder, the second a transpiler), so they are noted here rather than done during the lease.
The runtime-level costs (write barriers, jump stubs, stubs) would need a runtime fork: no runtime
setting pays (§27.2). The frame
stats' own timing costs the Mac about 1.1 ms a frame, so Mac frame stats read about 6% high on
the main thread.

**Follow-up (2026-12-03).** Both are now exact tweaks, `fast-anim-frames` and
`fast-conveyor-steps` ([perf-wins.md](perf-wins.md#float-remainder-and-conveyor-steps-2026-12-03)).
The remainder takes 2–3 ns instead of `fmodf`'s 12–36 ns on the M2, but one pair on the late
colony showed no change in the frame (54.00 → 54.02 fps, `late` 7.21 → 7.19 ms); why the
profile's 0.46 ms did not come back is not known yet.

### 27.1 One hour on the real GPU

**Method.** Right after the profile, the same build, colony and settings for 60 minutes:
`soak.py --frame-stats --every 60 --stall-ms 100`, which now also samples the Metal device's
late drawables and its longest drawable wait (`MetalOcclusion`, added to soak.py for this run); the game's RSS
(`ps`) and phys_footprint (`footprint PID`, which prints whole GB) every minute from the
driver, since soak.py's own memory reading names the watcher process. Evidence:
`out/real-mac-results/2026-12-03n/soak/run/` (`soak.csv`, `footprint.csv`, `soak.json`,
`frame-stats.txt`, `soak.log`).

| | Result |
|---|---|
| Played | 3,600 s, 203,685 frames, 17.6 cycles; passed, no crash, no new log signature |
| Frame rate per minute | 52.3 to 58.9 fps; 55.3 in minutes 1–10, 55.4 in minutes 50–60: no drift |
| phys_footprint | 11 GB for the first 3 minutes, 13 GB at minute 4, 14 GB from minute 8, then 14–15 GB to the end: no growth after the first 10 minutes at the tool's 1 GB resolution |
| RSS | 5.7–8.3 GB, a sawtooth with the managed heap (macOS compresses the rest); mean 7.5 GB in the first 10 minutes, 7.3 GB in the last 10 |
| Managed heap | committed 6.6 GB at the start, 8.4 GB by minute 10, then 8.3–9.5 GB, 8.8 GB at the end; the heap's low points 9.0 GB in the first half, 9.4 GB in the second |
| GC | 36 gen0, 17 gen1, 16 gen2 collections; 5.25 s paused in the hour; at most 490 ms in one frame |
| Frames over 100 ms | 81 in 45 groups. 17 groups (1.8–2.6 s each, the longest frame 1.1–1.5 s) are the autosave at each new cycle (17 saves, 18.5 s in all); the other 28 are single frames of 108–516 ms, the GC's gen1 and gen2 pauses |
| Drawables | 0 late; the longest wait for one 13.7 ms in the hour (6.1 ms after the first minute, 10.1 by minute 5, 12.1 by minute 30): none over 100 ms |
| Metal | no device, validation or command buffer errors in the log; only the start-up's known render-target notes |
| Machine | lowest available memory 3.8 GB of 16 GB |

Nothing grows over the hour once the colony has settled (the first 10 minutes take the
footprint from 11 to 14 GB and the committed heap from 6.6 to 8.4 GB, as the heap reaches its
working size), and the frame rate holds. The hitches are the game's autosave and the GC's
older-generation collections, as on other platforms.

### 27.2 Runtime settings against the arm64 costs

**Question.** Can a runtime setting, a host setting or a code-generation choice cut the
write barrier, jump stubs, stubs and `Monitor` costs of the table above, without a runtime fork?

**What each setting changes** (read in the .NET 10 runtime source, `release/10.0`):

| Setting | What it changes on macOS arm64 | Risk | Verdict |
|---|---|---|---|
| `DOTNET_EnableWriteXorExecute=0` | nothing: on Apple arm64 `ExecutableAllocator::IsWXORXEnabled()` returns true whatever the knob says and double mapping is off (`utilcode/executableallocator.cpp`). Code memory is `MAP_JIT`, and writes go through `pthread_jit_write_protect_np` per thread, which costs only while code is written or patched, not in play | elsewhere it is a hardening trade-off (memory both writable and executable); here it has no effect | no lever |
| `DOTNET_GCWriteBarrier` (0 = default, 1 = region bits, 2 = region bytes, 3 = server) | which barrier is copied into the barrier page. The default with regions is the bitwise region barrier (`gc.cpp` `region_write_barrier_settings`): a store-release, the ephemeral range check, two lookups in the region-to-generation table, then a bit card set with an atomic `stsetb`. 2 sets a byte card without the atomic; 3 skips the range and generation checks and marks a 2 KB card for every reference store into the heap | 3 marks many more cards, so young collections scan more of gen2 (their cost is the card scan plus copying, [gc-pauses.md](gc-pauses.md)); 2 makes cards coarser. Both are supported runtime modes | measured below |
| `DOTNET_gcConcurrent=0` | the barrier variant with software write watch is switched in only while a background GC runs (`SwitchToWriteWatchBarrier`), so play between collections uses the same barrier either way | gen2 collections become blocking (1–2 s pauses on this colony) | not worth it |
| `DOTNET_UseGCWriteBarrierCopy=0` | the JIT would call `libcoreclr`'s own barrier, which the runtime patches in place; on macOS that page is code-signed image text, not `MAP_JIT` memory | expected to fail at the first barrier update; not tried | no lever |
| Jump stubs (`CodeHeapReserveForJumpStubs`, `InitialExecMemoryPercent`) | an arm64 `bl` reaches ±128 MB (x64's rel32 ±2 GB). The PAL reserves about 2 GB near `libcoreclr` and every loader heap draws from it, data too (`loaderheap.cpp`: "even non-executable stuff close to the executable code"); the barrier copy is reserved first. In §27's trace the JIT code lies 16 to 245 MB above the barrier page (`perf.map`), about 50 MB of code spread over the data heaps, and the 34 MB of it beyond 128 MB reaches the barrier and the runtime's helpers through jump stubs (the jump stubs' callers are the barrier's callers). The first knob only reserves room for stubs; the second applies only under an address-space rlimit | – | no lever without a fork (placing the barrier page, or code heaps apart from data heaps) |
| `DOTNET_TieredCompilation=0` | no tier-0 code and no call counting, so less code and fewer stubs; no dynamic PGO (guarded devirtualization) | slower loads, slower code | measured below |
| `DOTNET_TieredPGO`, `DOTNET_OSR_*`, `DOTNET_ReadyToRun=0` | none of them changes how calls or stores are made; ReadyToRun covers only the framework, whose hot methods are rejitted at tier 1 anyway | – | not measured |
| Cached interface dispatch instead of virtual stub dispatch | compiled into CoreCLR 10, but `UseCachedInterfaceDispatch` is a debug-only setting (`CONFIG_DWORD_INFO`, not `RETAIL_`), so a release runtime always uses VSD | – | needs a fork |
| `Monitor` fast path's `_tlv_get_addr` | the owner's thread id comes from a `__thread` variable, which on macOS is a call into dyld | – | no setting; the game-side fix (`Singleton<T>.Instance`) removes most of it |

All of these are process-wide; the GC and tiering settings are read once at start-up from the
environment (or the runtimeconfig), so the native host could set them before `hostfxr` starts.

**Method.** Ours as built on the rented M2 (macOS 27) for §27, the late-game colony (cycle
17,077) at 1920x1080 full screen, speed 3, frame stats on (`mac-runs.py perf --players ours
--frame-stats --startup-launches 0` with `--ours-env`): 12 windows of 600 frames, the first 3
dropped, one launch per variant, two for the baseline and for the server barrier. Main-thread ms
are frame stats' phases (update, late, render and the rest), which include their own timing
(§27: about 1.1 ms on the Mac). GC: the pauses and gen0 collections inside the kept windows.
Evidence: `out/real-mac-results/2026-12-03o/` (each `rt-*` folder: `report.json`,
`ours/U57-frame-split.json`, `ours/U57-perf.log`).

| Variant | fps | windows (min–max) | p99 ms | 1% low | main ms | GC in the kept windows | load s |
|---|---|---|---|---|---|---|---|
| baseline | 53.68 | 52.65–54.21 | 30.36 | 32.9 | 18.55 | 1 gen0, 96 ms | 13.4 |
| baseline, again | 53.97 | 52.83–54.72 | 30.45 | 32.8 | 18.43 | 1 gen0, 98 ms | 13.3 |
| `GCWriteBarrier=3` (server) | 54.40 | 53.40–54.93 | 30.09 | 33.2 | 18.35 | 1 gen0, 100 ms | 13.3 |
| `GCWriteBarrier=3`, again | 53.74 | 52.79–54.67 | 30.27 | 33.0 | 18.56 | 1 gen0, 97 ms | 12.9 |
| `GCWriteBarrier=2` (region bytes) | 53.56 | 52.58–54.49 | 30.22 | 33.1 | 18.62 | 1 gen0, 102 ms | 12.9 |
| `TieredCompilation=0` | 48.14 | 46.50–48.84 | 32.78 | 30.5 | 20.67 | 1 gen0, 100 ms | 16.8 |

The two baselines differ by 0.3 fps, and the server barrier's two launches by 0.7: its mean is
0.25 fps (0.4%) above the baseline's, inside the noise, and what it could save at most (the
range check and region lookups, about 0.1 to 0.2 ms of the barrier's 0.41, less the card load
it does instead) does not show. Byte cards change nothing. Tiering off costs 10% (no dynamic PGO), more than the stubs it
removes. Where the barrier's 0.41 ms goes, from the trace's addresses in the barrier page: 0.12
ms in the by-ref and checked entries (loading the copied value and the heap-range check), 0.18
ms at the store-release and the range check after it, 0.10 ms waiting on the region table
lookups; the store-release is the arm64 part that no barrier variant removes.

**Verdict.** No runtime or host setting pays on the Mac, so the defaults stay as they are: the
barrier settings are within the noise and would make young collections scan more cards, W^X
cannot be turned off on Apple arm64, and the jump stubs, stub dispatch and `_tlv_get_addr` have
no setting. Windows and Linux are unchanged and were not measured: x64 has no jump stubs, and
its barrier costs 0.12 ms.

**Satori (the approved fork), for the record.** Satori's arm64 barrier (VSadov/Satori,
`vm/arm64/patchedcode.S`) stores a reference with a plain `str`, no store-release, when the
source object is in a region the current thread owns and the target is in the same region and
not yet exposed: the common case of a thread filling objects it just made. Other stores keep
`stlr` and add a load of the source region's header, a thread-id compare, the barrier state and
a card set or dirtying. On this frame that could save part of the 0.18 ms at the store-release,
against a header load per store; about ±0.1 ms either way, so a fork is not worth it for the
barrier. It changes neither the jump stubs (the barrier still lives in a copied page that JIT
code reaches through `bl`) nor stub dispatch; its case is the pauses (concurrent compaction),
as [gc-pauses.md](gc-pauses.md) has it.

## 28. M12: the minimum macOS and Intel (items 4 and 9, 2026-12-03)

`.github/workflows/macos-compat.yml` runs the player on a runner named at dispatch: the machine
and its Metal device, the build (osx-arm64 or osx-x64, our executable over the apphost) with
each Mach-O file's architecture and minimum macOS and a dlopen of each library, every Metal
program and pipeline built by the device, `scripts/check-native-crash.sh mac`, the device scenes
offscreen, the main menu and two colonies in a window (`scripts/render-smoke.py`), and optional
e2e specs. Its findings go to an artifact as each stage ends, as a runner that dies takes the
job's log with it.

### 28.1 The minimum macOS: 15.0

**No free runner below macOS 15.** `macos-14` was dispatched
([46728566742](https://github.com/tigin-backwards/oni-moono/actions/runs/46728566742)) and
refused after 22 minutes in the queue: "The configuration 'macos-14-arm64-us-default' is not
supported". GitHub's image list (actions/runner-images, 2026-12-02) offers macOS 15 and 26 on
arm64 (`macos-15`, `macos-26`/`macos-latest`) and on Intel (`macos-15-intel`, `macos-26-intel`);
`macos-13` was retired earlier. So macOS 14 and older cannot be tested here.

**What sets the floor:**

| Part | Its minimum | Source |
|---|---|---|
| BRUTAL's dylibs (GLFW 3.5.1, FreeType, libpng, zlib, stb, SDL 3, SDL3_ttf) | **15.0** (`LC_BUILD_VERSION` minos of every osx-arm64 dylib) | §3.1 |
| .NET 10 | binaries 12.0 (10.0.13's runtime, apphost and createdump); **supported on 15, 26 and 27**, with 14 out of support since 2026-09-14 (dotnet/core `release-notes/10.0/supported-os.md`) | the runtime pack |
| .NET 11 (queued) | binaries 14.0 | the 11.0.0 runtime pack |
| Klei's game | `LSMinimumSystemVersion` 12.0; plugins 10.7–11.5 | §1.2 |
| Our Metal calls | 11.0 at most (`preserveInvariance`, `supportsBCTextureCompression`, the latter asked with `respondsToSelector:`); nothing of Metal 3 | `src/OniMoono.Desktop/Metal` |
| Our executable | its own code builds for 11.0 with `-Werror=unguarded-availability-new` | `build-mac.sh` |

**macOS 15 works.** On `macos-15` (15.8.2, Apple Paravirtual device, families Apple1–5, Mac2 and
Common1–3) the whole workflow passed
([46936803806](https://github.com/tigin-backwards/oni-moono/actions/runs/46936803806)): every
Metal program compiled and 577 pipelines built with 0 failures (522 MSL sources in 10.3 s), the
device scenes (11 drawn, 0 failed), the main menu, the early colony (loaded in 15 s) and the late
colony (27 s) captured with no new signature, and the crash checks 208 ok, 0 failed. dlopen loads
39 of the player's 40 libraries there; the 40th is BRUTAL's VulkanEx, which needs a Vulkan loader
macOS lacks and the player never loads on a Mac.

**So the minimum is 15.0, set in three places:**

- **The executable** (`build-mac.sh`'s `min`, compiled in as `MOONO_MACOS_MIN`): it is built for
  macOS 11.0 and checks the running version itself (`host_linux.c`, `macos_too_old`, from
  `kern.osproductversion`) before anything else loads. Below 15.0 it writes "Moono could not
  start: this version of macOS is too old: it needs macOS 15.0 or later, and this Mac runs
  macOS 14.7.1" to standard error and Player.log, shows a CoreFoundation alert (no application of
  ours needed; none with `ONI_HOST_NO_DIALOG=1`), and exits 1. Built for 15.0 instead, it would
  meet dyld's or a missing symbol's failure on an older Mac before any code of ours ran.
- **The bundle** (`OniMoono.app`, `Info-mac.plist`): `LSMinimumSystemVersion` 15.0, so Launch
  Services refuses a start through the bundle on an older macOS with its own message.
  `build-native-host-mac.sh` and `check-macos-archive.py` check that it matches `build-mac.sh`.
- **The published runtime**: .NET's own binaries keep their 12.0; nothing in a publish sets a
  higher one, and the executable's check stands in front of them.

`check-native-crash-mac.sh` covers the check on every `macos-native.yml` run with a stand-in
version (`ONI_MOONO_TEST_MACOS_VERSION`): 14.7.1 exits 1 with the message and starts nothing,
the alert shows (closed by `ONI_MOONO_TEST_ALERT_SECONDS`), 15.0 plays to its end with 0, and the
executable's own minos is 11.0. What runs on a real macOS 14 (dyld's verdict on BRUTAL's 15.0
dylibs, the alert's look) is not measured: no runner has it.

**Found on macOS 15 and fixed:** the lldb there (Xcode 16) loaded no image from our Mach-O core's
"all image infos" note, so `lldb --core` showed bare addresses
([46759570800](https://github.com/tigin-backwards/oni-moono/actions/runs/46759570800)); macOS
26's lldb takes an entry's load address alone. Each entry now lists its segments at their load
addresses, and lldb on macOS 15 reads the core (10 threads, 309 images,
[46765138176](https://github.com/tigin-backwards/oni-moono/actions/runs/46765138176)).

### 28.2 Intel (x86_64) on macos-15-intel

**The machine** (`macos-15-intel`, macOS 15.7.9): Intel Core i7-8700B, 4 CPUs, 15 GB, Macmini6,2
virtual. Its GPU is the **Apple Paravirtual device as well, but much smaller**: "Metal 2",
families Common1 and Common2 only (no Mac2), 64 MB of VRAM, no unified memory, a recommended
working set of 1,073 MB (arm64's: 5,010 MB, Mac2, unified), BC textures and MSAA 4 supported.
The runners are scarce: one dispatch never got a runner in 5.5 hours
([46936726500](https://github.com/tigin-backwards/oni-moono/actions/runs/46936726500), canceled),
another waited 55 minutes.

**The build.** BRUTAL has no x86_64 natives, so the workflow brings them: GLFW built from
RocketWerkz's fork (3.5.1 with scroll detail, trackpad gestures and desktop video modes, BRUTAL's
source) at a pinned commit, stb_image with stb_image_write built from pinned sources (BRUTAL's
`libstb` exports), and Homebrew's FreeType, SDL 3 and SDL3_ttf. The osx-x64 publish, our
executable built with `ARCH=x86_64` and the universal Steam double go with them. dlopen loads 27
of 27 libraries; minos: .NET's 12.0, our executable 11.0, Homebrew's bottles 14.0, the built
GLFW and stb 15.0, Klei's plugins x86_64 10.7–11.5. An Intel release would need these natives
from BRUTAL or our own builds.

**What differs from arm64, and what it showed:**

| | arm64 (`macos-15`) | x86_64 (`macos-15-intel`) |
|---|---|---|
| GLFW | BRUTAL's | Homebrew's lacks `glfwSetScrollDetailCallback`: Metal never started, the fallback to OpenGL found no pixel format ("NSGL: Failed to find a suitable pixel format") and the player ended with that exception ([46791870935](https://github.com/tigin-backwards/oni-moono/actions/runs/46791870935)). With RocketWerkz's fork it starts. |
| Metal programs | 577 pipelines, 0 failures, 10–20 s | 577 pipelines, 0 failures, 53.8 s ([46834473483](https://github.com/tigin-backwards/oni-moono/actions/runs/46834473483)) |
| Mach-O checks | arm64 slices | x86_64 slices of every file; the archive check (`check-macos-archive.py`) knows arm64 only, as no Intel archive is made |
| The game's own core | ARM_THREAD_STATE64 | **was not written at all** (`crash_core_write` was arm64 only); now x86_THREAD_STATE64 with the fault's registers: "dump a Mach-O core (5168 KB, the game's own)", lldb reads it (12 threads, 309 images) |
| Frame-pointer stack | x29/lr | rbp chain; x86_64 has no link register, so a leaf's return address is now taken from the stack pointer when it points into an image; "in libSystem's strlen, reading" passes |
| Mach exceptions | the PAL's ports with signals behind them, `PAL_MachExceptionMode=2` | the same handling; faults on the main thread and a managed thread recorded as on arm64 |
| createdump | "may not read the game here" | "createdump's access: granted, createdump ran" |
| Drawing | menu and colonies pass | **the runner died while the player drew** (below) |

The crash checks on Intel
([46997437100](https://github.com/tigin-backwards/oni-moono/actions/runs/46997437100)) passed 30
in a row: the minimum-version cases, `managed-null`, `main` (fault line, stack, end, the game's
own core, lldb on it, createdump when asked) and `worker` up to its dump line. Then the run made
no progress until the step's 80-minute alarm; the next case is `thread` (a fault on a native
thread). The harness's `within` is a SIGALRM, which a process that blocks it outlives, so this
reads as the player hanging there; not diagnosed further.

**Drawing loses the Intel runner.** In all three runs where Metal started, the job never ended
once the player drew: the windowed render run (main menu first) printed nothing for its 25
minutes ([46834473483](https://github.com/tigin-backwards/oni-moono/actions/runs/46834473483)), or
"The hosted runner lost communication with the server"
([46932625108](https://github.com/tigin-backwards/oni-moono/actions/runs/46932625108)); with the
crash checks moved first, the offscreen device scenes (64x64 targets) never
finished either, until the job's 5.5-hour limit (46997437100). The device has 64 MB of VRAM and
a 1 GB working set, and arm64's runners draw the same scenes in seconds; whether the VM's
paravirtual GPU or our device hangs it is not known, as nothing survives the runner. So the
menu, a colony, the e2e subset (`macos/metal-gate`, `menu-tiles`, `gas-view`,
`overlap-manual`) and the crash window never ran on Intel. That needs a real Intel Mac.

## Appendix: commands

```
python3 -I macho.py <files>                                   # slices, minos, ids (scratch script)
dotnet out/bin/ShaderSurvey/release/ShaderSurvey.dll summary|check-metal|compare-metal|bundles DATADIR
dotnet out/bin/ShaderSurvey/release/ShaderSurvey.dll dump DATADIR '*' OUT 14
dotnet out/bin/AssemblyDiff/release/AssemblyDiff.dll LINUX.dll LINUXDIR MAC.dll MACDIR
OniMoono --game OxygenNotIncluded.app --check-natives --native-arch arm64 --native-dir out/publish/osx-arm64
gh workflow run macos-probe.yml --ref master
gh workflow run macos-idle.yml --ref master -f players=original,ours  # §23
```

DATADIR is `OxygenNotIncluded.app/Contents/Resources/Data`.
