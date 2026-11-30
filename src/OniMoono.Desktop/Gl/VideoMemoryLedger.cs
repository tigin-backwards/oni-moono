using System;
using System.Collections.Generic;
using System.Text;

namespace OniMoono.Desktop.Gl
{
    /// Diagnostics (--frame-stats' "video memory" line): the device memory this device has
    /// asked for, by kind (textures by format, render target surfaces, mesh and stream buffers),
    /// with each kind's peak since the last report. The bytes are computed from the formats and
    /// sizes asked for (drivers pad and align on top of them). Any thread, under a lock:
    /// resources are made and freed a few at a time, not per draw.
    internal static class VideoMemoryLedger
    {
        sealed class Entry
        {
            public int Count;
            public long Bytes, Peak;
        }

        static readonly Dictionary<string, Entry> kinds = new();
        static long total, totalPeak;

        /// Adds `bytes` (negative: frees them) and `count` objects to a kind.
        public static void Add(string kind, long bytes, int count)
        {
            if (kind == null || (bytes == 0 && count == 0)) return;
            lock (kinds)
            {
                if (!kinds.TryGetValue(kind, out var e)) kinds[kind] = e = new Entry();
                e.Count += count;
                e.Bytes += bytes;
                if (e.Bytes > e.Peak) e.Peak = e.Bytes;
                total += bytes;
                if (total > totalPeak) totalPeak = total;
            }
        }

        public static long Total
        {
            get { lock (kinds) return total; }
        }

        /// The kind's bytes and object count now (tests).
        internal static (long Bytes, int Count) Of(string kind)
        {
            lock (kinds) return kinds.TryGetValue(kind, out var e) ? (e.Bytes, e.Count) : (0, 0);
        }

        /// "N MiB (peak P) asked for, kind n: x MiB (peak p), ..." with the larger kinds first
        /// (those under 1 MiB now and at their peak are left out); the peaks restart from now.
        public static string Take()
        {
            lock (kinds)
            {
                var list = new List<(string Kind, Entry E)>();
                foreach (var (k, e) in kinds) list.Add((k, e));
                list.Sort((a, b) => b.E.Peak.CompareTo(a.E.Peak));
                var text = new StringBuilder($"{Mib(total)} MiB (peak {Mib(totalPeak)}) asked for");
                foreach (var (k, e) in list)
                {
                    if (e.Peak < 1 << 20) continue;
                    text.Append(", ").Append(k).Append(' ').Append(e.Count).Append(": ").Append(Mib(e.Bytes)).Append(" MiB");
                    if (e.Peak != e.Bytes) text.Append(" (peak ").Append(Mib(e.Peak)).Append(')');
                }
                foreach (var e in kinds.Values) e.Peak = e.Bytes;
                totalPeak = total;
                return text.ToString();
            }
        }

        /// The memory line's part (MemoryLine): "asked for N GB (kind x MB, kind y MB, ...)", the
        /// `top` (at most 3) largest kinds now, found in one pass; the peaks stay as they are.
        public static string Compact(int top)
        {
            top = Math.Clamp(top, 0, 3);
            string k0 = null, k1 = null, k2 = null;
            long b0 = 0, b1 = 0, b2 = 0, all;
            lock (kinds)
            {
                all = total;
                foreach (var (k, e) in kinds)
                {
                    long b = e.Bytes;
                    if (b <= 0) continue;
                    if (b > b0) { (k2, b2) = (k1, b1); (k1, b1) = (k0, b0); (k0, b0) = (k, b); }
                    else if (b > b1) { (k2, b2) = (k1, b1); (k1, b1) = (k, b); }
                    else if (b > b2) { (k2, b2) = (k, b); }
                }
            }
            var text = new StringBuilder("asked for ", 128).Append(OniMoono.Engine.MemoryLine.Bytes(all));
            if (top > 0 && k0 != null)
            {
                text.Append(" (").Append(k0).Append(' ').Append(OniMoono.Engine.MemoryLine.Bytes(b0));
                if (top > 1 && k1 != null) text.Append(", ").Append(k1).Append(' ').Append(OniMoono.Engine.MemoryLine.Bytes(b1));
                if (top > 2 && k2 != null) text.Append(", ").Append(k2).Append(' ').Append(OniMoono.Engine.MemoryLine.Bytes(b2));
                text.Append(')');
            }
            return text.ToString();
        }

        static string Mib(long bytes) => (bytes / 1048576.0).ToString("F0", System.Globalization.CultureInfo.InvariantCulture);

        /// Tests: forgets everything.
        internal static void Reset()
        {
            lock (kinds)
            {
                kinds.Clear();
                total = totalPeak = 0;
            }
        }
    }
}
