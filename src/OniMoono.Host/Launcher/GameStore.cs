#nullable enable
using System.IO;

namespace OniMoono.Host.Launcher
{
    /// Where the game copy came from, for the launcher: Steam's (steam_api or steam_appid.txt,
    /// Launch.StandaloneLaunch.IsSteamCopy), Epic's (EOS's SDK in its plugins, or the Epic Games
    /// Launcher's .egstore folder), or neither. Only a Steam copy has the Workshop. Plain .NET (the
    /// tests compile it in).
    internal static class GameStore
    {
        public const string Steam = "Steam", Epic = "Epic", Other = "";

        public static string Of(string gameDir, bool windows)
        {
            if (Launch.StandaloneLaunch.IsSteamCopy(gameDir, windows)) return Steam;
            if (Directory.Exists(Path.Combine(gameDir, ".egstore"))) return Epic;
            var layout = OniMoono.Engine.Platform.GameLayout.Find(gameDir);
            if (layout != null)
                foreach (var name in new[] { "EOSSDK-Win64-Shipping", "EOSSDK-Linux-Shipping", "EOSSDK-Mac-Shipping" })
                    if (layout.Plugin(name, windows) != null) return Epic;
            return Other;
        }
    }
}
