#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using OniMoono.Host.GameTweaks;

namespace OniMoono.Host
{
    /// Rows' values into the settings file, for both screens that write it: the main menu's Moono
    /// Tweaks (MoonoTweaksMenu) and the launcher's (Launcher.LauncherModel). Each value is a
    /// row's: 0 or 1 for a toggle, else the index in its Choices, or the number for a row with a Range.
    [RunsRarely("when a setting changes")]
    internal static class SettingsEdit
    {
        /// A number row's value from its field: the number in its range, 0 for an empty field; null
        /// for anything else.
        public static int? Number(string text, (int Min, int Max) range)
        {
            text = text.Trim();
            if (text.Length == 0) return 0;
            return int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) && n >= range.Min && n <= range.Max ? n : null;
        }

        /// `file` with the rows `ids` set to `values` (EffectiveOptions.Apply: a value equal to its
        /// default leaves the file). `sandboxFromCommandLine`: the sandbox row is not saved.
        public static PlayerSettings Apply(PlayerSettings file, IReadOnlyList<TweakInfo> rows, IReadOnlyList<string> ids, IReadOnlyList<int> values,
            string runningSandbox, bool sandboxFromCommandLine = false)
        {
            var tweaks = new Dictionary<string, bool>(StringComparer.Ordinal);
            bool? asyncCamera = null, splash = null, frameStats = null, hideLogPaths = null, dxgi = null, stallRepeats = null, updateCheck = null, launcher = null, largePages = null, modSafeMode = null, darkTitleBar = null, backgroundDrawLess = null;
            int? maxFrameRate = null, backgroundMaxFrameRate = null;
            string? gpu = null, renderer = null, gc = null, gcPinning = null, autoHdr = null, sandbox = null, margin = null;
            string Choice(string id, int value) => rows.First(r => r.Id == id).Choices![value];
            for (int i = 0; i < ids.Count; i++)
            {
                var (id, value) = (ids[i], values[i]);
                switch (id)
                {
                    case GameTweakNames.SplashRow: splash = value != 0; break;
                    case GameTweakNames.FrameStatsRow: frameStats = value != 0; break;
                    case GameTweakNames.LogPathsRow: hideLogPaths = value != 0; break;
                    case GameTweakNames.GpuRow: gpu = Choice(id, value); break;
                    case GameTweakNames.RendererRow: renderer = Choice(id, value); break;
                    case GameTweakNames.MaxFrameRateRow: maxFrameRate = value; break;
                    case GameTweakNames.BackgroundMaxFrameRateRow: backgroundMaxFrameRate = value; break;
                    case GameTweakNames.BackgroundDrawLessRow: backgroundDrawLess = value != 0; break;
                    case GameTweakNames.DxgiRow: dxgi = value != 0; break;
                    case GameTweakNames.AsyncCameraRow: asyncCamera = value != 0; break;
                    case GameTweakNames.SmoothCameraMarginRow: margin = Choice(id, value); break;
                    case GameTweakNames.StallRepeatsRow: stallRepeats = value != 0; break;
                    case GameTweakNames.UpdateCheckRow: updateCheck = value != 0; break;
                    case GameTweakNames.ModSafeModeRow: modSafeMode = value != 0; break;
                    case GameTweakNames.GcRow: gc = Choice(id, value); break;
                    case GameTweakNames.LargePagesRow: largePages = value != 0; break;
                    case GameTweakNames.GcPinningRow: gcPinning = Choice(id, value); break;
                    case GameTweakNames.SandboxRow: sandbox = sandboxFromCommandLine ? null : Choice(id, value); break;
                    case GameTweakNames.LauncherRow: launcher = value != 0; break;
                    case GameTweakNames.DarkTitleBarRow: darkTitleBar = value != 0; break;
                    case GameTweakNames.AutoHdrRow: autoHdr = Choice(id, value); break;
                    default: tweaks[id] = value != 0; break;
                }
            }
            return EffectiveOptions.Apply(file, GameTweakNames.OffByDefault, tweaks, splash, frameStats, hideLogPaths, gpu, renderer, dxgi, updateCheck, gc,
                stallRepeats, autoHdr, sandbox, runningSandbox, launcher, asyncCamera, margin, gcPinning, largePages, modSafeMode, darkTitleBar: darkTitleBar, maxFrameRate: maxFrameRate, backgroundMaxFrameRate: backgroundMaxFrameRate,
                backgroundDrawLess: backgroundDrawLess);
        }
    }
}
