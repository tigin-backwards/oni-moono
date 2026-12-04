#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace OniMoono.Host.Sandbox
{
    /// The folders the launcher opens in Explorer for the sandboxed game (docs/SANDBOX.md,
    /// "Opening folders"): a mod's or the game's "open folder" (Application.OpenURL with a
    /// file:// URL, Process.Start of a folder or of explorer.exe with one). Only a folder inside
    /// the game's own folders (`roots`: its Documents and LocalLow folders, the game's folder, the
    /// Workshop's downloads), as GrantedPaths checks it; or one item in such a folder to select
    /// there. Nothing is ever run: Open shows the folder, it never hands a file to the shell.
    /// Plain .NET (the launcher sets Open; the tests check the paths).
    internal sealed class FolderOpening(IEnumerable<string> roots)
    {
        public readonly IReadOnlyList<string> Roots = GrantedPaths.Normalize(roots);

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
            return (new Checked(folder, item, root!), null);
        }
    }
}
