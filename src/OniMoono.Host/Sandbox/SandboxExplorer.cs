#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace OniMoono.Host.Sandbox
{
    /// The launcher's Explorer for the sandboxed game (FolderOpening, docs/SANDBOX.md "Opening
    /// folders"): a folder FolderOpening allowed, shown by Explorer, never run. The folder (and
    /// the item to select) is opened first without sharing its deletion, so it can't be renamed
    /// or swapped for a file or a link (nor can a folder above it) while Explorer opens it; that
    /// handle is checked again: a folder, not a link, and where it really is (its final path) is
    /// under the root's. Explorer only reveals (SHOpenFolderAndSelectItems): the item, or the
    /// folder's first entry, selected in its folder, which never opens what it shows.
    [SupportedOSPlatform("windows")]
    internal static unsafe class SandboxExplorer
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, void* info, uint size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, char* path, uint size, uint flags);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern IntPtr ILCreateFromPathW(string path);
        [DllImport("shell32.dll")] static extern void ILFree(IntPtr pidl);
        [DllImport("shell32.dll")] static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint count, IntPtr* items, uint flags);
        [DllImport("ole32.dll")] static extern int CoInitializeEx(IntPtr reserved, uint model);
        [DllImport("ole32.dll")] static extern void CoUninitialize();

        const uint ReadData = 0x1, ReadAttributes = 0x80, ShareReadWrite = 0x3, OpenExisting = 3, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
        const uint AttributeDirectory = 0x10, AttributeReparsePoint = 0x400, NameSurrogate = 0x20000000;

        /// Test runs (ONI_MOONO_SANDBOX_NO_OPEN=1): everything checked and the folder held for a
        /// few seconds, but no window shown (a test never takes the player's focus).
        public static bool Shown => Environment.GetEnvironmentVariable("ONI_MOONO_SANDBOX_NO_OPEN") != "1";

        /// `again`: why not to show it after all, asked once the folder is held, just before
        /// Explorer starts (FolderOpening.Again), or null.
        public static void Open(string folder, string? item, string root, Func<string?>? again = null)
        {
            string rootFinal;
            using (var r = Hold(root, folder: true)) rootFinal = Final(r);
            var held = new List<SafeFileHandle>();
            try
            {
                var f = Hold(folder, folder: true);
                held.Add(f);
                Inside(Final(f), rootFinal, folder);
                if (item != null)
                {
                    var i = Hold(item, folder: false);
                    held.Add(i);
                    Inside(Final(i), rootFinal, item);
                }
            }
            catch
            {
                foreach (var h in held) h.Dispose();
                throw;
            }
            if (again?.Invoke() is { } why)
            {
                foreach (var h in held) h.Dispose();
                throw new InvalidOperationException(why);
            }
            // Explorer reveals (FolderOpening.RevealTarget): the folder's first entry selected in
            // it, or an empty folder selected in the folder above it; never `explorer.exe FOLDER`,
            // which opens a file put at the folder's path as a double click does. Held until
            // Explorer has it.
            Task release;
            if (!Shown)
                // Held as long as a shown one is, so a test sees the hold.
                release = Task.Delay(5000);
            else
            {
                var target = FolderOpening.RevealTarget(folder, item);
                var parent = target == folder ? null : Path.GetDirectoryName(target);
                int hr = 0;
                var thread = new Thread(() =>
                {
                    CoInitializeEx(IntPtr.Zero, 0x2 /* APARTMENTTHREADED */);
                    IntPtr pf = ILCreateFromPathW(parent ?? target), pi = parent != null ? ILCreateFromPathW(target) : IntPtr.Zero;
                    try
                    {
                        // With no item, the folder named is selected in the folder above it.
                        hr = pf == IntPtr.Zero || parent != null && pi == IntPtr.Zero ? unchecked((int)0x80004005)
                            : parent != null ? SHOpenFolderAndSelectItems(pf, 1, &pi, 0) : SHOpenFolderAndSelectItems(pf, 0, null, 0);
                    }
                    finally
                    {
                        if (pf != IntPtr.Zero) ILFree(pf);
                        if (pi != IntPtr.Zero) ILFree(pi);
                        CoUninitialize();
                    }
                })
                { IsBackground = true, Name = "Sandbox Explorer" };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                thread.Join(10_000);
                if (hr != 0) { foreach (var h in held) h.Dispose(); throw new Win32Exception(hr, $"Explorer could not show it (0x{hr:x8})"); }
                release = Task.Delay(5000);
            }
            release.ContinueWith(_ => { foreach (var h in held) h.Dispose(); }, TaskScheduler.Default);
        }

        /// The path opened without sharing its deletion, so it can't be renamed or deleted while
        /// held (nor can a folder above it); refused when it is a junction or link, or not a
        /// folder when `folder`. The handle reads (lists) too: Windows checks the sharing of a
        /// handle that only reads attributes against nothing, and the folder could be renamed.
        static SafeFileHandle Hold(string path, bool folder)
        {
            var h = CreateFileW(path, ReadData | ReadAttributes, ShareReadWrite, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
            if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError(), $"{path} could not be opened");
            uint* info = stackalloc uint[2];
            if (!GetFileInformationByHandleEx(h, 9 /* FileAttributeTagInfo */, info, 8)) { h.Dispose(); throw new Win32Exception(); }
            if ((info[0] & AttributeReparsePoint) != 0 && (info[1] & NameSurrogate) != 0) { h.Dispose(); throw new InvalidOperationException($"{path} is a junction or link"); }
            if (folder && (info[0] & AttributeDirectory) == 0) { h.Dispose(); throw new InvalidOperationException($"{path} is not a folder"); }
            return h;
        }

        static string Final(SafeFileHandle h)
        {
            var buffer = new char[32768];
            uint n;
            fixed (char* b = buffer) n = GetFinalPathNameByHandleW(h, b, (uint)buffer.Length, 0);
            if (n == 0 || n >= buffer.Length) throw new Win32Exception();
            var path = new string(buffer, 0, (int)n);
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("a network path");
            return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
        }

        static void Inside(string final, string rootFinal, string asked)
        {
            if (!GrantedPaths.Within(Path.TrimEndingDirectorySeparator(final), Path.TrimEndingDirectorySeparator(rootFinal)))
                throw new InvalidOperationException($"{asked} is really {final}, outside the game's folders");
        }
    }
}
