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
    /// HKEY_CURRENT_USER (that key only), a process (by id), a named kernel object of the
    /// session (a section or an event), or a file or folder in a shared folder that doesn't take
    /// that folder's grant (SharedFiles: its own entry; a folder's passed on to what it holds).
    internal enum GrantKind { Folder, Key, Process, Section, Event, File }

    /// One allow entry for the container's SID: on what, with which rights, inherited by what
    /// the folder holds or not, and why (for the log). `Optional`: a preference's or
    /// integration's (SandboxPlan.Preferences), left out when it fails.
    internal sealed record Grant(GrantKind Kind, string Target, uint Access, bool Inherit, string Why, bool Optional = false)
    {
        /// Kept between starts (folders: their grant and revoke pass through every file in them,
        /// seconds for a large game folder); the rest is granted and revoked each start.
        public bool Kept => Kind is GrantKind.Folder or GrantKind.File;

        /// The same entry on the same object (what a kept grant is checked against).
        public bool SameAs(Grant other) => Kind == other.Kind && Access == other.Access && Inherit == other.Inherit
            && string.Equals(Target, other.Target, StringComparison.OrdinalIgnoreCase);

        public string Describe() => $"{Kind.ToString().ToLowerInvariant()} {Target}: {SandboxPlan.AccessName(Kind, Access)}{(Inherit ? " (and what it holds)" : "")}, {Why}";
    }

    /// What the launcher needs from this machine to plan (SandboxLauncher fills it; tests make it).
    internal sealed record SandboxInputs(
        string PlayerDir,
        string GameDir,
        string? WorkshopDir,
        string GameDocuments,
        string GameLocalLow,
        string PrefsKey,
        int Session,
        IReadOnlyList<PolicyFolder> Folders,
        Func<string, bool> ReadableByEveryLpac,
        Func<string, string?> HoldsPrograms,
        IReadOnlyList<(string Path, bool Write, string Why)>? Extra = null,
        IReadOnlyList<Grant>? Preferences = null,
        IReadOnlyList<string>? Own = null,
        string? NamedLog = null);

    /// The sandbox for one start (docs/SANDBOX.md, "How it's built"): an LPAC AppContainer with
    /// the capabilities and job limits below, and the grants to its SID alone, all revoked when
    /// the game ends. Plain .NET: the tests check the list.
    internal sealed class SandboxPlan
    {
        /// The capabilities the game needs (measured, docs/SANDBOX.md): registryRead (time
        /// zones; Vulkan finding the GPU's driver), lpacCom (COM, which the sound uses),
        /// lpacMedia and lpacServicesManagement (the sound device's change notices; without them
        /// FMOD doesn't start), lpacAppExperience (reading the session's theme sections, which
        /// grant it map-read; without it the window has the classic frame).
        public static readonly string[] Capabilities = ["registryRead", "lpacCom", "lpacMedia", "lpacServicesManagement", "lpacAppExperience"];

        /// The capabilities at a level: relaxed adds internetClient (the internet, not the local
        /// machine or network: AppContainers never reach loopback without an exemption) and
        /// lpacIdentityServices (without it SChannel doesn't load in the game: "the requested
        /// security package does not exist", so no TLS; measured).
        public static string[] CapabilitiesFor(SandboxLevel level) => level == SandboxLevel.Relaxed ? [.. Capabilities, "internetClient", "lpacIdentityServices"] : Capabilities;

        /// The job's UI limits: the global atom table (GLOBALATOMS 0x20) and desktops (DESKTOP
        /// 0x40). Not HANDLES (0x1): it keeps CJK IMEs from activating (ActivateKeyboardLayout
        /// fails with error 5). Not READCLIPBOARD (0x2): it takes pasting away.
        public const uint UiLimits = 0x20 | 0x40;

        public const uint ReadExecute = 0x1200A9, Modify = 0x1301BF, ReadControl = 0x20000, KeyRead = 0x20019, KeyAll = 0xF003F, MapRead = 0x4;

        /// NVIDIA's driver settings in memory (the driver's profiles, as NvMemMapStorage serves
        /// them): its Vulkan and OpenGL driver maps it to read.
        public const string NvidiaSettingsSection = @"\BaseNamedObjects\{52813408-3561-4705-820a-2b3b78be92ba}";

        /// The preferences and integrations the game reads that the sandbox refuses unless shared
        /// (docs/SANDBOX.md, "Preferences and integrations"), each to read only, and each left out
        /// when it doesn't exist or can't be shared:
        /// - `Software\Microsoft\Direct3D` and its key for the executable (Auto HDR's
        ///   BufferUpgrade behaviors, which Direct3D reads in the game);
        /// - the per-user fonts folder (`%LOCALAPPDATA%\Microsoft\Windows\Fonts`);
        /// - NVIDIA's driver profiles: `ProgramData\NVIDIA Corporation\Drs` and the driver's
        ///   settings section (map to read; the Direct3D driver asks to write it too, which stays
        ///   refused).
        public static List<Grant> Preferences(string exe, Func<string, bool> keyExists, string? userFonts, string? nvidiaDrs, bool nvidiaSection)
        {
            var list = new List<Grant>();
            const string direct3d = @"Software\Microsoft\Direct3D";
            if (keyExists(direct3d))
            {
                list.Add(new Grant(GrantKind.Key, direct3d, KeyRead, false, "Direct3D's per-program behaviors (read)", Optional: true));
                var name = exe[(exe.LastIndexOfAny(['\\', '/']) + 1)..];
                var own = direct3d + "\\" + (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name);
                if (keyExists(own)) list.Add(new Grant(GrantKind.Key, own, KeyRead, false, "Auto HDR's Direct3D behaviors for the game (read)", Optional: true));
            }
            if (userFonts != null) list.Add(new Grant(GrantKind.Folder, userFonts, ReadExecute, true, "the fonts installed for this user (read)", Optional: true));
            if (nvidiaDrs != null) list.Add(new Grant(GrantKind.Folder, nvidiaDrs, ReadExecute, true, "NVIDIA's driver profiles (read)", Optional: true));
            if (nvidiaSection) list.Add(new Grant(GrantKind.Section, NvidiaSettingsSection, MapRead, false, "NVIDIA's driver settings in memory (map to read)", Optional: true));
            return list;
        }

        public readonly List<Grant> Grants = new();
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
            // `--log`'s file, which can be anywhere: that file alone (NamedLog).
            if (i.NamedLog != null) plan.Grants.Add(new Grant(GrantKind.File, i.NamedLog, Modify, false, "the log named with --log (read, write)", Optional: true));
            foreach (var folder in i.Folders)
            {
                // Moono's own folders are never written: the policy's folder is shared to read.
                // (The grants are allow entries alone, so no folder below one can be left out.)
                if (folder.Write && OwnFolders.Overlap(folder.Path, i.Own ?? [], ignoreCase: true) is { } own)
                {
                    plan.Refused.Add($"{folder.Path}: not shared for writing, it {(own.Above ? "holds" : "is in")} Moono's folder {own.Own} (its policy, block log or programs); shared to read");
                    plan.Grants.Add(new Grant(GrantKind.Folder, folder.Path, ReadExecute, true, "the policy's folder (read; writing refused)"));
                    continue;
                }
                if (folder.Write && i.HoldsPrograms(folder.Path) is { } program)
                {
                    plan.Refused.Add($"{folder.Path}: not shared for writing, it holds a program ({program}); shared to read");
                    plan.Grants.Add(new Grant(GrantKind.Folder, folder.Path, ReadExecute, true, "the policy's folder (read; writing refused)"));
                    continue;
                }
                plan.Grants.Add(new Grant(GrantKind.Folder, folder.Path, folder.Write ? Modify : ReadExecute, true, $"the policy's folder ({(folder.Write ? "read, write" : "read")})"));
            }
            plan.Grants.AddRange(i.Preferences ?? []);
            plan.MergeSameFolders();
            // Opening anything under HKEY_CURRENT_USER opens its root first.
            plan.Grants.Add(new Grant(GrantKind.Key, "", ReadControl, false, "HKEY_CURRENT_USER itself (open)"));
            plan.Grants.Add(new Grant(GrantKind.Key, i.PrefsKey, KeyAll, false, "the game's PlayerPrefs (read, write)"));
            return plan;
        }

        /// One grant a folder or file: a second grant on the same one (the policy's folder that is
        /// the game's Documents folder, say) would replace the first's entry (Acl.Grant), so the
        /// two become one with the rights of both and both reasons (#224: a policy folder to read
        /// took the game's saves folder's write away).
        void MergeSameFolders()
        {
            static string Key(string path) => path.Length > 3 ? path.TrimEnd('\\', '/') : path;
            for (int a = 0; a < Grants.Count; a++)
            {
                if (Grants[a].Kind is not (GrantKind.Folder or GrantKind.File)) continue;
                for (int b = a + 1; b < Grants.Count;)
                {
                    var first = Grants[a];
                    var other = Grants[b];
                    if (other.Kind != first.Kind || !string.Equals(Key(first.Target), Key(other.Target), StringComparison.OrdinalIgnoreCase)) { b++; continue; }
                    Grants[a] = first with
                    {
                        Access = first.Access | other.Access,
                        Inherit = first.Inherit || other.Inherit,
                        Why = first.Why + "; " + other.Why,
                        Optional = first.Optional && other.Optional,
                    };
                    Grants.RemoveAt(b);
                }
            }
        }

        /// GetVolumeInformation's FILE_PERSISTENT_ACLS: the volume keeps access lists (NTFS,
        /// ReFS). exFAT and FAT32 keep none, and Windows checks no permissions there: nothing on
        /// such a drive can be shared with the sandbox, or kept from it.
        public const uint PersistentAcls = 0x8;

        /// The first of the plan's folders on a volume without access lists, with its file
        /// system's name, or null. `volume`: a folder's volume flags and file system (null when
        /// unknown, as for a folder that can't be opened).
        public (string Folder, string FileSystem)? WithoutPermissions(Func<string, (uint Flags, string FileSystem)?> volume)
        {
            foreach (var folder in Grants.Where(g => g.Kind == GrantKind.Folder).Select(g => g.Target).Concat(AlreadyReadable))
                if (volume(folder) is { } v && (v.Flags & PersistentAcls) == 0) return (folder, v.FileSystem);
            return null;
        }

        public static string AccessName(GrantKind kind, uint access) => (kind, access) switch
        {
            (GrantKind.Folder, ReadExecute) => "read and run",
            (GrantKind.Folder, Modify) => "modify",
            (GrantKind.File, ReadExecute) => "read and run",
            (GrantKind.File, Modify) => "modify",
            (GrantKind.Key, ReadControl) => "read its permissions",
            (GrantKind.Key, KeyRead) => "read",
            (GrantKind.Key, KeyAll) => "full",
            (GrantKind.Section, MapRead) => "map to read",
            _ => $"0x{access:x}",
        };

        /// For the log: one line a grant, and the folders left out.
        public IEnumerable<string> Describe()
        {
            foreach (var g in Grants) yield return "grant " + g.Describe();
            foreach (var r in AlreadyReadable) yield return $"no grant needed: {r} (every LPAC process reads it)";
            foreach (var r in Refused) yield return "refused: " + r;
        }
    }

    /// The ledger (`grants.json` beside the policy): the container's SID, the grants kept between
    /// starts, and those of the running start, written before any is made. The next start
    /// revokes the run's grants a launcher that died left, and the kept ones the plan no longer
    /// has; turning the sandbox off revokes them all (SandboxLauncher.RevokeAll).
    internal sealed record GrantLedger(string Sid, List<Grant> Kept, List<Grant> Run)
    {
        public static string PathIn(string localAppData) => Path.Combine(SandboxPolicy.FolderIn(localAppData), "grants.json");

        static JsonObject Entry(Grant g) => new JsonObject { ["kind"] = g.Kind.ToString(), ["target"] = g.Target, ["access"] = g.Access, ["inherit"] = g.Inherit };

        public string ToJson() =>
            new JsonObject
            {
                ["sid"] = Sid,
                ["kept"] = new JsonArray(Kept.Select(g => (JsonNode?)Entry(g)).ToArray()),
                ["run"] = new JsonArray(Run.Select(g => (JsonNode?)Entry(g)).ToArray()),
            }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";

        /// The ledger, or null for a file that is not one. An older ledger's `grants` are a run's.
        public static GrantLedger? Parse(string json)
        {
            try
            {
                if (JsonNode.Parse(json) is not JsonObject root || root["sid"]?.GetValue<string>() is not { } sid) return null;
                List<Grant> List(string key)
                {
                    var grants = new List<Grant>();
                    if (root[key] is JsonArray list)
                        foreach (var node in list)
                            if (node is JsonObject g && Enum.TryParse<GrantKind>(g["kind"]?.GetValue<string>(), out var kind) && g["target"]?.GetValue<string>() is { } target)
                                grants.Add(new Grant(kind, target, g["access"]?.GetValue<uint>() ?? 0, g["inherit"]?.GetValue<bool>() ?? false, "an earlier start's"));
                    return grants;
                }
                var run = List("run");
                run.AddRange(List("grants"));
                return new GrantLedger(sid, List("kept"), run);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
            {
                return null;
            }
        }

        public static GrantLedger? Read(string path)
        {
            try { return File.Exists(path) ? Parse(File.ReadAllText(path)) : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }

        public void Write(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", ToJson(), new UTF8Encoding(false));
            File.Move(path + ".tmp", path, overwrite: true);
        }

        /// What a start revokes before its own grants, each with the SID it was made for: every
        /// run grant an earlier launcher left, and each kept grant this start's plan doesn't
        /// have the same (another profile's SID: all of them).
        /// `readable`: the folders every LPAC process reads (SandboxPlan.AlreadyReadable).
        public static List<(Grant Grant, string Sid)> Stale(GrantLedger? old, string sid, IReadOnlyList<Grant> plan, IReadOnlyList<string>? readable = null)
        {
            var stale = new List<(Grant, string)>();
            if (old == null) return stale;
            stale.AddRange(old.Run.Select(g => (g, old.Sid)));
            foreach (var g in old.Kept)
                if (old.Sid != sid || !(plan.Any(p => p.Kept && p.SameAs(g)) || Carried(g, plan, readable))) stale.Add((g, old.Sid));
            return stale;
        }

        /// The file grants of an earlier start (SharedFiles) this start keeps, as Stale does: each
        /// in a folder this start shares to read (or every LPAC process reads), for the same SID.
        public static List<Grant> Carry(GrantLedger? old, string sid, IReadOnlyList<Grant> plan, IReadOnlyList<string>? readable = null) =>
            old == null || old.Sid != sid ? [] : old.Kept.Where(g => Carried(g, plan, readable)).ToList();

        static bool Carried(Grant g, IReadOnlyList<Grant> plan, IReadOnlyList<string>? readable) =>
            g.Kind == GrantKind.File && g.Access == SandboxPlan.ReadExecute
            && (plan.Any(p => p.Kind == GrantKind.Folder && p.Access == SandboxPlan.ReadExecute && SharedFiles.Inside(g.Target, p.Target))
                || (readable ?? []).Any(r => SharedFiles.Inside(g.Target, r)));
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

namespace OniMoono.Host.Sandbox
{
    /// One file or folder below a folder shared to read, as the launcher's check reads it: its
    /// access list (null: it couldn't be read) and whether that list is protected (takes nothing
    /// from its folder: inheritance turned off).
    internal sealed record SharedEntry(string Path, bool IsFolder, bool Protected, Acl? Acl);

    /// The files the game reads in the folders shared to read (Moono's player folder, the game's),
    /// checked at each start before the game starts (docs/SANDBOX.md, "Files that don't take the
    /// folder's grant"). The folder's grant reaches what it holds through Windows' inheritance,
    /// and it misses two kinds of entry: one with a protected access list (inheritance turned
    /// off: a copying tool, a restored backup, a program that set its own), and one moved in
    /// from another folder of the drive after the grant (a move keeps the access list it had
    /// there, as an update's files Steam staged in steamapps\downloading would). A kept grant's
    /// check reads the folder's list alone, so it saw neither. Plain .NET: the tests run it.
    internal static class SharedFiles
    {
        /// Whether `path` is `folder` or below it (Windows' paths: case ignored).
        public static bool Inside(string path, string folder)
        {
            var f = folder.TrimEnd('\\', '/');
            return path.Length > f.Length && path.StartsWith(f, StringComparison.OrdinalIgnoreCase) && path[f.Length] is '\\' or '/';
        }

        /// The entries an AppContainer process with `sids` (its container's SID, ALL RESTRICTED
        /// APPLICATION PACKAGES and its capabilities) may not read and run.
        public static List<SharedEntry> Unreadable(IEnumerable<SharedEntry> entries, IReadOnlyList<byte[]> sids) =>
            entries.Where(e => e.Acl == null || !e.Acl.AllowsAny(sids, SandboxPlan.ReadExecute)).ToList();

        /// What makes `unreadable` readable. `Inherit`: each that takes its folder's permissions
        /// (moved in), when the folder is granted (`granted`; not one every LPAC process reads
        /// already, which has no grant to pass on): its permissions set again, as they are, so
        /// Windows adds what its folder passes on (setting the folder's own list again doesn't:
        /// Windows passes nothing on when the list is unchanged, measured); a folder's passes it
        /// on to what it holds. `Own`: a grant of its own for each other (a protected one; any,
        /// in a folder not granted), a folder's passed on to what it holds. An entry below a
        /// folder that is fixed either way takes that folder's.
        public static (List<string> Inherit, List<Grant> Own) Fixes(bool granted, IReadOnlyList<SharedEntry> unreadable)
        {
            var inherit = new List<string>();
            var own = new List<Grant>();
            foreach (var e in unreadable)
            {
                if (!e.Protected && unreadable.Any(o => o.IsFolder && o.Acl != null && Inside(e.Path, o.Path))) continue;
                if (granted && !e.Protected && e.Acl != null) inherit.Add(e.Path);
                else own.Add(new Grant(GrantKind.File, e.Path, SandboxPlan.ReadExecute, e.IsFolder,
                    e.Protected ? "its permissions don't take its folder's (inheritance off)" : "its folder's permissions don't reach the sandbox"));
            }
            return (inherit, own);
        }

        /// For the log: the first few entries, each with why.
        public static string Describe(IReadOnlyList<SharedEntry> unreadable, int most = 5) =>
            string.Join(", ", unreadable.Take(most).Select(e => e.Path + (e.Acl == null ? " (its permissions can't be read)" : e.Protected ? " (inheritance off)" : " (doesn't take the folder's grant)")))
            + (unreadable.Count > most ? $", and {unreadable.Count - most} more" : "");
    }
}
