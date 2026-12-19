// Nullable on wherever it is compiled (OniMoono.UnityEngine.Tests has it off).
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OniMoono.Assets.Files;
using OniMoono.Assets.IO;
using OniMoono.Assets.TypeTrees;

namespace ShaderSurvey;

/// A shader pack: the Shader objects (class 48) of a build's data folder and StreamingAssets
/// bundles, each object's serialized bytes as stored, so every platform's programs, parameter
/// blobs and pass state are there and nothing else of the game is. `pack DATADIR OUT` writes one;
/// every mode that takes DATADIR also takes a pack in its place (Data.Shaders), which is how CI
/// gets the Mac build's Metal programs without the build (docs/research/macos-metal.md §7, tier A).
///
/// Layout (little-endian): the magic `MoonoShaderPack1` (16 bytes), the shader count (int32), then
/// per shader its source (int32 length and UTF-8: the data file's name relative to the data folder,
/// or `StreamingAssets/BUNDLE:NODE` for a bundle's), its path ID (int64), its file's Unity version
/// (int32 length and UTF-8), and its object (int32 length, bytes). The objects are read with the
/// release type trees (TypeTreeReader.ReadNative), as the data folder's are.
static class ShaderPack
{
    static readonly byte[] magic = "MoonoShaderPack1"u8.ToArray();

    public sealed record Entry(string Source, long PathId, string UnityVersion, byte[] Bytes)
    {
        /// Whether it is a data-folder shader (the 122 of 764961, 1067 Metal subprograms), not a
        /// bundle's.
        public bool InDataFolder => !Source.StartsWith("StreamingAssets/", StringComparison.Ordinal);

        public Fields Read() => TypeTreeReader.ReadNative(48, new DataReader(Bytes));
    }

    public static bool IsPack(string path)
    {
        if (!File.Exists(path)) return false;
        using var f = File.OpenRead(path);
        var head = new byte[magic.Length];
        return f.Read(head) == head.Length && head.AsSpan().SequenceEqual(magic);
    }

    public static List<Entry> Load(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path), Encoding.UTF8);
        if (!r.ReadBytes(magic.Length).AsSpan().SequenceEqual(magic)) throw new InvalidDataException($"{path}: not a shader pack");
        int count = r.ReadInt32();
        var entries = new List<Entry>(count);
        for (int i = 0; i < count; i++)
        {
            string source = Text(r);
            long pathId = r.ReadInt64();
            string unity = Text(r);
            int length = r.ReadInt32();
            var bytes = r.ReadBytes(length);
            if (bytes.Length != length) throw new InvalidDataException($"{path}: ends inside shader {i}");
            entries.Add(new Entry(source, pathId, unity, bytes));
        }
        if (r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException($"{path}: {r.BaseStream.Length - r.BaseStream.Position} trailing bytes");
        return entries;
    }

    static string Text(BinaryReader r)
    {
        int n = r.ReadInt32();
        if (n < 0 || n > 4096) throw new InvalidDataException($"bad string length {n}");
        return Encoding.UTF8.GetString(r.ReadBytes(n));
    }

    static void Text(BinaryWriter w, string s)
    {
        var b = Encoding.UTF8.GetBytes(s);
        w.Write(b.Length);
        w.Write(b);
    }

    /// `pack DATADIR OUT`: every Shader object of the data folder's files (Data's list) and of the
    /// UnityFS bundles under StreamingAssets, in that order, each checked to read.
    public static int Write(string dataDir, string output, TextWriter o)
    {
        var entries = new List<Entry>();
        foreach (var name in Data.Files)
        {
            var path = Path.Combine(dataDir, name);
            if (!File.Exists(path)) continue;
            var file = SerializedFile.Open(path);
            Collect(file, name, entries);
        }
        var streaming = Path.Combine(dataDir, "StreamingAssets");
        if (Directory.Exists(streaming))
            foreach (var path in Directory.EnumerateFiles(streaming, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                if (!IsUnityFs(path)) continue;
                var archive = UnityFsArchive.Open(path);
                var bundle = Path.GetRelativePath(dataDir, path).Replace('\\', '/');
                foreach (var node in archive.Nodes)
                {
                    if (node.Path.EndsWith(".resS", StringComparison.Ordinal) || node.Path.EndsWith(".resource", StringComparison.Ordinal)) continue;
                    Collect(SerializedFile.Parse(node.Path, archive.Read(node)), $"{bundle}:{node.Path}", entries);
                }
            }
        using (var w = new BinaryWriter(File.Create(output), Encoding.UTF8))
        {
            w.Write(magic);
            w.Write(entries.Count);
            foreach (var e in entries)
            {
                Text(w, e.Source);
                w.Write(e.PathId);
                Text(w, e.UnityVersion);
                w.Write(e.Bytes.Length);
                w.Write(e.Bytes);
            }
        }
        foreach (var group in entries.GroupBy(e => e.InDataFolder))
            o.WriteLine($"{(group.Key ? "data folder" : "bundles")}: {group.Count()} shaders, {group.Sum(e => (long)e.Bytes.Length):N0} bytes");
        o.WriteLine($"{output}: {new FileInfo(output).Length:N0} bytes");
        return 0;
    }

    static void Collect(SerializedFile file, string source, List<Entry> entries)
    {
        foreach (var info in file.Objects)
        {
            if (file.TypeOf(info).ClassId != 48) continue;
            var r = file.OpenObject(info);
            var bytes = r.ReadBytes(r.Remaining);
            var entry = new Entry(source, info.PathId, file.UnityVersion, bytes);
            // Read back as a pack reader will: the release tree must describe it exactly.
            entry.Read();
            entries.Add(entry);
        }
    }

    static bool IsUnityFs(string path)
    {
        using var f = File.OpenRead(path);
        Span<byte> head = stackalloc byte[8];
        return f.Read(head) == 8 && head.SequenceEqual("UnityFS\0"u8);
    }
}
