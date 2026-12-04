#nullable enable
using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace OniMoono.Host.Sandbox.Steam
{
    /// The native layout of Steam's structs as Steamworks.NET declares them (the game's own
    /// build of it, for Windows' 8-byte packing): the stand-in's and the broker's sizes and
    /// field offsets.
    internal static class SteamLayout
    {
        static readonly ConcurrentDictionary<string, Type> types = new(StringComparer.Ordinal);

        static Type TypeOf(string name) => types.GetOrAdd(name, n =>
            typeof(Steamworks.CSteamID).Assembly.GetType("Steamworks." + n) ?? throw new InvalidOperationException($"Steamworks.NET has no {n}"));

        public static int SizeOf(string name) => Marshal.SizeOf(TypeOf(name));

        public static int OffsetOf(string type, string field) => (int)Marshal.OffsetOf(TypeOf(type), field);

        /// Sets SteamExports.SizeOf and SteamChecks.OffsetOf.
        public static void Use()
        {
            SteamExports.SizeOf = SizeOf;
            SteamChecks.OffsetOf = OffsetOf;
        }
    }
}
