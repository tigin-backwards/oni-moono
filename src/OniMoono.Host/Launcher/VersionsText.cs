#nullable enable
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OniMoono.Host.Launcher
{
    /// What the launcher's Versions shows of the updater (docs/LAUNCHER.md, "Versions"): a job's
    /// status (GitHubUpdate.Status's row) as a line and a bar's share, a failure's reason, a
    /// version row's line. The rules (which versions, what a switch pins) are the updater's
    /// (Install.UpdaterService, GitHubUpdate.Versions), as for the game's versions dialog; the
    /// text is the game dialog's translated strings (STRINGS.MOONO.TWEAKS.UI.GITHUB_…) and the
    /// launcher's own. Plain .NET: the tests compile it in.
    internal static class VersionsText
    {
        /// One of the game dialog's strings (TweakStrings.Ui) in the launcher's language.
        static string Ui(string name) => LauncherText.Tweak(GameTweaks.TweakStrings.Prefix + "UI." + name, English[name]);

        static readonly Dictionary<string, string> English = GameTweaks.TweakStrings.Ui.ToDictionary(u => u.Name, u => u.English, System.StringComparer.Ordinal);

        /// A size as the game's dialog writes it (KB, MB, GB: powers of 1,000).
        public static string Size(long bytes) => OniMoono.GameTweaks.DownloadSize.Format(bytes, Ui("GITHUB_KB"), Ui("GITHUB_MB"),
            Ui("GITHUB_GB"), CultureInfo.CurrentCulture);

        /// A running job's first line: the version once it is known.
        public static string Heading(string[] s) => s[1].Length == 0 ? Ui("GITHUB_CHECKING")
            : string.Format(CultureInfo.InvariantCulture, Ui("GITHUB_UPDATING"), s[1]);

        /// A running job's step as a line under the bar, and the bar's share (null: not known yet).
        public static (string Text, float? Share) Progress(string[] s)
        {
            var step = s.Length > 7 ? s[7] : "";
            long.TryParse(s[2], out var done);
            long.TryParse(s[3], out var total);
            switch (step)
            {
                case "downloading":
                    if (total > 0)
                        return (string.Format(CultureInfo.InvariantCulture, Ui("GITHUB_PROGRESS"), Size(done), Size(total)),
                            OniMoono.GameTweaks.DownloadSize.Fraction(done, total));
                    return (done > 0 ? string.Format(CultureInfo.InvariantCulture, Ui("GITHUB_DOWNLOADED"), Size(done)) : "", null);
                case "copying": return (Ui("GITHUB_COPYING"), OniMoono.GameTweaks.DownloadSize.Fraction(done, total));
                case "unpacking": return (Ui("GITHUB_UNPACKING"), OniMoono.GameTweaks.DownloadSize.Fraction(done, total));
                case "installing": return (Ui("GITHUB_INSTALLING"), 1f);
                default: return ("", null);
            }
        }

        /// A failure's reason by its kind (Install.UpdateFailure), and whether Retry can help.
        public static (string Reason, bool Again) Failure(string kind) => kind switch
        {
            "Unreachable" => (Ui("GITHUB_UNREACHABLE"), true),
            "Busy" => (Ui("GITHUB_BUSY"), false),
            "Damaged" => (Ui("GITHUB_DAMAGED"), true),
            "Antivirus" => (Ui("GITHUB_ANTIVIRUS"), false),
            "Permission" => (Ui("GITHUB_PERMISSION"), true),
            "DiskFull" => (Ui("GITHUB_DISK_FULL"), true),
            "Refused" => (Ui("GITHUB_REFUSED"), false),
            "DataFolder" => (Ui("GITHUB_DATA_FOLDER_WHY"), false),
            "Canceled" => ("", false),
            _ => (Ui("GITHUB_OTHER"), true),
        };

        /// The failure's details line (the error, in English).
        public static string Details(string message) => string.Format(CultureInfo.InvariantCulture, Ui("GITHUB_DETAILS"), message);

        /// A version row's tags (GitHubUpdate.Versions' labels: playing, installed, pinned, latest),
        /// translated, and why when it can't be chosen: "for another game update", or "needs the
        /// Default game data folder" (VersionRows' row[7]).
        public static List<string> Tags(string[] row)
        {
            var tags = row[2].Split(',', System.StringSplitOptions.RemoveEmptyEntries).Select(label => label switch
            {
                "playing" => Ui("GITHUB_LABEL_PLAYING"),
                "installed" => Ui("GITHUB_LABEL_INSTALLED"),
                "pinned" => Ui("GITHUB_LABEL_PINNED"),
                _ => Ui("GITHUB_LABEL_LATEST"),
            }).ToList();
            if (row[5] != "1") tags.Add(Ui(DataFolderBlocked(row) ? "GITHUB_DATA_FOLDER" : "GITHUB_OTHER_GAME"));
            return tags;
        }

        /// Whether the row can't be chosen as it predates the game data folder, which isn't the default.
        public static bool DataFolderBlocked(string[] row) => row.Length > 7 && row[7] == "data-folder";

        /// What such a row's notes start with: how to use it.
        public static string DataFolderWhy() => Ui("GITHUB_DATA_FOLDER_WHY");

        /// A row's name for screen readers: the version and its tags.
        public static string Label(string[] row) => string.Join(" · ", new[] { row[0] }.Concat(Tags(row)));

        /// With one version or none: there is nothing to switch to yet.
        public static string NoVersions() => Ui("GITHUB_NO_VERSIONS");

        /// Whether USE THIS VERSION can take the row: for this game, and not the one playing
        /// (or the one a finished job switches to).
        public static bool CanUse(string[] row, string? switchTo) => row[5] == "1" && (switchTo != null ? row[0] != switchTo : !row[2].Split(',').Contains("playing"));
    }
}
