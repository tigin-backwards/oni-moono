#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OniMoono.Host
{
    /// Where an option's effective value came from.
    internal enum OptionSource { Default, SettingsFile, CommandLine }

    /// The player's own settings file, written by the main menu's Moono Tweaks screen:
    /// `<persistent data path>/oni-moono/settings.json`, beside the game's own data in the player's
    /// per-user folder (a test run's run home has its own, so it never reads the user's; updating
    /// the player never touches it). It records only the choices that differ from the built-in
    /// defaults, so a default that changes in an update (a new tweak among them) reaches every user
    /// who has not chosen otherwise:
    ///
    ///     { "gameTweaks": { "brain-rate": true, "fast-jobs": false }, "splash": "moo", "frameStats": true, "logPaths": "full", "gpu": "discrete", "renderer": "opengl",
    ///       "dxgi": false, "stallRepeats": false, "updateCheck": false, "modSafeMode": false, "gc": "low-memory",
    ///       "gcPinning": "off", "maxFrameRate": 120, "backgroundMaxFrameRate": 30, "backgroundDrawLess": true, "autoHdr": "on", "darkTitleBar": false, "sandbox": "strict", "modUpdates": "manual",
    ///       "pausedMods": ["1234567890"] }
    ///
    /// Tweaks no longer known (one removed in an update) are ignored and kept.
    [RunsRarely("at start-up")]
    internal sealed class PlayerSettings
    {
        /// The tweaks chosen on or off, by name; a tweak not named has its default.
        public readonly SortedDictionary<string, bool> GameTweaks = new(StringComparer.Ordinal);
        /// "moo" or "none"; null when not chosen.
        public string? Splash;
        public bool? FrameStats;
        /// "hidden" or "full"; null when not chosen.
        public string? LogPaths;
        /// "default", "discrete" or "integrated" (GpuChoice); null when not chosen.
        public string? Gpu;
        /// "auto", "vulkan" or "opengl" (OniMoono.Desktop.Renderers); null when not chosen.
        public string? Renderer;
        /// The most frames a second (EffectiveOptions.IsFrameRateLimit); null when not chosen: no limit.
        public int? MaxFrameRate;
        /// The same while another window has the focus (EffectiveOptions.IsBackgroundFrameRateLimit).
        public int? BackgroundMaxFrameRate;
        /// Windows: presenting through DXGI (OniMoono.Desktop.Gl.DxgiTarget); null when not chosen.
        public bool? Dxgi;
        /// Windows, DXGI: repeats of the last picture while no frame comes
        /// (OniMoono.Desktop.Gl.StallRepeats); null when not chosen.
        public bool? StallRepeats;
        /// The async camera (AsyncCamera); null when not chosen.
        public bool? AsyncCamera;
        /// The smooth camera's margin, "off", "normal" or "wide" (AsyncCamera.LeadScale); null when not chosen.
        public string? SmoothCameraMargin;
        /// The main menu's update check (UpdateCheck); null when not chosen.
        public bool? UpdateCheck;
        /// The game's mod safe mode (OniMoono.GameTweaks.NoModSafeMode when off); null when not chosen.
        public bool? ModSafeMode;
        /// Windows: the game window's title bar dark (OniMoono.Desktop.Win32TitleBar); null when not chosen.
        public bool? DarkTitleBar;
        /// A few frames a second drawn in the background (BackgroundDrawing); null when not chosen.
        public bool? BackgroundDrawLess;
        /// "fast" or "low-memory" (GcMode); null when not chosen. OniMoono.exe reads it too.
        public string? Gc;
        /// "on", "auto" or "off" (GcMode.PinningChoices); null when not chosen. OniMoono.exe reads it too.
        public string? GcPinning;
        /// Linux: the colony's memory on 2 MB pages (LargePages); null when not chosen.
        public bool? LargePages;
        /// Windows: "follow", "on" or "off" (AutoHdr); null when not chosen.
        public string? AutoHdr;
        /// Windows: the sandbox's level the game asks for, "off", "relaxed", "standard" or
        /// "strict" (Sandbox.SandboxStart: the launcher's policy decides, and clears the request
        /// once it answered it); null when not asked. A file from before the levels has true
        /// (read as strict, what that was) or false (off).
        public string? Sandbox;
        /// The Moono launcher before the game (Launcher.LauncherStart); null when not chosen.
        public bool? Launcher;
        /// The launcher's Update before Play (its Mods page): mods with updates are updated before
        /// the game starts; null when not chosen (off: opt-in).
        public bool? UpdateModsBeforePlay;
        /// The launcher's Updates (its Mods page, ModHolds): "before-play" or "manual"; null for
        /// In game, the original game's own updating, unless the older UpdateModsBeforePlay is
        /// true (read as Before Play: ModHolds.ModeOf).
        public string? ModUpdates;
        /// The Workshop mods whose updates the player paused (ModHolds), by Workshop ID.
        public readonly SortedSet<ulong> PausedMods = new();
        /// The launcher's "Download through" (System): a mirror's prefix for GitHub downloads of
        /// local mods (docs/LAUNCHER.md, "Mirrors"); null when not set.
        public string? GitHubMirror;

        public static string PathIn(string persistentDataPath) => Path.Combine(persistentDataPath, "oni-moono", "settings.json");
        /// Where players from before the Moono name (oni-brutal) kept the file.
        public static string OldPathIn(string persistentDataPath) => Path.Combine(persistentDataPath, "oni-brutal", "settings.json");

        /// The file from before the Moono name, copied to its place once: when there is no file
        /// at PathIn and there is one at OldPathIn (left where it was, for an older release).
        /// Returns the old file's path when it was copied, else null; a copy that fails leaves
        /// the reason in `problem` (and defaults then apply, as without a file).
        public static string? MigrateIn(string persistentDataPath, out string? problem)
        {
            problem = null;
            string path = PathIn(persistentDataPath), old = OldPathIn(persistentDataPath);
            if (File.Exists(path) || !File.Exists(old)) return null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Copy(old, path);
                return old;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                problem = e.Message;
                return null;
            }
        }

        /// The file at `path`: empty when there is none. A file that cannot be read or parsed counts
        /// as empty too, with the reason in `problem` (it is not overwritten until the screen saves).
        public static PlayerSettings Read(string path, out string? problem)
        {
            problem = null;
            var settings = new PlayerSettings();
            if (!File.Exists(path)) return settings;
            try
            {
                return Parse(File.ReadAllText(path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
            {
                problem = e.Message;
                return settings;
            }
        }

        public static PlayerSettings Parse(string json)
        {
            var settings = new PlayerSettings();
            var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                       ?? throw new FormatException("the settings file is not a JSON object");
            if (root["gameTweaks"] is JsonObject tweaks)
                foreach (var (name, value) in tweaks)
                    settings.GameTweaks[name] = value?.GetValue<bool>() ?? throw new FormatException($"gameTweaks.{name} is null");
            if (root["splash"] is JsonNode splash)
            {
                var value = splash.GetValue<string>();
                settings.Splash = IsSplash(value) ? value : throw new FormatException($"splash \"{value}\" is not one of: moo, none");
            }
            if (root["frameStats"] is JsonNode frameStats) settings.FrameStats = frameStats.GetValue<bool>();
            if (root["logPaths"] is JsonNode logPaths)
            {
                var value = logPaths.GetValue<string>();
                settings.LogPaths = IsLogPaths(value) ? value : throw new FormatException($"logPaths \"{value}\" is not one of: hidden, full");
            }
            if (root["gpu"] is JsonNode gpu)
            {
                var value = gpu.GetValue<string>();
                settings.Gpu = GpuChoice.IsChoice(value) ? value : throw new FormatException($"gpu \"{value}\" is not one of: {string.Join(", ", GpuChoice.Choices)}");
            }
            if (root["renderer"] is JsonNode renderer)
            {
                var value = renderer.GetValue<string>();
                settings.Renderer = OniMoono.Desktop.Renderers.IsSettingsChoice(value) ? value
                    : throw new FormatException($"renderer \"{value}\" is not one of: {string.Join(", ", OniMoono.Desktop.Renderers.SettingsChoices)}");
            }
            if (root["maxFrameRate"] is JsonNode maxFrameRate)
            {
                int value = maxFrameRate.GetValue<int>();
                settings.MaxFrameRate = EffectiveOptions.IsFrameRateLimit(value) ? value
                    : throw new FormatException($"maxFrameRate {value} is not from {EffectiveOptions.MinFrameRateLimit} to {EffectiveOptions.MaxFrameRateLimit}");
            }
            if (root["backgroundMaxFrameRate"] is JsonNode backgroundMaxFrameRate)
            {
                int value = backgroundMaxFrameRate.GetValue<int>();
                settings.BackgroundMaxFrameRate = EffectiveOptions.IsBackgroundFrameRateLimit(value) ? value
                    : throw new FormatException($"backgroundMaxFrameRate {value} is not from {EffectiveOptions.MinBackgroundFrameRateLimit} to {EffectiveOptions.MaxFrameRateLimit}");
            }
            if (root["backgroundDrawLess"] is JsonNode backgroundDrawLess) settings.BackgroundDrawLess = backgroundDrawLess.GetValue<bool>();
            if (root["dxgi"] is JsonNode dxgi) settings.Dxgi = dxgi.GetValue<bool>();
            if (root["smoothCamera"] is JsonNode asyncCamera) settings.AsyncCamera = asyncCamera.GetValue<bool>();
            if (root["smoothCameraMargin"] is JsonNode margin)
            {
                var value = margin.GetValue<string>();
                settings.SmoothCameraMargin = EffectiveOptions.IsSmoothCameraMargin(value) ? value
                    : throw new FormatException($"smoothCameraMargin \"{value}\" is not one of: {string.Join(", ", EffectiveOptions.SmoothCameraMargins)}");
            }
            if (root["stallRepeats"] is JsonNode stallRepeats) settings.StallRepeats = stallRepeats.GetValue<bool>();
            if (root["updateCheck"] is JsonNode updateCheck) settings.UpdateCheck = updateCheck.GetValue<bool>();
            // v2026.12.23.01 had it as the tweak no-mod-safe-mode.
            if (settings.GameTweaks.Remove("no-mod-safe-mode", out var always) && always) settings.ModSafeMode = false;
            if (root["modSafeMode"] is JsonNode modSafeMode) settings.ModSafeMode = modSafeMode.GetValue<bool>();
            if (root["darkTitleBar"] is JsonNode darkTitleBar) settings.DarkTitleBar = darkTitleBar.GetValue<bool>();
            if (root["gc"] is JsonNode gc)
            {
                var value = gc.GetValue<string>();
                settings.Gc = GcMode.IsChoice(value) ? value : throw new FormatException($"gc \"{value}\" is not one of: {string.Join(", ", GcMode.Choices)}");
            }
            if (root["largePages"] is JsonNode largePages) settings.LargePages = largePages.GetValue<bool>();
            if (root["gcPinning"] is JsonNode gcPinning)
            {
                var value = gcPinning.GetValue<string>();
                settings.GcPinning = GcMode.IsPinningChoice(value) ? value
                    : throw new FormatException($"gcPinning \"{value}\" is not one of: {string.Join(", ", GcMode.PinningChoices)}");
            }
            if (root["autoHdr"] is JsonNode autoHdr)
            {
                var value = autoHdr.GetValue<string>();
                settings.AutoHdr = OniMoono.Host.AutoHdr.IsChoice(value) ? value
                    : throw new FormatException($"autoHdr \"{value}\" is not one of: {string.Join(", ", OniMoono.Host.AutoHdr.Choices)}");
            }
            if (root["sandbox"] is JsonNode sandbox)
            {
                if (sandbox.GetValueKind() is JsonValueKind.True or JsonValueKind.False) settings.Sandbox = sandbox.GetValue<bool>() ? OniMoono.Host.Sandbox.SandboxLevels.Strict : OniMoono.Host.Sandbox.SandboxLevels.Off;
                else
                {
                    var value = sandbox.GetValue<string>();
                    settings.Sandbox = OniMoono.Host.Sandbox.SandboxLevels.IsName(value) ? value
                        : throw new FormatException($"sandbox \"{value}\" is not one of: {string.Join(", ", OniMoono.Host.Sandbox.SandboxLevels.Names)}");
                }
            }
            if (root["launcher"] is JsonNode launcher) settings.Launcher = launcher.GetValue<bool>();
            if (root["updateModsBeforePlay"] is JsonNode updateMods) settings.UpdateModsBeforePlay = updateMods.GetValue<bool>();
            if (root["modUpdates"] is JsonNode modUpdates)
            {
                var value = modUpdates.GetValue<string>();
                settings.ModUpdates = ModHolds.IsName(value) ? value
                    : throw new FormatException($"modUpdates \"{value}\" is not one of: {string.Join(", ", ModHolds.Names)}");
            }
            if (root["pausedMods"] is JsonArray paused)
                foreach (var id in paused)
                    if (id != null && ulong.TryParse(id.GetValueKind() == JsonValueKind.String ? id.GetValue<string>() : id.ToJsonString(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var item) && item != 0)
                        settings.PausedMods.Add(item);
            if (root["githubMirror"] is JsonNode mirror && mirror.GetValue<string>() is { Length: > 0 } prefix) settings.GitHubMirror = prefix;
            return settings;
        }

        /// The file's text (indented); `indented: false` gives one line, for the log.
        public string ToJson(bool indented = true)
        {
            var root = new JsonObject();
            if (GameTweaks.Count > 0)
            {
                var tweaks = new JsonObject();
                foreach (var (name, on) in GameTweaks) tweaks[name] = on;
                root["gameTweaks"] = tweaks;
            }
            if (Splash != null) root["splash"] = Splash;
            if (FrameStats != null) root["frameStats"] = FrameStats;
            if (LogPaths != null) root["logPaths"] = LogPaths;
            if (Gpu != null) root["gpu"] = Gpu;
            if (Renderer != null) root["renderer"] = Renderer;
            if (MaxFrameRate != null) root["maxFrameRate"] = MaxFrameRate;
            if (BackgroundMaxFrameRate != null) root["backgroundMaxFrameRate"] = BackgroundMaxFrameRate;
            if (BackgroundDrawLess != null) root["backgroundDrawLess"] = BackgroundDrawLess;
            if (Dxgi != null) root["dxgi"] = Dxgi;
            if (AsyncCamera != null) root["smoothCamera"] = AsyncCamera;
            if (SmoothCameraMargin != null) root["smoothCameraMargin"] = SmoothCameraMargin;
            if (StallRepeats != null) root["stallRepeats"] = StallRepeats;
            if (UpdateCheck != null) root["updateCheck"] = UpdateCheck;
            if (ModSafeMode != null) root["modSafeMode"] = ModSafeMode;
            if (DarkTitleBar != null) root["darkTitleBar"] = DarkTitleBar;
            if (Gc != null) root["gc"] = Gc;
            if (GcPinning != null) root["gcPinning"] = GcPinning;
            if (LargePages != null) root["largePages"] = LargePages;
            if (AutoHdr != null) root["autoHdr"] = AutoHdr;
            if (Sandbox != null) root["sandbox"] = Sandbox;
            if (Launcher != null) root["launcher"] = Launcher;
            if (UpdateModsBeforePlay != null) root["updateModsBeforePlay"] = UpdateModsBeforePlay;
            if (ModUpdates != null) root["modUpdates"] = ModUpdates;
            if (PausedMods.Count > 0) root["pausedMods"] = new JsonArray(PausedMods.Select(id => (JsonNode)id.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray());
            if (GitHubMirror != null) root["githubMirror"] = GitHubMirror;
            return indented ? root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n" : root.ToJsonString();
        }

        /// Writes the file whole: to a temporary file beside it, then moved over it, so a crash
        /// mid-write leaves the previous file. The temporary file is made new, never opened
        /// through what is at its path (the sandbox's launcher writes this file in the game's
        /// folder, where a mod could have put a link there).
        public void Write(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            File.Delete(temporary);
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                var bytes = new UTF8Encoding(false).GetBytes(ToJson());
                file.Write(bytes);
            }
            File.Move(temporary, path, overwrite: true);
        }

        public static bool IsSplash(string value) => value is "moo" or "none";
        public static bool IsLogPaths(string value) => value is "hidden" or "full";
    }

    /// The options the Moono Tweaks screen sets, as this run has them: built-in defaults, then the
    /// settings file, then the command line. A command line naming any game tweak
    /// (`--game-tweak NAME|-NAME|all|exact|none`, repeatable) sets the whole set of tweaks for the
    /// run, as before the settings file existed; `--splash`, `--frame-stats`, `--log-paths`,
    /// `--gpu`, `--dxgi`, `--stall-repeats`, `--gc`, `--gc-pinning` and `--auto-hdr` set theirs.
    internal sealed class EffectiveOptions
    {
        public readonly IReadOnlyList<string> AllTweaks;
        public readonly Dictionary<string, (bool On, OptionSource Source)> Tweaks = new(StringComparer.Ordinal);
        /// The splash without a settings file or command line saying otherwise: the Gassy Moos.
        public const string DefaultSplash = "moo";
        public string Splash = DefaultSplash;
        public OptionSource SplashSource;
        public bool FrameStats;
        public OptionSource FrameStatsSource;
        /// Personal paths in Player.log and the console: "hidden" (LogScrubber) unless chosen
        /// otherwise, or "full".
        public const string DefaultLogPaths = "hidden";
        public string LogPaths = DefaultLogPaths;
        public OptionSource LogPathsSource;
        public bool HideLogPaths => LogPaths == "hidden";
        /// The GPU choice (GpuChoice) without a settings file or command line saying otherwise:
        /// what the original does.
        public const string DefaultGpu = GpuChoice.Default;
        public string Gpu = DefaultGpu;
        public OptionSource GpuSource;
        /// The renderer without a settings file or command line saying otherwise: Vulkan where
        /// it starts, else OpenGL.
        public const string DefaultRenderer = OniMoono.Desktop.Renderers.Auto;
        public string Renderer = DefaultRenderer;
        public OptionSource RendererSource;
        /// The most frames a second (Player.Throttle), beside vsync; 0, none. The settings take
        /// the range below: a lower one would leave the menus hard to use, and the setting with
        /// them. The command line takes any.
        public const int MinFrameRateLimit = 30, MaxFrameRateLimit = 999;
        public static bool IsFrameRateLimit(int value) => value is >= MinFrameRateLimit and <= MaxFrameRateLimit;
        public int MaxFrameRate;
        public OptionSource MaxFrameRateSource;

        /// The same while another window has the focus; 0, none of its own. Its lowest is lower,
        /// as nobody uses the menus then: at 15 a frame at speed 3 is 0.2 s of game time, the
        /// most Game.SimEveryTick takes from one, so the colony keeps its pace.
        public const int MinBackgroundFrameRateLimit = 15;
        public static bool IsBackgroundFrameRateLimit(int value) => value is >= MinBackgroundFrameRateLimit and <= MaxFrameRateLimit;
        public int BackgroundMaxFrameRate;
        public OptionSource BackgroundMaxFrameRateSource;

        /// A few frames a second drawn while another window has the focus (BackgroundDrawing).
        public const bool DefaultBackgroundDrawLess = false;
        public bool BackgroundDrawLess = DefaultBackgroundDrawLess;
        public OptionSource BackgroundDrawLessSource;

        /// The limit a frame has: the lower of the two in the background, 0 for none.
        public static int FrameRateLimit(int limit, int background, bool inBackground) =>
            !inBackground || background <= 0 ? limit : limit <= 0 ? background : Math.Min(limit, background);
        /// Windows: present through DXGI (on unless chosen otherwise; it falls back to OpenGL's
        /// presentation by itself when it can't start).
        public const bool DefaultDxgi = true;
        public bool Dxgi = DefaultDxgi;
        public OptionSource DxgiSource;
        /// The async camera (docs/tweaks/smooth-camera.md; off unless chosen).
        public const bool DefaultAsyncCamera = false;
        public bool AsyncCamera = DefaultAsyncCamera;
        public OptionSource AsyncCameraSource;
        /// The smooth camera's margin (AsyncCamera.LeadScale): off unless chosen.
        public static readonly string[] SmoothCameraMargins = ["off", "normal", "wide"];
        public static bool IsSmoothCameraMargin(string? value) => value is "off" or "normal" or "wide";
        public const string DefaultSmoothCameraMargin = "normal";
        public string SmoothCameraMargin = DefaultSmoothCameraMargin;
        public OptionSource SmoothCameraMarginSource;
        /// Windows, DXGI: the last picture again while no frame comes (on unless chosen otherwise).
        public const bool DefaultStallRepeats = true;
        public bool StallRepeats = DefaultStallRepeats;
        public OptionSource StallRepeatsSource;
        /// The main menu's update check (on unless chosen otherwise; no launch option).
        public const bool DefaultUpdateCheck = true;
        public bool UpdateCheck = DefaultUpdateCheck;
        public OptionSource UpdateCheckSource;
        public const bool DefaultModSafeMode = true;
        public bool ModSafeMode = DefaultModSafeMode;
        public OptionSource ModSafeModeSource;
        public const bool DefaultDarkTitleBar = true;
        public bool DarkTitleBar = DefaultDarkTitleBar;
        public OptionSource DarkTitleBarSource;
        /// The garbage collection (GcMode) without a settings file or command line saying
        /// otherwise: fast (Server GC with DATAS).
        public const string DefaultGc = GcMode.Default;
        public string Gc = DefaultGc;
        public OptionSource GcSource;
        /// Server GC's threads pinned to processors (GcMode.PinningChoices) without a settings
        /// file or command line saying otherwise: auto, pinned except on a hybrid CPU.
        public const string DefaultGcPinning = GcMode.DefaultPinning;
        public string GcPinning = DefaultGcPinning;
        public OptionSource GcPinningSource;
        /// Linux: the colony's memory on 2 MB pages (off unless chosen otherwise).
        public const bool DefaultLargePages = false;
        public bool LargePages = DefaultLargePages;
        public OptionSource LargePagesSource;
        /// Windows: Auto HDR on the executable (AutoHdr) without a settings file or command line
        /// saying otherwise: as Windows' own switch.
        public const string DefaultAutoHdr = OniMoono.Host.AutoHdr.Default;
        public string AutoHdr = DefaultAutoHdr;
        public OptionSource AutoHdrSource;
        /// Windows: the sandbox's level (Sandbox.SandboxLevels): the command line's `--sandbox`,
        /// else in the sandbox the level it runs at (Program sets it from the launcher's
        /// hand-over), else a request the settings file holds; off by default.
        public const string DefaultSandbox = OniMoono.Host.Sandbox.SandboxLevels.Off;
        public string Sandbox = DefaultSandbox;
        public OptionSource SandboxSource;
        /// The Moono launcher before the game (off unless chosen; `--launcher on|off` for one start).
        public const bool DefaultLauncher = false;
        public bool Launcher = DefaultLauncher;
        public OptionSource LauncherSource;
        /// The command line's `--game-tweak` values, in order (empty when it names none).
        public readonly IReadOnlyList<string> CommandLineTweaks;
        /// Names in the settings file that are not tweaks of this player.
        public readonly List<string> UnknownTweaks = new();

        EffectiveOptions(IReadOnlyList<string> all, IReadOnlyList<string> commandLineTweaks)
        {
            AllTweaks = all;
            CommandLineTweaks = commandLineTweaks;
        }

        /// A tweak's built-in default: on unless it is one of `offByDefault` (GameTweakNames.OffByDefault:
        /// those that change what the game does, but the few on by default all the same).
        [RunsRarely("at start-up")]
        public static bool DefaultOn(string name, IReadOnlyCollection<string> offByDefault) => !offByDefault.Contains(name);

        /// A tweak as the command line's `--game-tweak` values have it: on when named, or by
        /// `performance` or `all` unless it costs speed, or by `exact` unless it changes behavior
        /// or costs speed; `-NAME` leaves it out of any of them;
        /// `none` turns on nothing (alone, it asks for the game without tweaks).
        [RunsRarely("at start-up")]
        public static bool OnByCommandLine(IReadOnlyCollection<string> values, string name, IReadOnlyCollection<string> changing, IReadOnlyCollection<string>? costingSpeed = null)
            => !values.Contains("-" + name) && (values.Contains(name)
                || costingSpeed?.Contains(name) != true && (values.Contains("performance") || values.Contains("all") || values.Contains("exact") && !changing.Contains(name)));

        /// `changing`: the tweaks `exact` leaves out; `offByDefault`: those off without a choice
        /// (null: `changing`); `costingSpeed`: those `performance`, `all` and `exact` leave out.
        [RunsRarely("at start-up")]
        public static EffectiveOptions Resolve(IReadOnlyList<string> allTweaks, IReadOnlyCollection<string> changing,
            IReadOnlyList<string> commandLineTweaks, string? commandLineSplash, bool commandLineFrameStats, PlayerSettings file,
            string? commandLineLogPaths = null, string? commandLineGpu = null, string? commandLineRenderer = null, bool? commandLineDxgi = null,
            IReadOnlyCollection<string>? offByDefault = null, string? commandLineGc = null, bool? commandLineStallRepeats = null,
            string? commandLineAutoHdr = null, string? commandLineSandbox = null, bool? commandLineLauncher = null, bool? commandLineAsyncCamera = null,
            string? commandLineSmoothCameraMargin = null, string? commandLineGcPinning = null, bool? commandLineLargePages = null, IReadOnlyCollection<string>? costingSpeed = null,
            int? commandLineMaxFrameRate = null, int? commandLineBackgroundMaxFrameRate = null, bool? commandLineBackgroundDrawLess = null)
        {
            var options = new EffectiveOptions(allTweaks, commandLineTweaks);
            foreach (var name in allTweaks)
            {
                if (commandLineTweaks.Count > 0) options.Tweaks[name] = (OnByCommandLine(commandLineTweaks, name, changing, costingSpeed), OptionSource.CommandLine);
                else if (file.GameTweaks.TryGetValue(name, out bool on)) options.Tweaks[name] = (on, OptionSource.SettingsFile);
                else options.Tweaks[name] = (DefaultOn(name, offByDefault ?? changing), OptionSource.Default);
            }
            foreach (var name in file.GameTweaks.Keys)
                if (!allTweaks.Contains(name)) options.UnknownTweaks.Add(name);
            if (commandLineSplash != null) (options.Splash, options.SplashSource) = (commandLineSplash, OptionSource.CommandLine);
            else if (file.Splash != null) (options.Splash, options.SplashSource) = (file.Splash, OptionSource.SettingsFile);
            if (commandLineFrameStats) (options.FrameStats, options.FrameStatsSource) = (true, OptionSource.CommandLine);
            else if (file.FrameStats != null) (options.FrameStats, options.FrameStatsSource) = (file.FrameStats.Value, OptionSource.SettingsFile);
            if (commandLineLogPaths != null) (options.LogPaths, options.LogPathsSource) = (commandLineLogPaths, OptionSource.CommandLine);
            else if (file.LogPaths != null) (options.LogPaths, options.LogPathsSource) = (file.LogPaths, OptionSource.SettingsFile);
            if (commandLineGpu != null) (options.Gpu, options.GpuSource) = (commandLineGpu, OptionSource.CommandLine);
            else if (file.Gpu != null) (options.Gpu, options.GpuSource) = (file.Gpu, OptionSource.SettingsFile);
            if (commandLineRenderer != null) (options.Renderer, options.RendererSource) = (commandLineRenderer, OptionSource.CommandLine);
            else if (file.Renderer != null) (options.Renderer, options.RendererSource) = (file.Renderer, OptionSource.SettingsFile);
            if (commandLineMaxFrameRate != null) (options.MaxFrameRate, options.MaxFrameRateSource) = (Math.Max(0, commandLineMaxFrameRate.Value), OptionSource.CommandLine);
            else if (file.MaxFrameRate != null) (options.MaxFrameRate, options.MaxFrameRateSource) = (file.MaxFrameRate.Value, OptionSource.SettingsFile);
            if (commandLineBackgroundMaxFrameRate != null) (options.BackgroundMaxFrameRate, options.BackgroundMaxFrameRateSource) = (Math.Max(0, commandLineBackgroundMaxFrameRate.Value), OptionSource.CommandLine);
            else if (file.BackgroundMaxFrameRate != null) (options.BackgroundMaxFrameRate, options.BackgroundMaxFrameRateSource) = (file.BackgroundMaxFrameRate.Value, OptionSource.SettingsFile);
            if (commandLineBackgroundDrawLess != null) (options.BackgroundDrawLess, options.BackgroundDrawLessSource) = (commandLineBackgroundDrawLess.Value, OptionSource.CommandLine);
            else if (file.BackgroundDrawLess != null) (options.BackgroundDrawLess, options.BackgroundDrawLessSource) = (file.BackgroundDrawLess.Value, OptionSource.SettingsFile);
            if (commandLineDxgi != null) (options.Dxgi, options.DxgiSource) = (commandLineDxgi.Value, OptionSource.CommandLine);
            else if (file.Dxgi != null) (options.Dxgi, options.DxgiSource) = (file.Dxgi.Value, OptionSource.SettingsFile);
            if (commandLineAsyncCamera != null) (options.AsyncCamera, options.AsyncCameraSource) = (commandLineAsyncCamera.Value, OptionSource.CommandLine);
            else if (file.AsyncCamera != null) (options.AsyncCamera, options.AsyncCameraSource) = (file.AsyncCamera.Value, OptionSource.SettingsFile);
            if (commandLineSmoothCameraMargin != null) (options.SmoothCameraMargin, options.SmoothCameraMarginSource) = (commandLineSmoothCameraMargin, OptionSource.CommandLine);
            else if (file.SmoothCameraMargin != null) (options.SmoothCameraMargin, options.SmoothCameraMarginSource) = (file.SmoothCameraMargin, OptionSource.SettingsFile);
            if (commandLineStallRepeats != null) (options.StallRepeats, options.StallRepeatsSource) = (commandLineStallRepeats.Value, OptionSource.CommandLine);
            else if (file.StallRepeats != null) (options.StallRepeats, options.StallRepeatsSource) = (file.StallRepeats.Value, OptionSource.SettingsFile);
            if (file.UpdateCheck != null) (options.UpdateCheck, options.UpdateCheckSource) = (file.UpdateCheck.Value, OptionSource.SettingsFile);
            if (file.ModSafeMode != null) (options.ModSafeMode, options.ModSafeModeSource) = (file.ModSafeMode.Value, OptionSource.SettingsFile);
            if (file.DarkTitleBar != null) (options.DarkTitleBar, options.DarkTitleBarSource) = (file.DarkTitleBar.Value, OptionSource.SettingsFile);
            if (commandLineGc != null) (options.Gc, options.GcSource) = (commandLineGc, OptionSource.CommandLine);
            else if (file.Gc != null) (options.Gc, options.GcSource) = (file.Gc, OptionSource.SettingsFile);
            if (commandLineGcPinning != null) (options.GcPinning, options.GcPinningSource) = (commandLineGcPinning, OptionSource.CommandLine);
            else if (file.GcPinning != null) (options.GcPinning, options.GcPinningSource) = (file.GcPinning, OptionSource.SettingsFile);
            if (commandLineLargePages != null) (options.LargePages, options.LargePagesSource) = (commandLineLargePages.Value, OptionSource.CommandLine);
            else if (file.LargePages != null) (options.LargePages, options.LargePagesSource) = (file.LargePages.Value, OptionSource.SettingsFile);
            if (commandLineAutoHdr != null) (options.AutoHdr, options.AutoHdrSource) = (commandLineAutoHdr, OptionSource.CommandLine);
            else if (file.AutoHdr != null) (options.AutoHdr, options.AutoHdrSource) = (file.AutoHdr, OptionSource.SettingsFile);
            if (commandLineSandbox != null) (options.Sandbox, options.SandboxSource) = (commandLineSandbox, OptionSource.CommandLine);
            else if (file.Sandbox != null) (options.Sandbox, options.SandboxSource) = (file.Sandbox, OptionSource.SettingsFile);
            if (commandLineLauncher != null) (options.Launcher, options.LauncherSource) = (commandLineLauncher.Value, OptionSource.CommandLine);
            else if (file.Launcher != null) (options.Launcher, options.LauncherSource) = (file.Launcher.Value, OptionSource.SettingsFile);
            return options;
        }

        [RunsRarely("at start-up")]
        public IEnumerable<string> EnabledTweaks => AllTweaks.Where(n => Tweaks[n].On);

        /// The file with the screen's choices applied: each choice that equals its default is
        /// dropped from the file, any other recorded; options not chosen (those the command line
        /// set, shown but not changeable) keep what the file had.
        [RunsRarely("at start-up")]
        public static PlayerSettings Apply(PlayerSettings file, IReadOnlyCollection<string> offByDefault,
            IReadOnlyDictionary<string, bool> tweaks, bool? splashMoo, bool? frameStats, bool? hideLogPaths = null, string? gpu = null, string? renderer = null,
            bool? dxgi = null, bool? updateCheck = null, string? gc = null, bool? stallRepeats = null, string? autoHdr = null, string? sandbox = null,
            string runningSandbox = DefaultSandbox, bool? launcher = null, bool? asyncCamera = null, string? smoothCameraMargin = null, string? gcPinning = null,
            bool? largePages = null, bool? modSafeMode = null, bool? darkTitleBar = null, int? maxFrameRate = null, int? backgroundMaxFrameRate = null, bool? backgroundDrawLess = null)
        {
            var result = new PlayerSettings
            {
                Splash = file.Splash, FrameStats = file.FrameStats, LogPaths = file.LogPaths, Gpu = file.Gpu, Renderer = file.Renderer, MaxFrameRate = file.MaxFrameRate, BackgroundMaxFrameRate = file.BackgroundMaxFrameRate, BackgroundDrawLess = file.BackgroundDrawLess, Dxgi = file.Dxgi,
                AsyncCamera = file.AsyncCamera, SmoothCameraMargin = file.SmoothCameraMargin, StallRepeats = file.StallRepeats, UpdateCheck = file.UpdateCheck, ModSafeMode = file.ModSafeMode, DarkTitleBar = file.DarkTitleBar, Gc = file.Gc, GcPinning = file.GcPinning, LargePages = file.LargePages, AutoHdr = file.AutoHdr,
                Sandbox = file.Sandbox, Launcher = file.Launcher, UpdateModsBeforePlay = file.UpdateModsBeforePlay,
                GitHubMirror = file.GitHubMirror, ModUpdates = file.ModUpdates,
            };
            result.PausedMods.UnionWith(file.PausedMods);
            foreach (var (name, on) in file.GameTweaks) result.GameTweaks[name] = on;
            foreach (var (name, on) in tweaks)
            {
                if (on == DefaultOn(name, offByDefault)) result.GameTweaks.Remove(name);
                else result.GameTweaks[name] = on;
            }
            if (splashMoo != null) result.Splash = (splashMoo.Value ? "moo" : "none") is var splash && splash == DefaultSplash ? null : splash;
            if (frameStats != null) result.FrameStats = frameStats.Value ? true : null;
            if (hideLogPaths != null) result.LogPaths = (hideLogPaths.Value ? "hidden" : "full") is var logPaths && logPaths == DefaultLogPaths ? null : logPaths;
            if (gpu != null) result.Gpu = gpu == DefaultGpu ? null : gpu;
            if (renderer != null) result.Renderer = renderer == DefaultRenderer ? null : renderer;
            if (maxFrameRate != null) result.MaxFrameRate = maxFrameRate == 0 ? null : maxFrameRate;
            if (backgroundMaxFrameRate != null) result.BackgroundMaxFrameRate = backgroundMaxFrameRate == 0 ? null : backgroundMaxFrameRate;
            if (backgroundDrawLess != null) result.BackgroundDrawLess = backgroundDrawLess == DefaultBackgroundDrawLess ? null : backgroundDrawLess;
            if (dxgi != null) result.Dxgi = dxgi == DefaultDxgi ? null : dxgi;
            if (asyncCamera != null) result.AsyncCamera = asyncCamera == DefaultAsyncCamera ? null : asyncCamera;
            if (smoothCameraMargin != null) result.SmoothCameraMargin = smoothCameraMargin == DefaultSmoothCameraMargin ? null : smoothCameraMargin;
            if (stallRepeats != null) result.StallRepeats = stallRepeats == DefaultStallRepeats ? null : stallRepeats;
            if (updateCheck != null) result.UpdateCheck = updateCheck == DefaultUpdateCheck ? null : updateCheck;
            if (modSafeMode != null) result.ModSafeMode = modSafeMode == DefaultModSafeMode ? null : modSafeMode;
            if (darkTitleBar != null) result.DarkTitleBar = darkTitleBar == DefaultDarkTitleBar ? null : darkTitleBar;
            if (gc != null) result.Gc = gc == DefaultGc ? null : gc;
            if (gcPinning != null) result.GcPinning = gcPinning == DefaultGcPinning ? null : gcPinning;
            if (largePages != null) result.LargePages = largePages == DefaultLargePages ? null : largePages;
            if (autoHdr != null) result.AutoHdr = autoHdr == DefaultAutoHdr ? null : autoHdr;
            // A request to the launcher: a level other than the one this run has; choosing that one
            // again takes the request back.
            if (sandbox != null) result.Sandbox = sandbox == runningSandbox ? null : sandbox;
            if (launcher != null) result.Launcher = launcher == DefaultLauncher ? null : launcher;
            return result;
        }

        public static string From(OptionSource source) => source switch
        {
            OptionSource.CommandLine => "the command line",
            OptionSource.SettingsFile => "the settings file",
            _ => "default",
        };

        /// For the log: each option with where it came from.
        [RunsRarely("at start-up")]
        public IEnumerable<string> Describe()
        {
            if (CommandLineTweaks.Count > 0)
            {
                var on = EnabledTweaks.ToArray();
                yield return $"game tweaks from the command line (--game-tweak {string.Join(" --game-tweak ", CommandLineTweaks)}): "
                             + (on.Length == 0 ? "none" : string.Join(", ", on));
            }
            else
            {
                foreach (var group in AllTweaks.GroupBy(n => Tweaks[n]).OrderByDescending(g => g.Key.On).ThenBy(g => g.Key.Source))
                    yield return $"game tweaks {(group.Key.On ? "on" : "off")} ({From(group.Key.Source)}): {string.Join(", ", group)}";
            }
            yield return $"splash {Splash} ({From(SplashSource)})";
            yield return $"frame stats {(FrameStats ? "on" : "off")} ({From(FrameStatsSource)})";
            yield return $"log paths {LogPaths} ({From(LogPathsSource)})";
            yield return $"gpu {Gpu} ({From(GpuSource)})";
            yield return $"renderer {Renderer} ({From(RendererSource)})";
            yield return $"fps limit {(MaxFrameRate > 0 ? MaxFrameRate.ToString(System.Globalization.CultureInfo.InvariantCulture) : "none")} ({From(MaxFrameRateSource)})";
            yield return $"background fps limit {(BackgroundMaxFrameRate > 0 ? BackgroundMaxFrameRate.ToString(System.Globalization.CultureInfo.InvariantCulture) : "none")} ({From(BackgroundMaxFrameRateSource)})";
            yield return $"background draw less {(BackgroundDrawLess ? "on" : "off")} ({From(BackgroundDrawLessSource)})";
            yield return $"dxgi {(Dxgi ? "on" : "off")} ({From(DxgiSource)})";
            yield return $"smooth camera {(AsyncCamera ? "on" : "off")} ({From(AsyncCameraSource)})";
            yield return $"smooth camera margin {SmoothCameraMargin} ({From(SmoothCameraMarginSource)})";
            yield return $"stall repeats {(StallRepeats ? "on" : "off")} ({From(StallRepeatsSource)})";
            yield return $"update check {(UpdateCheck ? "on" : "off")} ({From(UpdateCheckSource)})";
            yield return $"mod safe mode {(ModSafeMode ? "on" : "off")} ({From(ModSafeModeSource)})";
            yield return $"gc {Gc} ({From(GcSource)})";
            yield return $"gc pinning {GcPinning} ({From(GcPinningSource)})";
            if (OperatingSystem.IsLinux()) yield return $"large pages {(LargePages ? "on" : "off")} ({From(LargePagesSource)})";
            yield return $"auto hdr {AutoHdr} ({From(AutoHdrSource)})";
            if (OperatingSystem.IsWindows()) yield return $"dark title bar {(DarkTitleBar ? "on" : "off")} ({From(DarkTitleBarSource)})";
            if (OperatingSystem.IsWindows()) yield return $"sandbox {Sandbox} ({From(SandboxSource)})";
            yield return $"launcher {(Launcher ? "on" : "off")} ({From(LauncherSource)})";
        }

        /// Where the renderer choice came from, for the log's renderer line.
        public string RendererFrom => From(RendererSource);
    }
}
