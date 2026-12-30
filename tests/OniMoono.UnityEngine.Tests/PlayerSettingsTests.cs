using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OniMoono.Host;
using OniMoono.Host.GameTweaks;
using Xunit;

namespace OniMoono.Tests
{
    /// The Moono Tweaks options (src/OniMoono.Host/PlayerSettings.cs, compiled in here):
    /// built-in defaults, then the settings file, then the command line; and the file's round trip.
    public class PlayerSettingsTests
    {
        static readonly string[] All = ["fast-a", "fast-b", "slow-c", "off-d"];
        static readonly string[] Changing = ["slow-c", "off-d"];

        static EffectiveOptions Resolve(PlayerSettings file, string[] tweaks = null, string splash = null, bool frameStats = false, string logPaths = null)
            => EffectiveOptions.Resolve(All, Changing, tweaks ?? [], splash, frameStats, file, logPaths);

        [Fact]
        public void DefaultsAreExactWithTheSplashAndNoFrameStats()
        {
            var o = Resolve(new PlayerSettings());
            Assert.Equal(["fast-a", "fast-b"], o.EnabledTweaks);
            Assert.All(All, n => Assert.Equal(OptionSource.Default, o.Tweaks[n].Source));
            Assert.Equal(("moo", OptionSource.Default), (o.Splash, o.SplashSource));
            Assert.Equal((false, OptionSource.Default), (o.FrameStats, o.FrameStatsSource));
            Assert.Equal(("hidden", OptionSource.Default), (o.LogPaths, o.LogPathsSource));
            Assert.True(o.HideLogPaths);
        }

        /// A tweak that changes behavior but is on by default (path-probe-repair): on without a
        /// choice, still left out of `exact`, and a choice of on is not recorded.
        [Fact]
        public void AChangingTweakCanBeOnByDefaultAndStayOutOfExact()
        {
            string[] offByDefault = ["off-d"];
            var o = EffectiveOptions.Resolve(All, Changing, [], null, false, new PlayerSettings(), offByDefault: offByDefault);
            Assert.Equal(["fast-a", "fast-b", "slow-c"], o.EnabledTweaks);
            o = EffectiveOptions.Resolve(All, Changing, ["exact"], null, false, new PlayerSettings(), offByDefault: offByDefault);
            Assert.Equal(["fast-a", "fast-b"], o.EnabledTweaks);
            var saved = EffectiveOptions.Apply(new PlayerSettings(), offByDefault, new Dictionary<string, bool> { ["slow-c"] = true, ["off-d"] = false }, null, null);
            Assert.Empty(saved.GameTweaks);
            saved = EffectiveOptions.Apply(new PlayerSettings(), offByDefault, new Dictionary<string, bool> { ["slow-c"] = false }, null, null);
            Assert.Equal(new Dictionary<string, bool> { ["slow-c"] = false }, saved.GameTweaks);
        }

        [Fact]
        public void LogPathsComeFromTheFileThenTheCommandLine()
        {
            var file = PlayerSettings.Parse("""{ "logPaths": "full" }""");
            var o = Resolve(file);
            Assert.Equal(("full", OptionSource.SettingsFile), (o.LogPaths, o.LogPathsSource));
            Assert.False(o.HideLogPaths);
            o = Resolve(file, logPaths: "hidden");
            Assert.Equal(("hidden", OptionSource.CommandLine), (o.LogPaths, o.LogPathsSource));
            o = Resolve(new PlayerSettings(), logPaths: "full");
            Assert.Equal(("full", OptionSource.CommandLine), (o.LogPaths, o.LogPathsSource));
            // The screen records only "full"; hidden again is the default, so the file drops it.
            var saved = EffectiveOptions.Apply(new PlayerSettings(), Changing, new Dictionary<string, bool>(), null, null, hideLogPaths: false);
            Assert.Equal("{\"logPaths\":\"full\"}", saved.ToJson(indented: false));
            Assert.Null(EffectiveOptions.Apply(saved, Changing, new Dictionary<string, bool>(), null, null, hideLogPaths: true).LogPaths);
            Assert.Equal("full", EffectiveOptions.Apply(saved, Changing, new Dictionary<string, bool>(), true, null).LogPaths);
        }

        [Fact]
        public void SettingsFileOverridesDefaultsPerTweak()
        {
            var file = new PlayerSettings { Splash = "moo", FrameStats = true };
            file.GameTweaks["fast-b"] = false;
            file.GameTweaks["slow-c"] = true;
            var o = Resolve(file);
            Assert.Equal(["fast-a", "slow-c"], o.EnabledTweaks);
            Assert.Equal(OptionSource.Default, o.Tweaks["fast-a"].Source);
            Assert.Equal(OptionSource.SettingsFile, o.Tweaks["fast-b"].Source);
            Assert.Equal(OptionSource.SettingsFile, o.Tweaks["slow-c"].Source);
            Assert.Equal(("moo", OptionSource.SettingsFile), (o.Splash, o.SplashSource));
            Assert.Equal((true, OptionSource.SettingsFile), (o.FrameStats, o.FrameStatsSource));
        }

        [Fact]
        public void CommandLineTweaksReplaceTheFilesWholeSet()
        {
            var file = new PlayerSettings();
            file.GameTweaks["slow-c"] = true;
            file.GameTweaks["fast-a"] = false;
            Assert.Equal(["fast-a", "fast-b"], Resolve(file, ["exact"]).EnabledTweaks);
            Assert.Equal(["fast-a", "fast-b", "slow-c", "off-d"], Resolve(file, ["all"]).EnabledTweaks);
            Assert.Equal(["fast-b", "slow-c"], Resolve(file, ["exact", "-fast-a", "slow-c"]).EnabledTweaks);
            Assert.Equal(["fast-b"], Resolve(file, ["fast-b"]).EnabledTweaks);
            Assert.All(All, n => Assert.Equal(OptionSource.CommandLine, Resolve(file, ["fast-b"]).Tweaks[n].Source));
        }

        /// `performance`, and `all` in older launch options, leave out a tweak that costs speed;
        /// naming it as well turns it on.
        [Fact]
        public void PerformanceAndAllLeaveOutWhatCostsSpeed()
        {
            string[] On(params string[] values) => EffectiveOptions.Resolve(All, Changing, values, null, false, new PlayerSettings(), costingSpeed: ["off-d"]).EnabledTweaks.ToArray();
            Assert.Equal(["fast-a", "fast-b", "slow-c"], On("performance"));
            Assert.Equal(["fast-a", "fast-b", "slow-c"], On("all"));
            Assert.Equal(["fast-a", "fast-b", "slow-c", "off-d"], On("all", "off-d"));
            Assert.Equal(["fast-b", "slow-c"], On("performance", "-fast-a"));
            Assert.Equal(["off-d"], On("off-d"));
            Assert.Equal(["more-critter-turns"], GameTweakNames.CostingSpeed);
            Assert.True(GameTweakNames.IsKnown("performance"));
        }

        [Fact]
        public void NoneMeansNoTweaksWhateverTheFileAndDefaultsSay()
        {
            var file = new PlayerSettings();
            file.GameTweaks["slow-c"] = true;
            Assert.Empty(Resolve(file, ["none"]).EnabledTweaks);
            Assert.Empty(Resolve(new PlayerSettings(), ["none"]).EnabledTweaks);
            // Test scripts put `none` first; a run that names tweaks after it gets just those.
            Assert.Equal(["fast-a", "fast-b"], Resolve(file, ["none", "exact"]).EnabledTweaks);
            Assert.Equal(["off-d"], Resolve(file, ["none", "off-d"]).EnabledTweaks);
        }

        [Fact]
        public void CommandLineSplashAndFrameStatsOverrideTheFile()
        {
            var file = new PlayerSettings { Splash = "moo", FrameStats = true };
            var o = Resolve(file, splash: "none", frameStats: false);
            Assert.Equal(("none", OptionSource.CommandLine), (o.Splash, o.SplashSource));
            // --frame-stats only turns them on; without it the file decides.
            Assert.Equal((true, OptionSource.SettingsFile), (o.FrameStats, o.FrameStatsSource));
            o = Resolve(new PlayerSettings(), splash: "moo", frameStats: true);
            Assert.Equal(("moo", OptionSource.CommandLine), (o.Splash, o.SplashSource));
            Assert.Equal((true, OptionSource.CommandLine), (o.FrameStats, o.FrameStatsSource));
        }

        [Fact]
        public void UnknownTweaksInTheFileAreReportedAndKept()
        {
            var file = PlayerSettings.Parse("""{ "gameTweaks": { "gone-tweak": true, "fast-a": false } }""");
            var o = Resolve(file);
            Assert.Equal(["gone-tweak"], o.UnknownTweaks);
            Assert.Equal(["fast-b"], o.EnabledTweaks);
            var saved = EffectiveOptions.Apply(file, Changing, new Dictionary<string, bool> { ["fast-b"] = false }, null, null);
            Assert.True(saved.GameTweaks["gone-tweak"]);
        }

        [Fact]
        public void ApplyRecordsOnlyWhatDiffersFromTheDefaults()
        {
            var file = new PlayerSettings { Splash = "moo" };
            file.GameTweaks["fast-a"] = false;
            file.GameTweaks["slow-c"] = true;
            // The screen's rows: fast-a back to its default, off-d on, frame stats on, splash off;
            // slow-c is not among them (the command line set it), so the file keeps it.
            var saved = EffectiveOptions.Apply(file, Changing,
                new Dictionary<string, bool> { ["fast-a"] = true, ["fast-b"] = true, ["off-d"] = true }, splashMoo: false, frameStats: true);
            Assert.Equal(new Dictionary<string, bool> { ["off-d"] = true, ["slow-c"] = true }, saved.GameTweaks);
            Assert.Equal("none", saved.Splash);
            Assert.True(saved.FrameStats);
            // The splash back on is its default, so the file drops it.
            Assert.Null(EffectiveOptions.Apply(saved, Changing, new Dictionary<string, bool>(), splashMoo: true, frameStats: null).Splash);
            saved = EffectiveOptions.Apply(saved, Changing, new Dictionary<string, bool>(), splashMoo: null, frameStats: false);
            Assert.Null(saved.FrameStats);
        }

        [Fact]
        public void WriteNeverFollowsALinkAtItsTemporaryFile()
        {
            if (OperatingSystem.IsWindows()) return;
            var dir = Path.Combine(Path.GetTempPath(), "oni-moono-settings-" + Guid.NewGuid().ToString("N"));
            try
            {
                var path = PlayerSettings.PathIn(dir);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var victim = Path.Combine(dir, "victim");
                File.WriteAllText(victim, "victim");
                File.CreateSymbolicLink(path + ".tmp", victim);
                new PlayerSettings { Sandbox = "strict" }.Write(path);
                Assert.Equal("victim", File.ReadAllText(victim));
                Assert.Null(new FileInfo(path).LinkTarget);
                Assert.Equal("strict", PlayerSettings.Read(path, out _).Sandbox);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void FileRoundTrip()
        {
            var dir = Path.Combine(Path.GetTempPath(), "oni-moono-settings-" + Guid.NewGuid().ToString("N"));
            try
            {
                var path = PlayerSettings.PathIn(dir);
                Assert.Equal(Path.Combine(dir, "oni-moono", "settings.json"), path);
                var missing = PlayerSettings.Read(path, out var problem);
                Assert.Null(problem);
                Assert.Empty(missing.GameTweaks);
                Assert.Null(missing.Splash);
                Assert.Null(missing.FrameStats);

                var settings = new PlayerSettings { Splash = "moo", FrameStats = true };
                settings.GameTweaks["slow-c"] = true;
                settings.GameTweaks["fast-b"] = false;
                settings.Write(path);
                Assert.False(File.Exists(path + ".tmp"));
                var back = PlayerSettings.Read(path, out problem);
                Assert.Null(problem);
                Assert.Equal(settings.GameTweaks, back.GameTweaks);
                Assert.Equal("moo", back.Splash);
                Assert.True(back.FrameStats);
                Assert.Equal(settings.ToJson(), back.ToJson());

                // An empty file records nothing.
                new PlayerSettings().Write(path);
                Assert.Equal("{}\n", File.ReadAllText(path));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public void TheFileFromBeforeTheRenameIsCopiedOnce()
        {
            var dir = Path.Combine(Path.GetTempPath(), "oni-moono-settings-" + Guid.NewGuid().ToString("N"));
            try
            {
                // Neither file: nothing to copy.
                Assert.Null(PlayerSettings.MigrateIn(dir, out var problem));
                Assert.Null(problem);
                Assert.False(File.Exists(PlayerSettings.PathIn(dir)));

                var old = PlayerSettings.OldPathIn(dir);
                Assert.Equal(Path.Combine(dir, "oni-brutal", "settings.json"), old);
                var settings = new PlayerSettings { Splash = "none" };
                settings.GameTweaks["fast-b"] = false;
                settings.Write(old);
                Assert.Equal(old, PlayerSettings.MigrateIn(dir, out problem));
                Assert.Null(problem);
                Assert.Equal(settings.ToJson(), PlayerSettings.Read(PlayerSettings.PathIn(dir), out problem).ToJson());
                Assert.True(File.Exists(old));

                // Once there is a file in the new place, the old one is never copied over it.
                new PlayerSettings().Write(PlayerSettings.PathIn(dir));
                Assert.Null(PlayerSettings.MigrateIn(dir, out problem));
                Assert.Equal("{}\n", File.ReadAllText(PlayerSettings.PathIn(dir)));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        [Theory]
        [InlineData("not json")]
        [InlineData("[1, 2]")]
        [InlineData("""{ "gameTweaks": { "fast-a": "yes" } }""")]
        [InlineData("""{ "splash": "cows" }""")]
        [InlineData("""{ "logPaths": "some" }""")]
        public void AnUnreadableFileCountsAsEmpty(string content)
        {
            var dir = Path.Combine(Path.GetTempPath(), "oni-moono-settings-" + Guid.NewGuid().ToString("N"));
            try
            {
                var path = PlayerSettings.PathIn(dir);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, content);
                var settings = PlayerSettings.Read(path, out var problem);
                Assert.NotNull(problem);
                Assert.Empty(settings.GameTweaks);
                Assert.Null(settings.Splash);
                Assert.Equal(["fast-a", "fast-b"], Resolve(settings).EnabledTweaks);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        /// The large-pages line, which only Linux has.
        static readonly string[] LargePagesOff = OperatingSystem.IsLinux() ? ["large pages off (default)"] : [];

        [Fact]
        public void TheLogSaysWhereEachOptionCameFrom()
        {
            var file = new PlayerSettings();
            file.GameTweaks["fast-b"] = false;
            Assert.Equal(["game tweaks on (default): fast-a", "game tweaks off (default): slow-c, off-d", "game tweaks off (the settings file): fast-b",
                          "splash moo (default)", "frame stats off (default)", "log paths hidden (default)", "gpu default (default)", "renderer auto (default)",
                          "fps limit none (default)", "background fps limit none (default)", "background draw less off (default)", "dxgi on (default)", "smooth camera off (default)", "smooth camera margin normal (default)", "stall repeats on (default)", "update check on (default)", "mod safe mode on (default)", "gc fast (default)", "gc pinning auto (default)", .. LargePagesOff, "auto hdr follow (default)", .. (OperatingSystem.IsWindows() ? new[] { "dark title bar on (default)", "sandbox off (default)" } : Array.Empty<string>()), "launcher off (default)"],
                Resolve(file).Describe().ToArray());
            file.UpdateCheck = false;
            Assert.Equal(["game tweaks from the command line (--game-tweak none): none", "splash none (the command line)", "frame stats on (the command line)",
                           "log paths full (the command line)", "gpu default (default)", "renderer auto (default)", "fps limit none (default)", "background fps limit none (default)", "background draw less off (default)", "dxgi on (default)", "smooth camera off (default)", "smooth camera margin normal (default)", "stall repeats on (default)",
                           "update check off (the settings file)", "mod safe mode on (default)", "gc fast (default)", "gc pinning auto (default)", .. LargePagesOff, "auto hdr follow (default)", .. (OperatingSystem.IsWindows() ? new[] { "dark title bar on (default)", "sandbox off (default)" } : Array.Empty<string>()), "launcher off (default)"],
                Resolve(file, ["none"], "none", true, "full").Describe().ToArray());
        }

        // ----- The Moono launcher -----

        [Fact]
        public void TheLauncherIsOffUntilChosen()
        {
            var file = new PlayerSettings();
            var off = EffectiveOptions.Resolve(All, Changing, [], null, false, file);
            Assert.False(off.Launcher);
            Assert.Equal(OptionSource.Default, off.LauncherSource);
            var on = EffectiveOptions.Apply(file, Changing, new Dictionary<string, bool>(), null, null, launcher: true);
            Assert.True(on.Launcher);
            Assert.Contains("\"launcher\": true", on.ToJson());
            var read = PlayerSettings.Parse(on.ToJson());
            Assert.True(read.Launcher);
            Assert.True(EffectiveOptions.Resolve(All, Changing, [], null, false, read).Launcher);
            // The command line wins for one start.
            var once = EffectiveOptions.Resolve(All, Changing, [], null, false, read, commandLineLauncher: false);
            Assert.False(once.Launcher);
            Assert.Equal(OptionSource.CommandLine, once.LauncherSource);
            // Back to the default: out of the file.
            Assert.Null(EffectiveOptions.Apply(read, Changing, new Dictionary<string, bool>(), null, null, launcher: false).Launcher);
        }

        // ----- Windows: presenting through DXGI -----

        static EffectiveOptions WithDxgi(PlayerSettings file, bool? dxgi = null)
            => EffectiveOptions.Resolve(All, Changing, [], null, false, file, null, null, null, dxgi);

        [Fact]
        public void DxgiIsOnUnlessTheFileOrTheCommandLineSaysOff()
        {
            var o = WithDxgi(new PlayerSettings());
            Assert.Equal((true, OptionSource.Default), (o.Dxgi, o.DxgiSource));
            var file = PlayerSettings.Parse("""{ "dxgi": false }""");
            o = WithDxgi(file);
            Assert.Equal((false, OptionSource.SettingsFile), (o.Dxgi, o.DxgiSource));
            o = WithDxgi(file, dxgi: true);
            Assert.Equal((true, OptionSource.CommandLine), (o.Dxgi, o.DxgiSource));
            o = WithDxgi(new PlayerSettings(), dxgi: false);
            Assert.Equal((false, OptionSource.CommandLine), (o.Dxgi, o.DxgiSource));
            Assert.Contains("dxgi off (the command line)", o.Describe());
            Assert.Contains("dxgi on (default)", WithDxgi(new PlayerSettings()).Describe());
        }

        [Fact]
        public void TheFileRecordsDxgiOnlyWhenOff()
        {
            var none = new Dictionary<string, bool>();
            var saved = EffectiveOptions.Apply(new PlayerSettings(), Changing, none, null, null, dxgi: false);
            Assert.Equal("{\"dxgi\":false}", saved.ToJson(indented: false));
            Assert.False(PlayerSettings.Parse(saved.ToJson()).Dxgi);
            Assert.Null(EffectiveOptions.Apply(saved, Changing, none, null, null, dxgi: true).Dxgi);
            // A screen save that does not touch it keeps what the file had.
            Assert.False(EffectiveOptions.Apply(saved, Changing, none, true, null).Dxgi);
            Assert.Throws<InvalidOperationException>(() => PlayerSettings.Parse("""{ "dxgi": "yes" }"""));
        }

        [Fact]
        public void CameraSettingUsesTheMenuDefaultAndAllowsACommandLineOverride()
        {
            var file = new PlayerSettings();
            var defaults = EffectiveOptions.Resolve(All, Changing, [], null, false, file);
            Assert.Equal((false, OptionSource.Default), (defaults.AsyncCamera, defaults.AsyncCameraSource));
            var enabled = SettingsEdit.Apply(file, GameTweakNames.Rows, [GameTweakNames.AsyncCameraRow], [1], EffectiveOptions.DefaultSandbox);
            var saved = PlayerSettings.Parse(enabled.ToJson());
            var selected = EffectiveOptions.Resolve(All, Changing, [], null, false, saved);
            Assert.Equal((true, OptionSource.SettingsFile), (selected.AsyncCamera, selected.AsyncCameraSource));
            var overridden = EffectiveOptions.Resolve(All, Changing, [], null, false, saved, commandLineAsyncCamera: false);
            Assert.Equal((false, OptionSource.CommandLine), (overridden.AsyncCamera, overridden.AsyncCameraSource));
            Assert.Null(SettingsEdit.Apply(saved, GameTweakNames.Rows, [GameTweakNames.AsyncCameraRow], [0], EffectiveOptions.DefaultSandbox).AsyncCamera);
        }

        // ----- Windows, DXGI: repeats while no frame comes -----

        [Fact]
        public void LargePagesAreOffUnlessChosenAndTheFileRecordsThemOnlyWhenOn()
        {
            EffectiveOptions With(PlayerSettings file, bool? commandLine = null) => EffectiveOptions.Resolve(All, Changing, [], null, false, file, commandLineLargePages: commandLine);
            var none = new Dictionary<string, bool>();
            Assert.Equal((false, OptionSource.Default), (With(new PlayerSettings()).LargePages, With(new PlayerSettings()).LargePagesSource));
            var saved = EffectiveOptions.Apply(new PlayerSettings(), Changing, none, null, null, largePages: true);
            saved = PlayerSettings.Parse(saved.ToJson());
            Assert.True(saved.LargePages);
            Assert.Equal((true, OptionSource.SettingsFile), (With(saved).LargePages, With(saved).LargePagesSource));
            Assert.Equal((false, OptionSource.CommandLine), (With(saved, false).LargePages, With(saved, false).LargePagesSource));
            Assert.True(EffectiveOptions.Apply(saved, Changing, none, true, null).LargePages);
            Assert.Null(EffectiveOptions.Apply(saved, Changing, none, null, null, largePages: false).LargePages);
        }

        static EffectiveOptions WithStallRepeats(PlayerSettings file, bool? stallRepeats = null)
            => EffectiveOptions.Resolve(All, Changing, [], null, false, file, commandLineStallRepeats: stallRepeats);

        [Fact]
        public void StallRepeatsAreOnUnlessTheFileOrTheCommandLineSaysOff()
        {
            var o = WithStallRepeats(new PlayerSettings());
            Assert.Equal((true, OptionSource.Default), (o.StallRepeats, o.StallRepeatsSource));
            var file = PlayerSettings.Parse("""{ "stallRepeats": false }""");
            o = WithStallRepeats(file);
            Assert.Equal((false, OptionSource.SettingsFile), (o.StallRepeats, o.StallRepeatsSource));
            o = WithStallRepeats(file, stallRepeats: true);
            Assert.Equal((true, OptionSource.CommandLine), (o.StallRepeats, o.StallRepeatsSource));
            o = WithStallRepeats(new PlayerSettings(), stallRepeats: false);
            Assert.Contains("stall repeats off (the command line)", o.Describe());
        }

        [Fact]
        public void TheFileRecordsStallRepeatsOnlyWhenOff()
        {
            var none = new Dictionary<string, bool>();
            var saved = EffectiveOptions.Apply(new PlayerSettings(), Changing, none, null, null, stallRepeats: false);
            Assert.Equal("{\"stallRepeats\":false}", saved.ToJson(indented: false));
            Assert.False(PlayerSettings.Parse(saved.ToJson()).StallRepeats);
            Assert.Null(EffectiveOptions.Apply(saved, Changing, none, null, null, stallRepeats: true).StallRepeats);
            Assert.False(EffectiveOptions.Apply(saved, Changing, none, true, null).StallRepeats);
        }

        [Fact]
        public void TheDarkTitleBarIsOnUnlessTurnedOff()
        {
            Assert.Equal((true, OptionSource.Default), (Resolve(new PlayerSettings()).DarkTitleBar, Resolve(new PlayerSettings()).DarkTitleBarSource));
            var off = SettingsEdit.Apply(new PlayerSettings(), GameTweakNames.Rows, [GameTweakNames.DarkTitleBarRow], [0], EffectiveOptions.DefaultSandbox);
            Assert.Equal("{\"darkTitleBar\":false}", off.ToJson(indented: false));
            Assert.Equal((false, OptionSource.SettingsFile), (Resolve(PlayerSettings.Parse(off.ToJson())).DarkTitleBar, Resolve(off).DarkTitleBarSource));
            Assert.Null(SettingsEdit.Apply(off, GameTweakNames.Rows, [GameTweakNames.DarkTitleBarRow], [1], EffectiveOptions.DefaultSandbox).DarkTitleBar);
        }

        [Fact]
        public void TheFpsLimitIsANumberInItsRangeOrNone()
        {
            Assert.Equal((0, OptionSource.Default), (Resolve(new PlayerSettings()).MaxFrameRate, Resolve(new PlayerSettings()).MaxFrameRateSource));
            PlayerSettings Set(PlayerSettings file, int value) => SettingsEdit.Apply(file, GameTweakNames.Rows, [GameTweakNames.MaxFrameRateRow], [value], EffectiveOptions.DefaultSandbox);
            var limited = Set(new PlayerSettings(), 141);
            Assert.Equal("{\"maxFrameRate\":141}", limited.ToJson(indented: false));
            Assert.Equal((141, OptionSource.SettingsFile), (Resolve(PlayerSettings.Parse(limited.ToJson())).MaxFrameRate, Resolve(limited).MaxFrameRateSource));
            // Another row's change keeps it; an empty field takes it out of the file.
            Assert.Equal(141, SettingsEdit.Apply(limited, GameTweakNames.Rows, [GameTweakNames.DarkTitleBarRow], [0], EffectiveOptions.DefaultSandbox).MaxFrameRate);
            Assert.Null(Set(limited, 0).MaxFrameRate);
            Assert.Throws<FormatException>(() => PlayerSettings.Parse("{\"maxFrameRate\": 5}"));
            // The command line's wins, 0 for no limit, and locks the row.
            foreach (var asked in new[] { 0, 5 })
            {
                var o = EffectiveOptions.Resolve([], [], [], null, false, limited, commandLineMaxFrameRate: asked);
                var row = GameTweakNames.Rows.First(r => r.Id == GameTweakNames.MaxFrameRateRow);
                Assert.Equal((asked, true, 0), TweakRowState.Of(row, o, limited));
            }
        }

        [Fact]
        public void TheBackgroundFpsLimitIsItsOwnSetting()
        {
            var limited = SettingsEdit.Apply(new PlayerSettings { MaxFrameRate = 141 }, GameTweakNames.Rows, [GameTweakNames.BackgroundMaxFrameRateRow], [15], EffectiveOptions.DefaultSandbox);
            Assert.Equal("{\"maxFrameRate\":141,\"backgroundMaxFrameRate\":15}", limited.ToJson(indented: false));
            var o = Resolve(PlayerSettings.Parse(limited.ToJson()));
            Assert.Equal((141, 15, OptionSource.SettingsFile), (o.MaxFrameRate, o.BackgroundMaxFrameRate, o.BackgroundMaxFrameRateSource));
            Assert.Throws<FormatException>(() => PlayerSettings.Parse("{\"backgroundMaxFrameRate\": 14}"));
            Assert.Null(SettingsEdit.Apply(limited, GameTweakNames.Rows, [GameTweakNames.BackgroundMaxFrameRateRow], [0], EffectiveOptions.DefaultSandbox).BackgroundMaxFrameRate);
            Assert.Equal(0, EffectiveOptions.Resolve([], [], [], null, false, limited, commandLineBackgroundMaxFrameRate: 0).BackgroundMaxFrameRate);
        }

        [Fact]
        public void DrawingLessInTheBackgroundIsOffUnlessTurnedOn()
        {
            Assert.Equal((false, OptionSource.Default), (Resolve(new PlayerSettings()).BackgroundDrawLess, Resolve(new PlayerSettings()).BackgroundDrawLessSource));
            var on = SettingsEdit.Apply(new PlayerSettings(), GameTweakNames.Rows, [GameTweakNames.BackgroundDrawLessRow], [1], EffectiveOptions.DefaultSandbox);
            Assert.Equal("{\"backgroundDrawLess\":true}", on.ToJson(indented: false));
            Assert.Equal((true, OptionSource.SettingsFile), (Resolve(PlayerSettings.Parse(on.ToJson())).BackgroundDrawLess, Resolve(on).BackgroundDrawLessSource));
            Assert.Null(SettingsEdit.Apply(on, GameTweakNames.Rows, [GameTweakNames.BackgroundDrawLessRow], [0], EffectiveOptions.DefaultSandbox).BackgroundDrawLess);
        }

        [Theory]
        [InlineData(141, 30, false, 141)]
        [InlineData(141, 30, true, 30)]
        [InlineData(0, 30, true, 30)]
        [InlineData(0, 30, false, 0)]
        [InlineData(60, 120, true, 60)]
        [InlineData(141, 0, true, 141)]
        public void InTheBackgroundTheLowerLimitHolds(int limit, int background, bool inBackground, int expected) =>
            Assert.Equal(expected, EffectiveOptions.FrameRateLimit(limit, background, inBackground));

        [Theory]
        [InlineData("", 0)]
        [InlineData(" 141 ", 141)]
        [InlineData("30", 30)]
        [InlineData("999", 999)]
        [InlineData("29", null)]
        [InlineData("1000", null)]
        [InlineData("-60", null)]
        [InlineData("59.9", null)]
        [InlineData("fast", null)]
        [InlineData("99999999999", null)]
        public void ANumberFieldTakesItsRangeOrNothing(string text, int? value) =>
            Assert.Equal(value, SettingsEdit.Number(text, (EffectiveOptions.MinFrameRateLimit, EffectiveOptions.MaxFrameRateLimit)));

        [Fact]
        public void ModSafeModeIsOnUnlessTurnedOff()
        {
            Assert.Equal((true, OptionSource.Default), (Resolve(new PlayerSettings()).ModSafeMode, Resolve(new PlayerSettings()).ModSafeModeSource));
            var off = SettingsEdit.Apply(new PlayerSettings(), GameTweakNames.Rows, [GameTweakNames.ModSafeModeRow], [0], EffectiveOptions.DefaultSandbox);
            Assert.Equal("{\"modSafeMode\":false}", off.ToJson(indented: false));
            Assert.Equal((false, OptionSource.SettingsFile), (Resolve(PlayerSettings.Parse(off.ToJson())).ModSafeMode, Resolve(off).ModSafeModeSource));
            Assert.Null(SettingsEdit.Apply(off, GameTweakNames.Rows, [GameTweakNames.ModSafeModeRow], [1], EffectiveOptions.DefaultSandbox).ModSafeMode);
            // v2026.12.23.01's tweak: on is Mod Safe Mode off, and its entry goes.
            Assert.Equal("{\"modSafeMode\":false}", PlayerSettings.Parse("{\"gameTweaks\":{\"no-mod-safe-mode\":true}}").ToJson(indented: false));
            Assert.Null(PlayerSettings.Parse("{\"gameTweaks\":{\"no-mod-safe-mode\":false}}").ModSafeMode);
        }

        [Fact]
        public void TheFileRecordsTheUpdateCheckOnlyWhenOff()
        {
            var none = new Dictionary<string, bool>();
            var saved = EffectiveOptions.Apply(new PlayerSettings(), Changing, none, null, null, updateCheck: false);
            Assert.Equal("{\"updateCheck\":false}", saved.ToJson(indented: false));
            Assert.False(PlayerSettings.Parse(saved.ToJson()).UpdateCheck);
            Assert.Equal((false, OptionSource.SettingsFile), (Resolve(saved).UpdateCheck, Resolve(saved).UpdateCheckSource));
            Assert.Equal((true, OptionSource.Default), (Resolve(new PlayerSettings()).UpdateCheck, Resolve(new PlayerSettings()).UpdateCheckSource));
            Assert.Null(EffectiveOptions.Apply(saved, Changing, none, null, null, updateCheck: true).UpdateCheck);
            Assert.False(EffectiveOptions.Apply(saved, Changing, none, true, null).UpdateCheck);
        }

        // ----- Garbage collection -----

        static EffectiveOptions WithGc(PlayerSettings file, string gc = null)
            => EffectiveOptions.Resolve(All, Changing, [], null, false, file, commandLineGc: gc);

        [Fact]
        public void GcIsFastUnlessTheFileOrTheCommandLineSaysLowMemory()
        {
            var o = WithGc(new PlayerSettings());
            Assert.Equal(("fast", OptionSource.Default), (o.Gc, o.GcSource));
            var file = PlayerSettings.Parse("""{ "gc": "low-memory" }""");
            o = WithGc(file);
            Assert.Equal(("low-memory", OptionSource.SettingsFile), (o.Gc, o.GcSource));
            Assert.Contains("gc low-memory (the settings file)", o.Describe());
            o = WithGc(file, "fast");
            Assert.Equal(("fast", OptionSource.CommandLine), (o.Gc, o.GcSource));
            o = WithGc(new PlayerSettings(), "low-memory");
            Assert.Equal(("low-memory", OptionSource.CommandLine), (o.Gc, o.GcSource));
        }

        [Fact]
        public void TheFileRecordsGcOnlyWhenLowMemory()
        {
            var none = new Dictionary<string, bool>();
            var saved = EffectiveOptions.Apply(new PlayerSettings(), Changing, none, null, null, gc: "low-memory");
            Assert.Equal("{\"gc\":\"low-memory\"}", saved.ToJson(indented: false));
            // OniMoono.exe scans the indented file for this: the key, a colon, the value.
            Assert.Contains("\"gc\": \"low-memory\"", saved.ToJson());
            Assert.Equal("low-memory", PlayerSettings.Parse(saved.ToJson()).Gc);
            Assert.Null(EffectiveOptions.Apply(saved, Changing, none, null, null, gc: "fast").Gc);
            // A screen save that does not touch it keeps what the file had.
            Assert.Equal("low-memory", EffectiveOptions.Apply(saved, Changing, none, true, null).Gc);
            Assert.Throws<FormatException>(() => PlayerSettings.Parse("""{ "gc": "workstation" }"""));
        }

        // ----- Windows: Auto HDR -----

        [Fact]
        public void AutoHdrFollowsWindowsUnlessTheFileOrTheCommandLineSaysOtherwise()
        {
            EffectiveOptions With(PlayerSettings file, string autoHdr = null) => EffectiveOptions.Resolve(All, Changing, [], null, false, file, commandLineAutoHdr: autoHdr);
            var o = With(new PlayerSettings());
            Assert.Equal(("follow", OptionSource.Default), (o.AutoHdr, o.AutoHdrSource));
            var file = PlayerSettings.Parse("""{ "autoHdr": "on" }""");
            o = With(file);
            Assert.Equal(("on", OptionSource.SettingsFile), (o.AutoHdr, o.AutoHdrSource));
            Assert.Contains("auto hdr on (the settings file)", o.Describe());
            o = With(file, "off");
            Assert.Equal(("off", OptionSource.CommandLine), (o.AutoHdr, o.AutoHdrSource));
            Assert.Throws<FormatException>(() => PlayerSettings.Parse("""{ "autoHdr": "yes" }"""));
            Assert.Equal("off", Options.Parse(["--auto-hdr", "off"])!.AutoHdr);
            Assert.Null(Options.Parse(["--auto-hdr", "maybe"]));
        }

        [Fact]
        public void TheFileRecordsAutoHdrOnlyWhenNotFollow()
        {
            var none = new Dictionary<string, bool>();
            var saved = EffectiveOptions.Apply(new PlayerSettings(), Changing, none, null, null, autoHdr: "off");
            Assert.Equal("{\"autoHdr\":\"off\"}", saved.ToJson(indented: false));
            Assert.Equal("off", PlayerSettings.Parse(saved.ToJson()).AutoHdr);
            Assert.Null(EffectiveOptions.Apply(saved, Changing, none, null, null, autoHdr: "follow").AutoHdr);
            Assert.Equal("off", EffectiveOptions.Apply(saved, Changing, none, true, null).AutoHdr);
        }
    }
}
