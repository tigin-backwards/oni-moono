#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OniMoono.Host.Sandbox
{
    /// The log named with `--log`. In the sandbox it can be in a folder the game may not write,
    /// where the game could not open its log and ended before it could say so (#234).
    internal static class NamedLog
    {
        /// The named log, made when missing; null, told in `lines`, when it can't be opened: the
        /// usual log is then written instead.
        public static string? Usable(string? logPath, List<string> lines)
        {
            if (logPath == null) return null;
            try
            {
                // Refused in the sandbox for a folder that is there but not shared, though the
                // file in it is: opening the file decides.
                try { Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(logPath))!); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                using var file = new FileStream(logPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
                return logPath;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                lines.Add($"log: {logPath} could not be opened ({e.Message}); this file instead");
                return null;
            }
        }

        /// The file for the sandbox to share (it exists: Usable), or null without a named log and
        /// for one in a folder the game may write (`writable`).
        public static string? ToShare(string? logPath, IEnumerable<string> writable, bool ignoreCase)
        {
            if (logPath == null) return null;
            var path = Path.GetFullPath(logPath);
            var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return writable.Any(folder => path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, comparison)) ? null : path;
        }
    }
}
