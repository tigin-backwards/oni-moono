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
    internal sealed class FolderOpening(IEnumerable<string> roots, IEnumerable<string>? writable = null)
    {
        public readonly IReadOnlyList<string> Roots = GrantedPaths.Normalize(roots);
        /// The roots the game writes (its Documents and LocalLow folders): a folder there may hold
        /// what a mod put there for Explorer (ShellFile).
        public readonly IReadOnlyList<string> Writable = GrantedPaths.Normalize(writable ?? []);

        /// Files Explorer reads when it shows a folder, which can make it reach a share or a
        /// WebDAV server as the player (an icon's path: desktop.ini, a shortcut's or an Internet
        /// shortcut's icon, a shell command file, a library or search connector).
        static readonly string[] ShellExtensions = [".lnk", ".url", ".scf", ".library-ms", ".searchconnector-ms"];

        /// The first file in `folder` Explorer would read (ShellExtensions, desktop.ini there or in a
        /// folder in it), or null; up to `most` entries looked at, more is refused too.
        public static string? ShellFile(string folder, int most = 5000)
        {
            try
            {
                int seen = 0;
                foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                {
                    if (++seen > most) return $"more than {most} entries";
                    if (entry is DirectoryInfo sub)
                    {
                        if (File.Exists(Path.Combine(sub.FullName, "desktop.ini"))) return Path.Combine(sub.Name, "desktop.ini");
                        continue;
                    }
                    if (entry.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
                        || Array.Exists(ShellExtensions, e => entry.Name.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
                        return entry.Name;
                }
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return "it could not be read";
            }
        }

        /// Shows `folder` in Explorer, with `item` (in it) selected when not null; `root` is the
        /// root it is under, for the launcher's own check of what it opens
        /// (SandboxWindows.OpenFolder). An exception is a refusal.
        public Action<string, string?, string> Open = (_, _, _) => throw new InvalidOperationException("no way to open folders here");

        /// Tests: a stand-in for the junction and link check.
        public Func<FileSystemInfo, bool>? IsLink { get; init; }

        public sealed record Checked(string Folder, string? Item, string Root);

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
            if (Writable.Any(w => GrantedPaths.Within(folder, w)) && ShellFile(folder) is { } shell)
                return (null, $"it holds {shell}, which Explorer would read (a mod could have put it there)");
            return (new Checked(folder, item, root!), null);
        }
    }
}
