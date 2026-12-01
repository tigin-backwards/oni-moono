// Every Metal program (platform 14) of a shader pack compiled on this machine's Metal device, and
// a render pipeline built for each pass's vertex and fragment programs as the player pairs them
// (docs/research/macos-metal.md, the M10 exit's first criterion; tier A data from the refs
// repository, .github/workflows/macos.yml):
//   MetalCheck plan PACK [--bundles]   the work, without Metal (any OS): programs, distinct MSL
//                                      sources, function constants, pipelines and their inputs
//   MetalCheck run PACK [--bundles]    on macOS: each distinct MSL source compiled
//                                      (newLibraryWithSource), each program's function made with
//                                      its function constants, each pipeline built; failures with
//                                      Metal's reasons, and timings
// PACK is a shader pack (tools/ShaderSurvey `pack`) or a data folder. The data folder's shaders
// are checked; --bundles adds the StreamingAssets bundles' (a pack holds both). Exit code 1 when
// a program or pipeline fails.
//
// A pipeline here is the shader's programs and their interface: the vertex descriptor gives every
// attribute the MSL declares its own buffer (channel c at buffer 30 - c, the design's layout), in
// the declared type's format; each color output an attachment (RGBA8Unorm, RGBA32Sint or
// RGBA32Uint by the output's type); a Depth32Float depth attachment; layered programs (those
// writing render_target_array_index) a triangle topology class. Blend state, write masks, sample
// counts and the meshes' own vertex formats are the Metal device's (M10 phase 2) and not checked.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using OniMoono.Assets.Shaders;
using ShaderSurvey;

namespace MetalCheck;

/// One Metal subprogram: where it sits, its program, and whether its shader is the data folder's.
sealed record Item(int Shader, string ShaderName, string Pass, string Stage, string[] Keywords, int Blob, MetalProgram Program, bool InData)
{
    public string Name => $"{ShaderName} {Pass} {(Program.IsVertex ? "vertex" : "fragment")} blob {Blob} [{Data.KeywordKey(Keywords)}]";
}

static partial class Check
{
    [GeneratedRegex(@"\b(\w+)\s+(\w+)\s*\[\[\s*attribute\s*\(\s*(\d+)\s*\)\s*\]\]")]
    private static partial Regex Attribute();

    [GeneratedRegex(@"\b(\w+)\s+(\w+)\s*\[\[\s*color\s*\(\s*(?:rp_output_remap_)?(\d+)\s*\)\s*\]\]")]
    private static partial Regex Color();

    [GeneratedRegex(@"function_constant\s*\(\s*(\d+)\s*\)")]
    private static partial Regex FunctionConstant();

    /// The function constants Unity's programs use: rp_output_remap_mask (1, uint) and
    /// has_base_vertex_instance (4, bool).
    public const int RemapConstant = 1, BaseInstanceConstant = 4;

    public static int Main(string[] args)
    {
        if (args.Length < 2 || args[0] is not ("plan" or "run"))
        {
            Console.Error.WriteLine("usage: MetalCheck plan|run PACK [--bundles]");
            return 2;
        }
        bool bundles = args.Contains("--bundles");
        var watch = Stopwatch.StartNew();
        var items = Load(args[1], bundles);
        var pipelines = Pair(items);
        var sources = items.Select(i => i.Program.Source).Distinct(StringComparer.Ordinal).Count();
        var constants = items.SelectMany(i => Constants(i.Program.Source)).GroupBy(c => c).OrderBy(g => g.Key).Select(g => $"{g.Key} in {g.Count()}");
        Console.WriteLine($"shaders {items.Select(i => i.Shader).Distinct().Count()} ({items.Where(i => i.InData).Select(i => i.Shader).Distinct().Count()} of the data folder), " +
            $"Metal programs {items.Count} ({items.Count(i => i.Program.IsVertex)} vertex, {items.Count(i => !i.Program.IsVertex)} fragment; {items.Count(i => i.InData)} of the data folder), " +
            $"{sources} distinct MSL sources, {pipelines.Count} pipelines; function constants: {string.Join(", ", constants)}; read in {watch.Elapsed.TotalSeconds:F1} s");
        int problems = 0;
        foreach (var i in items)
        {
            var unknown = Constants(i.Program.Source).Where(c => c is not (RemapConstant or BaseInstanceConstant)).ToList();
            if (unknown.Count > 0) { problems++; Console.WriteLine($"  PLAN  {i.Name}: function constant(s) {string.Join(", ", unknown)} unknown"); }
            if (i.Program.IsVertex)
                foreach (Match m in Attribute().Matches(i.Program.Source))
                    if (VertexFormat(m.Groups[1].Value) == 0) { problems++; Console.WriteLine($"  PLAN  {i.Name}: attribute type {m.Groups[1].Value}"); }
            if (!i.Program.IsVertex)
                foreach (Match m in Color().Matches(i.Program.Source))
                    if (ColorFormat(m.Groups[1].Value) == 0) { problems++; Console.WriteLine($"  PLAN  {i.Name}: color output type {m.Groups[1].Value}"); }
        }
        var unpaired = items.Except(pipelines.SelectMany(p => new[] { p.Vertex, p.Fragment })).ToList();
        foreach (var i in unpaired) Console.WriteLine($"  PLAN  {i.Name}: in no pipeline (its pass has no {(i.Program.IsVertex ? "fragment" : "vertex")} program)");
        problems += unpaired.Count;
        if (args[0] == "plan")
        {
            Console.WriteLine(problems == 0 ? "plan: every program is in a pipeline, every input and output type is known" : $"plan: {problems} problem(s)");
            return problems == 0 ? 0 : 1;
        }
        if (!OperatingSystem.IsMacOS())
        {
            Console.Error.WriteLine("run needs macOS (Metal); plan runs anywhere");
            return 2;
        }
        return MetalRun.Run(items, pipelines, problems);
    }

    public static IEnumerable<int> Constants(string source) => FunctionConstant().Matches(source).Select(m => int.Parse(m.Groups[1].Value)).Distinct();

    /// (attribute, MSL type) of a vertex program's [[ attribute(n) ]] inputs.
    public static IEnumerable<(int Attribute, string Type)> Attributes(string source) => Attribute().Matches(source).Select(m => (int.Parse(m.Groups[3].Value), m.Groups[1].Value));

    /// (color index, MSL type) of a fragment program's outputs; with the identity remap,
    /// rp_output_remap_n is attachment n.
    public static IEnumerable<(int Index, string Type)> Colors(string source) => Color().Matches(source).Select(m => (int.Parse(m.Groups[3].Value), m.Groups[1].Value));

    static List<Item> Load(string pack, bool bundles)
    {
        var items = new List<Item>();
        int index = 0;
        foreach (var (file, shader) in Data.Shaders(pack, bundles))
        {
            var blobs = Data.Table(shader, ShaderCompilerPlatform.Metal);
            bool inData = !file.StartsWith("StreamingAssets/", StringComparison.Ordinal);
            foreach (var x in Data.Subprograms(shader).Where(x => x.Sub.Platform == ShaderCompilerPlatform.Metal))
                items.Add(new Item(index, Data.NameOf(shader), x.Id, x.Sub.Stage, x.Sub.Keywords, x.Sub.BlobIndex, MetalProgram.Read(blobs.Table!.Get(x.Sub.BlobIndex)), inData));
            index++;
        }
        return items;
    }

    /// Each pass's pipelines as the player selects programs: for every fragment variant, the
    /// vertex variant VariantSelection picks with the fragment's keywords enabled; then for every
    /// vertex variant left out, the fragment variant picked with its keywords.
    static List<(Item Vertex, Item Fragment)> Pair(List<Item> items)
    {
        var result = new List<(Item, Item)>();
        foreach (var pass in items.GroupBy(i => (i.Shader, i.Pass)))
        {
            var vertex = pass.Where(i => i.Program.IsVertex).ToArray();
            var fragment = pass.Where(i => !i.Program.IsVertex).ToArray();
            if (vertex.Length == 0 || fragment.Length == 0) continue;
            var pairs = new HashSet<(Item, Item)>();
            foreach (var f in fragment)
            {
                int v = VariantSelection.SelectIndex<Item>(vertex, i => i.Keywords, k => f.Keywords.Contains(k));
                pairs.Add((vertex[v], f));
            }
            foreach (var v in vertex.Where(v => !pairs.Any(p => p.Item1 == v)))
            {
                int f = VariantSelection.SelectIndex<Item>(fragment, i => i.Keywords, k => v.Keywords.Contains(k));
                pairs.Add((v, fragment[f]));
            }
            result.AddRange(pairs);
        }
        return result;
    }

    /// MTLVertexFormat of an MSL attribute type (0 for none).
    public static int VertexFormat(string type) => type switch
    {
        "float" => 28,
        "float2" => 29,
        "float3" => 30,
        "float4" => 31,
        "half" => 53,
        "half2" => 25,
        "half3" => 26,
        "half4" => 27,
        "int" => 32,
        "int2" => 33,
        "int3" => 34,
        "int4" => 35,
        "uint" => 36,
        "uint2" => 37,
        "uint3" => 38,
        "uint4" => 39,
        _ => 0,
    };

    /// The size of a vertex format's element in bytes.
    public static int VertexSize(string type) => (type.StartsWith("half", StringComparison.Ordinal) ? 2 : 4) * (char.IsDigit(type[^1]) ? type[^1] - '0' : 1);

    /// MTLPixelFormat of a color output's MSL type (0 for none).
    public static int ColorFormat(string type) => type switch
    {
        "float" or "float2" or "float3" or "float4" or "half" or "half2" or "half3" or "half4" => 70, // RGBA8Unorm
        "int" or "int2" or "int3" or "int4" => 124, // RGBA32Sint
        "uint" or "uint2" or "uint3" or "uint4" => 123, // RGBA32Uint
        _ => 0,
    };
}

/// The Metal side of `run`.
static unsafe class MetalRun
{
    const string MetalFramework = "/System/Library/Frameworks/Metal.framework/Metal";

    [System.Runtime.InteropServices.DllImport(MetalFramework)]
    static extern IntPtr MTLCreateSystemDefaultDevice();

    const int DataTypeUInt = 33, DataTypeBool = 53, Depth32Float = 252, TopologyClassTriangle = 3;

    sealed record Compiled(IntPtr Library, double Ms, string? Error);

    public static int Run(List<Item> items, List<(Item Vertex, Item Fragment)> pipelines, int problems)
    {
        var device = MTLCreateSystemDefaultDevice();
        if (device == 0) { Console.WriteLine("  FAIL  no Metal device"); return 1; }
        Console.WriteLine($"device: {MacProbe.Objc.Str(MacProbe.Objc.Get(device, "name"))}, {Environment.ProcessorCount} CPUs");

        // Libraries: each distinct source once, on every CPU (MTLDevice is thread-safe).
        var sources = items.Select(i => i.Program.Source).Distinct(StringComparer.Ordinal).ToList();
        var libraries = new ConcurrentDictionary<string, Compiled>(StringComparer.Ordinal);
        var wall = Stopwatch.StartNew();
        Parallel.ForEach(sources, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, source =>
        {
            var pool = MacProbe.Objc.objc_autoreleasePoolPush();
            try
            {
                var options = MacProbe.Objc.New("MTLCompileOptions");
                MacProbe.Objc.SetBool(options, "setPreserveInvariance:", true);
                IntPtr error = 0;
                var watch = Stopwatch.StartNew();
                var library = MacProbe.Objc.Get(device, "newLibraryWithSource:options:error:", MacProbe.Objc.NSString(source), options, (IntPtr)(&error));
                libraries[source] = new Compiled(library, watch.Elapsed.TotalMilliseconds, library == 0 ? MacProbe.Objc.Error(error) : null);
            }
            finally { MacProbe.Objc.objc_autoreleasePoolPop(pool); }
        });
        double compileWall = wall.Elapsed.TotalSeconds;
        var times = libraries.Values.Select(c => c.Ms).Order().ToArray();
        int libraryFailures = libraries.Values.Count(c => c.Library == 0);
        Console.WriteLine($"libraries: {sources.Count - libraryFailures} of {sources.Count} distinct sources compiled in {compileWall:F1} s on {Environment.ProcessorCount} threads " +
            $"(per library: median {times[times.Length / 2]:F0} ms, 90th percentile {times[times.Length * 9 / 10]:F0} ms, max {times[^1]:F0} ms, sum {times.Sum() / 1000:F1} s)");

        // Functions: each program's xlatMtlMain, specialized with the constants it declares.
        var functions = new Dictionary<Item, IntPtr>();
        var failures = new List<string>();
        wall.Restart();
        foreach (var item in items)
        {
            var compiled = libraries[item.Program.Source];
            if (compiled.Library == 0) { failures.Add($"compile  {item.Name}: {FirstLines(compiled.Error)}"); continue; }
            var pool = MacProbe.Objc.objc_autoreleasePoolPush();
            try
            {
                var name = MacProbe.Objc.NSString(item.Program.EntryPoint);
                var used = Check.Constants(item.Program.Source).ToList();
                IntPtr function, error = 0;
                if (used.Count == 0) function = MacProbe.Objc.Get(compiled.Library, "newFunctionWithName:", name);
                else
                {
                    var values = MacProbe.Objc.New("MTLFunctionConstantValues");
                    uint remap = 0x76543210;
                    byte baseInstance = 0;
                    if (used.Contains(Check.RemapConstant)) MacProbe.Objc.Set(values, "setConstantValue:type:atIndex:", (IntPtr)(&remap), DataTypeUInt, Check.RemapConstant);
                    if (used.Contains(Check.BaseInstanceConstant)) MacProbe.Objc.Set(values, "setConstantValue:type:atIndex:", (IntPtr)(&baseInstance), DataTypeBool, Check.BaseInstanceConstant);
                    function = MacProbe.Objc.Get(compiled.Library, "newFunctionWithName:constantValues:error:", name, values, (IntPtr)(&error));
                }
                if (function == 0) failures.Add($"function {item.Name}: {(error == 0 ? "no function " + item.Program.EntryPoint : FirstLines(MacProbe.Objc.Error(error)))}");
                else functions[item] = function;
            }
            finally { MacProbe.Objc.objc_autoreleasePoolPop(pool); }
        }
        double functionTime = wall.Elapsed.TotalSeconds;
        Console.WriteLine($"functions: {functions.Count} of {items.Count} programs in {functionTime:F1} s");

        // Pipelines.
        int built = 0;
        var pipelineTimes = new List<double>();
        wall.Restart();
        foreach (var (vertex, fragment) in pipelines)
        {
            if (!functions.TryGetValue(vertex, out var vf) || !functions.TryGetValue(fragment, out var ff)) continue;
            var pool = MacProbe.Objc.objc_autoreleasePoolPush();
            try
            {
                var pd = MacProbe.Objc.New("MTLRenderPipelineDescriptor");
                MacProbe.Objc.Set(pd, "setVertexFunction:", vf);
                MacProbe.Objc.Set(pd, "setFragmentFunction:", ff);
                var vd = MacProbe.Objc.Get(MacProbe.Objc.Class("MTLVertexDescriptor"), "vertexDescriptor");
                var attributes = MacProbe.Objc.Get(vd, "attributes");
                var layouts = MacProbe.Objc.Get(vd, "layouts");
                var channels = vertex.Program.Inputs.ToDictionary(i => i.Attribute, i => i.Channel);
                foreach (var (n, type) in Check.Attributes(vertex.Program.Source))
                {
                    int buffer = 30 - channels.GetValueOrDefault(n, n);
                    var a = MacProbe.Objc.Index(attributes, n);
                    MacProbe.Objc.Set(a, "setFormat:", Check.VertexFormat(type));
                    MacProbe.Objc.Set(a, "setOffset:", 0);
                    MacProbe.Objc.Set(a, "setBufferIndex:", buffer);
                    MacProbe.Objc.Set(MacProbe.Objc.Index(layouts, buffer), "setStride:", (Check.VertexSize(type) + 3) & ~3);
                }
                MacProbe.Objc.Set(pd, "setVertexDescriptor:", vd);
                var colors = MacProbe.Objc.Get(pd, "colorAttachments");
                foreach (var (index, type) in Check.Colors(fragment.Program.Source))
                    MacProbe.Objc.Set(MacProbe.Objc.Index(colors, index), "setPixelFormat:", Check.ColorFormat(type));
                MacProbe.Objc.Set(pd, "setDepthAttachmentPixelFormat:", Depth32Float);
                if (vertex.Program.Source.Contains("render_target_array_index", StringComparison.Ordinal))
                    MacProbe.Objc.Set(pd, "setInputPrimitiveTopology:", TopologyClassTriangle);
                IntPtr error = 0;
                var watch = Stopwatch.StartNew();
                var state = MacProbe.Objc.Get(device, "newRenderPipelineStateWithDescriptor:error:", pd, (IntPtr)(&error));
                pipelineTimes.Add(watch.Elapsed.TotalMilliseconds);
                if (state == 0) failures.Add($"pipeline {vertex.ShaderName} {vertex.Pass} vertex blob {vertex.Blob} [{Data.KeywordKey(vertex.Keywords)}] + fragment blob {fragment.Blob} [{Data.KeywordKey(fragment.Keywords)}]: {FirstLines(MacProbe.Objc.Error(error))}");
                else
                {
                    built++;
                    MacProbe.Objc.Get(state, "release");
                }
                MacProbe.Objc.Get(pd, "release");
            }
            finally { MacProbe.Objc.objc_autoreleasePoolPop(pool); }
        }
        var pt = pipelineTimes.Order().ToArray();
        Console.WriteLine($"pipelines: {built} of {pipelines.Count} built in {wall.Elapsed.TotalSeconds:F1} s" +
            (pt.Length > 0 ? $" (median {pt[pt.Length / 2]:F1} ms, max {pt[^1]:F0} ms)" : ""));

        foreach (var f in failures) Console.WriteLine("  FAIL  " + f);
        int dataPrograms = items.Count(i => i.InData), dataCompiled = items.Count(i => i.InData && functions.ContainsKey(i));
        Console.WriteLine($"metal-check: data folder {dataCompiled} of {dataPrograms} programs compiled, {(items.Count > dataPrograms ? $"bundles {items.Count(i => !i.InData && functions.ContainsKey(i))} of {items.Count - dataPrograms}, " : "")}" +
            $"{built} of {pipelines.Count} pipelines built, {failures.Count} failure(s), {problems} plan problem(s)");
        return failures.Count == 0 && problems == 0 ? 0 : 1;
    }

    static string FirstLines(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "(no reason given)";
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(" | ", lines.Take(4)) + (lines.Length > 4 ? $" | … ({lines.Length - 4} more lines)" : "");
    }
}
