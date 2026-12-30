using System;
using System.Collections.Generic;
using System.Linq;
using OniMoono.Desktop.Gl;
using OniMoono.Engine;
using OniMoono.Engine.Rendering;

namespace OniMoono.Desktop.Metal
{
    /// --check-shaders on Metal (the M10 exit's first criterion, kept in the device): every Metal
    /// subprogram of every pass of every loaded shader is made a function in the program the draw
    /// path builds for its keywords (each vertex variant with the fragment variant its keywords
    /// select, and the reverse, as tools/MetalCheck pairs them), and each program gets a render
    /// pipeline as a draw makes it: every mesh channel present, each color output an attachment
    /// (RGBA8Unorm, or RGBA32Sint/RGBA32Uint for an integer output), a Depth32Float_Stencil8 depth
    /// and stencil, blending off. The libraries are compiled first on every CPU (MTLDevice is
    /// thread-safe), as a warm-up would. Counted: subprograms, programs, pipelines, failures.
    internal sealed unsafe partial class MetalDevice
    {
        /// --check-shaders: WarmupShaders checks every program (else it does nothing).
        public static bool CheckPrograms;

        /// Failures of the last check (programs or pipelines not built, subprograms in no program).
        public static int CheckFailures;

        [RunsRarely("for a check from the command line")]
        public override void WarmupShaders()
        {
            if (!CheckPrograms) return;
            var shaders = new List<ShaderNative>();
            foreach (var native in ObjectTable.Snapshot())
                if (native is ShaderNative shader && shader.HasProgramsFor(ShaderNative.MetalPlatform)) shaders.Add(shader);
                else if (native is ShaderNative other) EngineLog.Engine($"metal check: '{other.ShaderName}' has no Metal programs");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            // The distinct sources compiled first, in parallel.
            var sources = new HashSet<string>(StringComparer.Ordinal);
            var entries = new HashSet<(ShaderNative, int)>();
            foreach (var shader in shaders)
            {
                var programs = shader.ProgramsFor(ShaderNative.MetalPlatform);
                foreach (var sub in shader.SubShaders)
                    foreach (var pass in sub.Passes)
                        foreach (var v in pass.MetalVertexVariants.Concat(pass.MetalFragmentVariants))
                        {
                            entries.Add((shader, v.BlobIndex));
                            sources.Add(programs.Metal(v.BlobIndex).Source);
                        }
            }
            System.Threading.Tasks.Parallel.ForEach(sources, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
                source => MetalPrograms.Library(Device, source, "(warm-up)"));
            double compileSeconds = watch.Elapsed.TotalSeconds;
            int programsBuilt = 0, pipelines = 0, failures = 0;
            var built = new HashSet<(ShaderNative, int)>();
            worker.Call(() =>
            {
                var full = new MeshLayout { ByteColors = true };
                full.Components[(int)Channel.Position] = 3;
                full.Components[(int)Channel.Normal] = 3;
                full.Components[(int)Channel.Tangent] = 4;
                full.Components[(int)Channel.Color] = 4;
                for (int c = (int)Channel.Uv0; c <= (int)Channel.Uv7; c++) full.Components[c] = 2;
                long fullKey = Vulkan.VkPipelines.LayoutKey(full);
                var formats = new nint[8];
                foreach (var shader in shaders)
                    foreach (int key in MetalPrograms.AllKeys(shader))
                    {
                        var p = MetalPrograms.Get(Device, shader, key);
                        if (p.Mtl is not { } mtl)
                        {
                            failures++;
                            continue;
                        }
                        livePrograms.Add(mtl);
                        programsBuilt++;
                        foreach (var part in mtl.Coverage.Split(' '))
                            if (part.StartsWith("vs#", StringComparison.Ordinal) || part.StartsWith("fs#", StringComparison.Ordinal)) built.Add((shader, int.Parse(part.AsSpan(3))));
                        Array.Clear(formats);
                        for (int i = 0; i < mtl.OutputKinds.Length; i++)
                            formats[i] = mtl.OutputKinds[i] switch { 'i' => Mtl.RGBA32Sint, 'u' => Mtl.RGBA32Uint, '\0' => 0, _ => Mtl.RGBA8Unorm };
                        var pk = new MetalPipelineKey(fullKey, 0, (int)Mtl.Depth32FloatStencil8, (int)Mtl.Depth32FloatStencil8, 1, 1, 0, 1, 0, 0, 0, 15, 0);
                        var state = MakePipeline(mtl, pk, full, formats, mtl.OutputKinds.Length, out string error);
                        if (state == 0)
                        {
                            failures++;
                            EngineLog.Engine($"metal check: no pipeline for {mtl.Coverage}: {MetalPrograms.FirstLines(error)}");
                            Console.WriteLine($"  FAIL pipeline {mtl.Coverage}: {MetalPrograms.FirstLines(error)}");
                        }
                        else
                        {
                            pipelines++;
                            ObjC.Release(ref state);
                        }
                    }
                return 0;
            });
            int unbuilt = 0;
            foreach (var e in entries)
                if (!built.Contains(e))
                {
                    unbuilt++;
                    EngineLog.Engine($"metal check: '{e.Item1.ShaderName}' subprogram #{e.Item2} is in no program built");
                }
            CheckFailures = failures + unbuilt + MetalPrograms.Failures;
            string line = $"metal check: {shaders.Count} shaders, {entries.Count} Metal subprograms ({entries.Count - unbuilt} in built programs), {sources.Count} distinct MSL sources compiled in {compileSeconds:F1} s, "
                          + $"{programsBuilt} programs, {pipelines} pipelines, {MetalPrograms.Failures} program or library failures, {MetalPrograms.Refused} refused, {failures} not built in all, {unbuilt} subprograms in no program";
            EngineLog.Engine(line);
            Console.WriteLine(line);
        }
    }
}
