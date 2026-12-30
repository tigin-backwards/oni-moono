#nullable enable
using System;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace OniMoono.Host.Launch
{
    /// #160. A write the system refuses in the game's settings folder (Documents\Klei\
    /// OxygenNotIncluded on Windows: mods\mods.json, the saves, kplayerprefs.yaml) is told to the
    /// player once per start, with what to do about it, in the language of StartText. On Windows
    /// that is most often ransomware protection: Windows Security's Controlled folder access (or
    /// an antivirus's own) lets programs it doesn't know open files in Documents but refuses their
    /// writes, and Klei's OxygenNotIncluded.exe is known while Moono's OniMoono.exe is not. The
    /// game's Global.Awake then fails in KMod.Manager.Save (SetModLoadingInProgress), as the
    /// original's would, and the main menu never comes; a save fails with the game's "Unauthorized
    /// Access Exception" dialog.
    ///
    /// Nothing changes for the game: the exception is seen when it is thrown
    /// (AppDomain.FirstChanceException) and goes on as before, caught by the game or not. The
    /// message box shows on a thread of its own, so the thread that threw never waits on it.
    /// Plain .NET: the tests compile it in.
    internal sealed class WriteDenied
    {
        /// The game's settings folder, as PlayerLanguage.SettingsFolder gives it.
        readonly string folder;
        readonly bool windows;
        /// The program to allow (this process's executable).
        readonly string program;
        /// #181. Whether `program` is a versioned install's entry point (the GitHub install's,
        /// the Workshop's), which updates and version switches keep at the same path: the message
        /// then says it is allowed once. Controlled folder access allows programs by path, and
        /// the first Update from a release's player moves Moono to the GitHub install's entry
        /// point, a new path to allow.
        public bool StablePath;
        /// Whether Controlled folder access blocks (null: unknown).
        public Func<bool?> FolderAccessOn = ControlledFolderAccessOn;
        public Func<string, bool> ReadOnly = IsReadOnly;
        /// #243. Whether the path is a folder that is there: .NET gives this exception for opening
        /// a folder as a file too, with every right to it, so it says nothing about a refused
        /// write. The game does that with a paused mod (it opens Steam's copy as a zip, and is
        /// given its own copy's folder: Steamworks.MoonoModHolds) and catches it.
        public Func<string, bool> IsFolder = Directory.Exists;
        /// The player's message (a message box, a desktop dialog): null when none is shown.
        public Action<string>? Show;
        /// The crash window for a refusal whose reason isn't known (WriteDeniedOther), given the
        /// exception's text: true when it opens, and Show is then not used.
        public Func<string, bool>? Report;
        /// In the sandbox on Linux and macOS, which starts no programs (no desktop dialog of the
        /// game's own): the refused path goes to the launcher, which tells the player
        /// (SandboxDenied). Show is then not used.
        public Action<string>? Launcher;
        public Action<string> Log = _ => { };
        int told;
        [ThreadStatic] static bool inside;

        public WriteDenied(string folder, bool windows, string program)
        {
            this.folder = Normalize(Path.TrimEndingDirectorySeparator(folder), windows);
            this.windows = windows;
            this.program = program;
        }

        /// Watches every exception thrown in the process from now on.
        public void Install() => AppDomain.CurrentDomain.FirstChanceException += OnThrown;

        void OnThrown(object? sender, FirstChanceExceptionEventArgs args)
        {
            if (args.Exception is not UnauthorizedAccessException e || told != 0 || inside) return;
            // What this does may throw in turn (a file's attributes, the registry): those come
            // back here, and are ignored.
            inside = true;
            try { Handle(e); }
            catch (Exception) { } // the game's own exception is what matters
            finally { inside = false; }
        }

        /// Tells the player about `e` when it is a refused access in the settings folder, the
        /// first time: true when it was one.
        public bool Handle(UnauthorizedAccessException e)
        {
            if (PathIn(e.Message) is not { } path || IsFolder(path) || Interlocked.Exchange(ref told, 1) != 0) return false;
            if (Launcher is { } launcher)
            {
                Log($"write denied: {e.Message} (in the sandbox: the launcher tells the player)");
                launcher(path);
                return true;
            }
            var (name, message) = Message(path);
            if (name == StartText.WriteDeniedOther && Report?.Invoke(e.Message) == true)
            {
                Log($"write denied: {e.Message} ({name}; the crash window tells the player)");
                return true;
            }
            Log($"write denied: {e.Message} ({name}{(Show != null ? "; a message tells the player" : "; no message: " + DesktopDialog.NoDialogVariable + "=1")})");
            if (Show is { } show)
                new Thread(() => show(message)) { IsBackground = true, Name = "Moono write-denied message" }.Start();
            return true;
        }

        /// The path an UnauthorizedAccessException's message names ("Access to the path 'P' is
        /// denied."), when it is the settings folder or in it; else null.
        internal string? PathIn(string message)
        {
            var text = Normalize(message, windows);
            int start = text.IndexOf(folder, windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            if (start < 0) return null;
            int end = start + folder.Length;
            if (end < text.Length && text[end] != Path.DirectorySeparatorChar && text[end] != '\\' && text[end] != '/' && text[end] != '\'') return null;
            // The quote after the path (a folder's name may have one of its own).
            int quote = text.LastIndexOf('\'');
            return text[start..(quote >= end ? quote : end)];
        }

        static string Normalize(string text, bool windows) => windows ? text.Replace('/', '\\') : text;

        /// The message for `path`, in StartText's language, and its string's name for the log.
        internal (string Name, string Text) Message(string path)
        {
            if (!windows) return (StartText.WriteDeniedOther, StartText.Text(StartText.WriteDeniedOther, path));
            if (ReadOnly(path)) return (StartText.WriteDeniedReadOnly, StartText.Text(StartText.WriteDeniedReadOnly, path));
            var name = FolderAccessOn() == true ? StartText.WriteDeniedBlocked : StartText.WriteDenied;
            var text = StartText.Text(name, path, program);
            // Before "Then try again.", the message's last paragraph.
            if (StablePath)
            {
                int last = text.LastIndexOf("\n\n", StringComparison.Ordinal);
                var stays = StartText.Text(StartText.WriteDeniedStays);
                text = last < 0 ? text + "\n\n" + stays : text[..last] + "\n\n" + stays + text[last..];
            }
            return (name, text);
        }

        static bool IsReadOnly(string path)
        {
            try { return File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly); }
            catch (Exception) { return false; } // unknown: the general message
        }

        /// Windows Defender's Controlled folder access setting (EnableControlledFolderAccess: 1
        /// blocks; 0 off, 2 audits, 3 and 4 cover disk sectors only), from group policy first,
        /// then the local setting that Windows Security sets. Both keys read without
        /// administrator rights. Null when neither says.
        static bool? ControlledFolderAccessOn()
        {
            if (!OperatingSystem.IsWindows()) return null;
            foreach (var key in (string[])[@"SOFTWARE\Policies\Microsoft\Windows Defender\Windows Defender Exploit Guard\Controlled Folder Access",
                @"SOFTWARE\Microsoft\Windows Defender\Windows Defender Exploit Guard\Controlled Folder Access"])
            {
                try
                {
                    using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(key);
                    if (k?.GetValue("EnableControlledFolderAccess") is int value) return value == 1;
                }
                catch (Exception) { } // unreadable: the next one, else unknown
            }
            return null;
        }

        /// The player's message, unless this is a test run (ONI_HOST_NO_DIALOG=1): a message box
        /// in front of the game's window on Windows, else a desktop dialog when stderr is not a
        /// terminal (StandaloneLaunch.Tell). Null when none is shown.
        public static Action<string>? PlayerMessage(Func<string, string?> env)
        {
            if (DesktopDialog.Quiet(env, test: false)) return null;
            if (OperatingSystem.IsWindows()) return m => MessageBoxW(IntPtr.Zero, m, "Moono", 0x10u | 0x10000u | 0x40000u);
            return m => new DesktopDialog().Tell(m, error: true, test: false);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
    }
}
