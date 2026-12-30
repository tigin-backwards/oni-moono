#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OniMoono.Host.GameTweaks;
using OniMoono.Host.Sandbox;

namespace OniMoono.Host.Launcher
{
    /// What the launcher reads from Program.Main. `LogFolder`: where Player.log goes (crash
    /// reports and dumps are written beside it). `GameSettings`: the game's data folder in use
    /// (Launch.DataFolder), `DefaultGameSettings` the game's default one.
    internal sealed record LauncherContext(string[] Args, Options Options, string GameDir, string DataDir, string PersistentDataPath, string SettingsPath,
        string SandboxFolder, string GameSettings, string LogFolder, Action<string> Log, string? DefaultGameSettings = null);

    /// The launcher's state, apart from its window: the settings file's rows (as the main menu's
    /// Moono Tweaks screen has them, TweakRowState), written to the same file at each change;
    /// the version and the game's build. Plain .NET (the tests drive it).
    internal sealed partial class LauncherModel
    {
        public LauncherContext C;
        /// The save the game starts into (the Play page's Continue or Load), null for the menu.
        public string? SaveToLoad;
        public PlayerSettings Settings;
        public EffectiveOptions Effective;
        public string? SettingsProblem;
        /// The rows the launcher shows (this system's, the sandbox's apart: its own page).
        public readonly TweakInfo[] Rows;
        /// The tweaks the last game run found unavailable on this game version (unavailable.json,
        /// written by the game), shown grayed out.
        public readonly HashSet<string> Unavailable;
        public readonly string? Tag;
        public readonly string VersionLabel;
        public readonly uint? GameBuild;

        public LauncherModel(LauncherContext c)
        {
            C = c;
            Settings = PlayerSettings.Read(c.SettingsPath, out SettingsProblem);
            Effective = ResolveFile(Settings);
            Rows = GameTweakNames.Rows.Where(r => r.ShownHere && r.Id != GameTweakNames.SandboxRow).ToArray();
            Unavailable = ReadUnavailable(UnavailablePath(c.PersistentDataPath));
            Tag = UpdateCheck.CurrentTag();
            var informational = typeof(LauncherModel).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
            VersionLabel = UpdateCheck.VersionLabel(Tag, informational) ?? "Moono";
            GameBuild = Install.GameBuild.Read(Path.Combine(c.DataDir, "Managed"));
        }

        EffectiveOptions ResolveFile(PlayerSettings file)
        {
            var o = C.Options;
            return EffectiveOptions.Resolve(GameTweakNames.All, GameTweakNames.ChangingBehaviour, o.GameTweaks, o.Splash, o.FrameStats, file, o.LogPaths, o.Gpu,
                o.Renderer, o.Dxgi, GameTweakNames.OffByDefault, commandLineGc: o.Gc, commandLineGcPinning: o.GcPinning, commandLineLargePages: o.LargePages, commandLineStallRepeats: o.StallRepeats, commandLineAutoHdr: o.AutoHdr,
                commandLineSandbox: o.Sandbox, commandLineLauncher: o.Launcher, commandLineAsyncCamera: o.AsyncCamera,
                commandLineSmoothCameraMargin: o.SmoothCameraMargin, costingSpeed: GameTweakNames.CostingSpeed, commandLineMaxFrameRate: o.MaxFrameRate,
                commandLineBackgroundMaxFrameRate: o.BackgroundMaxFrameRate, commandLineBackgroundDrawLess: o.BackgroundDrawLess);
        }

        /// Where the game records the tweaks it found unavailable, for the launcher.
        public static string UnavailablePath(string persistentDataPath) => Path.Combine(persistentDataPath, "oni-moono", "unavailable.json");

        public static HashSet<string> ReadUnavailable(string path)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                if (File.Exists(path) && System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path)) is System.Text.Json.Nodes.JsonArray names)
                    foreach (var n in names)
                        if (n?.GetValue<string>() is { } name) set.Add(name);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or FormatException) { }
            return set;
        }

        /// The sidebar's sections of rows, in the screen's order.
        public IEnumerable<TweakGroup> Groups => GameTweakNames.Groups.Where(g => Rows.Any(r => r.Group == g));

        public IEnumerable<TweakInfo> RowsOf(TweakGroup group) => Rows.Where(r => r.Group == group);

        /// A row as the screen shows it: its value, default, and whether it can't be changed here
        /// (the command line set it, the game can't run it, or the row it requires is off), with
        /// the label that says why.
        public (int Value, int Default, bool Locked, string Why) State(TweakInfo row)
        {
            var state = OwnState(row);
            if (!state.Locked && TweakRowState.NeedsRow(row, r => Rows.Contains(r) ? State(r).Value : 0) is { } needed)
                return (state.Value, state.Default, true, row.RequiresChoice is { } choice
                    ? LauncherText.T("NEEDS_CHOICE", LauncherText.Tweak(TweakStrings.RowKey(needed, "TITLE"), needed.Title),
                        LauncherText.Tweak(TweakStrings.ChoiceKey(needed, choice), TweakStrings.ChoiceEnglish(needed, choice)))
                    : LauncherText.T("NEEDS_ROW", LauncherText.Tweak(TweakStrings.RowKey(needed, "TITLE"), needed.Title)));
            return state;
        }

        (int Value, int Default, bool Locked, string Why) OwnState(TweakInfo row)
        {
            var (value, locked, byDefault) = TweakRowState.Of(row, Effective, Settings);
            if (row.CheckedOnGame && Unavailable.Contains(row.Id)) return (0, byDefault, true, LauncherText.T("NOT_AVAILABLE"));
            if (row.Id == GameTweakNames.LauncherRow)
            {
                // The launcher's own row: the sandbox needs it, the command line may have set it.
                if (SandboxLevel != Sandbox.SandboxLevel.Off) return (1, byDefault, true, LauncherText.T("SANDBOX_NEEDS_IT"));
                if (Effective.LauncherSource == OptionSource.CommandLine) return (value, byDefault, true, LauncherText.T("LAUNCH_OPTION"));
                // On in this window whatever the file says (it shows because --launcher on or the
                // file asked): the file's value, so turning it off here is kept.
                return (Settings.Launcher == true ? 1 : 0, byDefault, false, "");
            }
            if (row.Id == GameTweakNames.AsyncCameraRow && !locked && TweakRowState.AsyncCameraBlocked(Effective, null))
                return (0, byDefault, true, Effective.Renderer is OniMoono.Desktop.Renderers.OpenGl or OniMoono.Desktop.Renderers.D3d11
                    ? LauncherText.T("NEEDS_VULKAN") : LauncherText.T("NEEDS_DXGI"));
            return (value, byDefault, locked, locked ? LauncherText.T("LAUNCH_OPTION") : "");
        }

        public bool Changed(TweakInfo row) => State(row) is var s && !s.Locked && s.Value != s.Default;

        /// Sets rows and writes the file; why it could not, or null.
        public string? Set(IReadOnlyList<(TweakInfo Row, int Value)> changes)
        {
            var next = SettingsEdit.Apply(Settings, GameTweakNames.Rows, changes.Select(c => c.Row.Id).ToArray(), changes.Select(c => c.Value).ToArray(),
                EffectiveOptions.DefaultSandbox, sandboxFromCommandLine: true);
            try
            {
                next.Write(C.SettingsPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                C.Log($"launcher: could not write {C.SettingsPath}: {e.Message}");
                return e.Message;
            }
            Settings = next;
            Effective = ResolveFile(next);
            C.Log($"launcher: saved {C.SettingsPath}: {next.ToJson(indented: false)}");
            return null;
        }

        public string? Set(TweakInfo row, int value) => Set([(row, value)]);

    }
}
