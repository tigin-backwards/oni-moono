#nullable enable
using System;
using System.IO;
using System.Threading;
using OniMoono.Host.Launch;
using Xunit;

namespace OniMoono.Tests
{
    /// #160: a refused write in the game's settings folder is told to the player once, with the
    /// likely cause (WriteDenied), and nothing else.
    public sealed class WriteDeniedTests : IDisposable
    {
        const string Documents = @"C:\Users\admin\Documents\Klei\OxygenNotIncluded";
        const string Program = @"C:\Users\admin\AppData\Local\oni-moono\versioned\OniMoono.exe";
        readonly string folder = Path.Combine(Path.GetTempPath(), "oni-write-denied-" + Guid.NewGuid().ToString("N"), "Oxygen Not Included");

        public WriteDeniedTests() => Directory.CreateDirectory(Path.Combine(folder, "mods"));

        public void Dispose()
        {
            foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(Path.GetDirectoryName(folder)!, true);
        }

        static WriteDenied OnWindows(bool? folderAccess = null, bool readOnly = false) =>
            new(Documents, windows: true, Program) { FolderAccessOn = () => folderAccess, ReadOnly = _ => readOnly };

        static string Denied(string path) => $"Access to the path '{path}' is denied.";

        [Fact]
        public void ThePathInTheSettingsFolderIsFound()
        {
            var w = OnWindows();
            Assert.Equal(Documents + @"\mods\mods.json", w.PathIn(Denied(Documents + @"\mods\mods.json")));
            // Windows paths compare without case and either slash.
            Assert.Equal(@"C:\users\ADMIN\Documents\Klei\OxygenNotIncluded\save_files\a.sav",
                w.PathIn(Denied("C:/users/ADMIN/Documents/Klei/OxygenNotIncluded/save_files/a.sav")));
            Assert.Equal(Documents, w.PathIn(Denied(Documents)));
            // A quote in a folder's name stays in the path.
            Assert.Equal(Documents + @"\save_files\O'Brien's base\a.sav", w.PathIn(Denied(Documents + @"\save_files\O'Brien's base\a.sav")));
            Assert.Null(w.PathIn(Denied(Documents + @"Backup\mods\mods.json")));
            Assert.Null(w.PathIn(Denied(@"C:\Program Files (x86)\Steam\steamapps\common\OxygenNotIncluded\a.txt")));
            Assert.Null(w.PathIn("Access is denied."));
        }

        [Fact]
        public void TheMessageNamesTheLikelyCause()
        {
            var path = Documents + @"\mods\mods.json";
            var (name, text) = OnWindows(folderAccess: true).Message(path);
            Assert.Equal(StartText.WriteDeniedBlocked, name);
            Assert.Contains("Controlled folder access is on", text);
            Assert.Contains(path, text);
            Assert.Contains(Program, text);
            Assert.Contains("Allow an app through Controlled folder access", text);

            (name, text) = OnWindows(folderAccess: null).Message(path);
            Assert.Equal(StartText.WriteDenied, name);
            Assert.Contains("Ransomware protection most likely", text);
            Assert.Contains(Program, text);
            Assert.Equal(StartText.WriteDenied, OnWindows(folderAccess: false).Message(path).Name);

            // #181: a versioned install's entry point keeps its path through updates.
            Assert.DoesNotContain("allow it once", text);
            var stable = OnWindows(folderAccess: true);
            stable.StablePath = true;
            (name, text) = stable.Message(path);
            Assert.Equal(StartText.WriteDeniedBlocked, name);
            Assert.Contains(Program, text);
            Assert.EndsWith("so you allow it once.\n\nThen try again.", text);

            // A read-only file is the cause whatever the protection says.
            (name, text) = OnWindows(folderAccess: true, readOnly: true).Message(path);
            Assert.Equal(StartText.WriteDeniedReadOnly, name);
            Assert.Contains("clear Read-only", text);
            Assert.DoesNotContain(Program, text);

            (name, text) = new WriteDenied("/home/a/.config/unity3d/Klei/Oxygen Not Included", windows: false, "/x/OniMoono").Message("/p");
            Assert.Equal(StartText.WriteDeniedOther, name);
            Assert.Contains("/p", text);
        }

        /// Only a refusal without a known cause goes to the crash window, and to the message when
        /// no window opens.
        [Fact]
        public void AnUnknownCauseIsReported()
        {
            string home = "/home/a/.config/unity3d/Klei/Oxygen Not Included", why = Denied(home + "/mods/mods.json");
            foreach (var opens in new[] { true, false })
            {
                string? reported = null;
                using var shown = new ManualResetEventSlim();
                var other = new WriteDenied(home, windows: false, "/x/OniMoono") { Report = w => { reported = w; return opens; }, Show = _ => shown.Set() };
                Assert.True(other.Handle(new UnauthorizedAccessException(why)));
                Assert.Equal(why, reported);
                Assert.Equal(!opens, shown.Wait(opens ? 200 : 10000, TestContext.Current.CancellationToken));
            }

            using var told = new ManualResetEventSlim();
            var known = OnWindows();
            known.Report = _ => throw new InvalidOperationException("a known cause was reported");
            known.Show = _ => told.Set();
            Assert.True(known.Handle(new UnauthorizedAccessException(Denied(Documents + @"\mods\mods.json"))));
            Assert.True(told.Wait(10000, TestContext.Current.CancellationToken));
        }

        /// #243: opening a folder as a file throws the same exception, with nothing refused. The
        /// next real refusal is still told.
        [Fact]
        public void AFolderOpenedAsAFileIsNotToldAbout()
        {
            int reported = 0;
            var w = new WriteDenied(folder, windows: false, "/x/OniMoono") { Report = _ => { reported++; return true; } };
            var opened = Assert.Throws<UnauthorizedAccessException>(() => File.OpenRead(Path.Combine(folder, "mods")));
            Assert.False(w.Handle(opened));
            Assert.Equal(0, reported);
            Assert.True(w.Handle(new UnauthorizedAccessException(Denied(Path.Combine(folder, "mods", "mods.json")))));
            Assert.Equal(1, reported);
        }

        /// A real refused write (a read-only file; not as root, which may write anyway) is told
        /// once; one outside the folder never.
        [Fact]
        public void ARefusedWriteIsToldOnce()
        {
            var mods = Path.Combine(folder, "mods", "mods.json");
            File.WriteAllText(mods, "{}");
            File.SetAttributes(mods, FileAttributes.ReadOnly);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(mods, UnixFileMode.UserRead);
            var outside = Path.Combine(Path.GetDirectoryName(folder)!, "elsewhere.json");
            File.WriteAllText(outside, "{}");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(outside, UnixFileMode.UserRead);
            File.SetAttributes(outside, FileAttributes.ReadOnly);
            var refused = Refused(mods);
            if (refused == null) return; // the user may write it anyway (root)
            string? shown = null;
            using var done = new ManualResetEventSlim();
            string? logged = null;
            var w = new WriteDenied(folder, OperatingSystem.IsWindows(), "/x/OniMoono")
            {
                Show = m => { shown = m; done.Set(); },
                Log = l => logged = l,
            };
            Assert.False(w.Handle(Refused(outside)!));
            Assert.True(w.Handle(refused));
            Assert.True(done.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.Contains(mods, shown);
            Assert.Contains("write denied: ", logged);
            Assert.Contains("a message tells the player", logged);
            Assert.False(w.Handle(Refused(mods)!));
        }

        /// In the sandbox (Linux, macOS) the game starts no dialog program: the path goes to the
        /// launcher, once, and no message of the game's own is shown.
        [Fact]
        public void InTheSandboxThePathGoesToTheLauncher()
        {
            var listed = Path.Combine(folder, "save_files", "colony", "auto_save");
            string? sent = null, shown = null, logged = null;
            var w = new WriteDenied(folder, windows: false, "/x/OniMoono") { Show = m => shown = m, Launcher = p => sent = p, Log = l => logged = l };
            Assert.True(w.Handle(new UnauthorizedAccessException($"Access to the path '{listed}' is denied.")));
            Assert.Equal(listed, sent);
            Assert.Null(shown);
            Assert.Contains("the launcher tells the player", logged);
            Assert.False(w.Handle(new UnauthorizedAccessException($"Access to the path '{listed}' is denied.")));
        }

        /// Installed, it sees an exception the thrower catches itself, as the game's FileUtil
        /// and SaveLoader.Save catch theirs; the exception goes on unchanged.
        [Fact]
        public void ACaughtExceptionIsSeen()
        {
            var save = Path.Combine(folder, "a.sav");
            File.WriteAllText(save, "x");
            File.SetAttributes(save, FileAttributes.ReadOnly);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(save, UnixFileMode.UserRead);
            string? logged = null;
            new WriteDenied(folder, OperatingSystem.IsWindows(), "/x/OniMoono") { Log = l => logged = l }.Install();
            var refused = Refused(save);
            if (refused == null) return;
            Assert.NotNull(logged);
            Assert.Contains("no message: ONI_HOST_NO_DIALOG=1", logged);
            Assert.Contains(save, refused.Message);
        }

        static UnauthorizedAccessException? Refused(string path)
        {
            try
            {
                using var s = new FileStream(path, FileMode.Create, FileAccess.Write);
                return null;
            }
            catch (UnauthorizedAccessException e) { return e; }
        }
    }
}
