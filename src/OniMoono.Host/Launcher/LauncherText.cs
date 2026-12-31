#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OniMoono.Host.Launcher
{
    /// The Moono launcher's text in the player's language (docs/LAUNCHER.md, "Translations"):
    /// its own strings (STRINGS.MOONO.LAUNCHER.…, listed in translations/moono.pot through
    /// TweakStrings.All) and the Tweaks rows' (the catalog's STRINGS.MOONO.TWEAKS.… strings, as the
    /// in-game screen shows them), read from translations/CODE.po for the language the game would
    /// use (Program.RunLauncher: PlayerLanguage's choice from kplayerprefs.yaml, English when the
    /// game made none). A string the .po lacks, leaves empty or whose placeholders differ stays
    /// English. Plain .NET: the tests compile it in.
    internal static class LauncherText
    {
        public const string Prefix = "STRINGS.MOONO.LAUNCHER.";

        /// Each string's name (the key's last part), English and where it shows. `{0}`, `{1}`:
        /// what the launcher puts there.
        public static readonly (string Name, string English, string Note)[] All =
        [
            // The sidebar and the pages' headings.
            ("PLAY", "Play", "The sidebar's first page and the Play page's main button: starts the game at its main menu"),
            ("MODS", "Mods", "The sidebar's page and its heading"),
            ("SANDBOX", "Sandbox", "The sidebar's page and its heading: Moono's sandbox, which keeps mods from the player's files (not the game's Sandbox mode)"),
            ("TWEAKS", "Tweaks", "The sidebar's small label above the tweaks' sections"),
            ("GRAPHICS_AND_OVERLAYS", "Graphics and overlays", "The sidebar's name for the Graphics & overlays section of the tweaks (its catalog name, GROUPS.GRAPHICS, in a language other than English)"),
            ("MODS_ON", "{0} of {1} on", "Right of Mods in the sidebar; {0}: the mods turned on, {1}: all mods (keep it short)"),
            ("GAME_BUILD", "Game build {0}", "The sidebar's bottom line; {0}: the game's build number"),
            ("SEARCH", "Search", "The sidebar's search field's placeholder: searches the launcher's pages, tweaks and mods"),
            ("CLEAR_SEARCH", "Clear search", "A search field's × button, as screen readers name it"),
            ("SEARCH_NONE", "Nothing matches “{0}”.", "The search's page when nothing is found; {0}: the search field's text"),
            ("SEARCH_GO_TO", "Go to", "The search's heading above the pages and parts of pages it found; a press on one goes there"),
            ("SEARCH_SHOW_ALL", "Show all {0}", "The search's link under the first mods it found; {0}: how many mods match"),
            ("COULDNT_SAVE", "Couldn't save: {0}", "A short message at the window's bottom; {0}: the error, in English"),
            ("LIST_SEPARATOR", ", ", "Between the names in a list (mods, websites)"),
            ("AND_MORE", "{0} and {1} more", "A cut list; {0}: the first names, LIST_SEPARATOR between them, {1}: how many more"),
            ("CLOSE", "Close", "A dialog's button (What's new, Load a colony); also the window's close button, as screen readers name it"),
            ("MINIMIZE", "Minimize", "The window's minimize button (Windows), as screen readers name it: the system's own word"),
            ("MAXIMIZE", "Maximize", "The window's maximize button (Windows), as screen readers name it: the system's own word"),
            ("RESTORE", "Restore", "The maximized window's restore button (Windows), as screen readers name it: the system's own word"),
            ("CANCEL", "Cancel", "A dialog's button"),
            ("RETRY", "Retry", "A button or link that tries again"),
            ("LOADING", "Loading…", "While something loads (a mod's picture, its release notes, the security analysis)"),
            ("DATE_FORMAT", "MMMM d, yyyy", "How a date is written, as a .NET date format (d: day, M: month, yyyy: year; MMMM is the month's English name, so a language other than English writes the month as a number, such as d.M.yyyy)"),
            ("TODAY", "today", "When something happened (a mod's update, a release, a save)"),
            ("YESTERDAY", "yesterday", "When something happened"),
            ("DAYS_AGO", "{0} days ago", "When something happened; {0}: 2 to 30"),
            ("HOURS_AGO", "{0} hours ago", "When a save was written; {0}: 2 to 23"),
            ("AN_HOUR_AGO", "an hour ago", "When a save was written"),
            ("MINUTES_AGO", "{0} minutes ago", "When a save was written; {0}: 2 to 59"),
            ("JUST_NOW", "just now", "When a save was written"),

            // The Play page.
            ("MAIN_MENU_TIP", "The game's main menu", "Play's tooltip when there is a colony to continue"),
            ("CONTINUE", "Continue", "The Play page's button and the small label on its colony card: loads the last save"),
            ("LOAD_BUTTON", "Load…", "The Play page's button: opens the colony picker"),
            ("WHATS_NEW", "What's new", "The Play page's link at its bottom and the title of the release notes it opens"),
            ("VERSION_OUT", "Moono {0} is out", "The Play page's bottom line when an update is out; {0}: the version"),
            ("VERSION_CURRENT", "Up to date", "The Play page's bottom line when no newer Moono is out"),
            ("CARD_BROKEN_ONE", "1 mod broken on this game version", "A card on the Play page; under it the mod's name"),
            ("CARD_BROKEN_MANY", "{0} mods broken on this game version", "A card on the Play page; {0}: how many (2 or more)"),
            ("CARD_FAILED_ONE", "1 mod couldn't update", "A card on the Play page"),
            ("CARD_FAILED_MANY", "{0} mods couldn't update", "A card on the Play page; {0}: how many (2 or more)"),
            ("CARD_UPDATES_ONE", "1 mod update", "A card on the Play page: a mod has an update"),
            ("CARD_UPDATES_MANY", "{0} mod updates", "A card on the Play page; {0}: how many (2 or more)"),
            ("CARD_SITES_ONE", "1 website refused", "A card on the Play page: the sandbox refused a mod a website; under it the mod"),
            ("CARD_SITES_MANY", "{0} websites refused", "A card on the Play page; {0}: how many (2 or more)"),
            ("CHECKING_FOR_UPDATES", "Checking for updates…", "Beside the Play button while Play waits for the Workshop (Update before Play)"),
            ("PLAY_WITHOUT_UPDATING", "Play without updating", "A link beside the Play button while mods update"),
            ("UPDATING_MODS", "Updating mods · {0} of {1}", "Beside the Play button while mods update; {0}: the mod updating, {1}: how many update"),
            ("UPDATING_MOD_MB", "{0} · {1} of {2} MB", "Under it; {0}: the mod, {1}: megabytes done, {2}: megabytes in all"),
            ("UPDATING_MOD_QUEUED", "{0} · queued", "Under it, before the mod's download starts; {0}: the mod"),
            ("CHECK_FAILED", "Couldn't check for updates", "Beside the Play button, and on the Mods page, when the Workshop couldn't be asked"),
            ("CHECK_FAILED_WHY", "Couldn't check for updates ({0})", "Beside the Play button; {0}: why (STEAM_OFFLINE, or an error in English)"),
            ("UPDATE_FAILED_ONE", "Couldn't update {0} ({1})", "Beside the Play button; {0}: the mod, {1}: why"),
            ("UPDATE_FAILED_MANY", "Couldn't update {0} mods: {1}", "Beside the Play button; {0}: how many, {1}: the mods with why, LIST_SEPARATOR between them"),
            ("STEAM_OFFLINE", "Steam is offline", "Why the updates couldn't be checked"),
            ("GAME_RUNNING", "the game is running", "Why a mod couldn't update (in the middle of a sentence)"),
            ("OFFLINE", "offline", "Why a mod couldn't update (in the middle of a sentence)"),
            ("NOT_ON_WORKSHOP", "not on the Workshop", "Why a mod couldn't update: removed or private (in the middle of a sentence)"),
            ("WORKSHOP_NO_ANSWER", "the Workshop didn't answer", "Why a mod couldn't update (in the middle of a sentence)"),
            ("STEAM_ERROR", "Steam error {0}", "Why a mod couldn't update; {0}: Steam's error number"),

            // Tweaks pages.
            ("RESET_SECTION", "Reset section", "A tweaks page's button while a row is off its default: sets the page's rows back to their defaults"),
            ("TURN_ALL_OFF", "Turn all off", "A tweaks page's button: turns every tweak of the page off"),
            ("NOT_AVAILABLE", "Not available on this game version", "Beside a row's switch that this game version can't run"),
            ("SANDBOX_NEEDS_IT", "The sandbox needs it", "Beside the Use the Moono launcher row's switch while the sandbox is on"),
            ("NEEDS_VULKAN", "Needs Vulkan", "Beside the Smooth camera row's switch while the Renderer row is OpenGL or Direct3D 11"),
            ("NEEDS_DXGI", "Needs Direct3D presentation", "Beside the Smooth camera row's switch on Windows while Present through Direct3D on Windows is off"),
            ("NEEDS_ROW", "Needs {0}", "Beside a row's control while another row it needs is off (Smooth camera margin while Smooth camera is off); {0}: that row's title"),
            ("NEEDS_CHOICE", "Needs {0} set to {1}", "Beside a row's control while another row it needs is not at the choice it needs (Pin garbage collection threads while Garbage collection is not Fast); {0}: that row's title; {1}: the choice"),
            ("LAUNCH_OPTION", "Launch option", "Beside a row's switch that the game's launch options set"),

            // The Mods page.
            ("CHECK_UPDATES", "Check for updates", "The Mods page's button: asks the Workshop for new versions"),
            ("CHECKING", "Checking…", "That button while it asks"),
            ("CHECK_UPDATES_TIP", "Ask the Steam Workshop for new versions of your mods", "That button's tooltip"),
            ("CHECKING_SAID", "Checking for updates", "A short message after that button was pressed"),
            ("CHECKED_RECENTLY", "Checked a moment ago", "A short message when that button was pressed again too soon"),
            ("UPDATES", "Updates", "The Mods page's label left of the update modes (In game, Before Play, Manual); the mod panel's heading above a Workshop mod's updates"),
            ("MODE_IN_GAME", "In game", "An update mode: the original game updates the mods at its start"),
            ("MODE_BEFORE_PLAY", "Before Play", "An update mode: the launcher updates the mods when Play is pressed"),
            ("MODE_MANUAL", "Manual", "An update mode: mods update only when the player presses Update"),
            ("MODE_IN_GAME_LINE", "No change from the original game. Requires a game restart on mod updates.", "Under the update modes while In game is chosen"),
            ("MODE_BEFORE_PLAY_LINE", "Moono updates mods before the game starts. No game restart on mod updates.", "Under the update modes while Before Play is chosen"),
            ("MODE_MANUAL_LINE", "Disables all mod updates, for those who want fine control.", "Under the update modes while Manual is chosen"),
            ("FILTER_PAUSED", "Paused", "A filter tab: the mods whose updates are paused"),
            ("STATUS_PAUSED", "Paused", "A mod's status: its updates are paused"),
            ("PAUSED_NEWER", "Newer upload {0} waits", "Under a paused mod's status: a newer upload is on the Workshop; {0}: its date"),
            ("PAUSED_KEPT", "Kept at {0}", "Under a paused mod's status: the installed upload it keeps; {0}: its date"),
            ("PAUSE_UPDATES", "Pause updates", "A mod's button (and its row's pause button's tooltip): keeps its installed version until resumed"),
            ("RESUME_UPDATES", "Resume updates", "A paused mod's button (and its row's button's tooltip)"),
            ("PAUSE_FOR", "Pause updates for {0}", "What a screen reader says for a row's pause button; {0}: the mod's name"),
            ("RESUME_FOR", "Resume updates for {0}", "What a screen reader says for a paused row's button; {0}: the mod's name"),
            ("PAUSED_SAID", "Updates paused for {0}", "A short message after a mod was paused; {0}: its name"),
            ("RESUMED_SAID", "Updates resumed for {0}", "A short message after a mod was resumed; {0}: its name"),
            ("UPDATE_NOW", "Update now", "The mod panel's button: installs the newer upload now"),
            ("LEAVE_MANUAL_IN_GAME_ONE", "Switching to in-game updating: 1 mod has a newer upload and will update the next time the game opens. This is not reversible.", "The question before leaving Manual for In game, with one mod waiting"),
            ("LEAVE_MANUAL_IN_GAME_MANY", "Switching to in-game updating: {0} mods have newer uploads and will update the next time the game opens. This is not reversible.", "The question before leaving Manual for In game; {0}: how many mods wait (2 or more)"),
            ("LEAVE_MANUAL_BEFORE_PLAY_ONE", "Switching to updating before Play: 1 mod has a newer upload and will update before the game starts. This is not reversible.", "The question before leaving Manual for Before Play, with one mod waiting"),
            ("LEAVE_MANUAL_BEFORE_PLAY_MANY", "Switching to updating before Play: {0} mods have newer uploads and will update before the game starts. This is not reversible.", "The question before leaving Manual for Before Play; {0}: how many mods wait (2 or more)"),
            ("SWITCH", "Switch", "That question's button: leaves Manual"),
            ("STAY_MANUAL", "Stay in Manual", "That question's other button"),
            ("MANUAL_WAITING_ONE", "1 of your mods has a newer upload.", "The Play page in Manual: one mod has a newer upload"),
            ("MANUAL_WAITING_MANY", "{0} of your mods have newer uploads.", "The Play page in Manual; {0}: how many mods (2 or more)"),
            ("REVIEW_UPDATES", "Review updates", "A link after that line: opens the Mods page on Out of date"),
            ("SEARCH_MODS", "Search {0} mods", "The search field's placeholder; {0}: how many mods"),
            ("FILTER_ALL", "All", "A filter tab above the mods"),
            ("FILTER_ON", "On", "A filter tab: the mods turned on"),
            ("FILTER_OUTDATED", "Out of date", "A filter tab: the mods with an update"),
            ("FILTER_ATTENTION", "Needs a look", "A filter tab: the broken mods and those whose files may be missing; also a mod's security verdict when onimaxxing flagged it"),
            ("UPDATE_ALL", "Update all", "The Mods page's button: updates every mod with an update"),
            ("COLUMN_ON", "On", "The mods table's first column header, above the check boxes (short)"),
            ("COLUMN_MOD", "Mod", "The mods table's column header; a click sorts by name"),
            ("SORT", "Sort: {0}", "The mods table's sort control; {0}: the order (SORT_…)"),
            ("SORT_NAME_AZ", "Name A–Z", "A sort order"),
            ("SORT_NAME_ZA", "Name Z–A", "A sort order"),
            ("SORT_ADDED", "Date added", "A sort order"),
            ("SORT_UPDATED", "Recently updated", "A sort order"),
            ("SORT_ENABLED", "Enabled first", "A sort order: the mods turned on first"),
            ("MODS_READING", "Reading the mods list…", "In the list while it is read"),
            ("MODS_UNREADABLE", "The game's mods list can't be read: {0}", "In the list; {0}: the error, in English"),
            ("MODS_NONE", "No mods installed. Subscribe to mods on the Steam Workshop, or put them in the game's mods folder.", "In the list when there are no mods"),
            ("MODS_NO_MATCH", "No mods match.", "In the list when the search or filter matches none"),
            ("COULDNT_CHANGE", "Couldn't change it: {0}", "A short message when a mod couldn't be turned on or off; {0}: why"),
            ("GAME_IS_RUNNING", "The game is running. Close it to turn mods on or off here.", "Why a mod couldn't be turned on or off"),
            ("MOD_GONE", "The mod is no longer in the game's mods list.", "Why a mod couldn't be turned on or off"),
            ("UPDATE", "Update", "A mod row's button; the versions dialog's button that installs the newest Moono"),
            ("UPDATING", "Updating", "That button while the mod updates"),
            ("FROM_WORKSHOP", "Workshop", "Where a mod comes from, in its row's second line (the Steam Workshop)"),
            ("FROM_DEV", "Dev folder", "Where a mod comes from: the game's mods/Dev folder"),
            ("FROM_LOCAL", "Local folder", "Where a mod comes from: the game's mods/Local folder"),
            ("BY", "by {0}", "A mod's author; {0}: their name (a link in the side panel)"),
            ("STATUS_FLAGGED", "Flagged by onimaxxing", "A mod's status: onimaxxing.com's security review flagged it"),
            ("STATUS_BROKEN", "Broken on this game version", "A mod's status"),
            ("STATUS_GONE", "Removed from the Workshop", "A mod's status"),
            ("STATUS_FILES_MISSING", "Files may be missing", "A Workshop mod's status: its files on disk are fewer or smaller than Steam recorded; its Update button installs them again"),
            ("STATUS_QUEUED", "Queued", "A mod's status: its update waits for another"),
            ("STATUS_DOWNLOADING", "Downloading", "A mod's status"),
            ("STATUS_DOWNLOADING_PERCENT", "Downloading {0}%", "A mod's status; {0}: how much is done"),
            ("PERCENT", "{0}%", "A mod's Update button while it downloads; {0}: how much is done"),
            ("STATUS_INSTALLING", "Installing", "A mod's status"),
            ("STATUS_WAITING_FOR_GAME", "Installs when the game closes", "A mod's status"),
            ("STATUS_UPDATED", "Updated", "A mod's status: its update was installed now"),
            ("STATUS_UPDATE_FAILED", "Couldn't update: {0}", "A mod's status; {0}: why"),
            ("STATUS_UPDATE_AVAILABLE", "Update available", "A mod's status"),
            ("STATUS_UPDATED_WHEN", "Updated {0}", "A mod's status: when the Workshop last updated it; {0}: TODAY, YESTERDAY, DAYS_AGO or a date"),
            ("OPEN_FOLDER", "Open folder", "The mod panel's button: opens the mod's folder"),
            ("MOD_SETTINGS", "Settings", "The mod panel's button, for a mod with settings: opens them (keep it short)"),
            ("MOD_SETTINGS_TITLE", "{0} settings", "The settings dialog's title; {0}: the mod's name"),
            ("SEARCH_SETTINGS", "Search settings", "The settings dialog's search field's placeholder"),
            ("SETTINGS_NO_MATCH", "No settings match.", "In the settings dialog when the search matches none"),
            ("SETTINGS_MORE_IN_GAME", "This mod has more settings in the game.", "Under a mod's settings: some can't be shown in the launcher"),
            ("SETTINGS_SAVED", "Settings saved", "A short message at the window's bottom after Save"),
            ("SETTINGS_UNREADABLE", "Couldn't read the settings: {0}", "A short message at the window's bottom; {0}: the error, in English"),
            ("SETTINGS_GAME_RUNNING", "The game is running. Close it to change mod settings here.", "Why a mod's settings couldn't be saved"),
            ("RESET_TO_DEFAULTS", "Reset to defaults", "The settings dialog's button: every setting back to the mod's own default"),
            ("SAVE", "Save", "The settings dialog's button: writes the changes"),
            ("SET_BY_MOD", "Mod default", "In a setting's empty control: no value is chosen, so the mod uses its own (keep it short)"),
            ("ON", "On", "One of two buttons for a setting that is on or off"),
            ("OFF", "Off", "One of two buttons for a setting that is on or off"),
            ("NUMBER_RANGE", "{0} to {1}", "Under a number that is out of its range; {0}: the lowest it can be, {1}: the highest"),
            ("NOT_A_NUMBER", "Not a number", "Under a number field with something else typed in it"),
            ("NOT_WHOLE_NUMBER", "Not a whole number", "Under a field that takes whole numbers, with something else typed in it"),
            ("WORKSHOP_PAGE", "Workshop page", "The mod panel's button: opens its Steam Workshop page"),
            ("LOADING_DESCRIPTION", "Loading the description…", "The mod panel while the description loads"),
            ("RELEASE_NOTES", "Release notes", "The mod panel's heading above the newest change notes"),
            ("AVAILABLE", "Available: {0}", "Right of that heading; {0}: the new version"),
            ("AVAILABLE_HAVE", "Available: {0} (you have {1})", "Right of that heading; {0}: the new version, {1}: the installed one"),
            ("NOTES_FAILED", "Couldn't load the release notes.", "Under that heading, before Retry"),
            ("ALL_NOTES", "All release notes", "A link: the mod's change notes on the Workshop"),
            ("NOTES_LOCAL", "Local mods have no release notes.", "Under that heading"),
            ("NOTES_NONE", "No change notes on the Workshop.", "Under that heading"),
            ("NOTES_EMPTY", "No notes for this update.", "Under that heading"),
            ("SECURITY", "Security analysis", "The mod panel's heading above onimaxxing.com's review"),
            ("FULL_ANALYSIS", "Full analysis on onimaxxing.com", "A link to the review"),
            ("ONIMAXXING_UNREACHABLE", "onimaxxing.com couldn't be reached.", "Under Security analysis"),
            ("NO_REVIEW_LOCAL", "Local mods aren't analyzed.", "Under Security analysis, for a local mod"),
            ("NOT_ANALYZED", "onimaxxing.com hasn't analyzed this mod.", "Under Security analysis"),
            ("VERDICT_NOT_REVIEWED", "Not reviewed", "The security verdict, right of the heading"),
            ("VERDICT_NOT_YET", "Not reviewed yet", "The security verdict"),
            ("VERDICT_UNAVAILABLE", "Not available", "The security verdict: onimaxxing.com couldn't be asked"),
            ("VERDICT_MALWARE", "Malware", "The security verdict, and a finding's name"),
            ("VERDICT_FINE", "No concerns", "The security verdict"),
            ("FINDING_REACH", "Reach", "A finding's name: how far the mod's code reaches (one of REACH_…)"),
            ("FINDING_FOUND", "Found", "The Malware finding's value"),
            ("FINDING_LOGIN", "Login data", "A finding's name"),
            ("FINDING_LOGIN_VALUE", "Reads it", "The Login data finding's value"),
            ("FINDING_WEBHOOK", "Chat webhook", "A finding's name"),
            ("FINDING_WEBHOOK_VALUE", "Posts to one", "The Chat webhook finding's value"),
            ("FINDING_CODE", "Code", "A finding's name"),
            ("FINDING_CODE_VALUE", "Obfuscated", "The Code finding's value"),
            ("FINDING_UPDATE", "This update", "A finding's name"),
            ("FINDING_UPDATE_VALUE", "Broken by it", "The This update finding's value: the game's update broke the mod"),
            ("FINDING_BUILD", "This build", "A finding's name"),
            ("FINDING_BUILD_VALUE", "Doesn't load", "The This build finding's value"),
            ("FINDING_REVIEWED", "Reviewed", "A finding's name; its value: the version onimaxxing reviewed"),
            ("REACH_NO_CODE", "No code", "How far a mod reaches: data files only"),
            ("REACH_HARMONY", "Harmony patches", "How far a mod reaches (Harmony is a library's name)"),
            ("REACH_MONOMOD", "MonoMod hooks", "How far a mod reaches (MonoMod is a library's name)"),
            ("REACH_NATIVE_CALLS", "Native calls", "How far a mod reaches: it calls C or C++ libraries"),
            ("REACH_NATIVE_BINARIES", "Native binaries", "How far a mod reaches: it ships native programs"),
            ("REACH_MAY_MODIFY", "May modify game files", "How far a mod reaches"),
            ("REACH_MODIFIES", "Modifies game files", "How far a mod reaches"),

            // Local mods from GitHub, kept versions and roll back, Add mod.
            ("ADD_MOD", "Add mod", "The Mods page's button: opens the panel that adds a local mod (from a zip, a folder or GitHub)"),
            ("CHECK_UPDATES_TIP_GITHUB", "Ask the Steam Workshop and GitHub for new versions of your mods", "Check for updates' tooltip when local mods come from GitHub"),
            ("GITHUB_CHECK_FAILED", "Couldn't check GitHub: {0}", "On the Mods page beside its heading; {0}: why (GITHUB_…)"),
            ("FROM_GITHUB_META", "GitHub", "In a local mod's row, after Local folder: its updates come from GitHub"),
            ("STATUS_LOST", "Lost on GitHub", "A local mod's status: none of its GitHub repository's releases has its zip any more"),
            ("STATUS_ROLLED_BACK", "Rolled back", "A mod's status: an older kept copy was put back"),
            ("VERSION", "Version", "The mod panel's heading above the installed and GitHub versions; also a line in Add mod"),
            ("VERSION_INSTALLED", "Installed", "A line under Version: the version installed; also the installed copy under Versions"),
            ("ON_GITHUB", "On GitHub", "A line under Version: the newest version on GitHub"),
            ("NOT_CHECKED", "Not checked yet", "The On GitHub line before Check for updates asked GitHub"),
            ("UPDATE_TO", "Update to {0}", "The mod panel's button; {0}: the version it installs"),
            ("VERSION_ONLY_LINE", "Only the version is listed: its download isn't offered here.", "Under Version, when the update manifest gives no download on GitHub"),
            ("VERSION_LOST", "None of its repository's recent releases has a zip with its name.", "Under Version, for a mod lost on GitHub"),
            ("TOO_NEW", "Needs game build {0} or later; this game is build {1}.", "Why an update or a mod can't be installed; {0}: the build it needs, {1}: the game's"),
            ("RELEASE_PAGE", "Release page", "A link: the release's page on github.com"),
            ("COPY_LINK", "Copy download link", "A link: copies the file's github.com download link"),
            ("COPY", "Copy", "The right-click menu on selected text and in text boxes"),
            ("CUT", "Cut", "The right-click menu in a text box: removes the selected text and copies it"),
            ("PASTE", "Paste", "The right-click menu in a text box"),
            ("UNDO", "Undo", "The right-click menu in a text box: takes the last change back"),
            ("SELECT_ALL", "Select all", "The right-click menu on text and in text boxes"),
            ("COPY_ADDRESS", "Copy link", "The right-click menu on a link: copies its web address"),
            ("LINK_COPIED", "Download link copied", "A short message after Copy download link"),
            ("VERSIONS", "Versions", "The mod panel's heading above the installed copy and the kept ones; the Play page's link beside What's new that opens Moono's versions"),
            ("INSTALLED_ON", "Installed {0}", "Under a version in Versions; {0}: the date"),
            ("ROLL_BACK", "Roll back", "A kept version's button, and the button of the question it asks"),
            ("ROLL_BACK_TO", "Roll back to {0}", "What a screen reader says for a kept version's Roll back; {0}: the version"),
            ("ROLL_BACK_QUESTION", "Roll back to {0}?", "The question before a roll back; {0}: the version"),
            ("COULDNT_ROLL_BACK", "Couldn't roll back: {0}", "A mod's status and the panel's line; {0}: why"),
            ("KEPT_COPY_GONE", "the kept copy is missing", "Why a mod couldn't roll back (in the middle of a sentence)"),
            ("ROLL_BACK_CONTENT_DIFFERS", "it has other kinds of content than the Workshop's upload, so the game would replace it at its next start", "Why a Workshop mod couldn't roll back (in the middle of a sentence)"),
            ("NO_SUCH_MOD_IN_ZIP", "the release doesn't hold this mod (static ID {0})", "Why a mod couldn't update (in the middle of a sentence); {0}: the mod's static ID"),
            ("GITHUB_NOT_REVIEWED", "GitHub uploads are not reviewed by onimaxxing.", "Under Security analysis, for a mod from GitHub"),
            ("ADD_LOCAL_TITLE", "Add a local mod", "The Add mod panel's title"),
            ("ADD_GITHUB_TITLE", "Add a mod from GitHub", "The Add mod panel's title once a GitHub link was opened"),
            ("FROM_FILE", "From a file", "A heading in Add mod"),
            ("FROM_FILE_TEXT", "A mod's zip or folder, such as one in Downloads. You can also drop it on this window.", "Under From a file"),
            ("CHOOSE_FILE", "Choose zip or folder", "The button under From a file: opens the system's file picker"),
            ("PICKER_FILTER", "Mod zip or mod.yaml", "The file picker's filter: a zip, or a folder's mod.yaml"),
            ("NO_PICKER", "No file picker here: drop the zip or folder on this window.", "A short message when the system has no file picker"),
            ("FROM_GITHUB", "From GitHub", "A heading in Add mod"),
            ("RELEASE_LINK", "Release link", "The label of the field for a GitHub repository or release link"),
            ("RELEASE_LINK_PLACEHOLDER", "github.com/owner/repo/releases", "That field's placeholder (keep owner and repo as placeholders)"),
            ("FIND_MODS", "Find mods", "The button beside that field: looks for mods in the link"),
            ("FINDING_MODS", "Finding mods…", "While it looks"),
            ("MODS_BY", "Mods by {0} · {1} mods", "Above a GitHub update manifest's mods; {0}: the repository's owner, {1}: how many"),
            ("ZIPS_IN", "{0} zips in {1}'s releases", "Above a repository's zips; {0}: how many, {1}: owner/repository"),
            ("OPENING", "Opening…", "While a zip downloads and opens"),
            ("NEEDS_GAME_BUILD", "Needs game build", "A line in Add mod: the game build the mod needs"),
            ("OR_LATER", "{0} or later", "That line's value; {0}: a game build number"),
            ("INSTALLS_TO", "Installs to", "A line in Add mod: the folder the mod goes into"),
            ("INSTALL", "Install", "Add mod's button"),
            ("INSTALLED_INTO", "Installed into {0}. Turn it on in the list.", "After Install; {0}: the folder(s)"),
            ("DUPLICATE_ID", "{0} has the same static ID, and the game loads both. This one is installed off: turn on only one of them.", "A warning in Add mod; {0}: the installed mod"),
            ("FOLDER_TAKEN", "{0} holds another mod.", "Why Install failed; {0}: the folder"),
            ("NOT_A_GITHUB_LINK", "That isn't a link to a GitHub repository or release.", "Under the Release link field"),
            ("NO_ZIPS", "No zips in its recent releases.", "Under the Release link field"),
            ("NO_DOWNLOAD", "Its list gives no download on GitHub for this mod.", "Under a manifest's mods"),
            ("NO_MOD_IN_ZIP", "No mod in it: no mod.yaml or mod_info.yaml.", "When an opened zip or folder holds no mod"),
            ("NOT_A_MOD_ZIP", "Couldn't read it: {0}", "When an opened zip can't be read; {0}: why, in English"),
            ("GITHUB_LIMIT", "GitHub's limit of 60 checks an hour is used up. Try again later.", "When GitHub refuses more requests"),
            ("GITHUB_LIMIT_UNTIL", "GitHub's limit of 60 checks an hour is used up. Try again after {0}.", "When GitHub refuses more requests; {0}: a time of day"),
            ("GITHUB_UNREACHABLE", "Couldn't reach GitHub.", "When api.github.com or the download doesn't answer"),
            ("GITHUB_NOT_FOUND", "GitHub has no such repository or release.", "When the link's repository or release doesn't exist"),
            ("HASH_MISMATCH", "The download doesn't match GitHub's SHA-256, so it was rejected.", "When a downloaded file isn't the one GitHub lists"),
            ("TRUST", "Only use mods from authors you trust.", "At the bottom of Add mod"),
            ("TRUST_SANDBOX", "For peace of mind, enable the security sandbox to prevent malicious mods from stealing your info or damaging your systems.", "After TRUST while the sandbox is off"),
            ("SANDBOX_SETTINGS", "Sandbox settings", "A link after TRUST_SANDBOX: the Sandbox page"),
            ("DOWNLOAD_THROUGH", "Download through", "A System row: a mirror for GitHub downloads"),
            ("DOWNLOAD_THROUGH_LINE", "A mirror for local mods' GitHub downloads, which takes the github.com link after its address. The release list and each file's SHA-256 still come from api.github.com.", "Under Download through"),
            ("DOWNLOAD_THROUGH_PLACEHOLDER", "https://mirror.example/", "The Download through field's placeholder (an example address)"),
            ("NOT_AN_ADDRESS", "Not a web address: downloads go to GitHub directly.", "Under Download through when the field holds something else"),

            // The Sandbox page.
            ("SANDBOX_INTRO", "Mods can't start programs or read your files outside the game. Choose which websites and folders they can reach. Changes apply when you press Play.", "Under the Sandbox page's heading"),
            ("POLICY_PROBLEM", "Couldn't read sandbox settings. Select a sandbox level again.", "The Sandbox page, over the levels"),
            ("SANDBOX_PLAY_UNREADABLE", "Select a sandbox level again.", "A short message when Play is pressed while the sandbox's settings file is damaged; the Sandbox page opens"),
            ("POLICY_UNREADABLE", "{0} can't be read: {1}", "A short message; {0}: the policy file, {1}: the error, in English"),
            ("LEVEL_OFF_LINE", "No sandbox", "Under the Off level's name"),
            ("LEVEL_RELAXED_LINE", "Any website", "Under the Relaxed level's name"),
            ("TURN_OFF_QUESTION", "Turn the sandbox off?", "The dialog's title before a looser level"),
            ("CHANGE_QUESTION", "Change the sandbox to {0}?", "The dialog's title; {0}: the level's name"),
            ("TURN_IT_OFF", "Turn it off", "That dialog's button"),
            ("CHANGE_TO", "Change to {0}", "That dialog's button; {0}: the level's name"),
            ("REFUSED_RECENTLY", "Refused recently", "A heading: what the sandbox refused mods"),
            ("SANDBOX_DISABLED", "Sandbox disabled", "Under it while the sandbox is off"),
            ("NOTHING_LAST_WEEK", "Nothing in the last week.", "Under it when nothing was refused"),
            ("TRIED_OPENING", "Opening {0}", "What a mod tried: opening a website in the browser; {0}: the website"),
            ("TRIED_PROGRAM", "Tried to start a program", "What a mod tried"),
            ("TRIED_FILE", "Tried to use a file outside the game's folders", "What a mod tried"),
            ("TRIED_FOLDER", "Tried to open a folder outside the game's", "What a mod tried"),
            ("TRIED_REGISTRY", "Tried to use the registry", "What a mod tried (the Windows registry)"),
            ("TRIED_SERVICE", "Tried to use a Windows service", "What a mod tried"),
            ("TRIED_STEAM", "A Steam call the sandbox refuses", "What a mod tried"),
            ("TRIED_SOCKET", "Tried to reach the network directly", "What a mod tried"),
            ("TRIED_OTHER", "Refused: {0}", "What a mod tried; {0}: what it was, in English"),
            ("TIMES", "{0} times", "After what a mod tried, when it tried more than once; {0}: how many"),
            ("ALLOWED", "Allowed", "Right of a refused website or folder the player allowed since"),
            ("ALLOW", "Allow", "A refused website's or folder's button: allows it"),
            ("ALLOWED_URLS", "Allowed URLs", "A heading: the websites the player allowed"),
            ("ADD", "Add", "The button beside the field for a website or a folder (with no folder typed, it opens the folder picker)"),
            ("SITE_PLACEHOLDER", "example.com or https://example.com/files/", "The field's placeholder (keep the two examples)"),
            ("NONE_YET", "None yet.", "Under Allowed URLs or Allowed folders when there are none"),
            ("DELETE_KEPT_COPY_Q", "Delete {0}?", "The question before deleting a mod's kept older copy; {0}: its version"),
            ("REMOVE", "Remove", "An allowed website's or folder's button"),
            ("TYPE_A_WEBSITE", "Type a website, such as example.com.", "Under the field when Add was pressed with nothing typed"),
            ("NOT_A_WEBSITE", "Not a website: {0}.", "Under the field; {0}: why, in English"),
            ("ALLOWED_FOLDERS", "Allowed folders", "A heading: the folders outside the game's that the player shares with the sandbox"),
            ("FOLDER_PLACEHOLDER", "Type a folder's path, or press Add to choose one", "The folder field's placeholder"),
            ("READ", "Read", "An allowed folder's access: mods can read it"),
            ("READ_WRITE", "Read and write", "An allowed folder's access: mods can read and change it"),
            ("HOLDS_PROGRAM", "Holds a program, so mods can only read it", "Under an allowed folder set to Read and write that holds a program (the sandbox shares such a folder to read)"),
            ("WARN_DRIVE", "This gives mods your whole {0} drive.", "Under an allowed folder that is a whole drive; {0}: the drive, such as D:"),
            ("WARN_EVERYTHING", "This gives mods all your files.", "Under an allowed folder that is the whole system (/)"),
            ("WARN_HOME", "This gives mods your whole user folder.", "Under an allowed folder that is the user's folder (or holds it)"),
            ("WARN_BROAD", "This gives mods everything in {0}.", "Under an allowed folder that is a broad folder (or holds it); {0}: its name, such as Documents or AppData"),
            ("FOLDER_MISSING", "This folder no longer exists.", "Under an allowed folder that was moved or deleted"),
            ("TYPE_A_FOLDER", "Type a folder's path.", "Under the folder field when the folder picker can't open"),
            ("NOT_A_FULL_PATH", "Type the folder's full path, such as {0}.", "Under the folder field; {0}: an example path"),
            ("NO_SUCH_FOLDER", "There's no folder at {0}.", "Under the folder field or a short message; {0}: the path"),
            ("NO_FOLDER_PICKER", "The folder picker couldn't open ({0}). Type the folder's path instead.", "Under the folder field; {0}: why, in English"),
            ("UNKNOWN_MOD", "Unknown", "In place of a mod's name when the sandbox couldn't tell which mod it was"),

            // The System page's folders.
            ("FOLDERS", "Folders", "The System page's heading above the folders it opens"),
            ("FOLDER_SAVES", "Saves", "A folder on the System page: the game's saves (the colonies)"),
            ("FOLDER_LOGS", "Logs and crash reports", "A folder on the System page: Player.log and the crash reports"),
            ("FOLDER_SETTINGS", "Moono settings", "A folder on the System page: Moono's settings and data"),
            ("FOLDER_GAME", "Game files", "A folder on the System page: the game's install folder"),
            ("OPEN", "Open", "A folder's button on the System page: opens it in the file manager"),
            ("OPEN_NAMED", "Open {0}", "What a screen reader says for that button; {0}: the folder's name (FOLDER_…, or Mods or Moono)"),

            // The System page's Game data folder (where the saves, mods and settings are) and its move.
            ("DATA_FOLDER", "Game data folder", "The System page's heading: the folder with the game's saves, mods and settings"),
            ("DATA_DEFAULT", "Default", "A choice for the game data folder: the game's own (Documents\\Klei\\OxygenNotIncluded on Windows)"),
            ("DATA_LOCAL", "Local app data", "A choice for the game data folder (Windows): %LOCALAPPDATA%\\Klei\\OxygenNotIncluded, outside Documents and OneDrive"),
            ("DATA_CUSTOM", "Custom…", "A choice for the game data folder: opens the folder picker"),
            ("DATA_NOTE", "This disables Steam Cloud for saves.", "Under the game data folder's choices when it isn't the default, and in the move's question"),
            ("DATA_MISSING", "This folder isn't there. Connect its drive, or choose another folder.", "Under the game data folder when its folder is missing (a drive unplugged)"),
            ("DATA_NOW_IN", "Now in: {0}", "Under the game data folder's choices: the folder the game uses now; {0}: the folder"),
            ("DATA_CHOSEN", "Chosen: {0}", "Under that line when another folder is chosen and not moved to yet; {0}: the chosen folder"),
            ("DATA_UNREADABLE", "Moono can't read its record of the game data folder, {0} ({1}), so the game doesn't start. Choose the folder your game data is in and press Use this folder.", "Under the game data folder when its record is damaged; {0}: the record's path, {1}: the error, in English"),
            ("DATA_PLAY_UNREADABLE", "Choose the game data folder first: Moono can't read its record.", "A short message when Play is pressed while the game data folder's record is damaged (the System page opens)"),
            ("DATA_PLAY_MISSING", "The game data folder isn't there. Connect its drive, or choose another folder.", "A short message when Play is pressed while the game data folder is missing (the System page opens)"),
            ("KEPT_FROM", "From {0}", "A kept old game data folder's row: where it came from; {0}: the folder"),
            ("REPLACED_FOLDER", "Replaced game files · {0}", "A row under the game data folder: the files a move replaced, kept; {0}: their size, such as 1.2 GB"),
            ("REPLACED_FROM", "Replaced in {0}", "That row's line: the folder whose files were replaced; {0}: the folder"),
            ("MOVE_FILES", "Move files", "The game data folder's button: moves the data to the chosen folder (asks first)"),
            ("KEPT_FOLDER", "Old game data folder · {0}", "A row under the game data folder: the folder kept after a move; {0}: its size, such as 1.2 GB"),
            ("DELETE", "Delete", "The kept folder's button: deletes it (asks first)"),
            ("DELETE_NAMED", "Delete {0}", "What a screen reader says for that button, and the tip of a mod's kept copy's delete icon; {0}: the folder's path or the copy's version"),
            ("DELETE_KEPT_Q", "Delete the old game data folder?", "The question before deleting a kept old folder (its path is under it)"),
            ("DELETE_REPLACED_Q", "Delete the replaced game files?", "The question before deleting the kept files a move replaced (their folder's path is under it)"),
            ("CANT_UNDO", "This can't be undone.", "Under a delete question's path"),
            ("DELETE_OLD_FOLDER", "Delete old folder", "The move dialog's button when done: deletes the kept old folder (asks first)"),
            ("ONEDRIVE_KEPT", "The old folder is in OneDrive, which keeps syncing it until you delete it.", "The move dialog when done, when the kept old folder is in OneDrive"),
            ("COULDNT_DELETE", "Couldn't delete: {0}", "A short message at the window's bottom; {0}: the error, in English"),
            ("DATA_GAME_RUNNING", "The game is running. Close it to move its data.", "Why the game data couldn't be moved"),
            ("WAIT_FOR_UPDATES", "Wait for the mod updates to finish first.", "Why the game data couldn't be moved yet"),
            ("MOVE_CHECKING", "Checking the folders…", "The move dialog's heading while it counts the files and checks the target"),
            ("MOVE_Q", "Move the game data to {0}?", "The move dialog's question; {0}: the new folder"),
            ("HAS_DATA", "{0} already holds game data", "The move dialog's heading when the new folder has saves or settings; {0}: the folder"),
            ("USE_FOLDER", "Use this folder", "The move dialog's button when the new folder holds game data: switches to it without copying"),
            ("USE_FOLDER_LINE", "The game will use it as it is. Nothing is copied or merged.", "The question before Use this folder or a switch"),
            ("USE_FOLDER_ALT", "Use this folder switches to it as it is, without moving your current files.", "The move dialog when the new folder holds game data: the other button"),
            ("MERGE_LINE", "Move files adds your current game data to it: {0} files, {1}.", "The move dialog when the new folder holds game data; {0}: how many files, {1}: their size, such as 1.2 GB"),
            ("MERGE_REPLACED", "{0} files in {1} will be replaced by your current ones (kept in {2}).", "The move dialog: files both folders have that differ; {0}: how many, {1}: the new folder, {2}: the folder they are kept in"),
            ("MERGE_REPLACED_ONE", "1 file in {0} will be replaced by your current one (kept in {1}).", "The same for one file; {0}: the new folder, {1}: the folder it is kept in"),
            ("MERGE_SAME", "{0} files there are the same as yours and are skipped.", "The move dialog: files both folders have, identical; {0}: how many"),
            ("MERGE_SAME_ONE", "1 file there is the same as yours and is skipped.", "The same for one file"),
            ("SWITCH_Q", "{0} isn't there. Switch to {1}?", "The question when the current game data folder is missing and another is chosen; {0}: the missing folder, {1}: the chosen one (Default, Local app data or a path)"),
            ("USE_Q", "Use {0} for the game data?", "The question when the game data folder's record is damaged and a folder is chosen; {0}: the folder"),
            ("USE_UNREADABLE_LINE", "The damaged record is kept as data-folder.json.unreadable.", "That question's line (data-folder.json.unreadable: a file name, not translated)"),
            ("RECOVERED_HEADING", "A game data folder move was cut short", "A dialog at the launcher's start after a move was interrupted (a crash, a power loss) and set right"),
            ("RECOVERED_UNDONE", "It was undone. Your game data stays in {0}.", "That dialog; {0}: the folder"),
            ("RECOVERED_REPLACED_LEFT", "Some files couldn't be put back. They are kept in {0}.", "That dialog; {0}: the folder"),
            ("RECOVERED_FINISHED", "It was finished. Your game data is now in {0}.", "That dialog; {0}: the folder"),
            ("RECOVERED_UNREADABLE", "Its record couldn't be read, so nothing was undone. Check the game data folder on the System page. The record is kept as {0}.", "That dialog when the move's record was damaged; {0}: the file"),
            ("REPLACED_AT", "{0} files that were there are kept in {1}.", "The move dialog when done after a merge; {0}: how many, {1}: the folder"),
            ("REPLACED_AT_ONE", "1 file that was there is kept in {0}.", "The same for one file; {0}: the folder"),
            ("MOVE_SETTING_ASIDE", "Setting the replaced files aside…", "Under the move's progress bar: the new folder's files being replaced are moved aside first"),
            ("MOVE_SIZE", "{0} files, {1}.", "The move dialog: what moves; {0}: how many files, {1}: their size, such as 1.2 GB"),
            ("CLOUD_ONE", "1 Steam Cloud colony becomes a local save. Steam will remove its cloud copy.", "The move dialog, for one cloud colony"),
            ("CLOUD_MANY", "{0} Steam Cloud colonies become local saves. Steam will remove their cloud copies.", "The move dialog; {0}: how many cloud colonies"),
            ("ONLINE_ONLY", "Files stored only online will be downloaded.", "The move dialog, when OneDrive (or another cloud app) holds some files online only"),
            ("OLD_KEPT", "The old folder is kept until you delete it.", "The move dialog, when the files are copied to another drive"),
            ("MOVING", "Moving the game data…", "The move dialog's heading while it moves"),
            ("MOVE_PROGRESS", "Copying {0} of {1}", "Under the move's progress bar; {0}, {1}: sizes, such as 1.2 GB"),
            ("MOVE_VERIFYING", "Checking the copy…", "Under the move's progress bar: each copied file read back and compared"),
            ("MOVE_CONVERTING", "Making the cloud colonies local…", "Under the move's progress bar"),
            ("MOVE_UNDOING", "Undoing the move…", "Under the move's progress bar after a failure or Cancel"),
            ("MOVE_DONE", "The game data is now in {0}", "The move dialog's heading when done; {0}: the folder"),
            ("CLOUD_DONE_ONE", "1 Steam Cloud colony is now a local save.", "The move dialog when done"),
            ("CLOUD_DONE_MANY", "{0} Steam Cloud colonies are now local saves.", "The move dialog when done; {0}: how many"),
            ("OLD_KEPT_AT", "The old folder is kept as {0}. Delete it on the System page when you no longer need it.", "The move dialog when done; {0}: the kept folder"),
            ("MOVE_FAILED_HEADING", "Couldn't move the game data", "The move dialog's heading after a failure or a refusal"),
            ("NOTHING_CHANGED", "Nothing was changed.", "The move dialog after a failure or a refusal"),
            ("MOVE_CANCELED", "The move was canceled.", "The move dialog after Cancel"),
            ("MOVE_SAME", "The game data is already in {0}.", "Why the move was refused; {0}: a folder"),
            ("MOVE_INSIDE", "{0} is inside the current game data folder.", "Why the move was refused; {0}: a folder"),
            ("MOVE_HOLDS", "{0} holds the current game data folder.", "Why the move was refused; {0}: a folder"),
            ("MOVE_FORBIDDEN", "{0} can't hold the game data: it's Moono's or the game's folder ({1}).", "Why the move was refused; {0}: the new folder, {1}: the folder it overlaps"),
            ("MOVE_LINK", "{0} is a link or junction. Choose another folder.", "Why the move was refused; {0}: a folder"),
            ("MOVE_HAS_LINK", "{0} is a link or junction. Move it by hand first.", "Why the move was refused; {0}: a file or folder in the game data"),
            ("MOVE_NOT_EMPTY", "{0} isn't empty.", "Why the move was refused; {0}: the new folder"),
            ("MOVE_NO_DRIVE", "{0} can't be reached.", "Why the move was refused; {0}: the new folder"),
            ("MOVE_NOT_WRITABLE", "Moono can't write to {0}: {1}", "Why the move was refused; {0}: a folder, {1}: the error, in English"),
            ("MOVE_NO_PERMISSIONS", "{0} is on a drive with the {1} file system, which the sandbox can't use. Choose an NTFS drive.", "Why the move was refused; {0}: the new folder, {1}: exFAT or FAT32"),
            ("MOVE_TOO_LONG", "{0} is too long a path for the game's files. Choose a shorter one.", "Why the move was refused; {0}: the new folder"),
            ("MOVE_NO_SPACE", "{0} needs {1} free, and its drive has {2}.", "Why the move was refused; {0}: the new folder, {1}, {2}: sizes"),
            ("MOVE_LOCKED", "{0} is in use by another program. Close it and try again.", "Why the move failed; {0}: a file"),
            ("MOVE_DISK_FULL", "The drive filled up while copying {0}.", "Why the move failed; {0}: a file"),
            ("MOVE_ONLINE", "{0} is stored online only and couldn't be downloaded. Start OneDrive (or your cloud app) and try again.", "Why the move failed; {0}: a file"),
            ("MOVE_FAILED", "Couldn't copy {0}: {1}", "Why the move failed; {0}: a file, {1}: the error, in English"),
            ("MOVE_VERIFY", "The copy of {0} doesn't match the original.", "Why the move failed; {0}: a file"),

            // What's new.
            ("ALL_RELEASES", "All releases on GitHub", "What's new's link: the releases page"),
            ("LOADING_NOTES", "Loading the release notes…", "What's new while the notes load"),
            ("NOTES_UNAVAILABLE", "The release notes couldn't be loaded.", "What's new when the notes couldn't be loaded"),
            ("OTHER_VERSIONS", "Other versions…", "What's new's button on a GitHub install: opens Versions"),

            // Versions (a GitHub install: the versions to switch to, and Update).
            ("VERSIONS_TITLE", "Moono versions", "The versions dialog's title"),
            ("USE_VERSION", "Use this version", "The versions dialog's main button: switches to the chosen version, downloading it first when needed"),
            ("BACK_TO_LATEST", "Back to latest", "The versions dialog's button: goes back to the newest version"),
            ("VERSION_READY", "Moono {0} starts when you press Play.", "The versions dialog once a version is installed or chosen; {0}: the version"),
            ("INSTALLED", "installed", "Beside a release's date: the version installed"),

            // Continue and Load.
            ("CYCLE", "Cycle {0}", "A save's cycle (the game's word for its days); {0}: the number"),
            ("SPACED_OUT", "Spaced Out", "The DLC a save is for (the DLC's name, Spaced Out!)"),
            ("BASE_GAME", "Base game", "A save without the Spaced Out DLC"),
            ("AUTOSAVE", "Autosave", "A save the game made itself"),
            ("LOAD_TITLE", "Load a colony", "The colony picker's title"),
            ("NO_COLONY_NAMED", "No colony is named like “{0}”.", "In the Load picker when its search finds none; {0}: what was typed"),
            ("COLONIES_SHOWN", "{0} of {1} colonies", "The picker's count while a search is typed; {0}: the colonies found, {1}: all"),
            ("COLONY_ONE", "1 colony", "The picker's count"),
            ("COLONIES", "{0} colonies", "The picker's count; {0}: how many (2 or more)"),
            ("SAVE_ONE", "1 save", "The picker's count and a colony's"),
            ("SAVES", "{0} saves", "The picker's count and a colony's; {0}: how many (2 or more)"),
            ("SEARCH_COLONIES", "Search colonies", "The picker's search field's placeholder"),
            ("READING_SAVES", "Reading the saves…", "The picker while the saves are read"),
            ("NO_SAVES", "No saves yet.", "The picker when there are none"),
            ("LOAD", "Load", "A save's button in the picker: loads it"),
            ("SAVE_OLDER", "saved by a much older game", "Why the game wouldn't load a save"),
            ("SAVE_NEWER", "saved by a newer game", "Why the game wouldn't load a save"),
            ("SAVE_NEEDS_DLC", "needs DLC that isn't on", "Why the game wouldn't load a save"),
            ("SAVE_BASE_GAME", "a base-game colony (Spaced Out is on)", "Why the game wouldn't load a save"),
        ];

        static readonly Dictionary<string, string> english = All.ToDictionary(s => s.Name, s => s.English, StringComparer.Ordinal);

        /// key → text of the chosen language (Use); none: English.
        static IReadOnlyDictionary<string, string>? translated;

        /// The chosen language's code ("ja"; "" for English), for the fonts (Gfx).
        public static string Code { get; private set; } = "";

        /// The names T found no translation for, once each (the launcher's log, the tests).
        public static readonly HashSet<string> Missing = new(StringComparer.Ordinal);

        /// The language for every later T: its code and a .po's strings (PlayerLanguage.Choice).
        public static void Use(string code, IReadOnlyDictionary<string, string>? strings)
        {
            Code = strings == null ? "" : code;
            translated = strings;
            Missing.Clear();
        }

        /// The string `name` in the chosen language, `args` in its placeholders.
        public static string T(string name, params object[] args)
        {
            if (!english.TryGetValue(name, out var en)) throw new ArgumentException($"no launcher string {name}", nameof(name));
            var text = Pick(Prefix + name, en);
            return args.Length == 0 ? text : string.Format(CultureInfo.InvariantCulture, text, args);
        }

        /// A catalog string (TweakStrings' keys) in the chosen language, else `english`.
        public static string Tweak(string key, string english) => Pick(key, english);

        static string Pick(string key, string en)
        {
            if (translated == null) return en;
            if (translated.TryGetValue(key, out var t) && !string.IsNullOrEmpty(t) && GameTweaks.TweakStrings.SameMarkup(en, t)) return t;
            lock (Missing) Missing.Add(key);
            return en;
        }

        /// A list as the language writes it: the first `shown` names, then "and N more".
        public static string List(IEnumerable<string> names, int count, int shown = 3)
        {
            var first = string.Join(T("LIST_SEPARATOR"), names.Take(shown));
            return count > shown ? T("AND_MORE", first, count - shown) : first;
        }

        /// A date as the language writes it (DATE_FORMAT).
        public static string Date(DateTime when)
        {
            try { return when.ToString(T("DATE_FORMAT"), CultureInfo.InvariantCulture); }
            catch (FormatException) { return when.ToString(english["DATE_FORMAT"], CultureInfo.InvariantCulture); }
        }

        /// When something happened, by the day: today, yesterday, N days ago (up to 30), then the date.
        public static string DaysAgo(DateTime utc)
        {
            var days = (DateTime.UtcNow - utc).TotalDays;
            return days < 1 ? T("TODAY") : days < 2 ? T("YESTERDAY") : days <= 30 ? T("DAYS_AGO", (int)days) : Date(utc.ToLocalTime());
        }

        /// The first letter in capitals ("aus": "Aus"), as the launcher writes the catalog's choices.
        public static string Capital(string s) => s.Length == 0 ? s : char.ToUpper(s[0], CultureInfo.InvariantCulture) + s[1..];
    }
}
