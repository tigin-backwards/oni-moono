using System;
using System.Collections.Generic;
using System.Threading;

namespace OniMoono.Desktop.Metal
{
    /// What the Metal device does when Metal gives it nothing: `newTextureWithDescriptor`,
    /// `newBufferWithLength`, `newDepthStencilStateWithDescriptor`, `newSamplerStateWithDescriptor`,
    /// `newRenderPipelineStateWithDescriptor` without an error, `newLibraryWithSource` without an
    /// error, `commandBuffer`, `renderCommandEncoderWithDescriptor` and `nextDrawable` may return nil
    /// when the GPU runs short of memory (the runner's paravirtual device did, macos-metal.md §18).
    /// Each refusal is counted and logged once per kind, and the device goes on without the object,
    /// as the Vulkan device does when it runs out of memory: a texture keeps the storage it had (a
    /// new one has none and samples as unbound), a draw without its pipeline, depth-stencil state,
    /// render pass or buffers is left out, a sampler falls back to the default one, a frame
    /// without a command buffer or drawable shows nothing new. Nothing refused is remembered: the
    /// next use asks again.
    ///
    /// Fault injection for tests (ONI_METAL_FAIL, comma-separated `NAME:N`, which the test hooks
    /// read and set as Faults; a player without them has no fault): every Nth creation of
    /// that kind is refused, as Metal refuses it. Names: texture-every, buffer-every, depth-every,
    /// sampler-every, pipeline-every, library-every, commandbuffer-every, renderpass-every,
    /// drawable-every.
    internal sealed class MetalRefusals
    {
        public const string Texture = "texture", Buffer = "buffer", DepthStencil = "depth-stencil state", Sampler = "sampler",
            Pipeline = "render pipeline", Library = "library", CommandBuffer = "command buffer", RenderPass = "render pass", Drawable = "drawable";

        /// ONI_METAL_FAIL's names for the kinds.
        static readonly Dictionary<string, string> faultNames = new(StringComparer.Ordinal)
        {
            ["texture-every"] = Texture, ["buffer-every"] = Buffer, ["depth-every"] = DepthStencil, ["sampler-every"] = Sampler,
            ["pipeline-every"] = Pipeline, ["library-every"] = Library, ["commandbuffer-every"] = CommandBuffer,
            ["renderpass-every"] = RenderPass, ["drawable-every"] = Drawable,
        };

        readonly Dictionary<string, int> every = new(StringComparer.Ordinal);
        readonly Dictionary<string, long> calls = new(StringComparer.Ordinal), refused = new(StringComparer.Ordinal);
        readonly Action<string> log;
        long total;

        /// `faults`: ONI_METAL_FAIL's text; `log`: where the first refusal of each kind goes.
        public MetalRefusals(string faults, Action<string> log)
        {
            this.log = log;
            foreach (var token in (faults ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int colon = token.IndexOf(':');
                if (colon > 0 && faultNames.TryGetValue(token[..colon], out var kind) && int.TryParse(token.AsSpan(colon + 1), out int n) && n > 0) every[kind] = n;
            }
        }

        /// The test hooks' faults, before the renderer starts.
        internal static string Faults;

        public static MetalRefusals FromHooks(Action<string> log) => new(Faults, log);

        /// Refusals so far, of every kind.
        public long Total => Interlocked.Read(ref total);

        /// Refusals that count as failed commands: all but the drawables (`nextDrawable` gives
        /// none after its timeout while the window cannot be shown, which is no failure).
        public long Failures => Total - Of(Drawable);

        /// Refusals of one kind so far.
        public long Of(string kind)
        {
            lock (refused) return refused.GetValueOrDefault(kind);
        }

        /// Set once the device has started: the fault injection refuses nothing before (start-up
        /// needs what it makes, and a refusal there fails the device's start).
        public volatile bool Started;

        /// True when this creation of `kind` is to be refused by the fault injection.
        public bool Inject(string kind)
        {
            if (!Started || every.Count == 0 || !every.TryGetValue(kind, out int n)) return false;
            lock (calls)
            {
                long c = calls.GetValueOrDefault(kind) + 1;
                calls[kind] = c;
                return c % n == 0;
            }
        }

        /// `handle` itself; a nil one is a refusal of `kind`, counted, and logged with `detail`
        /// (made only then) when it is the kind's first.
        public nint Check(nint handle, string kind, Func<string> detail)
        {
            if (handle != 0) return handle;
            Note(kind, detail);
            return 0;
        }

        /// A refusal of `kind`: counted, logged when it is the kind's first.
        public void Note(string kind, Func<string> detail)
        {
            Interlocked.Increment(ref total);
            long n;
            lock (refused)
            {
                n = refused.GetValueOrDefault(kind) + 1;
                refused[kind] = n;
            }
            if (n == 1) log?.Invoke($"metal: the device gave no {kind} ({detail?.Invoke() ?? "no detail"}); {Consequence(kind)}. Later refusals are counted, not logged");
        }

        static string Consequence(string kind) => kind switch
        {
            Texture => "the texture keeps the storage it had, or samples as unbound without one",
            Buffer => "the mesh keeps its earlier buffer, or the draw or upload that needed it is left out",
            DepthStencil or Pipeline or RenderPass => "the draw is left out and the next one asks again",
            Sampler => "the texture is sampled with the default sampler",
            Library => "the program's draws are left out",
            CommandBuffer => "the frame's work is not encoded and the next frame asks again",
            Drawable => "the frame is not shown",
            _ => "left out",
        };
    }
}
