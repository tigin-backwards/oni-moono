#nullable enable
using System;
using OniMoono.Host.GameTweaks;

namespace OniMoono.Host
{
    /// What the Moono Tweaks screen shows on a row (MoonoTweaksMenu), from the resolved options
    /// and the settings file.
    internal static class TweakRowState
    {
        /// A row's value (0 or 1, or the index in its Choices), whether it is locked (the command
        /// line set it) and its default.
        public static (int Value, bool Locked, int Default) Of(TweakInfo row, EffectiveOptions effective, PlayerSettings file)
        {
            static int Flag(bool on) => on ? 1 : 0;
            return row.Id switch
            {
                GameTweakNames.SplashRow => (Flag(effective.Splash == "moo"), effective.SplashSource == OptionSource.CommandLine, Flag(EffectiveOptions.DefaultSplash == "moo")),
                GameTweakNames.FrameStatsRow => (Flag(effective.FrameStats), effective.FrameStatsSource == OptionSource.CommandLine, 0),
                GameTweakNames.LogPathsRow => (Flag(effective.HideLogPaths), effective.LogPathsSource == OptionSource.CommandLine, Flag(EffectiveOptions.DefaultLogPaths == "hidden")),
                GameTweakNames.GpuRow => Choice(row, effective.Gpu, effective.GpuSource == OptionSource.CommandLine, file.Gpu, EffectiveOptions.DefaultGpu),
                GameTweakNames.RendererRow => Choice(row, effective.Renderer, effective.RendererSource == OptionSource.CommandLine, file.Renderer, EffectiveOptions.DefaultRenderer),
                GameTweakNames.DxgiRow => (Flag(effective.Dxgi), effective.DxgiSource == OptionSource.CommandLine, Flag(EffectiveOptions.DefaultDxgi)),
                GameTweakNames.AsyncCameraRow => (Flag(effective.AsyncCamera), effective.AsyncCameraSource == OptionSource.CommandLine, Flag(EffectiveOptions.DefaultAsyncCamera)),
                GameTweakNames.SmoothCameraMarginRow => Choice(row, effective.SmoothCameraMargin, effective.SmoothCameraMarginSource == OptionSource.CommandLine,
                    file.SmoothCameraMargin, EffectiveOptions.DefaultSmoothCameraMargin),
                GameTweakNames.StallRepeatsRow => (Flag(effective.StallRepeats), effective.StallRepeatsSource == OptionSource.CommandLine, Flag(EffectiveOptions.DefaultStallRepeats)),
                GameTweakNames.UpdateCheckRow => (Flag(effective.UpdateCheck), false, Flag(EffectiveOptions.DefaultUpdateCheck)),
                GameTweakNames.ModSafeModeRow => (Flag(effective.ModSafeMode), false, Flag(EffectiveOptions.DefaultModSafeMode)),
                GameTweakNames.GcRow => Choice(row, effective.Gc, effective.GcSource == OptionSource.CommandLine, file.Gc, EffectiveOptions.DefaultGc),
                GameTweakNames.LargePagesRow => (Flag(effective.LargePages), effective.LargePagesSource == OptionSource.CommandLine, Flag(EffectiveOptions.DefaultLargePages)),
                GameTweakNames.GcPinningRow => Choice(row, effective.GcPinning, effective.GcPinningSource == OptionSource.CommandLine, file.GcPinning, EffectiveOptions.DefaultGcPinning),
                // Chosen in the launcher only: the game shows the level it runs at.
                GameTweakNames.SandboxRow => (Math.Max(0, Array.IndexOf(row.Choices!, effective.Sandbox)), true, Array.IndexOf(row.Choices!, EffectiveOptions.DefaultSandbox)),
                // The sandbox needs the launcher: on and locked while the game runs in it.
                GameTweakNames.LauncherRow => (Flag(effective.Launcher || SandboxOn(effective)), effective.LauncherSource == OptionSource.CommandLine || SandboxOn(effective), Flag(EffectiveOptions.DefaultLauncher)),
                GameTweakNames.DarkTitleBarRow => (Flag(effective.DarkTitleBar), false, Flag(EffectiveOptions.DefaultDarkTitleBar)),
                GameTweakNames.AutoHdrRow => Choice(row, effective.AutoHdr, effective.AutoHdrSource == OptionSource.CommandLine, file.AutoHdr, EffectiveOptions.DefaultAutoHdr),
                var name => (Flag(effective.Tweaks[name].On), effective.Tweaks[name].Source == OptionSource.CommandLine,
                    Flag(EffectiveOptions.DefaultOn(name, GameTweakNames.OffByDefault))),
            };
        }

        /// Why the smooth camera is off on this system whatever was asked, or null. macOS: off until
        /// it has a native display thread, as on Linux and Windows, and has been tested there (the
        /// managed Metal presenter's camera stays in for that; ONI_METAL_SMOOTH_CAMERA=1 runs it,
        /// for development). Its row is not shown there (TweakInfo.OnlyOn).
        public static string? AsyncCameraUnavailable(bool macOS, string? metalOverride) =>
            macOS && metalOverride != "1" ? "not available on macOS yet" : null;

        /// The async camera needs Vulkan (on Windows with Direct3D presentation) or Metal. In the
        /// game, `capable` says whether the running renderer's presenter can show it
        /// (AsyncCamera.Capable); in the launcher (null) the choices tell: OpenGL or Direct3D 11
        /// chosen, or on Windows Direct3D presentation off.
        public static bool AsyncCameraBlocked(EffectiveOptions effective, bool? capable)
        {
            if (capable is { } running) return !running;
            if (OperatingSystem.IsMacOS()) return false;
            return effective.Renderer is OniMoono.Desktop.Renderers.OpenGl or OniMoono.Desktop.Renderers.D3d11
                || (OperatingSystem.IsWindows() && !effective.Dxgi);
        }

        /// The row `row` requires (TweakInfo.Requires) while it is off, as `valueOf` gives a row's
        /// value by its ID (the in-game screen's shown value, the launcher's state): `row` then
        /// shows grayed out, "Needs" and that row's title, its own value kept. Null otherwise.
        public static TweakInfo? NeedsRow(TweakInfo row, Func<TweakInfo, int> valueOf)
        {
            if (row.Requires == null) return null;
            var needed = Array.Find(GameTweakNames.Rows, r => r.Id == row.Requires)!;
            int value = valueOf(needed);
            return RequiredValue(row) is var wanted && (wanted < 0 ? value == 0 : value != wanted) ? needed : null;
        }

        /// The value of its required row a row needs: -1 for a toggle's on, else the index of
        /// RequiresChoice in that row's choices.
        public static int RequiredValue(TweakInfo row)
        {
            if (row.RequiresChoice == null) return -1;
            var needed = Array.Find(GameTweakNames.Rows, r => r.Id == row.Requires)!;
            return Array.IndexOf(needed.Choices!, row.RequiresChoice);
        }

        /// For the in-game screen: each row's required row as its index in `rows`, -1 for none.
        public static int[] RequiredIndexes(TweakInfo[] rows) =>
            Array.ConvertAll(rows, r => r.Requires == null ? -1 : Array.FindIndex(rows, n => n.Id == r.Requires));

        /// For the in-game screen: each row's RequiredValue (-1 for none, or a toggle's on).
        public static int[] RequiredValues(TweakInfo[] rows) => Array.ConvertAll(rows, RequiredValue);

        static bool SandboxOn(EffectiveOptions effective) => effective.Sandbox != EffectiveOptions.DefaultSandbox;

        /// Why a row is locked when the launch options didn't lock it (the screen's label and
        /// tooltip): "launcher" for the sandbox, which the launcher sets; "needs-launcher" for the
        /// sandbox while the launcher is off; "sandbox" for the launcher while the sandbox needs
        /// it; "renderer" for the async camera when the renderer can't present it
        /// (AsyncCameraBlocked); "" otherwise.
        public static string LockedBy(TweakInfo row, EffectiveOptions effective, bool? asyncCameraCapable = null) => row.Id switch
        {
            GameTweakNames.AsyncCameraRow when AsyncCameraBlocked(effective, asyncCameraCapable) => "renderer",
            GameTweakNames.SandboxRow when effective.SandboxSource == OptionSource.CommandLine => "",
            GameTweakNames.SandboxRow => effective.Launcher || SandboxOn(effective) ? "launcher" : "needs-launcher",
            GameTweakNames.LauncherRow when SandboxOn(effective) && effective.LauncherSource != OptionSource.CommandLine => "sandbox",
            _ => "",
        };

        /// A choice row's state. A running value that is not one of the row's choices (a renderer
        /// the command line chose that the screen does not offer) shows locked, at what the
        /// settings file keeps (else the default), so the screen neither breaks nor saves a value
        /// the player did not choose there.
        static (int Value, bool Locked, int Default) Choice(TweakInfo row, string value, bool locked, string? saved, string defaultValue)
        {
            int byDefault = Array.IndexOf(row.Choices!, defaultValue);
            int i = Array.IndexOf(row.Choices!, value);
            if (i >= 0) return (i, locked, byDefault);
            int kept = saved == null ? -1 : Array.IndexOf(row.Choices!, saved);
            return (kept >= 0 ? kept : byDefault, true, byDefault);
        }
    }
}
