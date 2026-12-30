using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;
using System.Threading;
using UnityEngine.TextCore.LowLevel;

namespace OniMoono.Engine.Text
{
    /// The operating system's installed fonts: font files under the system font directories on Linux,
    /// the system and per-user font folders on Windows and macOS (what Unity's players scan), and
    /// their faces' family and style names.
    [RunsRarely("once for each font family")]
    internal static class SystemFonts
    {
        static string[] paths;
        static List<FontReference> faces;
        static readonly object gate = new();

        static IEnumerable<string> Directories()
        {
            if (OperatingSystem.IsWindows())
            {
                yield return Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
                // In Moono's sandbox the container's LOCALAPPDATA is its own: the launcher hands
                // over the user's folder (OniMoono.Host's SandboxChild).
                yield return AppContext.GetData("OniMoono.UserFontsFolder") as string
                    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts");
                yield break;
            }
            if (OperatingSystem.IsMacOS())
            {
                // The Mac's font folders (Font.GetPathsToOSFonts in Unity's Mac player is
                // unmeasured): the user's, the local machine's, the system's and its
                // Supplemental subfolder (under the system's, which the walk descends into).
                yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Fonts");
                yield return "/Library/Fonts";
                yield return "/System/Library/Fonts";
                yield break;
            }
            // Not ~/.local/share/fonts: measured on Linux (2026-10-24), the original's
            // Font.GetPathsToOSFonts leaves out the font installed there. ~/.fonts and the
            // system folders are unmeasured (this machine has nothing in ~/.fonts).
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            yield return Path.Combine(home, ".fonts");
            var dataDirs = Environment.GetEnvironmentVariable("XDG_DATA_DIRS");
            if (string.IsNullOrEmpty(dataDirs)) dataDirs = "/usr/local/share:/usr/share";
            foreach (var d in dataDirs.Split(':', StringSplitOptions.RemoveEmptyEntries)) yield return Path.Combine(d, "fonts");
        }

        static bool IsFontFile(string path)
        {
            var ext = Path.GetExtension(path);
            return ext.Equals(".ttf", StringComparison.OrdinalIgnoreCase) || ext.Equals(".otf", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".ttc", StringComparison.OrdinalIgnoreCase) || ext.Equals(".otc", StringComparison.OrdinalIgnoreCase);
        }

        /// Full paths of the installed font files (sorted, each once).
        public static string[] Paths
        {
            get
            {
                lock (gate)
                {
                    if (paths != null) return paths;
                    var found = new SortedDictionary<string, FontIndexCache.Stamp>(StringComparer.Ordinal);
                    var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
                    foreach (var dir in Directories())
                    {
                        if (!Directory.Exists(dir)) continue;
                        try
                        {
                            // Size and time of change from the directory listing, without opening
                            // the files: what FontIndexCache keys a file's names by.
                            var files = new FileSystemEnumerable<(string Path, FontIndexCache.Stamp Stamp)>(dir,
                                (ref FileSystemEntry e) => (e.ToFullPath(), new FontIndexCache.Stamp(e.Length, e.LastWriteTimeUtc.UtcTicks)), options)
                            {
                                ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory && IsFontFile(e.FileName.ToString()),
                            };
                            foreach (var (path, stamp) in files) found.TryAdd(Path.GetFullPath(path), stamp);
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                    stamps = new Dictionary<string, FontIndexCache.Stamp>(found, StringComparer.Ordinal);
                    paths = new string[found.Count];
                    found.Keys.CopyTo(paths, 0);
                    return paths;
                }
            }
        }

        static Dictionary<string, FontIndexCache.Stamp> stamps;

        /// Where the face names of the installed fonts are kept between launches.
        static string CacheFile => string.IsNullOrEmpty(EngineConfig.TemporaryCachePath) ? null : Path.Combine(EngineConfig.TemporaryCachePath, "oni-moono", "system-fonts.json");

        /// Builds the face index (Faces, OSFontNames) on a thread-pool thread. Called at start-up,
        /// so that the first text drawn from the OS fonts (a legacy Text or IMGUI label, whose
        /// fallback faces on Windows are SimHei and Malgun Gothic) finds it built instead of opening
        /// every installed font file on the main thread, which grows with the fonts installed
        /// (crashes#2: the window stopped answering while it did).
        public static void Prefetch() => ThreadPool.UnsafeQueueUserWorkItem(static (object _) =>
        {
            // A failure leaves the index unbuilt: the first lookup builds it again and meets the
            // error on its own thread.
            try { _ = OSFontNames; }
            catch (Exception) { }
        }, null, preferLocal: false);

        /// Every face of every installed font file. Each file's names are read with FreeType once and
        /// kept in the cache folder (FontIndexCache), keyed by the file's size and time of change; a
        /// launch opens only the font files that are new or changed since.
        public static List<FontReference> Faces
        {
            get
            {
                var all = Paths;
                lock (gate)
                {
                    if (faces != null) return faces;
                    var clock = Stopwatch.StartNew();
                    var cacheFile = CacheFile;
                    var library = IntPtr.Zero;
                    int read = 0;
                    var list = new List<FontReference>();
                    var bits = new List<int>();
                    try
                    {
                        if (FT.FT_Init_FreeType(out library) != 0) library = IntPtr.Zero;
                        var cache = FontIndexCache.Load(cacheFile, FreeTypeVersion(library));
                        var lastSave = clock.Elapsed;
                        foreach (var path in all)
                        {
                            var stamp = stamps.GetValueOrDefault(path);
                            if (!cache.TryGet(path, stamp, out var names))
                            {
                                if (library == IntPtr.Zero) continue;
                                names = FontFace.ReadFaceNames(path, library);
                                cache.Put(path, stamp, names);
                                read++;
                                // A start-up ended while it reads (the window not answering, the
                                // game closed) keeps the files read so far.
                                if (clock.Elapsed - lastSave > SaveEvery)
                                {
                                    cache.Save(cacheFile);
                                    lastSave = clock.Elapsed;
                                }
                            }
                            for (int i = 0; i < names.Length; i++)
                                if (names[i].Family != null)
                                {
                                    list.Add(new FontReference { familyName = names[i].Family, styleName = names[i].Style ?? "", faceIndex = i, filePath = path });
                                    bits.Add((names[i].Bold ? Bold : 0) | (names[i].Italic ? Italic : 0) | (names[i].Scalable ? 0 : NotScalable));
                                }
                        }
                        if (library != IntPtr.Zero)
                        {
                            cache.Keep(all);
                            cache.Save(cacheFile);
                        }
                    }
                    finally
                    {
                        if (library != IntPtr.Zero) FT.FT_Done_FreeType(library);
                    }
                    EngineLog.Engine($"system fonts: {all.Length} files, {list.Count} faces in {clock.ElapsedMilliseconds} ms ({read} files read, {all.Length - read} from the cache)");
                    styleBits = bits;
                    faces = list;
                    return faces;
                }
            }
        }

        static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(2);

        /// FreeType's version, which the cached names were read with ("" without a library).
        static string FreeTypeVersion(IntPtr library)
        {
            if (library == IntPtr.Zero) return "";
            FT.FT_Library_Version(library, out int major, out int minor, out int patch);
            return $"{major}.{minor}.{patch}";
        }

        /// Style bits of a face: FreeType's bold and italic flags. NotScalable marks a face
        /// without outlines (color bitmap fonts such as Noto Color Emoji), which the OS font
        /// names leave out (measured).
        public const int Bold = 1, Italic = 2, NotScalable = 4;

        static List<int> styleBits;
        static string[] osFontNames;
        static Dictionary<string, (string Family, int Style)> osFontNameFaces;

        /// The installed fonts by the names Unity's player gives them (Font.GetOSInstalledFontNames,
        /// measured 2026-10-24 on Linux): the family, then " Bold" and " Italic" by the face's
        /// style flags (FreeSans Oblique is "FreeSans Italic"), each name once; by family
        /// (ordinal), then regular, bold, italic and bold italic.
        public static string[] OSFontNames
        {
            get
            {
                var all = Faces;
                lock (gate)
                {
                    if (osFontNames != null) return osFontNames;
                    var entries = new SortedSet<(string Family, int Order)>(Comparer<(string Family, int Order)>.Create((a, b) =>
                    {
                        int c = string.CompareOrdinal(a.Family, b.Family);
                        return c != 0 ? c : a.Order.CompareTo(b.Order);
                    }));
                    for (int i = 0; i < all.Count; i++)
                        if ((styleBits[i] & NotScalable) == 0) entries.Add((all[i].familyName, styleBits[i]));
                    var names = new List<string>(entries.Count);
                    var map = new Dictionary<string, (string, int)>(StringComparer.Ordinal);
                    foreach (var (family, style) in entries)
                    {
                        var name = family + ((style & Bold) != 0 ? " Bold" : "") + ((style & Italic) != 0 ? " Italic" : "");
                        if (map.TryAdd(name, (family, style))) names.Add(name);
                    }
                    osFontNameFaces = map;
                    osFontNames = names.ToArray();
                    return osFontNames;
                }
            }
        }

        /// The family and style an OS font name (one of OSFontNames, matched exactly) stands for.
        public static bool TryResolveOSFontName(string name, out string family, out int style)
        {
            family = null;
            style = 0;
            if (string.IsNullOrEmpty(name)) return false;
            _ = OSFontNames;
            if (!osFontNameFaces.TryGetValue(name, out var face)) return false;
            (family, style) = face;
            return true;
        }

        /// The installed face of a family (exact name) with these style bits.
        public static bool TryFindStyled(string family, int style, out FontReference result)
        {
            var all = Faces;
            for (int i = 0; i < all.Count; i++)
                if (styleBits[i] == style && string.Equals(all[i].familyName, family, StringComparison.Ordinal))
                {
                    result = all[i];
                    return true;
                }
            result = default;
            return false;
        }

        /// Case-insensitive family and style match; a null or empty style means "Regular".
        public static bool TryFind(string familyName, string styleName, out FontReference result)
        {
            result = default;
            if (string.IsNullOrEmpty(familyName)) return false;
            if (string.IsNullOrEmpty(styleName)) styleName = "Regular";
            foreach (var f in Faces)
            {
                if (string.Equals(f.familyName, familyName, StringComparison.OrdinalIgnoreCase) && string.Equals(f.styleName, styleName, StringComparison.OrdinalIgnoreCase))
                {
                    result = f;
                    return true;
                }
            }
            return false;
        }

        /// The installed face for a family name: its Regular style, else its first face.
        public static bool TryFindFamily(string familyName, out FontReference result)
        {
            if (TryFind(familyName, null, out result)) return true;
            foreach (var f in Faces)
            {
                if (string.Equals(f.familyName, familyName, StringComparison.OrdinalIgnoreCase))
                {
                    result = f;
                    return true;
                }
            }
            return false;
        }
    }
}
