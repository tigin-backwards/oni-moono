using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Brutal.OpenGlApi;
using OniMoono.Engine.Rendering;
using UnityEngine;
using N = Brutal.OpenGlApi.OpenGl.Native;
using static OniMoono.Desktop.Gl.GlConst;

namespace OniMoono.Desktop.Gl
{
    /// Where a uniform's value comes from.
    internal enum UniformSource
    {
        Property,
        TextureScaleOffset,
        TextureTexelSize,
        TextureHdr,
        ObjectToWorld, WorldToObject, MatrixV, MatrixInvV, MatrixP, MatrixVP, MatrixInvVP, MatrixMVP, CameraProjection, CameraInvProjection,
        CameraToWorld, WorldToCamera,
        Time, SinTime, CosTime, DeltaTime, ScreenParams, ProjectionParams, ZBufferParams, OrthoParams, WorldSpaceCameraPos, WorldTransformParams,
        /// Vulkan, GLCore programs compiled to SPIR-V: the factor their vertex epilogue turns
        /// OpenGL's clip-space y by (VkGlsl.ClipYUniform).
        ClipY,
        /// `oni_ScreenTile`, a tiled capture's window (CameraConstants.ScreenTile; CaptureTiles).
        ScreenTile,
    }

    internal sealed class UniformBinding
    {
        public string Name;
        public int Location = -1;
        public uint Type;
        /// Array length in GLSL elements (vec4 elements for HLSLcc matrices).
        public int Size;
        public bool IsMatrix;
        public UniformSource Source;
        public int PropertyId;
        /// TextureScaleOffset: the id of the texture's "<name>_ST" property, found on first use.
        public int ScaleOffsetId = int.MinValue;
        // Members of uniform blocks.
        public int Block = -1;
        public int Offset;
        public int ArrayStride;
        /// A GLCore program compiled for Vulkan (VkGlsl): the projection and _ProjectionParams
        /// as OpenGL gives them, its vertex epilogue mapping OpenGL's clip space onto the target.
        public bool OpenGlClip;
        /// The program runs with Direct3D's render-texture convention (Direct3DClip).
        public bool Direct3DClip;
        /// The program places its vertices in the whole of a tiled capture and moves them into
        /// the window itself (CaptureTiles.Positions).
        public bool WholeCapture;
    }

    internal sealed class SamplerBinding
    {
        public int Location;
        public int Unit;
        public uint Target;
        public int PropertyId;
    }

    internal sealed class DeviceProgram
    {
        public uint Id;
        public int[] Attributes = new int[(int)Channel.Count];
        public readonly List<UniformBinding> Uniforms = new();
        public readonly List<SamplerBinding> Samplers = new();
        public int[] BlockSizes = Array.Empty<int>();
        /// Floats of the default-block uniforms' values, recorded per draw in uniform order.
        public int LooseLength;
        /// Bytes of the uniform blocks recorded per draw, one after another (each at least 16).
        public int BlocksLength;
        /// Programs with the same attribute locations share a layout id (vertex arrays are
        /// built per mesh and layout).
        public int LayoutId;
        /// The values last given to each default-block uniform (indexed like Uniforms): a
        /// program keeps its uniform state, so an unchanged value is not sent again.
        public float[][] Sent;
        /// The bindless handle each sampler was last given (GlBindless).
        public ulong[] SamplerHandles;
        /// The Vulkan device's program (null on OpenGL; Id is then not a GL name).
        public Vulkan.VkProgram Vk;
        /// The Direct3D 11 device's program (null on the other devices).
        public D3d11.D3d11Shaders D3d;
        /// The Metal device's program (null on the other devices).
        public Metal.MetalShaders Mtl;
        /// The draw buffers the fragment stage writes, one bit per output location (all when
        /// its source declares none by location); GlStateCache.Outputs masks the others.
        public uint Outputs = ~0u;
        /// Where each uniform's values go (GlUniforms.LayoutOf), made on the first record.
        public UniformLayout Layout;
    }

    /// Where a program's uniforms are recorded, by uniform index: the number of floats each
    /// resolves (GlUniforms.Length), its first float in the default-block values or the start
    /// of its block in the block bytes, and whether every draw resolves it (its value does not
    /// come from properties). What it was made from: the uniforms' count and the block sizes.
    internal sealed class UniformLayout
    {
        public int Count;
        public int[] BlockSizes;
        public int[] Lengths;
        public int[] Starts;
        public bool[] PerDraw;
    }

    /// What a material and the global properties give one program: its default-block values
    /// and uniform-block bytes, and its samplers' textures, as of the versions they were
    /// resolved at (main thread).
    internal sealed class MaterialValues
    {
        /// Written last when the values are resolved again (with release semantics), so a
        /// thread that reads them current (with acquire semantics) sees the values too.
        public int MaterialVersion = -1, GlobalsVersion = -1;
        public readonly float[] Loose;
        public readonly byte[] Blocks;
        public readonly TextureBinding[] Textures;
        public readonly bool[] Found;
        /// Each found texture is the global's (not the material's).
        public readonly bool[] Global;
        /// The pass states resolved from the same values, one entry per pass the values were
        /// drawn with (ResolvedState.Of): an array replaced whole when a pass is added, so that
        /// threads recording a queue read it whole.
        public ResolvedFor[] Resolved = [];

        public MaterialValues(DeviceProgram p)
        {
            Loose = new float[p.LooseLength];
            Blocks = new byte[p.BlocksLength];
            Textures = new TextureBinding[p.Samplers.Count];
            Found = new bool[p.Samplers.Count];
            Global = new bool[p.Samplers.Count];
        }
    }

    /// A shader's compiled programs by variant blob index.
    internal sealed unsafe class DeviceProgramSet
    {
        public readonly Dictionary<int, DeviceProgram> Programs = new();

        public void Delete()
        {
            foreach (var p in Programs.Values)
                if (p.Id != 0)
                {
                    GlBindings.ForgetProgram(p.Id);
                    N.glDeleteProgram(new GlProgram(p.Id));
                }
            Programs.Clear();
        }
    }

    /// Compiles Unity's GLSL variants and binds their inputs by name, as the program text
    /// declares them (HLSLcc names: `hlslcc_mtx4x4X` for matrix X as four column vectors,
    /// `in_POSITION0`… for vertex inputs).
    internal static unsafe class GlPrograms
    {
        static readonly string[] attributeNames =
        [
            "in_POSITION0", "in_NORMAL0", "in_TANGENT0", "in_COLOR0",
            "in_TEXCOORD0", "in_TEXCOORD1", "in_TEXCOORD2", "in_TEXCOORD3", "in_TEXCOORD4", "in_TEXCOORD5", "in_TEXCOORD6", "in_TEXCOORD7",
        ];

        /// The shader's program for a variant blob, built on first use and kept in the shader's
        /// Gpu slot.
        public static DeviceProgram Get(ShaderNative shader, int blobIndex)
        {
            if (shader.Gpu is not DeviceProgramSet set)
            {
                set = new DeviceProgramSet();
                shader.Gpu = set;
                GraphicsDevice.Adopt(shader, set);
            }
            if (set.Programs.TryGetValue(blobIndex, out var p)) return p;
            // Built by the warm-up and not yet published (GlWarmup), or built now.
            if (!GlWarmup.Take(shader, blobIndex, out p))
            {
                p = BuildVariant(shader, blobIndex);
                GlWarmup.NoteBuilt(shader, blobIndex, LastBuild);
            }
            set.Programs[blobIndex] = p;
            return p;
        }

        /// Where the last BuildVariant's time went (GL thread).
        internal static ProgramBuildSplit LastBuild;

        /// GL thread: a variant's program, not added to its shader's set (Get, GlWarmup).
        internal static DeviceProgram BuildVariant(ShaderNative shader, int blobIndex)
        {
            long cpuStart = ThreadCpuTime.Now;
            long buildStart = System.Diagnostics.Stopwatch.GetTimestamp();
            LastBuild = default;
            var variant = shader.Programs.Variant(blobIndex);
            LastBuild.Prepare = System.Diagnostics.Stopwatch.GetTimestamp() - buildStart;
            var p = Build(shader, variant);
            long total = System.Diagnostics.Stopwatch.GetTimestamp() - buildStart;
            LastBuild.Total = total;
            long cpu = ThreadCpuTime.Now;
            LastBuild.Cpu = cpuStart < 0 || cpu < 0 ? -1 : cpu - cpuStart;
            System.Threading.Interlocked.Add(ref OniMoono.Engine.StartupStats.ProgramTicks, total);
            System.Threading.Interlocked.Increment(ref OniMoono.Engine.StartupStats.Programs);
            return p;
        }

        /// GL thread: a program that no set holds (DeviceProgramSet.Delete's, for one).
        internal static void Delete(DeviceProgram p)
        {
            if (p.Id == 0) return;
            GlBindings.ForgetProgram(p.Id);
            N.glDeleteProgram(new GlProgram(p.Id));
            p.Id = 0;
        }

        /// GLSL 1.50 needs extensions for the explicit uniform locations and block bindings
        /// Unity's program text uses (UNITY_LOCATION / UNITY_BINDING).
        static string Prepare(string section)
        {
            int versionEnd = section.IndexOf('\n') + 1;
            var extensions = "";
            if (section.Contains("UNITY_LOCATION(", StringComparison.Ordinal)) extensions += "#extension GL_ARB_explicit_uniform_location : require\n";
            if (section.Contains("UNITY_BINDING(", StringComparison.Ordinal)) extensions += "#extension GL_ARB_shading_language_420pack : require\n";
            var body = section[versionEnd..];
            if (GlBindless.Enabled)
            {
                body = GlBindless.Prepare(body, out var bindless);
                extensions += bindless;
            }
            return section[..versionEnd] + extensions + body;
        }

        /// Extensions the context offers (GL_EXTENSIONS).
        public static HashSet<string> Extensions = new(StringComparer.Ordinal);

        /// A variant is supported when every extension its stages require is available (VR
        /// multiview variants need GL_OVR_multiview2, for instance).
        public static bool Supported(ShaderVariant variant)
        {
            foreach (var source in new[] { variant.VertexSource, variant.FragmentSource, variant.GeometrySource })
            {
                if (source == null) continue;
                foreach (var line in source.Split('\n'))
                {
                    var t = line.Trim();
                    if (!t.StartsWith("#extension ", StringComparison.Ordinal) || !t.EndsWith(": require", StringComparison.Ordinal)) continue;
                    var name = t["#extension ".Length..t.IndexOf(':')].Trim();
                    if (!Extensions.Contains(name)) return false;
                }
            }
            return true;
        }

        static readonly System.Text.RegularExpressions.Regex outputLocation =
            new(@"layout\s*\(\s*location\s*=\s*(\d+)\s*\)\s*out\s", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// The output locations a fragment source declares, one bit each; all of them when it
        /// declares none by location (gl_FragData, or an output without a layout).
        internal static uint OutputLocations(string fragmentSource)
        {
            uint mask = 0;
            foreach (System.Text.RegularExpressions.Match m in outputLocation.Matches(fragmentSource ?? ""))
                if (int.TryParse(m.Groups[1].Value, out int location) && location < 32) mask |= 1u << location;
            return mask == 0 ? ~0u : mask;
        }

        static DeviceProgram Build(ShaderNative shader, ShaderVariant variant)
        {
            var program = new DeviceProgram();
            if (!Supported(variant)) return program;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            bool direct3D = Direct3DClip.Applies(shader.ShaderName);
            var vertexSource = direct3D ? Direct3DClip.Vertex(variant.VertexSource) : variant.VertexSource;
            var fragmentSource = AnimationLight.Applies(shader.ShaderName) ? AnimationLight.Fragment(shader.ShaderName, variant.FragmentSource) : variant.FragmentSource;
            fragmentSource = HumanAtlases.Fragment(shader.ShaderName, variant.VertexSource, fragmentSource);
            bool wholeCapture = CaptureTiles.Apply(shader.ShaderName, ref vertexSource, ref fragmentSource);
            vertexSource = Prepare(vertexSource);
            fragmentSource = Prepare(fragmentSource);
            var geometrySource = variant.GeometrySource != null ? Prepare(variant.GeometrySource) : null;
            program.Outputs = OutputLocations(variant.FragmentSource);
            long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
            LastBuild.Prepare += t1 - t0;
            uint vs = GlApi.CompileShader(VertexShader, vertexSource, out var vlog);
            long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
            LastBuild.Vertex = t2 - t1;
            uint fs = GlApi.CompileShader(FragmentShader, fragmentSource, out var flog);
            long t3 = System.Diagnostics.Stopwatch.GetTimestamp();
            LastBuild.Fragment = t3 - t2;
            uint gs = 0;
            string glog = "";
            if (geometrySource != null)
            {
                gs = GlApi.CompileShader(GeometryShader, geometrySource, out glog);
                long compiled = System.Diagnostics.Stopwatch.GetTimestamp();
                LastBuild.Geometry = compiled - t3;
                t3 = compiled;
            }
            if (vs == 0 || fs == 0 || (variant.GeometrySource != null && gs == 0))
            {
                Debug.LogError($"Shader '{shader.ShaderName}' variant {variant.BlobIndex} [{string.Join(" ", variant.Keywords)}] failed to compile:\n{vlog}\n{flog}\n{glog}");
                foreach (var id in new[] { vs, fs, gs })
                    if (id != 0) N.glDeleteShader(new GlShader(id));
                return program;
            }
            program.Id = GlApi.LinkProgram(vs, fs, gs, out var llog);
            long t4 = System.Diagnostics.Stopwatch.GetTimestamp();
            LastBuild.LinkStatus = GlApi.LinkStatusTicks;
            LastBuild.Link = t4 - t3 - GlApi.LinkStatusTicks;
            foreach (var id in new[] { vs, fs, gs })
                if (id != 0) N.glDeleteShader(new GlShader(id));
            if (program.Id == 0)
            {
                Debug.LogError($"Shader '{shader.ShaderName}' variant {variant.BlobIndex} failed to link:\n{llog}");
                return program;
            }
            for (int i = 0; i < attributeNames.Length; i++) program.Attributes[i] = GlApi.AttribLocation(program.Id, attributeNames[i]);
            var layout = string.Join(",", program.Attributes);
            if (!layouts.TryGetValue(layout, out program.LayoutId)) layouts[layout] = program.LayoutId = layouts.Count;
            Reflect(program);
            LastBuild.Reflect = System.Diagnostics.Stopwatch.GetTimestamp() - t4;
            foreach (var u in program.Uniforms)
            {
                u.Direct3DClip = direct3D;
                u.WholeCapture = wholeCapture;
                if (u.Block < 0) program.LooseLength += GlUniforms.Length(u);
            }
            foreach (var size in program.BlockSizes) program.BlocksLength += Math.Max(size, 16);
            return program;
        }

        static readonly Dictionary<string, int> layouts = new();

        static readonly HashSet<string> unsupportedSamplers = new();

        static void Reflect(DeviceProgram p)
        {
            GlBindings.UseProgram(p.Id);
            int blocks = GlApi.GetProgram(p.Id, ActiveUniformBlocks);
            p.BlockSizes = new int[blocks];
            for (uint b = 0; b < blocks; b++)
            {
                p.BlockSizes[b] = GlApi.UniformBlockParameter(p.Id, b, UniformBlockDataSize);
                N.glUniformBlockBinding(new GlProgram(p.Id), b, b);
            }
            int count = GlApi.GetProgram(p.Id, ActiveUniforms);
            int unit = 0;
            for (uint i = 0; i < count; i++)
            {
                var (rawName, type, size) = GlApi.ActiveUniform(p.Id, i);
                var name = rawName.EndsWith("[0]", StringComparison.Ordinal) ? rawName[..^3] : rawName;
                if (IsSampler(type))
                {
                    // This device has no textures of the other targets (multisample, cube array,
                    // 1D, rectangle, buffer). Such a sampler gets its own unit, where nothing is
                    // bound to its target (bindless: no handle is set, so it reads its unit), and
                    // reads texture object 0, which is not complete: a lookup returns (0, 0, 0, 1)
                    // (OpenGL 4.6 section 11.1.3.5), a texel fetch (all a multisample sampler
                    // does) is undefined without robust access (section 11.1.3.2). Reported once
                    // a name.
                    uint target = SamplerTarget(type);
                    if (!HasTextures(target) && unsupportedSamplers.Add(name))
                        OniMoono.Engine.EngineLog.Engine($"shader sampler '{name}' (type 0x{type:X}) reads a kind of texture this device has none of; nothing is bound to it");
                    int location = GlApi.UniformLocation(p.Id, rawName);
                    var s = new SamplerBinding { Location = location, Unit = unit++, Target = target, PropertyId = ShaderPropertyIds.Get(name) };
                    if (!GlBindless.Enabled) N.glUniform1i(location, s.Unit);
                    p.Samplers.Add(s);
                    continue;
                }
                var u = new UniformBinding { Name = name, Type = type, Size = size };
                u.Block = GlApi.ActiveUniformParameter(p.Id, i, UniformBlockIndex);
                if (u.Block >= 0)
                {
                    u.Offset = GlApi.ActiveUniformParameter(p.Id, i, UniformOffset);
                    u.ArrayStride = GlApi.ActiveUniformParameter(p.Id, i, UniformArrayStride);
                }
                else u.Location = GlApi.UniformLocation(p.Id, rawName);
                Classify(u, name);
                p.Uniforms.Add(u);
            }
        }

        internal static void Classify(UniformBinding u, string name)
        {
            const string matrixPrefix = "hlslcc_mtx4x4";
            if (name.StartsWith(matrixPrefix, StringComparison.Ordinal))
            {
                u.IsMatrix = true;
                name = name[matrixPrefix.Length..];
            }
            u.Source = name switch
            {
                "unity_ObjectToWorld" => UniformSource.ObjectToWorld,
                "unity_WorldToObject" => UniformSource.WorldToObject,
                "unity_MatrixV" => UniformSource.MatrixV,
                "unity_MatrixInvV" => UniformSource.MatrixInvV,
                "glstate_matrix_projection" => UniformSource.MatrixP,
                "unity_MatrixVP" => UniformSource.MatrixVP,
                "unity_MatrixInvVP" => UniformSource.MatrixInvVP,
                "glstate_matrix_mvp" or "unity_MatrixMVP" => UniformSource.MatrixMVP,
                "unity_CameraProjection" => UniformSource.CameraProjection,
                "unity_CameraInvProjection" => UniformSource.CameraInvProjection,
                "unity_CameraToWorld" => UniformSource.CameraToWorld,
                "unity_WorldToCamera" => UniformSource.WorldToCamera,
                "_Time" => UniformSource.Time,
                "_SinTime" => UniformSource.SinTime,
                "_CosTime" => UniformSource.CosTime,
                "unity_DeltaTime" => UniformSource.DeltaTime,
                "_ScreenParams" => UniformSource.ScreenParams,
                "_ProjectionParams" => UniformSource.ProjectionParams,
                "_ZBufferParams" => UniformSource.ZBufferParams,
                "unity_OrthoParams" => UniformSource.OrthoParams,
                "_WorldSpaceCameraPos" => UniformSource.WorldSpaceCameraPos,
                "unity_WorldTransformParams" => UniformSource.WorldTransformParams,
                "oni_ClipY" => UniformSource.ClipY,
                CaptureTiles.Uniform => UniformSource.ScreenTile,
                _ => UniformSource.Property,
            };
            if (u.Source != UniformSource.Property) return;
            // Texture-derived vectors: X_ST, X_TexelSize, X_HDR (an explicit X_ST property wins).
            if (name.EndsWith("_ST", StringComparison.Ordinal)) { u.Source = UniformSource.TextureScaleOffset; u.PropertyId = ShaderPropertyIds.Get(name[..^3]); }
            else if (name.EndsWith("_TexelSize", StringComparison.Ordinal)) { u.Source = UniformSource.TextureTexelSize; u.PropertyId = ShaderPropertyIds.Get(name[..^10]); }
            else if (name.EndsWith("_HDR", StringComparison.Ordinal)) { u.Source = UniformSource.TextureHdr; u.PropertyId = ShaderPropertyIds.Get(name[..^4]); }
            else u.PropertyId = ShaderPropertyIds.Get(name);
            u.Name = name;
        }

        /// Every sampler type of GLSL 4.50 (section 4.1.7), as its GL type token (OpenGL 4.6,
        /// table 7.3): float, int and uint samplers of each dimensionality, and the shadow ones.
        /// A sampler missed here became a loose uniform, left pointing at unit 0 alongside a
        /// sampler of another type, which makes the draw INVALID_OPERATION (section 7.11).
        internal static bool IsSampler(uint type) => SamplerTarget(type) != 0;

        /// The texture target a sampler type reads (0: not a sampler type).
        /// Shadow samplers read the same textures as the others, and none has a compare mode:
        /// depth-only render textures (the Depth and Shadowmap formats) are DEPTH_COMPONENT32F
        /// with TEXTURE_COMPARE_MODE left at NONE, and the default textures are RGBA8. A lookup
        /// through a shadow sampler is undefined for both, a depth texture whose compare mode is
        /// NONE and a texture that has no depth format (OpenGL 4.6 section 11.1.3.5). No program
        /// the engine selects has one: the shipped shaders declare them only in the
        /// shadow-receiving variants of Standard, Legacy Shaders/Diffuse and Particles/Standard
        /// Surface (SHADOWS_SCREEN, SHADOWS_DEPTH, SHADOWS_CUBE), and the engine renders no
        /// real-time shadows and sets no SHADOWS_* keyword. Sampling a Shadowmap render texture
        /// that way (Unity: a format "the GPU can automatically do shadowmap comparisons for")
        /// would need COMPARE_REF_TO_TEXTURE on the texture, or on the bindless sampler object.
        internal static uint SamplerTarget(uint type) => type switch
        {
            Sampler2D or Sampler2DShadow or IntSampler2D or UnsignedIntSampler2D => TexTarget2D,
            Sampler3D or IntSampler3D or UnsignedIntSampler3D => TexTarget3D,
            SamplerCube or SamplerCubeShadow or IntSamplerCube or UnsignedIntSamplerCube => TexTargetCubeMap,
            Sampler2DArray or Sampler2DArrayShadow or IntSampler2DArray or UnsignedIntSampler2DArray => TexTarget2DArray,
            Sampler1D or Sampler1DShadow or IntSampler1D or UnsignedIntSampler1D => TexTarget1D,
            Sampler1DArray or Sampler1DArrayShadow or IntSampler1DArray or UnsignedIntSampler1DArray => TexTarget1DArray,
            Sampler2DRect or Sampler2DRectShadow or IntSampler2DRect or UnsignedIntSampler2DRect => TexTargetRectangle,
            SamplerBuffer or IntSamplerBuffer or UnsignedIntSamplerBuffer => TexTargetBuffer,
            SamplerCubeMapArray or SamplerCubeMapArrayShadow or IntSamplerCubeMapArray or UnsignedIntSamplerCubeMapArray => TexTargetCubeMapArray,
            Sampler2DMultisample or IntSampler2DMultisample or UnsignedIntSampler2DMultisample => TexTarget2DMultisample,
            Sampler2DMultisampleArray or IntSampler2DMultisampleArray or UnsignedIntSampler2DMultisampleArray => TexTarget2DMultisampleArray,
            _ => 0,
        };

        /// Targets a texture or a default texture of the device can have: 2D, 2D array, 3D, cube.
        internal static bool HasTextures(uint target) => target is TexTarget2D or TexTarget2DArray or TexTarget3D or TexTargetCubeMap;
    }

    /// The conventions a device's programs were compiled for, which the built-in values follow.
    /// OpenGL (default): Unity's GLCore conventions. Vulkan: Unity's Vulkan programs, compiled
    /// with UNITY_REVERSED_Z and UNITY_UV_STARTS_AT_TOP: the projection maps depth to [1, 0]
    /// (near to far), and when the target is a render texture (Flipped) it is turned upside down,
    /// which the programs' own vertex epilogue (gl_Position.y negated) undoes, so a render
    /// texture's rows are stored as OpenGL's are. Unity's manual, "Platform-specific rendering
    /// differences", documents both (reversed Z on Vulkan; rendering into render textures
    /// flipped, _ProjectionParams.x -1); the epilogue was read from the shipped SPIR-V.
    internal readonly record struct RenderConventions(bool Vulkan, bool Flipped)
    {
        /// The projection the programs read as UNITY_MATRIX_P (GL.GetGPUProjectionMatrix's
        /// role): OpenGL's as given; for Vulkan, depth reversed and, into a render texture, y
        /// negated.
        public Matrix4x4 GpuProjection(Matrix4x4 p)
        {
            if (!Vulkan) return p;
            for (int c = 0; c < 4; c++)
            {
                p[2, c] = 0.5f * p[3, c] - 0.5f * p[2, c];
                if (Flipped) p[1, c] = -p[1, c];
            }
            return p;
        }
    }

    /// Programs drawn as Unity's Direct3D 11 player draws them, which the original on Windows
    /// is: the few whose output depends on the projection Direct3D turns over into a render
    /// texture, in a way the program does not undo. Unity's Direct3D projection into a render
    /// texture has y negated (`_ProjectionParams.x` -1), so that the texture's rows come out in
    /// OpenGL's order; a program that takes texture coordinates from its clip-space position
    /// reads them turned over. `Klei/Stars` (the space and nebula background, drawn into the
    /// base camera's render texture) takes its layers' coordinates from clip y, so on
    /// Direct3D they sit mirrored about the screen's middle row compared with GLCore. Programs
    /// that read clip y through ComputeScreenPos (`_ProjectionParams.x`) or
    /// ComputeGrabScreenPos (UNITY_UV_STARTS_AT_TOP) come out the same on both, and no fragment
    /// stage reads its pixel position; every other program of the game's shaders was checked.
    /// The GLCore-only `1 - v` reads of CPU-uploaded textures stay GLCore's (ARCHITECTURE.md
    /// §3.5, Engine renderer).
    ///
    /// Such a program gets the projection and `_ProjectionParams` Direct3D gives it (y negated
    /// and -1 into a render texture, as UniformSource values with UniformBinding.Direct3DClip),
    /// and after its own main its vertex stage turns gl_Position's y back, so the rasterized
    /// position is OpenGL's and only what the program derives from clip y changes. Windows
    /// only: the original on Linux is GLCore, as is this device.
    internal static class Direct3DClip
    {
        /// The shaders (names as the game data gives them, trimmed: `Klei/Stars ` ends in a space).
        static readonly HashSet<string> shaders = new(StringComparer.Ordinal) { "Klei/Stars" };

        /// Whether the convention applies at all (the Windows player; tests set it).
        public static bool Enabled = OperatingSystem.IsWindows();

        public static bool Applies(string shaderName) => Enabled && shaders.Contains(shaderName.Trim());

        /// The vertex stage with its main renamed and a main that calls it, then turns
        /// gl_Position's y by `_ProjectionParams.x` (declared when the program does not read it).
        public static string Vertex(string source)
        {
            var main = System.Text.RegularExpressions.Regex.Match(source, @"\bvoid\s+main\s*\(\s*\)");
            if (!main.Success) throw new FormatException("vertex stage without main");
            bool declared = source.Contains("_ProjectionParams", StringComparison.Ordinal);
            return source[..main.Index] + (declared ? "" : "uniform vec4 _ProjectionParams;\n") + "void oni_main()" + source[(main.Index + main.Length)..]
                + "\nvoid main()\n{\n    oni_main();\n    gl_Position.y *= _ProjectionParams.x;\n}\n";
        }

        /// The projection a Direct3D program reads (GL.GetGPUProjectionMatrix's y): into a render
        /// texture y negated. Depth stays OpenGL's: no program of these reads it, and the
        /// rasterized depth must be the device's.
        public static Matrix4x4 Projection(Matrix4x4 p, bool renderTexture)
        {
            if (renderTexture)
                for (int c = 0; c < 4; c++) p[1, c] = -p[1, c];
            return p;
        }
    }

    /// The light the game's animations take from the light buffer, read where Direct3D 11 reads it
    /// (issue #76). `Klei/BatchedAnimation`, `Klei/BatchedAnimationHuman` and
    /// `Klei/BatchedAnimationConduit` (buildings, plants, critters, Duplicants and conduits) shade
    /// each pixel by the light buffer at its world position, which their GLCore text alone turns
    /// into `1 - y / height` before the light buffer's camera reads it back; the vertex stage gives
    /// the position as it is, not already turned. So on GLCore they read the light at the world
    /// position mirrored about the world's middle row: with lights on screen there, as Beakons
    /// swimming a tank above, an animation far from any light brightens and darkens as the lights
    /// move. Measured on Windows (the reporter's colony, its Beakon tank and the farm below it on
    /// screen): a building's light-gray parts vary by up to 13 levels on `-force-glcore` and by
    /// none on Direct3D 11. On Windows the device drops the turn, so the position is the pixel's
    /// own. Linux keeps GLCore's, which the original draws there.
    internal static class AnimationLight
    {
        static readonly HashSet<string> shaders = new(StringComparer.Ordinal) { "Klei/BatchedAnimation", "Klei/BatchedAnimationHuman", "Klei/BatchedAnimationConduit" };

        /// The turned world row: `u_xlatN.c = (-vs_TEXCOORDm.y) * _WorldSizeInfo.w + 1.0;`.
        static readonly System.Text.RegularExpressions.Regex turned = new(
            @"\b(u_xlat\d+\.[xyzw])\s*=\s*\(-(vs_TEXCOORD\d+)\.y\)\s*\*\s*_WorldSizeInfo\.w\s*\+\s*1\.0\s*;",
            System.Text.RegularExpressions.RegexOptions.Compiled);

        static readonly HashSet<string> logged = new(StringComparer.Ordinal);

        public static bool Applies(string shaderName) => Direct3DClip.Enabled && shaders.Contains(shaderName.Trim());

        /// The fragment stage with the light buffer's world row unturned (the one turn its text
        /// has, and only in a stage that reads the light buffer).
        public static string Fragment(string shaderName, string source)
        {
            if (source == null || !source.Contains("_LightBufferTex", StringComparison.Ordinal)) return source;
            int count = 0;
            var result = turned.Replace(source, m =>
            {
                count++;
                return $"{m.Groups[1].Value} = {m.Groups[2].Value}.y * _WorldSizeInfo.w;";
            }, 1);
            if (count == 0)
                lock (logged)
                    if (logged.Add(shaderName.Trim())) OniMoono.Engine.EngineLog.Engine($"animation light: '{shaderName.Trim()}' reads the light buffer in a way this change does not know; it keeps GLCore's position");
            return result;
        }
    }

    /// Duplicants drawn from 16 atlas textures, not 13 (game tweak `fix-duplicant-atlases`;
    /// docs/tweaks/fix-duplicant-atlases.md). A Duplicant whose drawing needs more than 13 (a
    /// hat, outfit pieces, a mod's face or hair parts and the atlas of the animation it plays)
    /// shows solid red boxes on parts of its body, in the original game too: the game gives the
    /// Duplicants' material 13 atlases (`KAnimBatchManager.MaxAtlasesByMaterialType`), leaves the
    /// textures past them out of the draw ("Atlas overflow" in Player.log), and
    /// `Klei/BatchedAnimationHuman` reads `atlas0` to `atlas12` only, drawing a symbol of any
    /// other atlas red. Its fragment stage gets `atlas13` to `atlas15` (the names the game's
    /// `KAnimBatchManager.AtlasNames` already sets) and their three branches before the red
    /// one, so the tweak can give the game 16 (RenderDevice.MaxHumanAtlases).
    ///
    /// The OpenGL device builds that text where its driver has the texture units for it; the
    /// Vulkan device draws the shader with it on its GLCore route (VkPrograms.AtlasRoute), as
    /// Unity's Vulkan program has the 13 samplers compiled in. Direct3D 11 and Metal draw their
    /// shipped programs, which cannot take the change, and keep 13.
    internal static class HumanAtlases
    {
        public const string ShaderName = "Klei/BatchedAnimationHuman";

        /// The atlases the changed program reads.
        public const int Count = 16;

        /// Texture units the changed program takes: U60's has 16 samplers in its fragment stage
        /// and 4 in its vertex stage, and the change adds 3 to the fragment stage.
        public const int FragmentSamplers = 19, ProgramSamplers = 23;

        /// The tweak is on: the host sets it before the device opens.
        public static bool Requested;

        /// The device draws the changed program: Requested, and its limits leave room for the
        /// samplers (Decide, as the OpenGL or Vulkan device opens; tests set it).
        public static bool Enabled;

        /// The last atlas the game's text reads: `UNITY_LOCATION(11) uniform  sampler2D atlas12;`.
        static readonly System.Text.RegularExpressions.Regex lastDeclared = new(
            @"^(UNITY_LOCATION\()\d+(\)[ \t]+uniform[ \t]+sampler2D[ \t]+)atlas12;[ \t]*\n",
            System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.Multiline);

        /// Its read, then the else that draws red:
        /// `u_xlat0 = texture(atlas12, vs_TEXCOORD0.xy);` and `} else {` on the next line.
        static readonly System.Text.RegularExpressions.Regex lastRead = new(
            @"^([ \t]*)(u_xlat\d+) = texture\(atlas12, (vs_TEXCOORD\d+)\.xy\);\n([ \t]*)\} else \{\n",
            System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.Multiline);

        static readonly System.Text.RegularExpressions.Regex location = new(@"UNITY_LOCATION\((\d+)\)", System.Text.RegularExpressions.RegexOptions.Compiled);

        static readonly HashSet<string> logged = new(StringComparer.Ordinal);

        public static bool Applies(string shaderName) => Enabled && shaderName.Trim() == ShaderName;

        /// Sets Enabled as a device opens, before it builds a program: `room` says whether its
        /// limits (`limits`, for the log) leave room for the changed program's samplers.
        public static void Decide(bool room, string limits)
        {
            Enabled = Requested && room;
            if (Requested && !room) OniMoono.Engine.EngineLog.Engine($"duplicant atlases: 13, as in the original ({limits})");
        }

        /// The fragment stage a program of `shaderName` is built from: with the three atlases
        /// where Applies, as given otherwise. A text this change does not know is kept, logged
        /// once: its atlases past the 13th draw red, as in the original.
        public static string Fragment(string shaderName, string vertex, string fragment)
        {
            if (fragment == null || !Applies(shaderName)) return fragment;
            var result = Rewrite(vertex, fragment);
            if (result != null) return result;
            lock (logged)
                if (logged.Add(shaderName.Trim())) OniMoono.Engine.EngineLog.Engine($"duplicant atlases: '{shaderName.Trim()}' reads its atlases in a way this change does not know; past the 13th they draw red, as in the original");
            return fragment;
        }

        /// The fragment stage with `atlas13` to `atlas15` declared after `atlas12` and read in
        /// branches after its own, or null when the text is not the game's shape. Explicit uniform
        /// locations are the program's, across its stages (ARB_explicit_uniform_location): the new
        /// samplers take the three after the last either stage uses (20 to 22 in U60's text).
        internal static string Rewrite(string vertex, string fragment)
        {
            if (fragment.Contains("atlas13", StringComparison.Ordinal)) return null;
            var declared = lastDeclared.Matches(fragment);
            var read = lastRead.Matches(fragment);
            if (declared.Count != 1 || read.Count != 1 || declared[0].Index > read[0].Index) return null;
            int next = 0;
            foreach (System.Text.RegularExpressions.Match m in location.Matches((vertex ?? "") + "\n" + fragment))
                next = Math.Max(next, int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) + 1);
            var d = declared[0];
            var r = read[0];
            var declarations = new System.Text.StringBuilder();
            var branches = new System.Text.StringBuilder();
            for (int atlas = 13; atlas < Count; atlas++)
            {
                declarations.Append($"{d.Groups[1].Value}{next + atlas - 13}{d.Groups[2].Value}atlas{atlas};\n");
                branches.Append($"{r.Groups[4].Value}}} else if({r.Groups[3].Value}.z<{atlas}.5){{\n{r.Groups[1].Value}{r.Groups[2].Value} = texture(atlas{atlas}, {r.Groups[3].Value}.xy);\n");
            }
            int readElse = r.Groups[4].Index;
            int declaredEnd = d.Index + d.Length;
            return fragment[..declaredEnd] + declarations + fragment[declaredEnd..readElse] + branches + fragment[readElse..];
        }
    }

    /// A super-sized capture larger than one render target renders the screen in windows
    /// (FrameRenderer.Capture): the cameras' projections narrowed to each window, and the
    /// screen-sized render textures the size of the window, holding that part of the screen.
    /// Most programs come out right that way, as do those that read a screen-sized texture at
    /// a position they derive from their clip-space one (Klei/TiledBlock and the other light
    /// buffer readers). The game's shaders that derive screen positions any other way read the
    /// window's, not the whole capture's, without these changes (CameraConstants.ScreenTile,
    /// `oni_ScreenTile`):
    ///
    /// - Klei/Liquid reads MRT0_Copy and MRT1_Copy (the scene behind the water, refracted) at
    ///   the screen position it computes from the world position, `_CameraZoomInfo` and the
    ///   camera's: its reads are moved into the window (Copies).
    /// - Klei/Stars (the space background's layers), Klei/Substance's screen-space pattern,
    ///   Klei/BatchedAnimationShine's shine angle, Klei/PostFX/LightBufferCompositor's
    ///   screen-space noise, and the pixel size TextMeshPro's, UI/Default's and Sprites/Mask's
    ///   take from the projection and `_ScreenParams` derive them from the clip-space position
    ///   and the whole capture's screen size: these programs place
    ///   their vertices in the whole capture (UniformBinding.WholeCapture) and move them into the
    ///   window after their own main (Positions).
    ///
    /// - The light buffer (`_LightBufferTex`), which the world's shaders read at points of the
    ///   world (a kanim at its anchor, which can lie well outside the window drawing it), is
    ///   rendered once for the whole capture (FrameRenderer.RenderLightBufferWhole); every read
    ///   of it is moved from the window into the whole capture (Lights).
    ///
    /// Outside a tiled capture `oni_ScreenTile` is (1, 1, 0, 0) and these changes do nothing.
    internal static class CaptureTiles
    {
        public const string Uniform = "oni_ScreenTile";

        static readonly HashSet<string> copies = new(StringComparer.Ordinal) { "Klei/Liquid" };

        static readonly HashSet<string> positions = new(StringComparer.Ordinal)
        {
            "Klei/Stars", "Klei/Substance", "Klei/BatchedAnimationShine", "Klei/PostFX/LightBufferCompositor",
            "UI/Default", "Sprites/Mask",
        };

        /// TextMeshPro's shaders size their distance field's edge by the pixel size they derive
        /// from the projection and `_ScreenParams`.
        static bool PlacesInWhole(string name) => positions.Contains(name) || name.StartsWith("TextMeshPro/", StringComparison.Ordinal);

        static readonly System.Text.RegularExpressions.Regex lightRead =
            new(@"\btexture\(\s*_LightBufferTex\s*,\s*([A-Za-z_][A-Za-z0-9_]*(?:\.[xyzw]{2})?)\s*\)", System.Text.RegularExpressions.RegexOptions.Compiled);

        static readonly System.Text.RegularExpressions.Regex copyRead =
            new(@"\btexture\(\s*(MRT[0-9]_Copy)\s*,\s*([A-Za-z_][A-Za-z0-9_]*(?:\.[xyzw]{2})?)\s*\)", System.Text.RegularExpressions.RegexOptions.Compiled);

        static readonly HashSet<string> logged = new(StringComparer.Ordinal);


        /// Changes a program's stages for tiled captures; true when its vertices are placed in
        /// the whole capture (UniformBinding.WholeCapture).
        public static bool Apply(string shaderName, ref string vertex, ref string fragment)
        {
            var name = shaderName.Trim();
            if (fragment != null && fragment.Contains("_LightBufferTex", StringComparison.Ordinal))
            {
                var changed = Lights(fragment, out int reads);
                if (reads == 0) Log(name, "reads the light buffer in a way this change does not know");
                fragment = changed;
            }
            if (copies.Contains(name) && fragment != null)
            {
                var changed = Copies(fragment, out int reads);
                if (reads == 0) Log(name, "reads no MRT copy where expected");
                fragment = changed;
            }
            if (PlacesInWhole(name) && vertex != null)
            {
                vertex = Positions(vertex);
                return true;
            }
            return false;
        }

        static void Log(string name, string what)
        {
            lock (logged)
                if (logged.Add(name)) OniMoono.Engine.EngineLog.Engine($"capture tiles: '{name}' {what}; its tiled captures may show seams");
        }

        /// The fragment stage with each read of an MRT copy moved from the whole capture's
        /// texture coordinates into the window's.
        internal static string Copies(string source, out int reads)
        {
            int count = 0;
            var result = copyRead.Replace(source, m =>
            {
                count++;
                return $"texture({m.Groups[1].Value}, {m.Groups[2].Value} * {Uniform}.xy + {Uniform}.zw)";
            });
            reads = count;
            return count == 0 ? source : Declare(result);
        }

        /// The fragment stage with each read of the light buffer moved from the window's texture
        /// coordinates into the whole capture's: a tiled capture renders the light buffer once,
        /// for the whole capture (FrameRenderer.RenderLightBufferWhole).
        internal static string Lights(string source, out int reads)
        {
            int count = 0;
            var result = lightRead.Replace(source, m =>
            {
                count++;
                return $"texture(_LightBufferTex, ({m.Groups[1].Value} - {Uniform}.zw) / {Uniform}.xy)";
            });
            reads = count;
            return count == 0 ? source : Declare(result);
        }

        /// The vertex stage with its main renamed and a main that calls it, then moves
        /// gl_Position from the whole capture into the window.
        internal static string Positions(string source)
        {
            System.Text.RegularExpressions.Match main = null;
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(source, @"\bvoid\s+main\s*\(\s*\)")) main = m;
            if (main == null) throw new FormatException("vertex stage without main");
            var renamed = source[..main.Index] + "void oni_tile_main()" + source[(main.Index + main.Length)..];
            return Declare(renamed)
                + $"\nvoid main()\n{{\n    oni_tile_main();\n    gl_Position.xy = gl_Position.xy * {Uniform}.xy + ({Uniform}.xy + 2.0 * {Uniform}.zw - 1.0) * gl_Position.w;\n}}\n";
        }

        /// The uniform declared after the #version and #extension lines.
        static string Declare(string source)
        {
            if (source.Contains($"uniform vec4 {Uniform};", StringComparison.Ordinal)) return source;
            int at = 0;
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(source, @"^[ \t]*#(version|extension)[^\n]*\n", System.Text.RegularExpressions.RegexOptions.Multiline))
                at = m.Index + m.Length;
            return source[..at] + $"uniform vec4 {Uniform};\n" + source[at..];
        }
    }

    /// Everything a draw's uniforms can depend on.
    internal sealed class DrawInputs
    {
        // The last view-projection product (ViewProjection) and the matrices it was made of.
        Matrix4x4 vpProjection, vpView, vp;
        bool vpKept;

        /// projection * view, kept while both stay the same to the bit: a camera's draws
        /// multiply the same pair. A DrawInputs is one thread's.
        public Matrix4x4 ViewProjection(in Matrix4x4 projection, in Matrix4x4 view)
        {
            if (vpKept && CameraNative.SameBits(projection, vpProjection) && CameraNative.SameBits(view, vpView)) return vp;
            vp = projection * view;
            vpProjection = projection;
            vpView = view;
            vpKept = true;
            return vp;
        }

        public Matrix4x4 ObjectToWorld = Matrix4x4.identity;
        public CameraConstants Camera;
        /// The draw's target is a render texture (not the back buffer; the OpenGL device's).
        public bool RenderTexture;
        public RenderConventions Conventions;
        public PropertySheet Block;
        public MaterialNative Material;
        public ShaderNative Shader;

        /// Property lookup order: the renderer's block, the material, the globals; at each, a
        /// float (SetFloat, SetInt) or an integer (SetInteger).
        public bool TryFloat(int id, out float v)
        {
            if (Block != null && FloatOrInt(Block, id, out v)) return true;
            if (Material != null && FloatOrInt(Material.Properties, id, out v)) return true;
            return FloatOrInt(ShaderGlobals.Properties, id, out v);
        }

        static bool FloatOrInt(PropertySheet sheet, int id, out float v)
        {
            if (sheet.Floats.TryGetValue(id, out v)) return true;
            if (sheet.Ints.TryGetValue(id, out var i)) { v = i; return true; }
            return false;
        }

        /// A texture's tiling and offset when no X_ST vector is set: the material's or the
        /// globals'. A block's SetTexture sets only the texture (as Unity's does).
        public bool TryTextureScaleOffset(int id, out Vector4 scaleOffset)
        {
            if (Material != null && Material.Properties.Textures.TryGetValue(id, out var t)) { scaleOffset = t.ScaleOffset; return true; }
            if (ShaderGlobals.Properties.Textures.TryGetValue(id, out t)) { scaleOffset = t.ScaleOffset; return true; }
            scaleOffset = default;
            return false;
        }

        public bool TryVector(int id, out Vector4 v)
        {
            if (Block != null && Block.Vectors.TryGetValue(id, out v)) return true;
            if (Material != null && Material.Properties.Vectors.TryGetValue(id, out v)) return true;
            if (ShaderGlobals.Properties.Vectors.TryGetValue(id, out v)) return true;
            v = default;
            return false;
        }

        public bool TryMatrix(int id, out Matrix4x4 m)
        {
            if (Block != null && Block.Matrices.TryGetValue(id, out m)) return true;
            if (Material != null && Material.Properties.Matrices.TryGetValue(id, out m)) return true;
            if (ShaderGlobals.Properties.Matrices.TryGetValue(id, out m)) return true;
            m = Matrix4x4.zero;
            return false;
        }

        public bool TryTexture(int id, out TextureBinding t) => TryTexture(id, out t, out _);

        /// `global`: the value is the global's. A material's empty value stands only for a
        /// property declared with a default Unity knows; otherwise the global is read
        /// (DefaultTextures).
        public bool TryTexture(int id, out TextureBinding t, out bool global)
        {
            global = false;
            if (Block != null && Block.Textures.TryGetValue(id, out t)) return true;
            if (Material != null && Material.Properties.Textures.TryGetValue(id, out t)
                && ((object)t.Texture != null || DefaultTextures.KeepsGlobalsOut(Shader, id))) return true;
            if (ShaderGlobals.Properties.Textures.TryGetValue(id, out t))
            {
                global = true;
                return true;
            }
            t = default;
            return false;
        }

        public T[] Array<T>(int id, Func<PropertySheet, Dictionary<int, T[]>> select)
        {
            if (Block != null && select(Block).TryGetValue(id, out var a)) return a;
            if (Material != null && select(Material.Properties).TryGetValue(id, out a)) return a;
            return select(ShaderGlobals.Properties).TryGetValue(id, out a) ? a : null;
        }
    }

    /// Writes uniform values: loose uniforms through glUniform*, block members into std140
    /// buffers.
    internal static unsafe class GlUniforms
    {
        /// Resolve's output (per thread: draw queues are recorded on worker threads).
        [ThreadStatic] static float[] scratch;
        /// Array uniforms tightly packed for glUniform*fv.
        static readonly float[] packedScratch = new float[4 * 1024];
        /// Integer uniforms tightly packed for glUniform*iv / *uiv.
        static readonly int[] intScratch = new int[4 * 1024];

        static int Components(uint type) => type switch
        {
            FloatType or IntType or UnsignedIntType or BoolType => 1,
            FloatVec2 or IntVec2 or UintVec2 or BoolVec2 => 2,
            FloatVec3 or IntVec3 or UintVec3 or BoolVec3 => 3,
            FloatMat4 => 16,
            _ => 4,
        };

        /// Signed integer and bool uniforms (bools are set with glUniform*iv).
        static bool IsInt(uint type) => type is IntType or IntVec2 or IntVec3 or IntVec4 or BoolType or BoolVec2 or BoolVec3 or BoolVec4;
        static bool IsUint(uint type) => type is UnsignedIntType or UintVec2 or UintVec3 or UintVec4;

        /// Values as floats, `count` elements of `stride` floats (vec4 slots).
        internal static int Resolve(UniformBinding u, DrawInputs d, Span<float> o)
        {
            var cam = d.Camera;
            // A compiled GLCore program reads OpenGL's projection; its epilogue does the rest.
            var conventions = u.OpenGlClip ? default : d.Conventions;
            // A tiled capture: the camera's own projection is the whole capture's; what
            // rasterizes is the window's, but for programs that move into the window themselves
            // (CaptureTiles).
            var whole = cam.VirtualProjection;
            // Direct3D's projection for a program drawn as Direct3D draws it (Direct3DClip).
            bool flipped = conventions.Flipped || (u.Direct3DClip && d.RenderTexture);
            if (u.IsMatrix)
            {
                var placed = u.WholeCapture ? whole : cam.Projection;
                var projection = u.Direct3DClip ? Direct3DClip.Projection(placed, d.RenderTexture) : conventions.GpuProjection(placed);
                int matrices = Math.Max(1, u.Size / 4);
                if (u.Source == UniformSource.Property && matrices > 1)
                {
                    var arr = d.Array(u.PropertyId, s => s.MatrixArrays);
                    for (int i = 0; i < matrices; i++) WriteMatrix(arr != null && i < arr.Length ? arr[i] : Matrix4x4.zero, o[(16 * i)..]);
                    return matrices * 16;
                }
                Matrix4x4 m = u.Source switch
                {
                    UniformSource.ObjectToWorld => d.ObjectToWorld,
                    UniformSource.WorldToObject => d.ObjectToWorld.inverse,
                    UniformSource.MatrixV => cam.View,
                    UniformSource.MatrixInvV => cam.View.inverse,
                    UniformSource.MatrixP => projection,
                    UniformSource.CameraProjection => whole,
                    UniformSource.CameraInvProjection => whole.inverse,
                    UniformSource.MatrixVP => d.ViewProjection(projection, cam.View),
                    UniformSource.MatrixInvVP => d.ViewProjection(projection, cam.View).inverse,
                    UniformSource.MatrixMVP => d.ViewProjection(projection, cam.View) * d.ObjectToWorld,
                    UniformSource.CameraToWorld => cam.View.inverse * Matrix4x4.Scale(new Vector3(1f, 1f, -1f)),
                    UniformSource.WorldToCamera => Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * cam.View,
                    _ => d.TryMatrix(u.PropertyId, out var pm) ? pm : Matrix4x4.zero,
                };
                WriteMatrix(m, o);
                return 16;
            }
            Vector4 v;
            switch (u.Source)
            {
                case UniformSource.Time:
                {
                    float t = Time.timeSinceLevelLoad;
                    v = new Vector4(t / 20f, t, t * 2f, t * 3f);
                    break;
                }
                case UniformSource.SinTime:
                {
                    float t = Time.timeSinceLevelLoad;
                    v = new Vector4(Mathf.Sin(t / 8f), Mathf.Sin(t / 4f), Mathf.Sin(t / 2f), Mathf.Sin(t));
                    break;
                }
                case UniformSource.CosTime:
                {
                    float t = Time.timeSinceLevelLoad;
                    v = new Vector4(Mathf.Cos(t / 8f), Mathf.Cos(t / 4f), Mathf.Cos(t / 2f), Mathf.Cos(t));
                    break;
                }
                case UniformSource.DeltaTime:
                {
                    float dt = Time.deltaTime, sdt = Time.smoothDeltaTime;
                    v = new Vector4(dt, dt == 0f ? 0f : 1f / dt, sdt, sdt == 0f ? 0f : 1f / sdt);
                    break;
                }
                case UniformSource.ScreenParams:
                    v = new Vector4(cam.TargetSize.x, cam.TargetSize.y, 1f + 1f / cam.TargetSize.x, 1f + 1f / cam.TargetSize.y);
                    break;
                case UniformSource.ProjectionParams:
                    // OpenGL renders textures upright: no projection flip. Vulkan's programs
                    // render into render textures flipped (RenderConventions), as OpenGL draws
                    // a Direct3DClip program.
                    v = new Vector4(flipped ? -1f : 1f, cam.Near, cam.Far, 1f / cam.Far);
                    break;
                case UniformSource.ZBufferParams:
                {
                    // With reversed Z (Vulkan) the documented form: x = -1 + far / near, y = 1.
                    // Compiled GLCore programs take it too: they sample the depth Vulkan
                    // stores (1 - OpenGL's), which this form linearizes as OpenGL's form does
                    // OpenGL's depth.
                    float x = d.Conventions.Vulkan ? -1f + cam.Far / cam.Near : 1f - cam.Far / cam.Near, y = d.Conventions.Vulkan ? 1f : cam.Far / cam.Near;
                    v = new Vector4(x, y, x / cam.Far, y / cam.Far);
                    break;
                }
                case UniformSource.OrthoParams:
                {
                    float h = 1f / whole.m11, w = 1f / whole.m00;
                    v = new Vector4(w, h, 0f, cam.Orthographic ? 1f : 0f);
                    break;
                }
                case UniformSource.WorldSpaceCameraPos:
                    v = new Vector4(cam.Position.x, cam.Position.y, cam.Position.z, 0f);
                    break;
                case UniformSource.ScreenTile:
                    v = cam.Tile;
                    break;
                case UniformSource.WorldTransformParams:
                    v = new Vector4(0f, 0f, 0f, d.ObjectToWorld.determinant < 0f ? -1f : 1f);
                    break;
                case UniformSource.ClipY:
                    // OpenGL's clip space: y up. Turned over into the back buffer (stored top row
                    // first), kept into a render texture (rows in OpenGL's order).
                    v = new Vector4(d.Conventions.Flipped ? 1f : -1f, 0f, 0f, 0f);
                    break;
                case UniformSource.TextureScaleOffset:
                    // Found on first use; threads recording at once store the same id.
                    if (u.ScaleOffsetId == int.MinValue) u.ScaleOffsetId = ShaderPropertyIds.Get(ShaderPropertyIds.NameOf(u.PropertyId) + "_ST");
                    v = d.TryVector(u.ScaleOffsetId, out var st) ? st
                        : d.TryTextureScaleOffset(u.PropertyId, out var so) ? so : TextureBinding.IdentityScaleOffset;
                    break;
                case UniformSource.TextureTexelSize:
                {
                    var tex = d.TryTexture(u.PropertyId, out var tb2) ? tb2.Texture : null;
                    v = tex ? new Vector4(1f / tex.width, 1f / tex.height, tex.width, tex.height) : new Vector4(1f / 4f, 1f / 4f, 4f, 4f);
                    break;
                }
                case UniformSource.TextureHdr:
                    v = new Vector4(1f, 1f, 0f, 0f);
                    break;
                default:
                    return ResolveProperty(u, d, o);
            }
            o[0] = v.x;
            o[1] = v.y;
            o[2] = v.z;
            o[3] = v.w;
            return 4;
        }

        static int ResolveProperty(UniformBinding u, DrawInputs d, Span<float> o)
        {
            int components = Components(u.Type);
            if (u.Size > 1)
            {
                if (components == 1)
                {
                    var arr = d.Array(u.PropertyId, s => s.FloatArrays);
                    for (int i = 0; i < u.Size; i++) o[i * 4] = arr != null && i < arr.Length ? arr[i] : 0f;
                }
                else
                {
                    var arr = d.Array(u.PropertyId, s => s.VectorArrays);
                    for (int i = 0; i < u.Size; i++)
                    {
                        var e = arr != null && i < arr.Length ? arr[i] : default;
                        o[i * 4] = e.x;
                        o[i * 4 + 1] = e.y;
                        o[i * 4 + 2] = e.z;
                        o[i * 4 + 3] = e.w;
                    }
                }
                return u.Size * 4;
            }
            if (components == 1)
            {
                d.TryFloat(u.PropertyId, out var f);
                o[0] = f;
                return 1;
            }
            d.TryVector(u.PropertyId, out var vec);
            o[0] = vec.x;
            o[1] = vec.y;
            o[2] = vec.z;
            o[3] = vec.w;
            return 4;
        }

        static void WriteMatrix(Matrix4x4 m, Span<float> o)
        {
            MemoryMarshal.Cast<Matrix4x4, float>(new ReadOnlySpan<Matrix4x4>(in m)).CopyTo(o);
        }

        /// The number of floats Resolve gives for a uniform.
        public static int Length(UniformBinding u)
        {
            if (u.IsMatrix)
            {
                int matrices = Math.Max(1, u.Size / 4);
                return u.Source == UniformSource.Property && matrices > 1 ? matrices * 16 : 16;
            }
            if (u.Source != UniformSource.Property) return 4;
            if (u.Size > 1) return u.Size * 4;
            return Components(u.Type) == 1 ? 1 : 4;
        }

        /// Default-block uniforms sent and skipped since the last frame counters (--frame-stats).
        public static int UniformsSent, UniformsSkipped;

        /// Resolves a draw's uniforms (main thread): default-block values into `values` in
        /// uniform order, block members into `blocks` (laid out as DeviceProgram.BlocksLength).
        /// What the material and the globals give is resolved once per program and material
        /// version (MaterialValues); a draw resolves its per-draw values (matrices, time, texture
        /// sizes) and the properties its own block sets. Returns the material's values (null
        /// without a material).
        public static MaterialValues Record(DeviceProgram p, DrawInputs d, Span<float> values, Span<byte> blocks)
        {
            if (d.Material == null)
            {
                blocks.Clear();
                RecordAll(p, d, values, blocks, perDraw: false, null);
                return null;
            }
            var cached = ValuesOf(p, d);
            RecordFrom(cached, p, d, values, blocks);
            return cached;
        }

        /// A draw's values from the material's (current) values: those copied, then its per-draw
        /// values and its block's properties resolved over them. Reads only: any thread, while
        /// nothing changes the inputs.
        public static void RecordFrom(MaterialValues cached, DeviceProgram p, DrawInputs d, Span<float> values, Span<byte> blocks)
        {
            cached.Loose.AsSpan().CopyTo(values);
            cached.Blocks.AsSpan().CopyTo(blocks);
            var block = d.Block is { IsEmpty: false } b ? b : null;
            RecordAll(p, d, values, blocks, perDraw: true, block);
        }


        /// The material's and the globals' values for a program, resolved again when either has
        /// changed since.
        static MaterialValues ValuesOf(DeviceProgram p, DrawInputs d)
        {
            var material = d.Material;
            var entries = (Dictionary<DeviceProgram, MaterialValues>)(material.DeviceCache ??= new Dictionary<DeviceProgram, MaterialValues>());
            int materialVersion = material.Properties.Version, globalsVersion = ShaderGlobals.Properties.Version;
            if (entries.TryGetValue(p, out var e) && e.MaterialVersion == materialVersion && e.GlobalsVersion == globalsVersion) return e;
            if (e == null) entries[p] = e = new MaterialValues(p);
            Resolve(e, p, d, materialVersion, globalsVersion);
            return e;
        }

        /// Resolves the material's and globals' values into an entry. What it resolves for
        /// per-draw uniforms (from `d`'s matrices and camera) every draw resolves again over it.
        static void Resolve(MaterialValues e, DeviceProgram p, DrawInputs d, int materialVersion, int globalsVersion)
        {
            var block = d.Block;
            d.Block = null;
            try
            {
                Array.Clear(e.Blocks);
                RecordAll(p, d, e.Loose, e.Blocks, perDraw: false, null);
                for (int i = 0; i < p.Samplers.Count; i++)
                    e.Found[i] = d.TryTexture(p.Samplers[i].PropertyId, out e.Textures[i], out e.Global[i]);
            }
            finally
            {
                d.Block = block;
            }
            System.Threading.Volatile.Write(ref e.MaterialVersion, materialVersion);
            System.Threading.Volatile.Write(ref e.GlobalsVersion, globalsVersion);
        }

        /// ValuesOf for threads recording one queue at once (while nothing changes the material
        /// or the globals): an entry found out of date is resolved again by one of them, under
        /// its lock, the others reading it once it is current. Null when the material has no
        /// entry for the program yet (adding one changes the material's table: main thread).
        public static MaterialValues SharedValuesOf(DeviceProgram p, DrawInputs d)
        {
            var material = d.Material;
            if (material?.DeviceCache is not Dictionary<DeviceProgram, MaterialValues> entries || !entries.TryGetValue(p, out var e)) return null;
            int materialVersion = material.Properties.Version, globalsVersion = ShaderGlobals.Properties.Version;
            if (Current(e, materialVersion, globalsVersion)) return e;
            lock (e)
            {
                if (!Current(e, materialVersion, globalsVersion)) Resolve(e, p, d, materialVersion, globalsVersion);
            }
            return e;
        }

        static bool Current(MaterialValues e, int materialVersion, int globalsVersion)
            => System.Threading.Volatile.Read(ref e.GlobalsVersion) == globalsVersion && System.Threading.Volatile.Read(ref e.MaterialVersion) == materialVersion;

        /// Whether a draw's block sets the property a uniform reads.
        static bool Sets(PropertySheet block, UniformBinding u)
        {
            int id = u.PropertyId;
            if (u.IsMatrix) return u.Size / 4 > 1 ? block.MatrixArrays.ContainsKey(id) : block.Matrices.ContainsKey(id);
            if (Components(u.Type) == 1) return u.Size > 1 ? block.FloatArrays.ContainsKey(id) : block.Floats.ContainsKey(id) || block.Ints.ContainsKey(id);
            return u.Size > 1 ? block.VectorArrays.ContainsKey(id) : block.Vectors.ContainsKey(id);
        }

        /// Resolves uniforms into their places: all of them, or with perDraw those a draw resolves
        /// itself (not read from properties, or set by its block).
        static void RecordAll(DeviceProgram p, DrawInputs d, Span<float> values, Span<byte> blocks, bool perDraw, PropertySheet block)
        {
            Span<float> o = scratch ??= new float[4 * 1024];
            var layout = LayoutOf(p);
            var uniforms = p.Uniforms;
            for (int i = 0; i < layout.Count; i++)
            {
                var u = uniforms[i];
                int length = layout.Lengths[i];
                if (u.Block >= 0)
                {
                    if (perDraw && !layout.PerDraw[i] && !(block != null && Sets(block, u))) continue;
                    int n = Resolve(u, d, o);
                    if (n != length) throw new InvalidOperationException($"Uniform '{u.Name}': {n} values resolved, {length} expected.");
                    WriteBlock(blocks.Slice(layout.Starts[i], p.BlockSizes[u.Block]), u, o[..n]);
                    continue;
                }
                var target = values.Slice(layout.Starts[i], length);
                if (perDraw && !layout.PerDraw[i] && !(block != null && Sets(block, u))) continue;
                // Slots a value leaves unwritten (padding of float arrays) compare equal from draw to draw.
                target.Clear();
                int written = Resolve(u, d, target);
                if (written != length) throw new InvalidOperationException($"Uniform '{u.Name}': {written} values resolved, {length} expected.");
            }
        }

        /// The program's uniform layout, made again when its uniforms or blocks are not those it
        /// was made from. Threads recording at once may each make one; they are the same.
        internal static UniformLayout LayoutOf(DeviceProgram p)
        {
            var layout = System.Threading.Volatile.Read(ref p.Layout);
            if (layout != null && layout.Count == p.Uniforms.Count && ReferenceEquals(layout.BlockSizes, p.BlockSizes)) return layout;
            int count = p.Uniforms.Count;
            layout = new UniformLayout { Count = count, BlockSizes = p.BlockSizes, Lengths = new int[count], Starts = new int[count], PerDraw = new bool[count] };
            Span<int> blockStarts = stackalloc int[p.BlockSizes.Length];
            for (int b = 0, at = 0; b < blockStarts.Length; b++)
            {
                blockStarts[b] = at;
                at += Math.Max(p.BlockSizes[b], 16);
            }
            int next = 0;
            for (int i = 0; i < count; i++)
            {
                var u = p.Uniforms[i];
                int length = Length(u);
                layout.Lengths[i] = length;
                layout.PerDraw[i] = u.Source != UniformSource.Property;
                if (u.Block >= 0) layout.Starts[i] = blockStarts[u.Block];
                else
                {
                    layout.Starts[i] = next;
                    next += length;
                }
            }
            System.Threading.Volatile.Write(ref p.Layout, layout);
            return layout;
        }

        /// Sets the default-block uniforms recorded for a draw (GL thread), skipping values the
        /// program already holds.
        public static void Send(DeviceProgram p, ReadOnlySpan<float> values)
        {
            var sent = p.Sent ??= new float[p.Uniforms.Count][];
            int next = 0;
            for (int index = 0; index < p.Uniforms.Count; index++)
            {
                var u = p.Uniforms[index];
                if (u.Block >= 0) continue;
                int n = Length(u);
                var o = values.Slice(next, n);
                next += n;
                if (u.Location < 0) continue;
                var last = sent[index];
                if (last != null && MemoryMarshal.Cast<float, int>(last.AsSpan()).SequenceEqual(MemoryMarshal.Cast<float, int>(o))) // bitwise: -0 and NaNs are values too
                {
                    UniformsSkipped++;
                    continue;
                }
                UniformsSent++;
                if (last == null || last.Length != n) sent[index] = last = new float[n];
                o.CopyTo(last);
                fixed (float* f = o)
                {
                    if (IsInt(u.Type) || IsUint(u.Type))
                    {
                        // Scalars, vectors and arrays of them, with the call of their own type
                        // and size (any other is GL_INVALID_OPERATION), elements tightly packed.
                        bool unsigned = IsUint(u.Type);
                        int comps = Components(u.Type), elements = Math.Max(1, u.Size);
                        for (int e = 0; e < elements; e++)
                            for (int c = 0; c < comps; c++)
                                intScratch[e * comps + c] = unsigned ? (int)(uint)o[e * 4 + c] : (int)o[e * 4 + c];
                        fixed (int* ip = intScratch)
                        {
                            switch (comps, unsigned)
                            {
                                case (1, false): N.glUniform1iv(u.Location, elements, ip); break;
                                case (2, false): N.glUniform2iv(u.Location, elements, ip); break;
                                case (3, false): N.glUniform3iv(u.Location, elements, ip); break;
                                case (_, false): N.glUniform4iv(u.Location, elements, ip); break;
                                case (1, true): N.glUniform1uiv(u.Location, elements, (uint*)ip); break;
                                case (2, true): N.glUniform2uiv(u.Location, elements, (uint*)ip); break;
                                case (3, true): N.glUniform3uiv(u.Location, elements, (uint*)ip); break;
                                default: N.glUniform4uiv(u.Location, elements, (uint*)ip); break;
                            }
                        }
                    }
                    else if (u.IsMatrix || u.Size > 1 && Components(u.Type) == 4) N.glUniform4fv(u.Location, n / 4, f);
                    else if (u.Size > 1)
                    {
                        // An array in one call from its base location, elements tightly packed:
                        // GL gives no other element a location that is safe to assume.
                        int comps = Components(u.Type);
                        var packed = packedScratch.AsSpan(0, u.Size * comps);
                        for (int i = 0; i < u.Size; i++)
                            for (int c = 0; c < comps; c++) packed[i * comps + c] = o[i * 4 + c];
                        fixed (float* pp = packed)
                        {
                            switch (comps)
                            {
                                case 1: N.glUniform1fv(u.Location, u.Size, pp); break;
                                case 2: N.glUniform2fv(u.Location, u.Size, pp); break;
                                default: N.glUniform3fv(u.Location, u.Size, pp); break;
                            }
                        }
                    }
                    else switch (Components(u.Type))
                        {
                            case 1: N.glUniform1fv(u.Location, 1, f); break;
                            case 2: N.glUniform2fv(u.Location, 1, f); break;
                            case 3: N.glUniform3fv(u.Location, 1, f); break;
                            default: N.glUniform4fv(u.Location, 1, f); break;
                        }
                }
            }
        }

        /// std140: element i of an array at offset + i * stride; matrices are four columns.
        static void WriteBlock(Span<byte> block, UniformBinding u, ReadOnlySpan<float> values)
        {
            var target = MemoryMarshal.Cast<byte, float>(block);
            int components = u.IsMatrix ? 4 : Math.Min(4, Components(u.Type));
            int elements = u.IsMatrix ? values.Length / 4 : Math.Max(1, u.Size);
            int stride = u.ArrayStride > 0 ? u.ArrayStride / 4 : 4;
            int start = u.Offset / 4;
            for (int e = 0; e < elements; e++)
            {
                int src = (u.IsMatrix || u.Size > 1) ? e * 4 : 0;
                for (int c = 0; c < components && src + c < values.Length; c++)
                {
                    int dst = start + e * stride + c;
                    if (dst >= target.Length) return;
                    if (IsInt(u.Type)) target[dst] = BitConverter.Int32BitsToSingle((int)values[src + c]);
                    else if (IsUint(u.Type)) target[dst] = BitConverter.Int32BitsToSingle((int)(uint)values[src + c]);
                    else target[dst] = values[src + c];
                }
            }
        }
    }
}
