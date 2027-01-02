# Unity API gaps

What Unity's public API has and ours lacks, which of it the game and Workshop mods use, and what
was done about it (2026-11-05). Behavior of every member added was measured in the original
player with UnityProbe's `apigaps` scenario (`tools/UnityProbe/ApiGaps.cs`,
`tests/e2e/probe-apigaps.yaml`, `tools/UnityProbe/ag-check.py` to compare the two players' lines).

## How the gaps were found

`scripts/apisurface.sh` (`tools/ApiCheck --surface`) works in two steps, from metadata only:

1. It compares, by name and signature, every public type and member of the Unity assemblies the
   game ships with the engine and our UI packages. The assemblies are the frozen U59 install's
   (`~/projects/oni-linux`). U60's (`~/projects/oni-linux-761211`) give the same mod-referenced
   list.
2. It reads the IL of the Workshop corpus in `out/ws` (2,898 items, static metadata reading
   only; nothing is loaded or run).

A mod's DLLs are those `KMod.DLLLoader` could load: the top of the mod's folder and of each
`archived_versions/*` folder, without copies of Unity's or the game's assemblies. Scanning every
DLL under a mod instead finds 456 gaps (268 types), almost all in copies of
`UnityEngine.*Module.dll` left in mods' `bin/` folders, which the game never loads.

Unity's surface: 3,490 public types and 37,061 members in 75 assemblies.

- Ours lacked 2,749 types (22,201 members) and 5,704 members of types it has (515 of them
  `[Obsolete]`).
- The game's own assemblies use none of them (`scripts/apicheck.sh`: 0 missing).
- Workshop mods referenced 62 of them (19 types) from 24 mods.
- 21 more references name members the shipped assemblies do not have either (built against
  older game versions: TMP's `FaceInfo`, `TMP_FontAsset.fontInfo`). Those fail in the original
  too.

String literals naming a missing member of a type the same mod references (a hint of reflection
by name) matched 145 members. The ones looked at are common words (`Scale`, `Invoke`, `Update`,
`identifier`, `Assert`) in Harmony patches and logging, not reflection on Unity members. The list
is in the surface report's `MOD STRINGS` section and its JSON's `modReflection`.

## The three known gaps

- `RenderTexture.active = rt` now binds rt as `Graphics.SetRenderTarget` does. Measured:
  - GL.Clear, GL immediate drawing and ReadPixels after it go to rt, also when another target
    was bound with SetRenderTarget.
  - The viewport covers the whole target (also when rt was active already, after a 2 × 2
    `GL.Viewport`).
  - A texture not created is created. Null is the back buffer.
  - `active` is the target after `Graphics.SetRenderTarget` and after `Graphics.Blit` (with or
    without a material).
  - Inside a camera's `onPostRender` it is the camera's target texture.
  - After `Camera.Render()` it is what it was before (null or a texture), and GL.Clear goes
    there. The next frame it is null.

  Ours differed only inside `onPostRender` (it kept the previous target) and in binding nothing
  on a set. The binding is the engine's, so GL, Metal and u60's Vulkan device all follow it.
- Shader property introspection, from the parsed property block: `FindPropertyIndex`,
  `GetPropertyNameId`, `GetPropertyFlags`, `GetPropertyDescription`, `GetPropertyAttributes`,
  `GetPropertyDefaultFloatValue`, `GetPropertyDefaultVectorValue`, `GetPropertyDefaultIntValue`,
  `GetPropertyRangeLimits`, `GetPropertyTextureDimension` and `GetPropertyTextureDefaultName`.
  Measured on the 82 shaders the original has loaded at the main menu:
  - Every getter on every property of the 77 both players load gives the same value or the same
    exception.
  - The typed getters throw ArgumentException "Property type is not Float or Range." / "Color or
    Vector." / "Range." / "TexEnv." / "Texture." / "Int.". An index out of range throws
    ArgumentOutOfRangeException for `propertyIndex`.
  - `FindPropertyIndex` is case-sensitive and -1 for unknown names, "" and null.
  - The default texture name is as declared ("grey" stays "grey").
- RenderTexture constructors: `(w, h, depth, RenderTextureFormat, RenderTextureReadWrite)`,
  `(w, h, depth, RenderTextureFormat, int mipCount)`, `(w, h, depth, DefaultFormat)`,
  `(w, h, depth, GraphicsFormat)`, `(w, h, depth, GraphicsFormat, int mipCount)`,
  `(w, h, GraphicsFormat, GraphicsFormat)` and `(w, h, GraphicsFormat, GraphicsFormat, int)`, with
  `depthStencilFormat`, `stencilFormat`, `dimension` (and `Texture.dimension`) and
  `SystemInfo.GetGraphicsFormat(DefaultFormat)`. Measured (gamma color space):
  - None of them checks its arguments.
  - readWrite sRGB gives sRGB false.
  - BGRA32 falls back to ARGB32 with a warning.
  - A depth format as the color is an error and R8G8B8A8_UNorm.
  - B8G8R8A8, compressed formats and YUV2 (DefaultFormat.Video) are an error and a destroyed
    object.
  - An invalid depth format is an error and D24_UNorm_S8_UInt (D16_UNorm_S8_UInt silently so).
  - DepthStencil and Shadow use 24 and 16 bits whatever the depth.
  - mipCount is the descriptor's (-1 for 0 or less) and `useMipMap` keeps it.
  - Create fails, with the original's errors, for a size of 0, a mip count over the full chain
    and no format at all.
  - An sRGB GraphicsFormat warns at Create.

  Found on the way and fixed: runtime render textures (constructed, from a descriptor,
  temporary) clamp (ours repeated), read `isReadable` true, temporaries have anisoLevel 0, and
  the descriptor's mipCount is -1 without a request (ours: 1).

## Mod-referenced gaps

Count is the mods referencing the member from a loadable DLL (the game itself uses none). For the
particle renderer and custom data rows dated 2026-11-27, it is the mods whose asset bundles use
the feature (the corpus's bundles read with UnityPy; no DLL references them). After
this work 42 of the 62 references (10 types) remain, from 13 of the 24 mods. These reference
none: Mod Manager, bottle emptier extend, telescope auto research, generic fabricator, starship,
Support Package+, UpgradeConduits, Lightning fast Menus, Futur's Timelapser, Clean Memory &
Performance Capture and God Tools.

| Member | Mods | Mods (rank in the catalog) | Done |
|---|---|---|---|
| `UploadHandler`, `UploadHandlerRaw`, `UnityWebRequest.uploadHandler` | 4 | Mod Manager (#26), bottle emptier extend (#63), telescope auto research (#301), generic fabricator | fixed |
| `UnityWebRequest.Post(string, string)` | 3 | bottle emptier extend, telescope auto research, generic fabricator | fixed |
| `Input.inputString` | 4 | Refreshpicks (#1479), Superduplicant (#1499), Custom Material Costs, 联机 Mod (Multiplayer) (U60) | fixed (2026-12-09): the characters typed since the previous frame, from the feed IMGUI's characters come from, measured on the Linux player (UnityProbe `text`, `tests/e2e/probe-inputstring.yaml`): typed text as typed (ä, Shift's capitals, keypad +), Backspace `\b`, Return `\r`, Tab `\t`; Keypad Enter, Escape, Delete, Insert, arrows, Home, End, function keys and Ctrl's chords nothing; the same while a uGUI InputField or a KInputTextField has focus; "" on frames without typing, the same all frame, "" from a worker thread without an error. Left: Alt+C types `c` in the original and nothing here (GLFW passes no character with Alt or Ctrl); key repeat and IME commits not measured (Xvfb neither repeats XTEST keys nor has an IME); Windows not measured |
| `VideoPlayer` source, url, renderMode, timeUpdateMode, sendFrameReadyEvents, errorReceived, frameReady, width, height | 2-3 | Rookie 100-Day Quest Guide (#943), Modular Power (#1865), Extra Twitch Events | types fixed (Modular Power's fields of ErrorEventHandler kept its types from loading); members open: playing from a URL needs a file source in the video engine (only VideoClips play); measured so far: a missing file raises errorReceived "VideoPlayer cannot play url : URL\nCannot read file.", an .mp4 "VideoPlayer cannot play url : URL", url reads "" with a VideoClip source |
| `ParticleSystem.Burst`, `EmissionModule.SetBurst`/`burstCount`/`rateOverTimeMultiplier`, `MainModule.startSize`, `velocityOverLifetime` | 2-3 | Metal Bird Volcano (#2758), Metal Hatch Volcano (#2580), Extra Twitch Events | open: velocity over lifetime needs the simulation; measured in the probe's "ps" part (burst clamps and errors, burstCount 0 to 8, defaults, local and world space velocity) |
| `GUILayout.SelectionGrid` (2 overloads), `GUILayout.PasswordField` | 2 | ModTools (#1676), AI Advisor | open: measured rects in the probe's "gui" part (grid rows 42 high for two rows, 0 for xCount 0 with a warning) |
| `DownloadHandlerBuffer`, `DownloadHandlerFile` | 1 | Mod Manager (#26) | fixed |
| `UnityWebRequestTexture`, `DownloadHandlerTexture` | 1 | starship (#1643) | fixed |
| `NativeArray<T>(int, Allocator, NativeArrayOptions)`, `Allocator`, `NativeArrayOptions` | 1 | Support Package+ (#717) | fixed |
| `SpriteRenderer.drawMode`, `SpriteDrawMode` | 1 | UpgradeConduits (#2103) | fixed (Tiled is kept and drawn as Sliced) |
| `AnimationCurve.RemoveKey` | 1 | Lightning fast Menus (#492) | fixed |
| `AnimationCurve.SmoothTangents` | 1 | Extra Twitch Events | fixed |
| `Camera.ResetCullingMatrix` | 1 | Futur's Timelapser | fixed, with `cullingMatrix` |
| `GarbageCollector.CollectIncremental`, `incrementalTimeSliceNanoseconds` | 1 | Clean Memory & Performance Capture | fixed |
| `Collider.bounds`, `Collider2D.bounds` | 1 | God Tools (#1789) | fixed, with BoxCollider's and SphereCollider's center and size |
| `Graphics.CopyTexture(Texture, Texture)` | 1 | Configurable Build Menus (#1402) | open: needs a device copy in the GL and Vulkan devices; measured: a readable source copies CPU and GPU data, a non-readable one only the GPU's (Apply then uploads the old CPU data), mismatched sizes, mip counts or nulls are errors and copy nothing |
| `AudioSource` playback, `AudioClip.Create` | 1 | Alert Voice | open: Unity's own audio output does not exist here (the game plays through FMOD) |
| `Rigidbody2D.AddForce`, `AddTorque`, `angularVelocity` | 2 | Extra Twitch Events, Chaos Events for Twitch Integration (#1817) | open: no 2D physics simulation |
| `TrailRenderer`, `ParticleSystem.Particle` triggers | 1 | Extra Twitch Events | open: no trail rendering, no particle collision |
| `ParticleSystemRenderer` custom vertex streams (set in a bundle) | 8 | The Capsules 2.0 (#81), Decor Pack I (#137), Portal Network (#220), Bio-Inks (#258), Spring Festival Pack (#1468), Extra Twitch Events (#1812), WannaPrint: Bio-Inks (#2137), Portal Network+ (#2367) | fixed (2026-11-27): streams pack in order into TEXCOORD0.xyzw, TEXCOORD1.xyzw, …, as `BakeMesh` gives them in the original (UnityProbe `particlestreams`); varying random, noise, rotation and vertex id streams read 0 |
| `ParticleSystem.customData` (the custom data module, set in a bundle) | 4 | The Capsules 2.0, Portal Network, Spring Festival Pack, Portal Network+ | fixed (2026-11-27): Custom1 and Custom2 are the module's curves or gradient at the particle's normalized age |
| `ParticleSystemRenderer.flip` | 3 | The Capsules 2.0, Portal Network, Portal Network+ | fixed (2026-11-27): that proportion of the particles mirrors its texture coordinates, or its mesh's x |
| `ParticleSystemRenderer` mesh particles (`renderMode` Mesh, `mesh`) | 4 | The Capsules 2.0, Portal Network, Spring Festival Pack, Portal Network+ | fixed (2026-11-27): the mesh scaled, pivoted and turned per particle, View, Local and World alignment |
| `ParticleSystem.textureSheetAnimation` (set by script), `ShapeModule.shapeType`/`radius`/`angle`, `MainModule.duration` (set) and `startSize`, `ParticleSystemRenderer.lengthScale` | 1 | Blow Dryer Fixed | fixed (2026-11-28): Unity's defaults and setter clamps (UnityProbe `particlesheet`); script frames are fractions of the sheet, kept at 0.9999 at most; Sprite mode, single-row animation, speed-driven time and unsimulated shape types read back as set and are logged (the sheet off, or emitted from the origin) |
| Single-sided edge shape, velocity over lifetime, noise, plane collision, rotation by speed, single-row texture sheets, 3D rotation on billboards (set in a bundle) | 1 | Decor Pack S - Winters Delight (#336, issue #164) | fixed (2026-12-02): as the original's (UnityProbe `particlesnow`); noise is a field of Unity's strength and scale, not Unity's own; orbital and radial velocity, world collision and noise's size amount are not simulated |
| `Physics.SyncTransforms` | 1 | MultiCore Optimizer (U60 #1537) | fixed (2026-12-09): nothing to apply, as in the original; this game's PhysicsManager has autoSyncTransforms on, so the original's raycasts already see a collider moved, scaled or reparented the same frame (UnityProbe `sync`), and ours read Transforms at query time; callable from any thread |
| `Physics.simulationMode`, `SimulationMode`, `Physics2D.simulationMode`, `SimulationMode2D` | 1 | MultiCore Optimizer (U60 #1537) | open: the mod catches the TypeLoadException and logs a warning ("Unity physics settings unavailable"); ours simulates no 3D physics at all |
| `Texture2D.ignoreMipmapLimit` | 1 | EarthCrops [Beta] (U60 #2955) | fixed (2026-12-09): the texture's flag, measured (UnityProbe `mipmap`): true for a script's texture, the file's for a loaded one, kept by LoadImage, Reinitialize and Apply(makeNoLongerReadable), false once destroyed; setting it throws UnityException on a texture that is not readable, even to its current value; set false, a script's texture still draws its first level (activeMipmapLimit 0) |
| `Texture.isDataSRGB` | 1 | All Duplicants is black!!! (U60 #3416) | fixed (2026-12-18): measured (UnityProbe `srgb`, gamma color space): a script's texture is sRGB unless made linear or of a UNorm GraphicsFormat, whatever its TextureFormat; Reinitialize and Instantiate keep it; a loaded texture has its file's color space (anim atlases linear, sprites sRGB); a render texture is never sRGB, whatever its readWrite or GraphicsFormat; readable from any thread, NullReferenceException once destroyed |
| `RenderTexture.GetTemporary(..., RenderTextureReadWrite)` sRGB, `RenderTextureDescriptor.sRGB` (set) | 1 | All Duplicants is black!!! (U60 #3416) | fixed (2026-12-18): measured (UnityProbe `tempsrgb`, gamma color space): every read/write mode gives a UNorm temporary that reports sRGB false (ours made sRGB ones), so a released temporary of one mode serves any other; setting a descriptor's sRGB true keeps it UNorm; a texel's Blit and ReadPixels round trip is exact in every mode. The devices already stored the sRGB formats as UNorm, so nothing drawn changes |
| `Object.Instantiate(Texture2D)` | 1 | All Duplicants is black!!! (U60 #3416) | fixed (2026-12-18): measured (UnityProbe `texclone`): name + "(Clone)", size, format, mips, color space, readability, sampler settings and ignoreMipmapLimit kept, updateCount 0, hide flags None; a readable texture's texels copied, unapplied changes included, and not shared after; a non-readable one's not copied (the clone draws opaque black; a loaded one logs "No texture data available. Please mark the texture readable or don't instantiate it."). Left: the original's clone draws the source's applied texels, ours its CPU copy (an unapplied change shows) |
| `Texture2DArray` constructors, `GetPixels`, `GetPixels32`, `SetPixels`, `SetPixels32`, `Apply`, `allSlices` | 0 | none (UnityProbe; the game loads arrays from its files) | fixed (2026-12-18): measured (UnityProbe `texarray`): every TextureFormat, GraphicsFormat and DefaultFormat constructor; sRGB unless linear or UNorm; texels white until set; Repeat and Bilinear; mip counts clamped to the full chain; invalid sizes log and throw "Failed to create 2D array texture because of invalid parameters."; the member's ArgumentExceptions ("Texture2DArray.SetPixels: invalid array element. (Texture 'arr')" and the like); RFloat reads (r, 1, 1, 1); Apply's mips per element; Instantiate copies. A GraphicsFormat constructor without MipChain makes one level. Found on the way, open: the original's CPU decoder reads a DXT5 block whose first color is not greater as DXT1's three-color block and widens 5-bit channels by bit replication (ours: always four colors, c / 31); its Apply builds mips truncating (ours rounds, a byte more on .5); the probe saw a repeated identical error each time in the original, once in ours (not looked into). Height 0's log line is not measured |
| `Cubemap` constructors, `GetPixel`, `SetPixel`, `GetPixels`, `SetPixels`, `Apply` | 1 | Unity Explorer (cubemap preview) | fixed (2026-12-18): measured (UnityProbe `cubemap`): linear from a TextureFormat, by format from a GraphicsFormat; texels 0xCD until set; Clamp; an undefined face or mip in GetPixel logs and reads white, in GetPixels throws "Cubemap.GetPixels: invalid cubemap face. (Texture 'cube')"; non-readable errors as measured; Instantiate copies. Left: the devices draw no cubemap (a cube sampler reads the default cube); SmoothEdges, CopyPixels and GetPixelData stay open |
| `SceneManager.sceneCountInBuildSettings`, `SceneUtility`, `SceneManager.GetSceneByBuildIndex` | 1 | Unity Explorer | fixed (2026-12-18): measured (UnityProbe `scenes`): 3 (launchscene, frontend, backend); paths by index, "" outside; build index by path or name, -1 for unknown, "" and null; GetSceneByBuildIndex invalid for an unloaded scene, ArgumentException outside the build settings; all from any thread |
| `AudioSource.volume` | 1 | OniOnline (U60 #3239) | fixed (2026-12-09): 1 by default, clamped to [0, 1] when set, NaN kept, copied by Instantiate, from any thread (UnityProbe `volume`); the game turns Unity's audio off (AudioManager m_DisableAudio), so no AudioSource sounds in the original either; Play and the rest stay open |
| `ParticleSystem.SetCustomParticleData` | 0 | none | open: custom data comes from the module only |
| Mesh particles aligned to Facing or Velocity | 1 | The Capsules 2.0 (Velocity) | open: drawn world-aligned |
| Mesh particles flipped on y or z | 0 | none | open: not drawn (logged) |
| Billboard normals with a pivot z | 1 | The Capsules 2.0 | open: not measured in the original |

The three members of 2026-12-09 were found by the U60 new-mods sweep, not by
`scripts/apisurface.sh`: they are not in the 2026-11-05 scan's list, and OniOnline's code sits in
an `implementation/` folder its loader DLL loads at run time, which the scan (the folders
`KMod.DLLLoader` loads) does not read. ApiCheck stays a gate over the game's own assemblies; the
mods' references are this page's survey, run again when the corpus grows.

Seen while measuring them and left open: in the original, setting
`QualitySettings.globalTextureMipmapLimit` from a script at the main menu left
`activeMipmapLimit` 0 on loaded textures that follow the limit, and a loaded readable 8 × 8
texture with four levels drew the same at limits 0, 1 and 2. `TextureQuality` drops levels of
loaded textures at limit 1 (the game's Low Res Textures quality level); whether a script's
setter alone does so in Unity is not settled.

Smaller differences the probe showed and that were left:

- PhysX widens 3D collider bounds by a few ulps (1.3660257 against 1.3660254).
- A render texture asked for D16_UNorm_S8_UInt gets D24_UNorm_S8_UInt, but its descriptor
  reports the request (ours reports what it got).
- A sprite renderer's bounds have a z extent of 0.1 in the original (0 here).
- The original logs "ReadPixels was called to read pixels from system frame buffer, while not
  inside drawing frame." and "Releasing render texture that is set to be RenderTexture.active!",
  and warns that a tight-mesh sprite may not tile well.
- Mono prints `R` floats with nine digits (the same floats).

## Unreferenced gaps

Nothing in the game or the corpus references the rest, and it is not implemented. After this
work, 2,736 types with 22,123 members and 5,649 members of present types remain, the open rows
above included. By assembly, before this work (types missing, their members, members missing
from present types):

| Assembly | Missing types | Their members | Missing members |
|---|---|---|---|
| UnityEngine.CoreModule | 891 | 6,024 | 2,565 |
| UnityEngine.UIElementsModule | 584 | 4,091 | 326 |
| UnityEngine.Physics2DModule | 184 | 2,866 | 538 |
| UnityEngine.ParticleSystemModule | 67 | 678 | 522 |
| UnityEngine.PhysicsModule | 83 | 855 | 342 |
| UnityEngine.AnimationModule | 67 | 744 | 176 |
| Unity.TextMeshPro | 50 | 286 | 379 |
| UnityEngine.AudioModule | 84 | 478 | 111 |
| Unity.Timeline | 45 | 306 | 83 |
| UnityEngine.TextCoreTextEngineModule | 11 | 151 | 191 |
| UnityEngine.IMGUIModule | 15 | 82 | 96 |
| UnityEngine.TilemapModule | 20 | 148 | 92 |
| UnityEngine.VideoModule | 11 | 54 | 57 |
| UnityEngine.UI | 13 | 75 | 31 |
| 37 modules of which ours has no type (AI, AndroidJNI, Terrain, VFX, XR, analytics, the web request asset-bundle, audio and WWW modules, …; the texture one before this work) | 588 | 5,139 | 0 |
| 11 more (AssetBundle, Grid, InputLegacy, SpriteShape, UnityWebRequest, UI, …) | 36 | 224 | 195 |

The present types missing the most members: CommandBuffer (335), Physics2D (297), TMP_Text (197),
Physics (195), Mesh (183), Graphics (121), Animator (117), QualitySettings (115), Rigidbody2D
(114), VisualElement (112), Camera (110), Rigidbody (103), SystemInfo (101), Light (96),
ParticleSystem.ShapeModule (92), AudioSource (91). The full list, member by member, is
`out/apisurface.txt` after `scripts/apisurface.sh`.

## Since then

- `Mathf.MoveTowardsAngle` (#247; 更多智能飞寻机, uploaded after the sweep above). The `angle` part of
  `apigaps`: 4,003 values over 400 pairs of angles have the same bits in both players.
- The sweep of 2026-12-31 (3,200 mods, in both catalogs and newer): 61 references of 14 types were missing.
  Fixed, measured in the original (UnityProbe `apigaps`, parts `redirect` and `newer`):
  - `TMP_UpdateManager` (MultiCore Optimizer 3836529420): a patch attribute names it, and the mod reads
    its attributes outside its `try`, so its load failed and the game quit. The type is there and empty;
    a patch of its private methods is skipped by the mod, as after a game update.
  - `Graphics.DrawMesh` with a `LightProbeProxyVolume` (the same mod, which draws every animation with it),
    `Physics.simulationMode`, `Physics2D.simulationMode`, `Physics.autoSimulation`.
  - `UnityWebRequest.redirectLimit` (a trading mod's AI chat 3850136988). Ours left redirects to .NET's
    handler, which differed further: `url` stayed the first one, past the limit the 3xx was a success, a POST
    kept its body on no status but 307 and 308, and an `Authorization` header never followed. Now as the
    original on every status, but for login headers, which stay with their host.
  - `ScreenCapture.CaptureScreenshotAsTexture()` (3843557037), `SpriteRenderer.tileMode` (3734826909),
    `ParticleSystem.MainModule.useUnscaledTime` (3807965885), `Display.Activate`, `Canvas.targetDisplay` (set)
    (Unity Explorer).

  A screenshot taken in `Update` can be a few frames old here; at the end of the frame it is this
  frame's, as in the original.

  No loss in play: `ProfilerRecorder`'s samples (Resource Hub 3847408270 finds the `GC.Alloc` recorder
  invalid in the original too). Open: `SceneManager.LoadScene(string, LoadSceneMode)` (Unity Explorer's
  scene buttons), `UnityWebRequestMultimedia` and `AudioSource.PlayOneShot` (Jlib; no Unity audio output),
  `LowLevelPhysics2D.PhysicsQuery` (3630759126, whose decompiled code never names it), and those in the table above.
- Everyday math and object calls no mod is known to need yet, added 2027-01-02 because #247 showed that
  the next one may (measured: UnityProbe `random`, `RandomMath.cs`; `MathMeasuredTests`):
  - `Mathf.SmoothDampAngle`, `Gamma`, `GammaToLinearSpace`, `LinearToGammaSpace`, `FloatToHalf`,
    `HalfToFloat`, `PerlinNoise1D`; `Color.linear`, `gamma`; `Vector3.RotateTowards`, `OrthoNormalize`;
    `Vector3Int.Clamp`; `Random.rotationUniform`.
  - `Matrix4x4.rotation`, `lossyScale`, `ValidTRS`, `TransformPlane`, `Determinant`, `decomposeProjection`,
    `Frustum(FrustumPlanes)`; `Plane`'s `Flip`, `flipped`, `Translate`, `SameSide`, `Set3Points`, `==`;
    `GeometryUtility`; `BoundsInt`; `RectInt.ClampToBounds`, `allPositionsWithin`, `zero`, `==`.
  - `AnimationCurve.MoveKey`, `ClearKeys`, `CopyFrom`; `Gradient.mode`, `colorSpace`.
  - `SendMessageUpwards`, `BroadcastMessage` without options; `Transform`'s methods over spans,
    `Translate(x, y, z, Transform)`.

  Still missing: the overloads that take `in` arguments (C# picks the plain ones unless a mod writes `in`),
  `Mathf.CorrelatedColorTemperatureToRGB` (a fitted curve for colored lights), mesh combining and tangents.
