#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using OniMoono.Host.Launch;
using Xunit;

namespace OniMoono.Tests
{
    /// crashes#44: Moono's own mscorlib.dll was there but "not found" as Harmony first loaded,
    /// inside MonoTypeOrder's type initializer, as the preload loaded a game assembly. That is
    /// the message to allow Moono's folder in the antivirus (OwnFiles), not a crash; and not a
    /// fault of Moono's image of the game assembly (GameImage.NotTheImage).
    public sealed class OwnFilesTests : IDisposable
    {
        readonly string host = Path.Combine(Path.GetTempPath(), "oni-own-files-" + Guid.NewGuid().ToString("N"), "player", "2026.12.16.01");
        string Mscorlib => Path.Combine(host, "mscorlib.dll");

        public OwnFilesTests()
        {
            Directory.CreateDirectory(host);
            StartText.Use(null);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path.GetDirectoryName(Path.GetDirectoryName(host))!, true);
            }
            // Windows: an assembly a collectible context loaded stays mapped until a collection.
            catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
            {
            }
        }

        const string MscorlibName = "mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";

        /// A FileLoadException with the HRESULT the runtime gives it.
        sealed class LoadFailure : FileLoadException
        {
            public LoadFailure(string fileName, uint hresult) : base("could not load", fileName) => HResult = unchecked((int)hresult);
        }

        /// As the report's: the preload's FileLoadException for the game assembly, around
        /// MonoTypeOrder's type initializer, around mscorlib's "file not found".
        static Exception AsReported(Exception inner) =>
            new FileLoadException("Uncaught exception during type initialization.", "Assembly-CSharp-firstpass, Culture=neutral, PublicKeyToken=null",
                new TypeInitializationException("OniMoono.Host.MonoTypeOrder", inner));

        OwnFiles.Blocked? Find(Exception e, string[] trusted, bool exists = true) => OwnFiles.Find(e, host, trusted, _ => exists);

        [Fact]
        public void AnOwnAssemblyThereButNotFoundIsBlocked()
        {
            var e = AsReported(new FileNotFoundException("The system cannot find the file specified.", MscorlibName));
            var blocked = Find(e, ["/usr/share/dotnet/System.Private.CoreLib.dll", Mscorlib]);
            Assert.NotNull(blocked);
            Assert.Equal(Mscorlib, blocked.Path);
            Assert.Equal(unchecked((int)0x80070002), blocked.HResult);
        }

        [Fact]
        public void AccessDeniedAndAPathInASubfolderAreBlocked()
        {
            var facade = Path.Combine(host, "engine", "UnityEngine.CoreModule.dll");
            var blocked = Find(AsReported(new LoadFailure(facade, 0x80070005)), []);
            Assert.Equal(facade, blocked?.Path);
            Assert.Equal(unchecked((int)0x80070005), blocked?.HResult);
        }

        /// crashes#46: a facade in engine/ that another program held (ERROR_SHARING_VIOLATION) as a
        /// field's type first resolved, wrapped by the runtime as its resolver's failure; a lock
        /// violation is the same.
        [Fact]
        public void AnOwnFileInUseIsBlocked()
        {
            var facade = Path.Combine(host, "engine", "UnityEngine.TextRenderingModule.dll");
            foreach (var hresult in new uint[] { 0x80070020, 0x80070021 })
            {
                var e = new FileLoadException("Could not load", "UnityEngine.TextRenderingModule, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null",
                    new LoadFailure(facade, hresult));
                var blocked = Find(e, []);
                Assert.Equal(facade, blocked?.Path);
                Assert.Equal(unchecked((int)hresult), blocked?.HResult);
            }
            Assert.Null(Find(new LoadFailure(Path.Combine(host, "engine", "UnityEngine.TextRenderingModule.dll"), 0x80070020), [], exists: false));
        }

        /// A file another process holds is tried again for a moment (1.5 s), each try in the log;
        /// opened in that time, it loads.
        [Fact]
        public void AFileInUseIsTriedAgainForAMoment()
        {
            var path = Path.Combine(host, "engine", "UnityEngine.TextRenderingModule.dll");
            var log = new List<string>();
            var slept = new List<TimeSpan>();
            int tries = 0;
            var opened = GameFiles.OpenShortly(path, () => ++tries < 3 ? throw new LoadFailure(path, 0x80070020) : "loaded", log.Add, sleep: slept.Add);
            Assert.Equal("loaded", opened);
            Assert.Equal([TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200)], slept);
            Assert.Equal(3, log.Count);
            Assert.Contains("try 1 of 5, 0x80070020", log[0]);
            Assert.Contains("opened after 3 tries", log[2]);

            log.Clear();
            slept.Clear();
            tries = 0;
            var thrown = Assert.Throws<LoadFailure>(() => GameFiles.OpenShortly<string>(path, () => { tries++; throw new LoadFailure(path, 0x80070021); }, log.Add, sleep: slept.Add));
            Assert.Equal(5, tries);
            Assert.Equal(TimeSpan.FromMilliseconds(1500), slept.Aggregate(TimeSpan.Zero, (a, b) => a + b));
            Assert.Contains("given up", log[^1]);
            Assert.Equal(path, OwnFiles.Find(thrown, host, [], _ => true)?.Path);
        }

        /// Not found and access denied are not waited for: an antivirus that took or blocks the
        /// file does not let it go in a moment.
        [Fact]
        public void OtherFailuresAreNotTriedAgain()
        {
            var path = Path.Combine(host, "engine", "UnityEngine.CoreModule.dll");
            foreach (var hresult in new uint[] { 0x80070002, 0x80070005 })
            {
                int tries = 0;
                var log = new List<string>();
                Assert.Throws<LoadFailure>(() => GameFiles.OpenShortly<string>(path, () => { tries++; throw new LoadFailure(path, hresult); }, log.Add, sleep: _ => { }));
                Assert.Equal(1, tries);
                Assert.Empty(log);
            }
        }

        /// Windows: the runtime's own failure for an assembly file another process holds without
        /// sharing, and its load once that process lets it go (no failure the runtime remembers).
        [Fact]
        public async Task TheRuntimeLoadsAnOwnFileOnceItIsReleased()
        {
            if (!OperatingSystem.IsWindows()) return;
            var copy = Path.Combine(host, "packages", "Moono.Own.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(typeof(OwnFilesTests).Assembly.Location, copy);
            var context = new AssemblyLoadContext("own files in use", isCollectible: true);
            var log = new List<string>();
            try
            {
                var holder = new FileStream(copy, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                var thrown = Assert.ThrowsAny<IOException>(() => context.LoadFromAssemblyPath(copy));
                Assert.True(GameFiles.InUse(thrown), $"not in use: {thrown.GetType().Name} 0x{thrown.HResult:X8} {thrown.Message}");
                Assert.Equal(copy, OwnFiles.Find(thrown, host, [], File.Exists)?.Path);
                var release = Task.Delay(250, TestContext.Current.CancellationToken).ContinueWith(_ => holder.Dispose(), TestContext.Current.CancellationToken);
                var loaded = GameFiles.OpenShortly(copy, () => context.LoadFromAssemblyPath(copy), log.Add);
                await release;
                Assert.Equal(typeof(OwnFilesTests).Assembly.GetName().Name, loaded.GetName().Name);
                Assert.Contains("opened after", log[^1]);
            }
            finally
            {
                context.Unload();
            }
        }

        /// Not the message: a file that is really gone (the versioned start's check tells that),
        /// one outside Moono's folder (the framework's, the game's), an assembly the runtime takes
        /// from elsewhere, another load failure (a version mismatch), or no load failure at all.
        [Fact]
        public void OtherFailuresAreNotBlocked()
        {
            var notFound = AsReported(new FileNotFoundException("not found", MscorlibName));
            Assert.Null(Find(notFound, [Mscorlib], exists: false));
            Assert.Null(Find(notFound, ["/usr/share/dotnet/shared/Microsoft.NETCore.App/10.0.0/mscorlib.dll"]));
            Assert.Null(Find(notFound, []));
            Assert.Null(Find(AsReported(new FileNotFoundException("not found", "/game/OxygenNotIncluded_Data/Managed/Assembly-CSharp.dll")), []));
            Assert.Null(Find(AsReported(new LoadFailure(MscorlibName, 0x80131040)), [Mscorlib]));
            Assert.Null(Find(AsReported(new InvalidOperationException("a bug")), [Mscorlib]));
            Assert.Null(Find(new FileNotFoundException("not found", "not, a=valid, name=="), [Mscorlib]));
        }

        /// The runtime's own exception for an assembly file it may not open (Linux: no read
        /// permission), as the resolver's LoadFromAssemblyPath throws it.
        [Fact]
        public void TheRuntimesExceptionForAnUnreadableFileIsBlocked()
        {
            if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
            var copy = Path.Combine(host, "packages", "Moono.Own.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(typeof(OwnFilesTests).Assembly.Location, copy);
            File.SetUnixFileMode(copy, UnixFileMode.None);
            var context = new AssemblyLoadContext("own files", isCollectible: true);
            try
            {
                var thrown = Assert.ThrowsAny<Exception>(() => context.LoadFromAssemblyPath(copy));
                var blocked = OwnFiles.Find(thrown, host, [], File.Exists);
                Assert.True(blocked != null, $"not found as blocked: {thrown.GetType().Name} 0x{thrown.HResult:X8} {thrown.Message}");
                Assert.Equal(copy, blocked.Path);
                Assert.Contains("a plain read of it fails too", OwnFiles.LogLine(blocked, thrown));
            }
            finally
            {
                context.Unload();
                File.SetUnixFileMode(copy, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }

        [Fact]
        public void TheMessageNamesTheFileAndTheInstallFolder()
        {
            var root = Path.GetDirectoryName(Path.GetDirectoryName(host))!;
            Assert.Equal(root, OwnFiles.Folder(host, v => v == "ONI_MOONO_INSTALL_ROOT" ? root : null));
            Assert.Equal(host, OwnFiles.Folder(host, _ => null));
            Assert.Equal(host, OwnFiles.Folder(host, _ => Path.Combine(Path.GetTempPath(), "elsewhere")));

            var message = OwnFiles.Message(new OwnFiles.Blocked(Mscorlib, unchecked((int)0x80070002)), root);
            Assert.Equal($"Moono couldn't open one of its own files, although it is there:\n{Mscorlib}\n\n"
                + $"Your antivirus or other security software most likely blocks it. Add Moono's folder to its exclusions:\n{root}\n\nThen start Moono again.", message);
            var log = OwnFiles.LogLine(new OwnFiles.Blocked(Mscorlib, unchecked((int)0x80070002)), new FileNotFoundException("x", MscorlibName));
            Assert.Contains("(0x80070002)", log);
            Assert.Contains(Mscorlib, log);
        }

        /// crashes#47: a versioned install's netstandard.dll, zeros on disk after the computer
        /// stopped during the install, is "file not found" to the runtime, and a plain read of it
        /// works. Its saved release manifest tells it apart from a blocked file: the message is to
        /// delete the version's folder. A file that matches, one the manifest doesn't list, and a
        /// folder without a manifest keep the antivirus message.
        [Fact]
        public void AFileThatDiffersFromTheSavedManifestIsDamaged()
        {
            var root = Path.GetDirectoryName(Path.GetDirectoryName(host))!;
            var netstandard = Path.Combine(host, "netstandard.dll");
            var facade = Path.Combine(host, "engine", "UnityEngine.CoreModule.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(facade)!);
            byte[] real = [0x4d, 0x5a, 0x90, 0x00, 1, 2, 3];
            File.WriteAllBytes(netstandard, new byte[real.Length]);
            File.WriteAllBytes(facade, real);
            var blocked = new OwnFiles.Blocked(netstandard, unchecked((int)0x80070002));
            var notFound = new FileNotFoundException("", "netstandard, Version=2.0.0.0, Culture=neutral, PublicKeyToken=cc7b13ffcd2ddd51");
            Assert.False(OwnFiles.Damaged(netstandard, host));
            Assert.StartsWith("Moono couldn't open one of its own files", OwnFiles.Message(blocked, root, host));

            var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(real));
            File.WriteAllText(Path.Combine(host, "SHA256SUMS"), $"{hash}  player/netstandard.dll\n{hash}  player/engine/UnityEngine.CoreModule.dll\n");
            Assert.True(OwnFiles.Damaged(netstandard, host));
            Assert.False(OwnFiles.Damaged(facade, host));
            Assert.False(OwnFiles.Damaged(Path.Combine(host, "Other.dll"), host));
            Assert.Equal($"One of Moono's own files is damaged:\n{netstandard}\n\n"
                + "It doesn't match the file Moono installed. This can happen when the computer stops while Moono installs an update. "
                + $"To repair it, delete this folder, then start the game again:\n{host}", OwnFiles.Message(blocked, root, host));
            Assert.Contains("doesn't match its version's release manifest", OwnFiles.LogLine(blocked, notFound, host));
            Assert.StartsWith("Moono couldn't open", OwnFiles.Message(new OwnFiles.Blocked(facade, unchecked((int)0x80070002)), root, host));

            // As the runtime gives it, empty message and all: found through the trusted list.
            Assert.Equal(netstandard, OwnFiles.Find(new TypeInitializationException("OniMoono.Host.PathGridPagesRewrite", notFound), host, [netstandard], File.Exists)?.Path);
        }

        /// Moono's image of the game assembly is not made again for a failure that isn't the
        /// image's: the exception goes on as it is.
        [Fact]
        public void ATypeInitializerOrAnotherAssemblyIsNotTheImage()
        {
            const string path = "/game/OxygenNotIncluded_Data/Managed/Assembly-CSharp-firstpass.dll";
            Assert.True(GameImage.NotTheImage(new TypeInitializationException("OniMoono.Host.MonoTypeOrder", new FileNotFoundException("x", MscorlibName)), path));
            Assert.True(GameImage.NotTheImage(new FileLoadException("x", "Harmony, Version=2.0.0.0"), path));
            Assert.True(GameImage.NotTheImage(new InvalidOperationException("x", new FileNotFoundException("x", "/elsewhere/Other.dll")), path));
            Assert.False(GameImage.NotTheImage(new BadImageFormatException("Bad IL format."), path));
            Assert.False(GameImage.NotTheImage(new BadImageFormatException("Bad IL format.", path), path));
            Assert.False(GameImage.NotTheImage(new FileLoadException("x", "Assembly-CSharp-firstpass, Culture=neutral, PublicKeyToken=null"), path));

            var tries = new List<bool>();
            var log = new List<string>();
            var thrown = Assert.Throws<TypeInitializationException>(() => GameImage.Load(path, cached =>
            {
                tries.Add(cached);
                throw new TypeInitializationException("OniMoono.Host.MonoTypeOrder", new FileNotFoundException("x", MscorlibName));
            }, log.Add));
            Assert.Equal([true], tries);
            Assert.Empty(log);
            Assert.Equal(Mscorlib, OwnFiles.Find(thrown, host, [Mscorlib], _ => true)?.Path);
        }
    }
}
