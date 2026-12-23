#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OniMoono.Host.Launcher
{
    /// Where a local mod added from GitHub came from (docs/LAUNCHER.md, "GitHub mods"): its
    /// repository, the release asset's name without its version and build numbers, the folder
    /// inside the zip the mod was in, the release's tag and date, and the mod's static ID that
    /// confirms an update; or the manifest it was listed in.
    internal sealed class GitHubOrigin
    {
        public string Repo = "", Asset = "", Root = "", Tag = "", Date = "", StaticId = "";
        /// The update manifest's link, for a mod added from one (else "").
        public string Manifest = "";
    }

    /// A copy of a mod the launcher replaced, kept as a zip (oni-moono/mod-versions/KEY/SHA256.zip).
    internal sealed class KeptVersion
    {
        public string Sha256 = "", Version = "", Installed = "", Source = "";
        public long MinBuild;
        /// A Workshop copy's upload (its file handle and update time), when known.
        public ulong File;
        public uint Updated;
    }

    /// What the launcher knows of one installed mod's history: the version installed (with the
    /// date, the game build it needs, where it came from, its content's SHA-256), where a GitHub
    /// mod came from, and the copies kept, newest first. KEY: "Local/FOLDER" or "Steam/ID".
    internal sealed class InstalledMod
    {
        public string Key = "", Version = "", Installed = "", Source = "", Sha256 = "";
        public long MinBuild;
        /// A Workshop mod rolled back to an older copy: Update is offered again (the game's
        /// label.version stays the upload's, so the game keeps the copy).
        public bool RolledBack;
        public GitHubOrigin? GitHub;
        public List<KeptVersion> Kept = new();

        public const string Workshop = "workshop", FromGitHub = "github", FromFile = "file", FromManifest = "manifest";
        public static string KeyOf(ModsFile.Entry e) => (e.Platform == ModsFile.Steam ? "Steam/" : e.Platform == ModsFile.Dev ? "Dev/" : "Local/") + e.Id;
    }

    /// The history part of the launcher's record of installed mods (oni-moono/mods-installed.json,
    /// beside settings.json, its "installed" object beside ModRecords' "mods"), written whole
    /// through a temporary file, and the kept copies (oni-moono/mod-versions, outside the mods
    /// folder, so the game never loads them): the last Keep per mod.
    internal static class ModHistory
    {
        public const int Keep = 3;

        public static string Now() => DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        public static Dictionary<string, InstalledMod> Read(string path)
        {
            var all = new Dictionary<string, InstalledMod>(StringComparer.Ordinal);
            try
            {
                if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root || root["installed"] is not JsonObject installed) return all;
                foreach (var (key, node) in installed)
                    if (node is JsonObject o) all[key] = FromJson(key, o);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException) { }
            return all;
        }

        /// The history written whole, ModRecords' Workshop records ("mods") kept as they are.
        public static void Write(string path, IReadOnlyDictionary<string, InstalledMod> all)
        {
            JsonObject root;
            try { root = File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject o ? o : new JsonObject(); }
            catch (JsonException) { root = new JsonObject(); }
            root["version"] = 2;
            root["mods"] ??= new JsonObject();
            var installed = new JsonObject();
            foreach (var m in all.Values.OrderBy(m => m.Key, StringComparer.Ordinal)) installed[m.Key] = ToJson(m);
            root["installed"] = installed;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n", new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temporary, path, null, ignoreMetadataErrors: true);
            else File.Move(temporary, path);
        }

        /// One mod's history changed and written (read, changed, written whole, under ModsFile.Gate).
        public static InstalledMod Update(string path, string key, Action<InstalledMod> change)
        {
            lock (ModsFile.Gate)
            {
                var all = Read(path);
                if (!all.TryGetValue(key, out var m)) all[key] = m = new InstalledMod { Key = key };
                change(m);
                Write(path, all);
                return m;
            }
        }

        /// One mod's history put in as it is (read, `mod` set, written whole, under
        /// ModsFile.Gate): the others' as the file has them now, so a write made meanwhile stays.
        public static void Put(string path, InstalledMod mod)
        {
            lock (ModsFile.Gate)
            {
                var all = Read(path);
                all[mod.Key] = mod;
                Write(path, all);
            }
        }

        /// One mod's history taken out (under ModsFile.Gate); true when it had one.
        public static bool Drop(string path, string key)
        {
            lock (ModsFile.Gate)
            {
                var all = Read(path);
                if (!all.Remove(key)) return false;
                Write(path, all);
                return true;
            }
        }

        static string S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        static long L(JsonNode? n) => n is JsonValue v && v.TryGetValue<long>(out var l) ? l : 0;

        static InstalledMod FromJson(string key, JsonObject o)
        {
            var m = new InstalledMod
            {
                Key = key, Version = S(o["version"]), Installed = S(o["installed"]), Source = S(o["source"]), Sha256 = S(o["sha256"]),
                MinBuild = L(o["minBuild"]), RolledBack = o["rolledBack"] is JsonValue rb && rb.TryGetValue<bool>(out var b) && b,
            };
            if (o["github"] is JsonObject g)
                m.GitHub = new GitHubOrigin
                {
                    Repo = S(g["repo"]), Asset = S(g["asset"]), Root = S(g["root"]), Tag = S(g["tag"]), Date = S(g["date"]),
                    StaticId = S(g["staticId"]), Manifest = S(g["manifest"]),
                };
            if (o["kept"] is JsonArray kept)
                foreach (var k in kept.OfType<JsonObject>())
                    if (S(k["sha256"]) is { Length: 64 } sha && sha.All(Uri.IsHexDigit))
                        m.Kept.Add(new KeptVersion
                        {
                            Sha256 = sha.ToLowerInvariant(), Version = S(k["version"]), Installed = S(k["installed"]), Source = S(k["source"]), MinBuild = L(k["minBuild"]),
                            File = ulong.TryParse(S(k["file"]), NumberStyles.None, CultureInfo.InvariantCulture, out var f) ? f : 0, Updated = (uint)Math.Clamp(L(k["updated"]), 0, uint.MaxValue),
                        });
            return m;
        }

        static JsonObject ToJson(InstalledMod m)
        {
            var o = new JsonObject { ["version"] = m.Version, ["installed"] = m.Installed, ["source"] = m.Source, ["sha256"] = m.Sha256, ["minBuild"] = m.MinBuild };
            if (m.RolledBack) o["rolledBack"] = true;
            if (m.GitHub is { } g)
                o["github"] = new JsonObject { ["repo"] = g.Repo, ["asset"] = g.Asset, ["root"] = g.Root, ["tag"] = g.Tag, ["date"] = g.Date, ["staticId"] = g.StaticId, ["manifest"] = g.Manifest };
            var kept = new JsonArray();
            foreach (var k in m.Kept)
            {
                var ko = new JsonObject { ["sha256"] = k.Sha256, ["version"] = k.Version, ["installed"] = k.Installed, ["source"] = k.Source, ["minBuild"] = k.MinBuild };
                if (k.File != 0) ko["file"] = k.File.ToString(CultureInfo.InvariantCulture);
                if (k.Updated != 0) ko["updated"] = (long)k.Updated;
                kept.Add(ko);
            }
            o["kept"] = kept;
            return o;
        }
    }

    /// The kept copies and the swaps (docs/LAUNCHER.md, "Kept versions and roll back").
    internal sealed class ModVersions
    {
        /// oni-moono/mod-versions.
        public readonly string Root;
        readonly string records;

        /// `persistent`: the profile's persistent data folder.
        public ModVersions(string persistent)
        {
            Root = Path.Combine(persistent, "oni-moono", "mod-versions");
            records = OniMoono.Mods.ModRecords.PathIn(persistent);
        }

        public string RecordsPath => records;

        /// KEY's folder of kept zips ("Local/FOLDER" → mod-versions/Local/FOLDER).
        public string FolderOf(string key) => Path.Combine(Root, Path.Combine(key.Split('/').Select(ModArchive.SafeName).ToArray()));

        public string ZipOf(string key, string sha256) => Path.Combine(FolderOf(key), sha256 + ".zip");

        /// `folder` (the copy about to be replaced) kept as a zip, with what the history knows of
        /// it (else its mod_info.yaml), and the oldest copies past Keep dropped. The history is
        /// updated in `mod`; the caller writes it. Logs the mod wrote into its folder are left
        /// out, so they don't make one version several copies that push older versions out
        /// (a roll back carries the current ones over). `spare`: a kept copy's SHA-256 whose zip
        /// stays when it is dropped (the one being rolled back to).
        public void KeepCurrent(InstalledMod mod, string folder, string? spare = null)
        {
            if (!Directory.Exists(folder)) return;
            var sha = OniMoono.Mods.ModRecords.ContentHash(folder, IsLog);
            var zip = ZipOf(mod.Key, sha);
            if (!File.Exists(zip))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(zip)!);
                var temporary = zip + ".tmp";
                File.Delete(temporary);
                Pack(folder, temporary);
                File.Move(temporary, zip, overwrite: true);
            }
            bool known = mod.Version.Length > 0 || mod.Installed.Length > 0;
            var kept = new KeptVersion
            {
                Sha256 = sha,
                Version = known ? mod.Version : ModFolder.Version(folder) ?? "",
                Installed = known && mod.Installed.Length > 0 ? mod.Installed : Directory.GetLastWriteTimeUtc(folder).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                Source = mod.Source,
                MinBuild = known ? mod.MinBuild : long.TryParse(ModArchive.Field(ReadSmall(Path.Combine(folder, "mod_info.yaml")), "minimumSupportedBuild"), NumberStyles.None, CultureInfo.InvariantCulture, out var b) ? b : 0,
            };
            Rotate(mod, kept, spare);
        }

        /// `kept` swapped in for `folder`'s copy, which is kept first (files only it has are
        /// carried over); the kept one leaves the list with its zip. Null on success, else why not.
        public string? SwapKept(InstalledMod mod, string folder, KeptVersion kept)
        {
            var zip = ZipOf(mod.Key, kept.Sha256);
            KeepCurrent(mod, folder, spare: kept.Sha256);
            if (Swap(folder, zip, "", carryOver: true) is { } why) return why;
            mod.Kept.RemoveAll(k => k.Sha256 == kept.Sha256);
            try { File.Delete(zip); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return null;
        }

        /// KEY's kept copy deleted: its zip, then its entry (kept when the zip can't be deleted).
        /// Null, or why not.
        public string? DeleteKept(string key, string sha256)
        {
            try
            {
                var zip = ZipOf(key, sha256);
                if (File.Exists(zip)) File.Delete(zip);
                ModHistory.Update(records, key, m => m.Kept.RemoveAll(k => k.Sha256 == sha256));
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
        }

        /// A folder's files as a zip, but its logs.
        static void Pack(string folder, string to)
        {
            using var zip = ZipFile.Open(to, ZipArchiveMode.Create);
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(folder, file).Replace('\\', '/');
                if (!IsLog(rel)) zip.CreateEntryFromFile(file, rel, CompressionLevel.Fastest);
            }
        }

        /// A log a mod writes into its folder: *.log, log.txt or a file under logs/, never what the
        /// game loads as the mod's content.
        internal static bool IsLog(string rel)
        {
            var parts = rel.ToLowerInvariant().Split('/');
            return CarriesOver(rel) && (parts[^1].EndsWith(".log", StringComparison.Ordinal) || parts[^1] == "log.txt" || parts.SkipLast(1).Contains("logs"));
        }

        /// A kept copy put first (once), the ones past Keep dropped with their zips (but `spare`'s zip).
        public void Rotate(InstalledMod mod, KeptVersion kept, string? spare = null)
        {
            mod.Kept.RemoveAll(k => k.Sha256 == kept.Sha256);
            mod.Kept.Insert(0, kept);
            foreach (var old in mod.Kept.Skip(ModHistory.Keep).ToList())
            {
                mod.Kept.Remove(old);
                if (old.Sha256 == spare) continue;
                try { File.Delete(ZipOf(mod.Key, old.Sha256)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }

        static string? ReadSmall(string path)
        {
            try { return File.Exists(path) && new FileInfo(path).Length <= ModArchive.MaxYaml ? File.ReadAllText(path) : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }

        /// `folder` replaced by the mod at `root` in `source` (a zip or a folder) the way the
        /// game installs a mod (KMod.Mod.Install): the new copy made beside it, then swapped in.
        /// With `carryOver`, files only the current copy has (a mod's config files) go into the new
        /// one, except what the game would load as the mod's content (CarriesOver). Null on
        /// success, else why not.
        public static string? Swap(string folder, string source, string root, bool carryOver)
        {
            string fresh = folder + ".moono-new", old = folder + ".moono-old";
            try
            {
                DeleteBestEffort(fresh);
                if (Directory.Exists(fresh)) return "an earlier copy is still in the way";
                DeleteBestEffort(old);
                ModArchive.Extract(source, root, fresh);
                bool hadFolder = Directory.Exists(folder);
                if (hadFolder && carryOver) CarryOver(folder, fresh);
                if (hadFolder) Directory.Move(folder, old);
                try { Directory.Move(fresh, folder); }
                catch (Exception) when (hadFolder) { Directory.Move(old, folder); throw; }
                if (hadFolder) DeleteBestEffort(old);
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                DeleteBestEffort(fresh);
                return e.Message;
            }
        }

        /// The files of `from` that `to` lacks, copied in when they aren't content the game loads;
        /// the files copied, by their paths in `to`.
        internal static List<string> CarryOver(string from, string to)
        {
            var copied = new List<string>();
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
            foreach (var file in Directory.EnumerateFiles(from, "*", options))
            {
                var rel = Path.GetRelativePath(from, file);
                var dest = Path.Combine(to, rel);
                if (!CarriesOver(rel.Replace('\\', '/')) || File.Exists(dest)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file, dest);
                copied.Add(dest);
            }
            return copied;
        }

        /// A file the game doesn't load as a mod's content (KMod.Mod's DLLs, translations,
        /// content folders, mod.yaml and mod_info.yaml, archived_versions): a mod's config file
        /// or the like. An old version's DLL is never carried into a new one.
        internal static bool CarriesOver(string rel)
        {
            var parts = rel.Split('/');
            var top = parts[0].ToLowerInvariant();
            if (parts.Length > 1 && top is "archived_versions" or "anim" or "buildingfacades" or "codex" or "elements" or "templates" or "worldgen" or "strings") return false;
            var name = parts[^1].ToLowerInvariant();
            if (parts.Length == 1 && name is "mod.yaml" or "mod_info.yaml") return false;
            return !(name.EndsWith(".dll", StringComparison.Ordinal) || name.EndsWith(".po", StringComparison.Ordinal) || name.EndsWith(".pdb", StringComparison.Ordinal)
                || name.EndsWith(".so", StringComparison.Ordinal) || name.EndsWith(".dylib", StringComparison.Ordinal));
        }

        public static void DeleteBestEffort(string folder)
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        /// A new local mod's entry in mods.json, off, as the game's KMod.Local.Subscribe makes
        /// it (label.version: Mono's hash of the folder's name, ModVersionStamp's), so the game
        /// keeps it as it is at its next start. Nothing when it has one.
        public static void AddToModsFile(string gameSettings, string folderName, string title, string staticId)
        {
            lock (ModsFile.Gate) AddToModsFileLocked(gameSettings, folderName, title, staticId);
        }

        static void AddToModsFileLocked(string gameSettings, string folderName, string title, string staticId)
        {
            var file = ModsFile.Read(ModsFile.PathIn(gameSettings), out var problem) ?? throw new IOException(problem);
            if (file.Entries.Any(e => e.Platform == ModsFile.Local && e.Id == folderName)) return;
            if (file.Root["mods"] is not JsonArray mods) file.Root["mods"] = mods = new JsonArray();
            mods.Add(new JsonObject
            {
                ["label"] = new JsonObject { ["distribution_platform"] = ModsFile.Local, ["id"] = folderName, ["title"] = title, ["version"] = (long)OniMoono.Engine.MonoStringHash.Compute(folderName) },
                ["status"] = 1,
                ["enabled"] = false,
                ["enabledForDlc"] = new JsonArray(),
                ["crash_count"] = 0,
                ["reinstall_path"] = null,
                ["staticID"] = staticId,
            });
            file.Write();
        }
    }
}
