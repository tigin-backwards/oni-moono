#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace OniMoono.Host.Launch
{
    /// One of Moono's own assemblies (in its player folder: the host's, the runtime's, engine/'s,
    /// packages/') that the runtime couldn't open although the file is on disk: security software
    /// blocking it, most likely (crashes#44: the player's mscorlib.dll, as Harmony first loaded,
    /// "file not found" moments after the versioned start had found it). A message for the player
    /// (StartText.OwnFileBlocked), not a .NET exception. Only a load failure that names such a
    /// file (by its path, or by an assembly name the runtime takes from that folder) and is "file
    /// not found", "path not found", "access denied", or a sharing or lock violation (another
    /// program holds the file: crashes#46, a facade in engine/ as the game first used it; the
    /// resolver tries such a file again for a moment first, GameFiles.OpenShortly) counts;
    /// anything else is left to crash. A file there that a plain read opens but that doesn't match
    /// its version's release manifest (a versioned install keeps it, PlayerFiles.SavedManifestFile)
    /// is damaged, not blocked (crashes#47: netstandard.dll, zeros on disk after an install, is
    /// "file not found" to the runtime): the player deletes the version's folder.
    internal static class OwnFiles
    {
        public sealed record Blocked(string Path, int HResult);

        const int FileNotFound = unchecked((int)0x80070002), PathNotFound = unchecked((int)0x80070003), AccessDenied = unchecked((int)0x80070005);

        /// The blocked own file in `e` or the exceptions it wraps, else null.
        public static Blocked? Find(Exception? e) => Find(e, AppContext.BaseDirectory, TrustedAssemblies(), File.Exists);

        /// `hostDir`: Moono's player folder. `trusted`: the runtime's trusted platform assemblies,
        /// which an assembly name resolves to. `exists`: whether a file is on disk.
        public static Blocked? Find(Exception? e, string hostDir, IReadOnlyCollection<string> trusted, Func<string, bool> exists)
        {
            for (; e != null; e = e.InnerException)
            {
                if (e.HResult is not (FileNotFound or PathNotFound or AccessDenied or GameFiles.SharingViolation or GameFiles.LockViolation)) continue;
                var name = e switch
                {
                    FileNotFoundException f => f.FileName,
                    FileLoadException l => l.FileName,
                    _ => null,
                };
                if (OwnPath(name, hostDir, trusted) is { } path && exists(path)) return new Blocked(path, e.HResult);
            }
            return null;
        }

        /// The file in `hostDir` that `name` (a path, or an assembly's name) stands for, else null.
        static string? OwnPath(string? name, string hostDir, IReadOnlyCollection<string> trusted)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (Path.IsPathFullyQualified(name)) return Within(name, hostDir) ? Path.GetFullPath(name) : null;
            string? simple;
            try
            {
                simple = new AssemblyName(name).Name;
            }
            catch (Exception e) when (e is ArgumentException or FileLoadException)
            {
                return null;
            }
            if (string.IsNullOrEmpty(simple)) return null;
            return trusted.FirstOrDefault(t => Path.IsPathFullyQualified(t) && Within(t, hostDir)
                && string.Equals(Path.GetFileNameWithoutExtension(t), simple, StringComparison.OrdinalIgnoreCase));
        }

        static bool Within(string path, string dir)
        {
            var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(path).StartsWith(folder, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }

        static string[] TrustedAssemblies() =>
            (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string)?.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries) ?? [];

        /// The folder to allow: a versioned install's root (the variable the entry point sets,
        /// VersionedInstall.RootVariable) when the player runs in it, else the player's folder.
        public static string Folder(string hostDir, Func<string, string?> env)
        {
            var root = env(Install.VersionedInstall.RootVariable);
            var here = Path.TrimEndingDirectorySeparator(Path.GetFullPath(hostDir));
            return !string.IsNullOrEmpty(root) && Path.IsPathFullyQualified(root) && Within(here, root) ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) : here;
        }

        /// Whether the file at `path`, in `hostDir` (Moono's player folder), reads in full but
        /// differs from the hash the release manifest saved there lists for it. False when the
        /// folder keeps no manifest (a player that isn't a versioned install's), the manifest
        /// doesn't list the file, or either can't be read.
        public static bool Damaged(string path, string hostDir)
        {
            try
            {
                var manifest = Path.Combine(hostDir, Install.PlayerFiles.SavedManifestFile);
                if (!Within(path, hostDir) || !File.Exists(manifest)) return false;
                var relative = "player/" + Path.GetRelativePath(Path.GetFullPath(hostDir), Path.GetFullPath(path)).Replace(Path.DirectorySeparatorChar, '/');
                var lines = Install.PlayerFiles.ParseManifest(Install.VersionedInstall.ReadCapped(manifest, Install.VersionedInstall.MaxManifest));
                if (lines?.FirstOrDefault(l => l.Path == relative).Hash is not { } hash) return false;
                using var file = File.OpenRead(path);
                return !string.Equals(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(file)), hash, StringComparison.Ordinal);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }

        /// The engine log's line: the file, the HRESULT and whether a plain read of it works now.
        public static string LogLine(Blocked blocked, Exception e) => LogLine(blocked, e, AppContext.BaseDirectory);

        /// `hostDir`: Moono's player folder (Damaged).
        public static string LogLine(Blocked blocked, Exception e, string hostDir)
        {
            string read;
            try
            {
                using (File.OpenRead(blocked.Path)) { }
                read = "a plain read of it works";
            }
            catch (Exception r) when (r is IOException or UnauthorizedAccessException)
            {
                read = $"a plain read of it fails too ({r.GetType().Name}, 0x{r.HResult:X8})";
            }
            var cause = Damaged(blocked.Path, hostDir)
                ? $"it doesn't match its version's release manifest ({Install.PlayerFiles.SavedManifestFile}): damaged on disk, as when the computer stops during an install"
                : "security software most likely blocks it";
            return $"own files: {blocked.Path} is there but the runtime couldn't open it (0x{blocked.HResult:X8}); {read}; {cause}: {e}";
        }

        /// The message for the player, in their language: delete the version's folder for a
        /// damaged file (StartText.OwnFileDamaged), else allow `folder` in the antivirus
        /// (StartText.OwnFileBlocked).
        public static string Message(Blocked blocked, string folder) => Message(blocked, folder, AppContext.BaseDirectory);

        /// `hostDir`: Moono's player folder (Damaged), the folder to delete.
        public static string Message(Blocked blocked, string folder, string hostDir) =>
            Damaged(blocked.Path, hostDir)
                ? StartText.Text(StartText.OwnFileDamaged, blocked.Path, Path.TrimEndingDirectorySeparator(Path.GetFullPath(hostDir)))
                : StartText.Text(StartText.OwnFileBlocked, blocked.Path, folder);
    }
}
