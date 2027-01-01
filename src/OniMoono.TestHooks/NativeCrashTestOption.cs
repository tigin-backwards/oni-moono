#nullable enable
using System;

namespace OniMoono.Host
{
    /// `--test-native-crash WHERE[:FRAME]` (NativeCrashTest): the crashes on purpose there are.
    /// One of the test hooks' options (HookOptions).
    internal static class NativeCrashTestOption
    {
        public static readonly string[] Choices =
            ["main", "worker", "thread", "thread-async", "sim", "stack-overflow", "main-stack-overflow", "fastfail", "fastfail-reported", "heap", "gs", "abort", "terminate", "earlier-fault", "raised-again", "failfast", "blocked", "managed-null", "managed-av", "runtime-null", "hang", "hang-recover", "hang-twice", "hang-file", "hang-later", "hang-load", "hang-update", "exit", "kill9"];

        public static string Known => string.Join(", ", Choices);

        public static bool IsChoice(string what) => Array.IndexOf(Choices, what) >= 0;
    }
}
