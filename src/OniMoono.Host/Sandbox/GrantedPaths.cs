#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OniMoono.Host.Sandbox
{
    /// Whether a path a sandboxed caller names for something outside the sandbox to act on (the
    /// launcher's Explorer, steam.exe's download or upload) lies in one of the sandbox's own
    /// folders (`roots`), in plain words: a full path on this computer's drives, without `..`,
    /// short (8.3) names, `\\?\` or UNC prefixes, alternate data streams, devices' names or wildcards, under a
    /// root at a `\`, and with no junction or symbolic link below the root (every part of it that
    /// exists checked). Plain .NET: the tests check it with folders and links of their own.
    internal static class GrantedPaths
    {
        /// A junction or symbolic link (anything that names another place). OneDrive's
        /// placeholders and other reparse points that don't are not links.
        public static bool IsLink(FileSystemInfo info) => info.LinkTarget != null;

        static readonly System.Text.RegularExpressions.Regex ShortName = new(@"~[0-9]+(\.|$)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        static readonly System.Text.RegularExpressions.Regex Devices = new(@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])(\..*)?$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        /// Windows' paths compare without case; Linux's with it (`Game` and `game` are two folders).
        public static StringComparison Comparison => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        public static IReadOnlyList<string> Normalize(IEnumerable<string> roots) =>
            roots.Where(r => !string.IsNullOrEmpty(r)).Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r))).Distinct(StringComparer.FromComparison(Comparison)).ToList();

        /// The full path and the root it is under, or why not.
        public static (string? Full, string? Root, string? Why) Check(string? asked, IReadOnlyList<string> roots, Func<FileSystemInfo, bool>? isLink = null)
        {
            isLink ??= IsLink;
            if (string.IsNullOrWhiteSpace(asked)) return (null, null, "no path");
            if (asked.IndexOfAny(['*', '?', '"', '<', '>', '|', '\0']) >= 0) return (null, null, "not a plain path");
            if (asked.StartsWith(@"\\", StringComparison.Ordinal) || asked.StartsWith("//", StringComparison.Ordinal))
                return (null, null, "not a path on this computer's drives (\\\\?\\, \\\\.\\ or a network path)");
            // A colon past the drive's: an alternate data stream.
            if (asked.IndexOf(':', asked.Length >= 2 && asked[1] == ':' ? 2 : 0) >= 0) return (null, null, "not a plain path (a stream)");
            var parts = asked.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Any(p => p == ".." || p == ".")) return (null, null, "a path with . or ..");
            // A short name (PROGRA~1): it can name a folder other than the one it reads as.
            if (parts.Any(p => ShortName.IsMatch(p))) return (null, null, "a short (8.3) name");
            if (parts.Any(p => p.EndsWith('.') || p.EndsWith(' '))) return (null, null, "a name ending in a dot or space");
            // A device's name (NUL, CON, COM1…, with any extension) names the device, not a file.
            if (parts.Any(p => Devices.IsMatch(p))) return (null, null, "a device's name");
            if (!Path.IsPathFullyQualified(asked)) return (null, null, "not a full path");
            string full;
            try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(asked)); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return (null, null, "not a plain path"); }
            var root = roots.FirstOrDefault(r => Within(full, r));
            if (root == null) return (null, null, "outside the sandbox's folders");
            var at = root;
            foreach (var part in full[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
            {
                at = Path.Combine(at, part);
                FileSystemInfo info = Directory.Exists(at) ? new DirectoryInfo(at) : new FileInfo(at);
                if (!info.Exists) break;
                try
                {
                    if (isLink(info)) return (null, null, $"{at} is a junction or link");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return (null, null, $"{at} could not be checked: {e.Message}");
                }
            }
            return (full, root, null);
        }

        public static bool Within(string path, string root) =>
            path.Equals(root, Comparison)
            || path.Length > root.Length && path.StartsWith(root, Comparison)
               && (path[root.Length] == Path.DirectorySeparatorChar || path[root.Length] == Path.AltDirectorySeparatorChar);
    }
}
