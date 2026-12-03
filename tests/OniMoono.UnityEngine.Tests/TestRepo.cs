using System;
using System.IO;

namespace OniMoono.Tests
{
    /// <summary>The repository the tests were built from.</summary>
    static class TestRepo
    {
        /// <summary>
        /// Its root: the first folder holding global.json above the test assembly (out/bin/…).
        /// Not [CallerFilePath]: a Release build maps source paths to /_/ (DeterministicSourcePaths).
        /// </summary>
        public static string Root { get; } = Find();

        static string Find()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "global.json")) && File.Exists(Path.Combine(dir.FullName, "setup.sh")))
                    return dir.FullName;
            }
            throw new DirectoryNotFoundException($"no repository (global.json) above {AppContext.BaseDirectory}");
        }
    }
}
