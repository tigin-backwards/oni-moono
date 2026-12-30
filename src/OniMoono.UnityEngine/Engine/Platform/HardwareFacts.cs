using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace OniMoono.Engine
{
    /// Hardware facts for crash triage, once at start-up on a thread of their own: the memory
    /// sticks (Windows: the firmware's SMBIOS memory device records, type 17, from
    /// GetSystemFirmwareTable, which needs no administrator rights) with their type, rated and
    /// running speed and voltage, and whether those are above the JEDEC standard (an XMP/EXPO
    /// profile or an overclock, the commonest cause of crashes nothing else explains). Logged as
    /// "[engine] ram: ..."; the memory's type and speed also go to the crash window's details
    /// after the RAM size ("32 GB DDR4-3600 (XMP/EXPO or OC)"). Linux needs root for the sticks
    /// (dmidecode), so the line says so; macOS logs nothing.
    [RunsRarely("once, for the log's hardware lines")]
    internal static class HardwareFacts
    {
        /// One memory device record (a slot); SizeMb 0: an empty slot, -1: unknown. Speeds MT/s
        /// and voltage mV, 0 unknown; strings null when missing or a placeholder.
        internal sealed class MemoryDevice
        {
            public long SizeMb;
            public int Type, Speed, ConfiguredSpeed, ConfiguredMv;
            public string Manufacturer, PartNumber;
        }

        /// The facts, logged from a background thread. `describe` gets the crash window's memory
        /// text (Windows), or is never called.
        public static void Start(Action<string> describe)
        {
            var thread = new Thread(() => Run(describe)) { IsBackground = true, Name = "hardware facts", Priority = ThreadPriority.BelowNormal };
            thread.Start();
        }

        static void Run(Action<string> describe)
        {
            try
            {
                var (line, brief) = MemoryFacts();
                if (line != null) EngineLog.Engine("ram: " + line);
                if (!string.IsNullOrEmpty(brief)) describe?.Invoke(brief);
            }
            catch (Exception e)
            {
                EngineLog.Engine($"ram: the memory's details could not be read: {e.GetType().Name}: {e.Message}");
            }
        }

        // ---- memory ---------------------------------------------------------------------------

        static (string Line, string Brief) MemoryFacts()
        {
            if (OperatingSystem.IsWindows())
            {
                var raw = FirmwareTable();
                if (raw == null) return ("the firmware's SMBIOS table could not be read, so the sticks are left out", null);
                return Describe(ParseRawSmbios(raw));
            }
            if (OperatingSystem.IsLinux())
            {
                MachineStats.SystemMemory(out _, out long total, out _, out _);
                var edac = LinuxEdac("/sys/devices/system/edac/mc");
                return ((total > 0 ? Gb(total >> 20) + " in all" : "the total is unknown")
                    + (edac != null ? "; EDAC: " + edac : "") + "; the sticks' type and speed need root to read (dmidecode), so they are left out", null);
            }
            return (null, null);
        }

        /// Linux's EDAC view of the DIMMs when a memory controller driver is loaded (often only
        /// with ECC): "2 × 16 GB Unbuffered-DDR4"; null without one.
        internal static string LinuxEdac(string dir)
        {
            if (!Directory.Exists(dir)) return null;
            var sticks = new List<(long Mb, string Type)>();
            foreach (var mc in Directory.GetDirectories(dir, "mc*"))
                foreach (var dimm in Directory.GetDirectories(mc).Where(d => Path.GetFileName(d).StartsWith("dimm", StringComparison.Ordinal) || Path.GetFileName(d).StartsWith("rank", StringComparison.Ordinal)))
                {
                    long.TryParse(ReadTrimmed(Path.Combine(dimm, "size")), out long mb);
                    if (mb <= 0) continue;
                    sticks.Add((mb, ReadTrimmed(Path.Combine(dimm, "dimm_mem_type")) ?? "?"));
                }
            if (sticks.Count == 0) return null;
            return string.Join(", ", sticks.GroupBy(s => s).Select(g => $"{g.Count()} × {Gb(g.Key.Mb)} {g.Key.Type}"));
        }

        static string ReadTrimmed(string path)
        {
            try { return File.Exists(path) ? File.ReadAllText(path).Trim() : null; }
            catch (Exception) { return null; }
        }

        static byte[] FirmwareTable()
        {
            const uint Rsmb = 0x52534D42; // 'RSMB'
            uint size = GetSystemFirmwareTable(Rsmb, 0, null, 0);
            if (size == 0 || size > 1 << 24) return null;
            var buffer = new byte[size];
            uint got = GetSystemFirmwareTable(Rsmb, 0, buffer, size);
            if (got == 0 || got > size) return null;
            return got == size ? buffer : buffer.AsSpan(0, (int)got).ToArray();
        }

        [DllImport("kernel32")] static extern uint GetSystemFirmwareTable(uint provider, uint id, byte[] buffer, uint size);

        /// GetSystemFirmwareTable('RSMB')'s RawSMBIOSData: four version bytes and the table's
        /// length (uint32), then the table.
        internal static List<MemoryDevice> ParseRawSmbios(ReadOnlySpan<byte> raw)
        {
            if (raw.Length < 8) return [];
            int length = (int)Math.Min(BitConverter.ToUInt32(raw.Slice(4, 4)), (uint)(raw.Length - 8));
            return ParseSmbios(raw.Slice(8, length));
        }

        /// The memory device records (type 17) of an SMBIOS table, empty slots included (SizeMb
        /// 0). Each structure is a header (type, length, handle), its formatted fields, then its
        /// strings, each NUL-ended, with one more NUL after the last (two NULs when there are
        /// none). A record shorter than its version's fields leaves the missing ones unknown.
        internal static List<MemoryDevice> ParseSmbios(ReadOnlySpan<byte> table)
        {
            var devices = new List<MemoryDevice>();
            int at = 0;
            while (at + 4 <= table.Length)
            {
                int type = table[at], length = table[at + 1];
                if (length < 4 || at + length > table.Length) break;
                // The strings: from the formatted area's end to a double NUL.
                int strings = at + length, end = strings;
                while (end + 1 < table.Length && (table[end] != 0 || table[end + 1] != 0)) end++;
                if (end + 1 >= table.Length) end = table.Length - 2;
                if (type == 17) devices.Add(MemoryRecord(table.Slice(at, length), table.Slice(strings, Math.Max(0, end - strings + 1))));
                if (type == 127) break;
                at = end + 2;
            }
            return devices;
        }

        static int Byte(ReadOnlySpan<byte> f, int offset) => offset < f.Length ? f[offset] : 0;
        static int Word(ReadOnlySpan<byte> f, int offset) => offset + 2 <= f.Length ? BitConverter.ToUInt16(f.Slice(offset, 2)) : 0;
        static long Dword(ReadOnlySpan<byte> f, int offset) => offset + 4 <= f.Length ? BitConverter.ToUInt32(f.Slice(offset, 4)) : 0;

        static MemoryDevice MemoryRecord(ReadOnlySpan<byte> f, ReadOnlySpan<byte> strings)
        {
            var d = new MemoryDevice();
            int size = Word(f, 0x0C);
            d.SizeMb = f.Length < 0x0E ? -1
                : size == 0 ? 0
                : size == 0xFFFF ? -1
                : size == 0x7FFF ? (f.Length >= 0x20 ? Dword(f, 0x1C) & 0x7FFFFFFF : -1)
                : (size & 0x8000) != 0 ? Math.Max(1, (size & 0x7FFF) / 1024)
                : size;
            d.Type = Byte(f, 0x12);
            d.Speed = Word(f, 0x15);
            if (d.Speed == 0xFFFF) d.Speed = (int)(Dword(f, 0x54) & 0x7FFFFFFF);
            d.ConfiguredSpeed = Word(f, 0x20);
            if (d.ConfiguredSpeed == 0xFFFF) d.ConfiguredSpeed = (int)(Dword(f, 0x58) & 0x7FFFFFFF);
            d.ConfiguredMv = Word(f, 0x26);
            d.Manufacturer = Maker(Clean(String(strings, Byte(f, 0x17))));
            d.PartNumber = Clean(String(strings, Byte(f, 0x1A)));
            return d;
        }

        /// The structure's string number `index` (1-based; 0: none), or null.
        static string String(ReadOnlySpan<byte> strings, int index)
        {
            if (index == 0) return null;
            int at = 0;
            for (int i = 1; at < strings.Length; i++)
            {
                int end = strings.Slice(at).IndexOf((byte)0);
                if (end < 0) end = strings.Length - at;
                if (end == 0) return null;
                if (i == index) return Encoding.ASCII.GetString(strings.Slice(at, end));
                at += end + 1;
            }
            return null;
        }

        static readonly string[] Placeholders =
        [
            "unknown", "undefined", "not specified", "not available", "none", "n/a", "na", "empty", "[empty]", "no dimm",
            "to be filled by o.e.m.", "default string", "manufacturer", "part number", "partnum", "part num", "module part number",
        ];

        /// A firmware string without padding or control characters; null for a placeholder
        /// ("Unknown", "NO DIMM", "Manufacturer00", all zeros, ...).
        internal static string Clean(string s)
        {
            if (s == null) return null;
            var sb = new StringBuilder(s.Length);
            foreach (char c in s) sb.Append(c < 0x20 || c > 0x7E ? ' ' : c);
            var t = sb.ToString().Trim();
            if (t.All(c => c is '0' or ' ') || t.All(c => c is 'F' or 'f' or ' ')) return null;
            var lower = t.ToLowerInvariant().TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9', ' ', '_');
            if (Array.IndexOf(Placeholders, lower) >= 0 || Array.IndexOf(Placeholders, t.ToLowerInvariant()) >= 0) return null;
            return t;
        }

        /// The maker's name for the JEDEC IDs firmware often gives in place of one (bank and
        /// code as four hexadecimal digits); other text as it is.
        internal static string Maker(string s) => s?.ToUpperInvariant() switch
        {
            null => null,
            "80CE" or "CE00" or "00CE" => "Samsung",
            "80AD" or "AD00" or "00AD" => "SK Hynix",
            "802C" or "2C00" or "002C" => "Micron",
            "859B" or "059B" or "9B05" => "Crucial",
            "0198" or "8198" or "9801" => "Kingston",
            "029E" or "829E" or "9E02" => "Corsair",
            "04CD" or "84CD" or "CD04" => "G.Skill",
            "04CB" or "84CB" or "CB04" => "ADATA",
            "0B4E" or "8B4E" => "Teamgroup",
            _ => s,
        };

        /// SMBIOS's memory type names (7.18.2) for the types a game's PC has.
        internal static string TypeName(int type) => type switch
        {
            0x12 => "DDR",
            0x13 or 0x14 => "DDR2",
            0x18 => "DDR3",
            0x1A => "DDR4",
            0x1B => "LPDDR",
            0x1C => "LPDDR2",
            0x1D => "LPDDR3",
            0x1E => "LPDDR4",
            0x22 => "DDR5",
            0x23 => "LPDDR5",
            0x20 => "HBM",
            0x21 => "HBM2",
            0x24 => "HBM3",
            0x0F => "SDRAM",
            _ => null,
        };

        /// The fastest JEDEC standard speed, MT/s, of a type; 0: not judged (LPDDR is soldered and
        /// runs as the maker set it). DDR3's bins end at 2133, DDR4's at 3200; DDR5's go on to
        /// 8800 (JESD79-5C), but desktop processors and modules sold at JEDEC speeds stop at 6400,
        /// so faster DDR5 is a profile or an overclock.
        internal static int StandardSpeed(int type) => type switch
        {
            0x12 => 400,
            0x13 or 0x14 => 1066,
            0x18 => 2133,
            0x1A => 3200,
            0x22 => 6400,
            _ => 0,
        };

        /// The JEDEC voltage, mV, of a type (DDR3: 1.5 V, DDR3L's 1.35 V is below it; DDR4 1.2 V;
        /// DDR5 1.1 V); 0: not judged. XMP and EXPO profiles raise it (DDR4 to 1.35 V, DDR5 to
        /// 1.25-1.45 V), so it also tells a DDR5 profile at 6000 MT/s, a JEDEC speed.
        internal static int StandardMv(int type) => type switch
        {
            0x18 => 1500,
            0x1A => 1200,
            0x22 => 1100,
            _ => 0,
        };

        /// A running voltage this much over the standard one is a profile's.
        const int VoltageMarginMv = 50;

        static bool FastSpeed(MemoryDevice d) => StandardSpeed(d.Type) > 0 && d.ConfiguredSpeed > StandardSpeed(d.Type);
        static bool HighVoltage(MemoryDevice d) => StandardMv(d.Type) > 0 && d.ConfiguredMv > StandardMv(d.Type) + VoltageMarginMv;

        /// The log line's text and the crash window's ("DDR4-3600 (XMP/EXPO or OC)") for the
        /// records; the window's is null when there is nothing to add to the RAM size.
        internal static (string Line, string Brief) Describe(IReadOnlyList<MemoryDevice> all)
        {
            var c = CultureInfo.InvariantCulture;
            var sticks = all.Where(d => d.SizeMb != 0).ToList();
            if (sticks.Count == 0) return (all.Count == 0 ? "the firmware lists no memory devices" : $"the firmware lists {all.Count} empty slot(s) and no sticks", null);
            var groups = sticks.GroupBy(d => (d.SizeMb, d.Type, d.Speed, d.ConfiguredSpeed, d.ConfiguredMv, Maker: d.Manufacturer?.ToUpperInvariant(), Part: d.PartNumber?.ToUpperInvariant()))
                .Select(g => g.ToList()).ToList();
            var line = new StringBuilder();
            long total = sticks.Sum(d => Math.Max(0, d.SizeMb));
            line.Append(c, $"{Gb(total)} in {sticks.Count} of {all.Count} slots");
            var mixed = Mixed(sticks);
            if (mixed.Count > 0) line.Append(", mixed sticks (").Append(string.Join(", ", mixed)).Append(" differ)");
            line.Append(": ");
            for (int i = 0; i < groups.Count; i++)
            {
                if (i > 0) line.Append("; ");
                line.Append(Group(groups[i]));
            }
            // The crash window's: the first type and the fastest running speed.
            var type = TypeName(sticks[0].Type);
            int running = sticks.Max(d => d.ConfiguredSpeed);
            var brief = new StringBuilder();
            if (type != null) brief.Append(type);
            if (running > 0) brief.Append(brief.Length > 0 ? "-" : "").Append(running.ToString(c)).Append(type == null ? " MT/s" : "");
            var notes = new List<string>();
            if (sticks.Any(d => FastSpeed(d) || HighVoltage(d))) notes.Add("XMP/EXPO or OC");
            if (mixed.Count > 0) notes.Add("mixed sticks");
            if (notes.Count > 0) brief.Append(brief.Length > 0 ? " " : "").Append('(').Append(string.Join(", ", notes)).Append(')');
            return (line.ToString(), brief.Length > 0 ? brief.ToString() : null);
        }

        /// What differs between the sticks: "part numbers", "speeds", ... (unknown values aside).
        static List<string> Mixed(List<MemoryDevice> sticks)
        {
            var differ = new List<string>();
            static bool Differs<T>(IEnumerable<T> values) => values.Distinct().Skip(1).Any();
            if (Differs(sticks.Select(d => d.Type).Where(t => t != 0 && t != 2))) differ.Add("types");
            if (Differs(sticks.Select(d => d.SizeMb).Where(s => s > 0))) differ.Add("sizes");
            if (Differs(sticks.Select(d => d.Speed).Where(s => s > 0)) || Differs(sticks.Select(d => d.ConfiguredSpeed).Where(s => s > 0))) differ.Add("speeds");
            if (Differs(sticks.Select(d => d.Manufacturer?.ToUpperInvariant()).Where(s => s != null))) differ.Add("makers");
            if (Differs(sticks.Select(d => d.PartNumber?.ToUpperInvariant()).Where(s => s != null))) differ.Add("part numbers");
            return differ;
        }

        /// "2 × 16 GB DDR4 at 3600 MT/s, 1.35 V (rated 3600; above the standard 3200 MT/s and
        /// 1.2 V: XMP/EXPO or overclocked), Corsair CMK16GX4M2B3600C18".
        static string Group(List<MemoryDevice> sticks)
        {
            var c = CultureInfo.InvariantCulture;
            var d = sticks[0];
            var s = new StringBuilder();
            s.Append(c, $"{sticks.Count} × {(d.SizeMb > 0 ? Gb(d.SizeMb) : "? GB")}");
            var type = TypeName(d.Type);
            s.Append(' ').Append(type ?? (d.Type is 0 or 1 or 2 ? "of an unknown type" : $"type 0x{d.Type:X2}"));
            s.Append(d.ConfiguredSpeed > 0 ? string.Format(c, " at {0} MT/s", d.ConfiguredSpeed) : " at an unknown speed");
            if (d.ConfiguredMv > 0) s.Append(c, $", {d.ConfiguredMv / 1000.0:0.0##} V");
            var notes = new List<string>();
            if (d.Speed > 0) notes.Add(string.Format(c, "rated {0}", d.Speed));
            var above = new List<string>();
            if (FastSpeed(d)) above.Add(string.Format(c, "{0} MT/s", StandardSpeed(d.Type)));
            if (HighVoltage(d)) above.Add(string.Format(c, "{0:0.0#} V", StandardMv(d.Type) / 1000.0));
            if (above.Count > 0) notes.Add("above the standard " + string.Join(" and ", above) + ": XMP/EXPO or overclocked");
            if (notes.Count > 0) s.Append(" (").Append(string.Join("; ", notes)).Append(')');
            var name = string.Join(" ", new[] { d.Manufacturer, d.PartNumber }.Where(x => x != null));
            if (name.Length > 0) s.Append(", ").Append(name);
            return s.ToString();
        }

        /// MB as the sticks are sold: "16 GB" (1,024 MB each), "512 MB".
        internal static string Gb(long mb) => mb >= 1024
            ? (mb % 1024 == 0 ? (mb / 1024).ToString(CultureInfo.InvariantCulture) : (mb / 1024.0).ToString("0.#", CultureInfo.InvariantCulture)) + " GB"
            : mb.ToString(CultureInfo.InvariantCulture) + " MB";
    }
}
