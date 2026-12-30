#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OniMoono.Host
{
    /// The Auto HDR option (the Moono Tweaks screen's "Auto HDR" row, settings.json's "autoHdr",
    /// `--auto-hdr follow|on|off`; Windows only). Windows' Auto HDR applies to games on
    /// Microsoft's list, which has OxygenNotIncluded.exe and not OniMoono.exe, and the Graphics
    /// settings page's per-app toggle never engages for OniMoono.exe (measured 2026-11-29,
    /// Windows 11 26200). ForceAutoHDR's method (7gxycn08/ForceAutoHDR, ForceAutoHDR.py
    /// add_exe_to_reg; undocumented by Microsoft) does, from the first start, with Vulkan through
    /// the DXGI presenter and with Direct3D 11, windowed and borderless: two HKCU entries for the
    /// executable's path.
    ///
    /// - `Software\Microsoft\DirectX\UserGpuPreferences`, value named the exe's full path: the
    ///   tokens AppStatus=1 and AutoHDREnable=2097 merged into its `;`-separated text, the user's
    ///   other tokens (GpuPreference and so on) kept;
    /// - `Software\Microsoft\Direct3D\<exe name without .exe>`: Name = the exe's file name,
    ///   D3DBehaviors = BufferUpgradeOverride=1;BufferUpgradeEnable10Bit=1.
    ///
    /// follow (the default) forces them while Windows' own switch
    /// (UserGpuPreferences\DirectXUserGlobalSettings with AutoHDREnable=1) is on and removes them
    /// otherwise; on always forces; off removes. Removing takes away only our tokens, the values
    /// Moono created and the Direct3D key when it holds exactly ours. An entry with an
    /// AutoHDREnable (or AppStatus, Name, BufferUpgrade token) of the user's own, such as the
    /// Settings page's AutoHDREnable=4147, is never changed. Nothing is written when nothing
    /// changes. Windows reads the entries when the game's swap chain is made, so a change shows
    /// from the next start; the Moono Tweaks screen applies one as it saves, before its restart.
    /// HKCU only, never HKLM; failures are logged and never stop the game.
    /// tools/HdrCheck/auto-hdr-reg.ps1 is the measured reference. ARCHITECTURE §3.5 ("Auto HDR on OniMoono.exe").
    [RunsRarely("at start-up")]
    internal static class AutoHdr
    {
        public const string Follow = "follow", On = "on", Off = "off";
        public static readonly string[] Choices = [Follow, On, Off];
        public const string Default = Follow;
        public static bool IsChoice(string value) => Array.IndexOf(Choices, value) >= 0;

        /// Tests only: an HKCU subkey that stands in for `Software\Microsoft` (DirectX and
        /// Direct3D under it; Moono's own record under its OniMoono\AutoHdr), so a test never
        /// writes the real keys.
        public const string RootVariable = "ONI_MOONO_AUTO_HDR_ROOT";

        public const string GlobalName = "DirectXUserGlobalSettings";
        /// The per-app value's tokens and the Direct3D key's behaviors, as ForceAutoHDR writes them.
        public static readonly (string Key, string Value)[] AppTokens = [("AppStatus", "1"), ("AutoHDREnable", "2097")];
        public static readonly (string Key, string Value)[] BehaviorTokens = [("BufferUpgradeOverride", "1"), ("BufferUpgradeEnable10Bit", "1")];

        // ----- The `;`-separated values, as text -----

        /// The KEY=VALUE tokens of a `;`-separated value, in order (blank ones dropped).
        public static List<string> Tokens(string? value) =>
            value == null ? [] : value.Split(';').Select(t => t.Trim()).Where(t => t.Length > 0).ToList();

        static string KeyOf(string token) => token.Split('=')[0].Trim();
        static string ValueOf(string token) => token.IndexOf('=') is int eq and >= 0 ? token[(eq + 1)..].Trim() : "";
        static string Join(List<string> tokens) => tokens.Count == 0 ? "" : string.Join(";", tokens) + ";";

        /// Windows' own Auto HDR switch is on: DirectXUserGlobalSettings has AutoHDREnable=1.
        public static bool GlobalOn(string? global) =>
            Tokens(global).Any(t => KeyOf(t).Equals("AutoHDREnable", StringComparison.OrdinalIgnoreCase) && ValueOf(t) == "1");

        /// The first of `ours`' keys that `value` has with another value (the user's own), else null.
        public static string? Foreign(string? value, (string Key, string Value)[] ours)
        {
            foreach (var t in Tokens(value))
                foreach (var (key, v) in ours)
                    if (KeyOf(t).Equals(key, StringComparison.OrdinalIgnoreCase) && ValueOf(t) != v) return t;
            return null;
        }

        /// `value` with `ours` appended where missing, the other tokens kept as they are; the
        /// same text when it has them all. The caller checks Foreign first.
        public static string Merge(string? value, (string Key, string Value)[] ours)
        {
            var tokens = Tokens(value);
            bool added = false;
            foreach (var (key, v) in ours)
                if (!tokens.Any(t => KeyOf(t).Equals(key, StringComparison.OrdinalIgnoreCase)))
                {
                    tokens.Add($"{key}={v}");
                    added = true;
                }
            return added || value == null ? Join(tokens) : value;
        }

        /// `value` without the tokens that are exactly ours, the others kept; the same text when
        /// it has none of them.
        public static string Strip(string value, (string Key, string Value)[] ours)
        {
            var tokens = Tokens(value);
            int removed = tokens.RemoveAll(t => ours.Any(o => KeyOf(t).Equals(o.Key, StringComparison.OrdinalIgnoreCase) && ValueOf(t) == o.Value));
            return removed > 0 ? Join(tokens) : value;
        }

        /// Whether `value` has every one of `ours`.
        public static bool HasAll(string? value, (string Key, string Value)[] ours)
        {
            var tokens = Tokens(value);
            return ours.All(o => tokens.Any(t => KeyOf(t).Equals(o.Key, StringComparison.OrdinalIgnoreCase) && ValueOf(t) == o.Value));
        }

        // ----- The registry -----

        /// HKCU's string values, by subkey path (as Registry.CurrentUser.OpenSubKey takes it).
        internal interface IStore
        {
            /// The value's text; null when it is absent. A value that is not a string throws
            /// FormatException (it is not ours to read).
            string? Read(string key, string name);
            void Write(string key, string name, string data);
            void Delete(string key, string name);
            /// The value names under `key` (none when it is absent).
            string[] Names(string key);
            /// Removes `key` when it has no values and no subkeys.
            void DeleteKeyIfEmpty(string key);
        }

        /// Where the entries live: `microsoft` stands for Software\Microsoft, `own` for Moono's
        /// record of the per-app values it created.
        internal sealed record Keys(string Microsoft, string Own)
        {
            public string Gpu => Microsoft + @"\DirectX\UserGpuPreferences";
            public string Direct3D(string exe) => Microsoft + @"\Direct3D\" + Path.GetFileNameWithoutExtension(WindowsName(exe));
            public string Created => Own + @"\AutoHdr";

            /// The real keys, or a test's scratch key (RootVariable).
            public static Keys For(Func<string, string?> env) =>
                env(RootVariable) is { Length: > 0 } root ? new(root.TrimEnd('\\'), root.TrimEnd('\\') + @"\OniMoono") : new(@"Software\Microsoft", @"Software\OniMoono");
        }

        /// A Windows path's file name (Path.GetFileName on Linux keeps backslashes).
        static string WindowsName(string path) => path[(path.LastIndexOfAny(['\\', '/']) + 1)..];

        public enum Result { Forced, AlreadySet, Removed, NotSet, LeftAlone }

        /// The choice applied to `exe`'s entries: a line for the log ("auto hdr: ...").
        public static string Apply(string choice, string exe, IStore store, Keys keys)
        {
            string prefix = $"auto hdr: {choice}";
            try
            {
                bool globalOn = GlobalOn(store.Read(keys.Gpu, GlobalName));
                if (choice == Follow) prefix = $"auto hdr: follow (Windows' switch {(globalOn ? "on" : "off")})";
                bool force = choice == On || choice == Follow && globalOn;
                var (result, foreign) = force ? Ensure(exe, store, keys) : Remove(exe, store, keys);
                return result switch
                {
                    Result.Forced => $"{prefix}: forced for {exe}",
                    Result.AlreadySet => $"{prefix}: already set for {exe}",
                    Result.Removed => $"{prefix}: removed for {exe}",
                    Result.NotSet => $"{prefix}: not set for {exe}",
                    _ => $"{prefix}: left alone: the entry for {exe} has the user's own {foreign}",
                };
            }
            catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException or FormatException or ArgumentException or InvalidOperationException)
            {
                return $"{prefix}: not applied for {exe}: {e.GetType().Name}: {e.Message}";
            }
        }

        /// Both entries in place for `exe`, writing only what differs.
        public static (Result, string?) Ensure(string exe, IStore store, Keys keys)
        {
            string d3d = keys.Direct3D(exe), name = WindowsName(exe);
            var app = store.Read(keys.Gpu, exe);
            var appName = store.Read(d3d, "Name");
            var behaviors = store.Read(d3d, "D3DBehaviors");
            // Anything of the user's own: nothing is written at all.
            if (Foreign(app, AppTokens) is { } own) return (Result.LeftAlone, own);
            if (appName != null && !appName.Equals(name, StringComparison.OrdinalIgnoreCase)) return (Result.LeftAlone, $"Direct3D Name={appName}");
            if (Foreign(behaviors, BehaviorTokens) is { } ownBehavior) return (Result.LeftAlone, ownBehavior);

            bool changed = false;
            var merged = Merge(app, AppTokens);
            if (merged != app)
            {
                if (app == null) store.Write(keys.Created, exe, "1");
                store.Write(keys.Gpu, exe, merged);
                changed = true;
            }
            if (appName == null)
            {
                store.Write(d3d, "Name", name);
                changed = true;
            }
            var mergedBehaviors = Merge(behaviors, BehaviorTokens);
            if (mergedBehaviors != behaviors)
            {
                store.Write(d3d, "D3DBehaviors", mergedBehaviors);
                changed = true;
            }
            return (changed ? Result.Forced : Result.AlreadySet, null);
        }

        /// Our tokens and values taken away for `exe`, the user's kept.
        public static (Result, string?) Remove(string exe, IStore store, Keys keys)
        {
            string d3d = keys.Direct3D(exe), name = WindowsName(exe);
            var app = store.Read(keys.Gpu, exe);
            if (Foreign(app, AppTokens) is { } own) return (Result.LeftAlone, own);

            bool changed = false;
            if (app != null)
            {
                var stripped = Strip(app, AppTokens);
                if (stripped != app)
                {
                    if (stripped.Length == 0 && store.Read(keys.Created, exe) != null) store.Delete(keys.Gpu, exe);
                    else store.Write(keys.Gpu, exe, stripped);
                    changed = true;
                }
            }
            if (store.Read(keys.Created, exe) != null)
            {
                store.Delete(keys.Created, exe);
                store.DeleteKeyIfEmpty(keys.Created);
                store.DeleteKeyIfEmpty(keys.Own);
            }

            // The Direct3D key is per exe name: kept while another path with that name is forced
            // (another install's OniMoono.exe).
            bool sharedForce = store.Names(keys.Gpu).Any(n => !n.Equals(exe, StringComparison.OrdinalIgnoreCase)
                && WindowsName(n).Equals(name, StringComparison.OrdinalIgnoreCase) && HasAll(ReadOrNull(store, keys.Gpu, n), AppTokens));
            var appName = store.Read(d3d, "Name");
            var behaviors = store.Read(d3d, "D3DBehaviors");
            bool ourName = appName == null || appName.Equals(name, StringComparison.OrdinalIgnoreCase);
            if (!sharedForce && ourName && behaviors != null && Foreign(behaviors, BehaviorTokens) == null)
            {
                var stripped = Strip(behaviors, BehaviorTokens);
                if (stripped.Length == 0)
                {
                    store.Delete(d3d, "D3DBehaviors");
                    if (appName != null) store.Delete(d3d, "Name");
                    store.DeleteKeyIfEmpty(d3d);
                    changed = true;
                }
                else if (stripped != behaviors)
                {
                    store.Write(d3d, "D3DBehaviors", stripped);
                    changed = true;
                }
            }
            return (changed ? Result.Removed : Result.NotSet, null);
        }

        /// Another path's value, null when it is not a string.
        static string? ReadOrNull(IStore store, string key, string name)
        {
            try
            {
                return store.Read(key, name);
            }
            catch (FormatException)
            {
                return null;
            }
        }

        /// HKCU through Microsoft.Win32.Registry (Windows).
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        internal sealed class CurrentUser : IStore
        {
            public string? Read(string key, string name)
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key);
                var value = k?.GetValue(name, null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames);
                return value switch
                {
                    null => null,
                    string s => s,
                    _ => throw new FormatException($"HKCU\\{key} [{name}] is a {k!.GetValueKind(name)}, not a string"),
                };
            }

            public void Write(string key, string name, string data)
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(key, writable: true);
                k.SetValue(name, data, Microsoft.Win32.RegistryValueKind.String);
            }

            public void Delete(string key, string name)
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key, writable: true);
                k?.DeleteValue(name, throwOnMissingValue: false);
            }

            public string[] Names(string key)
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key);
                return k?.GetValueNames() ?? [];
            }

            public void DeleteKeyIfEmpty(string key)
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key))
                    if (k == null || k.ValueCount > 0 || k.SubKeyCount > 0) return;
                Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(key, throwOnMissingSubKey: false);
            }
        }

        /// A test run (`--run-home`), set at start-up (Program).
        public static bool TestRun { get; set; }

        /// The choice applied to this process's executable (Windows; null elsewhere). For the
        /// versioned install that is the entry point (versioned\OniMoono.exe, which hosts the
        /// player and owns the window); for a setup or standalone install the OniMoono.exe that
        /// runs. A test run (`--run-home`) leaves the real keys alone unless the command line
        /// gives `--auto-hdr` or RootVariable points at a scratch key.
        public static string? ApplyHere(string choice, bool fromCommandLine) => ApplyFor(choice, fromCommandLine, Environment.ProcessPath);

        /// As ApplyHere, for `exe`: the sandbox's launcher applies it for the game it starts,
        /// which can't write the registry.
        public static string? ApplyFor(string choice, bool fromCommandLine, string? exe)
        {
            if (!OperatingSystem.IsWindows()) return null;
            var keys = Keys.For(Environment.GetEnvironmentVariable);
            if (TestRun && !fromCommandLine && Environment.GetEnvironmentVariable(RootVariable) is not { Length: > 0 })
                return $"auto hdr: {choice}: not applied in a test run (--run-home); --auto-hdr or {RootVariable} applies it";
            if (exe is not { Length: > 0 }) return $"auto hdr: {choice}: not applied: the process's executable is unknown";
            return Apply(choice, exe, new CurrentUser(), keys);
        }
    }
}
