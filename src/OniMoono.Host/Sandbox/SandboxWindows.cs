#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace OniMoono.Host.Sandbox
{
    /// The Windows calls of the sandbox's launcher (SandboxLauncher): the AppContainer profile,
    /// grants and revokes on folders, keys and kernel objects (the lists edited by Acl), the
    /// links in the container's object folder, and the start of the game in the container.
    [SupportedOSPlatform("windows")]
    internal static unsafe class SandboxWindows
    {
        const uint DaclInfo = 0x4, ProtectedDacl = 0x80000000, UnprotectedDacl = 0x20000000;
        const int SeFileObject = 1, SeRegistryKey = 4, SeKernelObject = 6;
        const uint ReadControl = 0x20000, WriteDac = 0x40000;
        static readonly IntPtr CurrentUser = unchecked((IntPtr)(int)0x80000001);

        [DllImport("userenv.dll", CharSet = CharSet.Unicode)] static extern int CreateAppContainerProfile(string name, string display, string description, IntPtr caps, int count, out IntPtr sid);
        [DllImport("userenv.dll", CharSet = CharSet.Unicode)] static extern int DeriveAppContainerSidFromAppContainerName(string name, out IntPtr sid);
        [DllImport("userenv.dll", CharSet = CharSet.Unicode)] static extern int DeleteAppContainerProfile(string name);
        [DllImport("userenv.dll", CharSet = CharSet.Unicode)] static extern int GetAppContainerFolderPath(string sid, out IntPtr path);
        [DllImport("kernelbase.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool DeriveCapabilitySidsFromName(string name, out IntPtr groups, out int groupCount, out IntPtr caps, out int capCount);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool ConvertSidToStringSidW(IntPtr sid, out IntPtr text);
        [DllImport("advapi32.dll")] static extern int GetLengthSid(IntPtr sid);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int GetNamedSecurityInfoW(string name, int type, uint info, IntPtr owner, IntPtr group, out IntPtr dacl, IntPtr sacl, out IntPtr sd);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int SetNamedSecurityInfoW(string name, int type, uint info, IntPtr owner, IntPtr group, byte* dacl, IntPtr sacl);
        [DllImport("advapi32.dll")] static extern int GetSecurityInfo(IntPtr handle, int type, uint info, IntPtr owner, IntPtr group, out IntPtr dacl, IntPtr sacl, out IntPtr sd);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetSecurityDescriptorControl(IntPtr sd, out ushort control, out uint revision);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool InitializeSecurityDescriptor(byte* sd, uint revision);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool SetSecurityDescriptorDacl(byte* sd, bool present, byte* dacl, bool defaulted);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool SetKernelObjectSecurity(IntPtr handle, uint info, byte* sd);
        [DllImport("advapi32.dll")] static extern int RegSetKeySecurity(IntPtr key, uint info, byte* sd);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int RegOpenKeyExW(IntPtr root, string sub, int options, uint access, out IntPtr key);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int RegCreateKeyExW(IntPtr root, string sub, int reserved, string? cls, int options, uint access, IntPtr sa, out IntPtr key, out int disposition);
        [DllImport("advapi32.dll")] static extern int RegCloseKey(IntPtr key);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int RegQueryValueExW(IntPtr key, string name, IntPtr reserved, out int type, byte* data, ref int size);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);
        [DllImport("ole32.dll")] static extern void CoTaskMemFree(IntPtr p);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool DisconnectNamedPipe(IntPtr pipe);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr OpenFileMappingW(uint access, bool inherit, string name);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr OpenEventW(uint access, bool inherit, string name);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ProcessIdToSessionId(int pid, out int session);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, char* name, ref int size);
        [DllImport("ntdll.dll")] static extern int NtCreateSymbolicLinkObject(out IntPtr handle, uint access, ref ObjectAttributes attributes, ref UnicodeString target);

        [StructLayout(LayoutKind.Sequential)] struct UnicodeString { public ushort Length, MaximumLength; public IntPtr Buffer; }
        [StructLayout(LayoutKind.Sequential)] struct ObjectAttributes { public int Length; public IntPtr RootDirectory, ObjectName; public uint Attributes; public IntPtr SecurityDescriptor, SecurityQualityOfService; }

        public static string SidText(IntPtr sid)
        {
            if (!ConvertSidToStringSidW(sid, out var text)) throw new Win32Exception();
            try { return Marshal.PtrToStringUni(text)!; }
            finally { LocalFree(text); }
        }

        /// The AppContainer profile `name` (made when missing): its SID's text.
        public static string Profile(string name, string display)
        {
            int hr = CreateAppContainerProfile(name, display, "Moono's sandbox for Oxygen Not Included", IntPtr.Zero, 0, out var sid);
            if (hr == unchecked((int)0x800700B7)) hr = DeriveAppContainerSidFromAppContainerName(name, out sid);
            if (hr != 0) throw new Win32Exception(hr, $"the AppContainer profile {name} could not be made (0x{hr:x8})");
            try { return SidText(sid); }
            finally { LocalFree(sid); }
        }

        public static int DeleteProfile(string name) => DeleteAppContainerProfile(name);

        /// The container's own folder (its LOCALAPPDATA inside the sandbox), or null.
        public static string? ContainerFolder(string sid)
        {
            if (GetAppContainerFolderPath(sid, out var p) != 0) return null;
            try { return Marshal.PtrToStringUni(p); }
            finally { CoTaskMemFree(p); }
        }

        /// A capability's SID (as DeriveCapabilitySidsFromName gives it), binary.
        public static byte[] CapabilitySid(string name)
        {
            if (!DeriveCapabilitySidsFromName(name, out var groups, out int groupCount, out var caps, out int capCount) || capCount < 1) throw new Win32Exception();
            var sid = Marshal.ReadIntPtr(caps);
            var bytes = new byte[GetLengthSid(sid)];
            Marshal.Copy(sid, bytes, 0, bytes.Length);
            for (int i = 0; i < groupCount; i++) LocalFree(Marshal.ReadIntPtr(groups, i * IntPtr.Size));
            for (int i = 0; i < capCount; i++) LocalFree(Marshal.ReadIntPtr(caps, i * IntPtr.Size));
            LocalFree(groups);
            LocalFree(caps);
            return bytes;
        }

        public static int Session()
        {
            ProcessIdToSessionId(Environment.ProcessId, out int session);
            return session;
        }

        static Acl ReadAcl(IntPtr dacl)
        {
            if (dacl == IntPtr.Zero) throw new InvalidOperationException("it has no access list (everyone may do anything), so it is left as it is");
            int size = *(ushort*)(dacl + 2);
            return Acl.Parse(new ReadOnlySpan<byte>((void*)dacl, size));
        }

        /// The edit `change` on the access list of what `grant` names: a folder's set with Windows
        /// passing it on to what the folder holds; a key's and a kernel object's set on that one.
        /// Returns what `change` returned. Throws on what could not be read or set; a key, process
        /// or object that no longer exists is FileNotFoundException.
        public static int Edit(GrantKind kind, string target, Func<Acl, int> change, bool write = true)
        {
            switch (kind)
            {
                case GrantKind.Folder:
                case GrantKind.File:
                {
                    int rc = GetNamedSecurityInfoW(target, SeFileObject, DaclInfo, IntPtr.Zero, IntPtr.Zero, out var dacl, IntPtr.Zero, out var sd);
                    if (rc is 2 or 3) throw new FileNotFoundException($"{target} does not exist");
                    if (rc != 0) throw new Win32Exception(rc);
                    try
                    {
                        var acl = ReadAcl(dacl);
                        GetSecurityDescriptorControl(sd, out ushort control, out _);
                        bool isProtected = (control & 0x1000) != 0;
                        int result = change(acl);
                        if (!write) return result;
                        var bytes = acl.ExplicitOnly().ToBytes();
                        fixed (byte* p = bytes)
                        {
                            rc = SetNamedSecurityInfoW(target, SeFileObject, DaclInfo | (isProtected ? ProtectedDacl : UnprotectedDacl), IntPtr.Zero, IntPtr.Zero, p, IntPtr.Zero);
                        }
                        if (rc != 0) throw new Win32Exception(rc);
                        return result;
                    }
                    finally
                    {
                        LocalFree(sd);
                    }
                }
                case GrantKind.Key:
                {
                    int rc = RegOpenKeyExW(CurrentUser, target, 0, ReadControl | WriteDac | 0x100 /* KEY_WOW64_64KEY */, out var key);
                    if (rc == 2) throw new FileNotFoundException($"HKEY_CURRENT_USER\\{target} does not exist");
                    if (rc != 0) throw new Win32Exception(rc);
                    try
                    {
                        return EditHandle(key, SeRegistryKey, change, write, (h, sd) => RegSetKeySecurity(h, DaclInfo, sd) is var e && e != 0 ? throw new Win32Exception(e) : 0);
                    }
                    finally
                    {
                        RegCloseKey(key);
                    }
                }
                default:
                {
                    // A session's object by its name; one in the global folder through Global\.
                    var name = (target.StartsWith(@"\BaseNamedObjects\", StringComparison.OrdinalIgnoreCase) ? @"Global\" : "") + target[(target.LastIndexOf('\\') + 1)..];
                    var handle = kind switch
                    {
                        GrantKind.Process => OpenProcess(ReadControl | WriteDac, false, int.Parse(target, System.Globalization.CultureInfo.InvariantCulture)),
                        GrantKind.Section => OpenFileMappingW(ReadControl | WriteDac, false, name),
                        _ => OpenEventW(ReadControl | WriteDac, false, name),
                    };
                    if (handle == IntPtr.Zero)
                    {
                        int e = Marshal.GetLastPInvokeError();
                        if (e is 2 or 87) throw new FileNotFoundException($"{target} does not exist");
                        throw new Win32Exception(e);
                    }
                    try
                    {
                        return EditHandle(handle, SeKernelObject, change, write, (h, sd) => SetKernelObjectSecurity(h, DaclInfo, sd) ? 0 : throw new Win32Exception());
                    }
                    finally
                    {
                        CloseHandle(handle);
                    }
                }
            }
        }

        delegate int SetSecurity(IntPtr handle, byte* sd);

        static int EditHandle(IntPtr handle, int type, Func<Acl, int> change, bool write, SetSecurity set)
        {
            int rc = GetSecurityInfo(handle, type, DaclInfo, IntPtr.Zero, IntPtr.Zero, out var dacl, IntPtr.Zero, out var sd);
            if (rc != 0) throw new Win32Exception(rc);
            try
            {
                var acl = ReadAcl(dacl);
                int result = change(acl);
                if (!write) return result;
                var bytes = acl.ToBytes();
                byte* absolute = stackalloc byte[64];
                fixed (byte* p = bytes)
                {
                    if (!InitializeSecurityDescriptor(absolute, 1) || !SetSecurityDescriptorDacl(absolute, true, p, false)) throw new Win32Exception();
                    set(handle, absolute);
                }
                return result;
            }
            finally
            {
                LocalFree(sd);
            }
        }

        /// How many entries of its own `sid` has on what the grant names (the revoke's check).
        public static int Count(GrantKind kind, string target, byte[] sid) => Edit(kind, target, acl => acl.CountFor(sid), write: false);

        /// Each file and folder below `folder` with its access list (SharedFiles), read on a few
        /// threads. Junctions and links are left out, and not followed: the folder's grant doesn't
        /// pass through them either.
        public static List<SharedEntry> Entries(string folder)
        {
            var paths = new List<(string Path, bool IsFolder)>();
            var pending = new Stack<DirectoryInfo>();
            pending.Push(new DirectoryInfo(folder));
            var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0 };
            while (pending.Count > 0)
            {
                var dir = pending.Pop();
                IEnumerable<FileSystemInfo> items;
                try { items = dir.EnumerateFileSystemInfos("*", options).ToList(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // A folder that can't be listed: its own entry is the one checked (null list).
                    continue;
                }
                foreach (var item in items)
                {
                    if ((item.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    bool isFolder = (item.Attributes & FileAttributes.Directory) != 0;
                    paths.Add((item.FullName, isFolder));
                    if (isFolder) pending.Push((DirectoryInfo)item);
                }
            }
            var entries = new SharedEntry?[paths.Count];
            System.Threading.Tasks.Parallel.For(0, paths.Count, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
            {
                var (path, isFolder) = paths[i];
                Acl? acl = null;
                bool isProtected = false;
                if (GetNamedSecurityInfoW(path, SeFileObject, DaclInfo, IntPtr.Zero, IntPtr.Zero, out var dacl, IntPtr.Zero, out var sd) == 0)
                {
                    try
                    {
                        // No access list: everyone may do anything, the sandbox too.
                        if (dacl == IntPtr.Zero) return;
                        acl = ReadAcl(dacl);
                        GetSecurityDescriptorControl(sd, out ushort control, out _);
                        isProtected = (control & 0x1000) != 0;
                    }
                    catch (FormatException) { }
                    finally { LocalFree(sd); }
                }
                entries[i] = new SharedEntry(path, isFolder, isProtected, acl);
            });
            return entries.OfType<SharedEntry>().ToList();
        }

        /// Every LPAC process may read and run what is in this folder (Program Files, Windows).
        public static bool ReadableByEveryLpac(string folder)
        {
            int rc = GetNamedSecurityInfoW(folder, SeFileObject, DaclInfo, IntPtr.Zero, IntPtr.Zero, out var dacl, IntPtr.Zero, out var sd);
            if (rc != 0) return false;
            try
            {
                return dacl != IntPtr.Zero && ReadAcl(dacl).Allows(Sids.Parse(Sids.AllRestrictedPackages), SandboxPlan.ReadExecute);
            }
            finally
            {
                LocalFree(sd);
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetVolumeInformationByHandleW(IntPtr file, char* name, int nameSize, out uint serial, out uint longest, out uint flags, char* fileSystem, int fileSystemSize);

        /// The flags (FILE_PERSISTENT_ACLS among them) and file system of the volume that holds
        /// `folder`, where its handle leads (past junctions and mounted folders); null when it
        /// can't be opened.
        public static (uint Flags, string FileSystem)? Volume(string folder)
        {
            var handle = CreateFileW(folder, 0, 0x7 /* share all */, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0x02000000 /* BACKUP_SEMANTICS: a folder */, IntPtr.Zero);
            if (handle == (IntPtr)(-1)) return null;
            try
            {
                char* fileSystem = stackalloc char[64];
                if (!GetVolumeInformationByHandleW(handle, null, 0, out _, out _, out uint flags, fileSystem, 64)) return null;
                return (flags, new string(fileSystem));
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        /// HKEY_CURRENT_USER\`sub`, made when missing.
        public static void CreateKey(string sub)
        {
            int rc = RegCreateKeyExW(CurrentUser, sub, 0, null, 0, 0x20019 | 0x100, IntPtr.Zero, out var key, out _);
            if (rc != 0) throw new Win32Exception(rc, $"HKEY_CURRENT_USER\\{sub} could not be made");
            RegCloseKey(key);
        }

        /// Whether HKEY_CURRENT_USER\`sub` exists.
        public static bool KeyExists(string sub)
        {
            if (RegOpenKeyExW(CurrentUser, sub, 0, 0x20019 | 0x100, out var key) != 0) return false;
            RegCloseKey(key);
            return true;
        }

        /// A value of a key under HKEY_CURRENT_USER: a DWORD as its number's text, a string as is.
        public static string? ReadValue(string sub, string name)
        {
            if (RegOpenKeyExW(CurrentUser, sub, 0, 0x20019, out var key) != 0) return null;
            try
            {
                int size = 2048;
                byte* data = stackalloc byte[2048];
                if (RegQueryValueExW(key, name, IntPtr.Zero, out int type, data, ref size) != 0) return null;
                return type switch
                {
                    4 => (*(uint*)data).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    1 or 2 => new string((char*)data, 0, size / 2).TrimEnd('\0'),
                    _ => null,
                };
            }
            finally
            {
                RegCloseKey(key);
            }
        }

        /// The file a process runs, or null.
        public static string? ImageOf(int pid)
        {
            var p = OpenProcess(0x1000, false, pid);
            if (p == IntPtr.Zero) return null;
            try
            {
                char* name = stackalloc char[1024];
                int size = 1024;
                return QueryFullProcessImageNameW(p, 0, name, ref size) ? new string(name, 0, size) : null;
            }
            finally
            {
                CloseHandle(p);
            }
        }

        /// A link `name` in the container's object folder to `target`, until the handle closes.
        public static IntPtr Link(int session, string sid, string name, string target)
        {
            var path = $@"\Sessions\{session}\AppContainerNamedObjects\{sid}\{name}";
            fixed (char* p = path)
            fixed (char* t = target)
            {
                var nameString = new UnicodeString { Length = (ushort)(path.Length * 2), MaximumLength = (ushort)(path.Length * 2), Buffer = (IntPtr)p };
                var targetString = new UnicodeString { Length = (ushort)(target.Length * 2), MaximumLength = (ushort)(target.Length * 2), Buffer = (IntPtr)t };
                var attributes = new ObjectAttributes { Length = sizeof(ObjectAttributes), ObjectName = (IntPtr)(&nameString), Attributes = 0x40 /* case-insensitive */ };
                int status = NtCreateSymbolicLinkObject(out var handle, 0xF0001, ref attributes, ref targetString);
                if (status != 0) throw new Win32Exception($"the link {path} could not be made (NTSTATUS 0x{status:x8})");
                return handle;
            }
        }

        // ---- the game's process ----------------------------------------------------------------

        [DllImport("kernel32.dll", SetLastError = true)] static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool UpdateProcThreadAttribute(IntPtr list, int flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returned);
        [DllImport("kernel32.dll")] static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateProcessW(string? app, char* command, IntPtr pa, IntPtr ta, bool inherit, uint flags, char* env, string? cwd, ref StartupInfoEx si, out ProcessInformation pi);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateJobObjectW(IntPtr sa, string? name);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr job, int infoClass, void* info, int size);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern uint ResumeThread(IntPtr thread);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool TerminateProcess(IntPtr process, uint code);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern uint WaitForSingleObject(IntPtr handle, uint ms);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetExitCodeProcess(IntPtr process, out uint code);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool DuplicateHandle(IntPtr sourceProcess, IntPtr source, IntPtr targetProcess, out IntPtr target, uint access, bool inherit, uint options);
        [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int which);
        [DllImport("kernel32.dll")] static extern int GetFileType(IntPtr handle);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetHandleInformation(IntPtr handle, int mask, int flags);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct StartupInfo
        {
            public int cb; public IntPtr reserved, desktop, title; public int x, y, w, h, cx, cy, fill, flags; public short show, reserved2; public IntPtr reserved3, stdin, stdout, stderr;
        }
        [StructLayout(LayoutKind.Sequential)] struct StartupInfoEx { public StartupInfo StartupInfo; public IntPtr AttributeList; }
        [StructLayout(LayoutKind.Sequential)] public struct ProcessInformation { public IntPtr Process, Thread; public int Pid, Tid; }
        [StructLayout(LayoutKind.Sequential)] struct SidAndAttributes { public IntPtr Sid; public uint Attributes; }
        [StructLayout(LayoutKind.Sequential)] struct SecurityCapabilities { public IntPtr AppContainerSid, Capabilities; public int CapabilityCount, Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        struct BasicLimits { public long PerProcessTime, PerJobTime; public uint Flags; public UIntPtr MinWorkingSet, MaxWorkingSet; public uint ActiveProcesses; public UIntPtr Affinity; public uint Priority, Scheduling; }
        [StructLayout(LayoutKind.Sequential)] struct ExtendedLimits { public BasicLimits Basic; public ulong Io1, Io2, Io3, Io4, Io5, Io6; public UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob; }

        /// The game started suspended in the container (LPAC, `capabilities`, no child processes),
        /// in a job that ends it when the launcher's handle closes, with `uiLimits`. `inherit`: the
        /// handles it gets (the crash watcher's); its standard output and error the launcher's
        /// when those are a pipe or a file. Returns the process and its job.
        public static (ProcessInformation Process, IntPtr Job) StartSuspended(string exe, string commandLine, string cwd, IDictionary<string, string> environment,
            string containerSid, IReadOnlyList<byte[]> capabilities, uint uiLimits, IReadOnlyList<IntPtr> inherit)
        {
            if (!ConvertStringSidToSidW(containerSid, out var sid)) throw new Win32Exception();
            var held = new List<IntPtr>();
            var copies = new List<IntPtr>();
            try
            {
                var caps = (SidAndAttributes*)Marshal.AllocHGlobal(Math.Max(1, capabilities.Count) * sizeof(SidAndAttributes));
                held.Add((IntPtr)caps);
                for (int i = 0; i < capabilities.Count; i++)
                {
                    var c = Marshal.AllocHGlobal(capabilities[i].Length);
                    held.Add(c);
                    Marshal.Copy(capabilities[i], 0, c, capabilities[i].Length);
                    caps[i] = new SidAndAttributes { Sid = c, Attributes = 4 /* SE_GROUP_ENABLED */ };
                }
                var security = new SecurityCapabilities { AppContainerSid = sid, Capabilities = (IntPtr)caps, CapabilityCount = capabilities.Count };
                int lpac = 1, noChildren = 1;
                var handles = new List<IntPtr>(inherit);
                IntPtr Std(int which)
                {
                    var h = GetStdHandle(which);
                    if (h == IntPtr.Zero || h == (IntPtr)(-1)) return IntPtr.Zero;
                    int type = GetFileType(h);
                    if (type is not (1 or 3)) return IntPtr.Zero;
                    if (!DuplicateHandle((IntPtr)(-1), h, (IntPtr)(-1), out var copy, 0, true, 2)) return IntPtr.Zero;
                    copies.Add(copy);
                    handles.Add(copy);
                    return copy;
                }
                var stdout = Std(-11);
                foreach (var h in inherit) if (h != IntPtr.Zero) SetHandleInformation(h, 1, 1);
                handles.RemoveAll(h => h == IntPtr.Zero);
                var handleArray = handles.ToArray();
                IntPtr size = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 4, 0, ref size);
                var list = Marshal.AllocHGlobal(size);
                held.Add(list);
                if (!InitializeProcThreadAttributeList(list, 4, 0, ref size)) throw new Win32Exception();
                try
                {
                    fixed (IntPtr* hp = handleArray)
                    {
                        if (!UpdateProcThreadAttribute(list, 0, (IntPtr)0x20009, (IntPtr)(&security), (IntPtr)sizeof(SecurityCapabilities), IntPtr.Zero, IntPtr.Zero)
                            || !UpdateProcThreadAttribute(list, 0, (IntPtr)0x2000F, (IntPtr)(&lpac), (IntPtr)4, IntPtr.Zero, IntPtr.Zero)
                            || !UpdateProcThreadAttribute(list, 0, (IntPtr)0x2000E, (IntPtr)(&noChildren), (IntPtr)4, IntPtr.Zero, IntPtr.Zero)
                            || handleArray.Length > 0 && !UpdateProcThreadAttribute(list, 0, (IntPtr)0x20002, (IntPtr)hp, (IntPtr)(handleArray.Length * IntPtr.Size), IntPtr.Zero, IntPtr.Zero))
                            throw new Win32Exception();
                        var si = new StartupInfoEx { AttributeList = list };
                        si.StartupInfo.cb = sizeof(StartupInfoEx);
                        if (stdout != IntPtr.Zero)
                        {
                            si.StartupInfo.flags = 0x100; // STARTF_USESTDHANDLES
                            si.StartupInfo.stdout = stdout;
                        }
                        var env = new StringBuilder();
                        foreach (var (k, v) in new SortedDictionary<string, string>(environment, StringComparer.OrdinalIgnoreCase)) env.Append(k).Append('=').Append(v).Append('\0');
                        env.Append('\0');
                        var envText = env.ToString();
                        var command = (commandLine + "\0").ToCharArray();
                        ProcessInformation pi;
                        fixed (char* e = envText)
                        fixed (char* c = command)
                        {
                            const uint flags = 0x00080000 /* EXTENDED_STARTUPINFO_PRESENT */ | 0x400 /* UNICODE_ENVIRONMENT */ | 0x4 /* SUSPENDED */;
                            if (!CreateProcessW(exe, c, IntPtr.Zero, IntPtr.Zero, handleArray.Length > 0, flags, e, cwd, ref si, out pi)) throw new Win32Exception();
                        }
                        var job = CreateJobObjectW(IntPtr.Zero, null);
                        if (job == IntPtr.Zero) { TerminateProcess(pi.Process, 1); throw new Win32Exception(); }
                        var limits = new ExtendedLimits();
                        // KILL_ON_JOB_CLOSE, DIE_ON_UNHANDLED_EXCEPTION (no error dialog to hang on).
                        limits.Basic.Flags = 0x2000 | 0x400;
                        if (!SetInformationJobObject(job, 9, &limits, sizeof(ExtendedLimits))) { TerminateProcess(pi.Process, 1); CloseHandle(job); throw new Win32Exception(); }
                        uint ui = uiLimits;
                        if (ui != 0 && !SetInformationJobObject(job, 4, &ui, 4)) { TerminateProcess(pi.Process, 1); CloseHandle(job); throw new Win32Exception(); }
                        if (!AssignProcessToJobObject(job, pi.Process)) { TerminateProcess(pi.Process, 1); CloseHandle(job); throw new Win32Exception(); }
                        return (pi, job);
                    }
                }
                finally
                {
                    DeleteProcThreadAttributeList(list);
                }
            }
            finally
            {
                LocalFree(sid);
                foreach (var p in held) Marshal.FreeHGlobal(p);
                foreach (var h in copies) CloseHandle(h);
            }
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool ConvertStringSidToSidW(string text, out IntPtr sid);

        /// Windows' quoting of one argument for a command line (CommandLineToArgvW's rules).
        public static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '"', '\n', '\v']) < 0) return arg;
            var s = new StringBuilder("\"");
            for (int i = 0; ; i++)
            {
                int slashes = 0;
                while (i < arg.Length && arg[i] == '\\') { slashes++; i++; }
                if (i == arg.Length) { s.Append('\\', slashes * 2); break; }
                if (arg[i] == '"') s.Append('\\', slashes * 2 + 1).Append('"');
                else s.Append('\\', slashes).Append(arg[i]);
            }
            return s.Append('"').ToString();
        }
    }
}
