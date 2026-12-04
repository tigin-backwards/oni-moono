#nullable enable
using System;
using System.IO;
using System.Text.Json.Nodes;

namespace OniMoono.Host.Sandbox
{
    /// MonoMod's native helper in the sandbox on macOS (docs/SANDBOX-MACOS.md, "Launch
    /// Services"): Harmony's MonoMod writes its exception helper to /tmp and loads it on its first
    /// patch. In the sandbox every file the game writes is quarantined, and loading a quarantined
    /// library waits for Gatekeeper forever (measured). So its DropLibrary (rewritten as 0Harmony
    /// loads: MonoModHelperDrop) asks here first, and the launcher writes the library into a
    /// folder of its own that the game may read and load from but not write (`library`).
    public static class MonoModHelper
    {
        /// Set by the game in the sandbox on macOS, before 0Harmony loads.
        public static bool Active { get; internal set; }

        /// The library's path, written by the launcher; null outside the sandbox (MonoMod drops it
        /// itself). In the sandbox a failure is an IOException: MonoMod's own drop would hang.
        public static string? Drop(Stream source)
        {
            if (!Active) return null;
            using var bytes = new MemoryStream();
            source.CopyTo(bytes);
            var answer = BrokerClient.Call(new JsonObject { ["op"] = "library", ["name"] = "MonoMod's exception helper" }, bytes.ToArray()).Header;
            if (answer["ok"]?.GetValue<bool>() == true && answer["path"]?.GetValue<string>() is { } path) return path;
            throw new IOException("the sandbox's launcher did not write MonoMod's helper: " + (answer["message"]?.GetValue<string>() ?? "?"));
        }
    }
}
