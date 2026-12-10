using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace OniMoono.Engine.Text
{
    /// The face names FontFace.ReadFaceNames gave for each installed font file, kept in a JSON
    /// file between launches (SystemFonts.Faces). A file's entry stands while the file has the
    /// size and time of change it was read at, and FreeType the version it was read with.
    internal sealed class FontIndexCache
    {
        /// A font file's size and time of change (UTC ticks), from the directory listing.
        internal readonly record struct Stamp(long Length, long WriteTicks);

        const int Format = 1;
        const int BoldBit = 1, ItalicBit = 2, ScalableBit = 4;

        readonly Dictionary<string, (Stamp Stamp, (string Family, string Style, bool Bold, bool Italic, bool Scalable)[] Names)> entries = new(StringComparer.Ordinal);
        readonly string freeType;
        bool dirty;

        FontIndexCache(string freeType) => this.freeType = freeType;

        public int Count => entries.Count;

        /// The cache in `file` (none when null, missing, unreadable, of another format or another
        /// FreeType version).
        public static FontIndexCache Load(string file, string freeTypeVersion)
        {
            var cache = new FontIndexCache(freeTypeVersion);
            if (file == null || !File.Exists(file)) return cache;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
                var root = doc.RootElement;
                if (root.GetProperty("format"u8).GetInt32() != Format || root.GetProperty("freetype"u8).GetString() != freeTypeVersion)
                {
                    cache.dirty = true;
                    return cache;
                }
                foreach (var f in root.GetProperty("files"u8).EnumerateArray())
                {
                    var faces = f.GetProperty("faces"u8);
                    var names = new (string, string, bool, bool, bool)[faces.GetArrayLength()];
                    int i = 0;
                    foreach (var face in faces.EnumerateArray())
                    {
                        int bits = face[2].GetInt32();
                        names[i++] = (face[0].GetString(), face[1].GetString(), (bits & BoldBit) != 0, (bits & ItalicBit) != 0, (bits & ScalableBit) != 0);
                    }
                    var stamp = new Stamp(f.GetProperty("length"u8).GetInt64(), f.GetProperty("written"u8).GetInt64());
                    cache.entries[f.GetProperty("path"u8).GetString()!] = (stamp, names);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException
                or FormatException or IndexOutOfRangeException or ArgumentNullException)
            {
                cache.entries.Clear();
                cache.dirty = true;
            }
            return cache;
        }

        /// The names kept for a file, when it still has the stamp they were read at.
        public bool TryGet(string path, Stamp stamp, out (string Family, string Style, bool Bold, bool Italic, bool Scalable)[] names)
        {
            if (entries.TryGetValue(path, out var entry) && entry.Stamp == stamp)
            {
                names = entry.Names;
                return true;
            }
            names = null;
            return false;
        }

        public void Put(string path, Stamp stamp, (string Family, string Style, bool Bold, bool Italic, bool Scalable)[] names)
        {
            entries[path] = (stamp, names);
            dirty = true;
        }

        /// Drops the entries of files not in `paths` (fonts since removed).
        public void Keep(IReadOnlyCollection<string> paths)
        {
            var set = new HashSet<string>(paths, StringComparer.Ordinal);
            var gone = new List<string>();
            foreach (var path in entries.Keys)
                if (!set.Contains(path)) gone.Add(path);
            foreach (var path in gone) entries.Remove(path);
            if (gone.Count > 0) dirty = true;
        }

        /// Writes the cache to `file` when it changed since it was loaded or last saved (through a
        /// file of its own beside it, so a reader never sees half of it).
        public void Save(string file)
        {
            if (file == null || !dirty) return;
            string temp = $"{file}.{Environment.ProcessId}.tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                using (var stream = File.Create(temp))
                using (var json = new Utf8JsonWriter(stream))
                {
                    json.WriteStartObject();
                    json.WriteNumber("format"u8, Format);
                    json.WriteString("freetype"u8, freeType);
                    json.WriteStartArray("files"u8);
                    foreach (var (path, (stamp, names)) in entries)
                    {
                        json.WriteStartObject();
                        json.WriteString("path"u8, path);
                        json.WriteNumber("length"u8, stamp.Length);
                        json.WriteNumber("written"u8, stamp.WriteTicks);
                        json.WriteStartArray("faces"u8);
                        foreach (var n in names)
                        {
                            json.WriteStartArray();
                            json.WriteStringValue(n.Family);
                            json.WriteStringValue(n.Style);
                            json.WriteNumberValue((n.Bold ? BoldBit : 0) | (n.Italic ? ItalicBit : 0) | (n.Scalable ? ScalableBit : 0));
                            json.WriteEndArray();
                        }
                        json.WriteEndArray();
                        json.WriteEndObject();
                    }
                    json.WriteEndArray();
                    json.WriteEndObject();
                }
                File.Move(temp, file, overwrite: true);
                dirty = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                try { File.Delete(temp); }
                catch (Exception d) when (d is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
