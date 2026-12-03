#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MoonoLoader
{
    /// The loader mod's strings (STRINGS.MOONO.LOADER.…), translated in Moono's own .po files
    /// (translations/CODE.po, which the item carries in each player's translations/ folder) and
    /// listed in translations/moono.pot with the Moono Tweaks screen's (TweakStrings.All, which
    /// compiles this file in). Plain .NET: the loader, the host and the tests compile it.
    internal static class LoaderStrings
    {
        public const string Prefix = "STRINGS.MOONO.LOADER.";

        public const string Title = "TITLE", Intro = "INTRO", StepCopy = "STEP_COPY", StepPaste = "STEP_PASTE", StepRestart = "STEP_RESTART",
            DisableHint = "DISABLE_HINT", NotNow = "NOT_NOW", Copy = "COPY", Installing = "INSTALLING", Copied = "COPIED", Installed = "INSTALLED",
            CopyLine = "COPY_LINE", CloseGame = "CLOSE_GAME",
            ModsButton = "MODS_BUTTON", ModsTip = "MODS_TIP",
            ErrorTitle = "ERROR_TITLE", Damaged = "DAMAGED", DamagedHelp = "DAMAGED_HELP", NoPlayer = "NO_PLAYER", Antivirus = "ANTIVIRUS",
            Permission = "PERMISSION", PermissionHelp = "PERMISSION_HELP", DiskFull = "DISK_FULL", DiskFullHelp = "DISK_FULL_HELP",
            Other = "OTHER", OtherHelp = "OTHER_HELP", Details = "DETAILS", TryAgain = "TRY_AGAIN";

        /// Each string's name (the key's last part), English and where it shows.
        public static readonly (string Name, string English, string Note)[] All =
        {
            (Title, "Play with Moono?", "The loader mod's dialog in the original game: its title"),
            (Intro, "Moono makes Oxygen Not Included run faster. To play with it:", "The dialog's first line, above three numbered steps"),
            (StepCopy, "Click Install & copy launch option to install Moono and copy:", "Step 1, above the launch-option line; Install & copy launch option is the COPY button"),
            (StepPaste, "In Steam, right-click Oxygen Not Included → Properties → Launch Options, and paste.", "Step 2"),
            (StepRestart, "Quit the game and press Play.", "Step 3"),
            (DisableHint, "To stop seeing this, disable the Moono mod.", "A small line under the steps"),
            (NotNow, "Not now", "The dialog's button that closes it"),
            (Copy, "Install & copy launch option", "The dialog's main button: it installs Moono and copies the launch-option line"),
            (Installing, "Installing…", "The main button's text while it installs Moono (a few seconds the first time)"),
            (Copied, "Copied ✓", "The small Copy button's text for a moment after it (or the main button) copied the line"),
            (Installed, "Moono installed. Launch option copied.", "Step 1's text once the button installed Moono and copied the line"),
            (CopyLine, "Copy", "The small button beside the launch-option line: it copies the line again"),
            (CloseGame, "Close game", "The main button's text once it installed Moono and copied the line: it quits the game"),
            (ModsButton, "Play with Moono", "The button on the item's row in the Mods screen that shows the dialog"),
            (ModsTip, "Install Moono and copy the launch option for Steam", "That button's tooltip"),
            (ErrorTitle, "COULDN'T INSTALL MOONO", "The dialog's title when the install failed (in capitals, as the game's dialog titles)"),
            (Damaged, "Moono's download is incomplete or damaged.", "The failed install's reason: files of the Workshop item are missing or don't match"),
            (DamagedHelp, "In the Steam Workshop, unsubscribe from Moono, restart the game, and subscribe again.", "What to do about it, under the reason"),
            (NoPlayer, "This version of Moono has no files for your system.", "The failed install's reason: the Workshop item lacks this platform's (Windows, Linux, or macOS) files"),
            (Antivirus, "Your antivirus blocked or removed a Moono file by mistake.", "The failed install's reason: an antivirus wrongly quarantined one of its program files (a false positive)"),
            (Permission, "Moono can't write to its install folder.", "The failed install's reason: permission denied"),
            (PermissionHelp, "Check that you can write to {0}, then try again.", "What to do about it; {0}: the folder"),
            (DiskFull, "There isn't enough disk space to install Moono.", "The failed install's reason: the disk is full"),
            (DiskFullHelp, "Free up space on the drive that holds {0}, then try again.", "What to do about it; {0}: the install folder"),
            (Other, "Moono could not be installed.", "The failed install's reason when it is none of the others"),
            (OtherHelp, "Close other copies of the game and Moono, then try again.", "What to do about it (a file Moono writes may be in use)"),
            (Details, "Details: {0}", "A small line under the advice; {0}: the error, in English"),
            (TryAgain, "Try again", "The failed install's main button: it runs the install again"),
        };

        /// The text of the string `name`: `translated` (key → text, as the game's
        /// Localization.LoadStringsFile reads a .po) where it has the key with a text keeping the
        /// English's placeholders, else the English.
        public static string Text(IReadOnlyDictionary<string, string>? translated, string name)
        {
            var english = All.First(s => s.Name == name).English;
            return translated != null && translated.TryGetValue(Prefix + name, out var text) && !string.IsNullOrEmpty(text)
                && Placeholders(text).SequenceEqual(Placeholders(english)) ? text : english;
        }

        static readonly Regex placeholder = new Regex(@"\{[^{}]*\}|<[^<>]*>", RegexOptions.CultureInvariant);

        static IEnumerable<string> Placeholders(string text) =>
            placeholder.Matches(text).Cast<Match>().Select(m => m.Value).OrderBy(v => v, StringComparer.Ordinal);

        /// The launch-option line shortened to `max` characters for the dialog: the start of its
        /// path left out at a folder boundary, an ellipsis in its place
        /// (`"…\oni-moono\versioned\OniMoono.exe" -- %command%`). The clipboard gets the whole line.
        public static string Shorten(string line, int max)
        {
            if (line.Length <= max || line.Length < 2 || line[0] != '"') return line;
            int from = line.Length - (max - 2);
            int boundary = line.IndexOfAny(new[] { '/', '\\' }, from);
            int close = line.IndexOf('"', 1);
            if (boundary < 0 || (close > 0 && boundary > close)) boundary = from;
            return "\"…" + line.Substring(boundary);
        }
    }
}
