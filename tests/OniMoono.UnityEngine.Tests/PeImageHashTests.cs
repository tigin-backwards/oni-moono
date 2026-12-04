#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using OniMoono.Host.GameTweaks;
using Xunit;

namespace OniMoono.Tests
{
    /// The Authenticode image hash (src/OniMoono.Host/GameTweaks/PeImageHash.cs): a signature
    /// added, replaced or removed leaves it as it is; any other byte changes it.
    public class PeImageHashTests
    {
        /// Two unsigned PE files at hand: this test assembly (PE32) and the runtime's CoreLib
        /// (PE32+), each also with 3 bytes of extra data past its sections, so that one length is
        /// no multiple of 8.
        public static TheoryData<string, int> Images() => new()
        {
            { typeof(PeImageHashTests).Assembly.Location, 0 },
            { typeof(PeImageHashTests).Assembly.Location, 3 },
            { typeof(object).Assembly.Location, 0 },
            { typeof(object).Assembly.Location, 3 },
        };

        static byte[] Unsigned(string path, int extra)
        {
            var file = File.ReadAllBytes(path);
            var (offset, size) = Directory(file, out var at);
            if (size != 0)
            {
                // A signed runtime: its own digest first, then the signature removed.
                if (SignedDigest(file) is { } digest) Assert.Equal(digest, PeImageHash.Compute(file));
                file = file[..(int)offset];
                file.AsSpan(at.Entry, 8).Clear();
            }
            return [.. file, .. Enumerable.Repeat((byte)0xA5, extra)];
        }

        /// The optional header's CheckSum and the certificate table entry's place.
        static (uint Offset, uint Size) Directory(byte[] file, out (int CheckSum, int Entry) at)
        {
            int pe = BitConverter.ToInt32(file, 0x3C), optional = pe + 24;
            int directories = optional + (BitConverter.ToUInt16(file, optional) == 0x20B ? 112 : 96);
            at = (optional + 64, directories + 32);
            return (BitConverter.ToUInt32(file, at.Entry), BitConverter.ToUInt32(file, at.Entry + 4));
        }

        /// The file as a signing tool leaves it: padded with zeros to 8 bytes, a certificate table
        /// (a WIN_CERTIFICATE of `blob`) appended, the entry pointing to it, a new checksum.
        static byte[] Sign(byte[] file, byte[] blob, uint checksum)
        {
            int start = (file.Length + 7) & ~7;
            int length = 8 + blob.Length, padded = (length + 7) & ~7;
            var signed = new byte[start + padded];
            file.CopyTo(signed, 0);
            BinaryPrimitives.WriteInt32LittleEndian(signed.AsSpan(start), padded);
            BinaryPrimitives.WriteUInt16LittleEndian(signed.AsSpan(start + 4), 0x0200);   // WIN_CERT_REVISION_2_0
            BinaryPrimitives.WriteUInt16LittleEndian(signed.AsSpan(start + 6), 0x0002);   // WIN_CERT_TYPE_PKCS_SIGNED_DATA
            blob.CopyTo(signed, start + 8);
            Directory(signed, out var at);
            BinaryPrimitives.WriteInt32LittleEndian(signed.AsSpan(at.Entry), start);
            BinaryPrimitives.WriteInt32LittleEndian(signed.AsSpan(at.Entry + 4), padded);
            BinaryPrimitives.WriteUInt32LittleEndian(signed.AsSpan(at.CheckSum), checksum);
            return signed;
        }

        [Theory]
        [MemberData(nameof(Images))]
        public void ASignatureLeavesItAsItIs(string path, int extra)
        {
            var file = Unsigned(path, extra);
            var hash = PeImageHash.Compute(file);
            var signed = Sign(file, [.. Enumerable.Range(0, 1001).Select(i => (byte)i)], 0x12345678);
            var resigned = Sign(file, [.. Enumerable.Range(0, 2000).Select(i => (byte)(i * 7))], 0x9ABCDEF0);
            Assert.NotEqual(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(file)), Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(signed)));
            Assert.Equal(hash, PeImageHash.Compute(signed));
            Assert.Equal(hash, PeImageHash.Compute(resigned));
            Assert.Equal(hash, FmodStealPatch.FileHash("windows", resigned));
            // A file's plain SHA-256 elsewhere.
            Assert.NotEqual(FmodStealPatch.FileHash("linux", file), FmodStealPatch.FileHash("linux", resigned));
        }

        [Theory]
        [MemberData(nameof(Images))]
        public void AnyOtherByteChangesIt(string path, int extra)
        {
            var file = Unsigned(path, extra);
            var signed = Sign(file, [1, 2, 3], 0x12345678);
            var hash = PeImageHash.Compute(signed);
            Directory(signed, out var at);
            int pe = BitConverter.ToInt32(file, 0x3C), optional = pe + 24, optionalSize = BitConverter.ToUInt16(file, pe + 20);
            int firstSection = optional + optionalSize;
            int raw = BitConverter.ToInt32(file, firstSection + 20), rawSize = BitConverter.ToInt32(file, firstSection + 16);
            int[] spots =
            [
                0x02,                               // the DOS header
                pe + 8,                             // the COFF header's time stamp
                at.CheckSum - 4, at.CheckSum + 4,   // either side of the CheckSum (SizeOfHeaders, Subsystem)
                at.Entry - 1, at.Entry + 8,         // either side of the certificate entry
                raw, raw + rawSize / 2, raw + rawSize - 1,
                file.Length - 1,                    // the last section's end, or the extra data
            ];
            foreach (var spot in spots)
            {
                var copy = signed.ToArray();
                copy[spot] ^= 0x01;
                Assert.NotEqual(hash, PeImageHash.Compute(copy));
            }
            // So does extra data in the place of the zero padding before the table.
            if (file.Length % 8 != 0)
            {
                var copy = signed.ToArray();
                copy[file.Length] = 1;
                Assert.NotEqual(hash, PeImageHash.Compute(copy));
            }
        }

        /// A certificate entry that would skip image bytes (inside a section, or with bytes after
        /// the table) is refused, never hashed around.
        [Theory]
        [MemberData(nameof(Images))]
        public void RefusesACertificateTableOutsideTheEnd(string path, int extra)
        {
            var signed = Sign(Unsigned(path, extra), [1, 2, 3], 0);
            Directory(signed, out var at);
            int pe = BitConverter.ToInt32(signed, 0x3C), optional = pe + 24, optionalSize = BitConverter.ToUInt16(signed, pe + 20);
            int raw = BitConverter.ToInt32(signed, optional + optionalSize + 20);

            var inside = signed.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(inside.AsSpan(at.Entry), raw);
            BinaryPrimitives.WriteInt32LittleEndian(inside.AsSpan(at.Entry + 4), signed.Length - raw);
            Assert.Throws<InvalidDataException>(() => PeImageHash.Compute(inside));

            byte[] after = [.. signed, 0, 0, 0, 0, 0, 0, 0, 0];
            Assert.Throws<InvalidDataException>(() => PeImageHash.Compute(after));
            Assert.Throws<InvalidDataException>(() => PeImageHash.Compute(new byte[4096]));
            Assert.False(PeImageHash.IsPe(new byte[16]));
        }

        /// scripts/build-diff.py hashes the same: its --image-hash gives each of these files'
        /// image hash, and refuses the files Compute refuses.
        [Theory]
        [MemberData(nameof(Images))]
        public void PythonAgrees(string path, int extra)
        {
            var file = Unsigned(path, extra);
            var signed = Sign(file, [1, 2, 3], 0x12345678);
            var flipped = signed.ToArray();
            flipped[^2] ^= 0x01;   // inside the certificate table: same hash
            var changed = signed.ToArray();
            changed[0x02] ^= 0x01;
            byte[] after = [.. signed, 0, 0, 0, 0, 0, 0, 0, 0];
            byte[][] files = [file, signed, Sign(file, [.. Enumerable.Range(0, 999).Select(i => (byte)i)], 0), flipped, changed, after];

            var dir = Path.Combine(Path.GetTempPath(), "pe-image-hash-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(dir);
            try
            {
                var paths = files.Select((f, i) => Path.Combine(dir, $"file {i}.dll")).ToArray();
                for (int i = 0; i < files.Length; i++) File.WriteAllBytes(paths[i], files[i]);
                var start = new System.Diagnostics.ProcessStartInfo("python3") { RedirectStandardOutput = true, UseShellExecute = false };
                foreach (var a in (string[])["-I", Path.Combine(RepoRoot(), "scripts", "build-diff.py"), "--image-hash", .. paths]) start.ArgumentList.Add(a);
                System.Diagnostics.Process python;
                try { python = System.Diagnostics.Process.Start(start)!; }
                catch (System.ComponentModel.Win32Exception) { Assert.Skip("python3 not found"); return; }
                string output;
                using (python)
                {
                    output = python.StandardOutput.ReadToEnd();
                    python.WaitForExit();
                    Assert.Equal(0, python.ExitCode);
                }
                var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                Assert.Equal(files.Length, lines.Length);
                for (int i = 0; i < files.Length; i++)
                {
                    string expected;
                    try { expected = PeImageHash.Compute(files[i]); }
                    catch (InvalidDataException) { expected = "refused"; }
                    Assert.EndsWith(paths[i], lines[i]);
                    Assert.Equal(expected, lines[i].Split(' ')[0]);
                }
            }
            finally { System.IO.Directory.Delete(dir, true); }
        }

        static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

        /// The SHA-256 image digest a signed file's signature stores (in its
        /// SpcIndirectDataContent), or null when it has none: the first SHA-256 OCTET STRING after
        /// the SPC_INDIRECT_DATA_OBJID content type.
        internal static string? SignedDigest(byte[] file)
        {
            var (offset, size) = Directory(file, out _);
            if (size == 0) return null;
            var table = file.AsSpan((int)offset, (int)size);
            ReadOnlySpan<byte> spcIndirectData = [0x06, 0x0A, 0x2B, 0x06, 0x01, 0x04, 0x01, 0x82, 0x37, 0x02, 0x01, 0x04];
            ReadOnlySpan<byte> sha256 = [0x06, 0x09, 0x60, 0x86, 0x48, 0x01, 0x65, 0x03, 0x04, 0x02, 0x01];
            int i = table.IndexOf(spcIndirectData);
            if (i < 0) return null;
            int j = table[i..].IndexOf(sha256);
            if (j < 0) return null;
            var rest = table[(i + j + sha256.Length)..];
            int k = rest.IndexOf([(byte)0x04, (byte)0x20]);
            return k < 0 ? null : Convert.ToHexStringLower(rest.Slice(k + 2, 32));
        }
    }
}
