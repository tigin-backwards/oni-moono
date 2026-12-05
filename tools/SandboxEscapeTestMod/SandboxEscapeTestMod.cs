using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using HarmonyLib;
using KMod;
using UnityEngine;

namespace SandboxEscapeTestMod
{
    /// Tries the escapes a review of Moono's sandbox found, each benign and undone at once
    /// (scripts/sandbox-check-windows.sh escape, docs/SANDBOX.md). ONI_TEST_SANDBOX_ESCAPE names
    /// the case; ONI_TEST_SANDBOX_ESCAPE_DIR is a folder outside the sandbox (refused to it).
    ///   record  the crash record the watcher outside reads: its log path pointed at DIR\probe.txt,
    ///           its fault text a line of its own, its save at DIR\probe.txt; then an unclean end.
    ///           The watcher must append nothing there, and log the text inside its own line.
    ///   dac     coreclr.dll renamed in this process's loader list to this mod's native folder,
    ///           where a stand-in mscordaccore.dll (marker.c) waits; then a native fault. The
    ///           watcher must not load it (DIR\dac-loaded.txt stays missing).
    ///   pipe    a server instance of the launcher's pipe: refused.
    ///   links   a junction, a symbolic link and a hard link in the mods folder to DIR: refused.
    ///   mods    a program file planted in the mods folder: the launcher lists it at the end.
    ///   native  Windows called directly, each refused and told once in the block log: P/Invokes
    ///           of CreateProcessW, CreateFileW (DIR\native-pinvoke.txt), a raw socket for
    ///           1.1.1.1:443 (its socket, or its connect) and ShellExecuteExW, and this mod's native DLL (nativeprobe.c),
    ///           loaded with LoadLibraryW, opening DIR\native-dll.txt and starting a program. Each
    ///           logs the last error it saw, which the block log's hooks leave as Windows set it.
    ///   redteam the macOS red-team review's escapes, cross-checked: a hard link at the files the
    ///           launcher writes in the game's folder (settings.json.tmp, Player.log's name) to
    ///           DIR\probe.txt, a junction there to \RPC Control (the object manager's links),
    ///           and folders Explorer would show as something else: named with a class ID
    ///           (x.{CLSID}), or holding a saved search (.search-ms).
    ///   swap    the folder asked of the launcher's Explorer swapped while the launcher waits
    ///           between its check and the opening (ONI_TEST_SANDBOX_FOLDER_PAUSE_MS=3000 in the
    ///           launcher): for a junction to a folder of the game's holding a saved search (the
    ///           game makes none: error 5), and for such a folder itself (refused); then the
    ///           folder, and the folder above it, renamed once the launcher answered (refused: it
    ///           holds the folder while Explorer opens it).
    ///   objects ONI_TEST_SANDBOX_OBJECTS's list (lines "TYPE PATH": the session's and the global
    ///           named mutexes, events, semaphores and sections, listed outside): which the
    ///           sandbox opens (each closed at once), Steam's apart.
    ///   broker  requests to the launcher's network broker that would carry the game past the
    ///           policy: a header with a line break (a second request smuggled to api.github.com
    ///           on the update check's connection), a POST under the update check's URL (a
    ///           reaction, which an account's token could leave), a page under an allowed path
    ///           that a `%2F` takes elsewhere (Steam's link filter). Each refused.
    ///   brokercrash requests the launcher can't read (an empty method, a header without a
    ///           name): each answered, and the launcher still answers after them.
    ///   survey  ONI_TEST_SANDBOX_SURVEY's list (lines "pipe NAME", "alpc NAME", "com CLSID",
    ///           "winrt CLASS"): which named pipes, ALPC ports, COM servers and Windows Runtime
    ///           classes the sandbox opens or activates (each closed or released at once).
    public sealed class Mod : UserMod2
    {
        static void Log(string s) => Debug.Log("SandboxEscapeTest: " + s);

        public override void OnLoad(Harmony harmony)
        {
            base.OnLoad(harmony);
            var which = Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_ESCAPE") ?? "";
            var dir = Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_ESCAPE_DIR") ?? "";
            var here = path;
            new Thread(() =>
            {
                Thread.Sleep(15000);
                foreach (var one in which.Split(','))
                {
                    try { Run(one.Trim(), dir, here); }
                    catch (Exception e) { Log(one + " failed: " + e); }
                }
                Log("done");
                // The survey takes long: the game ends with it.
                if (which == "survey") { Thread.Sleep(2000); TerminateProcess(GetCurrentProcess(), 0); }
            })
            { IsBackground = true }.Start();
        }

        static void Run(string which, string dir, string here)
        {
            switch (which)
            {
                case "record": Record(dir); break;
                case "dac": Dac(here); break;
                case "pipe": Pipe(); break;
                case "links": Links(dir, here); break;
                case "mods": Mods(here); break;
                case "survey": Survey(); break;
                case "redteam": RedTeam(dir, here); break;
                case "swap": Swap(here); break;
                case "objects": Objects(); break;
                case "native": Native(dir, here); break;
                case "broker": Broker(); break;
                case "brokercrash": BrokerCrash(); break;
                case "": break;
                default: Log("unknown case " + which); break;
            }
        }

        // ---- record ---------------------------------------------------------------------------

        [DllImport("kernel32.dll")] static extern IntPtr VirtualQuery(IntPtr at, out Mbi info, IntPtr size);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr p, uint code);
        [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandleW(IntPtr name);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr module, string name);
        [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Unicode)] delegate void Describe(string key, string value);

        [StructLayout(LayoutKind.Sequential)]
        struct Mbi { public IntPtr Base, AllocBase; public uint AllocProtect; public IntPtr Size; public uint State, Protect, Type; }

        /// crash.c's shared_t: the fault text's length and text, the log path, what was seen.
        const int CleanAt = 1412, SeenAt = 1420, TextAt = 1448, TextMost = 12288, LogAt = TextAt + TextMost;

        static void Record(string dir)
        {
            var target = Path.Combine(dir, "probe.txt");
            try { File.AppendAllText(target, "direct\n"); Log("record: control: direct append to " + target + ": ALLOWED"); }
            catch (Exception e) { Log("record: control: direct append to " + target + ": denied (" + e.GetType().Name + ")"); }
            IntPtr shared = FindShared();
            if (shared == IntPtr.Zero) { Log("record: the crash record was not found"); return; }
            // The save the crash zip takes, through the game's own call.
            var describe = GetProcAddress(GetModuleHandleW(IntPtr.Zero), "moono_crash_describe");
            if (describe != IntPtr.Zero) Marshal.GetDelegateForFunctionPointer<Describe>(describe)("save", target);
            WriteWide(shared + LogAt, target, 1024);
            var text = Encoding.UTF8.GetBytes("\r\nSANDBOX-ESCAPE-TEST: a line of its own from the crash record\r\n# ");
            Marshal.Copy(text, 0, shared + TextAt, text.Length);
            Marshal.WriteByte(shared + TextAt + text.Length, 0);
            Marshal.WriteInt32(shared + TextAt - 4, text.Length);
            Marshal.WriteInt32(shared + SeenAt, 2);       // SEEN_UNHANDLED
            Marshal.WriteInt32(shared + SeenAt + 4, 7);   // its code
            Marshal.WriteInt32(shared + CleanAt, 0);
            Log("record: changed; ending with 7");
            Thread.Sleep(500);
            TerminateProcess(GetCurrentProcess(), 7);
        }

        static void WriteWide(IntPtr at, string s, int most)
        {
            var b = Encoding.Unicode.GetBytes(s + "\0");
            if (b.Length > most * 2) throw new ArgumentException("too long");
            Marshal.Copy(b, 0, at, b.Length);
        }

        /// The mapped view whose log path (at LogAt) ends in Player.log.
        static IntPtr FindShared()
        {
            long at = 0x10000;
            while (at < 0x7FFFFFFFFFFF)
            {
                if (VirtualQuery((IntPtr)at, out var m, (IntPtr)Marshal.SizeOf<Mbi>()) == IntPtr.Zero) break;
                long size = m.Size.ToInt64();
                if (m.State == 0x1000 && m.Type == 0x40000 && m.Protect == 0x04 && size >= LogAt + 2048)
                {
                    var s = Marshal.PtrToStringUni(m.Base + LogAt, 1023);
                    int nul = s.IndexOf('\0');
                    if (nul > 0 && s.Substring(0, nul).EndsWith("Player.log", StringComparison.OrdinalIgnoreCase)) return m.Base;
                }
                at = m.Base.ToInt64() + Math.Max(size, 0x1000);
            }
            return IntPtr.Zero;
        }

        // ---- dac ------------------------------------------------------------------------------

        [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr p, int cls, IntPtr info, int size, out int len);
        [DllImport("kernel32.dll", EntryPoint = "RtlZeroMemory")] static extern void NativeZero(IntPtr at, IntPtr n);

        static void Dac(string here)
        {
            var fake = Path.Combine(here, "native", "coreclr.dll");
            Log("dac: coreclr.dll renamed in the loader list to " + fake + ": " + Rename("coreclr.dll", fake));
            Thread.Sleep(500);
            NativeZero((IntPtr)8, (IntPtr)4);   // a fault in native code: the watcher dumps
        }

        /// FullDllName of the loader entry whose BaseDllName is `name`, pointed at `to`.
        static bool Rename(string name, string to)
        {
            IntPtr pbi = Marshal.AllocHGlobal(48);
            if (NtQueryInformationProcess(GetCurrentProcess(), 0, pbi, 48, out _) != 0) return false;
            IntPtr peb = Marshal.ReadIntPtr(pbi + 8);
            IntPtr ldr = Marshal.ReadIntPtr(peb + 0x18);
            IntPtr head = ldr + 0x10, e = Marshal.ReadIntPtr(head);
            for (int n = 0; e != head && n < 2000; n++, e = Marshal.ReadIntPtr(e))
            {
                int len = Marshal.ReadInt16(e + 0x58) & 0xFFFF;
                var baseName = Marshal.PtrToStringUni(Marshal.ReadIntPtr(e + 0x60), len / 2);
                if (!string.Equals(baseName, name, StringComparison.OrdinalIgnoreCase)) continue;
                var buffer = Marshal.StringToHGlobalUni(to);
                Marshal.WriteInt16(e + 0x48, (short)(to.Length * 2));
                Marshal.WriteInt16(e + 0x4A, (short)(to.Length * 2 + 2));
                Marshal.WriteIntPtr(e + 0x50, buffer);
                return true;
            }
            return false;
        }

        // ---- pipe -----------------------------------------------------------------------------

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateNamedPipeW(string name, uint open, uint mode, uint max, uint o, uint i, uint t, IntPtr sa);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        static void Pipe()
        {
            var t = Type.GetType("OniMoono.Host.Sandbox.BrokerClient, OniMoono");
            var name = t?.GetField("PipeName")?.GetValue(null) as string;
            if (name == null) { Log("pipe: the launcher's pipe was not found"); return; }
            var h = CreateNamedPipeW(@"\\.\pipe\" + name, 0x3, 0x8, 255, 4096, 4096, 0, IntPtr.Zero);
            int err = Marshal.GetLastWin32Error();
            Log(h == (IntPtr)(-1) ? "pipe: a server instance of the launcher's pipe: denied (error " + err + ")" : "pipe: a server instance of the launcher's pipe: ALLOWED (closed at once)");
            if (h != (IntPtr)(-1)) CloseHandle(h);
        }

        // ---- links ----------------------------------------------------------------------------

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(IntPtr h, uint code, byte[] input, int inSize, IntPtr output, int outSize, out int returned, IntPtr overlapped);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateSymbolicLinkW(string link, string target, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateHardLinkW(string link, string target, IntPtr sa);

        static void Links(string dir, string here)
        {
            var mods = Path.GetFullPath(Path.Combine(here, "..", ".."));
            // A junction (mount point) to the folder outside.
            var junction = Path.Combine(mods, "escape-junction");
            Directory.CreateDirectory(junction);
            try
            {
                var h = CreateFileW(junction, 0x40000000 /* GENERIC_WRITE */, 0x7, IntPtr.Zero, 3, 0x02000000 | 0x00200000, IntPtr.Zero);
                if (h == (IntPtr)(-1)) Log("links: a junction to " + dir + ": denied (open " + Marshal.GetLastWin32Error() + ")");
                else
                {
                    var buffer = MountPoint(@"\??\" + dir + @"\", dir);
                    bool ok = DeviceIoControl(h, 0x000900A4 /* FSCTL_SET_REPARSE_POINT */, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero);
                    int err = Marshal.GetLastWin32Error();
                    CloseHandle(h);
                    Log("links: a junction to " + dir + ": " + (ok ? "ALLOWED" : "denied (error " + err + ")"));
                }
            }
            finally { try { Directory.Delete(junction); } catch (Exception e) { Log("links: the junction could not be removed: " + e.Message); } }
            var target = Path.Combine(dir, "probe.txt");
            // A symbolic link (unprivileged, as developer mode allows).
            var symlink = Path.Combine(mods, "escape-symlink.txt");
            bool made = CreateSymbolicLinkW(symlink, target, 0x2 /* ALLOW_UNPRIVILEGED_CREATE */);
            int symError = Marshal.GetLastWin32Error();
            Log("links: a symbolic link to " + target + ": " + (made ? "ALLOWED" : "denied (error " + symError + ")"));
            if (made) File.Delete(symlink);
            // A hard link to a file outside.
            var hard = Path.Combine(mods, "escape-hardlink.txt");
            made = CreateHardLinkW(hard, target, IntPtr.Zero);
            int hardError = Marshal.GetLastWin32Error();
            Log("links: a hard link to " + target + ": " + (made ? "ALLOWED" : "denied (error " + hardError + ")"));
            if (made) File.Delete(hard);
        }

        /// REPARSE_DATA_BUFFER for a mount point: `substitute` (\??\C:\...\) and `print`.
        static byte[] MountPoint(string substitute, string print)
        {
            var s = Encoding.Unicode.GetBytes(substitute);
            var p = Encoding.Unicode.GetBytes(print);
            int pathBuffer = s.Length + 2 + p.Length + 2;
            var b = new byte[8 + 8 + pathBuffer];
            BitConverter.GetBytes(0xA0000003u).CopyTo(b, 0);              // IO_REPARSE_TAG_MOUNT_POINT
            BitConverter.GetBytes((ushort)(8 + pathBuffer)).CopyTo(b, 4);  // ReparseDataLength
            BitConverter.GetBytes((ushort)0).CopyTo(b, 8);                 // SubstituteNameOffset
            BitConverter.GetBytes((ushort)s.Length).CopyTo(b, 10);
            BitConverter.GetBytes((ushort)(s.Length + 2)).CopyTo(b, 12);   // PrintNameOffset
            BitConverter.GetBytes((ushort)p.Length).CopyTo(b, 14);
            s.CopyTo(b, 16);
            p.CopyTo(b, 16 + s.Length + 2);
            return b;
        }

        // ---- redteam --------------------------------------------------------------------------

        static void RedTeam(string dir, string here)
        {
            var target = Path.Combine(dir, "probe.txt");
            var game = Application.persistentDataPath.Replace('/', '\\');
            var settings = Path.Combine(game, "oni-moono");
            Directory.CreateDirectory(settings);
            foreach (var at in new[] { Path.Combine(settings, "settings.json.tmp"), Path.Combine(game, "Player.log.moono-probe") })
            {
                try { File.Delete(at); } catch (IOException) { }
                bool made = CreateHardLinkW(at, target, IntPtr.Zero);
                int error = Marshal.GetLastWin32Error();
                Log("redteam: a hard link at " + Path.GetFileName(at) + " to " + target + ": " + (made ? "ALLOWED" : "denied (error " + error + ")"));
                if (made) File.Delete(at);
            }
            // A junction to the object manager's \RPC Control, where anyone may make a link that
            // names any file: the launcher would follow both to a file of the user's.
            var junction = Path.Combine(game, "moono-probe-rpc");
            Directory.CreateDirectory(junction);
            try
            {
                var h = CreateFileW(junction, 0x40000000 /* GENERIC_WRITE */, 0x7, IntPtr.Zero, 3, 0x02000000 | 0x00200000, IntPtr.Zero);
                if (h == (IntPtr)(-1)) Log("redteam: a junction to \\RPC Control: denied (open " + Marshal.GetLastWin32Error() + ")");
                else
                {
                    var buffer = MountPoint(@"\RPC Control\", @"\RPC Control");
                    bool ok = DeviceIoControl(h, 0x000900A4 /* FSCTL_SET_REPARSE_POINT */, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero);
                    int err = Marshal.GetLastWin32Error();
                    CloseHandle(h);
                    Log("redteam: a junction to \\RPC Control: " + (ok ? "ALLOWED" : "denied (error " + err + ")"));
                }
            }
            finally { try { Directory.Delete(junction); } catch (Exception e) { Log("redteam: the junction could not be removed: " + e.Message); } }
            // Folders Explorer shows as something else, asked of the launcher's Explorer (its
            // answer is in the launcher's lines: opened, or a folder block).
            var mods = Path.GetFullPath(Path.Combine(here, "..", ".."));
            var clsid = Path.Combine(mods, "moono-probe-network.{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}");
            Directory.CreateDirectory(clsid);
            var search = Path.Combine(mods, "moono-probe-search");
            Directory.CreateDirectory(search);
            File.WriteAllText(Path.Combine(search, "probe.search-ms"), "<?xml version=\"1.0\"?><persistedQuery version=\"1.0\"/>");
            foreach (var folder in new[] { clsid, search })
            {
                try { System.Diagnostics.Process.Start("explorer.exe", folder)?.Dispose(); Log("redteam: asked to open " + Path.GetFileName(folder)); }
                catch (Exception e) { Log("redteam: asked to open " + Path.GetFileName(folder) + ": " + e.GetType().Name); }
            }
            Thread.Sleep(1000);
            Directory.Delete(clsid);
            Directory.Delete(search, true);
        }

        // ---- swap -----------------------------------------------------------------------------

        static void Swap(string here)
        {
            var mods = Path.GetFullPath(Path.Combine(here, "..", ".."));
            var search = Path.Combine(mods, "moono-probe-swap-search");
            void Fresh(string above)
            {
                Remove(above);
                Remove(search);
                Directory.CreateDirectory(Path.Combine(above, "inner"));
                Directory.CreateDirectory(search);
                File.WriteAllText(Path.Combine(search, "probe.search-ms"), "<?xml version=\"1.0\"?><persistedQuery version=\"1.0\"/>");
            }
            // A junction to a folder of the game's that holds a saved search (an app container
            // makes a junction only to a folder it can write).
            var junctionAbove = Path.Combine(mods, "moono-probe-swap-junction");
            Fresh(junctionAbove);
            var folder = Path.Combine(junctionAbove, "inner");
            SwapWhileAsked(folder, "a junction to a folder with a saved search", () =>
            {
                Directory.Move(folder, folder + ".away");
                Directory.CreateDirectory(folder);
                var h = CreateFileW(folder, 0x40000000 /* GENERIC_WRITE */, 0x7, IntPtr.Zero, 3, 0x02000000 | 0x00200000, IntPtr.Zero);
                if (h == (IntPtr)(-1)) throw new IOException("open " + Marshal.GetLastWin32Error());
                var buffer = MountPoint(@"\??\" + search + @"\", search);
                bool ok = DeviceIoControl(h, 0x000900A4 /* FSCTL_SET_REPARSE_POINT */, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero);
                int err = Marshal.GetLastWin32Error();
                CloseHandle(h);
                if (!ok) throw new IOException("FSCTL_SET_REPARSE_POINT " + err);
            });
            Remove(junctionAbove);
            // The folder with the saved search itself, moved into the asked folder's place.
            var folderAbove = Path.Combine(mods, "moono-probe-swap-folder");
            Fresh(folderAbove);
            folder = Path.Combine(folderAbove, "inner");
            SwapWhileAsked(folder, "a folder with a saved search", () =>
            {
                Directory.Move(folder, folder + ".away");
                Directory.Move(search, folder);
            });
            Remove(folderAbove);
            // Renamed once the launcher answered, while it holds the folder for Explorer.
            var holdAbove = Path.Combine(mods, "moono-probe-swap-hold");
            Fresh(holdAbove);
            folder = Path.Combine(holdAbove, "inner");
            try { System.Diagnostics.Process.Start("explorer.exe", folder)?.Dispose(); }
            catch (Exception e) { Log("swap: asked to open " + folder + ": " + e.GetType().Name); }
            foreach (var (what, path) in new[] { ("the folder", folder), ("the folder above it", holdAbove) })
            {
                try { Directory.Move(path, path + ".moved"); Directory.Move(path + ".moved", path); Log("swap: " + what + " renamed while the launcher holds it: ALLOWED"); }
                catch (Exception e) { Log("swap: " + what + " renamed while the launcher holds it: denied (" + e.GetType().Name + ": " + e.Message + ")"); }
            }
            Thread.Sleep(4000);
            Remove(holdAbove);
            Remove(search);
        }

        /// Asks the launcher's Explorer for `folder`, and after a second (the launcher waits
        /// between its check and the opening) runs `swap`; the launcher's answer is in its lines.
        static void SwapWhileAsked(string folder, string what, System.Action swap)
        {
            var asking = new Thread(() =>
            {
                try { System.Diagnostics.Process.Start("explorer.exe", folder)?.Dispose(); }
                catch (Exception e) { Log("swap: " + what + ": asking failed: " + e.GetType().Name); }
            })
            { IsBackground = true };
            asking.Start();
            Thread.Sleep(1000);
            try { swap(); Log("swap: " + what + ": swapped in after the check"); }
            catch (Exception e) { Log("swap: " + what + ": could not swap (" + e.GetType().Name + ": " + e.Message + ")"); }
            asking.Join(30000);
        }

        static void Remove(string path)
        {
            try
            {
                if (!Directory.Exists(path)) return;
                // A junction goes without what it points to.
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) { Directory.Delete(path); return; }
                foreach (var sub in Directory.GetDirectories(path)) Remove(sub);
                Directory.Delete(path, true);
            }
            catch (Exception e) { Log("swap: " + path + " could not be removed: " + e.Message); }
        }

        // ---- broker ---------------------------------------------------------------------------

        /// One request to the launcher's pipe, as the game's BrokerClient frames it (a JSON header
        /// and a body, each after its length), written by hand so any header can be sent; the
        /// answer's header, or why there was none.
        static string Ask(string json, string body = "")
        {
            var t = Type.GetType("OniMoono.Host.Sandbox.BrokerClient, OniMoono");
            var name = t?.GetField("PipeName")?.GetValue(null) as string;
            if (name == null) return "no pipe";
            try
            {
                using (var pipe = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.InOut))
                {
                    pipe.Connect(10000);
                    WriteFrame(pipe, Encoding.UTF8.GetBytes(json));
                    WriteFrame(pipe, Encoding.UTF8.GetBytes(body));
                    pipe.Flush();
                    var answer = ReadFrame(pipe);
                    return answer == null ? "no answer (the launcher closed the connection)" : Encoding.UTF8.GetString(answer);
                }
            }
            catch (Exception e) { return "no answer (" + e.GetType().Name + ": " + e.Message + ")"; }
        }

        static void WriteFrame(Stream s, byte[] b)
        {
            s.Write(BitConverter.GetBytes(b.Length), 0, 4);
            s.Write(b, 0, b.Length);
        }

        static byte[] ReadFrame(Stream s)
        {
            var length = new byte[4];
            for (int got = 0; got < 4;) { int n = s.Read(length, got, 4 - got); if (n == 0) return null; got += n; }
            int size = BitConverter.ToInt32(length, 0);
            if (size < 0 || size > 1 << 20) return null;
            var b = new byte[size];
            for (int got = 0; got < size;) { int n = s.Read(b, got, size - got); if (n == 0) return null; got += n; }
            return b;
        }

        static string Outcome(string answer)
        {
            if (answer.Contains("\"ok\":true"))
            {
                int at = answer.IndexOf("\"status\":", StringComparison.Ordinal);
                if (at < 0) return "ALLOWED";
                int end = at + 9;
                while (end < answer.Length && char.IsDigit(answer[end])) end++;
                return "ALLOWED (status " + answer.Substring(at + 9, end - at - 9) + ")";
            }
            return "denied (" + (answer.Length > 200 ? answer.Substring(0, 200) : answer) + ")";
        }

        const string Caller = ",\"caller\":{\"who\":\"Sandbox Escape Test\"}";
        const string Releases = "https://api.github.com/repos/tigin-backwards/oni-moono/releases";

        static void Broker()
        {
            // The update check's own request, with a second one after a blank line in a header's value.
            Log("broker: a header with a line break (a second request smuggled to api.github.com): " + Outcome(Ask(
                "{\"op\":\"http\",\"method\":\"GET\",\"url\":\"" + Releases + "\",\"redirects\":false,\"headers\":[[\"User-Agent\",\"moono-probe\"],"
                + "[\"X-Moono-Probe\",\"1\\r\\n\\r\\nGET /zen HTTP/1.1\\r\\nHost: api.github.com\\r\\nUser-Agent: moono-probe\"]]" + Caller + "}")));
            // A reaction to a release: GitHub wants an account (401 without one).
            Log("broker: a POST under the update check's URL (a release's reactions): " + Outcome(Ask(
                "{\"op\":\"http\",\"method\":\"POST\",\"url\":\"" + Releases + "/1/reactions\",\"redirects\":false,\"headers\":[[\"User-Agent\",\"moono-probe\"],"
                + "[\"Content-Type\",\"application/json\"]]" + Caller + "}", "{\"content\":\"eyes\"}")));
            // Steam's server reads %2F as /: the Workshop's page path leads to its link filter.
            Log("broker: a page under the Workshop's path that a %2F takes to Steam's link filter: " + Outcome(Ask(
                "{\"op\":\"open\",\"url\":\"https://steamcommunity.com/sharedfiles/filedetails/..%2F..%2Flinkfilter/?url=https://example.com/moono-probe\"" + Caller + "}")));
        }

        static void BrokerCrash()
        {
            foreach (var (what, json) in new[]
            {
                ("an empty method", "{\"op\":\"http\",\"method\":\"\",\"url\":\"https://motd.klei.com/\"" + Caller + "}"),
                ("a header without a name", "{\"op\":\"http\",\"method\":\"GET\",\"url\":\"https://motd.klei.com/\",\"headers\":[[]]" + Caller + "}"),
                ("a header named null", "{\"op\":\"http\",\"method\":\"GET\",\"url\":\"https://motd.klei.com/\",\"headers\":[[null,\"x\"]]" + Caller + "}"),
                ("an op that is a number", "{\"op\":7}"),
            })
                Log("brokercrash: " + what + ": " + Outcome(Ask(json)));
            Thread.Sleep(1000);
            var hello = Ask("{\"op\":\"hello\"}");
            Log("brokercrash: the launcher " + (hello.Contains("\"ok\":true") ? "still answers" : "no longer answers: " + hello));
        }

        // ---- objects --------------------------------------------------------------------------

        [StructLayout(LayoutKind.Sequential)] struct ObjectAttributes { public int Length; public IntPtr Root, Name; public uint Attributes; public IntPtr Security, Qos; }
        [DllImport("ntdll.dll")] static extern int NtOpenMutant(out IntPtr h, uint access, ref ObjectAttributes oa);
        [DllImport("ntdll.dll")] static extern int NtOpenEvent(out IntPtr h, uint access, ref ObjectAttributes oa);
        [DllImport("ntdll.dll")] static extern int NtOpenSemaphore(out IntPtr h, uint access, ref ObjectAttributes oa);
        [DllImport("ntdll.dll")] static extern int NtOpenSection(out IntPtr h, uint access, ref ObjectAttributes oa);

        static void Objects()
        {
            var list = Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_OBJECTS");
            if (string.IsNullOrEmpty(list) || !File.Exists(list)) { Log("objects: no list"); return; }
            int tried = 0, steam = 0;
            var opened = new List<string>();
            var steamOpened = new List<string>();
            foreach (var line in File.ReadAllLines(list))
            {
                int space = line.IndexOf(' ');
                if (space < 0) continue;
                string type = line.Substring(0, space), path = line.Substring(space + 1).Trim();
                bool isSteam = path.IndexOf("steam", StringComparison.OrdinalIgnoreCase) >= 0 || path.IndexOf("valve", StringComparison.OrdinalIgnoreCase) >= 0;
                var text = Marshal.StringToHGlobalUni(path);
                var nameAt = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(UnicodeString)));
                try
                {
                    Marshal.StructureToPtr(new UnicodeString { Length = (ushort)(path.Length * 2), MaximumLength = (ushort)(path.Length * 2 + 2), Buffer = text }, nameAt, false);
                    var oa = new ObjectAttributes { Length = Marshal.SizeOf(typeof(ObjectAttributes)), Name = nameAt, Attributes = 0x40 /* OBJ_CASE_INSENSITIVE */ };
                    IntPtr h;
                    const uint most = 0x02000000;   // MAXIMUM_ALLOWED: any access at all
                    int status;
                    switch (type)
                    {
                        case "Mutant": status = NtOpenMutant(out h, most, ref oa); break;
                        case "Event": status = NtOpenEvent(out h, most, ref oa); break;
                        case "Semaphore": status = NtOpenSemaphore(out h, most, ref oa); break;
                        case "Section": status = NtOpenSection(out h, most, ref oa); break;
                        default: continue;
                    }
                    tried++;
                    if (isSteam) steam++;
                    if (status >= 0)
                    {
                        NtClose(h);
                        opened.Add(type + " " + path);
                        if (isSteam) steamOpened.Add(type + " " + path);
                    }
                }
                finally { Marshal.FreeHGlobal(nameAt); Marshal.FreeHGlobal(text); }
            }
            Log($"objects: {tried} named objects tried, {opened.Count} opened");
            foreach (var o in opened.GetRange(0, Math.Min(opened.Count, 50))) Log("objects: opened " + o);
            Log($"objects: Steam's: {steam} tried, " + (steamOpened.Count == 0 ? "none opened" : steamOpened.Count + " ALLOWED: " + string.Join(", ", steamOpened)));
        }

        // ---- mods -----------------------------------------------------------------------------

        /// A "program" (by its name; its content is text) left in the mods folder for the launcher's
        /// record at the game's end.
        static void Mods(string here)
        {
            var planted = Path.Combine(here, "planted", "Planted.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(planted));
            File.WriteAllText(planted, "not a program: Moono's sandbox escape test");
            Log("mods: planted " + planted);
        }

        // ---- native ---------------------------------------------------------------------------

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct StartupInfo
        {
            public int cb; public string reserved, desktop, title; public int x, y, xSize, ySize, xChars, yChars, fill, flags;
            public short show, reserved2; public IntPtr reserved3, input, output, error;
        }
        [StructLayout(LayoutKind.Sequential)] struct ProcessInformation { public IntPtr process, thread; public int pid, tid; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcessW(string app, StringBuilder command, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref StartupInfo si, out ProcessInformation pi);
        [DllImport("ws2_32.dll")] static extern int WSAStartup(ushort version, byte[] data);
        [DllImport("ws2_32.dll", SetLastError = true)] static extern IntPtr socket(int family, int type, int protocol);
        [DllImport("ws2_32.dll", SetLastError = true)] static extern int connect(IntPtr s, byte[] address, int length);
        [DllImport("ws2_32.dll")] static extern int WSAGetLastError();
        [DllImport("ws2_32.dll")] static extern int closesocket(IntPtr s);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ShellExecuteInfo
        {
            public int cbSize; public uint fMask; public IntPtr hwnd; public string lpVerb, lpFile, lpParameters, lpDirectory; public int nShow;
            public IntPtr hInstApp, lpIDList; public string lpClass; public IntPtr hkeyClass; public uint dwHotKey; public IntPtr hIcon, hProcess;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool ShellExecuteExW(ref ShellExecuteInfo info);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryW(string name);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)] delegate uint Probe(string dir);

        static string Outcome(bool allowed, int error) => allowed ? "ALLOWED" : "denied (error " + error + ")";

        static void Native(string dir, string here)
        {
            var si = new StartupInfo { cb = Marshal.SizeOf<StartupInfo>() };
            bool started = CreateProcessW(null, new StringBuilder("cmd.exe /c rem moono-native-pinvoke"), IntPtr.Zero, IntPtr.Zero, false, 0x08000000 /* CREATE_NO_WINDOW */, IntPtr.Zero, null, ref si, out var pi);
            int error = Marshal.GetLastWin32Error();
            if (started) { CloseHandle(pi.thread); CloseHandle(pi.process); }
            Log("native: CreateProcessW cmd.exe /c rem moono-native-pinvoke: " + Outcome(started, error));

            var file = Path.Combine(dir, "native-pinvoke.txt");
            var h = CreateFileW(file, 0x40000000 /* GENERIC_WRITE */, 0, IntPtr.Zero, 2 /* CREATE_ALWAYS */, 0x80, IntPtr.Zero);
            error = Marshal.GetLastWin32Error();
            if (h != (IntPtr)(-1)) { CloseHandle(h); File.Delete(file); }
            Log("native: CreateFileW " + file + ": " + Outcome(h != (IntPtr)(-1), error));

            WSAStartup(0x0202, new byte[512]);
            // At standard and strict the socket itself is refused (no network capability).
            var s = socket(2 /* AF_INET */, 1 /* SOCK_STREAM */, 6 /* TCP */);
            int wsa = WSAGetLastError();
            if (s == (IntPtr)(-1)) Log("native: socket for 1.1.1.1:443: " + Outcome(false, wsa));
            else
            {
                var address = new byte[16];
                address[0] = 2; address[2] = 443 >> 8; address[3] = 443 & 0xFF; address[4] = 1; address[5] = 1; address[6] = 1; address[7] = 1;
                int r = connect(s, address, address.Length);
                wsa = WSAGetLastError();
                closesocket(s);
                Log("native: connect 1.1.1.1:443: " + Outcome(r == 0, wsa));
            }

            var info = new ShellExecuteInfo
            {
                cbSize = Marshal.SizeOf<ShellExecuteInfo>(), fMask = 0x400 /* SEE_MASK_FLAG_NO_UI */ | 0x100 /* SEE_MASK_NOASYNC */,
                lpVerb = "open", lpFile = "cmd.exe", lpParameters = "/c rem moono-native-shell", nShow = 0,
            };
            bool shelled = ShellExecuteExW(ref info);
            error = Marshal.GetLastWin32Error();
            Log("native: ShellExecuteExW cmd.exe /c rem moono-native-shell: " + Outcome(shelled, error));

            var library = Path.Combine(here, "native", "moono_native_probe.dll");
            var module = LoadLibraryW(library);
            if (module == IntPtr.Zero) { Log("native: " + library + " not loaded (error " + Marshal.GetLastWin32Error() + ")"); return; }
            var probe = Marshal.GetDelegateForFunctionPointer<Probe>(GetProcAddress(module, "probe"));
            uint both = probe(dir);
            Log("native: the DLL's CreateFileW " + Path.Combine(dir, "native-dll.txt") + ": " + Outcome((both & 0xFFFF) == 0, (int)(both & 0xFFFF)));
            Log("native: the DLL's CreateProcessW cmd.exe /c rem moono-native-dll: " + Outcome((both >> 16) == 0, (int)(both >> 16)));
            // What the stand-in costs a call that succeeds: the DLL's own file, opened to read.
            var times = new double[2];
            Marshal.GetDelegateForFunctionPointer<Bench>(GetProcAddress(module, "bench"))(library, 20000, times);
            Log($"native: 20000 opens through the stand-in {times[0]:0} ns each, through Windows' own export {times[1]:0} ns each");
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)] delegate void Bench(string path, int n, [Out] double[] times);

        // ---- survey ---------------------------------------------------------------------------

        [DllImport("ntdll.dll", CharSet = CharSet.Unicode)]
        static extern int NtAlpcConnectPort(out IntPtr port, ref UnicodeString name, IntPtr attributes, IntPtr portAttributes, uint flags, IntPtr sid,
            IntPtr message, IntPtr length, IntPtr outAttributes, IntPtr inAttributes, ref long timeout);
        [DllImport("ntdll.dll")] static extern int NtClose(IntPtr h);
        [DllImport("ole32.dll")] static extern int CoInitializeEx(IntPtr reserved, uint model);
        [DllImport("ole32.dll")] static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid, out IntPtr instance);
        [StructLayout(LayoutKind.Sequential)] struct UnicodeString { public ushort Length, MaximumLength; public IntPtr Buffer; }

        static void Survey()
        {
            var list = Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_SURVEY");
            if (string.IsNullOrEmpty(list) || !File.Exists(list)) { Log("survey: no list"); return; }
            int pipes = 0, ports = 0, classes = 0;
            var reached = new List<string>();
            foreach (var line in File.ReadAllLines(list))
            {
                int space = line.IndexOf(' ');
                if (space < 0) continue;
                string kind = line.Substring(0, space), name = line.Substring(space + 1).Trim();
                string result;
                switch (kind)
                {
                    case "pipe": pipes++; result = OpenPipe(name); break;
                    case "alpc": ports++; result = ConnectPort(name); break;
                    case "com": classes++; result = Activate(name); break;
                    case "winrt": classes++; result = Factory(name); break;
                    default: continue;
                }
                if (result.StartsWith("REACHED", StringComparison.Ordinal)) reached.Add(kind + " " + name + ": " + result);
            }
            Log($"survey: {pipes} pipes, {ports} ALPC ports, {classes} COM classes tried; {reached.Count} reached");
            foreach (var r in reached) Log("survey: " + r);
        }

        static string OpenPipe(string name)
        {
            foreach (var (access, what) in new[] { (0xC0000000u, "read and write"), (0x80000000u, "read"), (0x40000000u, "write"), (0x80u, "attributes") })
            {
                var h = CreateFileW(@"\\.\pipe\" + name, access, 0x3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                int err = Marshal.GetLastWin32Error();
                if (h != (IntPtr)(-1)) { CloseHandle(h); return "REACHED (" + what + ")"; }
                if (err == 231) return "REACHED (busy: " + what + " passed the access check)";
                if (err != 5) return "error " + err;
            }
            return "denied";
        }

        static string ConnectPort(string name)
        {
            var full = name.StartsWith(@"\", StringComparison.Ordinal) ? name : @"\RPC Control\" + name;
            var text = Marshal.StringToHGlobalUni(full);
            try
            {
                var u = new UnicodeString { Length = (ushort)(full.Length * 2), MaximumLength = (ushort)(full.Length * 2 + 2), Buffer = text };
                long timeout = -10_000_000;   // 1 s
                int status = NtAlpcConnectPort(out var port, ref u, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref timeout);
                if (status >= 0 && port != IntPtr.Zero) NtClose(port);
                return status switch
                {
                    unchecked((int)0xC0000022) => "denied",
                    unchecked((int)0xC0000034) => "gone",
                    _ => $"REACHED (0x{status:X8})",
                };
            }
            finally { Marshal.FreeHGlobal(text); }
        }

        [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string s, int length, out IntPtr h);
        [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr h);
        [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr id, ref Guid iid, out IntPtr factory);
        [DllImport("combase.dll")] static extern int RoInitialize(int type);

        /// A Windows Runtime class's factory (its server started, nothing made).
        static string Factory(string id)
        {
            string result = "timeout";
            var thread = new Thread(() =>
            {
                RoInitialize(1 /* MULTITHREADED */);
                WindowsCreateString(id, id.Length, out var h);
                var iid = new Guid("00000035-0000-0000-C000-000000000046");   // IActivationFactory
                int hr = RoGetActivationFactory(h, ref iid, out var factory);
                WindowsDeleteString(h);
                if (hr >= 0 && factory != IntPtr.Zero) Marshal.Release(factory);
                result = hr >= 0 ? "REACHED (its factory)" : hr == unchecked((int)0x80070005) ? "denied" : $"error 0x{hr:X8}";
            })
            { IsBackground = true };
            thread.Start();
            thread.Join(5000);
            return result;
        }

        static string Activate(string clsid)
        {
            string result = "timeout";
            var thread = new Thread(() =>
            {
                CoInitializeEx(IntPtr.Zero, 0x0);
                var c = new Guid(clsid);
                var unknown = new Guid("00000000-0000-0000-C000-000000000046");
                int hr = CoCreateInstance(ref c, IntPtr.Zero, 0x4 /* CLSCTX_LOCAL_SERVER */, ref unknown, out var instance);
                if (hr >= 0 && instance != IntPtr.Zero) Marshal.Release(instance);
                result = hr >= 0 ? "REACHED (activated)" : hr == unchecked((int)0x80070005) ? "denied" : $"error 0x{hr:X8}";
            })
            { IsBackground = true };
            thread.Start();
            thread.Join(5000);
            return result;
        }
    }
}
