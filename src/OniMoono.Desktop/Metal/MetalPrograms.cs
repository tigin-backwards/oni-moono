using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using OniMoono.Assets.Shaders;
using OniMoono.Desktop.Gl;
using OniMoono.Engine;
using OniMoono.Engine.Rendering;
using static OniMoono.Desktop.Gl.GlConst;
using static OniMoono.Desktop.Metal.ObjC;

namespace OniMoono.Desktop.Metal
{
    /// What one stage of a program binds, by Metal slot (the parameter blob gives `[[buffer(n)]]`,
    /// `[[texture(n)]]` and `[[sampler(n)]]` directly): each constant buffer's slot, its block
    /// among the draw's recorded blocks (DeviceProgram.BlockSizes) and size; each texture's slot
    /// and its index in DeviceProgram.Samplers; each sampler slot and the texture whose sampler
    /// state it takes.
    internal sealed class MetalStage
    {
        public (int Slot, int Block, int Size)[] Buffers = [];
        public (int Slot, int Texture)[] Textures = [];
        public (int Slot, int Texture)[] Samplers = [];
    }

    /// A vertex program's `[[ attribute(n) ]]` input: the mesh channel it reads (-1: none, a
    /// constant) and whether the MSL declares it an integer (an int or uint vector), which no
    /// mesh channel feeds.
    internal readonly record struct MetalInput(int Attribute, int Channel, bool Integer);

    /// The render pipeline's key besides the program: the vertex layout (VkPipelines.LayoutKey,
    /// or ImmediateLayout for GL.Begin), the color attachments' pixel formats (8 bits each,
    /// attachment 0 lowest), the depth and stencil formats, the sample count and the blend state.
    internal readonly record struct MetalPipelineKey(long Layout, ulong Colors, int Depth, int Stencil, int Samples,
        int Src, int Dst, int SrcA, int DstA, int Op, int OpA, int Mask, int AlphaToMask);

    /// A program on Metal (DeviceProgram.Mtl): the functions made from the shipped MSL of each
    /// stage (compiled at run time, as Unity's Metal player does), what each stage binds, its
    /// vertex inputs and color outputs, and the pipelines made for it.
    internal sealed class MetalShaders
    {
        public nint Vertex, Fragment;
        /// Vertex and fragment stages.
        public readonly MetalStage[] Stages = new MetalStage[2];
        public MetalInput[] Inputs = [];
        /// The fragment stage's color outputs: one past its highest color index, and per index
        /// whether it is an integer output ('i', 'u') or not ('f').
        public int Targets;
        public char[] OutputKinds = [];
        /// The vertex stage writes render_target_array_index (a layered program).
        public bool Layered;
        public readonly Dictionary<MetalPipelineKey, nint> Pipelines = new();
        public string Name;
        /// What it draws (the coverage count): the shader, subshader and pass, and each stage's
        /// program entry (its blob index) with the keywords selected.
        public string Coverage;
        public bool Drawn;
        /// The target (and its color count) it last drew into with fewer colors than it writes:
        /// the device's message for that is made once per target, not with each draw.
        public object FewerTargetsAt;
        public int FewerTargetsCount;
        /// Why its draws are left out (null: drawn).
        public string Refused;

        public void Release()
        {
            foreach (var key in new List<MetalPipelineKey>(Pipelines.Keys))
            {
                var p = Pipelines[key];
                ObjC.Release(ref p);
            }
            Pipelines.Clear();
            ObjC.Release(ref Vertex);
            ObjC.Release(ref Fragment);
        }
    }

    /// Unity's shipped Metal programs (shader platform 14): MSL source per stage, selected per stage
    /// by the keywords it knows (ShaderPrograms.SelectStages), compiled with
    /// newLibraryWithSource (one library per distinct source, shared by every program that
    /// carries it) and made functions with Unity's two function constants:
    /// `rp_output_remap_mask` the identity (output n to color attachment n) and
    /// `has_base_vertex_instance` false (no draw passes a base instance). The recorder's
    /// variant key (GlDrawRecorder.SelectStages) is the index of a (pass, stages) choice in the
    /// shader's list here, as on Direct3D 11.
    internal static partial class MetalPrograms
    {
        [GeneratedRegex(@"\b(\w+)\s+\w+\s*\[\[\s*attribute\s*\(\s*(\d+)\s*\)\s*\]\]")]
        private static partial Regex AttributeDeclaration();

        [GeneratedRegex(@"function_constant\s*\(\s*(\d+)\s*\)")]
        private static partial Regex FunctionConstant();

        [GeneratedRegex(@"\b(\w+)\s+\w+\s*\[\[\s*color\s*\(\s*(?:rp_output_remap_)?(\d+)\s*\)\s*\]\]")]
        private static partial Regex ColorDeclaration();

        sealed class Choices
        {
            public readonly List<(ShaderPass Pass, StagePrograms Stages)> List = new();
            public readonly Dictionary<(ShaderPass, StagePrograms), int> Index = new();
        }

        static readonly ConditionalWeakTable<ShaderNative, Choices> choices = new();
        static readonly HashSet<string> reported = new();
        static int nextId = 1;

        /// Programs that could not be built, and libraries that did not compile (--check-shaders).
        public static int Failures;

        /// Programs the device refuses (structured buffers, multisample textures): counted apart.
        public static int Refused;

        /// Libraries by source (device-wide: 1,079 programs carry 522 distinct sources), made by
        /// any thread (MTLDevice is thread-safe); 0 for a source that did not compile.
        static readonly Dictionary<string, nint> libraries = new(StringComparer.Ordinal);

        /// The device's refusals (MetalRefusals): a library Metal gives none of without an error
        /// is noted there and not kept, so the program is built again at its next use.
        internal static MetalRefusals Refusals;

        /// A program not built because Metal gave no library and no error (MetalRefusals): not
        /// kept, asked for again.
        internal sealed class RefusedException(string message) : InvalidOperationException(message);
        static readonly Dictionary<string, string> libraryErrors = new(StringComparer.Ordinal);

        /// Compile times (the check's summary).
        public static long CompileTicks, Compiled;

        public static uint PlatformOf(ShaderNative shader)
        {
            if (shader.HasProgramsFor(ShaderNative.MetalPlatform)) return ShaderNative.MetalPlatform;
            lock (reported)
                if (reported.Add($"{shader.ShaderName}\nno programs"))
                    EngineLog.Engine($"metal: shader '{shader.ShaderName}' has no Metal programs; it is not drawn");
            return 0;
        }

        /// The key of the pass's program for the enabled keywords (main thread, any recorder
        /// thread): each stage selected from its own list; -1 when the pass lacks a stage.
        public static int Select(ShaderNative shader, ShaderPass pass, Func<string, bool> isEnabled)
        {
            var stages = ShaderPrograms.SelectStages(pass, ShaderNative.MetalPlatform, isEnabled);
            if (stages.Vertex < 0 || stages.Fragment < 0) return -1;
            var c = choices.GetOrCreateValue(shader);
            lock (c)
            {
                if (c.Index.TryGetValue((pass, stages), out int index)) return index;
                index = c.List.Count;
                c.List.Add((pass, stages));
                c.Index[(pass, stages)] = index;
                return index;
            }
        }

        /// Every key of a shader's passes and their stage variants (--check-shaders): each vertex
        /// variant with the fragment variant its keywords select, and each fragment variant with
        /// the vertex variant its keywords select (as tools/MetalCheck pairs them).
        public static List<int> AllKeys(ShaderNative shader)
        {
            var keys = new List<int>();
            foreach (var sub in shader.SubShaders)
                foreach (var pass in sub.Passes)
                {
                    if (pass.MetalVertexVariants.Length == 0 || pass.MetalFragmentVariants.Length == 0) continue;
                    foreach (var f in pass.MetalFragmentVariants)
                    {
                        int key = Select(shader, pass, k => Array.IndexOf(f.Keywords, k) >= 0);
                        if (key >= 0 && !keys.Contains(key)) keys.Add(key);
                    }
                    foreach (var v in pass.MetalVertexVariants)
                    {
                        int key = Select(shader, pass, k => Array.IndexOf(v.Keywords, k) >= 0);
                        if (key >= 0 && !keys.Contains(key)) keys.Add(key);
                    }
                }
            return keys;
        }

        static void NotDrawn(ShaderNative shader, string[] keywords, string why)
        {
            System.Threading.Interlocked.Increment(ref Refused);
            lock (reported)
                if (reported.Add($"{shader.ShaderName}\n{why}"))
                    EngineLog.Engine($"metal: shader '{shader.ShaderName}' variants with {why} are not drawn (first: [{string.Join(" ", keywords)}])");
        }

        /// The program for a key Select gave (device thread), kept in the shader's Gpu slot.
        public static DeviceProgram Get(nint device, ShaderNative shader, int key)
        {
            if (shader.Gpu is not DeviceProgramSet set)
            {
                set = new DeviceProgramSet();
                shader.Gpu = set;
                GraphicsDevice.Adopt(shader, set);
            }
            if (set.Programs.TryGetValue(key, out var p)) return p;
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                p = Build(device, shader, key);
            }
            catch (RefusedException)
            {
                return new DeviceProgram();
            }
            catch (Exception e) when (e is System.IO.InvalidDataException or NotSupportedException or ArgumentException or InvalidOperationException)
            {
                System.Threading.Interlocked.Increment(ref Failures);
                lock (reported)
                    if (reported.Add($"{shader.ShaderName}\nfailed {e.Message}"))
                        EngineLog.Engine($"metal: shader '{shader.ShaderName}' program {key} could not be built, its draws are left out: {e.GetType().Name}: {e.Message}");
                p = new DeviceProgram();
            }
            System.Threading.Interlocked.Add(ref StartupStats.ProgramTicks, System.Diagnostics.Stopwatch.GetTimestamp() - start);
            System.Threading.Interlocked.Increment(ref StartupStats.Programs);
            set.Programs[key] = p;
            return p;
        }

        static DeviceProgram Build(nint device, ShaderNative shader, int key)
        {
            var program = new DeviceProgram();
            (ShaderPass Pass, StagePrograms Stages) choice;
            var c = choices.GetOrCreateValue(shader);
            lock (c)
            {
                if (key < 0 || key >= c.List.Count) return program;
                choice = c.List[key];
            }
            var programs = shader.ProgramsFor(ShaderNative.MetalPlatform);
            if (programs == null) return program;
            var stages = choice.Stages;
            var entries = new[] { programs.Metal(stages.Vertex), programs.Metal(stages.Fragment) };
            var parameters = new[]
            {
                programs.Parameters(choice.Pass.Data, "progVertex", stages.VertexParameters),
                programs.Parameters(choice.Pass.Data, "progFragment", stages.FragmentParameters),
            };
            // The Duplicants' fragment program with three more atlases, and their textures in its
            // parameters (HumanAtlases, HumanAtlasPatch.Msl).
            if (HumanAtlases.Applies(shader))
            {
                if (HumanEdit(shader, entries[1], parameters[1]) is { } edit)
                {
                    entries[1] = edit.Program;
                    parameters[1] = edit.Parameters;
                }
                else HumanAtlases.NotEdited(shader.ShaderName, "Metal program of another shape");
            }
            var mtl = new MetalShaders { Name = shader.ShaderName, Coverage = CoverageOf(shader, choice.Pass, stages, entries) };
            var blockSizes = new List<int>();
            for (int s = 0; s < 2; s++)
            {
                var entry = entries[s];
                var prm = parameters[s];
                // Programs with structured buffers or multisample textures are built (the check builds
                // their pipelines) but not drawn: no device of Moono's binds either (the Direct3D 11
                // device refuses them too, d3d11-plan.md M3 part C).
                if (prm.StructuredBuffers.Count > 0 && mtl.Refused == null)
                {
                    mtl.Refused = "structured buffers";
                    NotDrawn(shader, entry.Keywords, mtl.Refused);
                }
                var stage = new MetalStage();
                var buffers = new List<(int, int, int)>();
                foreach (var binding in prm.ConstantBufferBindings)
                {
                    var cb = prm.Buffer(binding.Name) ?? throw new System.IO.InvalidDataException($"constant buffer binding '{binding.Name}' has no buffer");
                    int block = blockSizes.Count, size = Math.Max(16, (cb.Size + 15) & ~15);
                    blockSizes.Add(size);
                    buffers.Add((binding.Index, block, size));
                    foreach (var m in cb.Members) program.Uniforms.Add(Uniform(m, block));
                }
                var textures = new List<(int, int)>();
                var samplers = new List<(int, int)>();
                foreach (var t in prm.Textures)
                {
                    if (t.MultiSampled)
                    {
                        if (mtl.Refused == null) NotDrawn(shader, entry.Keywords, mtl.Refused = "multisample textures");
                        continue;
                    }
                    uint target = t.Dimension switch { 3 => TexTarget3D, 4 => TexTargetCubeMap, 5 => TexTarget2DArray, _ => TexTarget2D };
                    int index = program.Samplers.Count;
                    program.Samplers.Add(new SamplerBinding { Location = t.Index, Unit = index, Target = target, PropertyId = ShaderPropertyIds.Get(t.Name) });
                    textures.Add((t.Index, index));
                    if (t.SamplerIndex >= 0 && !samplers.Exists(x => x.Item1 == t.SamplerIndex)) samplers.Add((t.SamplerIndex, index));
                }
                stage.Buffers = buffers.ToArray();
                stage.Textures = textures.ToArray();
                stage.Samplers = samplers.ToArray();
                mtl.Stages[s] = stage;
            }
            // Vertex inputs: each declared attribute, its channel from the program's attribute
            // table (MetalProgram.Inputs).
            var inputs = new List<MetalInput>();
            foreach (Match m in AttributeDeclaration().Matches(entries[0].Source))
            {
                int attribute = int.Parse(m.Groups[2].Value);
                int channel = -1;
                foreach (var i in entries[0].Inputs)
                    if (i.Attribute == attribute) channel = i.Channel;
                if (channel >= (int)Channel.Count) channel = -1;
                string type = m.Groups[1].Value;
                inputs.Add(new MetalInput(attribute, channel, type.StartsWith("int", StringComparison.Ordinal) || type.StartsWith("uint", StringComparison.Ordinal)));
            }
            mtl.Inputs = inputs.ToArray();
            var kinds = new List<char>();
            foreach (Match m in ColorDeclaration().Matches(entries[1].Source))
            {
                int index = int.Parse(m.Groups[2].Value);
                while (kinds.Count <= index) kinds.Add('\0');
                string type = m.Groups[1].Value;
                kinds[index] = type.StartsWith("uint", StringComparison.Ordinal) ? 'u' : type.StartsWith("int", StringComparison.Ordinal) ? 'i' : 'f';
            }
            mtl.OutputKinds = kinds.ToArray();
            mtl.Targets = kinds.Count;
            mtl.Layered = entries[0].Source.Contains("render_target_array_index", StringComparison.Ordinal);
            program.BlockSizes = blockSizes.ToArray();
            foreach (var size in program.BlockSizes) program.BlocksLength += size;
            for (int ch = 0; ch < program.Attributes.Length; ch++) program.Attributes[ch] = -1;
            for (int i = 0; i < mtl.Inputs.Length; i++)
                if (mtl.Inputs[i].Channel >= 0) program.Attributes[mtl.Inputs[i].Channel] = i;
            try
            {
                mtl.Vertex = Function(device, entries[0], shader.ShaderName);
                mtl.Fragment = Function(device, entries[1], shader.ShaderName);
            }
            catch
            {
                mtl.Release();
                throw;
            }
            program.Id = (uint)System.Threading.Interlocked.Increment(ref nextId);
            program.Mtl = mtl;
            return program;
        }

        /// The Duplicants' fragment programs edited (HumanAtlasPatch.Msl), by shader and source;
        /// null for one that does not take the edit. Made once, by the probe or the first build.
        static readonly ConditionalWeakTable<ShaderNative, Dictionary<string, (MetalProgram Program, ShaderParameters Parameters)?>> humanEdits = new();

        static (MetalProgram Program, ShaderParameters Parameters)? HumanEdit(ShaderNative shader, MetalProgram entry, ShaderParameters parameters)
        {
            var edits = humanEdits.GetOrCreateValue(shader);
            lock (edits)
            {
                if (edits.TryGetValue(entry.Source, out var known)) return known;
                (MetalProgram, ShaderParameters)? edit = null;
                if (HumanAtlasPatch.Msl(entry.Source, parameters.Textures) is { } e) edit = (entry.WithSource(e.Source), parameters.WithTextures(e.Added));
                edits[entry.Source] = edit;
                return edit;
            }
        }

        /// The Metal device's probe (HumanAtlases.Decide): every fragment program of the shader
        /// takes the edit and its MSL compiles on `device` (the library kept for the build, as
        /// Library keeps every source), so an edit Metal refuses leaves the shader as shipped and
        /// the game at 13, never undrawn. The edit adds textures (31 a stage at the least) and no
        /// sampler.
        public static bool HumanProbe(ShaderNative shader, nint device)
        {
            var programs = shader.ProgramsFor(ShaderNative.MetalPlatform);
            if (programs == null) return false;
            int count = 0;
            foreach (var sub in shader.SubShaders)
                foreach (var pass in sub.Passes)
                    foreach (var f in pass.MetalFragmentVariants)
                    {
                        var edit = HumanEdit(shader, programs.Metal(f.BlobIndex), programs.Parameters(pass.Data, "progFragment", f.ParameterBlobIndex));
                        if (edit == null || Library(device, edit.Value.Program.Source, shader.ShaderName) == 0) return false;
                        count++;
                    }
            return count > 0;
        }

        /// A constant at its MSL place: as VkPrograms.Uniform, with Metal's array strides (a float
        /// array is tight, a float2 array 8 bytes apart, float3 and float4 arrays 16;
        /// MetalConstantBuffers.Member), the integer kinds as Metal's blob types them (1 int, 5
        /// uint).
        internal static UniformBinding Uniform(ShaderConstant m, int block)
        {
            var u = new UniformBinding { Name = m.Name, Block = block, Offset = m.Offset };
            if (m.IsMatrix)
            {
                u.IsMatrix = true;
                u.Type = FloatVec4;
                u.Size = m.Columns * m.Elements;
                u.ArrayStride = 16;
            }
            else
            {
                int n = m.Columns;
                u.Type = m.Type switch
                {
                    1 or 2 => n switch { 1 => IntType, 2 => IntVec2, 3 => IntVec3, _ => IntVec4 },
                    5 => n switch { 1 => UnsignedIntType, 2 => UintVec2, 3 => UintVec3, _ => UintVec4 },
                    _ => n switch { 1 => FloatType, 2 => FloatVec2, 3 => FloatVec3, _ => FloatVec4 },
                };
                u.Size = m.ArraySize > 0 ? m.ArraySize : 1;
                u.ArrayStride = m.ArraySize > 0 ? (n == 1 ? 4 : n == 2 ? 8 : 16) : 0;
            }
            GlPrograms.Classify(u, m.Name);
            return u;
        }

        /// The library of a source (compiled on first use, by whichever thread asks first; 0 when
        /// it does not compile, its error logged once).
        public static nint Library(nint device, string source, string name)
        {
            lock (libraries)
                if (libraries.TryGetValue(source, out var known)) return known;
            nint library;
            string error = null;
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            using (Pool())
            {
                var options = New("MTLCompileOptions");
                // Unity's programs mark their position `invariant` (HLSLcc's output), which needs
                // preserveInvariance (macOS 11) to hold across pipelines.
                CallBool(options, S.setPreserveInvariance, true);
                nint err = 0;
                unsafe
                {
                    library = Send(device, S.newLibraryWithSource, NSString(source), options, (nint)(&err));
                }
                if (library != 0 && Refusals?.Inject(MetalRefusals.Library) == true)
                {
                    ObjC.Release(ref library);
                    err = 0;
                }
                if (library == 0 && err != 0) error = Error(err);
                ObjC.Release(ref options);
            }
            if (library == 0 && error == null)
            {
                // Nil without an error: not a compile error, so not kept (MetalRefusals).
                Refusals?.Note(MetalRefusals.Library, () => $"newLibraryWithSource without an error, shader '{name}'");
                return 0;
            }
            System.Threading.Interlocked.Add(ref CompileTicks, System.Diagnostics.Stopwatch.GetTimestamp() - start);
            System.Threading.Interlocked.Increment(ref Compiled);
            lock (libraries)
            {
                if (libraries.TryGetValue(source, out var raced))
                {
                    ObjC.Release(ref library);
                    return raced;
                }
                libraries[source] = library;
                if (error != null)
                {
                    libraryErrors[source] = error;
                    System.Threading.Interlocked.Increment(ref Failures);
                    EngineLog.Engine($"metal: shader '{name}': a program's MSL did not compile: {FirstLines(error)}");
                }
            }
            return library;
        }

        /// The stage's function, with the function constants its source declares.
        static unsafe nint Function(nint device, MetalProgram entry, string shaderName)
        {
            var library = Library(device, entry.Source, shaderName);
            if (library == 0)
            {
                lock (libraries)
                    if (!libraries.ContainsKey(entry.Source)) throw new RefusedException("Metal gave no library");
                throw new InvalidOperationException("its MSL did not compile");
            }
            using var pool = Pool();
            var name = NSString(entry.EntryPoint);
            bool remap = false, baseInstance = false;
            foreach (Match m in FunctionConstant().Matches(entry.Source))
            {
                int index = int.Parse(m.Groups[1].Value);
                if (index == 1) remap = true;
                else if (index == 4) baseInstance = true;
                else throw new InvalidOperationException($"function constant {index} is not one of Unity's (1, 4)");
            }
            if (!remap && !baseInstance)
            {
                var plain = Send(library, S.newFunctionWithName, name);
                return plain != 0 ? plain : throw new InvalidOperationException($"no function {entry.EntryPoint}");
            }
            var values = New("MTLFunctionConstantValues");
            try
            {
                uint identity = 0x76543210;
                byte no = 0;
                if (remap) Call(values, S.setConstantValueTypeAtIndex, (nint)(&identity), Mtl.DataTypeUInt, 1);
                if (baseInstance) Call(values, S.setConstantValueTypeAtIndex, (nint)(&no), Mtl.DataTypeBool, 4);
                nint err = 0;
                var f = Send(library, S.newFunctionWithNameConstantValues, name, values, (nint)(&err));
                return f != 0 ? f : throw new InvalidOperationException($"function {entry.EntryPoint}: {FirstLines(Error(err))}");
            }
            finally
            {
                ObjC.Release(ref values);
            }
        }

        public static string FirstLines(string text)
        {
            if (string.IsNullOrEmpty(text)) return "(no reason given)";
            var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return string.Join(" | ", lines, 0, Math.Min(4, lines.Length)) + (lines.Length > 4 ? $" | ({lines.Length - 4} more lines)" : "");
        }

        static string CoverageOf(ShaderNative shader, ShaderPass pass, StagePrograms stages, MetalProgram[] entries)
        {
            string where = "s?p?";
            for (int si = 0; si < shader.SubShaders.Length; si++)
            {
                int pi = Array.IndexOf(shader.SubShaders[si].Passes, pass);
                if (pi >= 0) where = $"s{si}p{pi}";
            }
            return $"{shader.ShaderName} {where} vs#{stages.Vertex} [{string.Join(" ", entries[0].Keywords)}] fs#{stages.Fragment} [{string.Join(" ", entries[1].Keywords)}]";
        }

        /// Every library made (Shutdown): released, the cache emptied.
        public static void ReleaseLibraries()
        {
            lock (libraries)
            {
                foreach (var key in new List<string>(libraries.Keys))
                {
                    var l = libraries[key];
                    ObjC.Release(ref l);
                }
                libraries.Clear();
                libraryErrors.Clear();
            }
        }
    }
}
