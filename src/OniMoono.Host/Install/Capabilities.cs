#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OniMoono.Host.Install
{
    /// What a Moono version declares it can do that older versions can't (docs/INSTALL-MODES.md,
    /// "Capabilities"): one file each in its player's `capabilities` folder
    /// (src/OniMoono.Host/Install/capabilities, copied beside the player). The files are in the
    /// release's manifest as `player/capabilities/NAME`, and scripts/release-json.py lists them in
    /// moono-release.json's `capabilities`, so a release not downloaded yet says it too. A version
    /// without the file (every release before the capability) doesn't have it.
    internal static class Capabilities
    {
        public const string Folder = "capabilities";

        /// Reads the launcher's game data folder (Launch.DataFolder, #210). A version without it
        /// uses the default folder whatever is recorded, and its sandbox grants that one.
        public const string GameDataFolder = "game-data-folder";

        /// Whether an installed version's folder declares `name`.
        public static bool Has(string versionDir, string name) => File.Exists(Path.Combine(versionDir, Folder, name));

        /// A capability's name: lowercase letters, digits and dashes.
        public static bool IsName(string name) =>
            name.Length is > 0 and <= 64 && name.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');

        /// The capabilities a release manifest's paths declare (`player/capabilities/NAME`), sorted.
        public static List<string> InManifest(IEnumerable<string> paths) =>
            paths.Where(p => p.StartsWith("player/" + Folder + "/", StringComparison.Ordinal))
                .Select(p => p[("player/" + Folder + "/").Length..]).Where(IsName).Distinct().Order(StringComparer.Ordinal).ToList();
    }
}
