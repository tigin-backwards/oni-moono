#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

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
        static readonly string[] ShellExtensions = [".lnk", ".url", ".scf", ".library-ms", ".searchconnector-ms", ".search-ms", ".website", ".pif", ".theme", ".themepack", ".deskthemepack"];

        /// A name ending in a class ID (`x.{GUID}`): Explorer shows such a folder as that class's
        /// shell folder (the Network's, which browses the local network as the player; a control
        /// panel), not as the folder.
        static readonly System.Text.RegularExpressions.Regex ClassId = new(@"\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}\s*$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);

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

        /// macOS and Windows: what Finder (`open -R`) or Explorer (SHOpenFolderAndSelectItems)
        /// reveals to show `folder`, or `item` selected in it. A reveal shows an item selected in
        /// its folder and never opens it, whatever is at its path by then: the game can swap the
        /// folder after the check (macOS: for a link to an app bundle, which `open FOLDER` would
        /// start outside the sandbox; Windows: for a file, which `explorer.exe FOLDER` would open
        /// as a double click does). So the folder's first entry not hidden is revealed, which
        /// shows the folder with it selected; an empty folder is revealed itself, selected in the
        /// folder above it.
        public static string RevealTarget(string folder, string? item)
        {
            if (item != null) return item;
            try
            {
                foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                    if ((entry.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0) return entry.FullName;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return folder;
        }

        /// Linux: the folder shown by FileManager1.ShowFolders (the desktop's file manager, on the
        /// session bus), which starts nothing; its file: URI with every byte but the unreserved
        /// ones and `/` escaped, so dbus-send's commas split nothing. False when no file manager
        /// answered.
        public static bool ShowFolder(string full, string program = "dbus-send")
        {
            var uri = new StringBuilder("file://");
            foreach (var b in Encoding.UTF8.GetBytes(full + "/"))
                if (b is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9' or (byte)'/' or (byte)'-' or (byte)'_' or (byte)'.' or (byte)'~') uri.Append((char)b);
                else uri.Append('%').Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
            var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "--session", "--print-reply", "--reply-timeout=5000", "--dest=org.freedesktop.FileManager1", "/org/freedesktop/FileManager1",
                         "org.freedesktop.FileManager1.ShowFolders", "array:string:" + uri, "string:" })
                start.ArgumentList.Add(a);
            try
            {
                using var p = Process.Start(start);
                if (p == null) return false;
                _ = p.StandardOutput.ReadToEndAsync();
                _ = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(10_000)) { p.Kill(); return false; }
                return p.ExitCode == 0;
            }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }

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
            // An app bundle is a program to macOS, not a folder to show: one in the Workshop's
            // downloads or made before the sandbox carries no quarantine. (The launcher only
            // reveals in Finder, which starts nothing, RevealTarget.)
            if (item == null && IsBundle(folder)) return (null, "an app or other bundle: the sandbox opens folders and runs nothing");
            if (full[root!.Length..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(p => ClassId.IsMatch(p)) is { } named)
                return (null, $"{named} is named with a class ID, which Explorer shows as that class's folder");
            if (Again(folder) is { } shellFile) return (null, shellFile);
            return (new Checked(folder, item, root!), null);
        }
    }
}
