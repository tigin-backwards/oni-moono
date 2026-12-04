#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;

namespace OniMoono.Host.GameTweaks
{
    /// The Authenticode image hash (SHA-256) of a PE file, as Microsoft's "Windows Authenticode
    /// Portable Executable Signature Format" defines it: the digest a signature stores in its
    /// SpcIndirectDataContent and Windows checks the file against. It is the whole file but for
    /// what signing writes:
    ///
    /// - the optional header's CheckSum (4 bytes);
    /// - the IMAGE_DIRECTORY_ENTRY_SECURITY data-directory entry (8 bytes);
    /// - the attribute certificate table it points to (the signature itself), which must be the
    ///   end of the file, past every section's raw data.
    ///
    /// The headers, every section and whatever lies after the last one (up to the certificate
    /// table) are hashed in file order. An unsigned file is hashed as if padded with zeros to a
    /// multiple of 8 bytes, the padding a signing tool adds before it appends the table (and
    /// which the signed file's hash includes), so the same image has the same hash signed,
    /// unsigned or signed again. Any other changed byte changes it.
    ///
    /// Plain .NET: the tests compile it in.
    internal static class PeImageHash
    {
        /// Whether the file starts as a PE image does (MZ, then PE\0\0 where e_lfanew says).
        public static bool IsPe(ReadOnlySpan<byte> file)
        {
            if (file.Length < 0x40 || file[0] != (byte)'M' || file[1] != (byte)'Z') return false;
            int pe = BinaryPrimitives.ReadInt32LittleEndian(file[0x3C..]);
            return pe > 0 && pe <= file.Length - 4 && BinaryPrimitives.ReadUInt32LittleEndian(file[pe..]) == 0x00004550;
        }

        /// The image hash, lowercase hex. InvalidDataException when the file is no well-formed
        /// PE image or its certificate entry points anywhere but the end of the file, past the
        /// sections (where skipping it could hide a change to the image).
        public static string Compute(ReadOnlySpan<byte> file)
        {
            if (!IsPe(file)) throw new InvalidDataException("not a PE image");
            int pe = BinaryPrimitives.ReadInt32LittleEndian(file[0x3C..]);
            int optional = pe + 24;
            if (optional + 2 > file.Length) throw new InvalidDataException("truncated PE header");
            int sections = BinaryPrimitives.ReadUInt16LittleEndian(file[(pe + 6)..]);
            int optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(file[(pe + 20)..]);
            // PE32 or PE32+: where the data directories start, and their count before them.
            int directories = BinaryPrimitives.ReadUInt16LittleEndian(file[optional..]) switch
            {
                0x10B => optional + 96,
                0x20B => optional + 112,
                var magic => throw new InvalidDataException($"unknown optional header magic 0x{magic:X}"),
            };
            int checksum = optional + 64;
            int security = directories + 4 * 8;
            if (security + 8 > optional + optionalSize || BinaryPrimitives.ReadUInt32LittleEndian(file[(directories - 4)..]) <= 4)
                throw new InvalidDataException("no certificate table entry");
            long headers = BinaryPrimitives.ReadUInt32LittleEndian(file[(optional + 60)..]);
            long table = optional + optionalSize + 40L * sections;
            if (table > headers || headers > file.Length) throw new InvalidDataException("the headers run past their size or the file");

            // The end of the sections' raw data: the certificate table must start past it.
            long imageEnd = headers;
            for (int i = 0; i < sections; i++)
            {
                int s = optional + optionalSize + 40 * i;
                long size = BinaryPrimitives.ReadUInt32LittleEndian(file[(s + 16)..]), at = BinaryPrimitives.ReadUInt32LittleEndian(file[(s + 20)..]);
                if (size == 0) continue;
                if (at + size > file.Length) throw new InvalidDataException($"section {i} runs past the file");
                imageEnd = Math.Max(imageEnd, at + size);
            }

            long certificates = BinaryPrimitives.ReadUInt32LittleEndian(file[security..]);
            long certificatesSize = BinaryPrimitives.ReadUInt32LittleEndian(file[(security + 4)..]);
            long end = file.Length;
            if (certificatesSize != 0)
            {
                if (certificates < imageEnd || certificates + certificatesSize != file.Length)
                    throw new InvalidDataException("the certificate table is not at the end of the file, past the sections");
                end = certificates;
            }

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(file[..checksum]);
            hash.AppendData(file[(checksum + 4)..security]);
            hash.AppendData(file[(security + 8)..(int)end]);
            if (certificatesSize == 0 && end % 8 != 0)
                hash.AppendData(new byte[8 - end % 8]);
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
    }
}
