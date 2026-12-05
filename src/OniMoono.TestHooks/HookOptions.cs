#nullable enable
using System;
using System.IO;

namespace OniMoono.Host
{
    /// The test hooks' command-line options (TestHookSeam.Option), which a player without the
    /// hooks does not know: `--test-native-crash WHERE[:FRAME]` (NativeCrashTest), `--dxgi-fault
    /// WHAT` (DxgiSwapChain.Fault) and `--audio-wav DIR` (AudioCapture).
    internal static class HookOptions
    {
        public const string Usage = " [--audio-wav DIR] [--dxgi-fault WHAT] [--test-native-crash WHERE[:FRAME]]";

        /// The index of the option's last argument; -1 when args[i] is not one of these; -2 when
        /// its value is wrong (said on stderr). A missing value throws IndexOutOfRangeException,
        /// a malformed number FormatException, as Options.Parse expects of its own.
        public static int Read(string[] args, int i, Options o)
        {
            switch (args[i])
            {
                case "--audio-wav":
                    o.AudioWav = Path.GetFullPath(args[++i]);
                    return i;
                case "--dxgi-fault":
                {
                    var value = args[++i];
                    if (DxgiFaultOption.Unknown(value) is { } fault)
                    {
                        Console.Error.WriteLine($"Unknown dxgi fault {fault}; known: {DxgiFaultOption.Known}");
                        return -2;
                    }
                    OniMoono.Desktop.Gl.DxgiSwapChain.Fault = value;
                    return i;
                }
                case "--test-native-crash":
                    o.TestNativeCrash = args[++i];
                    if (o.TestNativeCrash.IndexOf(':') is int frameAt and > 0)
                    {
                        o.TestNativeCrashFrame = int.Parse(o.TestNativeCrash[(frameAt + 1)..]);
                        o.TestNativeCrash = o.TestNativeCrash[..frameAt];
                    }
                    if (!NativeCrashTestOption.IsChoice(o.TestNativeCrash))
                    {
                        Console.Error.WriteLine($"Unknown test native crash {o.TestNativeCrash}; known: {NativeCrashTestOption.Known}");
                        return -2;
                    }
                    return i;
                default:
                    return -1;
            }
        }
    }
}
