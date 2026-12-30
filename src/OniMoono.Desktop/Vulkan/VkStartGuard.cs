using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OniMoono.Engine;

namespace OniMoono.Desktop.Vulkan
{
    /// The GPU and driver a Vulkan start would use (VkContext, read before the device is made).
    /// `DriverVersion` is the driver's own encoding of its version; `DriverId` is VkDriverId.
    internal readonly record struct VkGpuIdentity(uint VendorId, uint DeviceId, uint DriverVersion, int DriverId, string DriverName, string DeviceName, bool Integrated = false);

    /// Start-up crash guard, as Firefox's DriverCrashGuard (ARCHITECTURE §3.5, *Starting*):
    /// before the Vulkan device is made, a line `starting KEY` is written to
    /// `vulkan-start-guard.txt` in the player's cache folder, KEY naming the GPU (vendor and
    /// device ids), the driver's version and Moono's build; once the first FramesToClear frames
    /// are presented (first pipelines and presents behind it), or the game ends cleanly before
    /// that, the key's lines go. A `starting` line found at the next launch means that start
    /// never got there (a crash, a hang the user ended): it becomes `crashed KEY`, and under
    /// auto every start with that key goes on to the next renderer (Direct3D 11 or OpenGL on Windows, else OpenGL). Another GPU, driver or build tries Vulkan
    /// again; `--renderer vulkan` always tries, and its clean start clears the key. A run whose
    /// device ran out of video memory (RanOutOfMemory, at any time) leaves `out of memory KEY`,
    /// which auto honors the same way (#114). The Direct3D 11 device keeps its own file with the
    /// same rules (`d3d11-start-guard.txt`, GuardNames.D3d11; Renderers.TryD3d11). Vulkan's
    /// instance has its own (`vulkan-instance-guard.txt`, GuardNames.VulkanInstance): from before
    /// the loader is touched until the GPUs are listed, keyed by the loader's version alone, as no
    /// GPU is known yet (#139). A crash there is an implicit layer's (an overlay's) or a driver's,
    /// which no Moono build fixes, so the record holds across Moono updates (#148) until the loader
    /// changes (a Vulkan runtime or driver update). To retry before that, set Moono Tweaks'
    /// Renderer row to Vulkan, or start with `--renderer vulkan`: a clean start clears the record.
    /// Lines written by v2026.11.30.01 (`instance loader VERSION build BUILD`) count for that
    /// loader version whatever the build (InstanceKeyOfLine).
    /// A start that did not finish leaves the last lines of its run's log (Player-prev.log at the
    /// next launch, when it holds that start's `start-up guard: starting KEY` line) in
    /// `NAME-last-run.txt` beside the guard's file, and every run the record turns away writes
    /// them into Player.log, so a later crash report tells why the renderer was skipped
    /// (crashes#49). The key's clean start deletes it.
    [RunsRarely("at start-up")]
    internal sealed class VkStartGuard
    {
        public const int FramesToClear = 60;
        const string Starting = "starting\t", Crashed = "crashed\t", OutOfMemory = "out of memory\t";

        /// The last-run file's limits: lines kept from the end of the log, and characters a line.
        public const int LastRunLines = 40, LastRunLineLength = 400;

        readonly string path, previousLog;
        readonly GuardNames names;
        public readonly string Key;

        /// `previousLog`: the last session's log (EngineLog.PreviousFilePath when not given).
        public VkStartGuard(string path, string key, GuardNames names = null, string previousLog = null)
        {
            this.path = path;
            Key = key;
            this.names = names ?? GuardNames.Vulkan;
            this.previousLog = previousLog ?? EngineLog.PreviousFilePath;
        }

        /// The file beside the guard's that keeps the last lines of a run whose start did not finish.
        public string LastRunPath => Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path) + "-last-run.txt");

        /// The log line a start writes when its `starting` line is recorded.
        public static string StartingLine(GuardNames names, string key) => $"{names.LogPrefix}: start-up guard: starting {key}";

        /// The last-run file's text for `keys`, the starts `log` (a previous run's lines) recorded
        /// and never finished, or null when the log recorded none of them: a `key` line each, a
        /// `log` line naming it, then its last LastRunLines lines, each cut to LastRunLineLength.
        public static string LastRunText(IEnumerable<string> log, IReadOnlyList<string> keys, GuardNames names, string logName)
        {
            var wanted = keys.ToDictionary(k => StartingLine(names, k), k => k);
            var found = new List<string>();
            var tail = new Queue<string>();
            foreach (var line in log)
            {
                foreach (var (text, key) in wanted)
                    if (!found.Contains(key) && line.Contains(text, StringComparison.Ordinal)) found.Add(key);
                if (tail.Count == LastRunLines) tail.Dequeue();
                tail.Enqueue(line.Length > LastRunLineLength ? line[..LastRunLineLength] + "…" : line);
            }
            if (found.Count == 0) return null;
            return string.Join("\n", found.Select(k => "key\t" + k).Append("log\t" + logName).Append("").Concat(tail)) + "\n";
        }

        /// The lines a refused start with `key` logs from the last-run file's `text`, or none when
        /// the file is another key's.
        public static List<string> LastRunReport(string text, string key, GuardNames names)
        {
            var result = new List<string>();
            if (text == null) return result;
            var lines = text.Split('\n');
            int blank = Array.IndexOf(lines, "");
            if (blank < 0 || !lines.Take(blank).Contains("key\t" + key)) return result;
            string log = lines.Take(blank).FirstOrDefault(l => l.StartsWith("log\t", StringComparison.Ordinal))?["log\t".Length..] ?? "the log";
            var body = lines.Skip(blank + 1).Where(l => l.Length > 0).ToList();
            result.Add($"{names.LogPrefix}: the run whose start did not finish ended with these {body.Count} lines ({log}):");
            result.AddRange(body.Select(l => $"{names.LogPrefix}:   | {l}"));
            return result;
        }

        public static string FileIn(string cacheDirectory, GuardNames names = null) => Path.Combine(cacheDirectory, (names ?? GuardNames.Vulkan).File);

        public static string KeyOf(VkGpuIdentity id, string build)
            => $"gpu {id.VendorId:x4}:{id.DeviceId:x4} driver {id.DriverVersion:x8} ({id.DriverName}) build {build}";

        /// The instance's key (GuardNames.VulkanInstance): no GPU is known before the instance
        /// lists them, so the loader's version (System32's vulkan-1.dll), not Moono's build.
        public static string InstanceKeyOf(string loader) => $"instance loader {loader}";

        const string InstancePrefix = "instance loader ", OldBuildSuffix = " build ";

        /// A key as read from the file: v2026.11.30.01's instance keys named the build too
        /// (`instance loader VERSION build BUILD`), and count as the loader version's alone.
        static string InstanceKeyOfLine(string key)
        {
            if (!key.StartsWith(InstancePrefix, StringComparison.Ordinal)) return key;
            int build = key.IndexOf(OldBuildSuffix, InstancePrefix.Length, StringComparison.Ordinal);
            return build < 0 ? key : key[..build];
        }

        /// The guard's verdict on a start with `key`, from the file's lines: OpenGL's reason (when
        /// `honor`, under auto, and that key crashed before), and the lines to write: every
        /// unfinished start becomes a crash, and this start, unless refused, is `starting`.
        public static (string Refusal, List<string> Lines) Enter(IReadOnlyList<string> lines, string key, bool honour, GuardNames names = null)
        {
            names ??= GuardNames.Vulkan;
            var crashed = new List<string>();
            var outOfMemory = new List<string>();
            foreach (var line in lines)
            {
                string k = line.StartsWith(Starting, StringComparison.Ordinal) ? line[Starting.Length..]
                    : line.StartsWith(Crashed, StringComparison.Ordinal) ? line[Crashed.Length..] : null;
                if (k != null && !crashed.Contains(InstanceKeyOfLine(k))) crashed.Add(InstanceKeyOfLine(k));
                string oom = line.StartsWith(OutOfMemory, StringComparison.Ordinal) ? InstanceKeyOfLine(line[OutOfMemory.Length..]) : null;
                if (oom != null && !outOfMemory.Contains(oom)) outOfMemory.Add(oom);
            }
            var kept = crashed.Select(k => Crashed + k).Concat(outOfMemory.Select(k => OutOfMemory + k)).ToList();
            if (honour && crashed.Contains(key))
                return ($"{names.Api} did not finish starting in an earlier run with {names.Subject} ({key}); {names.Instead} is used until {names.Changes} (--renderer {names.Option} tries {names.Api} again)", kept);
            if (honour && outOfMemory.Contains(key))
                return ($"{names.Api} ran out of video memory in an earlier run with {names.Subject} ({key}); {names.Instead} is used until {names.Changes} (--renderer {names.Option} tries {names.Api} again)", kept);
            kept.Add(Starting + key);
            return (null, kept);
        }

        /// The lines without `key`'s (a start that got its first frames on screen), its `out of
        /// memory` line kept when `keepOutOfMemory` (this run ran out).
        public static List<string> Cleared(IReadOnlyList<string> lines, string key, bool keepOutOfMemory = false)
            => lines.Where(l => l != Starting + key && l != Crashed + key && (keepOutOfMemory || l != OutOfMemory + key) && l.Length > 0).ToList();

        /// The lines with `key`'s `out of memory` line added (once).
        public static List<string> WithOutOfMemory(IReadOnlyList<string> lines, string key)
        {
            var result = lines.Where(l => l.Length > 0).ToList();
            if (!result.Contains(OutOfMemory + key)) result.Add(OutOfMemory + key);
            return result;
        }

        /// Enter, on the file: the refusal, or null with this start recorded. Starts the file
        /// left unfinished keep their run's last lines first (KeepLastRun); a refusal logs the
        /// key's (LastRunReport), a start its StartingLine.
        public string Enter(bool honour)
        {
            var read = Read();
            var unfinished = read.Where(l => l.StartsWith(Starting, StringComparison.Ordinal)).Select(l => InstanceKeyOfLine(l[Starting.Length..])).Distinct().ToList();
            if (unfinished.Count > 0) KeepLastRun(unfinished);
            var (refusal, lines) = Enter(read, Key, honour, names);
            Write(lines);
            if (refusal == null) EngineLog.Engine(StartingLine(names, Key));
            else
            {
                string text = null;
                try { text = File.Exists(LastRunPath) ? File.ReadAllText(LastRunPath) : null; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { EngineLog.Engine($"{names.LogPrefix}: start guard {LastRunPath}: {e.Message}"); }
                foreach (var line in LastRunReport(text, Key, names)) EngineLog.Engine(line);
            }
            return refusal;
        }

        /// The previous run's last lines, when its log recorded one of `keys` starting.
        void KeepLastRun(IReadOnlyList<string> keys)
        {
            if (previousLog == null) return;
            try
            {
                if (!File.Exists(previousLog)) return;
                string name = $"{Path.GetFileName(previousLog)}, last written {File.GetLastWriteTimeUtc(previousLog):yyyy-MM-dd HH:mm:ss} UTC";
                string text = LastRunText(File.ReadLines(previousLog), keys, names, name);
                if (text == null) return;
                File.WriteAllText(LastRunPath, text);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                EngineLog.Engine($"{names.LogPrefix}: start guard {LastRunPath}: {e.Message}");
            }
        }

        /// The start ended before the device existed, cleanly (Vulkan unavailable, OpenGL used):
        /// not a crash, so its `starting` line goes; earlier crashes stay.
        public void Abandon() => Write(Read().Where(l => l != Starting + Key).ToList());

        /// The start got its first frames on screen (or ended cleanly before): the key's lines go.
        public void Clear()
        {
            if (cleared) return;
            cleared = true;
            Write(Cleared(Read(), Key, ranOutOfMemory));
            try
            {
                if (File.Exists(LastRunPath) && LastRunReport(File.ReadAllText(LastRunPath), Key, names).Count > 0) File.Delete(LastRunPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                EngineLog.Engine($"{names.LogPrefix}: start guard {LastRunPath}: {e.Message}");
            }
        }

        /// The device ran out of video memory (device thread, once a run): under auto the next
        /// start with this key uses OpenGL. Kept when the start is cleared before or after.
        public void RanOutOfMemory()
        {
            if (ranOutOfMemory) return;
            ranOutOfMemory = true;
            Write(WithOutOfMemory(Read(), Key));
        }

        bool cleared, ranOutOfMemory;

        List<string> Read()
        {
            try
            {
                return File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                EngineLog.Engine($"{names.LogPrefix}: start guard {path}: {e.Message}");
                return new List<string>();
            }
        }

        void Write(List<string> lines)
        {
            try
            {
                if (lines.Count == 0)
                {
                    File.Delete(path);
                    return;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllLines(path, lines);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                EngineLog.Engine($"{names.LogPrefix}: start guard {path}: {e.Message}");
            }
        }
    }

    /// The renderer a start-up guard is for: its file and how its messages name it.
    internal sealed record GuardNames(string Api, string Option, string Instead, string File, string LogPrefix, string Subject = "this GPU, driver and Moono build", string Changes = "one of them changes")
    {
        public static readonly GuardNames Vulkan = new("Vulkan", "vulkan", OperatingSystem.IsWindows() ? "Direct3D 11 or OpenGL" : "OpenGL", "vulkan-start-guard.txt", "vulkan");
        /// Vulkan's instance, before a GPU is known (#139): a start that ended while the loader
        /// made the instance or listed the GPUs (an implicit layer's or a driver's crash there).
        /// Keyed by the loader alone (#148): Moono updates keep the record.
        public static readonly GuardNames VulkanInstance = Vulkan with { File = "vulkan-instance-guard.txt", Subject = "this Vulkan loader", Changes = "the loader changes" };
        /// Under auto a refused Direct3D 11 start goes on to the next renderer (Renderers.Open).
        public static readonly GuardNames D3d11 = new("Direct3D 11", "d3d11", "the next renderer", "d3d11-start-guard.txt", "d3d11");
    }

    /// Drivers auto does not start Vulkan on (`--renderer vulkan` still does).
    [RunsRarely("at start-up")]
    internal static class VkDenyList
    {
        /// VkDriverId of Mesa's Dozen (Vulkan over Direct3D 12) and of Intel's Windows driver
        /// (VK_DRIVER_ID_INTEL_PROPRIETARY_WINDOWS; vk.xml). The 1.3 devices this needs all report
        /// one (VkPhysicalDeviceDriverProperties is core since 1.2).
        public const int MesaDozen = 23, IntelWindows = 5;

        /// Why auto refuses the driver, or null. Intel's Windows drivers before 101.5333 (the
        /// threshold Unreal's DriverDenyList uses for its Vulkan and D3D12 problems), known by
        /// their driver ID, which is what the version encoding below belongs to, and Dozen, whose
        /// Vulkan is a translation layer.
        public static string Reason(VkGpuIdentity id)
        {
            if (id.DriverId == MesaDozen) return "Mesa's Dozen driver (Vulkan over Direct3D 12)";
            if (id.DriverId == IntelWindows)
            {
                var (major, build) = IntelWindowsVersion(id.DriverVersion);
                if (major < 101 || major == 101 && build < 5333) return $"Intel's driver {major}.{build}, older than 101.5333";
            }
            return null;
        }

        /// Intel's Windows Vulkan driver version, as vulkan.gpuinfo.org decodes it: the last two
        /// fields of the driver's version (31.0.101.5333 is 101.5333) as `major << 14 | build`.
        public static (int Major, int Build) IntelWindowsVersion(uint driverVersion) => ((int)(driverVersion >> 14), (int)(driverVersion & 0x3FFF));
    }
}
