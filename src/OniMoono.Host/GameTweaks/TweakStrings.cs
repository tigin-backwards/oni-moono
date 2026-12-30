#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OniMoono.Host.GameTweaks
{
    /// One translatable string of the Moono Tweaks screen: its key (STRINGS.MOONO.TWEAKS....),
    /// its English and a note for translators on where it shows.
    internal sealed record TweakString(string Key, string English, string Note);

    /// Every string the Moono Tweaks screen shows, keyed as the game keys its (STRINGS.…),
    /// for translations in the game's .po format: the screen's own labels (Ui) and the catalog's
    /// text (GameTweakNames: groups, rows, measured gains, choices). English is the catalog's;
    /// translations/moono.pot is generated from All (GameTweakCatalogTests,
    /// `ONI_UPDATE_DOCS=1` rewrites it) and translations/CODE.po holds a language. Launch
    /// options and paths are not translated. Plain .NET with no game types (the tests compile it
    /// in); the game side (OniMoono.GameTweaks.MoonoTweaksMenu) reads the .po for the game's
    /// language and resolves it with Resolve.
    [RunsRarely("at start-up")]
    internal static class TweakStrings
    {
        public const string Prefix = "STRINGS.MOONO.TWEAKS.";

        /// The screen's own labels: the last part of each key (STRINGS.MOONO.TWEAKS.UI.NAME, as
        /// the screen names them), its English and where it shows. `{0}`, `{1}`: what the screen
        /// puts there.
        public static readonly (string Name, string English, string Note)[] Ui =
        [
            ("TITLE", "MOONO TWEAKS", "The main menu's button and the screen's title"),
            ("CHANGES_APPLY_ON_RESTART", "Changes apply when the game restarts.", "The footer, left of the buttons (one line)"),
            ("RESET_TO_DEFAULTS", "RESET TO DEFAULTS", "Footer button"),
            ("RESTART_TO_APPLY", "RESTART TO APPLY", "Footer button"),
            ("CLOSE_TO_APPLY", "CLOSE TO APPLY", "Footer button in place of RESTART TO APPLY when the game was started by Epic's tools: the game closes and the player starts it again"),
            ("CHANGES_GAMEPLAY_NOTE", "These trade a little exactness for speed. Most are off by default.", "Under the Changes gameplay heading"),
            ("BUG_FIXES_NOTE", "These fix bugs in the game, so they change what the original does.", "Under the Bug fixes heading"),
            ("NO_MATCHES", "No tweaks match the search.", "In the list when the search box matches no row"),
            ("SIDEBAR_TWEAKS", "TWEAKS", "The sidebar's label above the tweaks' sections (below the options' sections)"),
            ("RESULTS_FOR", "Results for “{0}”", "The right pane's heading while searching (shown in capitals); {0}: the search box's text"),
            ("TURN_ALL_OFF", "TURN ALL OFF", "The section's button: turns every tweak of the section off"),
            ("RESET_SECTION", "RESET SECTION", "The section's button while a row of it is off its default: sets the section's rows back to their defaults"),
            ("NO_LIMIT", "No limit", "Shown in the empty number field of the FPS limits"),
            ("CHANGED_TIP", "Changed from the default.", "A line of a row's tooltip while the row is off its default (a pink dot marks it)"),
            ("IN_LAUNCHER", "IN THE LAUNCHER", "Beside the sandbox row, which only the Moono launcher changes (one line)"),
            ("SANDBOX_ON", "SANDBOX ON", "Beside the launcher row while the sandbox is on, which needs the launcher (one line)"),
            ("SANDBOX_IN_LAUNCHER_TIP", "Choose the level in the Moono launcher.", "The sandbox row's tooltip, first line, while the launcher is on"),
            ("SANDBOX_NEEDS_LAUNCHER_TIP", "The sandbox needs the Moono launcher. Turn on Use the Moono launcher, then choose the level there.", "The sandbox row's tooltip, first line, while the launcher is off; Use the Moono launcher is the launcher row's title"),
            ("LAUNCHER_FOR_SANDBOX_TIP", "On while the sandbox is on. Turn the sandbox off in the launcher first.", "The launcher row's tooltip, first line, while the sandbox is on"),
            ("LAUNCH_OPTION", "LAUNCH OPTION", "Beside a row the launch options set (one line)"),
            ("NOT_THIS_RENDERER", "NOT WITH THIS RENDERER", "Beside the Smooth camera row while the running renderer can't show it (one line)"),
            ("SMOOTH_CAMERA_RENDERER_TIP", "Needs Vulkan (on Windows with Direct3D presentation).", "The Smooth camera row's tooltip, first line, while the running renderer can't show it"),
            ("NEEDS_ROW", "NEEDS {0}", "Beside a row while another row it needs is off (Smooth camera margin while Smooth camera is off; one line); {0}: that row's title, in capitals"),
            ("NEEDS_ROW_TIP", "Needs {0}.", "That row's tooltip, first line, and its control's tooltip; {0}: the row it needs, by its title"),
            ("NEEDS_CHOICE", "NEEDS {0}: {1}", "Beside a row while another row it needs is not at the choice it needs (Pin garbage collection threads while Garbage collection is not Fast; one line); {0}: that row's title, {1}: the choice, both in capitals"),
            ("NEEDS_CHOICE_TIP", "Needs {0} set to {1}.", "That row's tooltip, first line, and its control's tooltip; {0}: the row it needs, by its title; {1}: the choice it needs"),
            ("LAUNCH_OPTION_LINE", "Launch option: {0}", "A row's tooltip, last line; {0}: the launch option"),
            ("LOCKED_ON", "Set by the launch options (on)", "Tooltip of a toggle the launch options set"),
            ("LOCKED_OFF", "Set by the launch options (off)", "Tooltip of a toggle the launch options set"),
            ("NOT_AVAILABLE", "NOT AVAILABLE", "Beside a row whose tweak this game version can't run (one line)"),
            ("NOT_AVAILABLE_TIP", "Not available on this game version.", "Tooltip of such a row's toggle, and its tooltip's first line"),
            ("LOCKED_CHOICE", "Set by the launch options ({0})", "Tooltip of a choice button the launch options set; {0}: the choice"),
            ("NEXT_CHOICE", "Click for the next choice: {0}", "Tooltip of a choice button; {0}: the choices, LIST_SEPARATOR between them"),
            ("LIST_SEPARATOR", ", ", "Between the choices in NEXT_CHOICE"),
            ("SAVE_FAILED", "The settings could not be saved to {0}:\n{1}", "Dialog; {0}: the settings file, {1}: the error"),
            ("SAVED_RESTART", "Your changes are saved and apply when the game restarts.", "Dialog on closing with changes"),
            ("LATER", "LATER", "The dialog's button beside Restart"),
            ("UPDATE_HEADLINE", "Moo! An update is available", "The main menu's update badge, first line"),
            ("UPDATE_MORE", "…more on the release page", "The update badge's tooltip, last line, when the notes are cut"),
            ("UPDATE_NO_NOTES", "Click to see what changed on the release page.", "The update badge's tooltip when there are no notes to show"),
            ("UPDATED_HEADLINE", "Moo! Moono was updated", "The main menu's badge after Moono updated, first line (the version is the second)"),
            ("UPDATED_TITLE", "MOONO WAS UPDATED", "The title of the dialog that badge opens, above the release notes"),
            ("UPDATED_NO_NOTES", "Moono was updated to {0}. Its release notes aren't available.", "That dialog's text when there are no notes to show; {0}: the version"),
            ("UPDATED_GOT_IT", "GOT IT", "That dialog's button: closes it and hides the badge"),
            ("GITHUB_TITLE", "MOONO UPDATE", "The title of the dialog the update badge opens on a GitHub install, and of its progress"),
            ("GITHUB_NEW_VERSION", "Moono {0} is out. What changed:", "That dialog's first line, above the release notes; {0}: the version"),
            ("GITHUB_UPDATE", "UPDATE", "That dialog's button: downloads and installs the update, then restarts the game"),
            ("GITHUB_OTHER_VERSIONS", "OTHER VERSIONS…", "That dialog's button: opens the versions dialog"),
            ("GITHUB_CLOSE", "CLOSE", "The update and versions dialogs' button"),
            ("GITHUB_CHECKING", "Checking GitHub…", "The progress dialog's text before the download starts"),
            ("GITHUB_UPDATING", "Updating Moono to {0}…", "The progress dialog's text; {0}: the version"),
            ("GITHUB_PROGRESS", "Downloading {0} of {1}", "The progress dialog's line under its bar; {0}: the size downloaded, {1}: the size in all (each a size string below)"),
            ("GITHUB_DOWNLOADED", "Downloaded {0}", "The progress dialog's line under its bar before the size in all is known; {0}: the size so far"),
            ("GITHUB_COPYING", "Copying the files you already have…", "The progress dialog's line under its bar: files an installed version has are copied, not downloaded"),
            ("GITHUB_UNPACKING", "Unpacking…", "The progress dialog's line under its bar: the files are taken out of the downloaded zip"),
            ("GITHUB_INSTALLING", "Installing…", "The progress dialog's line under its bar: the last step"),
            ("GITHUB_KB", "{0} KB", "A size in kilobytes (1,000 bytes); {0}: the number"),
            ("GITHUB_MB", "{0} MB", "A size in megabytes (1,000,000 bytes); {0}: the number"),
            ("GITHUB_GB", "{0} GB", "A size in gigabytes (1,000,000,000 bytes); {0}: the number"),
            ("GITHUB_CANCEL", "CANCEL", "The progress dialog's button"),
            ("GITHUB_RESTARTING", "Moono {0} is ready. The game restarts now.", "Dialog once the version is installed, with the game's restart button; {0}: the version"),
            ("GITHUB_READY", "Moono {0} is ready.", "GITHUB_RESTARTING when the game was started by Epic's tools: its button closes the game and the player starts it again; {0}: the version"),
            ("GITHUB_FAILED_TITLE", "COULDN'T UPDATE MOONO", "The title of the dialog when an update or a version switch failed"),
            ("GITHUB_FAILED_KEPT", "You keep playing {0}.", "That dialog's second line; {0}: the version playing (Moono and its number)"),
            ("GITHUB_DETAILS", "Details: {0}", "That dialog's last line, muted; {0}: the error, in English"),
            ("GITHUB_TRY_AGAIN", "TRY AGAIN", "That dialog's button where trying again can help"),
            ("GITHUB_OPEN_PAGE", "OPEN RELEASE PAGE", "That dialog's button after a failed download: opens the release's page on github.com in the browser"),
            ("GITHUB_COPY_LINK", "COPY DOWNLOAD LINK", "That dialog's button after a failed download: copies the release archive's download link, to download it by hand or through a mirror"),
            ("GITHUB_LINK_COPIED", "LINK COPIED", "That button once the link is on the clipboard"),
            ("GITHUB_RELEASE_PAGE", "Release page", "The update dialog's small link beside its first line: opens the release's page on github.com"),
            ("GITHUB_UNREACHABLE", "Couldn't reach GitHub. Check your connection, then try again.", "A failure's reason"),
            ("GITHUB_BUSY", "GitHub is busy. Try again in an hour.", "A failure's reason: GitHub refused for now"),
            ("GITHUB_DAMAGED", "The download was incomplete or damaged.", "A failure's reason"),
            ("GITHUB_ANTIVIRUS", "Your antivirus blocked or removed a Moono file by mistake.", "A failure's reason"),
            ("GITHUB_PERMISSION", "Moono can't write to its install folder.", "A failure's reason"),
            ("GITHUB_DISK_FULL", "There isn't enough disk space for the new version.", "A failure's reason"),
            ("GITHUB_REFUSED", "This version can't be installed for your game.", "A failure's reason: not newer, or for another game update"),
            ("GITHUB_OTHER", "Moono could not be updated.", "A failure's reason: any other error"),
            ("GITHUB_VERSIONS_TITLE", "MOONO VERSIONS", "The title of the versions dialog"),
            ("GITHUB_VERSIONS_BUTTON", "VERSIONS…", "The Moono Tweaks screen's footer button on a GitHub install: opens the versions dialog"),
            ("GITHUB_NO_VERSIONS", "No other versions yet. Releases from now on are listed here.", "The versions dialog's text when it lists one version or none"),
            ("GITHUB_USE_VERSION", "USE THIS VERSION", "The versions dialog's button: switches to the chosen version and restarts"),
            ("GITHUB_BACK_TO_LATEST", "BACK TO LATEST", "The versions dialog's button: goes back to the newest version and restarts"),
            ("GITHUB_LABEL_PLAYING", "playing", "A label in a version's row: the version running now"),
            ("GITHUB_LABEL_INSTALLED", "installed", "A label in a version's row"),
            ("GITHUB_LABEL_PINNED", "pinned", "A label in a version's row: chosen by hand, so updates don't replace it"),
            ("GITHUB_LABEL_LATEST", "latest", "A label in a version's row: the newest release"),
            ("GITHUB_OTHER_GAME", "for another game update", "In a grayed version's row: it doesn't run on this game"),
            ("GITHUB_DATA_FOLDER", "needs the Default game data folder", "In a grayed version's row: the version is older than the launcher's game data folder setting, so it can't be used while another folder is set"),
            ("GITHUB_DATA_FOLDER_WHY", "Set the game data folder back to Default to use this version.", "The versions dialog's line for such a version, and a failed switch's reason: the version predates the game data folder setting"),
            ("OVERLAP_REWRITES", "{0} also patches {1} (it rewrites the game's code).", "A row's tooltip: a mod's transpiler on a method the tweak changes; {0}: the mod, {1}: the methods"),
            ("OVERLAP_SKIPS", "{0} also patches {1} (it can skip the game's code).", "A row's tooltip: a mod's prefix that can skip a method the tweak replaces; {0}: the mod, {1}: the methods"),
            ("OVERLAP_PATCHES", "{0} also patches {1}.", "A row's tooltip: a mod's other patches of methods the tweak changes; {0}: the mod, {1}: the methods"),
            ("OVERLAP_STEPS_ASIDE", "Off while {0} is loaded, as it patches {1}.", "A row's tooltip: the tweak turns itself off for the mod; {0}: the mod, {1}: the methods"),
            ("OVERLAP_ADVICE", "If something looks wrong, turn this tweak off.", "A row's tooltip, after the mods that patch the same methods"),
            ("OVERLAP_MORE_METHODS", "{0} and {1} more", "In a row's tooltip; {0}: the first methods, LIST_SEPARATOR between them, {1}: how many more"),
            ("OVERLAPS_ONE", "1 overlap", "The main menu's badge beside the Moono Tweaks button: one tweak overlaps a mod"),
            ("OVERLAPS_MANY", "{0} overlaps", "The main menu's badge; {0}: how many tweaks and mods overlap"),
            ("OVERLAPS_TIP", "Some mods patch the same code as Moono's tweaks. Open Moono Tweaks to see which.", "The main menu's overlap badge's tooltip"),
            ("LOAD_FAILED_TITLE", "COULDN'T LOAD THE SAVE", "The title of the dialog on the main menu after a save failed to load"),
            ("LOAD_FAILED_MISSING", "It uses things from mods that aren't enabled:", "That dialog's text, above the list of what the save uses (one ID a line)"),
            ("LOAD_FAILED_UNNAMED", "It may use things from mods that aren't enabled.", "That dialog's text when the game logged no names"),
            ("LOAD_FAILED_MORE", "and {0} more", "That dialog's last line when the list is cut; {0}: how many more"),
            ("SOUND_OFF_TITLE", "NO SOUND", "The title of the dialog on the main menu when the game couldn't open the sound device and plays without sound"),
            ("SOUND_OFF_BODY", "The game couldn't open your sound device, so it plays without sound.\n\nIf you play in Moono's sandbox, starting the game without it may bring the sound back. Please report this on Moono's GitHub page with your Player.log.", "That dialog's text"),
        ];

        public static string GroupKey(TweakGroup group) => Prefix + "GROUPS." + group.Key;
        public static string RowKey(TweakInfo row, string part) => Prefix + "ROWS." + Name(row.Id) + "." + part;
        public static string GainKey(TweakGain gain) => Prefix + "GAINS." + gain.Key;
        public static string ChoiceKey(TweakInfo row, string choice) => Prefix + "CHOICES." + Name(row.Id) + "." + Name(choice);
        static string Name(string id) => id.ToUpperInvariant().Replace('-', '_');
        /// A choice's English: its value with spaces for hyphens ("low-memory": "low memory"),
        /// but where the value alone would not say it (Auto HDR's "follow": "Windows").
        public static string ChoiceEnglish(TweakInfo row, string choice) =>
            row.Id == GameTweakNames.AutoHdrRow && choice == OniMoono.Host.AutoHdr.Follow ? "Windows" : choice.Replace('-', ' ');

        /// Every string, in the screen's order: its labels, then each group, its rows (title,
        /// one-liner, details, choices) and the gains as their tooltips show them; then the
        /// Workshop loader mod's (MoonoLoader.LoaderStrings), the messages before the game loads
        /// (Launch.StartText) and the Moono launcher's (Launcher.LauncherText).
        public static readonly TweakString[] All = Collect();

        static TweakString[] Collect()
        {
            var all = Ui.Select(u => new TweakString(Prefix + "UI." + u.Name, u.English, u.Note)).ToList();
            var gains = new HashSet<TweakGain>();
            foreach (var group in GameTweakNames.Groups)
            {
                all.Add(new(GroupKey(group), group.Title, "Section heading (shown in capitals)"));
                foreach (var row in GameTweakNames.Rows.Where(r => r.Group == group))
                {
                    all.Add(new(RowKey(row, "TITLE"), row.Title, row.Id == GameTweakNames.SandboxRow
                        ? $"Row title ({row.Id}); {{0}}: the sandbox's technical name, kept as is (AppContainer, Seatbelt or Landlock), which tells it apart from the game's Sandbox mode"
                        : $"Row title ({row.Id})"));
                    all.Add(new(RowKey(row, "EFFECT"), row.Effect, $"The line under the title ({row.Id})"));
                    if (row.Detail.Length > 0) all.Add(new(RowKey(row, "DETAIL"), row.Detail, $"Tooltip: how it works ({row.Id})"));
                    foreach (var choice in row.CatalogChoices ?? row.Choices ?? [])
                        all.Add(new(ChoiceKey(row, choice), ChoiceEnglish(row, choice), $"A choice on the row's button (shown in capitals) and in its tooltip ({row.Id})"));
                    if (GameTweakNames.GainText(row) is { } gain && gains.Add(gain.Gain))
                        all.Add(new(GainKey(gain.Gain), gain.Text, $"Tooltip: the measured gain ({(row.Gain != null ? row.Id : "every " + group.Title + " row")})"));
                }
            }
            // The Workshop item's loader mod, which reads the same .po files from the item.
            foreach (var (name, english, note) in MoonoLoader.LoaderStrings.All)
                all.Add(new(MoonoLoader.LoaderStrings.Prefix + name, english, note));
            // The player's messages before the game loads (Launch.StartText).
            foreach (var (name, english, note) in Launch.StartText.All)
                all.Add(new(Launch.StartText.Prefix + name, english, note));
            // The Moono launcher's (Launcher.LauncherText).
            foreach (var (name, english, note) in Launcher.LauncherText.All)
                all.Add(new(Launcher.LauncherText.Prefix + name, english, note));
            return all.ToArray();
        }

        /// Each of All's strings in a language: `translated` (key → text, as the game's
        /// Localization.LoadStringsFile reads a .po) where it has the key with a text that keeps
        /// the English's placeholders and tags (SameMarkup), else the English.
        /// The texts (All's order) with the sandbox row's title filled in for this system: its
        /// sandbox's technical name (SandboxEngine.Name), which tells the row apart from the
        /// game's own Sandbox mode.
        public static string[] Filled(string[] texts)
        {
            var key = RowKey(GameTweakNames.Rows.First(r => r.Id == GameTweakNames.SandboxRow), "TITLE");
            int at = Array.FindIndex(All.ToArray(), s => s.Key == key);
            if (at >= 0 && at < texts.Length) texts[at] = texts[at].Replace("{0}", OniMoono.Host.Sandbox.SandboxEngine.Name, StringComparison.Ordinal);
            return texts;
        }

        public static string[] Resolve(IReadOnlyDictionary<string, string>? translated) =>
            All.Select(s => translated != null && translated.TryGetValue(s.Key, out var text) && !string.IsNullOrEmpty(text)
                && SameMarkup(s.English, text) ? text : s.English).ToArray();

        static readonly Regex Markup = new(@"\{[^{}]*\}|<[^<>]*>", RegexOptions.CultureInvariant);

        /// The format placeholders (`{0}`) and rich-text tags (`<color=…>`) of a string, sorted:
        /// a translation must have the same ones as the English.
        public static string[] MarkupOf(string text) => Markup.Matches(text).Select(m => m.Value).Order(StringComparer.Ordinal).ToArray();

        public static bool SameMarkup(string english, string translated) => MarkupOf(english).SequenceEqual(MarkupOf(translated));

        /// A string as a .po file quotes it: `"` and line breaks escaped. (The game's reader
        /// unescapes only those two: a backslash stays as written, so the catalog has none.)
        public static string Quote(string text) => "\"" + text.Replace("\"", "\\\"").Replace("\n", "\\n") + "\"";

        /// translations/moono.pot: every string with its key as msgctxt, its English as msgid and
        /// an empty msgstr.
        public static string Pot()
        {
            var pot = new StringBuilder();
            pot.Append("# Moono's strings (the Moono Tweaks screen, the Workshop loader mod, the messages before the game starts and the Moono launcher): the template for a translation.\n");
            pot.Append("# Generated from src/OniMoono.Host/GameTweaks/TweakStrings.cs; ONI_UPDATE_DOCS=1 with the unit tests rewrites it.\n");
            pot.Append("# Copy it to CODE.po (the game's language code: zh, ko, ru, ...) and fill in each msgstr (docs/tweaks/README.md).\n");
            pot.Append("msgid \"\"\nmsgstr \"\"\n\"Content-Type: text/plain; charset=UTF-8\\n\"\n");
            foreach (var s in All)
            {
                pot.Append("\n#. ").Append(s.Note).Append('\n');
                pot.Append("msgctxt ").Append(Quote(s.Key)).Append('\n');
                pot.Append("msgid ").Append(Quote(s.English)).Append('\n');
                pot.Append("msgstr \"\"\n");
            }
            return pot.ToString();
        }
    }
}
