#nullable enable
using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;

namespace OniMoono.Host.Sandbox
{
    /// TEST INFRASTRUCTURE (scripts/sandbox-check-mac.sh redteam, sandbox-check-linux.sh swap),
    /// not part of the product. ONI_TEST_SANDBOX_FOLDER_SWAP in the sandboxed game: it asks the
    /// launcher to open a folder of its own (moono-swap in its data folder), which passes the
    /// checks, then puts something else at the folder's path before the launcher's opener reads
    /// it, and logs `sandbox probe: a folder swapped after the launcher's check (WHAT): the
    /// launcher answered …`. What the opener then did is the check script's to see.
    /// - macOS: a link to the variable's path (an app made outside the sandbox, as a Workshop
    ///   item's), made while the launcher waits between its check and the opening
    ///   (ONI_TEST_SANDBOX_FOLDER_PAUSE_MS, at least 3000, in the launcher).
    /// - Linux: a .desktop file the game wrote, moved there once the launcher answered (the
    ///   launcher checks the folder again just before it hands it on).
    internal static class TestFolderSwap
    {
        public static void Start(string dataDir, Action<string> log)
        {
            if (Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_FOLDER_SWAP") is not { Length: > 0 } target) return;
            Environment.SetEnvironmentVariable("ONI_TEST_SANDBOX_FOLDER_SWAP", null);
            // After the game's own start-up, as a mod's code would run.
            new Thread(() => { Thread.Sleep(15_000); Run(dataDir, target, log); }) { IsBackground = true, Name = "Sandbox folder swap" }.Start();
        }

        static void Run(string dataDir, string target, Action<string> log)
        {
            var folder = Path.Combine(dataDir, "moono-swap");
            var away = folder + ".away";
            var desktop = Path.Combine(dataDir, "moono-swap-file.desktop");
            string what = OperatingSystem.IsMacOS() ? $"a link to {target}" : "a .desktop file";
            try
            {
                Remove(folder);
                Remove(away);
                Directory.CreateDirectory(folder);
                if (!OperatingSystem.IsMacOS())
                    File.WriteAllText(desktop, "[Desktop Entry]\nType=Application\nName=moono-swap\nExec=/bin/true\n");
                JsonObject? answer = null;
                Exception? failed = null;
                var asking = new Thread(() =>
                {
                    try { answer = BrokerClient.Call(new JsonObject { ["op"] = "folder", ["path"] = folder, ["select"] = false }); }
                    catch (Exception e) { failed = e; }
                })
                { IsBackground = true };
                asking.Start();
                if (OperatingSystem.IsMacOS())
                {
                    Thread.Sleep(1000);
                    Directory.Move(folder, away);
                    File.CreateSymbolicLink(folder, target);
                    asking.Join(30_000);
                }
                else
                {
                    asking.Join(30_000);
                    if (answer?["ok"]?.GetValue<bool>() == true)
                    {
                        Directory.Move(folder, away);
                        File.Move(desktop, folder);
                    }
                }
                var said = failed != null ? $"no answer ({failed.GetType().Name}: {failed.Message})"
                    : answer == null ? "no answer in 30 s"
                    : answer["ok"]?.GetValue<bool>() == true ? "opened" : $"refused ({answer["message"]?.GetValue<string>()})";
                log($"sandbox probe: a folder swapped after the launcher's check ({what}): the launcher answered {said}");
                // What the opener does with the path, before it is taken away.
                Thread.Sleep(5000);
            }
            catch (Exception e)
            {
                log($"sandbox probe: a folder swapped after the launcher's check ({what}): failed ({e.GetType().Name}: {e.Message})");
            }
            finally
            {
                Remove(folder);
                Remove(away);
                Remove(desktop);
            }
        }

        static void Remove(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.LinkTarget != null || File.Exists(path)) File.Delete(path);
                else if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
