#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OniMoono.Host.Launcher
{
    /// One mod found in a zip or a folder: where it is inside ("" at the top, else "Folder/"),
    /// its folder's name (the zip's own name for a mod at its top), what its mod.yaml and
    /// mod_info.yaml say, and the folder it installs to in mods/Local.
    internal sealed record FoundMod(string Root, string FolderName, string? StaticId, string Title, string? Version, long MinBuild, string Description)
    {
        /// mods/Local/<this>: the static ID, else the folder's name, made a safe file name. The
        /// game's default static ID for a mod without one is "<folder>.Local"
        /// (KMod.Label.defaultStaticID), so the folder keeps its name across updates.
        public string InstallFolder => ModArchive.SafeName(StaticId is { Length: > 0 } id ? id : FolderName);

        /// The static ID the game gives it: mod.yaml's, else "<folder>.Local".
        public string GameStaticId => StaticId is { Length: > 0 } id ? id : InstallFolder + ".Local";
    }

    /// Mods inside an untrusted zip or folder (docs/LAUNCHER.md, "Adding a mod"): found, read and
    /// extracted without anything in them running. A mod's folder is the one holding mod.yaml
    /// (else mod_info.yaml) closest to the top; several such folders side by side are a bundle;
    /// the game's per-build copies under archived_versions/ are part of their mod, not mods of
    /// their own. Extraction refuses paths outside the target, absolute paths and links, and
    /// stops at the size limits.
    internal static class ModArchive
    {
        /// The limits on what is read: a zip's size on disk, all its files unpacked, their count,
        /// and a mod.yaml or mod_info.yaml.
        public const long MaxZip = 512_000_000, MaxUnpacked = 2_000_000_000, MaxYaml = 256_000;
        public const int MaxFiles = 50_000;

        /// The code page of a zip's names without the UTF-8 flag, as the game's Ionic.Zip reads
        /// them (its ZipFile.DefaultEncoding, IBM437) when it unpacks a Workshop mod
        /// (KMod.ZipFile.TryCopyTo): a Chinese name in GBK is on disk as IBM437 makes it, in the
        /// original as here. .NET reads such names as UTF-8, most of their bytes as U+FFFD.
        /// (The provider's, needing no registration.)
        public static readonly Encoding ZipNames = CodePagesEncodingProvider.Instance.GetEncoding(437)!;

        /// A mod's zip opened to read, its names as the game reads them (ZipNames).
        public static ZipArchive OpenZip(string path) => ZipFile.Open(path, ZipArchiveMode.Read, ZipNames);

        /// The mods in a zip or a folder; empty when it holds none. Throws InvalidDataException
        /// for a file that isn't a zip or is over the limits.
        public static List<FoundMod> Scan(string path)
        {
            using var source = Source.Open(path);
            var files = source.Files;
            // The folders holding mod.yaml, else mod_info.yaml (outside archived_versions/).
            var marked = Candidates(files, "mod.yaml");
            if (marked.Count == 0) marked = Candidates(files, "mod_info.yaml");
            var roots = marked.Where(r => !marked.Any(o => o != r && r.StartsWith(o, StringComparison.Ordinal))).Distinct().OrderBy(r => r, StringComparer.Ordinal).ToList();
            var found = new List<FoundMod>();
            foreach (var root in roots)
            {
                string folder = root.Length > 0 ? root.TrimEnd('/').Split('/')[^1] : source.Name;
                var modYaml = source.Text(root + "mod.yaml");
                var info = source.Text(root + "mod_info.yaml");
                string? staticId = Field(modYaml, "staticID");
                long.TryParse(Field(info, "minimumSupportedBuild"), NumberStyles.None, CultureInfo.InvariantCulture, out var build);
                found.Add(new FoundMod(root, folder, staticId, Field(modYaml, "title") ?? folder, Field(info, "version"), build, Field(modYaml, "description") ?? ""));
            }
            return found;
        }

        static List<string> Candidates(IEnumerable<string> files, string marker) =>
            files.Where(f => f.Equals(marker, StringComparison.OrdinalIgnoreCase) || f.EndsWith("/" + marker, StringComparison.OrdinalIgnoreCase))
                .Select(f => f[..^marker.Length])
                .Where(root => !root.Split('/').Any(p => p.Equals("archived_versions", StringComparison.OrdinalIgnoreCase)))
                .ToList();

        /// A key's value in a mod's YAML, read as an installed mod's is (ModFolder.Value).
        public static string? Field(string? yaml, string key) => yaml == null ? null : ModFolder.Value(yaml.TrimStart('\uFEFF'), key);

        /// A name safe as one folder on every system: letters, digits, '.', '-', '_' and spaces
        /// kept, the rest '_', no leading dots, at most 100 characters.
        public static string SafeName(string name)
        {
            var b = new StringBuilder();
            foreach (var c in name.Trim()) b.Append(char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or ' ' ? c : '_');
            var s = b.ToString().TrimStart('.').TrimEnd('.', ' ');
            if (s.Length > 100) s = s[..100];
            return s.Length == 0 || s.Equals("con", StringComparison.OrdinalIgnoreCase) || s.Equals("nul", StringComparison.OrdinalIgnoreCase) ? "mod" : s;
        }

        /// The mod at `root` inside `path` (a zip or a folder) written into `target`, which must
        /// not exist yet. Files only: no links, nothing outside `target`.
        public static void Extract(string path, string root, string target)
        {
            using var source = Source.Open(path);
            var full = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(target);
            long total = 0;
            foreach (var file in source.Files)
            {
                if (!file.StartsWith(root, StringComparison.Ordinal)) continue;
                var rel = file[root.Length..];
                if (rel.Length == 0) continue;
                var dest = Path.GetFullPath(Path.Combine(target, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (!dest.StartsWith(full, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    throw new InvalidDataException($"{file} points outside the mod's folder");
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                total += source.CopyTo(file, dest, MaxUnpacked - total);
            }
        }

        /// A path inside a zip that can't be a mod's file: absolute, a drive, '..', a colon (an
        /// NTFS stream), a control character or an empty part.
        internal static bool Unsafe(string name)
        {
            if (name.Length == 0 || name.Length > 1024 || name.StartsWith('/') || name.Contains(':') || name.Any(char.IsControl)) return true;
            var parts = name.TrimEnd('/').Split('/');
            return parts.Any(p => p.Length == 0 || p == ".." || p == ".");
        }

        /// The kinds of content the game finds at a mod's top (KMod.Mod.ScanContentFromSource:
        /// anim, buildingfacades, codex, elements, templates, worldgen, strings folders; .dll and
        /// .po files), at its top and in each of its archived_versions folders: the game reinstalls
        /// a Workshop mod whose kinds differ from its upload's at start-up (KMod.Manager.Subscribe's
        /// available_content).
        public static string ContentKinds(string path)
        {
            using var source = Source.Open(path);
            var roots = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
            foreach (var file in source.Files)
            {
                var parts = file.Split('/');
                string root = "";
                int at = 0;
                if (parts.Length >= 3 && parts[0].Equals("archived_versions", StringComparison.OrdinalIgnoreCase)) { root = parts[1]; at = 2; }
                if (!roots.TryGetValue(root, out var kinds)) roots[root] = kinds = new SortedSet<string>(StringComparer.Ordinal);
                var top = parts[at].ToLowerInvariant();
                bool folder = parts.Length > at + 1;
                if (folder && top is "anim" or "buildingfacades") kinds.Add("anim");
                else if (folder && top is "codex" or "elements" or "templates" or "worldgen") kinds.Add("layerable");
                else if (folder && top == "strings") kinds.Add("strings");
                else if (!folder && top.EndsWith(".dll", StringComparison.Ordinal)) kinds.Add("dll");
                else if (!folder && top.EndsWith(".po", StringComparison.Ordinal)) kinds.Add("po");
            }
            return string.Join(";", roots.Select(r => r.Key + "=" + string.Join(",", r.Value)));
        }

        /// A zip's or a folder's files by their '/' paths: the same view of both.
        sealed class Source : IDisposable
        {
            readonly ZipArchive? zip;
            readonly string? folder;
            readonly Dictionary<string, ZipArchiveEntry> entries = new(StringComparer.Ordinal);
            public readonly List<string> Files = new();
            /// The zip's name without its extension, or the folder's name.
            public string Name = "";

            Source(ZipArchive? zip, string? folder) => (this.zip, this.folder) = (zip, folder);

            public static Source Open(string path)
            {
                if (Directory.Exists(path))
                {
                    var root = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    var s = new Source(null, root) { Name = Path.GetFileName(root) };
                    // Links are left out: a mod's files are its own.
                    var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
                    foreach (var f in Directory.EnumerateFiles(root, "*", options))
                    {
                        if (s.Files.Count >= MaxFiles) throw new InvalidDataException($"more than {MaxFiles} files");
                        s.Files.Add(Path.GetRelativePath(root, f).Replace('\\', '/'));
                    }
                    return s;
                }
                if (!File.Exists(path)) throw new FileNotFoundException("not found", path);
                if (new FileInfo(path).Length > MaxZip) throw new InvalidDataException($"larger than {MaxZip / 1_000_000} MB");
                var name = Path.GetFileName(path);
                ZipArchive archive;
                try { archive = OpenZip(path); }
                catch (Exception e) when (e is InvalidDataException or IOException) { throw new InvalidDataException("not a zip: " + e.Message, e); }
                // (Its version taken off: "SurvivalNotRequired_1.2.6" is SurvivalNotRequired's.)
                var stem = name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
                stem = Regex.Replace(stem, @"[-_ .]+[vV]?\d+([._]\d+)*$", "");
                var z = new Source(archive, null) { Name = stem.Length > 0 ? stem : "mod" };
                try
                {
                    if (archive.Entries.Count > MaxFiles) throw new InvalidDataException($"more than {MaxFiles} files");
                    long total = 0;
                    foreach (var e in archive.Entries)
                    {
                        var n = e.FullName.Replace('\\', '/');
                        if (n.EndsWith('/')) continue; // a folder
                        if (Unsafe(n)) throw new InvalidDataException($"{e.FullName} isn't a path inside the mod");
                        // A Unix link (its mode's file type) is refused, never followed.
                        if (((e.ExternalAttributes >> 16) & 0xF000) == 0xA000) throw new InvalidDataException($"{e.FullName} is a link");
                        total += e.Length;
                        if (total > MaxUnpacked) throw new InvalidDataException($"more than {MaxUnpacked / 1_000_000_000} GB unpacked");
                        if (!z.entries.TryAdd(n, e)) throw new InvalidDataException($"{e.FullName} is in the zip twice");
                        z.Files.Add(n);
                    }
                }
                catch
                {
                    archive.Dispose();
                    throw;
                }
                return z;
            }

            /// A file's text, its name in any letter case (as Windows, and Candidates, find it).
            public string? Text(string file)
            {
                file = Files.Find(f => f.Equals(file, StringComparison.OrdinalIgnoreCase)) ?? file;
                try
                {
                    if (zip != null)
                    {
                        if (!entries.TryGetValue(file, out var e) || e.Length > MaxYaml) return null;
                        using var r = new StreamReader(e.Open(), Encoding.UTF8);
                        return r.ReadToEnd();
                    }
                    var p = Path.Combine(folder!, file);
                    return File.Exists(p) && new FileInfo(p).Length <= MaxYaml ? File.ReadAllText(p) : null;
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
            }

            /// Copies one file, at most `left` bytes; the bytes written.
            public long CopyTo(string file, string dest, long left)
            {
                using var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write);
                using var input = zip != null ? entries[file].Open() : File.OpenRead(Path.Combine(folder!, file));
                var buffer = new byte[81920];
                long written = 0;
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    written += n;
                    if (written > left) throw new InvalidDataException($"more than {MaxUnpacked / 1_000_000_000} GB unpacked");
                    output.Write(buffer, 0, n);
                }
                return written;
            }

            public void Dispose() => zip?.Dispose();
        }
    }
}
