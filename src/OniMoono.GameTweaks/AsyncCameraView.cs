using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using OniMoono.Tweaks;
using UnityEngine;

namespace OniMoono.GameTweaks
{
    // Called only in the opt-in desktop map. The presenter never touches game objects.
    // The camera's rule (docs/tweaks/smooth-camera.md): what the display thread predicts
    // (CameraTrajectory, src/OniMoono.NativeHost/async_camera_law.h), the sandbox's launcher
    // steers (CameraSteer) and the game lands on mirrors these bodies; a changed one turns
    // the smooth camera off ("changed in this game version") until it is reviewed.
    // CameraController.Update: NormalCamUpdate, then ConstrainToWorld (BeforeBounds lands the
    // frame between them), the camera's matrices native in it (Enter, Leave).
    [GameMember(GameUse.Prefix | GameUse.Finalizer, "System.Void CameraController::Update()", "77cb026c3cfbc8fa linux-766087 win-766087 linux-766861 win-766861")]
    // The display's grip holds the world under the pointer as its drag delta moves the camera.
    [GameMember(GameUse.Prefix | GameUse.Finalizer | GameUse.Mirrors, "System.Void PlayerController::UpdateDrag()", "6cb8850a9aaaa436 linux-766087 win-766087 linux-766861 win-766861")]
    [GameMember(GameUse.Prefix | GameUse.Postfix | GameUse.Mirrors, "System.Void CameraController::ConstrainToWorld()", "2deb257e9c4862c1 linux-766087 win-766087 linux-766861 win-766861")]
    // The key ups the launcher steers; BeforeKeyUp reads panning before it clears it.
    [GameMember(GameUse.Prefix | GameUse.Mirrors, "System.Void CameraController::OnKeyUp(KButtonEvent)", "cbee4caa7ff0527b linux-766087 win-766087 linux-766861 win-766861")]
    [GameMember(GameUse.Uses, "System.Void CameraController::set_OrthographicSize(System.Single)")]
    [GameMember(GameUse.Mirrors, "System.Void CameraController::NormalCamUpdate()", "a45bfd8d51763c92 linux-766087 win-766087 linux-766861 win-766861")]
    [GameMember(GameUse.Mirrors, "UnityEngine.Vector3 CameraController::PointUnderCursor(UnityEngine.Vector3,UnityEngine.Camera)", "f76c3bc6f02c2318 linux-766087 win-766087 linux-766861 win-766861")]
    // The key downs, the wheel and the pan buttons the launcher steers, in their order.
    [GameMember(GameUse.Mirrors, "System.Void CameraController::OnKeyDown(KButtonEvent)", "55b52ed61e206283 linux-766087 win-766087 linux-766861 win-766861")]
    // KInputController: a key down only with exactly its binding's modifiers, the up always, the
    // wheel once a frame (CameraSteer.Key, Scroll, Modifiers).
    [GameMember(GameUse.Mirrors, "System.Void KInputController::Update()", "6ce1b07c3ba68f94 linux-766087 win-766087 linux-766861 win-766861")]
    [GameMember(GameUse.Mirrors, "System.Void KInputController::UpdateModifiers()", "be5486f74b764914 linux-766087 win-766087 linux-766861 win-766861")]
    [GameMember(GameUse.Mirrors, "System.Void KInputController::UpdateScrollStates()", "95d25015b9f4e54e linux-766087 win-766087 linux-766861 win-766861")]
    // BeforeClick: the tool's click goes to OnLeftClickDown at GetCursorPos, which BeforeClick
    // first gives the tool as PlayerController.Update does when the pointer moved.
    [GameMember(GameUse.Prefix, "System.Void PlayerController::OnKeyDown(KButtonEvent)", "92c39942a9f28b94 linux-766087 win-766087 linux-766861 win-766861")]
    [GameMember(GameUse.Mirrors, "System.Void PlayerController::Update()", "92cefb688429df99 linux-766087 win-766087 linux-766861 win-766861")]
    [GameMember(GameUse.Uses, "UnityEngine.Vector3 PlayerController::prevMousePos")]
    [GameMember(GameUse.Uses, "System.Boolean PlayerController::draggingAllowed")]
    [GameMember(GameUse.Postfix, "System.Boolean KAnimBatch::Register(KAnimConverter/IAnimConverter)")]
    // BeforeLightEffect: the compositor samples the cluster's UVs it sets for the clean world.
    [GameMember(GameUse.Prefix | GameUse.Finalizer, "System.Void LightBufferCompositor::OnRenderImage(UnityEngine.RenderTexture,UnityEngine.RenderTexture)", "3fa5239715819145 linux-766087 win-766087 linux-766861 win-766861")]
    [GameMember(GameUse.Transpiler, "System.Void World::LateUpdate()", "b0f05c42427d5c0b linux-766087 win-766087 linux-766861 win-766861", Rewrites = 2)]
    [GameMember(GameUse.Transpiler, "System.Void KBatchedAnimUpdater::UpdateVisibility()", "7a4e8b6ee80a1aba linux-766087 win-766087 linux-766861 win-766861", Rewrites = 1)]
    [GameMember(GameUse.Transpiler, "System.Void Rendering.BlockTileRenderer::Render()", "3beb059b7597a58a linux-766087 win-766087 linux-766861 win-766861", Rewrites = 2)]
    [GameMember(GameUse.Transpiler, "System.Void PropertyTextures::LateUpdate()", "b59d7ccb788d783d linux-766087 win-766087 linux-766861 win-766861", Rewrites = 1)]
    [GameMember(GameUse.Postfix, "System.Void PropertyTextures::GetVisibleCellRange(System.Int32&,System.Int32&,System.Int32&,System.Int32&)")]
    [GameMember(GameUse.Transpiler | GameUse.Postfix, "System.Void SimDebugView::UpdateData(UnityEngine.Texture2D,System.Byte[],HashedString,System.Byte)", "f326be941b017da7 linux-766087 win-766087 linux-766861 win-766861", Rewrites = 1)]
    [GameMember(GameUse.Transpiler, "System.Void OverlayScreen::LateUpdate()", "81c93bf503e2fed2 linux-766087 win-766087 linux-766861 win-766861", Rewrites = 1)]
    [GameMember(GameUse.Mirrors, "System.Void LightBuffer::LateUpdate()", "2cf40144b4e2cba2 linux-766087 win-766087 linux-766861 win-766861")]
    [GameMember(GameUse.Uses, "LightBuffer LightBuffer::Instance")]
    [GameMember(GameUse.Uses, "UnityEngine.Mesh LightBuffer::Mesh")]
    [GameMember(GameUse.Uses, "System.Int32 LightBuffer::maxLights")]
    [GameMember(GameUse.Uses, "System.Single LightBuffer::largestLightRange")]
    [GameMember(GameUse.Uses, "UnityEngine.RenderTexture LightBuffer::Texture")]
    [GameMember(GameUse.Uses, "UnityEngine.Camera CameraController::lightBufferCamera")]
    [GameMember(GameUse.Uses, "System.Void OverlayModes/Mode::Update()")]
    [GameMember(GameUse.Uses, "System.Void Grid::GetVisibleCellRangeInActiveWorld(Vector2I&,Vector2I&,System.Int32,System.Single)")]
    [GameMember(GameUse.Uses, "GridArea GridVisibleArea::GetVisibleArea()")]
    [GameMember(GameUse.Uses | GameUse.Postfix, "System.Void Grid::GetVisibleExtents(System.Int32&,System.Int32&,System.Int32&,System.Int32&)")]
    [GameMember(GameUse.Uses, "System.Boolean GameUtil::IsCapturingTimeLapse()")]
    [GameMember(GameUse.Uses, "UnityEngine.Vector3 CameraController::keyPanDelta")]
    [GameMember(GameUse.Uses, "System.Single CameraController::overrideZoomSpeed")]
    [GameMember(GameUse.Uses, "System.Single CameraController::smoothDt")]
    [GameMember(GameUse.Uses, "System.Int32 CameraController::cinemaZoomSpeed")]
    [GameMember(GameUse.Uses, "System.Single CameraController::maxOrthographicSize")]
    [GameMember(GameUse.Uses, "System.Boolean CameraController::WithinInputField()")]
    [GameMember(GameUse.Postfix, "System.Void KInputController::Bind(KKeyCode,Modifier,Action)")]
    [GameMember(GameUse.Uses, "System.Collections.Generic.List`1<KInputBinding> KInputController::mBindings")]
    [GameMember(GameUse.Uses, "System.Collections.Generic.List`1<KScreen> KScreenManager::screenStack")]
    [GameMember(GameUse.Uses, "System.Boolean KScreen::get_isEditing()")]
    [GameMember(GameUse.Uses, "OrbitalData OrbitalObject::orbitData")]
    [GameMember(GameUse.Mirrors, "System.Void CameraController::RenderCameraForTimelapse(UnityEngine.Camera,UnityEngine.RenderTexture&,UnityEngine.LayerMask,System.Single)", "dccdf57307fd4f12 linux-766087 win-766087 linux-766861 win-766861", "80ddb7d2861897f5 linux-763612 win-763612")]
    [GameMember(GameUse.Mirrors, "System.Void Game::LateUpdate()", "bdbe1dabc919677f linux-766087 win-766087 linux-766861 win-766861", "ddef0e828352db67 linux-763612 win-763612")]
    public static class AsyncCameraView
    {
        public const string Name = "smooth-camera";
        static System.Action<bool> nativeProjection;

        static System.Action<float, float> constrained;
        static MethodInfo worldConstraint;
        static int boundsPatches = -1;
        static bool foreignBounds, probing;
        static int originalBoundsFrame = -1, calledBoundsFrame = -1;
        static Vector3? beforeBounds;
        static Func<Vector2?> takeRelease;
        static System.Action acceptRelease;
        static Func<bool> wallClockPan;
        static Func<int, (double Down, double Up)> keyTimes;
        static Func<double> frameStart;
        static int previousPanKeys;
        static float previousSpeed;
        static AsyncCameraHeldClock heldClock;
        static int lastCameraKeys; // the last frame's CameraKeys
        static WorldContainer lastPanWorld;
        static Vector2 previousPan;
        static int previousPanFrame = -1;
        static readonly AccessTools.FieldRef<CameraController, Vector3> remainingPan =
            AccessTools.FieldRefAccess<CameraController, Vector3>("keyPanDelta");
        static Func<bool> needsBackground;
        static Func<bool> separateBorder;
        static Func<bool, float> planGuard;
        static float guardMargin;
        /// The lead's scale (AsyncCamera.LeadScale; 0: off): the world drawn again a little wider
        /// than the screen, shifted toward where the camera goes, for the display thread.
        public static Func<float> LeadScale;
        /// The view the display reached by the frame's input time, including a continuing zoom.
        public static Func<double, Vector4, (Vector4 Pan, float Size)?> ShownMotion;
        // ShownMotion for a pan key's release only (AsyncCamera.ShownRelease).
        public static Func<double, Vector4, (Vector4 Pan, float Size)?> ShownRelease;
        /// The display's position and size at the first frame after a pan button's down or up.
        public static Func<double, float, (Vector4 Shown, float Size, bool Down, bool Restarted)?> ShownAfterGrab;
        /// AsyncCamera.LauncherGrips: the launcher or raw input holds a pan button.
        public static Func<bool> LauncherGrips;
        /// AsyncGPUReadback.CopyOffThread: a done read-back's texels copied on a pool thread, so
        /// the overview photographs' 64 MB copies stay off the game's frame.
        public static Func<UnityEngine.Rendering.AsyncGPUReadbackRequest, Task<byte[]>> CopyReadback;
        static System.Action<MaterialPropertyBlock, bool, bool> markOrbitalBatch;
        static readonly AccessTools.FieldRef<OrbitalObject, OrbitalData> orbitData =
            AccessTools.FieldRefAccess<OrbitalObject, OrbitalData>("orbitData");

        // An animation mesh and its material can also draw ordinary colony objects.
        // The property block belongs to this batch, whose key includes the exact draw depth.
        static void AnimationRegistered(KAnimBatch __instance, KAnimConverter.IAnimConverter controller)
        {
            bool first = __instance.size == 1;
            if (__instance.position.z <= Grid.GetLayerZ(Grid.SceneLayer.Background))
            {
                if (first) markOrbitalBatch(__instance.matProperties, true, false);
                return;
            }
            bool followsCamera = controller is KBatchedAnimController anim &&
                anim.TryGetComponent<OrbitalObject>(out var orbital) && orbitData(orbital) is { periodInCycles: > 0 };
            markOrbitalBatch(__instance.matProperties, first, followsCamera);
        }
        static readonly int ClusterUv = Shader.PropertyToID("_WsToCcs");
        static readonly int WorldCursor = Shader.PropertyToID("_WorldCursorPos");
        static readonly int ClusterSize = Shader.PropertyToID("_ClusterWorldSizeInfo");
        static readonly int BorderHeight = Shader.PropertyToID("_TopBorderHeight");

        public static (byte[], int, int) BorderTexture()
        {
            var texture = Assets.instance?.invalidAreaTex;
            if (texture == null) return default;
            var previous = RenderTexture.active;
            var rt = RenderTexture.GetTemporary(texture.width, texture.height, 0, RenderTextureFormat.ARGB32);
            Texture2D copy = null;
            try
            {
                Graphics.Blit(texture, rt);
                RenderTexture.active = rt;
                copy = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false);
                copy.ReadPixels(new Rect(0, 0, copy.width, copy.height), 0, 0, false);
                return (copy.GetRawTextureData(), copy.width, copy.height);
            }
            finally
            {
                RenderTexture.active = previous;
                if (copy != null) UnityEngine.Object.Destroy(copy);
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        public static (Vector4, float) BorderParameters()
        {
            var extent = Shader.GetGlobalVector(ClusterSize);
            if (extent.x <= 0 || extent.y <= 0) return default;
            var cursor = Shader.GetGlobalVector(WorldCursor);
            float top = Shader.GetGlobalFloat(BorderHeight);
            float u = (cursor.x - extent.z) / extent.x, v = (cursor.y - extent.w) / extent.y;
            float distance = Math.Min(Math.Min(u, 1 - u), Math.Min(v, 1 - v - top / extent.y));
            // The game saturates after multiplying by the warning texture's alpha.
            return (new Vector4(extent.z, extent.w, extent.z + extent.x, extent.w + extent.y - top),
                Math.Max(0, 1 - 128 * distance));
        }

        static void BeforeLightEffect(out Vector4? __state)
        {
            __state = null;
            if (!separateBorder()) return;
            __state = Shader.GetGlobalVector(ClusterUv);
            Shader.SetGlobalVector(ClusterUv, new Vector4(.5f, .5f, 0, 0));
        }

        static void RestoreLightEffect(Vector4? __state)
        {
            if (__state.HasValue) Shader.SetGlobalVector(ClusterUv, __state.Value);
        }

        static MethodBase[] guarded;
        static bool off;
        static long reads;
        static CameraController checkedCamera;
        static System.Action<string> standDown;

        // Only on scene replacement. A menu or a trip to another planetoid still
        // uses the colony's cameras and overlay textures.
        public static void ReleaseScene()
        {
            checkedCamera = null;
            lastPanWorld = null;
            overlaySource = null;
            renderSource = null;
            sourceCamera = null;
            previousPanFrame = lastWorld = uploadedWorld = -1;
            restartedDrag = false;
            heldClock.Reset();
            previousPanKeys = lastCameraKeys = 0;
            if (viewLights) UnityEngine.Object.Destroy(viewLights);
            viewLights = null;
            viewLightsKey = default;
        }

        /// The methods another owner's patch makes the async camera stand down (ModOverlaps):
        /// those it patches, rewrites or mirrors. Not ConstrainToWorld: a mod's patch there is
        /// followed (BeforeBounds runs first even when a prefix skips the method, AfterBounds
        /// last, and the world's bounds are no longer predicted).
        internal static IEnumerable<MethodBase> Guarded() => new MethodBase[]
        {
            AccessTools.Method(typeof(CameraController), "Update"),
            // The camera's rule the display thread predicts: a patch there moves the camera
            // elsewhere than the display showed.
            AccessTools.Method(typeof(CameraController), "NormalCamUpdate"),
            AccessTools.Method(typeof(CameraController), "PointUnderCursor"),
            AccessTools.Method(typeof(CameraController), nameof(CameraController.OnKeyUp)),
            AccessTools.Method(typeof(PlayerController), "UpdateDrag"),
            AccessTools.Method(typeof(World), "LateUpdate"),
            AccessTools.Method(typeof(KBatchedAnimUpdater), "UpdateVisibility"),
            AccessTools.Method(typeof(Rendering.BlockTileRenderer), "Render", Type.EmptyTypes),
            AccessTools.Method(typeof(PropertyTextures), "LateUpdate"),
            AccessTools.Method(typeof(PropertyTextures), "GetVisibleCellRange"),
            AccessTools.Method(typeof(SimDebugView), nameof(SimDebugView.UpdateData)),
            AccessTools.Method(typeof(OverlayScreen), "LateUpdate"),
            AccessTools.Method(typeof(LightBuffer), "LateUpdate"),
            VisibleExtents(),
            AccessTools.Method(typeof(KAnimBatch), nameof(KAnimBatch.Register)),
            AccessTools.Method(typeof(LightBufferCompositor), "OnRenderImage"),
            AccessTools.Method(typeof(CameraController), "RenderCameraForTimelapse"),
            AccessTools.Method(typeof(Game), "LateUpdate"),
        };

        /// The camera's input methods count every kind of patch (a postfix there can move the
        /// camera between ONI's steps the async camera follows); the others all but postfixes.
        internal static ProbeRepairPolicy.GuardedKinds KindsOf(MethodBase method) =>
            method.DeclaringType == typeof(CameraController) && method.Name != "RenderCameraForTimelapse" || method.DeclaringType == typeof(PlayerController)
                ? ProbeRepairPolicy.GuardedKinds.All : ProbeRepairPolicy.GuardedKinds.AllButPostfixes;

        /// Off for the session, logged once, when another Harmony owner patches a guarded method.
        /// The patches stay: off, each does what the game's code does (the engine's AsyncCamera
        /// is not Open).
        /// Why it turned itself off (tests: tests/e2e/async-camera-stand-down.yaml), or null.
        public static string OffReason { get; private set; }

        static bool Foreign()
        {
            if (ForeignPatches.Find(guarded, KindsOf, "a method it relies on was not found") is not { } why) return false;
            off = true;
            OffReason = why;
            standDown(why);
            return true;
        }

        static int worldPrepared = -1, tilesPrepared = -1;
        public static void Install(Harmony harmony, System.Action<string> stoodDown, System.Action<bool> scope, System.Action<float, float> clamp, Func<Vector2?> release, System.Action accept, Func<bool> needs, Func<bool, float> guard, float margin, Func<bool> border, System.Action<MaterialPropertyBlock, bool, bool> orbitalBatch, Func<bool> wallClock,
            Func<int, (double, double)> keyTime, Func<double> frameStarted)
        {
            needsBackground = needs;
            wallClockPan = wallClock;
            keyTimes = keyTime;
            frameStart = frameStarted;
            planGuard = guard;
            guardMargin = margin;
            separateBorder = border;
            markOrbitalBatch = orbitalBatch;
            standDown = stoodDown;
            guarded = new List<MethodBase>(Guarded()).ToArray();
            harmony.Patch(AccessTools.Method(typeof(KAnimBatch), nameof(KAnimBatch.Register)),
                postfix: new HarmonyMethod(typeof(AsyncCameraView), nameof(AnimationRegistered)));
            harmony.Patch(AccessTools.Method(typeof(LightBufferCompositor), "OnRenderImage"),
                prefix: new HarmonyMethod(typeof(AsyncCameraView), nameof(BeforeLightEffect)),
                finalizer: new HarmonyMethod(typeof(AsyncCameraView), nameof(RestoreLightEffect)));
            harmony.Patch(AccessTools.Method(typeof(World), "LateUpdate"), transpiler: new HarmonyMethod(typeof(AsyncCameraView), nameof(WorldGeometry)));
            harmony.Patch(AccessTools.Method(typeof(KBatchedAnimUpdater), "UpdateVisibility"), transpiler: new HarmonyMethod(typeof(AsyncCameraView), nameof(AnimationGeometry)));
            harmony.Patch(AccessTools.Method(typeof(Rendering.BlockTileRenderer), "Render", Type.EmptyTypes), transpiler: new HarmonyMethod(typeof(AsyncCameraView), nameof(TileGeometry)));
            harmony.Patch(AccessTools.Method(typeof(PropertyTextures), "LateUpdate"), transpiler: new HarmonyMethod(typeof(AsyncCameraView), nameof(PropertyGeometry)));
            harmony.Patch(AccessTools.Method(typeof(PropertyTextures), "GetVisibleCellRange"), postfix: new HarmonyMethod(typeof(AsyncCameraView), nameof(PropertyRange)));
            harmony.Patch(AccessTools.Method(typeof(SimDebugView), nameof(SimDebugView.UpdateData)),
                transpiler: new HarmonyMethod(typeof(AsyncCameraView), nameof(OverlayGeometry)),
                postfix: new HarmonyMethod(typeof(AsyncCameraView), nameof(OverlayUpdated)));
            harmony.Patch(AccessTools.Method(typeof(OverlayScreen), "LateUpdate"),
                transpiler: new HarmonyMethod(typeof(AsyncCameraView), nameof(HighlightGeometry)));
            harmony.Patch(VisibleExtents(), postfix: new HarmonyMethod(typeof(AsyncCameraView), nameof(HighlightRange)));
            nativeProjection = scope;
            constrained = clamp;
            takeRelease = release;
            acceptRelease = accept;
            harmony.Patch(AccessTools.Method(typeof(CameraController), nameof(CameraController.OnKeyUp)),
                prefix: new HarmonyMethod(typeof(AsyncCameraView), nameof(BeforeKeyUp)));
            harmony.Patch(AccessTools.Method(typeof(PlayerController), nameof(PlayerController.OnKeyDown)),
                prefix: new HarmonyMethod(typeof(AsyncCameraView), nameof(BeforeClick)));
            harmony.Patch(AccessTools.Method(typeof(KInputController), nameof(KInputController.Bind)),
                postfix: new HarmonyMethod(typeof(AsyncCameraView), nameof(Rebound)));
            worldConstraint = AccessTools.Method(typeof(CameraController), "ConstrainToWorld");
            harmony.Patch(worldConstraint,
                prefix: new HarmonyMethod(typeof(AsyncCameraView), nameof(BeforeBounds)) { priority = Priority.First },
                postfix: new HarmonyMethod(typeof(AsyncCameraView), nameof(AfterBounds)) { priority = Priority.Last });
            var enter = new HarmonyMethod(typeof(AsyncCameraView), nameof(Enter));
            var leave = new HarmonyMethod(typeof(AsyncCameraView), nameof(Leave));
            harmony.Patch(AccessTools.Method(typeof(CameraController), "Update"), prefix: enter, finalizer: leave);
            harmony.Patch(AccessTools.Method(typeof(PlayerController), "UpdateDrag"), prefix: enter, finalizer: leave);
        }

        // Only world rendering and property textures get ONI's full-colony capture path.
        // The global timelapse flag, saving, input and the actual simulation keep their own state.
        static (MethodInfo, string) CaptureCheck(string replacement) =>
            (AccessTools.Method(typeof(GameUtil), nameof(GameUtil.IsCapturingTimeLapse)), replacement);
        static (MethodInfo, string) VisibleArea(string replacement) =>
            (AccessTools.Method(typeof(GridVisibleArea), nameof(GridVisibleArea.GetVisibleArea)), replacement);

        static IEnumerable<CodeInstruction> WorldGeometry(IEnumerable<CodeInstruction> instructions, MethodBase original) =>
            ReplaceCalls(instructions, original, CaptureCheck(nameof(WorldCapture)), VisibleArea(nameof(WorldArea)));
        static IEnumerable<CodeInstruction> AnimationGeometry(IEnumerable<CodeInstruction> instructions, MethodBase original) =>
            ReplaceCalls(instructions, original, (AccessTools.Method(typeof(Grid), nameof(Grid.GetVisibleCellRangeInActiveWorld)), nameof(AnimationRange)));
        static IEnumerable<CodeInstruction> TileGeometry(IEnumerable<CodeInstruction> instructions, MethodBase original) =>
            ReplaceCalls(instructions, original, CaptureCheck(nameof(TileCapture)), VisibleArea(nameof(TileArea)));
        static IEnumerable<CodeInstruction> PropertyGeometry(IEnumerable<CodeInstruction> instructions, MethodBase original) =>
            ReplaceCalls(instructions, original, CaptureCheck(nameof(PropertyCapture)));
        static bool wideProperties;
        static void PropertyRange(ref int x0, ref int y0, ref int x1, ref int y1)
        {
            wideProperties = needsBackground();
            if (!wideProperties)
            {
                if (!PrepareGuardArea()) return;
                IncludeGuard(guardRequested, ref x0, ref y0, ref x1, ref y1);
                guardProperties = (x0, y0, x1, y1);
                guardStages |= GuardStage.Properties;
                wideProperties = true;
                return;
            }
            if (ClusterManager.Instance?.activeWorld is not { } world) return;
            var origin = world.WorldOffset;
            var size = world.WorldSize;
            x0 = Math.Max(0, origin.x);
            y0 = Math.Max(0, origin.y);
            x1 = Math.Min(Grid.WidthInCells - 1, origin.x + size.x - 1);
            y1 = Math.Min(Grid.HeightInCells - 1, origin.y + size.y - 1);
        }
        static void IncludeGuard(float scale, ref int x0, ref int y0, ref int x1, ref int y1)
        {
            // Include the area the edge photograph will see, even above this asteroid:
            // ONI extends the visibility of the last row into that part of the cluster.
            var c = CameraController.Instance.baseCamera;
            var center = c.transform.position;
            float height = c.orthographicSize * scale + 2;
            float width = height * c.aspect;
            x0 = Math.Min(x0, Math.Max(0, Mathf.FloorToInt(center.x - width)));
            x1 = Math.Max(x1, Math.Min(Grid.WidthInCells - 1, Mathf.CeilToInt(center.x + width)));
            y0 = Math.Min(y0, Math.Max(0, Mathf.FloorToInt(center.y - height)));
            y1 = Math.Max(y1, Math.Min(Grid.HeightInCells - 1, Mathf.CeilToInt(center.y + height)));
        }

        static SimDebugView overlaySource;
        static int overlayWorld, uploadedWorld = -1;
        static HashedString uploadedMode;
        static (int Left, int Bottom, int Right, int Top) overlayCells, uploadedCells;

        static void OverlayRange(out int x0, out int y0, out int x1, out int y1)
        {
            Grid.GetVisibleExtents(out x0, out y0, out x1, out y1);
            float scale = planGuard(true);
            if (scale > 0) IncludeGuard(scale, ref x0, ref y0, ref x1, ref y1);
            overlayCells = (x0, y0, x1, y1);
            overlayWorld = ClusterManager.Instance?.activeWorldId ?? -1;
        }

        static void OverlayUpdated(SimDebugView __instance, HashedString viewMode)
        {
            overlaySource = __instance;
            uploadedWorld = overlayWorld;
            uploadedMode = viewMode;
            uploadedCells = overlayCells;
        }

        // SetMode changes the selected mode immediately. The next UpdateData writes
        // just its visible cells to the persistent texture, which still holds the
        // previous mode elsewhere. Archive only pixels the active compositor owns.
        static bool CurrentOverlay(out bool colored)
        {
            var sim = SimDebugView.Instance;
            var compositor = SimDebugViewCompositor.Instance;
            colored = false;
            if (!sim || !compositor) return false;
            var mode = sim.GetMode();
            colored = mode != OverlayModes.None.ID;
            return colored ? compositor.isActiveAndEnabled && ReferenceEquals(sim, overlaySource) &&
                mode == uploadedMode && ClusterManager.Instance?.activeWorldId == uploadedWorld : !compositor.isActiveAndEnabled;
        }

        static float ColoredScale(Vector2 center, float size, float aspect, float requested) =>
            AsyncCameraCells.CoveredScale(center.x, center.y, size, aspect, requested, Grid.WidthInCells, Grid.HeightInCells, uploadedCells);

        public static bool OverlayHistoryReady()
        {
            if (!CurrentOverlay(out bool colored)) return false;
            if (!colored) return true;
            // ONI supplies the live viewport's inclusive cell bounds directly.
            Grid.GetVisibleExtents(out int x0, out int y0, out int x1, out int y1);
            return Math.Max(0, x0) >= uploadedCells.Left && Math.Max(0, y0) >= uploadedCells.Bottom &&
                Math.Min(Grid.WidthInCells - 1, x1) <= uploadedCells.Right && Math.Min(Grid.HeightInCells - 1, y1) <= uploadedCells.Top;
        }

        static MethodInfo VisibleExtents()
        {
            var output = typeof(int).MakeByRefType();
            return AccessTools.Method(typeof(Grid), nameof(Grid.GetVisibleExtents), new[] { output, output, output, output });
        }

        static IEnumerable<CodeInstruction> OverlayGeometry(IEnumerable<CodeInstruction> instructions, MethodBase original) =>
            ReplaceCalls(instructions, original, (VisibleExtents(), nameof(OverlayRange)));

        static IEnumerable<CodeInstruction> HighlightGeometry(IEnumerable<CodeInstruction> instructions, MethodBase original) =>
            ReplaceCalls(instructions, original, (AccessTools.Method(typeof(OverlayModes.Mode), nameof(OverlayModes.Mode.Update)), nameof(UpdateHighlights)));

        [ThreadStatic] static bool preparingHighlights;

        static void UpdateHighlights(OverlayModes.Mode mode)
        {
            if (!PrepareGuardArea()) { mode.Update(); return; }
            bool previous = preparingHighlights;
            preparingHighlights = true;
            try
            {
                mode.Update();
                guardStages |= GuardStage.Highlights;
            }
            finally { preparingHighlights = previous; }
        }

        // Overlay modes find buildings and items through the same visible-cell
        // query. Give their normal update the area ONI will actually photograph.
        static void HighlightRange(ref int __0, ref int __1, ref int __2, ref int __3)
        {
            if (!preparingHighlights) return;
            var cells = guardHighlights;
            if (cells.Left > cells.Right || cells.Bottom > cells.Top) return;
            __0 = Math.Min(__0, cells.Left);
            __1 = Math.Min(__1, cells.Bottom);
            __2 = Math.Max(__2, cells.Right);
            __3 = Math.Max(__3, cells.Top);
        }

        static bool PropertyCapture() => wideProperties || GameUtil.IsCapturingTimeLapse();
        /// Each call of `calls` (one site each) to its replacement. When a site is not there once
        /// (another owner's transpiler ran first), the method is left as it is and the count is 0:
        /// never thrown, as Harmony runs this again inside a mod's later Patch of the method,
        /// where an exception would fail the mod's patch. The count turns the async camera off at
        /// install (TweakInstall); later, the mod's transpiler turns it off (Foreign).
        static IEnumerable<CodeInstruction> ReplaceCalls(IEnumerable<CodeInstruction> instructions, MethodBase original,
            params (MethodInfo From, string To)[] calls)
        {
            var list = new List<CodeInstruction>(instructions);
            var sites = new int[calls.Length];
            for (int i = 0; i < calls.Length; ++i)
            {
                sites[i] = -1;
                for (int j = 0; j < list.Count; ++j)
                {
                    if (!list[j].Calls(calls[i].From)) continue;
                    if (sites[i] >= 0)
                    {
                        sites[i] = -2;
                        break;
                    }
                    sites[i] = j;
                }
                if (sites[i] < 0)
                {
                    TranspilerCounts.Report(Name, original, 0);
                    return list;
                }
            }
            for (int i = 0; i < calls.Length; ++i)
            {
                list[sites[i]].opcode = System.Reflection.Emit.OpCodes.Call;
                list[sites[i]].operand = AccessTools.Method(typeof(AsyncCameraView), calls[i].To);
            }
            TranspilerCounts.Report(Name, original, calls.Length);
            return list;
        }
        static int areaFrame = -1;
        static bool guardGeometry;
        static GridArea guardArea;
        [Flags]
        enum GuardStage { Animation = 1, Ground = 2, Tiles = 4, Properties = 8, Highlights = 16, Geometry = Animation | Ground | Tiles | Properties }
        static GuardStage guardStages;
        static float guardRequested;
        static Vector2I guardOrigin, guardWorldSize;
        static (int Left, int Bottom, int Right, int Top) guardProperties, guardHighlights;
        static int guardWorld, guardOverlay;

        static bool PrepareGuardArea()
        {
            if (areaFrame == Time.frameCount) return guardGeometry;
            areaFrame = Time.frameCount;
            guardStages = 0;
            guardGeometry = false;
            leadPrepared = false;
            guardRequested = planGuard(false);
            var c = CameraController.Instance;
            if (c == null || c.baseCamera == null || !CurrentOverlay(out bool colored)) return false;

            var camera = c.baseCamera;
            float size = camera.orthographicSize;
            float aspect = (float)Math.Max(1, Screen.width / 2) / Math.Max(1, Screen.height / 2);
            var center = camera.transform.position;
            int world = ClusterManager.Instance.activeWorldId;
            bool lead = PlanLead(world, center, size, aspect, colored);
            if (colored && guardRequested > 0) guardRequested = ColoredScale(center, size, aspect, guardRequested);
            bool guard = guardRequested >= guardMargin;
            if (!guard && !lead) return false;
            guardWorld = world;
            guardOverlay = Overlay();
            c.GetWorldCamera(out guardOrigin, out guardWorldSize);
            var bounds = guard ? AsyncCameraCells.ClipGuard(center.x, center.y, size, aspect,
                guardOrigin.x, guardOrigin.y, guardWorldSize.x, guardWorldSize.y, guardRequested) : default;
            if (lead)
            {
                var ahead = AsyncCameraCells.ClipGuard(leadCenter.x, leadCenter.y, size, aspect,
                    guardOrigin.x, guardOrigin.y, guardWorldSize.x, guardWorldSize.y, leadScale);
                bounds = guard ? (Math.Min(bounds.Left, ahead.Left), Math.Min(bounds.Bottom, ahead.Bottom),
                    Math.Max(bounds.Right, ahead.Right), Math.Max(bounds.Top, ahead.Top)) : ahead;
            }
            guardArea.SetExtents(bounds.Left, bounds.Bottom, bounds.Right, bounds.Top);
            if (guardOverlay != 0)
                guardHighlights = AsyncCameraCells.HighlightCells(bounds, guardOrigin.x, guardOrigin.y, guardWorldSize.x, guardWorldSize.y);
            guardGeometry = true;
            return true;
        }

        static Vector3 lastCenter;
        static float lastSize, leadScale;
        static int lastWorld = -1;
        static bool leadPrepared;
        static Vector2 leadCenter;
        static Vector3 leadFrom;

        // The lead: while the camera moves (no colored overlay), the view `LeadScale` times the
        // screen's, its center moved toward the camera's last step by half that step, as far as
        // it still holds the whole screen. A step of the same size the next frame then stays on
        // real pixels to its end when it is at most 2 (scale - 1) half-screens.
        static bool PlanLead(int world, Vector3 center, float size, float aspect, bool colored)
        {
            float scale = LeadScale?.Invoke() ?? 0;
            bool moved = lastWorld == world && (center.x != lastCenter.x || center.y != lastCenter.y || size != lastSize);
            Vector3 step = center - lastCenter;
            lastCenter = center;
            lastSize = size;
            lastWorld = world;
            if (scale <= 1 || colored || !moved || size <= 0) return false;
            float spareX = (scale - 1) * size * aspect, spareY = (scale - 1) * size;
            leadCenter = new Vector2(center.x + Mathf.Clamp(step.x * .5f, -spareX, spareX), center.y + Mathf.Clamp(step.y * .5f, -spareY, spareY));
            leadScale = scale;
            leadFrom = center;
            leadPrepared = true;
            return true;
        }

        /// The lead this frame's geometry was prepared for: its center and scale, or zero (none,
        /// or the camera moved after ONI submitted the geometry).
        public static Vector3 PreparedLead()
        {
            if (!leadPrepared || areaFrame != Time.frameCount || guardOverlay != 0 || guardStages != GuardStage.Geometry ||
                ClusterManager.Instance?.activeWorldId != guardWorld) return default;
            var camera = CameraController.Instance?.baseCamera;
            if (camera == null || camera.transform.position != leadFrom) return default;
            return new Vector3(leadCenter.x, leadCenter.y, leadScale);
        }

        static GridArea WorldArea() => RenderArea(GuardStage.Ground);
        static GridArea TileArea() => RenderArea(GuardStage.Tiles);
        static GridArea RenderArea(GuardStage stage)
        {
            if (!PrepareGuardArea()) return GridVisibleArea.GetVisibleArea();
            guardStages |= stage;
            return guardArea;
        }

        public static float PreparedGuardScale(float aspect)
        {
            var stages = guardOverlay == 0 ? GuardStage.Geometry : GuardStage.Geometry | GuardStage.Highlights;
            if (areaFrame != Time.frameCount || guardStages != stages || guardOverlay != Overlay() ||
                ClusterManager.Instance?.activeWorldId != guardWorld || !CurrentOverlay(out bool colored)) return 0;
            var camera = CameraController.Instance.baseCamera;
            float size = camera.orthographicSize;
            var center = camera.transform.position;
            float scale = colored ? ColoredScale(center, size, aspect, guardRequested) : guardRequested;
            scale = AsyncCameraCells.CoveredScale(center.x, center.y, size, aspect, scale,
                Grid.WidthInCells, Grid.HeightInCells, guardProperties);
            // A mod or a camera recall may move the viewport after ONI submitted these draws.
            if (scale < guardMargin) return 0;
            var required = AsyncCameraCells.ClipGuard(center.x, center.y, size, aspect,
                guardOrigin.x, guardOrigin.y, guardWorldSize.x, guardWorldSize.y, scale);
            var lo = guardArea.Min;
            var hi = guardArea.Max;
            return required.Left >= lo.x && required.Bottom >= lo.y && required.Right <= hi.x && required.Top <= hi.y
                ? scale : 0;
        }

        // ONI derives both its active batches and each animation's visibility from these cells.
        // Preparing just the batches leaves buildings beyond the viewport transparent in the photograph.
        static void AnimationRange(out Vector2I min, out Vector2I max, int padding, float scale)
        {
            Grid.GetVisibleCellRangeInActiveWorld(out min, out max, padding, scale);
            if (!PrepareGuardArea()) return;
            guardStages |= GuardStage.Animation;
            var lo = guardArea.Min;
            var hi = guardArea.Max;
            if (lo.x >= hi.x || lo.y >= hi.y) return;
            min = new Vector2I(Math.Min(min.x, lo.x), Math.Min(min.y, lo.y));
            max = new Vector2I(Math.Max(max.x, hi.x - 1), Math.Max(max.y, hi.y - 1));
        }

        static bool WorldCapture() => WantsCapture(ref worldPrepared);
        static bool TileCapture() => WantsCapture(ref tilesPrepared);
        static bool WantsCapture(ref int prepared)
        {
            if (GameUtil.IsCapturingTimeLapse()) return true;
            if (!needsBackground()) return false;
            prepared = Time.frameCount;
            return true;
        }

        static bool restartedDrag;
        static readonly AccessTools.FieldRef<PlayerController, bool> draggingAllowed =
            AccessTools.FieldRefAccess<PlayerController, bool>("draggingAllowed");

        // A complete drag can start and end between two renders. Observe ONI's decision
        // before OnKeyUp clears panning, even when no scene snapshot saw the press.
        static void BeforeKeyUp(CameraController __instance, KButtonEvent e)
        {
            if (__instance.panning && (e.IsAction(Action.MouseRight) || e.IsAction(Action.MouseMiddle)) &&
                PlayerController.Instance != null && PlayerController.Instance.CanDrag()) acceptRelease();
        }

        static readonly AccessTools.FieldRef<PlayerController, Vector3> previousMouse =
            AccessTools.FieldRefAccess<PlayerController, Vector3>("prevMousePos");

        // A click picks in the view shown at the click (its own pointer latch), the tool's preview
        // in the frame's, moved on to the frame's handover: the preview first goes where the click
        // is, as PlayerController.Update moves it, so a build checked against its preview's cell
        // (BuildTool.TryBuild: logic ports and gates) takes the click while the view moves.
        [MirrorsGame("System.Void PlayerController::Update()")]
        static void BeforeClick(PlayerController __instance, KButtonEvent e)
        {
            if (!e.IsAction(Action.MouseLeft) && !e.IsAction(Action.ShiftMouseLeft)) return;
            var tool = __instance.ActiveTool;
            if (tool == null || !tool.enabled) return;
            var position = PlayerController.GetCursorPos(KInputManager.GetMousePos());
            if (position == previousMouse(__instance)) return;
            previousMouse(__instance) = position;
            tool.OnMouseMove(position);
        }

        // A void prefix without ref arguments also runs when a mod skips the original.
        // Drag release and held-key movement belong to input, independently of the clamp.
        static void BeforeBounds(CameraController __instance)
        {
            if (probing) return;
            calledBoundsFrame = Time.frameCount;
            bool landed = LandGrab(__instance);
            if (landed) heldClock.Landed(frameStart());
            else AccountForHeldPan(__instance);
            // ONI ends panning on button-up before its next Update can apply the final mouse delta.
            // A frame LandGrab landed went on from the release already.
            if (takeRelease() is Vector2 end && !landed && Ready(__instance, out _) && !__instance.isTargetPosSet)
            {
                var position = __instance.transform.position;
                __instance.transform.position = new Vector3(end.x, end.y, position.z);
            }
            beforeBounds = __instance.panning || remainingPan(__instance).sqrMagnitude > 0
                ? __instance.transform.position : (Vector3?)null;
        }

        // In the sandbox the launcher's pan button holds the view from the button's own time and
        // lets it go from where the pointer left it, with the pans held then (CameraSteer.
        // Button). ONI takes the button a frame or two later: it went on panning by the keys past
        // the down, and after the up, eases its pan in from none. The first frame after each lands
        // where the launcher showed the view; after the up it pans on from there, as the launcher
        // does: ONI ends panning at the button's up, which it takes later in this frame.
        [MirrorsGame("System.Void CameraController::NormalCamUpdate()")]
        static bool LandGrab(CameraController c)
        {
            if (ShownAfterGrab == null || !wallClockPan() || c.isTargetPosSet || c.followTarget != null ||
                (c.FreeCameraEnabled && c.cinemaCamEnabled) || c.baseCamera == null ||
                ShownAfterGrab(frameStart(), c.targetOrthographicSize) is not { } grab || !Ready(c, out var world)) return false;
            var (shown, size, down, restarted) = grab;
            // An up followed by another down in the same poll queues the old
            // drag's end for PlayerController.LateUpdate. That clears dragAction
            // even while the new button is held. Keep only the camera's grip.
            restartedDrag = restarted && PlayerController.Instance != null && PlayerController.Instance.CanDrag();
            var p = c.transform.position;
            c.transform.position = new Vector3(shown.x, shown.y, p.z);
            if (size != c.baseCamera.orthographicSize) c.OrthographicSize = size;
            var rest = remainingPan(c);
            if (down)
            {
                remainingPan(c) = new Vector3(0, 0, rest.z);
                previousPanFrame = -1;
                return true;
            }
            c.panning = false;
            remainingPan(c) = new Vector3(shown.z, shown.w, rest.z);
            NotePan(c, world);
            return true;
        }

        // The size at its zoom's target as far as the view shows (AsyncCamera.SteadySize): ONI's
        // Lerp leaves it an ulp or two short of the target for good after a wheel zoom.
        static bool SteadySize(CameraController c) =>
            Math.Abs(c.baseCamera.orthographicSize - c.targetOrthographicSize) <= 1e-5f * Math.Abs(c.targetOrthographicSize);

        [MirrorsGame("System.Void CameraController::NormalCamUpdate()")]
        static void AccountForHeldPan(CameraController c)
        {
            // NormalCamUpdate adds at most ten 60 Hz steps. The independent camera has
            // already traveled through the rest of the frame. Carry that distance into
            // ONI before its ordinary world-boundary clamp and the new scene snapshot.
            if (!wallClockPan() || c.panning || c.isTargetPosSet || c.followTarget != null ||
                (c.FreeCameraEnabled && c.cinemaCamEnabled) || !Ready(c, out var world))
            {
                previousPanFrame = -1;
                return;
            }
            int frame = Time.frameCount;
            if (previousPanFrame == frame) return;
            int keys = (c.panLeft ? 1 : 0) | (c.panRight ? 2 : 0) | (c.panUp ? 4 : 0) | (c.panDown ? 8 : 0);
            float speed = 3f * c.keyPanningSpeed * c.baseCamera.orthographicSize;
            var velocity = new Vector2((c.panRight ? 1 : 0) - (c.panLeft ? 1 : 0),
                (c.panUp ? 1 : 0) - (c.panDown ? 1 : 0)) * speed;
            const float vanillaBudget = 10f / 60;
            float dt = Time.unscaledDeltaTime;
            bool timed = HeldByTime(keys, dt, previousSpeed, out var held);
            var rest = remainingPan(c);
            bool continuing = previousPanFrame == frame - 1 && ReferenceEquals(world, lastPanWorld);
            float size = c.baseCamera.orthographicSize;
            bool zooming = !SteadySize(c);
            // Without a timestamp the game is the first to know about a changed key. With no key
            // either side, a long frame (ONI drained its pan in one step) lands on a released pan
            // the display showed too: it drove the view on by the steps it eased the pan over.
            // Not a key pressed that ONI has yet to flag: the next frame counts its held time.
            bool moving = timed || keys == previousPanKeys && (rest.x != 0 || rest.y != 0 || zooming);
            bool drained = keys == 0 && previousPanKeys == 0 && (dt > vanillaBudget || smoothDt(c) * c.keyPanningEasing >= 1);
            if (continuing && (moving || drained) &&
                (moving ? ShownMotion : ShownRelease)?.Invoke(frameStart(), Zoom(c, c.baseCamera, zooming)) is { } shown)
            {
                // A long frame's input time and unscaledDeltaTime can arrive a frame apart.
                // Land on the display's step before ONI clamps, including its cursor anchor
                // and the pan it has left. The controller sets all its cameras together.
                var p = c.transform.position;
                c.transform.position = new Vector3(shown.Pan.x, shown.Pan.y, p.z);
                remainingPan(c) = new Vector3(shown.Pan.z, shown.Pan.w, rest.z);
                if (shown.Size != size) c.OrthographicSize = shown.Size;
            }
            else if ((dt > vanillaBudget || timed) && continuing)
            {
                // In the sandbox the launcher's display thread moved the view from each key's own
                // time (CameraSteer): the keys' times say how long each pan was held, in
                // every frame (ONI pans whole frames, and a key it takes up a frame late).
                Vector2 missed = timed ? held - velocity * Math.Min(dt, vanillaBudget) :
                    previousPan.sqrMagnitude > 0 ? previousPan * dt - velocity * vanillaBudget : Vector2.zero;
                if (timed)
                {
                    // As if ONI had taken it with the frame's own pan: into its eased pan, of which
                    // this frame moves the share NormalCamUpdate moved (Lerp by smoothDt times the
                    // easing). Moved at once, the camera jumped by a collection's pan in the frame
                    // that took its keys and back in the next, whose frame time held the collection
                    // (Unity's frame time lags the input's time by a frame then), which the display
                    // thread's rule, easing the pan, could not follow.
                    float share = Mathf.Clamp01(smoothDt(c) * c.keyPanningEasing);
                    c.transform.position += new Vector3(missed.x * share, missed.y * share, 0);
                    remainingPan(c) += new Vector3(missed.x * (1 - share), missed.y * (1 - share), 0);
                }
                else c.transform.position += new Vector3(missed.x, missed.y, 0);
            }
            NotePan(c, world);
        }

        static bool Zooming(float size, float target) =>
            target > 0 && size != target && Mathf.Abs(size - target) * Screen.height >= size * .1f;

        // The zoom preserves the point under the cursor, or the center with a speed override.
        static Vector4 Zoom(CameraController c, Camera cam, bool zooming)
        {
            float speed = overrideSpeed(c);
            var anchor = zooming && speed == 0 ? cam.ScreenToViewportPoint(KInputManager.GetMousePos()) : new Vector3(.5f, .5f);
            return new Vector4((anchor.x - .5f) * 2 * cam.aspect, (anchor.y - .5f) * 2,
                c.targetOrthographicSize, speed != 0 ? speed : c.zoomSpeed);
        }

        // The pan this frame took, for the next frame's AccountForHeldPan.
        static void NotePan(CameraController c, WorldContainer world)
        {
            int keys = (c.panLeft ? 1 : 0) | (c.panRight ? 2 : 0) | (c.panUp ? 4 : 0) | (c.panDown ? 8 : 0);
            float speed = 3f * c.keyPanningSpeed * c.baseCamera.orthographicSize;
            var velocity = new Vector2((c.panRight ? 1 : 0) - (c.panLeft ? 1 : 0),
                (c.panUp ? 1 : 0) - (c.panDown ? 1 : 0)) * speed;
            (previousPanFrame, lastPanWorld, previousPan, previousPanKeys, previousSpeed) = (Time.frameCount, world, velocity, keys, speed);
        }

        /// When the bound pan action (left, right, up, down) started and ended
        /// in the launcher or raw input. NaN when the event time is unknown.
        public static (double Down, double Up) PanKeyTime(int slot) =>
            keyTimes == null ? (double.NaN, double.NaN) : keyTimes(slot);

        // A pan flagged in ONI, by the action's times: ONI takes a key up after its
        // camera update, so the frame that drains it still has the pan flagged, though the
        // launcher's display thread let it go at the key's time. That time can be ahead of the
        // frame's (the sandbox's launcher counts an up from the refresh its last picture was
        // drawn for, CameraSteer.Key): the up is taken all the same, and the frame's trajectory
        // lets the pan go there (AsyncCamera.SteerByKeys). Held, the frame handed over a pan
        // held for good, which the display followed past the release until the next frame.
        static bool Flagged(bool flag, int slot)
        {
            if (!flag) return false;
            var (down, up) = PanKeyTime(slot);
            return double.IsNaN(down) || !(up >= down);
        }

        // The distance the pans flagged during the frame or the last one cover at `speed` per
        // second, from the times their bindings went down and up; false without those times.
        static bool HeldByTime(int keys, float dt, float speed, out Vector2 held)
        {
            held = default;
            if (cameraBindings == null || keyTimes == null) return false;
            // From the last frame's time: in the sandbox, when each frame took its input.
            var (start, end) = heldClock.Take(frameStart(), dt);
            bool timed = false;
            for (int d = 0; d < 4; d++)
            {
                int bit = 1 << d;
                bool was = (previousPanKeys & bit) != 0, isHeld = (keys & bit) != 0;
                // From the times alone: ONI takes a key up after the camera's update, so the
                // frame that drains it still pans with the key flagged; a key that went down and
                // up between two frames never is, but the launcher panned while it was held (the
                // last frame let pans through).
                var (down, up) = PanKeyTime(d);
                bool tapped = (lastCameraKeys & 1) != 0 && down > start && down <= end;
                if (!was && !isHeld && !tapped) continue;
                if (double.IsNaN(down)) return false;
                double to = !double.IsNaN(up) && up >= down ? Math.Min(up, end) : end;
                double seconds = to - Math.Max(down, start);
                timed = true;
                float h = (float)Math.Clamp(seconds, 0, end - start) * speed;
                held += d switch { 0 => new Vector2(-h, 0), 1 => new Vector2(h, 0), 2 => new Vector2(0, h), _ => new Vector2(0, -h) };
            }
            return timed;
        }

        static void AfterBounds(CameraController __instance, bool __runOriginal)
        {
            if (probing) return;
            originalBoundsFrame = __runOriginal ? Time.frameCount : -1;
            if (beforeBounds is not Vector3 before) return;
            Vector3 after = __instance.transform.position;
            var clipCorrection = new Vector2(after.x - before.x, after.y - before.y);
            if (__instance.panning && (clipCorrection.x != 0 || clipCorrection.y != 0))
                constrained(clipCorrection.x, clipCorrection.y);
        }

        // ONI computes zoom anchoring and right-drag deltas from its own camera matrices.
        static void Enter(ref bool __state) { nativeProjection(true); __state = true; }
        static void Leave(bool __state) { if (__state) nativeProjection(false); }

        static bool Ready(CameraController c, out WorldContainer world)
        {
            var game = Game.Instance;
            var cluster = ClusterManager.Instance;
            world = cluster != null ? cluster.activeWorld : null;
            return game != null && c != null && world != null && c.baseCamera != null &&
                c.baseCamera.orthographic && !c.DisableUserCameraControl &&
                (game.timelapser == null || !game.timelapser.CapturingTimelapseScreenshot) &&
                (ClusterMapScreen.Instance == null || !ClusterMapScreen.Instance.gameObject.activeInHierarchy);
        }

        public static bool DrawMapSky(RenderTexture target, float scale)
        {
            var c = CameraController.Instance;
            if (!Ready(c, out _) || c.overlayCamera == null) return false;
            var world = c.baseCamera;
            var overlay = c.overlayCamera;
            float size = world.orthographicSize, overlaySize = overlay.orthographicSize;
            try
            {
                if (scale != 1) { world.orthographicSize = size * scale; overlay.orthographicSize = overlaySize * scale; }
                return RenderLitWorldStack(c, target);
            }
            finally
            {
                if (scale != 1) { world.orthographicSize = size; overlay.orthographicSize = overlaySize; }
            }
        }

        static readonly int LightBufferTex = Shader.PropertyToID("_LightBufferTex");
        // The light buffer drawn for a view of the world camera's: its pose and size, the frame.
        static RenderTexture viewLights;
        static (int Frame, Vector3 At, float Size, int Width, int Height) viewLightsKey;

        /// RenderWorldStack lit by the lights at the world camera's pose. ONI's light buffer is
        /// drawn for the frame's view, and only when the frame renders (after these passes): the
        /// animations take it at their screen position (unity_MatrixVP) and the light compositor
        /// at the pixel's, so a lead or a guard drawn with it put the lights of the last frame's
        /// view at their places in this one, shifted and scaled, and the display thread showed
        /// those while panning. The lights near the view are drawn (DrawViewLights) for
        /// the view first, by LightBuffer.LateUpdate's rule; the lights the frame shows
        /// are not changed.
        static bool RenderLitWorldStack(CameraController c, RenderTexture target)
        {
            var light = c.lightBufferCamera;
            var buffer = LightBuffer.Instance;
            if (light == null || buffer == null || buffer.Texture == null || !light.isActiveAndEnabled) return RenderWorldStack(c, target);
            var world = c.baseCamera;
            var at = world.transform.position;
            var key = (Time.frameCount, at, world.orthographicSize, target.width, target.height);
            var t = light.transform;
            var position = t.position;
            float size = light.orthographicSize;
            var lightTarget = light.targetTexture;
            var texture = buffer.Texture;
            var global = Shader.GetGlobalTexture(LightBufferTex);
            try
            {
                if (!viewLights || viewLights.width != target.width || viewLights.height != target.height)
                {
                    if (viewLights) UnityEngine.Object.Destroy(viewLights);
                    viewLights = new RenderTexture(target.width, target.height, 0, texture.format);
                    viewLightsKey = default;
                }
                if (viewLightsKey != key)
                {
                    t.position = new Vector3(at.x, at.y, position.z);
                    light.orthographicSize = world.orthographicSize;
                    light.targetTexture = viewLights;
                    DrawViewLights(buffer, light, viewLights);
                    viewLightsKey = key;
                }
                buffer.Texture = viewLights;
                Shader.SetGlobalTexture(LightBufferTex, viewLights);
                return RenderWorldStack(c, target);
            }
            finally
            {
                t.position = position;
                light.orthographicSize = size;
                light.targetTexture = lightTarget;
                buffer.Texture = texture;
                Shader.SetGlobalTexture(LightBufferTex, global);
            }
        }

        static readonly AccessTools.FieldRef<LightBuffer, Mesh> lightMesh = AccessTools.FieldRefAccess<LightBuffer, Mesh>("Mesh");
        static readonly AccessTools.FieldRef<LightBuffer, int> maxLights = AccessTools.FieldRefAccess<LightBuffer, int>("maxLights");
        static readonly AccessTools.FieldRef<LightBuffer, float> largestLightRange = AccessTools.FieldRefAccess<LightBuffer, float>("largestLightRange");
        static UnityEngine.Rendering.CommandBuffer viewLightCommands;
        static readonly Dictionary<int, int> viewLightCells = new();

        /// The lights LightBuffer.LateUpdate draws, for the view of `light` (moved to a pass's pose)
        /// into `target`: those near that view, by the same rule (the most a cell takes, the
        /// overlay's shapes). Drawn by a command buffer of their own, so the frame's light buffer,
        /// which its camera renders later, keeps the frame's lights alone.
        [MirrorsGame("System.Void LightBuffer::LateUpdate()")]
        static void DrawViewLights(LightBuffer buffer, Camera light, RenderTexture target)
        {
            var cb = viewLightCommands ??= new UnityEngine.Rendering.CommandBuffer { name = "Moono: the lights of a smooth camera pass" };
            cb.Clear();
            cb.SetRenderTarget(target);
            cb.ClearRenderTarget(true, true, light.backgroundColor);
            float size = light.orthographicSize, aspect = (float)target.width / Math.Max(1, target.height);
            cb.SetViewProjectionMatrices(light.worldToCameraMatrix,
                Matrix4x4.Ortho(-size * aspect, size * aspect, -size, size, light.nearClipPlane, light.farClipPlane));
            // GridVisibleArea.GetVisibleAreaExtended for this view.
            var center = light.transform.position;
            int padding = (int)largestLightRange(buffer) + 4;
            float left = center.x - size * aspect - padding, bottom = center.y - size - padding;
            float right = center.x + size * aspect + padding, top = center.y + size + padding;
            CameraController.Instance.GetWorldCamera(out var origin, out var extent);
            var area = default(GridArea);
            area.SetExtents(Math.Max((int)(left - 0.5f), origin.x), Math.Max((int)(bottom - 0.5f), origin.y),
                Math.Min((int)(right + 1.5f), extent.x + origin.x), Math.Min((int)(top + 1.5f), extent.y + origin.y));
            var mesh = lightMesh(buffer);
            int most = maxLights(buffer);
            var matrix = default(Matrix4x4);
            viewLightCells.Clear();
            foreach (var light2D in Components.Light2Ds.Items)
            {
                if (light2D == null || !area.Contains(light2D.cachedCell)) continue;
                Vector3 at = light2D.transform.GetPosition();
                int cell = Grid.PosToCell(at);
                viewLightCells.TryGetValue(cell, out int count);
                if (count >= most) continue;
                viewLightCells[cell] = count + 1;
                var block = light2D.materialPropertyBlock;
                block.SetVector(ColorRangeTag, new Vector4(light2D.Color.r * light2D.IntensityAnimation, light2D.Color.g * light2D.IntensityAnimation,
                    light2D.Color.b * light2D.IntensityAnimation, light2D.Range));
                at.x += light2D.Offset.x;
                at.y += light2D.Offset.y;
                block.SetVector(LightPosTag, new Vector4(at.x, at.y, 0f, 0f));
                Vector2 direction = light2D.Direction.normalized;
                block.SetVector(LightDirectionAngleTag, new Vector4(direction.x, direction.y, 0f, light2D.Angle));
                cb.DrawMesh(mesh, Matrix4x4.identity, buffer.Material, 0, -1, block);
                if (!light2D.drawOverlay) continue;
                block.SetColor(TintColorTag, light2D.overlayColour);
                switch (light2D.shape)
                {
                    case LightShape.Circle:
                        matrix.SetTRS(at, Quaternion.identity, Vector3.one * light2D.Range);
                        cb.DrawMesh(mesh, matrix, buffer.CircleMaterial, 0, -1, block);
                        break;
                    case LightShape.Cone:
                        matrix.SetTRS(at - Vector3.up * (light2D.Range * 0.5f), Quaternion.identity, new Vector3(1f, 0.5f, 1f) * light2D.Range);
                        cb.DrawMesh(mesh, matrix, buffer.ConeMaterial, 0, -1, block);
                        break;
                }
            }
            Graphics.ExecuteCommandBuffer(cb);
        }

        static readonly int ColorRangeTag = Shader.PropertyToID("_ColorRange");
        static readonly int LightPosTag = Shader.PropertyToID("_LightPos");
        static readonly int LightDirectionAngleTag = Shader.PropertyToID("_LightDirectionAngle");
        static readonly int TintColorTag = Shader.PropertyToID("_TintColor");

        /// DrawMapSky with the cameras centered on (x, y): the lead.
        public static bool DrawMapLead(RenderTexture target, float scale, float x, float y)
        {
            var c = CameraController.Instance;
            if (!Ready(c, out _) || c.overlayCamera == null) return false;
            var a = c.baseCamera;
            Camera[] cameras = [a, c.overlayCamera, c.overlayNoDepthCamera, c.simOverlayCamera];
            var saved = new Vector3[cameras.Length];
            for (int i = 0; i < cameras.Length; i++)
            {
                var camera = cameras[i];
                if (!camera || (i > 0 && camera.transform.IsChildOf(a.transform))) { cameras[i] = null; continue; }
                saved[i] = camera.transform.position;
                camera.transform.position = new Vector3(x, y, saved[i].z);
            }
            try { return DrawMapSky(target, scale); }
            finally
            {
                for (int i = 0; i < cameras.Length; i++)
                    if (cameras[i]) cameras[i].transform.position = saved[i];
            }
        }

        public static Transform HoverRoot()
        {
            var hover = HoverTextScreen.Instance;
            return hover != null && hover.gameObject.activeInHierarchy ? hover.transform : null;
        }

        // Once per photograph. The biome also covers unexplored space and space
        // hidden behind tiles that the player can later remove.
        public static int? SpaceBottom()
        {
            var world = ClusterManager.Instance?.activeWorld;
            var zones = World.Instance?.zoneRenderData;
            if (world == null || world.IsModuleInterior || zones == null) return null;
            var origin = world.WorldOffset;
            var size = world.WorldSize;
            if (origin.x < 0 || origin.y < 0 || origin.x + size.x > Grid.WidthInCells ||
                origin.y + size.y > Grid.HeightInCells) return null;
            for (int y = origin.y; y < origin.y + size.y; y++)
            {
                int start = Grid.XYToCell(origin.x, y);
                for (int x = 0; x < size.x; x++)
                    if (zones.GetSubWorldZoneType(start + x) == ProcGen.SubWorld.ZoneType.Space) return y;
            }
            return null;
        }

        // One off-screen uncolored colony photograph per world. The game cameras return to
        // their exact poses before the ordinary frame or any input is processed.
        public static (Task<byte[]>, int, int) CaptureOverview()
        {
            var c = CameraController.Instance;
            if (!Ready(c, out var world) || worldPrepared != Time.frameCount || tilesPrepared != Time.frameCount) return default;
            var size = world.WorldSize;
            // Match normal play zoom where possible; cap both the pixel budget and the long side.
            float scale = Math.Min(48f, Math.Min(6144f / Math.Max(size.x, size.y),
                (float)Math.Sqrt(16_000_000.0 / ((double)size.x * size.y))));
            int w = Math.Max(1, (int)Math.Round(size.x * scale)), h = Math.Max(1, (int)Math.Round(size.y * scale));

            var a = c.baseCamera;
            var b = c.overlayCamera;
            if (b == null) return default;
            var ap = a.transform.position;
            var bp = b.transform.position;
            float az = a.orthographicSize, bz = b.orthographicSize;
            var previous = RenderTexture.active;
            var rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32);
            try
            {
                var offset = world.WorldOffset;
                a.transform.position = new Vector3(offset.x + size.x * .5f, offset.y + size.y * .5f, ap.z);
                b.transform.position = new Vector3(a.transform.position.x, a.transform.position.y, bp.z);
                a.orthographicSize = b.orthographicSize = size.y * .5f;
                c.RenderForTimelapser(ref rt);
                // Queue the copy while the target still belongs to this pass. The callback's
                // data expires next frame unless CopyReadback holds it while a pool thread
                // copies it. Only the owned bytes may leave the game thread.
                var pixels = new TaskCompletionSource<Task<byte[]>>(TaskCreationOptions.RunContinuationsAsynchronously);
                UnityEngine.Rendering.AsyncGPUReadback.Request(rt, 0, TextureFormat.RGBA32, request =>
                {
                    try
                    {
                        pixels.SetResult(request.hasError ? Task.FromResult<byte[]>(null)
                            : CopyReadback?.Invoke(request) ?? Task.FromResult(request.GetData<byte>().ToArray()));
                    }
                    catch (Exception e) { pixels.SetException(e); }
                });
                return (pixels.Task.Unwrap(), w, h);
            }
            finally
            {
                a.transform.position = ap;
                b.transform.position = bp;
                a.orthographicSize = az;
                b.orthographicSize = bz;
                RenderTexture.active = previous;
                UnityEngine.Object.Destroy(rt);
            }
        }

        // The effective culling masks include the selected overlay's post-processing layers.
        // Timelapse cameras deliberately replace these masks. A cache of the player's view
        // needs exactly the same geometry and screen-to-world shader inputs as that view.
        static Camera sourceCamera;
        static MultipleRenderTargetProxy renderSource;

        static readonly int ColoredOverlayParameters = Shader.PropertyToID("_ColouredOverlayParameters");

        // The proxy attachments are shared by all camera passes. Read them while the
        // corresponding sky or world-only render is still the last writer.
        public static RenderTexture[] ColoredOverlayTargets() => renderSource &&
            Shader.GetGlobalVector(ColoredOverlayParameters).x > 0 &&
            renderSource.Textures is { Length: > 2 } targets ? targets : null;

        static bool RenderWorldStack(CameraController c, RenderTexture target)
        {
            // After ONI installs its MRT the base camera displays a ForceDraw quad. The
            // geometry (including the stars) is rendered by the child proxy camera.
            if (!sourceCamera || !renderSource || renderSource.transform.parent != c.baseCamera.transform)
            {
                renderSource = c.baseCamera.GetComponentInChildren<MultipleRenderTargetProxy>();
                sourceCamera = renderSource ? renderSource.GetComponent<Camera>() : null;
            }
            if (!sourceCamera || renderSource.Textures is not { Length: > 0 } targets || !targets[0] || !targets[0].IsCreated()) return false;
            var a = c.baseCamera;
            var b = c.overlayCamera;
            var at = a.targetTexture;
            var bt = b.targetTexture;
            var clear = b.clearFlags;
            var sim = c.simOverlayCamera;
            float simSize = sim ? sim.orthographicSize : 0;
            var front = c.overlayNoDepthCamera;
            var frontTarget = front ? front.targetTexture : null;
            float frontSize = front ? front.orthographicSize : 0;
            float sourceSize = sourceCamera.orthographicSize;
            var active = RenderTexture.active;
            var ws = Shader.GetGlobalVector(CellsUv);
            var cs = Shader.GetGlobalVector(ClusterUv);
            try
            {
                var world = ClusterManager.Instance.activeWorld;
                var (top, bottom) = TimelapseFrame.Corners(a.transform.position, a.orthographicSize, target.width, target.height);
                Shader.SetGlobalVector(CellsUv, TimelapseFrame.Cells(top, bottom, Grid.WidthInCells, Grid.HeightInCells));
                Shader.SetGlobalVector(ClusterUv, TimelapseFrame.World(top, bottom, world.WorldOffset, world.WorldSize, world.HiddenYOffset));
                sourceCamera.orthographicSize = a.orthographicSize;
                sourceCamera.Render();
                a.targetTexture = target;
                a.Render();
                // SimDebugViewCompositor consumes the texture of a separate camera.
                // It must describe this pose too, especially in the wider guard.
                if (sim && sim.isActiveAndEnabled)
                {
                    sim.orthographicSize = a.orthographicSize;
                    sim.Render();
                }
                b.targetTexture = target;
                b.clearFlags = CameraClearFlags.Nothing;
                b.Render();
                if (front && front.isActiveAndEnabled)
                {
                    front.orthographicSize = a.orthographicSize;
                    front.targetTexture = target;
                    front.Render();
                }
                return true;
            }
            finally
            {
                sourceCamera.orthographicSize = sourceSize;
                if (sim) sim.orthographicSize = simSize;
                if (front) { front.orthographicSize = frontSize; front.targetTexture = frontTarget; }
                RenderTexture.active = active;
                a.targetTexture = at;
                b.targetTexture = bt;
                b.clearFlags = clear;
                Shader.SetGlobalVector(CellsUv, ws);
                Shader.SetGlobalVector(ClusterUv, cs);
            }
        }

        static readonly int CellsUv = Shader.PropertyToID("_WsToCs");

        [MirrorsGame("System.Void CameraController::NormalCamUpdate()")]
        [MirrorsGame("UnityEngine.Vector3 CameraController::PointUnderCursor(UnityEngine.Vector3,UnityEngine.Camera)")]
        static Vector4 MotionTarget(CameraController c, Camera cam)
        {
            if (c.isTargetPosSet)
            {
                // NormalCamUpdate uses a caller's speed override for both axes and zoom
                // during a focus flight. Predicting at the default rate outruns its live frames.
                float flightOverride = c.FreeCameraEnabled && c.cinemaCamEnabled ? 0f : overrideSpeed(c);
                return new Vector4(c.targetPos.x, c.targetPos.y, c.targetOrthographicSize,
                    flightOverride != 0f ? flightOverride : c.zoomSpeed);
            }
            float size = cam.orthographicSize, target = c.targetOrthographicSize;
            if (!Zooming(size, target) || c.panning || c.followTarget != null) return default;
            var center = cam.transform.position;
            bool cinematic = c.FreeCameraEnabled && c.cinemaCamEnabled;
            float speed = overrideSpeed(c);
            var anchor = cinematic || speed != 0 ? new Vector3(.5f, .5f) : cam.ScreenToViewportPoint(KInputManager.GetMousePos());
            float x = center.x + (anchor.x * 2 - 1) * cam.aspect * (size - target);
            float y = center.y + (anchor.y * 2 - 1) * (size - target);
            // ONI's per-second setting is constant throughout a wheel gesture. Its per-frame
            // fraction uses a smoothed delta; dividing that by a different frame's wall time
            // would make the display speed depend on rendering and GPU queue delays.
            float rate = cinematic ? Mathf.Pow(cinemaSpeed(c), 3) / TuningData<CameraController.Tuning>.Get().cinemaZoomToFactor :
                speed != 0 ? speed : c.zoomSpeed;
            return new Vector4(x, y, target, rate);
        }

        static readonly AccessTools.FieldRef<CameraController, float> overrideSpeed = AccessTools.FieldRefAccess<CameraController, float>("overrideZoomSpeed");
        static readonly AccessTools.FieldRef<CameraController, float> smoothDt = AccessTools.FieldRefAccess<CameraController, float>("smoothDt");
        static readonly AccessTools.FieldRef<CameraController, int> cinemaSpeed = AccessTools.FieldRefAccess<CameraController, int>("cinemaZoomSpeed");
        static readonly AccessTools.FieldRef<CameraController, float> maxSize = AccessTools.FieldRefAccess<CameraController, float>("maxOrthographicSize");
        static readonly Func<bool> withinInputField = AccessTools.MethodDelegate<Func<bool>>(AccessTools.Method(typeof(CameraController), "WithinInputField"));
        static readonly AccessTools.FieldRef<KInputController, List<KInputBinding>> controllerBindings =
            AccessTools.FieldRefAccess<KInputController, List<KInputBinding>>("mBindings");
        static readonly AccessTools.FieldRef<KScreenManager, List<KScreen>> screenStack = AccessTools.FieldRefAccess<KScreenManager, List<KScreen>>("screenStack");
        static readonly Func<KScreen, bool> isEditing = AccessTools.MethodDelegate<Func<KScreen, bool>>(AccessTools.PropertyGetter(typeof(KScreen), "isEditing"));

        // The sandbox's launcher moves the view on pan keys and the wheel itself
        // (CameraSteer): the keyboard controller's camera bindings and the zoom's limits,
        // sent when they change, and whether keys and the wheel move the camera now, each frame.
        static bool bindingsDirty = true;
        static int bindingsVersion;
        static int[] cameraBindings;
        static Vector4 zoomLimits;

        static void Rebound() => bindingsDirty = true;

        /// A version, the count, (action, key, modifier) for each camera binding (actions: pan
        /// up, down, left, right, zoom in, out), then zoomFactor, the smallest and largest size
        /// and zoomSpeed as float bits; a new array when any of it changes.
        public static int[] CameraBindings() => cameraBindings;

        // What the sandbox's launcher steers by (CameraSteer): these bindings as the controller fires them, the camera's actions in their order.
        [MirrorsGame("System.Void CameraController::OnKeyDown(KButtonEvent)")]
        [MirrorsGame("System.Void CameraController::OnKeyUp(KButtonEvent)")]
        [MirrorsGame("System.Void KInputController::Update()")]
        [MirrorsGame("System.Void KInputController::UpdateModifiers()")]
        [MirrorsGame("System.Void KInputController::UpdateScrollStates()")]
        static void UpdateBindings(CameraController c)
        {
            float max = c.FreeCameraEnabled ? TuningData<CameraController.Tuning>.Get().maxOrthographicSizeDebug : maxSize(c);
            var limits = new Vector4(c.zoomFactor, c.minOrthographicSize, max, c.zoomSpeed);
            if (!bindingsDirty && limits == zoomLimits) return;
            var controller = Global.GetInputManager()?.GetDefaultController();
            if (controller == null) return;
            bindingsDirty = false;
            zoomLimits = limits;
            var list = new List<int> { 0, 0 };
            foreach (var b in controllerBindings(controller))
            {
                int action = b.mAction switch
                {
                    Action.PanUp => 0,
                    Action.PanDown => 1,
                    Action.PanLeft => 2,
                    Action.PanRight => 3,
                    Action.ZoomIn => 4,
                    Action.ZoomOut => 5,
                    _ => -1,
                };
                if (action < 0 || list[1] == 64) continue;
                list.Add(action);
                list.Add((int)b.mKeyCode);
                list.Add((int)b.mModifier);
                list[1]++;
            }
            list.Add(BitConverter.SingleToInt32Bits(limits.x));
            list.Add(BitConverter.SingleToInt32Bits(limits.y));
            list.Add(BitConverter.SingleToInt32Bits(limits.z));
            list.Add(BitConverter.SingleToInt32Bits(limits.w));
            list[0] = ++bindingsVersion;
            cameraBindings = list.ToArray();
        }

        // CameraController.OnKeyDown's checks: held pan keys move the camera (1) unless its input
        // is off, a text field has the focus or a dialog or an editing screen takes the keys
        // (KScreenManager gives them to the screens first); the wheel zooms it (2) with the
        // pointer over the game's window and not over a screen that takes the wheel (KScreen.OnKeyDown).
        [MirrorsGame("System.Void CameraController::OnKeyDown(KButtonEvent)")]
        static int CameraKeys(CameraController c, bool normalPan)
        {
            // While the sandbox's launcher holds the pan button, it holds the keys too, for after the up.
            if (!normalPan || (c.panning && !(LauncherGrips?.Invoke() ?? false)) || !KInputManager.isFocused || withinInputField()) return 0;
            bool wheel = CameraController.IsMouseOverGameWindow;
            if (KScreenManager.Instance is { } manager)
                foreach (var screen in screenStack(manager))
                {
                    if (screen == null || !screen.IsScreenActive()) continue;
                    if (screen.IsModal() || isEditing(screen)) return 0;
                    if (screen.GetMouseOver && screen.ConsumeMouseScroll) wheel = false;
                }
            return 1 | (wheel ? 2 : 0);
        }

        /// The limits ConstrainToWorld keeps the camera in this frame (AsyncCameraBounds), or
        /// none when it didn't run. ONI's own: the active world's bounds. Patched by another
        /// mod (checked whenever the method's patches change): measured by probing the patched
        /// method at the current size; BeforeBounds and AfterBounds stand aside meanwhile.
        static Vector4 Limits(CameraController c, Camera cam, WorldContainer world)
        {
            var info = Harmony.GetPatchInfo(worldConstraint);
            int patches = info == null ? 0 : info.Prefixes.Count + info.Postfixes.Count + info.Transpilers.Count +
                info.Finalizers.Count + info.InnerPrefixes.Count + info.InnerPostfixes.Count;
            if (patches != boundsPatches)
            {
                boundsPatches = patches;
                foreignBounds = ForeignPatches.Find(worldConstraint) != null;
            }
            int frame = Time.frameCount;
            if (!foreignBounds)
                return c.FreeCameraEnabled || originalBoundsFrame != frame ? default :
                    AsyncCameraBounds.World(world.minimumBounds * Grid.CellSizeInMeters, world.maximumBounds * Grid.CellSizeInMeters);
            if (calledBoundsFrame != frame) return default;
            var t = c.transform;
            Vector3 saved = t.position;
            probing = true;
            try
            {
                return AsyncCameraBounds.Probe(at =>
                {
                    t.position = new Vector3(at.x, at.y, saved.z);
                    worldConstraint.Invoke(c, null);
                    return t.position;
                }, saved, cam.orthographicSize, (float)Screen.width / Math.Max(1, Screen.height));
            }
            catch (TargetInvocationException e)
            {
                // A patched clamp that can't be probed: off, as for the other methods.
                off = true;
                OffReason = $"{ForeignPatches.Find(worldConstraint)}, and probing its limits threw {e.InnerException?.GetType().Name}";
                standDown(OffReason);
                return default;
            }
            finally
            {
                t.position = saved;
                probing = false;
            }
        }

        static int Overlay() => OverlayScreen.Instance == null ? 0 : OverlayScreen.Instance.GetMode().GetHashCode();

        // The scene the display thread steps by the camera's rule (CameraTrajectory, async_camera_law.h): ONI's frame time, smoothDt, pan speed and easing, the zoom's anchor; a drag's grip.
        [MirrorsGame("System.Void CameraController::NormalCamUpdate()")]
        [MirrorsGame("UnityEngine.Vector3 CameraController::PointUnderCursor(UnityEngine.Vector3,UnityEngine.Camera)")]
        [MirrorsGame("System.Void PlayerController::UpdateDrag()")]
        public static (int, int, int, int, int, int, int, float, float, float, float, Camera, bool, int, int, Vector4, Vector4, Vector4, bool, Vector4, Vector4, int) Read()
        {
            // Read once or twice a frame: the stand-down check at each colony's first read (the
            // mods have loaded by then) and every 256th.
            if (off) return default;
            var c = CameraController.Instance;
            if ((reads++ & 0xFF) == 0 || checkedCamera != c)
            {
                checkedCamera = c;
                if (Foreign()) return default;
            }
            if (!Ready(c, out var world)) return default;
            var cam = c.baseCamera;
            var p = cam.transform.position;
            var offset = world.WorldOffset;
            var size = world.WorldSize;
            // NormalCamUpdate's state after this frame, as its next frame starts from it
            // (CameraTrajectory steps the same rule). ConstrainToWorld clips the position, not
            // keyPanDelta: the game carries on with both, and so does the rule.
            Vector3 tail = remainingPan(c);
            int panX = (Flagged(c.panRight, 1) ? 1 : 0) - (Flagged(c.panLeft, 0) ? 1 : 0);
            int panY = (Flagged(c.panUp, 2) ? 1 : 0) - (Flagged(c.panDown, 3) ? 1 : 0);
            bool normalPan = c.followTarget == null && !(c.FreeCameraEnabled && c.cinemaCamEnabled) && !c.DisableUserCameraControl;
            var pan = normalPan ? new Vector4(tail.x, tail.y, c.keyPanningEasing, c.keyPanningSpeed / 20f) : default;
            var zoom = normalPan ? Zoom(c, cam, true) : default;
            var law = normalPan ? new Vector4(Time.unscaledDeltaTime, smoothDt(c), zoom.x, zoom.y) : default;
            var lawTarget = normalPan ? new Vector4(c.targetPos.x, c.targetPos.y, zoom.z, zoom.w) : default;
            var limits = Limits(c, cam, world);
            UpdateBindings(c);
            lastCameraKeys = CameraKeys(c, normalPan);
            // CanDrag also requires a live dragAction. For a restart, keep
            // checking the tool's permission independently of that stale up.
            if (restartedDrag)
                restartedDrag = (lastCameraKeys & 1) != 0 && !c.isTargetPosSet && (LauncherGrips?.Invoke() ?? false) &&
                    PlayerController.Instance != null && draggingAllowed(PlayerController.Instance);
            // A new rocket interior can reuse a world slot and bounds in the same session.
            return (Game.Instance.GetInstanceID(), world.GetInstanceID(), Overlay(), offset.x, offset.y, size.x, size.y,
                p.x, p.y, cam.orthographicSize, (float)Screen.width / Math.Max(1, Screen.height), Camera.main,
                AsyncCameraDrag.Follows(c.panning, restartedDrag, PlayerController.Instance != null && PlayerController.Instance.CanDrag()),
                panX, panY, MotionTarget(c, cam), pan, limits, !c.isTargetPosSet, law, lawTarget, lastCameraKeys);
        }

    }
}
