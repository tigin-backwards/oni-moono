using System.Collections.Generic;
using System.Globalization;

namespace OniMoono.Desktop.Metal
{
    /// What render passes load into and store from tile memory, for the frame counts
    /// (macos-metal.md §15): on Apple's tile-based GPUs every attachment a pass loads is read from
    /// memory at its start and every one it stores is written at its end, which the load and
    /// store actions decide. Counted by bytes (the pass's size, its samples and the format's
    /// bytes a texel), with what could be left out:
    /// - depth stores never read: a depth texture stored by a pass, then cleared by its next
    ///   pass (or made anew) before any pass loaded it or a draw sampled it;
    /// - passes with depth unused: a depth attachment no draw of the pass tested, wrote or
    ///   stenciled (it is loaded or cleared, and stored, for nothing);
    /// - passes ended by a clear: draws, then a clear of the target, which ends the pass (its
    ///   stores are of pixels the clear then replaces).
    /// Device thread only.
    internal sealed class MetalPassTraffic
    {
        public long Loaded, Stored, DepthNeverRead, DepthUnusedPasses, DepthUnusedBytes, EndedByClears, Multisampled, Passes;

        // Depth textures stored and not read since, with the bytes stored.
        readonly Dictionary<nint, long> stored = new();
        nint depth;
        long depthBytes;
        bool depthLoaded, depthUsed;
        int draws;

        /// A pass starts: its colors' bytes (cleared or loaded), its resolve targets' bytes, its
        /// depth texture (0: none) with its bytes, cleared or loaded.
        public void Started(long colorBytes, bool colorCleared, long resolveBytes, nint depthTexture, long bytes, bool depthCleared, bool multisampled)
        {
            Passes++;
            if (multisampled) Multisampled++;
            if (!colorCleared) Loaded += colorBytes;
            Stored += colorBytes + resolveBytes;
            depth = depthTexture;
            depthBytes = bytes;
            depthLoaded = !depthCleared;
            depthUsed = false;
            draws = 0;
            if (depth == 0) return;
            if (depthLoaded)
            {
                Loaded += bytes;
                stored.Remove(depth);
            }
            else if (stored.Remove(depth, out long before)) DepthNeverRead += before;
            Stored += bytes;
        }

        /// A draw of the pass, which tests, writes or stencils its depth attachment or not.
        public void Draw(bool usesDepth)
        {
            draws++;
            depthUsed |= usesDepth;
        }

        /// A clear ends the pass.
        public void EndedByClear()
        {
            if (draws > 0) EndedByClears++;
        }

        public void Ended()
        {
            if (depth == 0) return;
            stored[depth] = depthBytes;
            if (!depthUsed)
            {
                DepthUnusedPasses++;
                DepthUnusedBytes += depthBytes * (depthLoaded ? 2 : 1);
            }
            depth = 0;
        }

        /// A depth texture read (sampled, or made anew: its old contents no one's).
        public void Read(nint texture) => stored.Remove(texture);

        public string Take(int frames)
        {
            var text = string.Create(CultureInfo.InvariantCulture, $"attachments loaded {Loaded / frames / 1000} KB, stored {Stored / frames / 1000} KB, depth stores never read {DepthNeverRead / frames / 1000} KB, "
                       + $"passes with depth unused {DepthUnusedPasses / (double)frames:F1} ({DepthUnusedBytes / frames / 1000} KB), passes ended by clears {EndedByClears / (double)frames:F1}, "
                       + $"multisampled passes {Multisampled / (double)frames:F1}");
            Loaded = Stored = DepthNeverRead = DepthUnusedPasses = DepthUnusedBytes = EndedByClears = Multisampled = Passes = 0;
            return text;
        }
    }
}
