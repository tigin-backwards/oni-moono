#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OniMoono.Host.Sandbox
{
    /// Where a Process.Start in the sandbox goes (SandboxChild.StartPrefix): sorted from its file
    /// name and arguments alone (and whether a path is a folder), so the tests check it. Every
    /// folder it names is checked again by the launcher (FolderOpening), which alone decides.
    internal static class StartRoute
    {
        public enum Route { Page, Folder, Restart, Blocked }

        /// `Target`: the page, the folder (or the item to select in its folder: `Select`), what
        /// restarts, or the command line refused; `Why` for a refusal.
        public sealed record Result(Route Kind, string Target, bool Select = false, string Why = "");

        /// This game's Steam app: `steam://rungameid/457140` starts it again.
        public const string GameAppId = "457140";

        /// `restarter`: Linux's, the Restarter script beside the player (App.Restart starts it); no
        /// other program of that name is a restart.
        public static Result Of(string file, IReadOnlyList<string>? argumentList, string arguments, Func<string, bool> isFolder, string? restarter = null)
        {
            var command = argumentList != null ? string.Join(" ", argumentList.Prepend(file)) : (file + " " + arguments).Trim();
            bool noArguments = argumentList == null ? arguments.Trim().Length == 0 : argumentList.Count == 0;
            if (Uri.TryCreate(file, UriKind.Absolute, out var url) && noArguments)
            {
                if (url.Scheme is "http" or "https") return new(Route.Page, url.AbsoluteUri);
                if (url.Scheme == "steam")
                    return IsGameStart(url) ? new(Route.Restart, url.OriginalString)
                        : new(Route.Blocked, command, Why: "the sandbox passes no steam:// link to Steam but the game's own restart");
                if (url.IsFile && file.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return new(Route.Folder, url.LocalPath);
            }
            if (FileName(file).Equals("Restarter.exe", StringComparison.OrdinalIgnoreCase)) return new(Route.Restart, "Restarter.exe");
            // macOS: App.Restart's Restarter.exe is the app bundle's Contents/MacOS/Restarter.
            if (FileName(file) == "Restarter" && file.Replace('\\', '/').EndsWith(".app/Contents/MacOS/Restarter", StringComparison.Ordinal))
                return new(Route.Restart, "Restarter");
            // Linux: the player's Restarter script (App.Restart). The desktop's opener (xdg-open on
            // Linux, open on macOS), which Application.OpenURL starts with the page, link or
            // folder (one argument).
            if (restarter != null && file == restarter) return new(Route.Restart, "Restarter");
            if (IsOpener(file))
            {
                var words = argumentList?.ToList() ?? SplitArguments(arguments);
                if (words.Count != 1 || words[0].Length == 0 || words[0].StartsWith('-'))
                    return new(Route.Blocked, command, Why: "the sandbox opens one page or folder at a time and starts no programs");
                var opened = Of(words[0], null, "", isFolder, restarter);
                return opened.Kind is Route.Page or Route.Folder || opened.Kind == Route.Restart && words[0].StartsWith("steam:", StringComparison.OrdinalIgnoreCase) ? opened
                    : new(Route.Blocked, command, Why: opened.Kind == Route.Blocked && opened.Why.Length > 0 && words[0].StartsWith("steam:", StringComparison.OrdinalIgnoreCase)
                        ? opened.Why : "the sandbox opens web pages and the game's folders, and starts no programs");
            }
            if (IsExplorer(file))
            {
                // Explorer splits its command line at commas, not spaces: an unquoted folder with
                // spaces in its name (Process.Start("explorer.exe", path)) is one folder.
                if (argumentList == null && !arguments.Contains('"') && !arguments.Contains(',') && arguments.Trim() is { Length: > 0 } whole
                    && whole.Contains(' ') && isFolder(whole))
                    return new(Route.Folder, whole);
                var words = argumentList?.ToList() ?? SplitArguments(arguments);
                // explorer [/n] [/e] [/root,X] [/select,]PATH: one folder, or one item to show in its folder.
                bool select = false;
                string? path = null;
                foreach (var word in words)
                {
                    var w = word.Trim();
                    if (w.Equals("/n", StringComparison.OrdinalIgnoreCase) || w.Equals("/e", StringComparison.OrdinalIgnoreCase)
                        || w.Equals("/n,", StringComparison.OrdinalIgnoreCase) || w.Equals("/e,", StringComparison.OrdinalIgnoreCase)) continue;
                    if (w.StartsWith("/select,", StringComparison.OrdinalIgnoreCase)) { select = true; w = w[8..]; }
                    else if (w.Equals("/select", StringComparison.OrdinalIgnoreCase)) { select = true; continue; }
                    else if (w.StartsWith("/e,", StringComparison.OrdinalIgnoreCase)) w = w[3..];
                    w = w.Trim().Trim('"');
                    if (w.Length == 0) continue;
                    if (path != null) return new(Route.Blocked, command, Why: "the sandbox opens one folder at a time and starts no programs");
                    path = w;
                }
                if (path == null) return new(Route.Blocked, command, Why: "the sandbox starts no programs (Explorer without a folder)");
                if (Uri.TryCreate(path, UriKind.Absolute, out var u) && u.IsFile) path = u.LocalPath;
                return new(Route.Folder, path, select);
            }
            if (noArguments && file.Length > 0 && isFolder(file)) return new(Route.Folder, file);
            return new(Route.Blocked, command, Why: "the sandbox starts no programs");
        }

        /// The file name, after a `\` or `/` (the same on any system, for the tests).
        static string FileName(string file) => file.Replace('/', '\\').Split('\\')[^1];

        /// The desktop's opener (Application.OpenURL's): xdg-open on Linux, by name or path, and
        /// macOS's open, by name or its path (another program named open is no opener).
        static bool IsOpener(string file) => FileName(file) == "xdg-open" || file is "open" or "/usr/bin/open";

        static bool IsExplorer(string file)
        {
            var name = FileName(file);
            return name.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("explorer", StringComparison.OrdinalIgnoreCase);
        }

        /// `steam://rungameid/457140` (and `steam://run/457140`), with or without a slash or
        /// arguments after it.
        static bool IsGameStart(Uri url)
        {
            var verb = url.Host.ToLowerInvariant();
            var rest = url.AbsolutePath.Trim('/').Split('/')[0];
            return verb is "rungameid" or "run" && rest == GameAppId;
        }

        /// Windows' command line split as the C runtime does, near enough for a path: spaces
        /// separate, quotes group (and are dropped).
        internal static List<string> SplitArguments(string arguments)
        {
            var words = new List<string>();
            var word = new System.Text.StringBuilder();
            bool quoted = false, any = false;
            foreach (var c in arguments)
            {
                if (c == '"') { quoted = !quoted; any = true; continue; }
                if (char.IsWhiteSpace(c) && !quoted)
                {
                    if (any) words.Add(word.ToString());
                    word.Clear();
                    any = false;
                    continue;
                }
                word.Append(c);
                any = true;
            }
            if (any) words.Add(word.ToString());
            return words;
        }
    }
}
