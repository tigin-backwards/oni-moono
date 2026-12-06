#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace OniMoono.Host.Sandbox
{
    /// Links in the game's folders that point out of them (a colony's auto_save moved to another
    /// drive: a symbolic link on Linux and macOS, a junction or link on Windows). The sandbox
    /// follows none by itself (Landlock, Seatbelt and the AppContainer check where a path leads),
    /// so the launcher, outside the sandbox, finds them at each sandboxed start and shares each
    /// target with the right of the folder holding the link: read and write. The game can't make
    /// a link of its own (Linux: no MAKE_SYM; macOS: the profile refuses one; Windows: a junction
    /// only to a folder the game may write already), so each one found is the player's. The
    /// grants are made once, when the sandbox starts; the walk is bounded (depth, entries,
    /// links). Plain .NET: the tests compile it in.
    internal static class SandboxLinks
    {
        /// A link found and its final target; `Refused`: why that can't be shared (Windows: a
        /// drive without permissions), null when it is.
        public sealed record Found(string Link, string Target, string? Refused = null);

        /// What the walk needs: the game's folders (read and write), how paths compare (Windows
        /// and macOS ignore case), a link's final target (null when it leads nowhere), and what
        /// can't be shared at all (Windows: a drive without permissions).
        public sealed record Inputs(IReadOnlyList<string> Roots, bool IgnoreCase, Func<FileSystemInfo, string?> Target,
            Func<string, string?>? Unshareable = null, int MostDepth = 8, int MostEntries = 20000, int MostLinks = 32);

        /// The links found under the roots, in the order met (a folder's entries by name).
        public static List<Found> Find(Inputs i)
        {
            var found = new List<Found>();
            var comparison = i.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var roots = i.Roots.Select(Trim).ToList();
            int entries = 0;
            foreach (var root in roots)
            {
                var queue = new Queue<(string Folder, int Depth)>();
                queue.Enqueue((root, 0));
                while (queue.Count > 0 && entries < i.MostEntries && found.Count < i.MostLinks)
                {
                    var (folder, depth) = queue.Dequeue();
                    List<FileSystemInfo> list;
                    try
                    {
                        list = new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 })
                            .OrderBy(e => e.Name, StringComparer.Ordinal).ToList();
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                    foreach (var entry in list)
                    {
                        if (++entries > i.MostEntries || found.Count >= i.MostLinks) break;
                        string? link;
                        try { link = entry.LinkTarget; }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                        if (link == null)
                        {
                            if (entry is DirectoryInfo && depth + 1 < i.MostDepth) queue.Enqueue((entry.FullName, depth + 1));
                            continue;
                        }
                        string? target;
                        try { target = i.Target(entry); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { target = null; }
                        if (target == null || !(File.Exists(target) || Directory.Exists(target))) continue; // leads nowhere: nothing to share
                        target = Trim(target);
                        if (roots.Any(r => string.Equals(target, r, comparison) || Under(target, r, comparison))) continue; // inside the game's folders
                        found.Add(new Found(entry.FullName, target, i.Unshareable?.Invoke(target)));
                    }
                }
            }
            return found;
        }

        /// Whether `path` is below `folder`.
        public static bool Under(string path, string folder, StringComparison comparison)
        {
            if (folder.Length == 0 || path.Length <= folder.Length || !path.StartsWith(folder, comparison)) return false;
            char next = path[folder.Length];
            return next == '/' || next == '\\' || folder.EndsWith('/') || folder.EndsWith('\\');
        }

        static string Trim(string path) => path.Length > 1 ? Path.TrimEndingDirectorySeparator(path) : path;

        /// The launcher's lines for what was found (Player.log).
        public static IEnumerable<string> Lines(IEnumerable<Found> found) => found.Select(f =>
            f.Refused != null ? $"sandbox: not following link {f.Link} → {f.Target}: {f.Refused}" : $"sandbox: following link {f.Link} → {f.Target} (read and write)");

        /// Each link found, with why it was refused (null: followed): for SandboxDenied.
        public static Dictionary<string, string?> ByLink(IEnumerable<Found> found)
        {
            var map = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var f in found) map[f.Link] = f.Refused;
            return map;
        }

        /// The targets to share, read and write, each once.
        public static IEnumerable<string> Grants(IEnumerable<Found> found, bool ignoreCase) =>
            found.Where(f => f.Refused == null).Select(f => f.Target).Distinct(ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        /// A link's final target with every link on the way resolved (realpath), or null.
        public static unsafe string? RealPath(FileSystemInfo link)
        {
            byte* resolved = stackalloc byte[4096];
            var p = Marshal.StringToCoTaskMemUTF8(link.FullName);
            try { return realpath((byte*)p, resolved) == null ? null : Marshal.PtrToStringUTF8((IntPtr)resolved); }
            finally { Marshal.FreeCoTaskMem(p); }
        }

        [DllImport("libc", SetLastError = true)]
        static extern unsafe byte* realpath(byte* path, byte* resolved);
    }
}
