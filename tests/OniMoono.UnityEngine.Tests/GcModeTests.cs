using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using OniMoono.Host;
using OniMoono.Host.GameTweaks;
using Xunit;

namespace OniMoono.Tests
{
    /// The garbage collection option (src/OniMoono.Host/GcMode.cs, compiled in here): what the
    /// host does with the runtime's GC as it started, and what the log says.
    public class GcModeTests
    {
        static Func<string, string> Env(params (string Name, string Value)[] variables)
            => name => variables.FirstOrDefault(v => v.Name == name).Value;

        [Theory]
        [InlineData("fast", true, true, "Applied")]
        [InlineData("low-memory", false, true, "Applied")]
        // Linux and macOS start again with the other GC; Windows' exe sets it before the runtime.
        [InlineData("low-memory", true, true, "Relaunch")]
        [InlineData("fast", false, true, "Relaunch")]
        [InlineData("low-memory", true, false, "NotApplied")]
        public void ThePlanFollowsTheChoiceAndTheRuntime(string choice, bool isServer, bool canRelaunch, string expected)
            => Assert.Equal(expected, GcMode.Plan(choice, isServer, Env(), canRelaunch).ToString());

        [Fact]
        public void TheUsersVariableWinsAndIsNamed()
        {
            var env = Env(("DOTNET_gcServer", "1"));
            Assert.Equal(GcMode.Outcome.Environment, GcMode.Plan("low-memory", true, env, canRelaunch: true));
            Assert.Equal("DOTNET_gcServer=1", GcMode.UserVariable(env));
            Assert.Equal("COMPlus_gcServer=0", GcMode.UserVariable(Env(("COMPlus_gcServer", "0"))));
            Assert.Contains("DOTNET_gcServer=1 in the environment wins over the gc option (low-memory, the settings file)",
                GcMode.LogLine("Server GC", "low-memory", "the settings file", GcMode.Outcome.Environment, env));
        }

        [Fact]
        public void ARunStartedAgainNeverStartsAgain()
        {
            // Its DOTNET_gcServer is the host's own, not the user's.
            var env = Env(("ONI_MOONO_GC_RELAUNCH", "low-memory"), ("DOTNET_gcServer", "0"));
            Assert.Null(GcMode.UserVariable(env));
            Assert.Equal(GcMode.Outcome.Relaunched, GcMode.Plan("low-memory", false, env, canRelaunch: true));
            Assert.Equal(GcMode.Outcome.NotApplied, GcMode.Plan("low-memory", true, env, canRelaunch: true));
        }

        [Fact]
        public void TheRelaunchEnvironmentKeepsTheRestAndSetsTheVariables()
        {
            var current = new Hashtable { ["PATH"] = "/usr/bin", ["DOTNET_gcServer"] = "1" };
            var env = GcMode.RelaunchEnvironment(current, "low-memory");
            Assert.Equal(["DOTNET_gcServer=0", "ONI_MOONO_GC_RELAUNCH=low-memory", "PATH=/usr/bin"], env);
            Assert.Contains("DOTNET_gcServer=1", GcMode.RelaunchEnvironment(current, "fast"));
        }

        [Fact]
        public void TheLogNamesTheGcByItsTechnicalName()
        {
            var datas = new Dictionary<string, object> { ["ServerGC"] = true, ["ConcurrentGC"] = true, ["HeapCount"] = 16, ["GCDynamicAdaptationMode"] = 1 };
            Assert.Equal("Server GC with DATAS (up to 16 heaps), concurrent", GcMode.Describe(true, datas));
            var capped = new Dictionary<string, object> { ["ServerGC"] = true, ["ConcurrentGC"] = true, ["HeapCount"] = 4, ["GCDynamicAdaptationMode"] = 0 };
            Assert.Equal("Server GC with 4 heaps (DATAS off), concurrent", GcMode.Describe(true, capped));
            var workstation = new Dictionary<string, object> { ["ServerGC"] = false, ["ConcurrentGC"] = true, ["HeapCount"] = 1 };
            Assert.Equal("Workstation concurrent GC", GcMode.Describe(false, workstation));
            Assert.Equal("gc: Workstation concurrent GC: the gc option is low-memory (the command line); started again with DOTNET_gcServer=0 to apply it",
                GcMode.LogLine("Workstation concurrent GC", "low-memory", "the command line", GcMode.Outcome.Relaunched, Env()));
            Assert.Equal("gc config: ConcurrentGC=True, HeapCount=4", GcMode.ConfigLine(new Dictionary<string, object> { ["HeapCount"] = 4, ["ConcurrentGC"] = true }));
            var pinned = new Dictionary<string, object> { ["NoAffinitize"] = false };
            var unpinned = new Dictionary<string, object> { ["NoAffinitize"] = true };
            Assert.Equal("; GC threads pinned to processors (cpu: 8 cores in 1 efficiency class)", GcMode.PinningNote(true, pinned, "8 cores in 1 efficiency class", null, "default", Env()));
            Assert.Equal("; GC threads not pinned (DOTNET_GCNoAffinitize=1 in the environment)",
                GcMode.PinningNote(true, unpinned, "8 cores in 1 efficiency class", "on", "the settings file", Env(("DOTNET_GCNoAffinitize", "1"))));
            Assert.Equal("", GcMode.PinningNote(true, pinned, null, null, "default", Env()));
            Assert.Equal("", GcMode.PinningNote(false, unpinned, "24 cores in 2 efficiency classes", "auto", "default", Env()));
            Assert.Equal("processors: 2 logical for this process (the game starts one job thread fewer); thread pool starts 2 workers at once, "
                + "game tweak loops use up to 1 of them, draw recording 0 helper threads", GcMode.ProcessorsLine(2, 2, 1, 0));
            Assert.EndsWith("draw recording 1 helper thread", GcMode.ProcessorsLine(4, 4, 3, 1));
        }

        /// The GC thread pinning option (crash-repo #2, #183): each choice on a hybrid CPU and
        /// on one that is not, as the hosts decide it (host.c, host_linux.c) and as the gc config
        /// line says it.
        [Theory]
        [InlineData("on", false, false, "; GC threads pinned to processors (the gc-pinning option is on (the settings file); cpu: 8 cores in 1 efficiency class)")]
        [InlineData("on", true, false, "; GC threads pinned to processors (the gc-pinning option is on (the settings file); cpu: 24 cores in 2 efficiency classes)")]
        [InlineData("auto", false, false, "; GC threads pinned to processors (the gc-pinning option is auto (the settings file): not a hybrid CPU, 8 cores in 1 efficiency class)")]
        [InlineData("auto", true, true, "; GC threads not pinned (the gc-pinning option is auto (the settings file): a hybrid CPU, 24 cores in 2 efficiency classes)")]
        [InlineData("off", false, true, "; GC threads not pinned (the gc-pinning option is off (the settings file); cpu: 8 cores in 1 efficiency class)")]
        [InlineData("off", true, true, "; GC threads not pinned (the gc-pinning option is off (the settings file); cpu: 24 cores in 2 efficiency classes)")]
        public void PinningFollowsTheChoiceAndTheCpu(string choice, bool hybrid, bool unpins, string note)
        {
            Assert.Equal(unpins, GcMode.Unpins(choice, hybrid));
            var config = new Dictionary<string, object> { ["NoAffinitize"] = unpins };
            string cpu = hybrid ? "24 cores in 2 efficiency classes" : "8 cores in 1 efficiency class";
            Assert.Equal(note, GcMode.PinningNote(true, config, cpu, choice, "the settings file", Env()));
        }

        [Fact]
        public void ThePinningOptionIsReadAndSavedAsTheGcOptionIs()
        {
            Assert.Equal(["auto", "on", "off"], GcMode.PinningChoices);
            Assert.Equal("auto", EffectiveOptions.DefaultGcPinning);
            var file = PlayerSettings.Parse("""{ "gcPinning": "off" }""");
            Assert.Equal("off", file.GcPinning);
            Assert.Throws<FormatException>(() => PlayerSettings.Parse("""{ "gcPinning": "sometimes" }"""));
            var o = EffectiveOptions.Resolve([], [], [], null, false, file);
            Assert.Equal(("off", OptionSource.SettingsFile), (o.GcPinning, o.GcPinningSource));
            o = EffectiveOptions.Resolve([], [], [], null, false, file, commandLineGcPinning: "on");
            Assert.Equal(("on", OptionSource.CommandLine), (o.GcPinning, o.GcPinningSource));
            Assert.Equal(("auto", OptionSource.Default), (EffectiveOptions.Resolve([], [], [], null, false, new PlayerSettings()) is var d ? (d.GcPinning, d.GcPinningSource) : default));
            Assert.Contains("gc pinning off (the settings file)", EffectiveOptions.Resolve([], [], [], null, false, file).Describe());
            // The default leaves the file; the others are kept under "gcPinning", as OniMoono.exe scans for it.
            var row = GameTweakNames.Rows.Single(r => r.Id == GameTweakNames.GcPinningRow);
            Assert.Null(SettingsEdit.Apply(file, [row], [row.Id], [Array.IndexOf(row.Choices!, "auto")], "off").GcPinning);
            var on = SettingsEdit.Apply(new PlayerSettings(), [row], [row.Id], [Array.IndexOf(row.Choices!, "on")], "off");
            Assert.Contains("\"gcPinning\":\"on\"", on.ToJson(indented: false));
            Assert.Equal("off", Options.Parse(["--gc-pinning", "off"])!.GcPinning);
        }

        [Fact]
        public void ThePinningRowNeedsFastGarbageCollection()
        {
            var gc = GameTweakNames.Rows.Single(r => r.Id == GameTweakNames.GcRow);
            var row = GameTweakNames.Rows.Single(r => r.Id == GameTweakNames.GcPinningRow);
            Assert.Equal("--gc-pinning auto|on|off", row.LaunchOption);
            Assert.False(row.IsTweak);
            Assert.Equal(GameTweakNames.OptionsSystem, row.Group);
            Assert.Equal(["linux", "windows"], row.OnlyOn);
            Assert.Equal(0, TweakRowState.RequiredValue(row));
            // Fast (index 0): changeable; low memory: grayed out, "Needs Garbage collection set to fast".
            Assert.Null(TweakRowState.NeedsRow(row, r => r == gc ? Array.IndexOf(gc.Choices!, GcMode.Fast) : 0));
            Assert.Same(gc, TweakRowState.NeedsRow(row, r => r == gc ? Array.IndexOf(gc.Choices!, GcMode.LowMemory) : 0));
            Assert.Equal([-1, 0], TweakRowState.RequiredValues([gc, row]));
            Assert.Equal([-1, 0], TweakRowState.RequiredIndexes([gc, row]));
            foreach (var text in new[] { row.Title, row.Effect, row.Detail })
                Assert.DoesNotContain("server", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Only with Fast garbage collection", row.Detail);
        }

        [Fact]
        public void TheRowOffersFastFirstWithoutTechnicalNames()
        {
            var row = GameTweakNames.Rows.Single(r => r.Id == GameTweakNames.GcRow);
            Assert.Equal(["fast", "low-memory"], row.Choices);
            Assert.Equal("--gc fast|low-memory", row.LaunchOption);
            Assert.False(row.IsTweak);
            Assert.Equal(GameTweakNames.OptionsSystem, row.Group);
            // Players who read "server" may turn it off thinking it's not for them.
            foreach (var text in new[] { row.Title, row.Effect, row.Detail, row.LaunchOption })
            {
                Assert.DoesNotContain("server", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("workstation", text, StringComparison.OrdinalIgnoreCase);
            }
            Assert.Equal("low memory", TweakStrings.All.Single(s => s.Key == TweakStrings.ChoiceKey(row, "low-memory")).English);
        }

        [Fact]
        public void TheRuntimeHereHasTheSettingsTheLogReads()
        {
            // GC.GetConfigurationVariables names what Describe reads (on any GC).
            var config = GC.GetConfigurationVariables();
            Assert.True(config.ContainsKey("ConcurrentGC"));
            Assert.True(config.ContainsKey("HeapCount"));
            Assert.True(config.ContainsKey("GCDynamicAdaptationMode"));
        }
    }
}
