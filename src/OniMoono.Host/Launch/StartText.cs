#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OniMoono.Host.Launch
{
    /// The messages Moono shows before the game loads (the game-version check, the standalone
    /// launch), in the player's language. The game's localization is not loaded yet, so the
    /// language is chosen here (PlayerLanguage) and the text read from the player's
    /// translations/CODE.po, the files the Moono Tweaks screen reads (STRINGS.MOONO.START.…, listed
    /// in translations/moono.pot through TweakStrings.All). A string a .po lacks, leaves empty or
    /// whose placeholders differ stays English. Plain .NET: the tests compile it in.
    internal static class StartText
    {
        public const string Prefix = "STRINGS.MOONO.START.";

        public const string GameIsOther = "GAME_IS_OTHER", GameUnknown = "GAME_UNKNOWN",
            NotFound = "NOT_FOUND", NoneChosen = "NONE_CHOSEN", SteamBusy = "STEAM_BUSY", NoSteam = "NO_STEAM",
            ChooseBox = "CHOOSE_BOX", ChooseDialog = "CHOOSE_DIALOG",
            WriteDenied = "WRITE_DENIED", WriteDeniedBlocked = "WRITE_DENIED_CFA", WriteDeniedReadOnly = "WRITE_DENIED_READ_ONLY",
            WriteDeniedOther = "WRITE_DENIED_OTHER", WriteDeniedStays = "WRITE_DENIED_STAYS", GameFilesMissing = "GAME_FILES_MISSING", NoGraphics = "NO_GRAPHICS",
            SandboxFailed = "SANDBOX_FAILED", SandboxNoAccess = "SANDBOX_NO_ACCESS", SandboxRunning = "SANDBOX_RUNNING", SandboxNoPermissions = "SANDBOX_NO_PERMISSIONS",
            SandboxUnreadable = "SANDBOX_UNREADABLE", SandboxSettingsUnreadable = "SANDBOX_SETTINGS_UNREADABLE", SandboxLinkOutside = "SANDBOX_LINK_OUTSIDE", GameFilesUnreadable = "GAME_FILES_UNREADABLE",
            GameFileDamaged = "GAME_FILE_DAMAGED", GameFileInUse = "GAME_FILE_IN_USE", OwnFileBlocked = "OWN_FILE_BLOCKED", OwnFileDamaged = "OWN_FILE_DAMAGED",
            EpicRestart = "EPIC_RESTART", DataFolderMissing = "DATA_FOLDER_MISSING", DataFolderUnreadable = "DATA_FOLDER_UNREADABLE",
            DataFolderOldVersion = "DATA_FOLDER_OLD_VERSION", DataFolderNoVersion = "DATA_FOLDER_NO_VERSION";

        /// Each string's name (the key's last part), English and where it shows. `{0}`, `{1}`:
        /// what the message puts there.
        public static readonly (string Name, string English, string Note)[] All =
        [
            (GameIsOther,
                "Your game is the {1} update of Oxygen Not Included, and this Moono build is for {2}, the current update.\n\n" +
                "To use this build, switch the game to {2}: in Steam, right-click Oxygen Not Included → Properties → Betas, and choose None.\n\n" +
                "Or get Moono for {1}:\n{0}\n\n" +
                "To play now without Moono, clear the game's launch options in Steam.",
                "Message box before the game starts: this build is for the current game update, the game is another one it knows (an older update kept as a Steam beta); {0}: the download page of Moono for the game's update, {1}: the game's update (U59), {2}: this build's (U60). None is the choice in Steam's Betas list"),
            (GameUnknown,
                "This Moono build doesn't support your version of Oxygen Not Included, and no Moono build supports it yet. New builds appear at:\n{0}\n\n" +
                "To play now without Moono, clear the game's launch options in Steam.",
                "Message box before the game starts: a game update no Moono build knows; {0}: the download page"),
            (NotFound, "Oxygen Not Included wasn't found in any Steam library. Install it in Steam, or start Moono from Steam's launch options.",
                "Message box when Moono is started directly and finds no game"),
            (NoneChosen, "Moono found several installs of Oxygen Not Included and none was chosen.",
                "Message box when Moono found several games and the player chose none"),
            (SteamBusy, "Steam has to finish installing or updating Oxygen Not Included first. Steam opens on the game's page; start Moono again once it is done.",
                "Message box when the game's install or update isn't finished"),
            (NoSteam, "Oxygen Not Included needs Steam, and Steam could not be started. Start Steam, then Moono again.",
                "Message box when Steam could not be started"),
            (ChooseBox, "Moono found {0} installs of Oxygen Not Included. Play the one at\n\n{1}\n\n(Yes: this one, kept for later starts. No: the next one.)",
                "Windows question with Yes, No and Cancel, once per game install; {0}: how many, {1}: the folder"),
            (ChooseDialog, "Moono found {0} installs of Oxygen Not Included. Which one should it play (kept for later starts)?",
                "Linux dialog above the list of game installs; {0}: how many"),
            (WriteDenied,
                "Windows didn't let Moono write to:\n{0}\n\n" +
                "Ransomware protection most likely blocked it: Windows Security's Controlled folder access, or your antivirus's own. " +
                "It stops programs it doesn't know from changing files in Documents. Allow this program there:\n{1}\n\n" +
                "In Windows Security: Virus & threat protection → Manage ransomware protection → Allow an app through Controlled folder access → Add an allowed app → Browse all apps.\n\n" +
                "Then try again.",
                "Windows message box when a write to the game's Documents folder is refused (the game can't start, or a save fails) and Controlled folder access is not known to be on; {0}: the file, {1}: Moono's program to allow. The steps name Windows Security's pages and buttons as Windows shows them in the language"),
            (WriteDeniedBlocked,
                "Windows didn't let Moono write to:\n{0}\n\n" +
                "Windows Security's Controlled folder access is on, and it stops programs it doesn't know from changing files in Documents. Allow this program:\n{1}\n\n" +
                "In Windows Security: Virus & threat protection → Manage ransomware protection → Allow an app through Controlled folder access → Add an allowed app → Browse all apps.\n\n" +
                "Then try again.",
                "Windows message box as WRITE_DENIED, when Controlled folder access is on; {0}: the file, {1}: Moono's program to allow"),
            (WriteDeniedStays,
                "This program stays at this path through Moono's updates and version switches, so you allow it once.",
                "A paragraph after WRITE_DENIED or WRITE_DENIED_CFA when Moono runs from its GitHub or versioned install's entry point, whose path updates keep (an earlier copy of Moono ran from another path, which was allowed before)"),
            (WriteDeniedReadOnly,
                "Windows didn't let Moono write to:\n{0}\n\n" +
                "The file is read-only. In File Explorer, right-click it → Properties, clear Read-only, then try again.",
                "Windows message box as WRITE_DENIED, when the file is read-only; {0}: the file. Properties and Read-only as File Explorer shows them in the language"),
            (WriteDeniedOther,
                "Moono couldn't write to:\n{0}\n\n" +
                "Permission was denied. Check that the file and its folders belong to you and are writable, then try again.",
                "Linux or macOS dialog when a write to the game's settings folder is refused; {0}: the file"),
            (GameFilesMissing,
                "Oxygen Not Included is missing files Moono needs. The game's folder:\n{0}\n\n" +
                "Missing: {1}\n\n" +
                "To restore them, in your Steam Library right-click Oxygen Not Included → Properties → Installed Files → Verify integrity of game files. Then start Moono again.\n\n" +
                "Or start Moono with --game and the folder of a complete install.",
                "Message box before the game starts when the game's install lacks files (Steam left it incomplete, or an antivirus removed them); {0}: the game's folder, {1}: the missing files. The steps name Steam's menus and buttons as Steam shows them in the language; --game is a launch option, not translated"),
            (GameFilesUnreadable,
                "Moono couldn't read files of Oxygen Not Included: access was denied. The game's folder:\n{0}\n\n" +
                "Denied: {1}\n\n" +
                "Their permissions don't let Moono read them, or an antivirus blocks them. Check both, then start Moono again.",
                "Message box before the game starts when files of the game exist but can't be read (their permissions, an antivirus); {0}: the game's folder, {1}: the files"),
            (GameFileDamaged,
                "The game's file {1} looks damaged or modified, and Moono can't load it. The game's folder:\n{0}\n\n" +
                "To restore it, in your Steam Library right-click Oxygen Not Included → Properties → Installed Files → Verify integrity of game files. " +
                "If you have the game from Epic, reinstall it. Then start Moono again.",
                "Message box before the game starts when a game assembly is not a valid .NET file (damaged on disk, or changed by a tool); {0}: the game's folder, {1}: the file. The steps name Steam's menus and buttons as Steam shows them in the language"),
            (GameFileInUse,
                "Moono couldn't read the game's file {1}: another program is using it. The game's folder:\n{0}\n\n" +
                "Steam may be updating or verifying the game, or an antivirus may be scanning it. Wait until that is done, then start Moono again.",
                "Message box before the game starts when a game file stays locked by another program for 10 seconds (Steam updating or verifying the game, an antivirus scan); {0}: the game's folder, {1}: the file"),
            (OwnFileBlocked,
                "Moono couldn't open one of its own files, although it is there:\n{0}\n\n" +
                "Your antivirus or other security software most likely blocks it. Add Moono's folder to its exclusions:\n{1}\n\n" +
                "Then start Moono again.",
                "Message box before the game starts when a file in Moono's own folder is there but can't be opened (an antivirus blocks it); {0}: the file, {1}: Moono's folder. Exclusions as Windows Security names them in the language"),
            (OwnFileDamaged,
                "One of Moono's own files is damaged:\n{0}\n\n" +
                "It doesn't match the file Moono installed. This can happen when the computer stops while Moono installs an update. " +
                "To repair it, delete this folder, then start the game again:\n{1}",
                "Message box before the game starts when a file of an installed Moono version doesn't match the release (written incompletely, as when the computer stops during an install); {0}: the file, {1}: the version's folder"),
            (NoGraphics,
                "Moono startup failed with a graphics error. Each renderer failed:\n{0}\n\n" +
                "Check that your graphics driver is installed and working. After a driver update, restart the computer.\n\n" +
                "The log has more:\n{1}",
                "Message box (Windows) or dialog (Linux, macOS) when no renderer could start and the game quits; {0}: each renderer and why it failed, one per line, in English; {1}: the log's path"),
            (SandboxFailed,
                "Moono couldn't start in sandbox:\n{0}\n\n" +
                "To play without the sandbox, turn it off in the Moono launcher.",
                "Message box when the sandbox (the Moono launcher's Sandbox page) could not be set up; {0}: what failed, in English, or SANDBOX_NO_ACCESS, SANDBOX_NO_PERMISSIONS or SANDBOX_UNREADABLE"),
            (SandboxNoAccess,
                "Windows didn't let Moono change the permissions of {0}.",
                "What failed, in SANDBOX_FAILED's message, when the player's Windows account may not change the permissions of a folder the sandbox needs (the saves', the game's); {0}: the folder"),
            (SandboxNoPermissions,
                "{0} is on a drive with the {1} file system, which doesn't support Windows permissions, so the sandbox can't be used with it. To use the sandbox, move it to an NTFS drive.",
                "What failed, in SANDBOX_FAILED's message, when a folder the sandbox needs (the game's, Moono's, the saves') is on a drive without permissions; {0}: the folder, {1}: the drive's file system (exFAT, FAT32)"),
            (SandboxUnreadable,
                "{0} can't be shared with the sandbox: its permissions don't follow those of its folder, and Windows didn't let Moono change them. " +
                "To use the sandbox, reset the permissions of {1} and everything in it (in a Command Prompt run as administrator: icacls \"{1}\" /reset /t).",
                "What failed, in SANDBOX_FAILED's message, when a file in the game's folder (or Moono's) doesn't take the folder's permissions (inheritance turned off) and Moono may not change its own; {0}: the file, {1}: the folder. icacls … /reset /t is a command, not translated"),
            (SandboxLinkOutside,
                "The game couldn't open:\n{0}\n\n" +
                "It is a link to {1}, outside the game's folder. Moono's sandbox follows such a link only when it finds it as the game starts. Start the game again to have it followed.",
                "Linux or macOS dialog when the game in the sandbox was refused a file or folder in its own folder because it is a link the sandbox didn't follow: made after the game started (saves moved to another drive); {0}: the link, {1}: where it points"),
            (SandboxSettingsUnreadable,
                "Couldn't read sandbox settings: {0} ({1})\n\nSelect a sandbox level again in the Moono launcher.",
                "Message box when the sandbox's settings file is damaged, so the game doesn't start; {0}: the file, {1}: the error, in English"),
            (SandboxRunning,
                "Moono is already running in its sandbox. Close it before starting it again.",
                "Message box when the game is started a second time while it runs in the sandbox"),
            (EpicRestart,
                "Please restart the game.",
                "Message box when the game closes for a restart (a mod change, a Moono update) and was started by Epic's tools, so Moono can't start it again itself: the player starts it again"),
            (DataFolderMissing,
                "The game data folder {0} isn't there. Connect its drive, or choose another folder on the Moono launcher's System page.",
                "Message box when the game data folder chosen in the launcher is missing (its drive unplugged), so the game doesn't start with an empty one; {0}: the folder"),
            (DataFolderUnreadable,
                "Moono can't read its record of the game data folder, {0} ({1}), so it doesn't know where your saves are. Choose the game data folder on the Moono launcher's System page.",
                "Message box when the launcher's record of the game data folder can't be read (a damaged file), so the game doesn't start with the default folder; {0}: the record's path, {1}: the error, in English"),
            (DataFolderOldVersion,
                "Moono {0} is older than the game data folder setting and would not use {1}. Moono {2} plays instead. Set the game data folder back to Default to use {0}.",
                "Message box once when the Moono version chosen (pinned) predates the launcher's game data folder, so a newer installed one plays; {0}: the version chosen, {1}: the folder, {2}: the version that plays"),
            (DataFolderNoVersion,
                "Moono {0}, the version for this game update, is older than the game data folder setting and would not use {1}, so the game doesn't start. Switch the game back to its current update in Steam, set the game data folder back to Default on the Moono launcher's System page, then switch again.",
                "Message box when every installed Moono version for the game's update predates the launcher's game data folder (the game was switched to an older update); {0}: the version, {1}: the folder"),
        ];

        /// key → text of the chosen language (Use); none: English.
        static IReadOnlyDictionary<string, string>? translated;

        /// The language for every later Text: a .po's strings (PlayerLanguage.Choice.Strings).
        public static void Use(PlayerLanguage.Choice? language) =>
            (translated, Code) = (language?.Strings, language == null ? "" : language.Code.Length > 0 ? language.Code : "en");

        /// That language's code, for the crash window before the game gives its own; empty before
        /// one is chosen (the window then takes the system's).
        public static string Code { get; private set; } = "";

        /// The string `name` in the chosen language, `args` in its placeholders.
        public static string Text(string name, params object[] args) => Text(translated, name, args);

        public static string Text(IReadOnlyDictionary<string, string>? strings, string name, params object[] args)
        {
            var english = All.First(s => s.Name == name).English;
            var text = strings != null && strings.TryGetValue(Prefix + name, out var t) && !string.IsNullOrEmpty(t)
                && Placeholders(t).SequenceEqual(Placeholders(english)) ? t : english;
            return args.Length == 0 ? text : string.Format(CultureInfo.InvariantCulture, text, args);
        }

        /// A sandbox question (SANDBOX_ASK_OFF, SANDBOX_ASK_LOOSER, SANDBOX_FAILED): the chosen
        /// language's text and, below it, the English one from this program, so a translation
        /// that says something else is seen (the .po comes from Moono's own folder, but the
        /// question decides what the sandbox allows).
        /// `englishArgs`: the English text's, when they differ (a level's name).
        public static string TextWithEnglish(string name, object[] args, object[]? englishArgs = null)
        {
            var text = Text(translated, name, args);
            var english = Text(null, name, englishArgs ?? args);
            return text == english ? english : text + "\n\n――――――――\n\n" + english;
        }

        /// A sandbox level's name as the Moono Tweaks row shows it (its choice's translation).
        public static string SandboxLevelName(OniMoono.Host.Sandbox.SandboxLevel level)
        {
            var name = OniMoono.Host.Sandbox.SandboxLevels.Name(level);
            return translated != null && translated.TryGetValue("STRINGS.MOONO.TWEAKS.CHOICES.SANDBOX." + name.ToUpperInvariant(), out var t) && !string.IsNullOrEmpty(t) ? t : name;
        }

        static readonly Regex placeholder = new(@"\{[^{}]*\}|<[^<>]*>", RegexOptions.CultureInvariant);

        static IEnumerable<string> Placeholders(string text) => placeholder.Matches(text).Select(m => m.Value).Order(StringComparer.Ordinal);

        /// The game update each Unity version shipped with: its name, whether it is a Steam beta
        /// (its builds are pre-releases, and look for updates among pre-releases only), and where
        /// its Moono builds are. U60 is the current game (master's releases); U59's last build is
        /// the frozen u59 line's last release.
        public sealed record Update(string Name, bool Beta, string Builds);

        public const string Releases = "https://github.com/tigin-backwards/oni-moono/releases";

        public static readonly IReadOnlyDictionary<string, Update> Updates = new Dictionary<string, Update>(StringComparer.Ordinal)
        {
            ["6000.3.5f2"] = new("U59", false, Releases + "/tag/v2026.11.19.03"),
            ["6000.3.17f1"] = new("U60", false, Releases + "/latest"),
        };

        /// The message for a game whose Unity version `game` is not this build's (`ours`): an
        /// update no build knows, or another known one (get its build, or switch the game to this
        /// build's update). The second fits a build for the current game, as master's are; a
        /// beta's build would need its own messages (docs/RELEASES.md, "A future beta", says
        /// where the U60 beta's are).
        public static string VersionMismatch(string ours, string game, IReadOnlyDictionary<string, string>? strings)
        {
            if (!Updates.TryGetValue(game, out var theirs)) return Text(strings, GameUnknown, Releases);
            var name = Updates.TryGetValue(ours, out var update) ? update.Name : "another update";
            return Text(strings, GameIsOther, theirs.Builds, theirs.Name, name);
        }

        public static string VersionMismatch(string ours, string game) => VersionMismatch(ours, game, translated);

        /// The log's line on the versions, in English with the Unity versions the message leaves out.
        public static string VersionDetail(string ours, string game)
        {
            static string Describe(string unity) => Updates.TryGetValue(unity, out var u) ? $"{u.Name} (Unity {unity})" : $"Unity {unity}";
            return $"game version check: this Moono build is for {Describe(ours)}, the game is {Describe(game)}";
        }
    }

    /// The player's language for StartText, as the game would choose it: its own choice in
    /// kplayerprefs.yaml (a language it ships, SelectedLanguageType Preinstalled with
    /// SelectedLanguageCode such as zh_klei; a translation mod, UGC, whose strings.po names its
    /// language; English, None), else the system's UI language. A choice the game can't have
    /// made (no file, no key, a damaged file) falls to the system's.
    internal static class PlayerLanguage
    {
        /// The language's code ("zh"; "" for English), why, and its .po's strings (null for
        /// English or when the player ships none for it).
        public sealed record Choice(string Code, string Why, string? PoPath, IReadOnlyDictionary<string, string>? Strings);

        /// The game's own codes (Localization.Locales): a code that contains one is that one, as
        /// Locale.MatchesCode says ("zh_klei" and "zh-CN" are zh).
        static readonly string[] gameCodes = ["zh", "ja", "ko", "ru", "th", "ar", "he"];

        /// The game's settings folder, where kplayerprefs.yaml and mods/ are (Util.RootFolder):
        /// Documents\Klei\OxygenNotIncluded on Windows, Unity's persistent data folder on Linux
        /// ($XDG_CONFIG_HOME/unity3d/Klei/Oxygen Not Included) and macOS (MacUserFolders); under
        /// the run home in test runs, as RunHome and Paths place them.
        public static string SettingsFolder(string? runHome, bool windows, Func<string, string?> env, string home, string documents, bool mac = false)
        {
            if (mac)
                return OniMoono.Engine.Platform.MacUserFolders.For(runHome ?? home, "unity.Klei.Oxygen Not Included", "Klei", "Oxygen Not Included").PersistentDataPath;
            if (windows) return Path.Combine(runHome != null ? Path.Combine(runHome, "Documents") : documents, "Klei", "OxygenNotIncluded");
            var config = runHome != null ? Path.Combine(runHome, "config") : env("XDG_CONFIG_HOME");
            if (string.IsNullOrEmpty(config)) config = Path.Combine(home, ".config");
            return Path.Combine(config, "unity3d", "Klei", "Oxygen Not Included");
        }

        public static Choice Choose(string settingsFolder, CultureInfo uiCulture, string translations)
        {
            var (code, why) = GameChoice(settingsFolder);
            if (code == null)
            {
                code = uiCulture.TwoLetterISOLanguageName is var two && two != "iv" && two != "en" ? Normalize(uiCulture.Name) : "";
                why = $"{why}; the system's language, {(uiCulture.Name.Length > 0 ? uiCulture.Name : "invariant")}";
            }
            if (code.Length == 0) return new Choice("", why!, null, null);
            // The code comes from a file a mod can write (kplayerprefs.yaml, a translation mod's
            // header): only a language code, naming a .po in Moono's own translations folder.
            if (!IsCode(code)) return new Choice("", $"{why}; not a language code, English instead", null, null);
            int cut = code.IndexOfAny(['_', '-']);
            var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(translations));
            foreach (var name in cut > 0 ? new[] { code, code[..cut] } : [code])
            {
                var path = Path.GetFullPath(Path.Combine(folder, name + ".po"));
                if (!string.Equals(Path.GetDirectoryName(path), folder, StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) continue;
                try { return new Choice(code, why!, path, PoStrings.Read(File.ReadAllText(path, Encoding.UTF8))); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
                {
                    return new Choice(code, $"{why}; {path} could not be read ({e.Message}), English instead", null, null);
                }
            }
            return new Choice(code, $"{why}; no translation, English instead", null, null);
        }

        /// A language code as the game's are ("zh", "pt_br", "zh-CN", "zh_klei"), nothing else.
        public static bool IsCode(string code) => Regex.IsMatch(code, @"^[a-z]{2,3}([_-][a-z0-9]{1,8})?\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        /// A code as the game's locale reads it: one of its own when the code contains it, else as is.
        static string Normalize(string code)
        {
            var lower = code.ToLowerInvariant();
            return gameCodes.FirstOrDefault(lower.Contains) ?? lower;
        }

        /// The game's choice: its code ("" for English), or null when it made none (with why).
        static (string? Code, string Why) GameChoice(string folder)
        {
            var path = Path.Combine(folder, "kplayerprefs.yaml");
            Dictionary<string, string> strings;
            try
            {
                if (!File.Exists(path)) return (null, "no kplayerprefs.yaml");
                strings = PrefsStrings(File.ReadAllText(path, Encoding.UTF8));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
            {
                return (null, $"kplayerprefs.yaml unreadable ({e.Message})");
            }
            if (!strings.TryGetValue("SelectedLanguageType", out var type) || type.Length == 0) return (null, "no language in kplayerprefs.yaml");
            switch (type.ToLowerInvariant())
            {
                case "none":
                    return ("", "the game's language, English (kplayerprefs.yaml)");
                case "preinstalled":
                    var code = strings.GetValueOrDefault("SelectedLanguageCode") ?? "";
                    return code.Length > 0 && code != "en" ? (Normalize(code), $"the game's language, {code} (kplayerprefs.yaml)") : ("", "the game's language, English (kplayerprefs.yaml)");
                case "ugc":
                    var mod = strings.GetValueOrDefault("InstalledLanguage") ?? "";
                    if (mod.Length > 0 && !mod.Contains('/') && !mod.Contains('\\') && mod != "..")
                        foreach (var platform in new[] { "Steam", "Local", "Dev" })
                            if (ModLanguage(Path.Combine(folder, "mods", platform, mod, "strings.po")) is { } modCode)
                                return (Normalize(modCode), $"the game's language, {modCode} (translation mod {mod})");
                    return (null, $"the game's translation mod {(mod.Length > 0 ? mod : "(none named)")} not found");
                default:
                    return (null, $"unknown SelectedLanguageType {type} in kplayerprefs.yaml");
            }
        }

        /// A translation's language, from its header's `"Language: CODE\n"` line (as
        /// Localization.GetLanguageCode reads it); null without one.
        static string? ModLanguage(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                foreach (var line in File.ReadLines(path, Encoding.UTF8))
                    if (line.StartsWith("\"Language:", StringComparison.Ordinal))
                        return line["\"Language:".Length..].Trim().Replace("\\n", "").Replace("\"", "") is { Length: > 0 } code ? code : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return null;
        }

        /// The `strings:` map of kplayerprefs.yaml (KPlayerPrefs, written by the game's YAML
        /// serializer): its indented `key: value` lines, values unquoted. A file without the
        /// map's three sections is damaged (FormatException).
        public static Dictionary<string, string> PrefsStrings(string text)
        {
            var lines = text.ReplaceLineEndings("\n").Split('\n');
            if (!lines.Any(l => Regex.IsMatch(l, @"^strings:\s*(\{\s*\})?\s*$")) || !lines.Any(l => l.StartsWith("ints:", StringComparison.Ordinal)))
                throw new FormatException("not the game's settings (no strings: and ints: sections)");
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            bool inStrings = false;
            foreach (var line in lines)
            {
                if (line.Length == 0) continue;
                if (!char.IsWhiteSpace(line[0])) { inStrings = Regex.IsMatch(line, @"^strings:\s*$"); continue; }
                if (!inStrings) continue;
                var m = Regex.Match(line, @"^\s+([^:\s][^:]*?):\s*(.*?)\s*$");
                if (m.Success) map[m.Groups[1].Value] = Unquote(m.Groups[2].Value);
            }
            return map;
        }

        static string Unquote(string value)
        {
            if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'') return value[1..^1].Replace("''", "'");
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') return value[1..^1].Replace("\\\"", "\"");
            return value == "~" || value == "null" ? "" : value;
        }
    }

    /// The .po subset the game's reader (Localization.LoadStringsFile) reads, as the Moono Tweaks
    /// screen's translations are written: `msgctxt` (the key), `msgid` and `msgstr`, each quoted and
    /// continued on lines that start with a quote, `\"` and `\n` the only escapes, `#` comments,
    /// blank lines between entries. key → msgstr, the empty ones left out.
    internal static class PoStrings
    {
        public static Dictionary<string, string> Read(string text)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            string? context = null, str = null, last = null;
            void End()
            {
                if (context != null && !string.IsNullOrEmpty(str)) map[context] = str;
                context = str = last = null;
            }
            foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
            {
                var line = raw.TrimEnd();
                if (line.Length == 0) { End(); continue; }
                if (line[0] == '#') continue;
                if (line[0] == '"')
                {
                    if (last == "msgctxt") context += Unquote(line);
                    else if (last == "msgstr") str += Unquote(line);
                    continue;
                }
                int space = line.IndexOf(' ');
                if (space < 0) throw new FormatException($"not a .po line: {line}");
                last = line[..space];
                var value = Unquote(line[(space + 1)..]);
                if (last == "msgctxt") { if (context != null || str != null) End(); last = "msgctxt"; context = value; }
                else if (last == "msgstr") str = value;
            }
            End();
            return map;
        }

        static string Unquote(string quoted)
        {
            if (quoted.Length < 2 || quoted[0] != '"' || quoted[^1] != '"') throw new FormatException($"not a quoted string: {quoted}");
            return quoted[1..^1].Replace("\\n", "\n").Replace("\\\"", "\"");
        }
    }
}
