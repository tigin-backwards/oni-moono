#nullable enable
using System;
using System.IO;
using System.Linq;

namespace OniMoono.Host.Sandbox.Steam
{
    /// TEST INFRASTRUCTURE (scripts/sandbox-steam-linux.sh, the check with the signed-in test
    /// Steam), not part of the product: ONI_TEST_SANDBOX_STEAM_REFUSE=FILE names exports the
    /// broker refuses before its table and checks, one prefix of an export's name a line ('#'
    /// starts a comment), so a run on a real account can't change it (the Workshop, Steam
    /// Cloud's files, stats and achievements). Read once in the launcher, before the game
    /// starts; a file that can't be read, or holds no prefix, refuses every call.
    internal static class TestSteamRefuse
    {
        public static void Install(string? file)
        {
            if (string.IsNullOrEmpty(file)) return;
            string[] prefixes;
            try
            {
                prefixes = File.ReadAllLines(file).Select(l => l.Split('#')[0].Trim()).Where(l => l.Length > 0).ToArray();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                prefixes = [];
            }
            if (prefixes.Length == 0)
            {
                TestHookSeam.SteamRefused = _ => $"the test's list ({file}) could not be read: every Steam call refused";
                return;
            }
            TestHookSeam.SteamRefused = name =>
                prefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)) ? "on the test's list of Steam calls refused (ONI_TEST_SANDBOX_STEAM_REFUSE)" : null;
        }
    }
}
