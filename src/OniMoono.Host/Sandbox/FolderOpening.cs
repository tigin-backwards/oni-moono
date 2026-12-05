#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OniMoono.Host.Sandbox
{
    /// The folders the launcher opens in Explorer for the sandboxed game (docs/SANDBOX.md,
    /// "Opening folders"): a mod's or the game's "open folder" (Application.OpenURL with a
    /// file:// URL, Process.Start of a folder or of explorer.exe with one). Only a folder inside
    /// the game's own folders (`roots`: its Documents and LocalLow folders, the game's folder, the
    /// Workshop's downloads), as GrantedPaths checks it; or one item in such a folder to select
    /// there. Nothing is ever run: Open shows the folder, it never hands a file to the shell.
    /// Plain .NET (the launcher sets Open; the tests check the paths).
    internal sealed class FolderOpening(IEnumerable<string> roots, IEnumerable<string>? writable = null, IEnumerable<string>? workshop = null)
    {
        public readonly IReadOnlyList<string> Roots = GrantedPaths.Normalize(roots);
        /// The roots the game writes (its Documents and LocalLow folders): a folder there may hold
        /// what a mod put there for Explorer (ShellFile), at any depth (Explorer reads what its
        /// window shows, and the player can go deeper in it).
        public readonly IReadOnlyList<string> Writable = GrantedPaths.Normalize(writable ?? []);
        /// The Workshop's downloads: any item can ship such files, and Steam can update an item
        /// while its folder is shown, so a folder there is refused with one at any depth.
        public readonly IReadOnlyList<string> Workshop = GrantedPaths.Normalize(workshop ?? []);

        /// Files Explorer reads when it shows a folder, which can make it reach a share or a
        /// WebDAV server as the player (an icon's path: desktop.ini, a shortcut's or an Internet
        /// shortcut's icon, a shell command file, a library or search connector, a website, a
        /// program information file, a theme).
        static readonly string[] ShellExtensions = [".lnk", ".url", ".scf", ".library-ms", ".searchconnector-ms", ".website", ".pif", ".theme", ".themepack", ".deskthemepack"];

        static bool IsShellFile(string name) =>
            name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || Array.Exists(ShellExtensions, e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));

        /// The first file in `folder` Explorer would read (ShellExtensions, desktop.ini there or in a
        /// folder in it; with `deep`, any of them at any depth), or null; up to `most` entries
        /// looked at, more is refused too.
        public static string? ShellFile(string folder, int most = 5000, bool deep = false)
        {
            try
            {
                int seen = 0;
                var options = new EnumerationOptions { RecurseSubdirectories = deep, IgnoreInaccessible = false, AttributesToSkip = 0 };
                foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options))
                {
                    if (++seen > most) return $"more than {most} entries";
                    if (entry is DirectoryInfo sub)
                    {
                        if (!deep && File.Exists(Path.Combine(sub.FullName, "desktop.ini"))) return Path.Combine(sub.Name, "desktop.ini");
                        continue;
                    }
                    if (IsShellFile(entry.Name)) return Path.GetRelativePath(folder, entry.FullName);
                }
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return "it could not be read";
            }
        }

        /// Why `folder` (one Check allowed) is not to be shown now: a file Explorer would read put
        /// there since. The launcher asks again just before Explorer starts.
        public string? Again(string folder)
        {
            if (Workshop.Any(w => GrantedPaths.Within(folder, w)) && ShellFile(folder, 20_000, deep: true) is { } deep)
                return $"it holds {deep}, which Explorer would read (a Workshop item can ship it)";
            if (Writable.Any(w => GrantedPaths.Within(folder, w)) && ShellFile(folder, 20_000, deep: true) is { } shell)
                return $"it holds {shell}, which Explorer would read (a mod could have put it there)";
            return null;
        }

        /// Shows `folder` in Explorer, with `item` (in it) selected when not null; `root` is the
        /// root it is under, for the launcher's own check of what it opens
        /// (SandboxWindows.OpenFolder). An exception is a refusal.
        public Action<string, string?, string> Open = (_, _, _) => throw new InvalidOperationException("no way to open folders here");

        /// Tests: a stand-in for the junction and link check.
        public Func<FileSystemInfo, bool>? IsLink { get; init; }

        public sealed record Checked(string Folder, string? Item, string Root);

        /// A folder macOS treats as a package (an app, a plug-in): its name has a bundle's
        /// extension, or it holds Contents/Info.plist.
        public static bool IsBundle(string folder) =>
            Path.GetExtension(Path.TrimEndingDirectorySeparator(folder)).ToLowerInvariant() is ".app" or ".bundle" or ".plugin" or ".framework" or ".appex" or ".xpc" or ".workflow" or ".prefpane" or ".saver" or ".mpkg"
            || File.Exists(Path.Combine(folder, "Contents", "Info.plist"));

        /// The folder to show (and the item to select), or why not.
        public (Checked? Ok, string? Why) Check(string? asked, bool select)
        {
            // Explorer reads commas as separators between its own switches.
            if (asked?.Contains(',') == true) return (null, "a comma in the path");
            var (full, root, why) = GrantedPaths.Check(asked, Roots, IsLink);
            if (full == null) return (null, why == "outside the sandbox's folders" ? "outside the game's folders" : why);
            string folder = full;
            string? item = null;
            if (select)
            {
                if (full.Length <= root!.Length) return (null, "outside the game's folders");
                item = full;
                folder = Path.GetDirectoryName(full)!;
            }
            if (!Directory.Exists(folder)) return (null, File.Exists(folder) ? "a file, not a folder: the sandbox opens folders and runs nothing" : "no such folder");
            if (item != null && !File.Exists(item) && !Directory.Exists(item)) return (null, "no such file or folder to select");
            // macOS opens an app bundle (`open FOLDER`) by starting it, outside the sandbox: one in
            // the Workshop's downloads or made before the sandbox carries no quarantine.
            if (item == null && IsBundle(folder)) return (null, "an app or other bundle: the sandbox opens folders and runs nothing");
            if (Again(folder) is { } shellFile) return (null, shellFile);
            return (new Checked(folder, item, root!), null);
        }
    }
}
