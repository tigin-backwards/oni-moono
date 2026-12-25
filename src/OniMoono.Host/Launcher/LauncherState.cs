#nullable enable
using System;
using System.IO;
using System.Text.Json.Nodes;

namespace OniMoono.Host.Launcher
{
    /// The launcher's own choices that aren't the game's or Moono's settings (the Mods list's
    /// sort, the window's place): oni-moono/launcher-state.json beside settings.json, written whole.
    internal static class LauncherState
    {
        public static ModsModel.ModSort ModSort = ModsModel.ModSort.NameAscending;
        /// The window as last closed: null before the first time.
        public static WindowPlace? Window;
        static bool read;

        static string PathIn(string persistent) => Path.Combine(persistent, "oni-moono", "launcher-state.json");

        public static void Read(string persistent)
        {
            if (read) return;
            read = true;
            try
            {
                var path = PathIn(persistent);
                if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject o) return;
                if (o["modSort"] is JsonValue v && v.TryGetValue<string>(out var s) && Enum.TryParse<ModsModel.ModSort>(s, out var sort)) ModSort = sort;
                Window = WindowPlace.From(o["window"]);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        }

        public static void Save(string persistent)
        {
            try
            {
                var path = PathIn(persistent);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path + ".tmp", new JsonObject { ["modSort"] = ModSort.ToString(), ["window"] = Window?.ToJson() }.ToJsonString());
                File.Move(path + ".tmp", path, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
