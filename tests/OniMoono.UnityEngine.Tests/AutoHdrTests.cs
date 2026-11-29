#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using OniMoono.Host;
using OniMoono.Host.GameTweaks;
using Xunit;

namespace OniMoono.Tests
{
    /// The Auto HDR option (src/OniMoono.Host/AutoHdr.cs, compiled in here): the per-app and
    /// Direct3D values as text, what each choice writes and removes (an in-memory registry), and
    /// on Windows the same against a scratch HKCU key. No test touches the real
    /// Software\Microsoft\DirectX or Direct3D keys.
    public class AutoHdrTests
    {
        const string Exe = @"C:\Users\someone\AppData\Local\oni-moono\versioned\OniMoono.exe";
        const string Ours = "AppStatus=1;AutoHDREnable=2097;";
        const string Behaviors = "BufferUpgradeOverride=1;BufferUpgradeEnable10Bit=1;";

        // ----- The values as text -----

        [Fact]
        public void WindowsSwitchIsOnWithAutoHdrEnableOne()
        {
            Assert.True(AutoHdr.GlobalOn("SwapEffectUpgradeEnable=1;AutoHDREnable=1;"));
            Assert.True(AutoHdr.GlobalOn("AutoHDREnable=1"));
            Assert.False(AutoHdr.GlobalOn("SwapEffectUpgradeEnable=1;AutoHDREnable=0;"));
            Assert.False(AutoHdr.GlobalOn("SwapEffectUpgradeEnable=1;"));
            Assert.False(AutoHdr.GlobalOn(""));
            Assert.False(AutoHdr.GlobalOn(null));
        }

        [Fact]
        public void MergeAddsOurTokensAndKeepsTheUsers()
        {
            Assert.Equal(Ours, AutoHdr.Merge(null, AutoHdr.AppTokens));
            Assert.Equal("GpuPreference=2;AppStatus=1;AutoHDREnable=2097;", AutoHdr.Merge("GpuPreference=2;", AutoHdr.AppTokens));
            Assert.Equal("SwapEffectUpgradeEnable=1;GpuPreference=2;AppStatus=1;AutoHDREnable=2097;", AutoHdr.Merge("SwapEffectUpgradeEnable=1;GpuPreference=2", AutoHdr.AppTokens));
            // Already there: the same text, so nothing is written.
            const string set = "GpuPreference=2;AutoHDREnable=2097;AppStatus=1;";
            Assert.Same(set, AutoHdr.Merge(set, AutoHdr.AppTokens));
            Assert.Equal(Behaviors, AutoHdr.Merge(null, AutoHdr.BehaviorTokens));
        }

        [Fact]
        public void TheUsersOwnAutoHdrEnableIsForeign()
        {
            // The Settings page's per-app toggle.
            Assert.Equal("AutoHDREnable=4147", AutoHdr.Foreign("SwapEffectUpgradeEnable=1;AutoHDREnable=4147;GpuPreference=2;", AutoHdr.AppTokens));
            Assert.Equal("AppStatus=0", AutoHdr.Foreign("AppStatus=0;", AutoHdr.AppTokens));
            Assert.Null(AutoHdr.Foreign("GpuPreference=2;" + Ours, AutoHdr.AppTokens));
            Assert.Null(AutoHdr.Foreign(null, AutoHdr.AppTokens));
        }

        [Fact]
        public void StripRemovesOnlyOurExactTokens()
        {
            Assert.Equal("GpuPreference=2;", AutoHdr.Strip("GpuPreference=2;" + Ours, AutoHdr.AppTokens));
            Assert.Equal("", AutoHdr.Strip(Ours, AutoHdr.AppTokens));
            Assert.Equal("AutoHDREnable=4147;", AutoHdr.Strip("AppStatus=1;AutoHDREnable=4147;", AutoHdr.AppTokens));
            const string none = "GpuPreference=1;";
            Assert.Same(none, AutoHdr.Strip(none, AutoHdr.AppTokens));
            Assert.Equal("", AutoHdr.Strip(Behaviors, AutoHdr.BehaviorTokens));
        }

        // ----- The choices, on an in-memory registry -----

        sealed class Memory : AutoHdr.IStore
        {
            public readonly SortedDictionary<string, SortedDictionary<string, string>> Keys = new(StringComparer.OrdinalIgnoreCase);
            public int Writes;
            public string? Read(string key, string name) => Keys.TryGetValue(key, out var k) && k.TryGetValue(name, out var v) ? v : null;
            public void Write(string key, string name, string data)
            {
                if (!Keys.TryGetValue(key, out var k)) Keys[key] = k = new(StringComparer.OrdinalIgnoreCase);
                k[name] = data;
                Writes++;
            }
            public void Delete(string key, string name)
            {
                if (Keys.TryGetValue(key, out var k)) k.Remove(name);
                Writes++;
            }
            public string[] Names(string key) => Keys.TryGetValue(key, out var k) ? k.Keys.ToArray() : [];
            public void DeleteKeyIfEmpty(string key)
            {
                if (Keys.TryGetValue(key, out var k) && k.Count == 0 && !Keys.Keys.Any(n => n.StartsWith(key + @"\", StringComparison.OrdinalIgnoreCase))) Keys.Remove(key);
            }
        }

        static readonly AutoHdr.Keys Real = AutoHdr.Keys.For(_ => null);
        static string Gpu => Real.Gpu;
        static string D3d => Real.Direct3D(Exe);

        static Memory WithGlobal(bool on)
        {
            var m = new Memory();
            m.Write(Gpu, AutoHdr.GlobalName, on ? "SwapEffectUpgradeEnable=1;AutoHDREnable=1;" : "SwapEffectUpgradeEnable=1;");
            m.Writes = 0;
            return m;
        }

        [Fact]
        public void TheKeysAreForceAutoHdrs()
        {
            Assert.Equal(@"Software\Microsoft\DirectX\UserGpuPreferences", Gpu);
            Assert.Equal(@"Software\Microsoft\Direct3D\OniMoono", D3d);
            var scratch = AutoHdr.Keys.For(n => n == AutoHdr.RootVariable ? @"Software\OniMoonoTests\x\" : null);
            Assert.Equal(@"Software\OniMoonoTests\x\DirectX\UserGpuPreferences", scratch.Gpu);
            Assert.Equal(@"Software\OniMoonoTests\x\Direct3D\OniMoono", scratch.Direct3D(Exe));
            Assert.Equal(@"Software\OniMoonoTests\x\OniMoono\AutoHdr", scratch.Created);
        }

        [Fact]
        public void FollowForcesWhileWindowsSwitchIsOnThenRemoves()
        {
            var m = WithGlobal(on: true);
            Assert.Equal($"auto hdr: follow (Windows' switch on): forced for {Exe}", AutoHdr.Apply(AutoHdr.Follow, Exe, m, Real));
            Assert.Equal(Ours, m.Read(Gpu, Exe));
            Assert.Equal("OniMoono.exe", m.Read(D3d, "Name"));
            Assert.Equal(Behaviors, m.Read(D3d, "D3DBehaviors"));
            // The next start writes nothing.
            int writes = m.Writes;
            Assert.Equal($"auto hdr: follow (Windows' switch on): already set for {Exe}", AutoHdr.Apply(AutoHdr.Follow, Exe, m, Real));
            Assert.Equal(writes, m.Writes);

            m.Write(Gpu, AutoHdr.GlobalName, "SwapEffectUpgradeEnable=1;AutoHDREnable=0;");
            Assert.Equal($"auto hdr: follow (Windows' switch off): removed for {Exe}", AutoHdr.Apply(AutoHdr.Follow, Exe, m, Real));
            Assert.Null(m.Read(Gpu, Exe));
            Assert.False(m.Keys.ContainsKey(D3d));
            Assert.False(m.Keys.ContainsKey(Real.Created));
            Assert.False(m.Keys.ContainsKey(Real.Own));
            writes = m.Writes;
            Assert.Equal($"auto hdr: follow (Windows' switch off): not set for {Exe}", AutoHdr.Apply(AutoHdr.Follow, Exe, m, Real));
            Assert.Equal(writes, m.Writes);
        }

        [Fact]
        public void OnForcesWithWindowsSwitchOffAndOffRemoves()
        {
            var m = WithGlobal(on: false);
            Assert.Equal($"auto hdr: on: forced for {Exe}", AutoHdr.Apply(AutoHdr.On, Exe, m, Real));
            Assert.Equal(Ours, m.Read(Gpu, Exe));
            Assert.Equal($"auto hdr: off: removed for {Exe}", AutoHdr.Apply(AutoHdr.Off, Exe, m, Real));
            Assert.Null(m.Read(Gpu, Exe));
            Assert.False(m.Keys.ContainsKey(D3d));
            // No global value at all counts as off.
            Assert.Equal($"auto hdr: follow (Windows' switch off): not set for {Exe}", AutoHdr.Apply(AutoHdr.Follow, Exe, new Memory(), Real));
        }

        [Fact]
        public void TheUsersOtherTokensStay()
        {
            var m = WithGlobal(on: true);
            m.Write(Gpu, Exe, "GpuPreference=2;");
            AutoHdr.Apply(AutoHdr.On, Exe, m, Real);
            Assert.Equal("GpuPreference=2;" + Ours, m.Read(Gpu, Exe));
            Assert.Equal($"auto hdr: off: removed for {Exe}", AutoHdr.Apply(AutoHdr.Off, Exe, m, Real));
            // Moono did not create the value: it stays, with the user's token.
            Assert.Equal("GpuPreference=2;", m.Read(Gpu, Exe));
            Assert.False(m.Keys.ContainsKey(D3d));
        }

        [Fact]
        public void TheSettingsPagesOwnEntryIsLeftAlone()
        {
            const string page = "SwapEffectUpgradeEnable=1;AutoHDREnable=4147;GpuPreference=2;";
            foreach (var choice in AutoHdr.Choices)
            {
                var m = WithGlobal(on: true);
                m.Write(Gpu, Exe, page);
                m.Writes = 0;
                Assert.Equal($"auto hdr: {(choice == AutoHdr.Follow ? "follow (Windows' switch on)" : choice)}: left alone: the entry for {Exe} has the user's own AutoHDREnable=4147",
                    AutoHdr.Apply(choice, Exe, m, Real));
                Assert.Equal(page, m.Read(Gpu, Exe));
                Assert.Equal(0, m.Writes);
            }
        }

        [Fact]
        public void ADirect3DKeyOfTheUsersIsLeftAlone()
        {
            var m = WithGlobal(on: true);
            m.Write(D3d, "Name", "OniMoono.exe");
            m.Write(D3d, "D3DBehaviors", "BufferUpgradeOverride=0;");
            m.Writes = 0;
            Assert.EndsWith("has the user's own BufferUpgradeOverride=0", AutoHdr.Apply(AutoHdr.On, Exe, m, Real));
            Assert.Equal(0, m.Writes);
            Assert.Null(m.Read(Gpu, Exe));
            // Off: our per-app tokens go, the user's Direct3D key stays.
            m.Write(Gpu, Exe, Ours);
            Assert.Equal($"auto hdr: off: removed for {Exe}", AutoHdr.Apply(AutoHdr.Off, Exe, m, Real));
            Assert.Equal("BufferUpgradeOverride=0;", m.Read(D3d, "D3DBehaviors"));
            Assert.Equal("OniMoono.exe", m.Read(D3d, "Name"));
        }

        [Fact]
        public void TheDirect3DKeyStaysWhileAnotherInstallIsForced()
        {
            const string other = @"D:\Games\Moono\OniMoono.exe";
            var m = WithGlobal(on: false);
            AutoHdr.Apply(AutoHdr.On, Exe, m, Real);
            AutoHdr.Apply(AutoHdr.On, other, m, Real);
            AutoHdr.Apply(AutoHdr.Off, Exe, m, Real);
            Assert.Null(m.Read(Gpu, Exe));
            Assert.Equal(Ours, m.Read(Gpu, other));
            Assert.Equal(Behaviors, m.Read(D3d, "D3DBehaviors"));
            AutoHdr.Apply(AutoHdr.Off, other, m, Real);
            Assert.False(m.Keys.ContainsKey(D3d));
        }

        [Fact]
        public void AFailedWriteIsLoggedAndNeverThrows()
        {
            var store = new Throwing();
            Assert.Equal($"auto hdr: on: not applied for {Exe}: UnauthorizedAccessException: denied", AutoHdr.Apply(AutoHdr.On, Exe, store, Real));
        }

        sealed class Throwing : AutoHdr.IStore
        {
            public string? Read(string key, string name) => null;
            public void Write(string key, string name, string data) => throw new UnauthorizedAccessException("denied");
            public void Delete(string key, string name) => throw new UnauthorizedAccessException("denied");
            public string[] Names(string key) => [];
            public void DeleteKeyIfEmpty(string key) { }
        }

        // ----- The screen's row -----

        [Fact]
        public void TheRowIsWindowsOnlyWithThreeChoices()
        {
            var row = GameTweakNames.Rows.Single(r => r.Id == GameTweakNames.AutoHdrRow);
            Assert.True(row.WindowsOnly);
            Assert.False(row.IsTweak);
            Assert.Equal(["follow", "on", "off"], row.Choices!);
            Assert.Equal("--auto-hdr follow|on|off", row.LaunchOption);
            Assert.Equal("Windows", TweakStrings.All.Single(s => s.Key == TweakStrings.ChoiceKey(row, "follow")).English);
            var o = EffectiveOptions.Resolve([], [], [], null, false, new PlayerSettings(), commandLineAutoHdr: "off");
            Assert.Equal((2, true, 0), TweakRowState.Of(row, o, new PlayerSettings()));
        }

        // ----- Windows: a scratch HKCU key -----

        [Fact]
        public void TheRegistryRoundTripsOnAScratchKey()
        {
            if (!OperatingSystem.IsWindows())
            {
                Assert.Skip("Windows only (the registry)");
                return;
            }
            var root = @"Software\OniMoonoTests\auto-hdr-" + Guid.NewGuid().ToString("N");
            var keys = AutoHdr.Keys.For(n => n == AutoHdr.RootVariable ? root : null);
            Assert.StartsWith(root + @"\", keys.Gpu);
            Assert.StartsWith(root + @"\", keys.Direct3D(Exe));
            Assert.StartsWith(root + @"\", keys.Created);
            var store = new AutoHdr.CurrentUser();
            try
            {
                store.Write(keys.Gpu, AutoHdr.GlobalName, "AutoHDREnable=1;");
                store.Write(keys.Gpu, Exe, "GpuPreference=2;");
                Assert.Equal($"auto hdr: follow (Windows' switch on): forced for {Exe}", AutoHdr.Apply(AutoHdr.Follow, Exe, store, keys));
                Assert.Equal("GpuPreference=2;" + Ours, store.Read(keys.Gpu, Exe));
                Assert.Equal(Behaviors, store.Read(keys.Direct3D(Exe), "D3DBehaviors"));
                Assert.Equal($"auto hdr: follow (Windows' switch on): already set for {Exe}", AutoHdr.Apply(AutoHdr.Follow, Exe, store, keys));
                Assert.Equal($"auto hdr: off: removed for {Exe}", AutoHdr.Apply(AutoHdr.Off, Exe, store, keys));
                Assert.Equal("GpuPreference=2;", store.Read(keys.Gpu, Exe));
                Assert.Null(store.Read(keys.Direct3D(Exe), "Name"));
                using var d3d = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(keys.Direct3D(Exe));
                Assert.Null(d3d);
            }
            finally
            {
                Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
                using var parent = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\OniMoonoTests");
                if (parent is { SubKeyCount: 0, ValueCount: 0 }) Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(@"Software\OniMoonoTests", throwOnMissingSubKey: false);
            }
        }
    }
}
