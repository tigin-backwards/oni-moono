#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;

namespace OniMoono.Host.Launch
{
    /// A game assembly the runtime refuses as it loads (AssemblyPolicy.Resolve): its file is
    /// damaged or not a .NET image. Thrown from the load context's resolver, so the runtime
    /// wraps it (a FileLoadException or BadImageFormatException naming the assembly); Find
    /// digs it out.
    internal sealed class DamagedGameFileException(string path, Exception inner)
        : BadImageFormatException($"{path} is damaged or not a .NET assembly: {inner.Message}", inner)
    {
        public string Path { get; } = path;
    }

    /// Loading a game assembly from Managed/ so that a damaged file is a message for the player
    /// (StartText.GameFileDamaged), not a .NET exception. When the image Moono made from it
    /// (MonoFieldSemantics, MonoConversions, MonoJitOptimizer) fails to load, the file is loaded
    /// on its own in a throwaway context: if the runtime refuses that too, the file is the
    /// problem; if not, Moono's image is, and it is made once more without the conversion cache
    /// (an entry damaged on disk), and a second failure is Moono's crash to report. Crash report
    /// #36 (private): Assembly-CSharp-firstpass from the cache, "Bad IL format". A failure that is
    /// not the image's (NotTheImage) is not retried: crashes#44 blamed the image for a type
    /// initializer that failed as Moono's mscorlib.dll couldn't be opened.
    internal static class GameImage
    {
        /// `load(cached)`: the assembly from `path`, its conversions read from the cache when
        /// `cached`. `log`: the engine log.
        public static Assembly Load(string path, Func<bool, Assembly> load, Action<string> log)
        {
            try
            {
                return load(true);
            }
            // A file that can't be opened, or another process holds, is GameFiles' to tell; another game assembly found
            // damaged as this one's rewrite resolved it is told as it is; a failure that isn't the image's goes on as it is.
            catch (Exception e) when (e is not (UnauthorizedAccessException or FileNotFoundException or DirectoryNotFoundException or OutOfMemoryException or GameFileInUseException)
                                      && Find(e) == null && !NotTheImage(e, path))
            {
                var name = System.IO.Path.GetFileName(path);
                var alone = LoadsAlone(path);
                log($"game image: {name} failed to load ({e.GetType().Name}: {e.Message}); the file: {Describe(path)}; "
                    + (alone == null ? "it loads on its own, so Moono's image of it was at fault: made again without the cache" : $"on its own it fails too ({alone})"));
                if (alone != null) throw new DamagedGameFileException(path, e);
                return load(false);
            }
        }

        /// Null when the runtime loads the file on its own (in a collectible context, unloaded
        /// after) or it can't be read now; else why the runtime refuses it.
        public static string? LoadsAlone(string path)
        {
            var context = new AssemblyLoadContext("Moono game image check", isCollectible: true);
            try
            {
                context.LoadFromStream(new MemoryStream(File.ReadAllBytes(path)));
                return null;
            }
            catch (BadImageFormatException e)
            {
                return e.Message;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
            finally
            {
                context.Unload();
            }
        }

        /// The file's size and SHA-256, for the log: compared with the game's own, it tells a
        /// modified file from a damaged one.
        static string Describe(string path)
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                return string.Create(CultureInfo.InvariantCulture, $"{bytes.Length:N0} bytes, SHA-256 {Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return $"unreadable ({e.Message})";
            }
        }

        /// Whether `e`, thrown as Moono made and loaded its image of `path`, is no fault of that
        /// image, so making it again without the cache would fail the same way: a type initializer
        /// that failed (Moono's own code that runs as the image loads; crashes#44's MonoTypeOrder,
        /// whose mscorlib.dll an antivirus blocked), or a load failure naming another assembly.
        public static bool NotTheImage(Exception? e, string path)
        {
            for (; e != null; e = e.InnerException)
            {
                if (e is TypeInitializationException) return true;
                var named = e switch
                {
                    FileNotFoundException f => f.FileName,
                    FileLoadException l => l.FileName,
                    BadImageFormatException b => b.FileName,
                    _ => null,
                };
                if (!string.IsNullOrEmpty(named) && !Names(named, path)) return true;
            }
            return false;
        }

        /// Whether `named` (a path, or an assembly's name) is the assembly at `path`; a name that
        /// doesn't parse counts as it.
        static bool Names(string named, string path)
        {
            var windows = OperatingSystem.IsWindows();
            if (System.IO.Path.IsPathFullyQualified(named))
                return string.Equals(System.IO.Path.GetFullPath(named), System.IO.Path.GetFullPath(path), windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            try
            {
                return new AssemblyName(named).Name is not { Length: > 0 } simple
                    || string.Equals(simple, System.IO.Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception x) when (x is ArgumentException or FileLoadException)
            {
                return true;
            }
        }

        /// The DamagedGameFileException in `e` or the exceptions it wraps, else null.
        public static DamagedGameFileException? Find(Exception? e)
        {
            for (; e != null; e = e.InnerException)
                if (e is DamagedGameFileException damaged) return damaged;
            return null;
        }

        /// The message for the player, in their language (StartText.GameFileDamaged): the file by
        /// its path relative to `gameDir`.
        public static string Message(string gameDir, string path) =>
            StartText.Text(StartText.GameFileDamaged, gameDir, System.IO.Path.GetRelativePath(gameDir, path));
    }
}
