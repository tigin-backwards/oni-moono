using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using OniMoono.Engine;
using static OniMoono.Desktop.Metal.ObjC;

namespace OniMoono.Desktop.Metal
{
    /// ONI_METAL_PASS_LOG=1, for profiling on a Mac (macos-metal.md §20): each render pass's
    /// encoder is labeled with its index in the frame and its target, which Instruments' Metal
    /// System Trace shows in place of "Render Command N", and every 600th frame's passes are
    /// logged: target, size, attachments (MTLPixelFormat, bytes a texel, cleared or loaded),
    /// draws, indices and the programs drawn most. Device thread only; off, it costs a flag test
    /// a pass and a draw.
    [RunsRarely("with the pass log on")]
    internal sealed class MetalPassLog
    {
        public static readonly bool On = Environment.GetEnvironmentVariable("ONI_METAL_PASS_LOG") == "1";

        const int Every = 600;

        int index;
        bool recording;
        readonly StringBuilder text = new();
        // The open pass, while recording.
        string pass;
        int draws;
        long indices;
        readonly Dictionary<string, int> programs = new();

        /// A pass starts on `encoder`, labeled (always) and described (when recording).
        public void Started(nint encoder, string target, Func<string> attachments)
        {
            Call(encoder, S.setLabel, NSString(string.Create(CultureInfo.InvariantCulture, $"#{index} {target}")));
            if (recording)
            {
                pass = string.Create(CultureInfo.InvariantCulture, $"#{index} {target}: {attachments()}");
                draws = 0;
                indices = 0;
                programs.Clear();
            }
            index++;
        }

        public void Draw(string program, long count)
        {
            if (!recording || pass == null) return;
            draws++;
            indices += count;
            programs[program] = programs.GetValueOrDefault(program) + 1;
        }

        public void Ended()
        {
            if (!recording || pass == null) return;
            var top = string.Join(", ", programs.OrderByDescending(p => p.Value).Take(4).Select(p => $"{p.Key} {p.Value}"));
            text.Append(CultureInfo.InvariantCulture, $"  {pass}; draws {draws}, indices {indices}{(top.Length > 0 ? "; " + top : "")}\n");
            pass = null;
        }

        /// The frame is presented: its passes logged when it was recorded; the next one recorded
        /// every 600 frames.
        public void FrameEnded(int frame)
        {
            if (recording && text.Length > 0) EngineLog.Engine($"metal: the passes of frame {frame}:\n{text.ToString().TrimEnd('\n')}");
            text.Clear();
            pass = null;
            index = 0;
            recording = frame > 0 && (frame + 1) % Every == 0;
        }
    }
}
