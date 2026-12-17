#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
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

        public void Dispose() => Directory.Delete(Path.GetDirectoryName(Path.GetDirectoryName(host))!, true);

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
