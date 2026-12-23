#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace OniMoono.Mods
{
    /// One Workshop mod as the launcher installed it (ModUpdates): the upload (its file handle
    /// and update time) and a SHA-256 of its content (ModRecords.ContentHash), when written.
    public sealed class ModRecord
    {
        public ulong Id;
        public ulong File;
        public uint Updated;
        public string Sha256 = "";
        public string Written = "";

        /// The record is of this upload.
        public bool Is(ulong file, uint updated) => File == file && Updated == updated;
    }

    /// The launcher's record of the Workshop mods it installed (docs/LAUNCHER.md, "Mod updates"):
    /// oni-moono/mods-installed.json beside settings.json, outside the mods folder, written whole
    /// through a temporary file. The launcher judges a mod out of date by it (the record against
    /// the Workshop's current upload), not by Steam's flags and install time. The file's
    /// "installed" object (the versions installed and kept, OniMoono.Host.Launcher.ModHistory) is
    /// kept as it is when the records are written.
    public static class ModRecords
    {
        public const string FileName = "mods-installed.json";

        /// The file in a profile's persistent data folder (Unity's Application.persistentDataPath).
        public static string PathIn(string persistentDataPath) => Path.Combine(persistentDataPath, "oni-moono", FileName);

        static readonly Regex Entry = new Regex(
            "\"(\\d+)\"\\s*:\\s*\\{\\s*\"file\"\\s*:\\s*\"(\\d+)\"\\s*,\\s*\"updated\"\\s*:\\s*(\\d+)\\s*,\\s*\"sha256\"\\s*:\\s*\"([0-9a-f]{64})\"\\s*,\\s*\"written\"\\s*:\\s*\"([^\"]*)\"\\s*\\}",
            RegexOptions.CultureInvariant);

        /// The records by Workshop ID; empty when there is no file or it can't be read.
        public static Dictionary<ulong, ModRecord> Read(string path)
        {
            var records = new Dictionary<ulong, ModRecord>();
            string text;
            try
            {
                if (!System.IO.File.Exists(path)) return records;
                text = System.IO.File.ReadAllText(path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return records;
            }
            foreach (Match m in Entry.Matches(text))
            {
                if (!ulong.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                    || !ulong.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var file)
                    || !uint.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var updated)) continue;
                records[id] = new ModRecord { Id = id, File = file, Updated = updated, Sha256 = m.Groups[4].Value, Written = m.Groups[5].Value };
            }
            return records;
        }

        /// The records written whole: a temporary file beside it, then moved over it.
        public static void Write(string path, IReadOnlyDictionary<ulong, ModRecord> records)
        {
            var b = new StringBuilder("{\n  \"version\": 2,\n  \"mods\": {");
            bool first = true;
            foreach (var r in records.Values.OrderBy(r => r.Id))
            {
                b.Append(first ? "\n" : ",\n");
                first = false;
                b.Append(string.Format(CultureInfo.InvariantCulture, "    \"{0}\": {{ \"file\": \"{1}\", \"updated\": {2}, \"sha256\": \"{3}\", \"written\": \"{4}\" }}",
                    r.Id, r.File, r.Updated, r.Sha256, r.Written.Replace("\"", "")));
            }
            b.Append(first ? "}" : "\n  }");
            // ModHistory's part, as it was.
            string installed = null;
            try
            {
                if (System.IO.File.Exists(path) && System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(path)) is System.Text.Json.Nodes.JsonObject old
                    && old["installed"] is System.Text.Json.Nodes.JsonObject kept)
                    installed = kept.ToJsonString();
            }
            catch (System.Text.Json.JsonException) { }
            if (installed != null) b.Append(",\n  \"installed\": ").Append(installed);
            b.Append("\n}\n");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temporary = path + ".tmp";
            System.IO.File.WriteAllText(temporary, b.ToString(), new UTF8Encoding(false));
            if (System.IO.File.Exists(path)) System.IO.File.Replace(temporary, path, null, ignoreMetadataErrors: true);
            else System.IO.File.Move(temporary, path);
        }

        /// A SHA-256 of a mod's content, the same for its zip (a legacy item's upload, Steam's
        /// install) and for that zip unpacked (a folder): each file by its path inside ('/'
        /// between folders), in ordinal order, as the path, a zero, its length, a zero and its
        /// bytes. Lower-case hex. `skip`: a folder's files (by those paths) left out.
        public static string ContentHash(string source, Func<string, bool> skip = null)
        {
            using (var sha = SHA256.Create())
            {
                if (System.IO.File.Exists(source))
                {
                    using (var zip = OniMoono.Host.Launcher.ModArchive.OpenZip(source))
                        foreach (var entry in zip.Entries.Where(e => !e.FullName.EndsWith("/", StringComparison.Ordinal) && !e.FullName.EndsWith("\\", StringComparison.Ordinal))
                                     .OrderBy(e => Normal(e.FullName), StringComparer.Ordinal))
                            using (var s = entry.Open())
                                Add(sha, Normal(entry.FullName), entry.Length, s);
                }
                else if (Directory.Exists(source))
                {
                    var root = Path.GetFullPath(source);
                    foreach (var (name, file) in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                                 .Select(f => (Normal(f.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), f))
                                 .Where(x => skip == null || !skip(x.Item1))
                                 .OrderBy(x => x.Item1, StringComparer.Ordinal))
                        using (var s = System.IO.File.OpenRead(file))
                            Add(sha, name, s.Length, s);
                }
                else throw new FileNotFoundException("no mod content", source);
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                return string.Concat(sha.Hash.Select(x => x.ToString("x2", CultureInfo.InvariantCulture)));
            }
        }

        static string Normal(string path) => path.Replace('\\', '/');

        static void Add(HashAlgorithm sha, string name, long length, Stream content)
        {
            var head = Encoding.UTF8.GetBytes(name + "\0" + length.ToString(CultureInfo.InvariantCulture) + "\0");
            sha.TransformBlock(head, 0, head.Length, null, 0);
            var buffer = new byte[81920];
            int n;
            while ((n = content.Read(buffer, 0, buffer.Length)) > 0) sha.TransformBlock(buffer, 0, n, null, 0);
        }
    }
}
