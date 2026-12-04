#nullable enable
using System;
using System.Collections.Generic;

namespace OniMoono.Host.Sandbox
{
    /// steam_api's calls that hand Steam a path, which Steam (outside the sandbox, as the user)
    /// writes or reads (docs/SANDBOX.md, "Steam's file calls"), and the check both systems' hooks
    /// make (SandboxSteam on Windows, SandboxSteamMac): a path only in the sandbox's own folders.
    internal static class SteamFileCalls
    {
        /// The exports, and whether Steam writes the path (else it reads it).
        public static readonly (string Name, bool Writes)[] All =
        [
            ("SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation", true),
            ("SteamAPI_ISteamUGC_BInitWorkshopForGameServer", true),
            ("SteamAPI_ISteamUGC_SetItemContent", false),
            ("SteamAPI_ISteamUGC_SetItemPreview", false),
            ("SteamAPI_ISteamUGC_AddItemPreviewFile", false),
            ("SteamAPI_ISteamUGC_UpdateItemPreviewFile", false),
            ("SteamAPI_ISteamScreenshots_AddScreenshotToLibrary", false),
            ("SteamAPI_ISteamScreenshots_AddVRScreenshotToLibrary", false),
        ];

        /// `path` (null: Steam's to refuse) lies in `roots` (GrantedPaths); else it is told as a
        /// steam block and false.
        public static bool Allowed(string call, string? path, IReadOnlyList<string> roots, bool writes)
        {
            if (path == null) return true;
            string? full, why;
            try { (full, _, why) = GrantedPaths.Check(path, roots); }
            catch (Exception e) { (full, why) = (null, "not checkable: " + e.Message); }
            if (full != null) return true;
            SandboxBlocks.Report("steam", path, $"{call.Replace("SteamAPI_", "")}: Steam would {(writes ? "write" : "read")} it as you, and it is {why}"
                + (writes ? "; Steam writes only into the folders shared with the sandbox for writing" : "; Steam uploads only from the folders shared with the sandbox"));
            return false;
        }
    }
}
