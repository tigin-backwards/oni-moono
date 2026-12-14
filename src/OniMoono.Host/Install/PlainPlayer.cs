#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace OniMoono.Host.Install
{
    /// A plain player (docs/INSTALL-MODES.md, "GitHub install"): a release's player started from
    /// its own folder (the unpacked archive, or the folder setup installs to), not from a
    /// versioned install. It shows the update badge's Update button and the versions dialog.
    /// The first press makes the GitHub install from this player's folder (UpdaterService, as
    /// `--install-versioned` does) and records the folder there; from then on a start from that
    /// folder forwards to the GitHub install's entry point (Forward), with the same arguments.
    /// Another copy of the release, whose Update was never pressed, plays itself.
    internal static class PlainPlayer
    {
        /// Set on a forwarded start: the folder it came from, which the GitHub install's player logs.
        public const string ForwardedVariable = "ONI_MOONO_FORWARDED_FROM";
        /// The GitHub install's state file listing the plain players' folders that forward to it,
        /// one a line: each folder Update was pressed from.
        public const string FoldersState = "forwarders";

        /// The entry point a restart from the sandbox's launcher starts once a plain player's
        /// update finished (AfterLauncher); null otherwise.
        public static string? Pending { get; set; }

        /// The launch step: whether this start is a plain player (a release's version, not run from
        /// a versioned install), which then shows Update. Sets VersionedStart.Plain and GitHubVersion.
        public static void Detect(string gameDir, List<string> log)
        {
            VersionedStart.Plain = null;
            var version = UpdateCheck.Version(UpdateCheck.CurrentTag() ?? "");
            if (version == null) return;
            var managed = OniMoono.Engine.Platform.GameLayout.Find(gameDir)?.DataDir is { } data ? Path.Combine(data, "Managed") : null;
            if (managed == null || GameBuild.Read(managed) is not { } build) return;
            var here = Normalize(AppContext.BaseDirectory);
            var root = InstallCommand.DefaultRoot();
            if (Within(here, Normalize(root))) return;
            VersionedStart.Plain = new VersionedStart.PlainStart(here, version, build);
            VersionedStart.GitHubVersion = version;
            log.Add($"install: a release's player ({here}), Moono {version}: Update installs into the GitHub install at {root}");
            try
            {
                if (ForwardTarget(root, here) != null && ForwardTarget(root, here, version) == null)
                    log.Add($"install: this folder forwards to the GitHub install, but its Moono {version} is newer than any installed there; playing it, not forwarding");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        }

        /// The folders recorded in `install` (FoldersState).
        public static List<string> Folders(VersionedInstall install) =>
            (install.ReadState(FoldersState) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        /// Records `dir` in `install`'s folders (once).
        public static void AddFolder(VersionedInstall install, string dir)
        {
            var folders = Folders(install);
            var normalized = Normalize(dir);
            if (folders.Any(f => Same(f, normalized))) return;
            folders.Add(normalized);
            install.WriteState(FoldersState, string.Join("\n", folders));
        }

        /// Where a start from `here` forwards: the entry point of the GitHub install at `root`
        /// when `here` is one of its recorded folders and the entry point is there; else null.
        /// `version`: the folder's release. A folder holding a newer release than any the GitHub
        /// install has (a newer release downloaded by hand, its setup run over setup's folder)
        /// plays itself, as the forward would play the older one; its next Update moves the
        /// GitHub install on, and the forwarding with it.
        public static string? ForwardTarget(string root, string here, string? version = null)
        {
            var install = new VersionedInstall(root, VersionedInstall.ThisPlatform, _ => { });
            if (install.ReadState("origin") != VersionedStart.GitHubOrigin) return null;
            var entry = Entry.PathIn(install.Root);
            if (!File.Exists(entry)) return null;
            var me = Normalize(here);
            if (!Folders(install).Any(f => Same(f, me))) return null;
            return version != null && NewerThanInstalled(install, version) ? null : entry;
        }

        /// Whether `version` is newer than every version installed in `install`.
        static bool NewerThanInstalled(VersionedInstall install, string version) =>
            install.InstalledVersions().All(v => VersionedInstall.CompareVersions(v.Name, version) < 0);

        /// Program.Main, first: a plain player whose folder Update was pressed from starts the
        /// GitHub install's entry point in its place, with the same arguments (exec on Linux and
        /// macOS; on Windows the entry point runs as a child and its exit code is this one's).
        /// Null to go on: not such a folder, `--no-forward`, a versioned start, or a forwarded one.
        public static int? Forward(string[] args, Options options)
        {
            if (options.NoForward || options.CheckTypes || options.CheckTweaks != null || options.CheckAssets || options.CheckBind || options.CheckShaders
                || options.CheckNatives || options.DumpShader != null || options.DumpScript != null || options.Headless || options.BatchMode)
                return null;
            if (Environment.GetEnvironmentVariable(VersionedInstall.RootVariable) is { Length: > 0 }) return null;
            if (Environment.GetEnvironmentVariable(ForwardedVariable) is { Length: > 0 }) return null;
            string? entry;
            try { entry = ForwardTarget(InstallCommand.DefaultRoot(), AppContext.BaseDirectory, UpdateCheck.Version(UpdateCheck.CurrentTag() ?? "")); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
            if (entry == null) return null;
            TestHookSeam.Forwarding?.Invoke(entry);
            return Exec(entry, args);
        }

        /// After the sandbox's launcher: a plain player's finished update starts the GitHub
        /// install's entry point (Pending), as a restart does outside the sandbox; else `code`.
        public static int AfterLauncher(int code, string[] args)
        {
            if (Pending is not { } entry) return code;
            Pending = null;
            SingleInstance.Release();
            return Exec(entry, args);
        }

        static int Exec(string entry, string[] args)
        {
            var from = Normalize(AppContext.BaseDirectory);
            Environment.SetEnvironmentVariable(ForwardedVariable, from);
            Console.Error.WriteLine($"Moono: forwarding to the GitHub install's entry point {entry} (Update was pressed in this player; --no-forward plays it)");
            if (!OperatingSystem.IsWindows())
            {
                // argv as UTF-8 strings, null-terminated (exec replaces the process: nothing to free on success).
                var argv = new IntPtr[args.Length + 2];
                argv[0] = Marshal.StringToCoTaskMemUTF8(entry);
                for (int i = 0; i < args.Length; i++) argv[i + 1] = Marshal.StringToCoTaskMemUTF8(args[i]);
                // The environment as .NET holds it (its changes, ForwardedVariable among them, never
                // reach the C environment exec would pass on).
                var variables = Environment.GetEnvironmentVariables();
                var envp = new IntPtr[variables.Count + 1];
                int n = 0;
                foreach (System.Collections.DictionaryEntry v in variables) envp[n++] = Marshal.StringToCoTaskMemUTF8($"{v.Key}={v.Value}");
                Console.Out.Flush();
                Console.Error.Flush();
                execve(entry, argv, envp);
                foreach (var p in argv.Concat(envp)) if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
                Console.Error.WriteLine($"Moono: {entry} could not be started in place (errno {Marshal.GetLastPInvokeError()}); starting it as a child");
            }
            var start = new ProcessStartInfo(entry) { UseShellExecute = false };
            foreach (var a in args) start.ArgumentList.Add(a);
            using var child = Process.Start(start)!;
            child.WaitForExit();
            return child.ExitCode;
        }

        [DllImport("libc", SetLastError = true)]
        static extern int execve([MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr[] argv, IntPtr[] envp);

        /// The launch step's line on a forwarded start, which the forwarding player can't write
        /// (its log isn't open); the variable is cleared, so a restart isn't counted as one.
        public static void LogForwarded(List<string> log)
        {
            if (Environment.GetEnvironmentVariable(ForwardedVariable) is not { Length: > 0 } from) return;
            Environment.SetEnvironmentVariable(ForwardedVariable, null);
            log.Add($"install: forwarded from the release's player in {from}, where Update was pressed (--no-forward there plays it)");
        }

        static string Normalize(string dir) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));

        static bool Same(string a, string b) =>
            string.Equals(Normalize(a), Normalize(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

        static bool Within(string dir, string root) =>
            Same(dir, root) || Normalize(dir).StartsWith(root + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

        /// Linux: the applications menu's entry (setup.sh's) started this player: it starts the
        /// GitHub install's entry point from now on. Nothing when there is no entry or it names
        /// another program.
        public static void PointMenuEntry(string playerDir, string entry, Action<string> log)
        {
            if (!OperatingSystem.IsLinux()) return;
            var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x ? x
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            var path = Path.Combine(data, "applications", "oni-moono-player.desktop");
            try
            {
                if (!File.Exists(path)) return;
                var text = File.ReadAllText(path);
                var old = "Exec=" + DesktopArg(Path.Combine(Normalize(playerDir), "OniMoono"));
                if (!text.Split('\n').Any(l => l == old)) return;
                File.WriteAllText(path + ".tmp", text.Replace(old, "Exec=" + DesktopArg(entry)), new UTF8Encoding(false));
                File.Move(path + ".tmp", path, overwrite: true);
                log($"install: the applications menu's Moono entry starts {entry} now");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log($"install: the applications menu's entry {path} not changed: {e.Message}");
            }
        }

        /// One argument of a desktop entry's Exec, quoted as setup.sh's desktop_arg does.
        internal static string DesktopArg(string s)
        {
            var quoted = "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("`", "\\`").Replace("$", "\\$") + "\"";
            return quoted.Replace("\\", "\\\\").Replace("%", "%%");
        }
    }
}
