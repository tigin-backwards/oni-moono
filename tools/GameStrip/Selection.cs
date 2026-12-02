namespace GameStrip
{
    /// What the stripped copy keeps.
    static class Selection
    {
        /// Streamed payloads kept: those game or engine code reads on the CPU. Unity lets code
        /// read a texture's texels (GetPixels, GetPixelBilinear, GetRawTextureData,
        /// GetPixelData) only when the texture is readable, so every readable texture is kept;
        /// a non-readable one is only ever drawn. In ONI's code (U59 and U60) the reads of asset
        /// textures are:
        /// - CameraController.Awake: ColorCorrectionLookup.Convert(dayColourCube / nightColourCube)
        ///   reads the day and night color-grading LUTs with GetPixels into 3D textures, and
        ///   warns when their dimensions are not a LUT's;
        /// - UIPrimitiveBase.IsRaycastLocationValid (firstpass) and uGUI's Image with an alpha hit
        ///   threshold: GetPixelBilinear on a sprite's texture, deciding whether a click hits;
        /// - TextMeshPro's dynamic font atlases (isReadable checked before adding glyphs).
        /// The game's other texel reads (KAnimBatchGroup and TextureRegion pages, PropertyTextures,
        /// the overlay occlusion textures, SubworldZoneRenderData, Timelapser, RetireColonyUtility)
        /// are of textures it makes at run time, and worldgen reads no images (its inputs are
        /// YAML, in StreamingAssets).
        /// Meshes are dropped: the game builds its tile, conduit and anim geometry at run time,
        /// and its asset meshes (quads, the space background) are only drawn.
        public static bool Keeps(StreamRef r) => KeptClasses.Contains(r.ClassName) || (KeptNames?.IsMatch(r.Name) ?? false) || r.ClassId switch
        {
            Classes.Texture2D or Classes.Cubemap or Classes.Texture3D or Classes.Texture2DArray => r.Readable,
            _ => false,
        };

        /// Classes whose payloads are all kept besides those (GAMESTRIP_KEEP, comma-separated class
        /// names: Texture2D, Cubemap, Texture3D, Texture2DArray, Mesh, AudioClip, VideoClip), for a
        /// copy that strips only some kinds of content (the Mac runner's real-art runs,
        /// docs/research/macos-metal.md §18). Empty by default.
        static readonly HashSet<string> KeptClasses = new(
            (Environment.GetEnvironmentVariable("GAMESTRIP_KEEP") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.Ordinal);

        /// Payloads also kept whatever their class, by object name (GAMESTRIP_KEEP_NAMES, a regular
        /// expression; `SDF` keeps TextMeshPro's font atlases, for text drawn with its real glyphs
        /// on otherwise stripped data). None by default.
        static readonly System.Text.RegularExpressions.Regex? KeptNames =
            Environment.GetEnvironmentVariable("GAMESTRIP_KEEP_NAMES") is { Length: > 0 } names ? new(names) : null;

        /// Files and folders of the install Moono never loads, by path relative to it. Managed/ is
        /// kept whole, though Moono's facades, packages and the .NET runtime answer for Unity's
        /// assemblies and Mono's class libraries there: mods' patches resolve their references
        /// through it (Harmony's Cecil resolver reads UnityEngine.UI, mscorlib… from Managed/).
        /// A Mac bundle keeps its Info.plist (the layout's identifier), Resources (the data and a few
        /// small files) and PlugIns (each .bundle whole, signature included: Klei's universal
        /// SimDLL, FMOD, Steam and cimgui, which the player loads); it drops the Unity player and
        /// its Mono (MacOS, Frameworks, MonoBleedingEdge) and the bundle's own signature, which no
        /// longer matches.
        public static bool Skips(string relative, bool macBundle)
        {
            if (macBundle)
                return relative is "Contents/MacOS" or "Contents/Frameworks" or "Contents/MonoBleedingEdge" or "Contents/_CodeSignature" or "Contents/CodeResources";
            return relative is "UnityPlayer.so" or "UnityPlayer_s.debug" or "OxygenNotIncluded" or "OxygenNotIncluded_s.debug"
                       or "steamapps" or "unity.lock" or "Restarter" or "OxygenNotIncluded_Data/MonoBleedingEdge"
                   || relative.StartsWith("libdecor", StringComparison.Ordinal);
        }

        /// What strip-player leaves out of a Mac bundle: only the signature, which no longer
        /// matches the copy.
        public static bool SkipsForPlayer(string relative) => relative is "Contents/_CodeSignature" or "Contents/CodeResources";

        /// Mach-O files of a Mac bundle that are run or loaded: the executables, the frameworks'
        /// libraries and the plugins' code.
        public static bool IsExecutable(string relative) =>
            relative.StartsWith("Contents/MacOS/", StringComparison.Ordinal)
            || (relative.StartsWith("Contents/Frameworks/", StringComparison.Ordinal) && relative.EndsWith(".dylib", StringComparison.Ordinal))
            || (relative.StartsWith("Contents/PlugIns/", StringComparison.Ordinal) && (relative.Contains("/Contents/MacOS/", StringComparison.Ordinal) || relative.EndsWith(".dylib", StringComparison.Ordinal)));
    }
}
