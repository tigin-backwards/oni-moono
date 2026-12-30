#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace OniMoono.Host.Launch
{
    /// How this start came about, and for a standalone start (OniMoono started directly, with
    /// neither Steam's `-- %command%` nor `--game`) where the game is and whether to start at all
    /// (docs/INSTALL-MODES.md):
    /// - the game is found through Steam's libraries (SteamLibrary, setup's places); with several
    ///   installs the player is asked once and the answer kept;
    /// - an install with an update pending or not fully installed (its appmanifest), or with no
    ///   appmanifest, is Steam's to finish: Steam opens on the game's page
    ///   (`steam://nav/games/details/457140`) and Moono doesn't start. Never
    ///   `steam://rungameid/457140`: Steam would start whatever the launch options say, the
    ///   original game included;
    /// - Steam is started and waited for when it isn't running, and SteamAppId=457140 is set for
    ///   the game's SteamAPI, so its RestartAppIfNecessary(457140) doesn't bounce the start to Steam;
    /// - a log line saying so: the game's saves sync through Steam Auto-Cloud, which Steam runs
    ///   around the sessions it starts, so they sync on the next start from Steam.
    internal static class StandaloneLaunch
    {
        public enum Mode { SteamCommand, Direct, Standalone, HandOff, Failed }

        /// The outcome: the mode, the game folder to play (Standalone), the lines for the log, for
        /// HandOff and Failed what to tell the player, and whether SteamAppId=457140 is to be set
        /// (Standalone, and Direct for a Steam copy).
        public sealed record Plan(Mode Mode, string? GameDir, IReadOnlyList<string> Log, string? Message = null, string? Url = null, SteamLibrary.Root? Root = null,
            bool SteamAppId = false);

        public const string GamePage = "steam://nav/games/details/" + SteamLibrary.AppId;
        /// Test runs: the install to choose (its index in GameInstalls' order) when there are several.
        public const string ChooseVariable = "ONI_MOONO_CHOOSE_GAME";

        /// What a standalone start keeps between runs: the install chosen among several.
        internal sealed class Memory
        {
            public string? Game { get; set; }

            public static Memory Read(string path)
            {
                try { return JsonSerializer.Deserialize<Memory>(File.ReadAllText(path)) ?? new Memory(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new Memory(); }
            }

            public void Write(string path)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path, JsonSerializer.Serialize(this));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }

        /// Where Memory is kept: oni-moono/launch.json in the local application data folder
        /// (Windows), ~/Library/Application Support (macOS), XDG_DATA_HOME or ~/.local/share
        /// (Linux); under the run home in test runs.
        public static string MemoryPath(string? runHome, SteamLibrary.Machine machine)
        {
            if (runHome != null) return Path.Combine(runHome, "oni-moono", "launch.json");
            if (machine.Windows) return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "oni-moono", "launch.json");
            if (machine.Mac) return Path.Combine(machine.Home, "Library", "Application Support", "oni-moono", "launch.json");
            var data = machine.Env("XDG_DATA_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(machine.Home, ".local", "share");
            return Path.Combine(data, "oni-moono", "launch.json");
        }

        /// The plan for a start: SteamCommand or Direct as the options say, else the standalone
        /// steps above. `choose` picks among several installs (null: give up);
        public static Plan Decide(bool steamCommand, bool gameGiven, SteamLibrary library, SteamClient client, string memoryPath,
            Func<IReadOnlyList<SteamLibrary.GameInstall>, int?> choose, TimeSpan steamTimeout)
        {
            if (steamCommand) return new Plan(Mode.SteamCommand, null, ["launch: from Steam's launch options (-- %command%)"]);
            if (gameGiven) return new Plan(Mode.Direct, null, ["launch: direct (--game)"]);
            var log = new List<string>();
            var installs = library.GameInstalls();
            if (installs.Count == 0)
                return new Plan(Mode.Failed, null, ["launch: standalone: no Oxygen Not Included in any Steam library"],
                    StartText.Text(StartText.NotFound));
            var memory = Memory.Read(memoryPath);
            SteamLibrary.GameInstall install;
            if (installs.Count == 1) install = installs[0];
            else if (installs.FirstOrDefault(i => memory.Game != null && SameDir(i.Dir, memory.Game)) is { } kept)
            {
                install = kept;
                log.Add($"launch: {installs.Count} installs of the game; using the one chosen before");
            }
            else
            {
                int? index = choose(installs);
                if (index is not int n || n < 0 || n >= installs.Count)
                    return new Plan(Mode.Failed, null, [.. log, $"launch: standalone: {installs.Count} installs of the game and none chosen"],
                        StartText.Text(StartText.NoneChosen));
                install = installs[n];
                memory.Game = install.Dir;
                memory.Write(memoryPath);
                log.Add($"launch: {installs.Count} installs of the game; chose {install.Dir} (kept for later starts)");
            }
            log.Add($"launch: standalone: the game at {install.Dir} (Steam library {install.Library})");

            if (install.Manifest is not { Ready: true })
            {
                var state = install.Manifest?.Describe() ?? "it has no appmanifest in its library";
                log.Add($"launch: standalone: the install isn't ready: {state}; opening Steam on the game's page");
                return new Plan(Mode.HandOff, install.Dir, log,
                    StartText.Text(StartText.SteamBusy), GamePage, install.Root);
            }
            if (!client.EnsureRunning(install.Root, steamTimeout))
                return new Plan(Mode.Failed, install.Dir, [.. log, "launch: standalone: Steam isn't running"],
                    StartText.Text(StartText.NoSteam));
            log.Add("started directly, not by Steam: Steam Cloud syncs on the next start from Steam");
            return new Plan(Mode.Standalone, install.Dir, log, null, null, install.Root, SteamAppId: true);
        }

        /// A `--game` start (Direct). A Steam copy of the game (IsSteamCopy) gets SteamAppId=457140,
        /// as a standalone start does, so a shortcut or script started from any folder isn't
        /// bounced to Steam by RestartAppIfNecessary; and Steam is started and waited for when it
        /// isn't running, unless `noSteamStart` gives a reason not to (a test run, a stand-in
        /// steam_api). When Steam doesn't come up, and for any other copy (Epic's: EOS and no
        /// steam_api), the game starts as it is, without SteamAppId.
        public static Plan Direct(string gameDir, bool windows, string? noSteamStart, SteamLibrary library, SteamClient client, TimeSpan steamTimeout)
        {
            if (!IsSteamCopy(gameDir, windows))
                return new Plan(Mode.Direct, gameDir, ["launch: direct (--game): not a Steam copy (no steam_api or steam_appid.txt); SteamAppId not set"]);
            var log = new List<string>();
            if (noSteamStart != null) log.Add($"launch: direct (--game): Steam not started or waited for ({noSteamStart})");
            else
            {
                var root = library.GameInstalls().FirstOrDefault(i => SameDir(i.Dir, gameDir))?.Root ?? (library.Roots() is { Count: > 0 } roots ? roots[0] : null);
                // No Steam (none installed, or one that doesn't come up): the copy starts as it is,
                // without SteamAppId, as every --game start did before it was set. A copy whose
                // steam_api doesn't need Steam keeps working.
                if (!client.EnsureRunning(root, steamTimeout))
                    return new Plan(Mode.Direct, gameDir, [.. log, "launch: direct (--game): Steam isn't running; the game starts as it is, SteamAppId not set"]);
            }
            log.Add($"launch: direct (--game): SteamAppId={SteamLibrary.AppId} set (a Steam copy)");
            return new Plan(Mode.Direct, gameDir, log, SteamAppId: true);
        }

        /// A Steam copy of the game: steam_appid.txt in its folder, or the game's steam_api plugin
        /// (steam_api64.dll in Plugins/x86_64 on Windows, libsteam_api.so under Plugins on Linux,
        /// as GameLayout finds plugins). An Epic copy has neither: its plugins are EOS's.
        public static bool IsSteamCopy(string gameDir, bool windows)
        {
            if (File.Exists(Path.Combine(gameDir, "steam_appid.txt"))) return true;
            var layout = OniMoono.Engine.Platform.GameLayout.Find(gameDir);
            return layout?.Plugin(windows ? "steam_api64" : "steam_api", windows) != null;
        }

        static bool SameDir(string a, string b) =>
            string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

        /// SteamAppId=457140 for the process and the native code in it (the game's
        /// steam_api reads it with getenv, which .NET's own environment doesn't reach on Unix).
        public static void SetAppId()
        {
            Environment.SetEnvironmentVariable("SteamAppId", SteamLibrary.AppId);
            if (!OperatingSystem.IsWindows()) setenv("SteamAppId", SteamLibrary.AppId, 1);
        }

        [DllImport("libc", EntryPoint = "setenv")]
        static extern int setenv(string name, string value, int overwrite);

        /// Asks which install to use: ONI_MOONO_CHOOSE_GAME in test runs; else on Windows a
        /// message box per install, on Linux the terminal when there is one, else a desktop
        /// dialog (DesktopDialog: zenity's list, kdialog's menu); else the first.
        public static int? Choose(IReadOnlyList<SteamLibrary.GameInstall> installs, SteamLibrary.Machine machine, bool test, DesktopDialog? dialog = null)
        {
            if (machine.Env(ChooseVariable) is { Length: > 0 } chosen) return int.TryParse(chosen, out var i) ? i : null;
            if (test) return null;
            if (machine.Windows)
            {
                if (DesktopDialog.Quiet(machine.Env, test)) return 0;
                for (int i = 0; i < installs.Count; i++)
                {
                    int answer = MessageBoxW(IntPtr.Zero, StartText.Text(StartText.ChooseBox, installs.Count, installs[i].Dir), "Moono", 0x3 | 0x20);
                    if (answer == 6) return i;   // Yes
                    if (answer == 2) return null; // Cancel
                }
                return null;
            }
            dialog ??= new DesktopDialog { Env = machine.Env, Mac = machine.Mac };
            if (dialog.InputIsTerminal)
            {
                Console.Error.WriteLine($"Moono found {installs.Count} installs of Oxygen Not Included:");
                for (int i = 0; i < installs.Count; i++) Console.Error.WriteLine($"  {i + 1}. {installs[i].Dir}");
                Console.Error.Write("Which one (kept for later starts)? ");
                return int.TryParse(Console.ReadLine(), out var n) ? n - 1 : null;
            }
            var (asked, index) = dialog.Choose(StartText.Text(StartText.ChooseDialog, installs.Count),
                installs.Select(i => i.Dir).ToList(), test);
            return asked ? index : 0;
        }

        /// A message for the player: stderr, and unless this is a test run (`test`, or
        /// ONI_HOST_NO_DIALOG=1) a message box on Windows, on Linux a desktop dialog when stderr
        /// is not a terminal (DesktopDialog: started from the launcher or a file manager).
        public static void Tell(string message, bool error, bool test, DesktopDialog? dialog = null)
        {
            Console.Error.WriteLine("Moono: " + message);
            if (OperatingSystem.IsWindows())
            {
                if (!DesktopDialog.Quiet(Environment.GetEnvironmentVariable, test)) MessageBoxW(IntPtr.Zero, message, "Moono", error ? 0x10u : 0x40u);
            }
            else (dialog ?? new DesktopDialog()).Tell(message, error, test);
        }

        /// An error that ends the game (the graphics device stopped working mid-game), told as
        /// Tell tells one once the window has left the screen: the game quits when the player
        /// closes it. On Windows the box comes to the front, as the game's window has just gone.
        /// What happened, for the log: "message box", the Linux dialog's tool, or "none: " and why.
        public static string TellBeforeQuit(string message) =>
            TellBeforeQuit(message, OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable,
                m => MessageBoxW(IntPtr.Zero, m, "Moono", 0x10u | 0x10000u | 0x40000u), new DesktopDialog());

        internal static string TellBeforeQuit(string message, bool windows, Func<string, string?> env, Action<string> box, DesktopDialog dialog)
        {
            Console.Error.WriteLine("Moono: " + message);
            if (DesktopDialog.Quiet(env, test: false)) return "none: " + DesktopDialog.NoDialogVariable + "=1";
            if (windows)
            {
                box(message);
                return "message box";
            }
            return dialog.Tell(message, error: true, test: false) ?? "none: stderr is a terminal, or no display or dialog tool";
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
    }
}
