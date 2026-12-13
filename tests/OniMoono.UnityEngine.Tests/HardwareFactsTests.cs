using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OniMoono.Engine;
using Xunit;

namespace OniMoono.Tests
{
    /// The hardware facts (HardwareFacts): SMBIOS memory device records read from byte fixtures,
    /// and the log line and crash window text made of them.
    public class HardwareFactsTests
    {
        /// A type 17 record: SMBIOS 3.3's 0x5C bytes (or `length`), the fields given, then the
        /// strings (manufacturer 1, part number 2, the locator 3).
        static byte[] Record(int sizeMb, int type, int speed, int configured, int mv, string maker, string part, int length = 0x5C,
            long extendedSize = 0, long extendedSpeed = 0, long extendedConfigured = 0, string locator = "DIMM_A1")
        {
            var f = new byte[length];
            f[0] = 17;
            f[1] = (byte)length;
            f[2] = 0x40;
            void Word(int at, int v) { if (at + 2 <= length) BitConverter.GetBytes((ushort)v).CopyTo(f, at); }
            void Dword(int at, long v) { if (at + 4 <= length) BitConverter.GetBytes((uint)v).CopyTo(f, at); }
            Word(0x08, 64);
            Word(0x0A, 64);
            Word(0x0C, sizeMb);
            f[0x0E] = 0x09; // DIMM
            if (length > 0x10) f[0x10] = 3;
            if (length > 0x12) f[0x12] = (byte)type;
            Word(0x15, speed);
            if (length > 0x17) f[0x17] = 1;
            if (length > 0x1A) f[0x1A] = 2;
            Dword(0x1C, extendedSize);
            Word(0x20, configured);
            Word(0x22, mv);
            Word(0x24, mv);
            Word(0x26, mv);
            Dword(0x54, extendedSpeed);
            Dword(0x58, extendedConfigured);
            var strings = Encoding.ASCII.GetBytes((maker ?? "") + "\0" + (part ?? "") + "\0" + locator + "\0\0");
            return f.Concat(strings).ToArray();
        }

        /// A structure of another type with no strings (two NULs after it).
        static byte[] Other(int type, int length) => new byte[length].Select((b, i) => i == 0 ? (byte)type : i == 1 ? (byte)length : b).Concat(new byte[2]).ToArray();

        static byte[] Raw(params byte[][] structures)
        {
            var table = structures.SelectMany(s => s).Concat(Other(127, 4)).ToArray();
            return new byte[] { 0, 3, 3, 0 }.Concat(BitConverter.GetBytes((uint)table.Length)).Concat(table).ToArray();
        }

        static (string Line, string Brief) Facts(params byte[][] structures) => HardwareFacts.Describe(HardwareFacts.ParseRawSmbios(Raw(structures)));

        [Fact]
        public void XmpPairInFourSlots()
        {
            var stick = Record(16384, 0x1A, 3600, 3600, 1350, "Corsair", "CMK16GX4M2B3600C18      ");
            var empty = Record(0, 0x02, 0, 0, 0, "Unknown", "NO DIMM");
            var (line, brief) = Facts(Other(0, 0x1A), stick, empty, stick, empty);
            Assert.Equal("32 GB in 2 of 4 slots: 2 × 16 GB DDR4 at 3600 MT/s, 1.35 V (rated 3600; above the standard 3200 MT/s and 1.2 V: XMP/EXPO or overclocked), Corsair CMK16GX4M2B3600C18", line);
            Assert.Equal("DDR4-3600 (XMP/EXPO or OC)", brief);
        }

        [Fact]
        public void Ddr5AtJedecSpeedIsNotFlagged()
        {
            var stick = Record(16384, 0x22, 5600, 5600, 1100, "80CE", "M323R2GA3DB0-CWM");
            var (line, brief) = Facts(stick, stick);
            Assert.Equal("32 GB in 2 of 2 slots: 2 × 16 GB DDR5 at 5600 MT/s, 1.1 V (rated 5600), Samsung M323R2GA3DB0-CWM", line);
            Assert.Equal("DDR5-5600", brief);
        }

        [Fact]
        public void Ddr5ExpoAtAJedecSpeedIsFlaggedByItsVoltage()
        {
            var stick = Record(32768, 0x22, 6000, 6000, 1350, "G Skill Intl", "F5-6000J3038F16G");
            var (line, brief) = Facts(stick, stick);
            Assert.Contains("at 6000 MT/s, 1.35 V (rated 6000; above the standard 1.1 V: XMP/EXPO or overclocked)", line);
            Assert.Equal("DDR5-6000 (XMP/EXPO or OC)", brief);
        }

        [Fact]
        public void ExtendedSpeedsAndSize()
        {
            var stick = Record(0x7FFF, 0x22, 0xFFFF, 0xFFFF, 1450, "Kingston", "KF584CU40RSA-24", extendedSize: 49152, extendedSpeed: 8400, extendedConfigured: 8000);
            var d = HardwareFacts.ParseRawSmbios(Raw(stick)).Single();
            Assert.Equal(49152, d.SizeMb);
            Assert.Equal(8400, d.Speed);
            Assert.Equal(8000, d.ConfiguredSpeed);
            var (line, brief) = HardwareFacts.Describe([d]);
            Assert.Equal("48 GB in 1 of 1 slots: 1 × 48 GB DDR5 at 8000 MT/s, 1.45 V (rated 8400; above the standard 6400 MT/s and 1.1 V: XMP/EXPO or overclocked), Kingston KF584CU40RSA-24", line);
            Assert.Equal("DDR5-8000 (XMP/EXPO or OC)", brief);
        }

        [Fact]
        public void ZeroSpeedsAndPlaceholderStrings()
        {
            var stick = Record(8192, 0x1A, 0, 0, 0, "Manufacturer00", "0000000000000000");
            var (line, brief) = Facts(stick);
            Assert.Equal("8 GB in 1 of 1 slots: 1 × 8 GB DDR4 at an unknown speed", line);
            Assert.Equal("DDR4", brief);
        }

        [Fact]
        public void MixedSticks()
        {
            var a = Record(16384, 0x1A, 3600, 3200, 1200, "Corsair", "CMK16GX4M2B3600C18");
            var b = Record(8192, 0x1A, 3200, 3200, 1200, "0198", "KHX3200C16D4/8GX");
            var (line, brief) = Facts(a, b, a, b);
            Assert.Equal("48 GB in 4 of 4 slots, mixed sticks (sizes, speeds, makers, part numbers differ): "
                + "2 × 16 GB DDR4 at 3200 MT/s, 1.2 V (rated 3600), Corsair CMK16GX4M2B3600C18; "
                + "2 × 8 GB DDR4 at 3200 MT/s, 1.2 V (rated 3200), Kingston KHX3200C16D4/8GX", line);
            Assert.Equal("DDR4-3200 (mixed sticks)", brief);
        }

        [Fact]
        public void SameSticksWithOneUnknownPartNumberAreNotMixed()
        {
            var a = Record(16384, 0x1A, 3200, 3200, 1200, "Samsung", "M378A2K43CB1-CTD");
            var b = Record(16384, 0x1A, 3200, 3200, 1200, "Samsung", "Not Specified");
            var (line, brief) = Facts(a, b);
            Assert.DoesNotContain("mixed", line);
            Assert.Equal("DDR4-3200", brief);
        }

        [Fact]
        public void OldRecordWithoutConfiguredSpeed()
        {
            // SMBIOS 2.3's 0x1B bytes: the rated speed and the strings, no configured speed.
            var stick = Record(4096, 0x18, 1600, 0, 0, "Hynix", "HMT451U6BFR8C-PB", length: 0x1B);
            var d = HardwareFacts.ParseRawSmbios(Raw(stick)).Single();
            Assert.Equal(4096, d.SizeMb);
            Assert.Equal(1600, d.Speed);
            Assert.Equal(0, d.ConfiguredSpeed);
            Assert.Equal("4 GB in 1 of 1 slots: 1 × 4 GB DDR3 at an unknown speed (rated 1600), Hynix HMT451U6BFR8C-PB", HardwareFacts.Describe([d]).Line);
        }

        [Fact]
        public void LpddrIsNotJudged()
        {
            var stick = Record(16384, 0x23, 6400, 6400, 500, "Micron", "MT62F2G32D4DS-026");
            var (line, brief) = Facts(stick);
            Assert.DoesNotContain("above", line);
            Assert.Equal("LPDDR5-6400", brief);
        }

        [Fact]
        public void BrokenTablesGiveWhatTheyHave()
        {
            var stick = Record(16384, 0x1A, 3200, 3200, 1200, "Samsung", "M378A2K43CB1-CTD");
            var raw = Raw(stick, stick);
            for (int cut = 0; cut < raw.Length; cut++)
            {
                var devices = HardwareFacts.ParseRawSmbios(raw.AsSpan(0, cut));
                HardwareFacts.Describe(devices);
            }
            // A length byte below the header's ends the walk.
            var bad = (byte[])raw.Clone();
            bad[8 + 1] = 2;
            Assert.Empty(HardwareFacts.ParseRawSmbios(bad));
            Assert.Equal("the firmware lists no memory devices", HardwareFacts.Describe([]).Line);
            Assert.Null(HardwareFacts.Describe([]).Brief);
        }

        [Theory]
        [InlineData("  Samsung  ", "Samsung")]
        [InlineData("Unknown", null)]
        [InlineData("Undefined", null)]
        [InlineData("NO DIMM", null)]
        [InlineData("To Be Filled By O.E.M.", null)]
        [InlineData("ModulePartNumber00", "ModulePartNumber00")]
        [InlineData("Module Part Number 01", null)]
        [InlineData("00000000", null)]
        [InlineData("FFFFFFFF", null)]
        [InlineData("", null)]
        [InlineData("F4-3600C16-8GVKC", "F4-3600C16-8GVKC")]
        [InlineData("0198", "0198")]
        public void CleanStrings(string raw, string expected) => Assert.Equal(expected, HardwareFacts.Clean(raw));

        [Fact]
        public void LinuxEdacSticks()
        {
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "edac-" + Guid.NewGuid().ToString("N"));
            try
            {
                foreach (var dimm in new[] { "dimm0", "dimm1" })
                {
                    var d = System.IO.Path.Combine(dir, "mc0", dimm);
                    System.IO.Directory.CreateDirectory(d);
                    System.IO.File.WriteAllText(System.IO.Path.Combine(d, "size"), "16384\n");
                    System.IO.File.WriteAllText(System.IO.Path.Combine(d, "dimm_mem_type"), "Unbuffered-DDR4\n");
                }
                Assert.Equal("2 × 16 GB Unbuffered-DDR4", HardwareFacts.LinuxEdac(dir));
                Assert.Null(HardwareFacts.LinuxEdac(System.IO.Path.Combine(dir, "none")));
            }
            finally
            {
                System.IO.Directory.Delete(dir, true);
            }
        }
    }
}
