#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using OniMoono.Host.Launch;
using Xunit;

namespace OniMoono.Tests
{
    /// A game file another process holds as the game's assemblies load (GameFiles.ReadAllBytes),
    /// crash report #40: FMODUnityHaptics.dll in use (Steam, an antivirus) was an unhandled
    /// FileLoadException. Now it is read with the widest sharing, waited for, and a file still
    /// held is the player's message, not a crash.
    public sealed class GameFileInUseTests : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), "oni-game-in-use-" + Guid.NewGuid().ToString("N"));
        readonly List<string> log = [];
        static readonly byte[] content = [1, 2, 3, 4, 5];

        string File => Path.Combine(dir, "OxygenNotIncluded_Data", "Managed", "FMODUnityHaptics.dll");

        public GameFileInUseTests()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllBytes(File, content);
            StartText.Use(null);
        }

        public void Dispose() => Directory.Delete(dir, true);

        FileStream Hold() => new(File, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        [Fact]
        public void AFileOpenToWriteBySomeoneElseIsReadAtOnce()
        {
            using var writer = new FileStream(File, FileMode.Open, FileAccess.Write, FileShare.Read);
            Assert.Equal(content, GameFiles.ReadAllBytes(File, log.Add, TimeSpan.Zero));
            Assert.Empty(log);
        }

        [Fact]
        public async Task AFileHeldWithoutSharingIsReadOnceReleased()
        {
            var holder = Hold();
            Assert.ThrowsAny<IOException>(() => System.IO.File.ReadAllBytes(File));
            var read = Task.Run(() => GameFiles.ReadAllBytes(File, log.Add, TimeSpan.FromSeconds(30)), TestContext.Current.CancellationToken);
            await Task.Delay(300, TestContext.Current.CancellationToken);
            Assert.False(read.IsCompleted);
            holder.Dispose();
            Assert.Equal(content, await read.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            var line = Assert.Single(log);
            Assert.Contains("was in use by another process", line);
        }

        [Fact]
        public void AFileStillHeldIsThePlayersMessage()
        {
            using var holder = Hold();
            var e = Assert.Throws<GameFileInUseException>(() => GameFiles.ReadAllBytes(File, log.Add, TimeSpan.FromMilliseconds(200)));
            Assert.Equal(File, e.Path);
            Assert.Contains("still in use", Assert.Single(log));
            // The runtime wraps it, thrown from the load context's resolver.
            Assert.Same(e, GameFiles.FindInUse(new FileLoadException("Could not load", e)));
            var message = GameFiles.InUseMessage(dir, e.Path);
            Assert.Contains(Path.Combine("OxygenNotIncluded_Data", "Managed", "FMODUnityHaptics.dll"), message);
            Assert.Contains("Steam", message);
            Assert.Contains("antivirus", message);
        }
    }
}
