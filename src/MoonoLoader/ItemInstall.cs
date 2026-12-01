#nullable enable
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using OniMoono.Host.Install;

namespace MoonoLoader
{
    /// What the loader's Copy button does, without the game (the tests compile this file too):
    /// installs the version of the item the game loaded the loader from into Moono's versioned
    /// install, as Moono's installer does (PlayerFiles, every file checked against the version's
    /// manifest), puts the entry point in place and names the item as the install's source, so
    /// later starts of Moono update from it. The line for Steam's launch options starts that
    /// entry point.
    internal sealed class ItemInstall
    {
        public const string RootVariable = "ONI_MOONO_INSTALL_ROOT";

        /// The version folder the game chose (the loader's own folder), the item's root, and the
        /// versioned install's root.
        public readonly string VersionDir, ItemRoot, Root;
        public readonly bool Windows;
        /// The item's platform folder this install takes (PlayerFiles.PlatformFolder):
        /// windows-x64, linux-x64 or osx-arm64.
        public readonly string Platform;

        /// `platform`: the game process's (PlatformFolder); by default Windows' or Linux's x64.
        public ItemInstall(string versionDir, string root, bool windows, string? platform = null)
        {
            VersionDir = Path.GetFullPath(versionDir).TrimEnd('/', '\\');
            ItemRoot = ItemRootOf(VersionDir);
            Root = Path.GetFullPath(root);
            Windows = windows;
            Platform = platform ?? (windows ? "windows-x64" : "linux-x64");
        }

        /// The item's root: the version folder itself, or the folder of its archived_versions.
        public static string ItemRootOf(string versionDir)
        {
            versionDir = Path.GetFullPath(versionDir).TrimEnd('/', '\\');
            var parent = Path.GetDirectoryName(versionDir);
            return parent != null && Path.GetFileName(parent) == "archived_versions" ? Path.GetDirectoryName(parent)! : versionDir;
        }

        /// Where Moono installs itself, as its own installers choose: ONI_MOONO_INSTALL_ROOT when
        /// set; on Windows %LOCALAPPDATA%\oni-moono\versioned (the native host); on macOS
        /// ~/Library/Application Support/oni-moono/versioned; on Linux the folder
        /// ci/workshop/OniMoono.sh picks, a sandboxed Steam's own when the item is in one.
        public static string DefaultRoot(string itemRoot, bool windows, Func<string, string?> env, string localAppData, bool mac = false)
        {
            if (env(RootVariable) is { Length: > 0 } set) return set;
            if (windows) return Path.Combine(localAppData, "oni-moono", "versioned");
            var home = env("HOME") ?? "";
            if (mac) return home + "/Library/Application Support/oni-moono/versioned";
            if (home.Length > 0 && itemRoot.StartsWith(home + "/.var/app/com.valvesoftware.Steam/", StringComparison.Ordinal))
                return home + "/.var/app/com.valvesoftware.Steam/data/oni-moono/versioned";
            if (home.Length > 0 && itemRoot.StartsWith(home + "/snap/steam/", StringComparison.Ordinal))
                return home + "/snap/steam/common/oni-moono/versioned";
            var data = env("XDG_DATA_HOME") is { Length: > 0 } xdg ? xdg : home + "/.local/share";
            return data + "/oni-moono/versioned";
        }

        /// Steam's own copy of the item (steamapps/workshop/content/457140/<id>), when the dialog
        /// found it: a file missing from the game's copy but whole there was removed after the
        /// download (Diagnose).
        public string? SteamCopy;

        public string EntryPath => Path.Combine(Root, Windows ? "OniMoono.exe" : "OniMoono");

        /// The line for ONI's launch options in Steam, the form setup.cmd and setup.sh use.
        public string LaunchOption => $"\"{EntryPath}\" -- %command%";

        /// What moono.json says of this version: its name and this platform's folder and manifest.
        public sealed class VersionInfo
        {
            public string Version = "", Folder = "", Manifest = "";
        }

        static readonly Regex item = new Regex("\"workshopItem\"\\s*:\\s*\"oni-moono\"");
        static readonly Regex version = new Regex("\"version\"\\s*:\\s*\"([A-Za-z0-9.-]{1,64})\"");

        /// moono.json as scripts/workshop-item.py writes it, or null with why not.
        public static VersionInfo? ReadInfo(string versionDir, string platform, out string? problem) =>
            ReadInfo(versionDir, platform, out problem, out _);

        /// ReadInfo, saying also when the file is whole but names no player for `platform`.
        public static VersionInfo? ReadInfo(string versionDir, string platform, out string? problem, out bool noPlayer)
        {
            problem = null;
            noPlayer = false;
            string text;
            try { text = File.ReadAllText(Path.Combine(versionDir, PlayerFiles.MarkerFile)); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                problem = $"{PlayerFiles.MarkerFile} can't be read: {e.Message}";
                return null;
            }
            var v = version.Match(text);
            var block = Regex.Match(text, "\"" + Regex.Escape(platform) + "\"\\s*:\\s*\\{([^}]*)\\}");
            string Field(string name) => Regex.Match(block.Groups[1].Value, "\"" + name + "\"\\s*:\\s*\"([^\"]*)\"").Groups[1].Value;
            if (!item.IsMatch(text) || !v.Success || v.Groups[1].Value[0] == '.')
            {
                problem = $"{PlayerFiles.MarkerFile} doesn't name a version of Moono";
                return null;
            }
            var info = new VersionInfo { Version = v.Groups[1].Value, Folder = Field("folder"), Manifest = Field("manifest") };
            if (!block.Success || !PlainName(info.Folder) || !PlainName(info.Manifest))
            {
                problem = $"version {info.Version} has no {platform} player";
                noPlayer = true;
                return null;
            }
            return info;
        }

        /// The platforms Moono builds a player for (PlayerFiles.PlatformFolder's names).
        public static readonly string[] Platforms = { "windows-x64", "linux-x64", "osx-arm64" };

        /// Whether the loader has anything to offer on `platform`: Moono builds a player for it
        /// and the version doesn't say it has none (an item from before the Mac player has no
        /// osx-arm64 folder). A moono.json that can't be read counts as having one: the dialog
        /// then says the download is damaged.
        public static bool HasPlayerFor(string versionDir, string platform)
        {
            if (Array.IndexOf(Platforms, platform) < 0) return false;
            return ReadInfo(versionDir, platform, out _, out bool noPlayer) != null || !noPlayer;
        }

        static bool PlainName(string name) =>
            name.Length > 0 && name != "." && name != ".." && name.All(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_');

        /// The test hook (docs/INSTALL-MODES.md, "The loader mod"): the failure Install then
        /// fails with, whatever the item holds.
        public const string TestFailureVariable = "ONI_MOONO_LOADER_TEST_FAILURE";

        /// Installs the version when it isn't yet, the entry point, and the state Moono reads.
        /// Returns what was done, or throws Failure with why not. The game runs the loader
        /// from its copy of the item, which can be older than Steam's (only the original game
        /// refreshes it): a newer version already installed stays the current one, and a
        /// recorded source that isn't older stays. `testFailure`: TestFailureVariable's value.
        public string Install(int processId, Action<string>? makeExecutable, string? testFailure = null)
        {
            if (!string.IsNullOrEmpty(testFailure)) throw TestFailure(testFailure!);
            var info = ReadInfo(VersionDir, Platform, out var problem, out bool noPlayer)
                ?? throw new Failure(noPlayer ? FailureKind.NoPlayer : FailureKind.Damaged, problem!);
            var playerDir = Path.Combine(Root, "player");
            var state = Path.Combine(Root, "state");
            var installed = Path.Combine(playerDir, info.Version);
            bool newer = NewerIsCurrent(info.Version, out var current);
            string done;
            if (newer)
            {
                installed = Path.Combine(playerDir, current!);
                done = $"Moono {current} is installed in {Root}";
            }
            else if (Directory.Exists(installed)) done = $"Moono {info.Version} is installed in {Root}";
            else
            {
                byte[] manifest, marker, modInfo;
                try
                {
                    manifest = File.ReadAllBytes(Path.Combine(VersionDir, info.Manifest));
                    marker = File.ReadAllBytes(Path.Combine(VersionDir, PlayerFiles.MarkerFile));
                    modInfo = File.ReadAllBytes(Path.Combine(VersionDir, PlayerFiles.ModInfoFile));
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    if (PlayerFiles.IsVirusError(e)) throw new Failure(FailureKind.Antivirus, $"Your antivirus wrongly flagged {info.Manifest} and blocked it");
                    throw new Failure(FailureKind.Damaged, $"its manifest can't be read (the download is incomplete?): {e.Message}");
                }
                problem = PlayerFiles.Copy(Path.Combine(VersionDir, info.Folder), manifest, info.Manifest, marker, modInfo, playerDir, info.Version,
                    Windows ? "OniMoono.exe" : "OniMoono", processId, makeExecutable, out var error, out bool inItem, out var file);
                if (problem != null)
                {
                    if (PlayerFiles.IsVirusError(error)) throw new Failure(FailureKind.Antivirus, $"Your antivirus wrongly flagged {file ?? "a Moono file"} and blocked it");
                    if (inItem && error == null && Diagnose(info, manifest) is { } blocked) throw new Failure(FailureKind.Antivirus, blocked);
                    throw new Failure(inItem ? FailureKind.Damaged : KindOf(error), problem);
                }
                done = $"Moono {info.Version} installed in {Root}";
            }
            try
            {
                InstallEntry(installed, makeExecutable);
                Directory.CreateDirectory(state);
                if (!KeepsSource(ReadState(Path.Combine(state, "source")), info.Version)) File.WriteAllText(Path.Combine(state, "source"), ItemRoot + "\n");
                if (!newer) File.WriteAllText(Path.Combine(state, "current"), info.Version + "\n");
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { throw new Failure(KindOf(e), e.Message); }
            return done;
        }

        /// What an error writing the install says to do: free space, permissions, or neither; or
        /// that the antivirus blocked a file.
        public static FailureKind KindOf(Exception? e)
        {
            if (PlayerFiles.IsVirusError(e)) return FailureKind.Antivirus;
            if (e is UnauthorizedAccessException) return FailureKind.Permission;
            return e is IOException && IsDiskFull(e.HResult) ? FailureKind.DiskFull : FailureKind.Other;
        }

        /// A full disk's HResult: Windows' ERROR_DISK_FULL or ERROR_HANDLE_DISK_FULL (Mono and
        /// .NET on Windows; Mono on Linux maps ENOSPC to the latter), or .NET on Unix's ENOSPC.
        public static bool IsDiskFull(int hresult) =>
            hresult == unchecked((int)0x80070070) || hresult == unchecked((int)0x80070027) || hresult == 28;

        /// Why the copy found a file missing or not matching, when it looks like an antivirus's
        /// doing: the details for the dialog, else null (a damaged download). Every player file
        /// of the manifest is checked, and only program files (PlayerFiles.IsProgram) may be bad.
        /// With Steam's copy of the item at hand, each must be whole there (taken after the
        /// download); without one, each must be missing or empty (a quarantine's marks; a
        /// truncated file can't be told from a damaged one without its size). Any other file bad,
        /// or the same files bad in Steam's copy too, is a damaged download.
        public string? Diagnose(VersionInfo info, byte[] manifest)
        {
            var lines = PlayerFiles.ParseManifest(manifest);
            if (lines == null) return null;
            var player = lines.Where(l => l.Path.StartsWith("player/", StringComparison.Ordinal) && PlayerFiles.IsPlainRelative(l.Path)).ToList();
            var bad = player.Where(l => !Whole(Path.Combine(VersionDir, info.Folder, l.Path), l.Hash)).ToList();
            if (bad.Count == 0 || !bad.All(l => PlayerFiles.IsProgram(l.Path))) return null;
            string names = Names(bad.Select(l => l.Path).ToList());
            bool one = bad.Count == 1;
            var steam = SteamVersionDir();
            if (steam == null)
                return bad.All(l => Gone(Path.Combine(VersionDir, info.Folder, l.Path))) ? $"{names} {(one ? "is" : "are")} missing or empty" : null;
            if (!bad.All(l => Whole(Path.Combine(steam, info.Folder, l.Path), l.Hash))) return null;
            return $"{names} {(one ? "was" : "were")} removed after download";
        }

        /// Up to five names in a list ("a", "a and b", "a, b and c"), then how many more.
        public static string Names(IReadOnlyList<string> names)
        {
            var shown = names.Take(5).ToList();
            if (names.Count > 5) return string.Join(", ", shown) + $" and {names.Count - 5} more";
            return shown.Count == 1 ? shown[0] : string.Join(", ", shown.Take(shown.Count - 1)) + " and " + shown[shown.Count - 1];
        }

        /// A failure's text as the dialog's details line: one plain sentence, in English (the
        /// log keeps it as it came). The installer's "its manifest" becomes "The manifest", the
        /// download remark the reason line already makes goes, and it ends with a period.
        public static string Plain(string detail)
        {
            var text = detail.Trim().Replace(" (the download is incomplete?)", "").Replace(" (the download is incomplete)", "");
            if (text.StartsWith("its ", StringComparison.Ordinal)) text = "The " + text.Substring(4);
            int space = text.IndexOf(' ');
            var first = space < 0 ? text : text.Substring(0, space);
            if (first.Length > 0 && first.All(char.IsLetter) && char.IsLower(first[0])) text = char.ToUpperInvariant(text[0]) + text.Substring(1);
            return text.Length == 0 || ".!?".IndexOf(text[text.Length - 1]) >= 0 ? text : text + ".";
        }

        /// This version's folder in Steam's copy of the item, when there is one apart from this.
        string? SteamVersionDir()
        {
            if (string.IsNullOrEmpty(SteamCopy)) return null;
            try
            {
                var steam = Path.GetFullPath(SteamCopy).TrimEnd('/', '\\');
                if (string.Equals(steam, ItemRoot, Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) || !Directory.Exists(steam)) return null;
                var dir = Path.Combine(steam, Path.GetRelativePath(ItemRoot, VersionDir));
                return Directory.Exists(dir) ? dir : null;
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is IOException) { return null; }
        }

        /// Whether the file at `path` is missing or empty.
        static bool Gone(string path)
        {
            try { return !File.Exists(path) || new FileInfo(path).Length == 0; }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return false; }
        }

        /// Whether the file at `path` is there, not empty, and has the manifest's hash.
        static bool Whole(string path, string hash)
        {
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length == 0) return false;
                using var stream = File.OpenRead(path);
                using var sha = SHA256.Create();
                return string.Concat(sha.ComputeHash(stream).Select(b => b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture))) == hash;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return false; }
        }

        /// The failure the test hook names: each as the real one comes, through the same
        /// classification (KindOf), with a made-up detail.
        Failure TestFailure(string name)
        {
            var player = Path.Combine(Root, "player");
            return name switch
            {
                "damaged" => new Failure(FailureKind.Damaged, $"player/{(Windows ? "OniMoono.exe" : "OniMoono")} is missing (the download is incomplete)"),
                "no-player" => new Failure(FailureKind.NoPlayer, $"version 2026.11.10.01 has no {Platform} player"),
                "permission" => FromError(new UnauthorizedAccessException($"Access to the path '{player}' is denied.")),
                "disk-full" => FromError(new IOException($"Disk full. Path {player}", unchecked((int)0x80070027))),
                "antivirus" => new Failure(FailureKind.Antivirus, "player/OniMoono.dll is missing or empty"),
                _ => FromError(new IOException($"Sharing violation on path {player}")),
            };
            static Failure FromError(Exception e) => new Failure(KindOf(e), e.Message);
        }

        /// Whether Install copies a version, the slow part (about 100 MB, every file hashed),
        /// rather than only putting the entry point and the state in place: the item's version
        /// isn't installed and no newer one is current. False when moono.json can't be read
        /// (Install then fails at once).
        public bool NeedsCopy() =>
            ReadInfo(VersionDir, Platform, out _) is { } info && !NewerIsCurrent(info.Version, out _)
            && !Directory.Exists(Path.Combine(Root, "player", info.Version));

        /// Whether state\current names an installed version newer than `version`.
        bool NewerIsCurrent(string version, out string? current)
        {
            current = ReadState(Path.Combine(Root, "state", "current"));
            return current != null && current[0] != '.' && current.All(c => char.IsLetterOrDigit(c) || c == '.' || c == '-')
                && PlayerFiles.CompareVersions(current, version) > 0
                && File.Exists(Path.Combine(Root, "player", current, Windows ? "OniMoono.exe" : "OniMoono"));
        }

        /// A state file's line, or null.
        static string? ReadState(string path)
        {
            try { return File.Exists(path) && File.ReadAllText(path).Trim() is { Length: > 0 } text && PlainLine(text) ? text : null; }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return null; }
        }

        static bool PlainLine(string text) => text.IndexOf('\n') < 0 && text.IndexOf('\0') < 0;

        /// Whether the recorded source stays: another folder that still holds Moono's item,
        /// in a version not older than this one (Steam's copy of the item, which Moono records).
        bool KeepsSource(string? recorded, string version)
        {
            if (recorded == null) return false;
            try
            {
                if (string.Equals(Path.GetFullPath(recorded).TrimEnd('/', '\\'), ItemRoot, Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return false;
                return ReadInfo(recorded, Platform, out _) is { } other && PlayerFiles.CompareVersions(other.Version, version) >= 0;
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is IOException) { return false; }
        }

        /// The entry point, as Entry.Install puts it: on Windows the version's OniMoono.exe as
        /// OniMoono.exe and Restarter.exe (PlayerFiles.InstallWindowsEntry), on Linux the
        /// version's own executable, or the shell script for an apphost's
        /// (PlayerFiles.InstallLinuxEntry).
        void InstallEntry(string versionDir, Action<string>? makeExecutable)
        {
            if (Windows) PlayerFiles.InstallWindowsEntry(Root, versionDir);
            else PlayerFiles.InstallLinuxEntry(Root, versionDir, makeExecutable);
        }

        /// Why an install failed, as the dialog advises on it.
        public enum FailureKind
        {
            /// The item's files the game loaded the loader from: missing, not matching their
            /// manifest, or unreadable.
            Damaged,
            /// The item's version has no player for this platform.
            NoPlayer,
            /// The install folder can't be written to.
            Permission,
            /// The disk is full.
            DiskFull,
            /// An antivirus blocked or removed a file: Windows said so, or only program files are
            /// missing or damaged (ItemInstall.Diagnose).
            Antivirus,
            /// Anything else (an error the install did not expect).
            Other,
        }

        public sealed class Failure : Exception
        {
            public readonly FailureKind Kind;

            public Failure(FailureKind kind, string message) : base(message) => Kind = kind;
        }
    }
}
