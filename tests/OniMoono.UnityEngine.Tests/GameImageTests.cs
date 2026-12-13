#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using OniMoono.Host.Launch;
using Xunit;

namespace OniMoono.Tests
{
    /// A game assembly the runtime refuses (GameImage), crash report #36 (private): a damaged
    /// Assembly-CSharp-firstpass is the message to verify the game's files, naming it, not an
    /// unhandled BadImageFormatException; an image of Moono's that fails while the file itself
    /// loads is made again without the cache.
    public sealed class GameImageTests : IDisposable
    {
        readonly string game = Path.Combine(Path.GetTempPath(), "oni-game-image-" + Guid.NewGuid().ToString("N"));
        readonly List<string> log = [];

        string Firstpass => Path.Combine(game, "OxygenNotIncluded_Data", "Managed", "Assembly-CSharp-firstpass.dll");

        public GameImageTests()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Firstpass)!);
            StartText.Use(null);
        }

        public void Dispose() => Directory.Delete(game, true);

        /// A real assembly cut inside its last section: its metadata whole, so Moono's own
        /// reading of it passes, but the runtime refuses it ("Bad IL format"), as in the report.
        static byte[] CutAssembly()
        {
            var image = File.ReadAllBytes(typeof(GameImageTests).Assembly.Location);
            using var pe = new PEReader(new MemoryStream(image));
            var last = pe.PEHeaders.SectionHeaders[^1];
            Assert.True(last.PointerToRawData > pe.PEHeaders.MetadataStartOffset + pe.PEHeaders.MetadataSize);
            return image[..(last.PointerToRawData + 1)];
        }

        /// Loads the firstpass as the host's resolver does, in a context of its own: the
        /// runtime's wrapping of the resolver's exception included.
        Exception LoadThroughResolver(Func<bool, Assembly> load)
        {
            var context = new AssemblyLoadContext("game", isCollectible: true);
            context.Resolving += (_, name) => name.Name == "Assembly-CSharp-firstpass" ? GameImage.Load(Firstpass, load, log.Add) : null;
            try
            {
                return Assert.ThrowsAny<Exception>(() => context.LoadFromAssemblyName(new AssemblyName("Assembly-CSharp-firstpass")));
            }
            finally
            {
                context.Unload();
            }
        }

        [Theory]
        [InlineData("cut")]
        [InlineData("garbage")]
        public void ADamagedFileIsTheMessage(string kind)
        {
            File.WriteAllBytes(Firstpass, kind == "cut" ? CutAssembly() : [(byte)'M', (byte)'Z', .. new byte[4096]]);
            var tries = new List<bool>();
            var thrown = LoadThroughResolver(cached =>
            {
                tries.Add(cached);
                return new AssemblyLoadContext(null, isCollectible: true).LoadFromStream(new MemoryStream(File.ReadAllBytes(Firstpass)));
            });

            Assert.IsNotType<DamagedGameFileException>(thrown);  // the runtime wraps it
            var damaged = GameImage.Find(thrown);
            Assert.NotNull(damaged);
            Assert.Equal(Firstpass, damaged.Path);
            Assert.Equal([true], tries);  // not made again: the file is at fault
            Assert.Contains("on its own it fails too", Assert.Single(log));
            Assert.Contains("SHA-256", log[0]);

            var message = GameImage.Message(game, damaged.Path);
            var file = Path.Combine("OxygenNotIncluded_Data", "Managed", "Assembly-CSharp-firstpass.dll");
            Assert.StartsWith($"The game's file {file} looks damaged or modified, and Moono can't load it. The game's folder:\n{game}\n\n", message);
            Assert.Contains("Verify integrity of game files", message);
            Assert.Contains("Epic", message);
        }

        /// The file loads on its own: Moono's image (a damaged cache entry) failed, and is made
        /// again without the cache.
        [Fact]
        public void MoonosFailedImageIsMadeAgain()
        {
            File.Copy(typeof(GameImageTests).Assembly.Location, Firstpass);
            var tries = new List<bool>();
            var context = new AssemblyLoadContext(null, isCollectible: true);
            try
            {
                var assembly = GameImage.Load(Firstpass, cached =>
                {
                    tries.Add(cached);
                    if (cached) throw new BadImageFormatException("Bad IL format.");
                    return context.LoadFromStream(new MemoryStream(File.ReadAllBytes(Firstpass)));
                }, log.Add);
                Assert.Equal(typeof(GameImageTests).Assembly.GetName().Name, assembly.GetName().Name);
            }
            finally
            {
                context.Unload();
            }
            Assert.Equal([true, false], tries);
            Assert.Contains("made again without the cache", Assert.Single(log));
        }

        /// A second failure of Moono's image is Moono's: its exception, not the message.
        [Fact]
        public void MoonosImageFailingTwiceIsNotTheMessage()
        {
            File.Copy(typeof(GameImageTests).Assembly.Location, Firstpass);
            var thrown = LoadThroughResolver(_ => throw new InvalidOperationException("rewrite failed"));
            Assert.Null(GameImage.Find(thrown));
        }
    }
}
