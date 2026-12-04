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
