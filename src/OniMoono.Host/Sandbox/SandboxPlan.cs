#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OniMoono.Host.Sandbox
{
    /// What a grant goes on: a folder (and what it holds, by inheritance), a registry key under
    /// HKEY_CURRENT_USER (that key only), a process (by id) or a named kernel object of the
    /// session (a section or an event).
    internal enum GrantKind { Folder, Key, Process, Section, Event }

    /// One allow entry for the container's SID: on what, with which rights, inherited by what
    /// the folder holds or not, and why (for the log). `Steam`: one of the grants on Steam's live
    /// objects, dropped when they fail (the game then runs without Steam).
    internal sealed record Grant(GrantKind Kind, string Target, uint Access, bool Inherit, string Why, bool Steam = false)
    {
        public string Describe() => $"{Kind.ToString().ToLowerInvariant()} {Target}: {SandboxPlan.AccessName(Kind, Access)}{(Inherit ? " (and what it holds)" : "")}, {Why}";
    }

    /// A link in the container's object folder to a named object of the session: the game's
    /// unqualified name `Name` reaches `Target`.
    internal sealed record ObjectLink(string Name, string Target);

    /// What the launcher needs from this machine to plan (SandboxLauncher fills it; tests make it).
    internal sealed record SandboxInputs(
        string PlayerDir,
        string GameDir,
        string? WorkshopDir,
        string GameDocuments,
        string GameLocalLow,
        string PrefsKey,
        int SteamPid,
        int Session,
        IReadOnlyList<PolicyFolder> Folders,
        Func<string, bool> ReadableByEveryLpac,
        Func<string, string?> HoldsPrograms,
        IReadOnlyList<(string Path, bool Write, string Why)>? Extra = null);

    /// The sandbox for one start (docs/SANDBOX.md, "How it's built"): an LPAC AppContainer with
    /// the capabilities and job limits below, and the grants to its SID alone, all revoked when
    /// the game ends. Plain .NET: the tests check the list.
    internal sealed class SandboxPlan
    {
        /// The capabilities the game needs (measured, docs/SANDBOX.md): registryRead (time
        /// zones; Vulkan finding the GPU's driver), lpacCom (COM, which the sound uses),
        /// lpacMedia and lpacServicesManagement (the sound device's change notices; without them
        /// FMOD doesn't start).
        public static readonly string[] Capabilities = ["registryRead", "lpacCom", "lpacMedia", "lpacServicesManagement"];

        /// The job's UI limits: other processes' window handles (HANDLES 0x1), the global atom
        /// table (GLOBALATOMS 0x20) and desktops (DESKTOP 0x40). Not READCLIPBOARD (0x2): it
        /// takes pasting away.
        public const uint UiLimits = 0x1 | 0x20 | 0x40;

        /// The names Steam's client connects through, each a link to the session's object.
        public static readonly (string Name, GrantKind Kind, uint Access, string Why)[] SteamObjects =
        [
            ("Steam3Master_SharedMemFile", GrantKind.Section, 0x2, "Steam's connection block (map for writing)"),
            ("Steam3Master_SharedMemLock", GrantKind.Event, 0x100000, "Steam's connection lock (wait)"),
            ("Steam3Master_SharedMemConnect", GrantKind.Event, 0x2, "Steam's connection signal (set)"),
        ];

        public const uint ReadExecute = 0x1200A9, Modify = 0x1301BF, ReadControl = 0x20000, KeyRead = 0x20019, KeyAll = 0xF003F, SteamProcess = 0x101000;

        public readonly List<Grant> Grants = new();
        public readonly List<ObjectLink> Links = new();
        /// Folders not shared, with why (for the log and the start message).
        public readonly List<string> Refused = new();
        /// Folders every LPAC process already reads (no grant needed).
        public readonly List<string> AlreadyReadable = new();

        public static SandboxPlan Make(SandboxInputs i)
        {
            var plan = new SandboxPlan();
            void Read(string? dir, string why)
            {
                if (dir == null) return;
                if (i.ReadableByEveryLpac(dir)) plan.AlreadyReadable.Add(dir);
                else plan.Grants.Add(new Grant(GrantKind.Folder, dir, ReadExecute, true, why));
            }
            Read(i.PlayerDir, "Moono's player and runtime (read, run)");
            Read(i.GameDir, "the game's files (read)");
            Read(i.WorkshopDir, "the Workshop mods Steam downloaded (read)");
            plan.Grants.Add(new Grant(GrantKind.Folder, i.GameDocuments, Modify, true, "the game's saves, mods and settings (read, write)"));
            plan.Grants.Add(new Grant(GrantKind.Folder, i.GameLocalLow, Modify, true, "Player.log and Moono's settings (read, write)"));
            foreach (var (path, write, why) in i.Extra ?? [])
            {
                if (!write && i.ReadableByEveryLpac(path)) plan.AlreadyReadable.Add(path);
                else plan.Grants.Add(new Grant(GrantKind.Folder, path, write ? Modify : ReadExecute, true, why));
            }
            foreach (var folder in i.Folders)
            {
                if (folder.Write && i.HoldsPrograms(folder.Path) is { } program)
                {
                    plan.Refused.Add($"{folder.Path}: not shared for writing, it holds a program ({program}); shared to read");
                    plan.Grants.Add(new Grant(GrantKind.Folder, folder.Path, ReadExecute, true, "the policy's folder (read; writing refused)"));
                    continue;
                }
                plan.Grants.Add(new Grant(GrantKind.Folder, folder.Path, folder.Write ? Modify : ReadExecute, true, $"the policy's folder ({(folder.Write ? "read, write" : "read")})"));
            }
            // Opening anything under HKEY_CURRENT_USER opens its root first.
            plan.Grants.Add(new Grant(GrantKind.Key, "", ReadControl, false, "HKEY_CURRENT_USER itself (open)"));
            plan.Grants.Add(new Grant(GrantKind.Key, i.PrefsKey, KeyAll, false, "the game's PlayerPrefs (read, write)"));
            if (i.SteamPid != 0)
            {
                plan.Grants.Add(new Grant(GrantKind.Key, @"Software\Valve\Steam\ActiveProcess", KeyRead, false, "where Steam runs (read)", Steam: true));
                plan.Grants.Add(new Grant(GrantKind.Process, i.SteamPid.ToString(System.Globalization.CultureInfo.InvariantCulture), SteamProcess, false,
                    "steam.exe (wait, query)", Steam: true));
                foreach (var (name, kind, access, why) in SteamObjects)
                {
                    var target = $@"\Sessions\{i.Session}\BaseNamedObjects\{name}";
                    plan.Grants.Add(new Grant(kind, target, access, false, why, Steam: true));
                    plan.Links.Add(new ObjectLink(name, target));
                }
            }
            return plan;
        }

        public static string AccessName(GrantKind kind, uint access) => (kind, access) switch
        {
            (GrantKind.Folder, ReadExecute) => "read and run",
            (GrantKind.Folder, Modify) => "modify",
            (GrantKind.Key, ReadControl) => "read its permissions",
            (GrantKind.Key, KeyRead) => "read",
            (GrantKind.Key, KeyAll) => "full",
            (GrantKind.Process, SteamProcess) => "wait and query",
            _ => $"0x{access:x}",
        };

        /// For the log: one line a grant, and the folders left out.
        public IEnumerable<string> Describe()
        {
            foreach (var g in Grants) yield return "grant " + g.Describe();
            foreach (var l in Links) yield return $"link {l.Name} -> {l.Target}";
            foreach (var r in AlreadyReadable) yield return $"no grant needed: {r} (every LPAC process reads it)";
            foreach (var r in Refused) yield return "refused: " + r;
        }
    }

    /// The grants a launcher made, written before it makes them (`grants.json` beside the
    /// policy), so the next start revokes what a launcher that died left behind.
    internal static class GrantLedger
    {
        public static string PathIn(string localAppData) => Path.Combine(SandboxPolicy.FolderIn(localAppData), "grants.json");

        public static string ToJson(string sid, IEnumerable<Grant> grants) =>
            new JsonObject
            {
                ["sid"] = sid,
                ["grants"] = new JsonArray(grants.Select(g => (JsonNode?)new JsonObject { ["kind"] = g.Kind.ToString(), ["target"] = g.Target }).ToArray()),
            }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";

        /// The SID and the grants to revoke (only kind and target matter), or null for a file
        /// that is not a ledger.
        public static (string Sid, List<Grant> Grants)? Parse(string json)
        {
            try
            {
                if (JsonNode.Parse(json) is not JsonObject root || root["sid"]?.GetValue<string>() is not { } sid || root["grants"] is not JsonArray list) return null;
                var grants = new List<Grant>();
                foreach (var node in list)
                    if (node is JsonObject g && Enum.TryParse<GrantKind>(g["kind"]?.GetValue<string>(), out var kind) && g["target"]?.GetValue<string>() is { } target)
                        grants.Add(new Grant(kind, target, 0, false, "left by an earlier start"));
                return (sid, grants);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
            {
                return null;
            }
        }

        public static void Write(string path, string sid, IEnumerable<Grant> grants)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", ToJson(sid, grants), new UTF8Encoding(false));
            File.Move(path + ".tmp", path, overwrite: true);
        }
    }

    /// Which program files a folder holds (the policy's folders shared for writing): the first
    /// found, looking at no more than `most` entries.
    internal static class ProgramFiles
    {
        static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".dll", ".com", ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".msi", ".scr", ".sys", ".cpl", ".lnk", ".hta", ".jar" };

        public static bool IsProgram(string path) => Extensions.Contains(Path.GetExtension(path));

        public static string? FirstIn(string folder, int most = 20000)
        {
            try
            {
                int seen = 0;
                foreach (var file in Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                {
                    if (IsProgram(file)) return file;
                    if (++seen >= most) return $"more than {most} files, not all checked";
                }
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
