#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace OniMoono.Host
{
    /// The garbage collection option (the Moono Tweaks screen's "Garbage collection" row,
    /// settings.json's "gc", `--gc fast|low-memory`). The runtime fixes its GC when it starts,
    /// before any of our code runs, so a choice applies from the next launch:
    ///
    /// - fast (the default): Server GC (OniMoono.Host.csproj's ServerGarbageCollection), with
    ///   DATAS, .NET's dynamic adaptation of the heap count, on by default for Server GC since
    ///   .NET 9. Collections run on every core: short pauses, more memory.
    /// - low-memory: Workstation GC, concurrent (ConcurrentGarbageCollection): one heap, less
    ///   memory, pauses a little longer or more often.
    ///
    /// Windows and Linux: our executable (src/OniMoono.NativeHost: OniMoono.exe, OniMoono) reads
    /// the choice itself (the command line, else the settings file) and sets the runtime property
    /// System.GC.Server to false before the runtime starts. A player started through the SDK's
    /// apphost (macOS; Linux built by build.sh with no C compiler), which reads only the
    /// runtimeconfig, starts itself again in place (execve, the same process) when it finds the
    /// runtime's GC not the one asked for, with DOTNET_gcServer=0, which the runtime reads over
    /// the runtimeconfig, before the log opens. ONI_MOONO_GC_RELAUNCH names the choice
    /// that run was started for; the run removes both variables from its environment, so a run
    /// App.Restart starts decides again. A DOTNET_gcServer (or COMPlus_gcServer) the user set wins
    /// over the option, and the log says so.
    [RunsRarely("at start-up")]
    internal static class GcMode
    {
        public const string Fast = "fast", LowMemory = "low-memory";
        public static readonly string[] Choices = [Fast, LowMemory];
        public const string Default = Fast;
        public static bool IsChoice(string value) => Array.IndexOf(Choices, value) >= 0;
        public static bool WantsServer(string choice) => choice != LowMemory;

        /// Set in the environment of the run started again for a choice (its value: the choice).
        public const string RelaunchVariable = "ONI_MOONO_GC_RELAUNCH";
        public const string ServerVariable = "DOTNET_gcServer";
        static readonly string[] ServerVariables = [ServerVariable, "COMPlus_gcServer"];

        public enum Outcome
        {
            /// The runtime's GC is the one asked for (as started, or set by OniMoono.exe).
            Applied,
            /// Started again for this choice (the apphost: macOS, Linux without our executable), and it took.
            Relaunched,
            /// To start again with Workstation or Server GC (the apphost).
            Relaunch,
            /// A DOTNET_gcServer of the user's chose the GC.
            Environment,
            /// Not the one asked for, and nothing more to do (our executable did not set it).
            NotApplied,
        }

        /// Whether this process's executable is ours, which sets the GC itself (it exports the
        /// native crash records' functions); otherwise it is the SDK's apphost.
        public static bool HostSetsIt() =>
            NativeLibrary.TryGetExport(NativeHost.Exports(), "moono_crash_install", out _);

        /// What to do, from the choice, the runtime's GC and the environment.
        public static Outcome Plan(string choice, bool isServer, Func<string, string?> getenv, bool canRelaunch)
        {
            bool wanted = WantsServer(choice);
            if (getenv(RelaunchVariable) != null) return isServer == wanted ? Outcome.Relaunched : Outcome.NotApplied;
            if (UserVariable(getenv) != null) return Outcome.Environment;
            if (isServer == wanted) return Outcome.Applied;
            return canRelaunch ? Outcome.Relaunch : Outcome.NotApplied;
        }

        /// The user's DOTNET_gcServer or COMPlus_gcServer ("NAME=VALUE"), if any.
        public static string? UserVariable(Func<string, string?> getenv)
        {
            if (getenv(RelaunchVariable) != null) return null;
            foreach (var name in ServerVariables)
                if (getenv(name) is { } value) return name + "=" + value;
            return null;
        }

        /// The GC as the runtime has it, by its technical name: "Server GC with DATAS",
        /// "Workstation concurrent GC" and the like. `config`: GC.GetConfigurationVariables().
        public static string Describe(bool isServer, IReadOnlyDictionary<string, object> config)
        {
            bool concurrent = config.TryGetValue("ConcurrentGC", out var c) && c is true;
            if (!isServer) return concurrent ? "Workstation concurrent GC" : "Workstation non-concurrent GC";
            long datas = config.TryGetValue("GCDynamicAdaptationMode", out var d) ? Convert.ToInt64(d) : 0;
            string heaps = config.TryGetValue("HeapCount", out var h) ? Convert.ToString(h, System.Globalization.CultureInfo.InvariantCulture)! : "?";
            return (datas == 1 ? $"Server GC with DATAS (up to {heaps} heaps)" : $"Server GC with {heaps} heaps (DATAS off)")
                   + (concurrent ? ", concurrent" : ", non-concurrent");
        }

        /// The log's line: the GC, then the choice, where it came from and what was done.
        public static string LogLine(string described, string choice, string from, Outcome outcome, Func<string, string?> getenv) => outcome switch
        {
            Outcome.Applied => $"gc: {described}: the gc option is {choice} ({from})",
            Outcome.Relaunched => $"gc: {described}: the gc option is {choice} ({from}); started again with {ServerVariable}=0 to apply it",
            Outcome.Environment => $"gc: {described}: {UserVariable(getenv)} in the environment wins over the gc option ({choice}, {from})",
            Outcome.NotApplied => $"gc: {described}: the gc option is {choice} ({from}) but could not be applied"
                                  + (OperatingSystem.IsWindows() ? " (OniMoono.exe did not set it: an old or replaced executable?)"
                                     : OperatingSystem.IsLinux() ? " (OniMoono did not set it: an old or replaced executable?)" : ""),
            _ => $"gc: {described}: the gc option is {choice} ({from}); starting again to apply it",
        };

        /// The runtime's GC settings in one line, for the log.
        public static string ConfigLine(IReadOnlyDictionary<string, object> config)
            => "gc config: " + string.Join(", ", config.OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => p.Key + "=" + Convert.ToString(p.Value, System.Globalization.CultureInfo.InvariantCulture)));

        /// The GC thread pinning option (the Moono Tweaks screen's "Pin garbage collection
        /// threads" row, settings.json's "gcPinning", `--gc-pinning auto|on|off`), for Server GC
        /// (fast) only: whether each of its threads stays on one logical processor. OniMoono.exe
        /// and OniMoono read it as they read the gc option and set System.GC.NoAffinitize before
        /// the runtime starts (Unpins). Pinned, a collection waits for its slowest thread, and one
        /// whose processor is busy holds up every pause (#183, crash-repo #2;
        /// docs/research/gc-modes.md, "Pinned GC threads").
        public const string PinAuto = "auto", PinOn = "on", PinOff = "off";
        public static readonly string[] PinningChoices = [PinAuto, PinOn, PinOff];
        public const string DefaultPinning = PinAuto;
        public static bool IsPinningChoice(string value) => Array.IndexOf(PinningChoices, value) >= 0;

        /// Whether the hosts set System.GC.NoAffinitize (host.c, host_linux.c decide the same):
        /// auto on a hybrid CPU, on never, off always (more than one core efficiency class).
        public static bool Unpins(string pinning, bool hybrid) => pinning == PinOff || (pinning == PinAuto && hybrid);

        /// The runtime properties OniMoono.exe and OniMoono set under Server GC: what they found
        /// of the CPU, and the pinning choice they applied.
        public const string CpuProperty = "OniMoono.GcCpu", PinningProperty = "OniMoono.GcPinning";
        static readonly string[] NoAffinitizeVariables = ["DOTNET_GCNoAffinitize", "COMPlus_GCNoAffinitize"];

        /// The end of the gc config line: whether Server GC's threads are pinned, and which
        /// setting chose it. `cpu`: the host's note (CpuProperty), null when the SDK's apphost
        /// started us (the runtime pins none on macOS); `pinning`: the choice the host applied
        /// (PinningProperty); `from`: where the player's option came from.
        public static string PinningNote(bool isServer, IReadOnlyDictionary<string, object> config, string? cpu, string? pinning, string from, Func<string, string?> getenv)
        {
            if (!isServer) return "";
            bool unpinned = config.TryGetValue("NoAffinitize", out var n) && n is true;
            string threads = unpinned ? "GC threads not pinned" : "GC threads pinned to processors";
            foreach (var name in NoAffinitizeVariables)
                if (getenv(name) is { } value) return $"; {threads} ({name}={value} in the environment)";
            if (cpu == null) return "";
            if (pinning == null) return $"; {threads} (cpu: {cpu})";
            string option = $"the gc-pinning option is {pinning} ({from})";
            if (pinning == PinAuto) return $"; {threads} ({option}: {(unpinned ? "a hybrid CPU" : "not a hybrid CPU")}, {cpu})";
            return $"; {threads} ({option}; cpu: {cpu})";
        }

        /// The processors this process may run on and the helper threads sized by them, for the
        /// log (the GC's heaps, one thread each, are in the gc lines).
        public static string ProcessorsLine(int processors, int poolWorkers, int tweakHelpers, int drawHelpers)
            => $"processors: {processors} logical for this process (the game starts one job thread fewer); thread pool starts {poolWorkers} workers at once, "
               + $"game tweak loops use up to {tweakHelpers} of them, draw recording {drawHelpers} helper thread{(drawHelpers == 1 ? "" : "s")}";

        /// The environment of the run started again for `choice`: this one's, with the GC
        /// variable and the marker.
        public static string[] RelaunchEnvironment(System.Collections.IDictionary current, string choice)
        {
            var variables = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (System.Collections.DictionaryEntry entry in current)
                if (entry.Key is string name && entry.Value is string value) variables[name] = value;
            variables[ServerVariable] = WantsServer(choice) ? "1" : "0";
            variables[RelaunchVariable] = choice;
            return variables.Select(p => p.Key + "=" + p.Value).ToArray();
        }

        /// The run started again for a choice: the variables it was started with taken out of the
        /// environment, so that processes it starts (App.Restart's) choose for themselves.
        public static void ForgetRelaunch()
        {
            if (Environment.GetEnvironmentVariable(RelaunchVariable) == null) return;
            Environment.SetEnvironmentVariable(RelaunchVariable, null);
            Environment.SetEnvironmentVariable(ServerVariable, null);
            if (!OperatingSystem.IsWindows())
            {
                unsetenv(RelaunchVariable);
                unsetenv(ServerVariable);
            }
        }

        /// The apphost: this process replaced by the same executable with the same arguments,
        /// with the GC variable set (execve). Returns only when that fails, with the reason.
        public static string Relaunch(string[] args, string choice)
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return "the executable's path is unknown";
            var argv = new List<string> { exe };
            // Started as `dotnet OniMoono.dll`: the dll again after the dotnet host.
            if (System.IO.Path.GetFileNameWithoutExtension(exe) == "dotnet") argv.Add(typeof(GcMode).Assembly.Location);
            argv.AddRange(args);
            var envp = RelaunchEnvironment(Environment.GetEnvironmentVariables(), choice);
            // NUL-terminated UTF-8 strings in NULL-terminated arrays; freed only if execve fails.
            static IntPtr[] Native(IReadOnlyList<string> strings)
            {
                var native = new IntPtr[strings.Count + 1];
                for (int i = 0; i < strings.Count; i++) native[i] = Marshal.StringToCoTaskMemUTF8(strings[i]);
                return native;
            }
            var nativeArgv = Native(argv);
            var nativeEnvp = Native(envp);
            Console.Out.Flush();
            Console.Error.Flush();
            execve(exe, nativeArgv, nativeEnvp);
            int errno = Marshal.GetLastPInvokeError();
            foreach (var p in nativeArgv) Marshal.FreeCoTaskMem(p);
            foreach (var p in nativeEnvp) Marshal.FreeCoTaskMem(p);
            return "execve failed: errno " + errno;
        }

        [DllImport("libc", SetLastError = true)]
        static extern int execve([MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr[] argv, IntPtr[] envp);

        [DllImport("libc", SetLastError = true)]
        static extern int unsetenv([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    }
}
