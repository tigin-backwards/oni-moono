using System;
using System.Linq;

namespace OniMoono.Host
{
    /// Epic's login on the game's command line, which its launcher and Legendary put there.
    [RunsRarely("at start-up")]
    internal static class EpicLogin
    {
        static readonly string[] names = ["-AUTH_LOGIN=", "-AUTH_PASSWORD=", "-epicusername=", "-epicuserid="];

        /// An argument as the log shows it: Epic's login code, name and account ID left out, as
        /// players attach their logs to public issues (#234).
        public static string ForLog(string argument) =>
            names.FirstOrDefault(name => argument.StartsWith(name, StringComparison.OrdinalIgnoreCase)) is { } login ? argument[..login.Length] + "(hidden)" : argument;
    }
}
