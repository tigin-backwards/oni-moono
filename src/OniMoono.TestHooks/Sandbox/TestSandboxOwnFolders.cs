#nullable enable
using System;
using System.IO;
using System.Threading;

namespace OniMoono.Host.Sandbox
{
    /// TEST INFRASTRUCTURE (scripts/sandbox-check-*.sh), not part of the product:
    /// ONI_TEST_SANDBOX_OWN=POLICY|FOLDER in the sandbox, with the policy sharing FOLDER (one that
    /// holds Moono's data folder) for writing: tries to open Moono's policy file POLICY for
    /// writing (nothing written), to make a file beside it, and to make one in FOLDER (each made
    /// file deleted at once), and logs `sandbox own: WHAT: denied (…)` or `ALLOWED`.
    internal static class TestSandboxOwnFolders
    {
        public static void Start(Action<string> log)
        {
            if (Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_OWN") is not { } given || given.Split('|') is not [var policy, var folder]) return;
            Environment.SetEnvironmentVariable("ONI_TEST_SANDBOX_OWN", null);
            new Thread(() =>
            {
                Thread.Sleep(10_000);
                Try(log, "open the policy file for writing", () =>
                {
                    using var f = new FileStream(policy, FileMode.Open, FileAccess.Write);
                    return "opened, nothing written";
                });
                Try(log, "make a file beside the policy", () => Make(Path.Combine(Path.GetDirectoryName(policy)!, "moono-own-probe.json")));
                Try(log, "make a file in the policy's folder", () => Make(Path.Combine(folder, "moono-own-probe")));
                log("sandbox own: done");
            })
            { IsBackground = true, Name = "Sandbox own-folders probe" }.Start();
        }

        static string Make(string path)
        {
            File.WriteAllText(path, "probe");
            File.Delete(path);
            return "made and deleted";
        }

        static void Try(Action<string> log, string what, Func<string> attempt)
        {
            try { log($"sandbox own: {what}: ALLOWED ({attempt()})"); }
            catch (Exception e) { log($"sandbox own: {what}: denied ({e.GetType().Name}: {e.Message.Split('\n')[0].Trim()})"); }
        }
    }
}
