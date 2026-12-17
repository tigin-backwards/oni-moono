using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;
using OniMoono.Tweaks;

namespace OniMoono.GameTweaks
{
    /// Game tweak `cull-anim-batches`. Each frame KAnimBatchManager.Render queues a draw for every
    /// animation batch of the batch sets around the view: the 32-cell chunks that the view, 4 cells
    /// around it, touches. Their mesh's bounds are infinite (the vertex shader places every quad
    /// from textures), so no camera culls one: a late-game colony draws about 690 batches a frame
    /// of which 230 hold anything on screen, a pile-heavy colony about 1,600 of which 250 do. Each
    /// draw costs the main thread its culling, sorting and recording (about 1.4 µs on Windows).
    ///
    /// The tweak runs the same loop with the same draws, each with a box that holds every quad it
    /// can put on screen (Moono's CulledDraws, which the engine tests against each camera's view
    /// as it tests a renderer's bounds). The box comes from the bytes the GPU reads, mirroring the
    /// vertex shader of the batch materials (Klei/BatchedAnimation and its Simple, Human, Shine and
    /// Conduit variants, which place quads alike): a slot of the batch's instance texture is drawn
    /// when its visible bit is set and its frame index is at least its first frame's; each quad of
    /// that frame is element transform ∘ (symbol scale × a corner of the symbol frame's box, or
    /// of an override's box where the slot overrides it), then the instance transform. So:
    /// - per frame of the group's data (cached per group): the box of its elements' symbol frame
    ///   boxes, each widened to hold the origin (so any symbol scale in [0, 1] stays inside),
    ///   moved by the element transforms; and an envelope for any box of radius R: the elements'
    ///   translations widened by R times each row's absolute sum;
    /// - per batch, when its symbol texture changes: whether any visible symbol has a scale
    ///   outside [0, 1], and the largest; when its override texture changes: whether any
    ///   override is on, and the largest coordinate of their boxes. Either widens every slot's
    ///   frame box by the envelope at the largest radius;
    /// - per slot: that box through the instance transform; the batch's box is their union, 1 cell
    ///   wider for floating point. It is computed again whenever one of the batch's three
    ///   textures was applied since (Texture.updateCount) or the group's data grew.
    /// What reaches the screen is the same: a skipped draw would have put no pixel in that
    /// camera's view, and the others are the same draws in the same order (a draw's sorting
    /// distance still comes from the mesh's bounds).
    ///
    /// A batch draws without a box (as in the game) when something is outside what this models:
    /// a material with another shader, a texture not set up, a frame index past the group's
    /// frames, an element whose symbol is not in the build, a transform that is not finite.
    /// Off for the session while another Harmony owner patches Render or what fills the group's
    /// texture (checked at the first frame and every 600), or when the engine has no CulledDraws.
    ///
    /// ONI_TWEAK_VERIFY=1: each frame a sixteenth of the batches (each batch every 16 frames) have
    /// their box computed again without the caches and compared with the one used, and each
    /// slot's quads placed one by one as the shader does (its symbol visibility, scale and
    /// override, its atlas index), each of which must lie inside the box; counts logged every
    /// 600 frames.
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Void KAnimBatchManager::Render()", "d90ee9707d1540f4 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "333b121688a0dc82 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Mirrors, "System.Void KAnimBatchManager::Render()", "d90ee9707d1540f4 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "333b121688a0dc82 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Uses, "System.Collections.Generic.List`1<BatchSet> KAnimBatchManager::activeBatchSets")]
    [GameMember(GameUse.Uses, "System.Boolean KAnimBatchManager::ready")]
    [GameMember(GameUse.Uses, "System.UInt32 KBatchedAnimInstanceData/AnimInstanceData::currentAnimNumFrames", Optional = true)]
    [GameMember(GameUse.Uses, "System.Void KBatchGroupData::WriteAnimData(System.Int32,Unity.Collections.NativeArray`1<System.Single>)")]
    [GameMember(GameUse.Uses, "System.Int32 KBatchGroupData::WriteBuildData(Unity.Collections.NativeArray`1<System.Single>)")]
    [GameMember(GameUse.Uses, "System.Void KAnimBatchGroup::InitBuildAndAnimTex()")]
    [GameMember(GameUse.Uses, "UnityEngine.Material KAnimBatchGroup::GetMaterial(KAnimBatchGroup/MaterialType)")]
    public static class CullAnimBatches
    {
        public const string Name = "cull-anim-batches";

        static readonly bool verify = Environment.GetEnvironmentVariable("ONI_TWEAK_VERIFY") == "1";

        /// Test infrastructure (PerfProbe's `ab.txt`): true draws every batch without a box, as the game.
        public static bool Bypass = Environment.GetEnvironmentVariable("ONI_CULL_ANIM_BATCHES_BYPASS") == "1";

        delegate void CulledDraw(Mesh mesh, Matrix4x4 matrix, Material material, int layer, int submeshIndex, MaterialPropertyBlock properties, Bounds cullBounds);
        static CulledDraw draw;
        static bool off, layoutOk;
        static long frames;

        /// Counts since the start: draws, draws given a box, and (verify) boxes checked, boxes that
        /// differed from a fresh one, quads checked and quads outside their box.
        public static long Draws, Boxed, Checked, Stale, Quads, Outside;

        const int InstanceBytes = 112, SymbolBytes = 32, OverrideBytes = 48;
        const float Margin = 1f;

        static readonly HashSet<string> Shaders = new HashSet<string>
        {
            "Klei/BatchedAnimation", "Klei/AnimationSimple", "Klei/BatchedAnimationHuman", "Klei/BatchedAnimationShine", "Klei/BatchedAnimationConduit",
        };

        [NameLookupReviewed("KAnimBatchManager.Render, declared")]
        static MethodBase RenderMethod() => AccessTools.Method(typeof(KAnimBatchManager), "Render");

        /// The methods another owner's patch makes this tweak stand down (ModOverlaps).
        internal static MethodBase[] Guarded() => new MethodBase[]
        {
            RenderMethod(), AccessTools.Method(typeof(KBatchGroupData), "WriteAnimData"), AccessTools.Method(typeof(KBatchGroupData), "WriteBuildData"),
            AccessTools.Method(typeof(KAnimBatchGroup), "InitBuildAndAnimTex"), AccessTools.Method(typeof(KAnimBatchGroup), "GetMaterial"),
        };

        public static void Install(Harmony harmony)
        {
            var type = Type.GetType("OniMoono.Engine.Rendering.CulledDraws, OniMoono.UnityEngine", false);
            var method = type?.GetMethod("DrawMesh", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (method == null)
            {
                global::Debug.Log($"{Name}: off (the engine has no CulledDraws)");
                return;
            }
            draw = (CulledDraw)Delegate.CreateDelegate(typeof(CulledDraw), method);
            layoutOk = CheckLayout();
            if (!layoutOk) global::Debug.Log($"{Name}: off (the GPU data's layout is not the one this reads)");
            harmony.Patch(RenderMethod(), prefix: new HarmonyMethod(typeof(CullAnimBatches), nameof(Render)) { priority = Priority.Last });
        }

        /// The byte offsets this reads, as the shader reads them: the instance record's frame
        /// index, frame count and visible bit, first frame and transform; the symbol record's
        /// visibility and scale; the override record's flag and box.
        static unsafe bool CheckLayout()
        {
            var d = default(KBatchedAnimInstanceData.AnimInstanceData);
            byte* b = (byte*)&d;
            var s = default(SymbolInstanceGpuData.SymbolInstance);
            byte* sb = (byte*)&s;
            var o = default(SymbolOverrideInfoGpuData.SymbolOverrideInfo);
            byte* ob = (byte*)&o;
            return sizeof(KBatchedAnimInstanceData.AnimInstanceData) == InstanceBytes
                && (byte*)&d.curAnimFrameIndex - b == 0 && NumFramesIsBits() && (byte*)&d.currentAnimFirstFrameIdx - b == 12
                && (byte*)&d.transformMatrix.m00 - b == 16 && (byte*)&d.transformMatrix.m01 - b == 20 && (byte*)&d.transformMatrix.m02 - b == 24
                && (byte*)&d.transformMatrix.m10 - b == 28 && (byte*)&d.transformMatrix.m11 - b == 32 && (byte*)&d.transformMatrix.m12 - b == 36
                && sizeof(SymbolInstanceGpuData.SymbolInstance) == SymbolBytes && (byte*)&s.isVisible - sb == 0 && (byte*)&s.scale - sb == 4
                && sizeof(SymbolOverrideInfoGpuData.SymbolOverrideInfo) == OverrideBytes && (byte*)&o.atlas - ob == 0 && (byte*)&o.isoverriden - ob == 4
                && (byte*)&o.bboxMin - ob == 16 && (byte*)&o.bboxMax - ob == 24;
        }

        /// Since U60 763796 the record's word at byte 8 is a uint whose low bit is the visible bit
        /// the shader tests (before, a float frame count); read by offset, as the field's type
        /// differs between builds.
        static bool NumFramesIsBits()
        {
            var field = typeof(KBatchedAnimInstanceData.AnimInstanceData).GetField("currentAnimNumFrames");
            return field != null && field.FieldType == typeof(uint)
                && System.Runtime.InteropServices.Marshal.OffsetOf(typeof(KBatchedAnimInstanceData.AnimInstanceData), "currentAnimNumFrames").ToInt32() == 8;
        }

        static bool Foreign()
        {
            if (ForeignPatches.Find(Guarded()) is not { } why) return false;
            global::Debug.Log($"{Name}: off ({why})");
            return true;
        }

        /// KAnimBatchManager.Render: the same draws in the same order, each with its box.
        [MirrorsGame("System.Void KAnimBatchManager::Render()")]
        static bool Render(KAnimBatchManager __instance, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            if (off || Bypass || !layoutOk) return true;
            if (frames++ % 600 == 0)
            {
                if (off = Foreign()) return true;
                if (verify && frames > 1)
                    global::Debug.Log($"{Name}: {Draws} draws, {Boxed} with a box; verify: {Checked} boxes, {Stale} stale, {Quads} quads, {Outside} wrong (outside their box)");
            }
            if (!__instance.ready) return false;
            foreach (BatchSet batchSet in __instance.activeBatchSets)
            {
                DebugUtil.Assert(batchSet != null);
                DebugUtil.Assert(batchSet.group != null);
                Mesh mesh = batchSet.group.mesh;
                for (int i = 0; i < batchSet.batchCount; i++)
                {
                    KAnimBatch kAnimBatch = batchSet.GetBatch(i);
                    float num = 0.01f / (float)(1 + kAnimBatch.id % 256);
                    if (kAnimBatch.size != 0 && kAnimBatch.active && kAnimBatch.materialType != KAnimBatchGroup.MaterialType.UI)
                    {
                        Vector3 vector3 = Vector3.zero;
                        vector3.z = kAnimBatch.position.z + num;
                        var material = batchSet.group.GetMaterial(kAnimBatch.materialType);
                        Draws++;
                        if (BoxOf(kAnimBatch, material, vector3.z, out var box))
                        {
                            Boxed++;
                            draw(mesh, Matrix4x4.TRS(vector3, Quaternion.identity, Vector3.one), material, kAnimBatch.layer, 0, kAnimBatch.matProperties, box);
                        }
                        else
                        {
                            Graphics.DrawMesh(layer: kAnimBatch.layer, mesh: mesh, position: vector3, rotation: Quaternion.identity, material: material, camera: null, submeshIndex: 0, properties: kAnimBatch.matProperties);
                        }
                    }
                }
            }
            return false;
        }

        // ----- The boxes -----

        /// A group's frames as the shader reads them: per frame its box (elements' symbol boxes
        /// widened to the origin, through their transforms) and its envelope (translations' box,
        /// each row's largest absolute sum, the largest coordinate of a symbol box).
        sealed class Frames
        {
            public int FrameCount = -1, ElementCount = -1, SymbolFrameCount = -1;
            public float[] Box = Array.Empty<float>();      // minX, minY, maxX, maxY; an empty frame has min > max
            public float[] Envelope = Array.Empty<float>(); // tMinX, tMinY, tMaxX, tMaxY, ax, ay, r
            public bool[] Unknown = Array.Empty<bool>();    // a frame this does not model
        }

        static readonly ConditionalWeakTable<KBatchGroupData, Frames> groupFrames = new ConditionalWeakTable<KBatchGroupData, Frames>();

        sealed class BatchBox
        {
            public KAnimBatch Batch;
            public int Id = -1;
            public object DataTex, SymbolTex, OverrideTex;
            public uint DataVersion, SymbolVersion, OverrideVersion;
            public Frames Frames;
            public int FrameCount;
            public float Z;
            public bool Has;
            public Bounds Box;
            // From the symbol and override textures: widen every slot by the envelope at radius R × Scale.
            public bool SymbolsOutside;
            public float Scale = 1f, Radius;
            public bool SymbolsUnknown, OverridesUnknown;
        }

        static readonly ConditionalWeakTable<KAnimBatch, BatchBox> boxes = new ConditionalWeakTable<KAnimBatch, BatchBox>();

        static bool BoxOf(KAnimBatch batch, Material material, float z, out Bounds box)
        {
            box = default;
            if (material == null || material.shader == null || !Shaders.Contains(material.shader.name)) return false;
            var dataTex = batch.dataTex;
            if (dataTex == null || dataTex.texture == null || !batch.isSetup) return false;
            var data = batch.group.data;
            var frames = FramesOf(data);
            var b = boxes.GetValue(batch, k => new BatchBox { Batch = k });
            var symbolTex = batch.symbolInstanceTex;
            var overrideTex = batch.symbolOverrideInfoTex;
            uint dv = dataTex.texture.updateCount;
            uint sv = symbolTex?.texture != null ? symbolTex.texture.updateCount : 0;
            uint ov = overrideTex?.texture != null ? overrideTex.texture.updateCount : 0;
            if (b.SymbolTex != (object)symbolTex || b.SymbolVersion != sv || b.Id != batch.id)
            {
                ReadSymbols(b, symbolTex);
                b.SymbolTex = symbolTex;
                b.SymbolVersion = sv;
            }
            if (b.OverrideTex != (object)overrideTex || b.OverrideVersion != ov || b.Id != batch.id)
            {
                ReadOverrides(b, overrideTex);
                b.OverrideTex = overrideTex;
                b.OverrideVersion = ov;
            }
            if (b.DataTex != (object)dataTex || b.DataVersion != dv || b.Id != batch.id || b.Frames != frames || b.FrameCount != frames.FrameCount || b.Z != z
                || b.SymbolTex != (object)symbolTex || b.SymbolVersion != sv || b.OverrideTex != (object)overrideTex || b.OverrideVersion != ov)
            {
                b.Has = Compute(b, dataTex.GetDataPointer(), batch.group.maxGroupSize, frames, z, out b.Box);
                b.DataTex = dataTex;
                b.DataVersion = dv;
                b.Id = batch.id;
                b.Frames = frames;
                b.FrameCount = frames.FrameCount;
                b.Z = z;
            }
            if (verify && ((batch.id + (int)CullAnimBatches.frames) & 15) == 0) Verify(batch, b, frames, z, material);
            box = b.Box;
            return b.Has;
        }

        static Frames FramesOf(KBatchGroupData data)
        {
            var f = groupFrames.GetValue(data, _ => new Frames());
            var animFrames = data.GetAnimFrames();
            var elements = data.GetAnimFrameElements();
            if (f.FrameCount == animFrames.Count && f.ElementCount == elements.Count && f.SymbolFrameCount == data.symbolFrameInstances.Count) return f;
            Build(f, data, animFrames, elements);
            return f;
        }

        /// The frame table as WriteAnimData writes it: a frame per anim frame, or (a group with no
        /// anim frames) one per symbol frame, with one element of the identity transform.
        static void Build(Frames f, KBatchGroupData data, List<KAnim.Anim.Frame> animFrames, List<KAnim.Anim.FrameElement> elements)
        {
            var symbolFrames = data.symbolFrameInstances;
            int count = animFrames.Count == 0 ? symbolFrames.Count : animFrames.Count;
            f.Box = new float[count * 4];
            f.Envelope = new float[count * 7];
            f.Unknown = new bool[count];
            for (int i = 0; i < count; i++)
            {
                float minX = float.PositiveInfinity, minY = float.PositiveInfinity, maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
                float tMinX = float.PositiveInfinity, tMinY = float.PositiveInfinity, tMaxX = float.NegativeInfinity, tMaxY = float.NegativeInfinity;
                float ax = 0f, ay = 0f, r = 0f;
                bool unknown = false;
                int first, n;
                if (animFrames.Count == 0) { first = i; n = 1; }
                else { first = animFrames[i].firstElementIdx; n = animFrames[i].numElements; }
                for (int e = first; e < first + n; e++)
                {
                    int symbolFrame;
                    Matrix2x3 m;
                    if (animFrames.Count == 0) { symbolFrame = e; m = Matrix2x3.identity; }
                    else
                    {
                        if (e < 0 || e >= elements.Count) { unknown = true; break; }
                        var element = elements[e];
                        if (element.symbol == KGlobalAnimParser.MISSING_SYMBOL) continue; // written as -1: no quad
                        var symbol = data.GetBuildSymbol(data.GetSymbolIndex(element.symbol));
                        if (symbol == null) { unknown = true; break; }
                        symbolFrame = symbol.GetFrameIdx(element.frame);
                        m = element.transform;
                    }
                    if (symbolFrame < 0) continue; // the shader draws no quad
                    if (symbolFrame >= symbolFrames.Count) { unknown = true; break; }
                    var sf = symbolFrames[symbolFrame];
                    if (!Finite(sf.bboxMin.x) || !Finite(sf.bboxMin.y) || !Finite(sf.bboxMax.x) || !Finite(sf.bboxMax.y)
                        || !Finite(m.m00) || !Finite(m.m01) || !Finite(m.m02) || !Finite(m.m10) || !Finite(m.m11) || !Finite(m.m12)) { unknown = true; break; }
                    // The symbol box widened to hold the origin: any scale in [0, 1] stays inside.
                    float bx0 = Math.Min(0f, sf.bboxMin.x), by0 = Math.Min(0f, sf.bboxMin.y), bx1 = Math.Max(0f, sf.bboxMax.x), by1 = Math.Max(0f, sf.bboxMax.y);
                    Through(m, bx0, by0, bx1, by1, ref minX, ref minY, ref maxX, ref maxY);
                    tMinX = Math.Min(tMinX, m.m02); tMaxX = Math.Max(tMaxX, m.m02);
                    tMinY = Math.Min(tMinY, m.m12); tMaxY = Math.Max(tMaxY, m.m12);
                    ax = Math.Max(ax, Math.Abs(m.m00) + Math.Abs(m.m01));
                    ay = Math.Max(ay, Math.Abs(m.m10) + Math.Abs(m.m11));
                    r = Math.Max(r, Math.Max(Math.Max(Math.Abs(sf.bboxMin.x), Math.Abs(sf.bboxMin.y)), Math.Max(Math.Abs(sf.bboxMax.x), Math.Abs(sf.bboxMax.y))));
                }
                f.Unknown[i] = unknown;
                f.Box[i * 4] = minX; f.Box[i * 4 + 1] = minY; f.Box[i * 4 + 2] = maxX; f.Box[i * 4 + 3] = maxY;
                f.Envelope[i * 7] = tMinX; f.Envelope[i * 7 + 1] = tMinY; f.Envelope[i * 7 + 2] = tMaxX; f.Envelope[i * 7 + 3] = tMaxY;
                f.Envelope[i * 7 + 4] = ax; f.Envelope[i * 7 + 5] = ay; f.Envelope[i * 7 + 6] = r;
            }
            f.FrameCount = animFrames.Count;
            f.ElementCount = elements.Count;
            f.SymbolFrameCount = symbolFrames.Count;
        }

        static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        /// The box (x0, y0)–(x1, y1) through m, as a box.
        static void Through(in Matrix2x3 m, float x0, float y0, float x1, float y1, ref float minX, ref float minY, ref float maxX, ref float maxY)
        {
            float cx = (x0 + x1) * 0.5f, cy = (y0 + y1) * 0.5f, ex = (x1 - x0) * 0.5f, ey = (y1 - y0) * 0.5f;
            float px = m.m00 * cx + m.m01 * cy + m.m02, py = m.m10 * cx + m.m11 * cy + m.m12;
            float qx = Math.Abs(m.m00) * ex + Math.Abs(m.m01) * ey, qy = Math.Abs(m.m10) * ex + Math.Abs(m.m11) * ey;
            minX = Math.Min(minX, px - qx); maxX = Math.Max(maxX, px + qx);
            minY = Math.Min(minY, py - qy); maxY = Math.Max(maxY, py + qy);
        }

        /// The symbol texture: the largest absolute scale of a visible symbol, and whether any is
        /// outside [0, 1] (the frame boxes hold those in it).
        static unsafe void ReadSymbols(BatchBox b, KAnimBatchGroup.KAnimBatchTextureCache.Entry tex)
        {
            b.SymbolsUnknown = false;
            float largest = 0f;
            bool outside = false;
            if (tex != null && tex.texture != null)
            {
                var bytes = tex.GetDataPointer();
                byte* p = (byte*)NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(bytes);
                int records = bytes.Length / SymbolBytes;
                for (int i = 0; i < records; i++)
                {
                    float* r = (float*)(p + i * SymbolBytes);
                    if (!(0.5f < r[0])) continue;
                    float s = r[1];
                    if (!Finite(s)) { b.SymbolsUnknown = true; break; }
                    if (s < 0f || s > 1f) outside = true;
                    largest = Math.Max(largest, Math.Abs(s));
                }
            }
            b.Scale = outside ? Math.Max(1f, largest) : 1f;
            b.SymbolsOutside = outside;
        }

        /// The override texture: the largest coordinate of an override's box, where any is on
        /// (the shader's SUPPORTS_SYMBOL_OVERRIDING is set when the batch has the texture).
        static unsafe void ReadOverrides(BatchBox b, KAnimBatchGroup.KAnimBatchTextureCache.Entry tex)
        {
            b.OverridesUnknown = false;
            float radius = 0f;
            if (tex != null && tex.texture != null)
            {
                var bytes = tex.GetDataPointer();
                byte* p = (byte*)NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(bytes);
                int records = bytes.Length / OverrideBytes;
                for (int i = 0; i < records; i++)
                {
                    float* r = (float*)(p + i * OverrideBytes);
                    if (!(0f < r[1])) continue;
                    float m = Math.Max(Math.Max(Math.Abs(r[4]), Math.Abs(r[5])), Math.Max(Math.Abs(r[6]), Math.Abs(r[7])));
                    if (!Finite(m)) { b.OverridesUnknown = true; break; }
                    radius = Math.Max(radius, m);
                }
            }
            b.Radius = radius;
        }

        /// The union of the slots' boxes (false: one the shader may draw that this does not model).
        static unsafe bool Compute(BatchBox b, NativeArray<byte> bytes, int instances, Frames frames, float z, out Bounds box)
        {
            box = default;
            if (b.SymbolsUnknown || b.OverridesUnknown) return false;
            byte* p = (byte*)NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(bytes);
            // The group's mesh has quads for this many instances (KAnimBatchGroup.BuildMesh).
            int slots = Math.Min(bytes.Length / InstanceBytes, instances);
            int frameCount = frames.Unknown.Length;
            bool widen = b.SymbolsOutside || b.Radius > 0f;
            float radius = b.Scale * Math.Max(b.Radius, 0f);
            float minX = float.PositiveInfinity, minY = float.PositiveInfinity, maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
            for (int slot = 0; slot < slots; slot++)
            {
                var d = *(KBatchedAnimInstanceData.AnimInstanceData*)(p + slot * InstanceBytes);
                if ((*(uint*)(p + slot * InstanceBytes + 8) & 1u) == 0) continue;
                int frame = (int)d.curAnimFrameIndex, first = (int)d.currentAnimFirstFrameIdx;
                if (!(frame >= 0 && frame >= first)) continue;
                if (frame >= frameCount || frames.Unknown[frame]) return false;
                float x0 = frames.Box[frame * 4], y0 = frames.Box[frame * 4 + 1], x1 = frames.Box[frame * 4 + 2], y1 = frames.Box[frame * 4 + 3];
                if (widen)
                {
                    // Any box of radius R (an override's, or a symbol scaled past [0, 1]) through any
                    // of the frame's element transforms.
                    int e = frame * 7;
                    float r = Math.Max(radius, b.Scale * frames.Envelope[e + 6]);
                    if (frames.Envelope[e] <= frames.Envelope[e + 2])
                    {
                        x0 = Math.Min(x0, frames.Envelope[e] - frames.Envelope[e + 4] * r);
                        y0 = Math.Min(y0, frames.Envelope[e + 1] - frames.Envelope[e + 5] * r);
                        x1 = Math.Max(x1, frames.Envelope[e + 2] + frames.Envelope[e + 4] * r);
                        y1 = Math.Max(y1, frames.Envelope[e + 3] + frames.Envelope[e + 5] * r);
                    }
                }
                if (!(x0 <= x1)) continue; // no quad
                var m = d.transformMatrix;
                if (!Finite(m.m00) || !Finite(m.m01) || !Finite(m.m02) || !Finite(m.m10) || !Finite(m.m11) || !Finite(m.m12)) return false;
                Through(m, x0, y0, x1, y1, ref minX, ref minY, ref maxX, ref maxY);
            }
            if (!(minX <= maxX))
            {
                // Nothing drawn: an empty box no view meets.
                box = new Bounds(new Vector3(-1e7f, -1e7f, z), Vector3.zero);
                return true;
            }
            if (!Finite(minX) || !Finite(maxX) || !Finite(minY) || !Finite(maxY)) return false;
            box = new Bounds(new Vector3((minX + maxX) * 0.5f, (minY + maxY) * 0.5f, z), new Vector3(maxX - minX + 2f * Margin, maxY - minY + 2f * Margin, 2e9f));
            return true;
        }

        // ----- Verify -----

        /// The box again from nothing cached, and every quad the shader places, which must lie
        /// inside it.
        static unsafe void Verify(KAnimBatch batch, BatchBox b, Frames frames, float z, Material material)
        {
            Checked++;
            var fresh = new BatchBox { Batch = batch };
            var data = batch.group.data;
            var freshFrames = new Frames();
            Build(freshFrames, data, data.GetAnimFrames(), data.GetAnimFrameElements());
            ReadSymbols(fresh, batch.symbolInstanceTex);
            ReadOverrides(fresh, batch.symbolOverrideInfoTex);
            bool has = Compute(fresh, batch.dataTex.GetDataPointer(), batch.group.maxGroupSize, freshFrames, z, out var box);
            if (has != b.Has || has && (box.center != b.Box.center || box.size != b.Box.size))
            {
                Stale++;
                if (Stale <= 20) global::Debug.Log($"{Name}: verify: batch {batch.id}'s box {b.Has} {b.Box} differs from a fresh one {has} {box} ({Stale})");
            }
            if (!b.Has) return;
            // The shader, quad by quad.
            var bytes = batch.dataTex.GetDataPointer();
            byte* p = (byte*)NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(bytes);
            int slots = Math.Min(bytes.Length / InstanceBytes, batch.group.maxGroupSize);
            var animFrames = data.GetAnimFrames();
            var elements = data.GetAnimFrameElements();
            var symbolFrames = data.symbolFrameInstances;
            int symbolsPerBuild = data.maxSymbolsPerBuild;
            int overridesPerBuild = material.HasProperty(KAnimBatchGroup.ShaderProperty_SYMBOL_OVERRIDES_PER_BUILD) ? (int)material.GetFloat(KAnimBatchGroup.ShaderProperty_SYMBOL_OVERRIDES_PER_BUILD) : symbolFrames.Count;
            var symbolBytes = batch.symbolInstanceTex != null ? batch.symbolInstanceTex.GetDataPointer() : default;
            var overrideBytes = batch.symbolOverrideInfoTex != null ? batch.symbolOverrideInfoTex.GetDataPointer() : default;
            float bx0 = b.Box.min.x, by0 = b.Box.min.y, bx1 = b.Box.max.x, by1 = b.Box.max.y;
            for (int slot = 0; slot < slots; slot++)
            {
                var d = *(KBatchedAnimInstanceData.AnimInstanceData*)(p + slot * InstanceBytes);
                if ((*(uint*)(p + slot * InstanceBytes + 8) & 1u) == 0) continue;
                int frame = (int)d.curAnimFrameIndex, first = (int)d.currentAnimFirstFrameIdx;
                if (!(frame >= 0 && frame >= first)) continue;
                int firstElement, n;
                if (animFrames.Count == 0) { firstElement = frame; n = 1; }
                else { firstElement = animFrames[frame].firstElementIdx; n = animFrames[frame].numElements; }
                for (int e = firstElement; e < firstElement + n && e - firstElement < data.maxVisibleSymbols; e++)
                {
                    int symbolFrame;
                    Matrix2x3 em;
                    if (animFrames.Count == 0) { symbolFrame = e; em = Matrix2x3.identity; }
                    else
                    {
                        var element = elements[e];
                        if (element.symbol == KGlobalAnimParser.MISSING_SYMBOL) continue;
                        symbolFrame = data.GetBuildSymbol(data.GetSymbolIndex(element.symbol)).GetFrameIdx(element.frame);
                        em = element.transform;
                    }
                    if (symbolFrame < 0) continue;
                    var sf = symbolFrames[symbolFrame];
                    var symbol = data.GetBuildSymbol(sf.symbolIdx);
                    int symbolIndex = symbol != null ? (int)(float)symbol.symbolIndexInSourceBuild : 0;
                    int atlas = sf.buildImageIdx;
                    Vector2 min = sf.bboxMin, max = sf.bboxMax;
                    if (batch.symbolOverrideInfoTex != null)
                    {
                        int at = (slot * overridesPerBuild + symbolFrame) * OverrideBytes;
                        if (at + OverrideBytes <= overrideBytes.Length)
                        {
                            float* o = (float*)((byte*)NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(overrideBytes) + at);
                            if (0f < o[1]) { atlas = (int)o[0]; min = new Vector2(o[4], o[5]); max = new Vector2(o[6], o[7]); }
                        }
                    }
                    float scale = 1f;
                    int sAt = (slot * symbolsPerBuild + symbolIndex) * SymbolBytes;
                    if (batch.symbolInstanceTex != null && sAt + SymbolBytes <= symbolBytes.Length)
                    {
                        float* s = (float*)((byte*)NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(symbolBytes) + sAt);
                        if (!(0.5f < s[0])) continue;
                        scale = s[1];
                    }
                    if (atlas < 0) continue;
                    var m = d.transformMatrix;
                    for (int corner = 0; corner < 4; corner++)
                    {
                        float cx = ((corner & 1) == 0 ? min.x : max.x) * scale, cy = ((corner & 2) == 0 ? min.y : max.y) * scale;
                        float ex = em.m00 * cx + em.m01 * cy + em.m02, ey = em.m10 * cx + em.m11 * cy + em.m12;
                        float wx = m.m00 * ex + m.m01 * ey + m.m02, wy = m.m10 * ex + m.m11 * ey + m.m12;
                        Quads++;
                        if (!(wx >= bx0 && wx <= bx1 && wy >= by0 && wy <= by1))
                        {
                            Outside++;
                            if (Outside <= 20) global::Debug.Log($"{Name}: verify: wrong: batch {batch.id} slot {slot} frame {frame} corner ({wx}, {wy}) outside its box {b.Box} ({Outside})");
                        }
                    }
                }
            }
        }
    }
}
