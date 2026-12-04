using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace CloudSyncRoot
{
    /// TEST INFRASTRUCTURE: a minimal cloud sync provider on the Windows Cloud Files API (cfapi),
    /// the way OneDrive's Files On-Demand serves a Documents folder, written from the API's
    /// documentation and modeled on Microsoft's CloudMirror sample. It mirrors a local backing
    /// folder into a sync root as placeholders: every file starts online-only (dehydrated), the
    /// ones named are then hydrated, and a read of any other one is served by this process
    /// (FETCH_DATA) while it runs.
    ///
    ///   CloudSyncRoot serve ROOT BACKING [--hydrate REL]... [--log FILE] [--ready FILE] [--stop FILE] [--minutes N]
    ///       ROOT (missing or empty) registered as a sync root and filled; serves until FILE
    ///       --stop names exists (or N minutes, 30 by default), then empties ROOT, disconnects,
    ///       unregisters and removes it. Each fetch is a line in the log: the file, the range, the
    ///       process (and whether it is an AppContainer's).
    ///   CloudSyncRoot state ROOT
    ///       each file under ROOT: dehydrated (online-only), hydrated (a placeholder with its
    ///       data), plain (not a placeholder: written since), with its attributes.
    ///   CloudSyncRoot unregister ROOT
    ///       a sync root a provider that died left, unregistered.
    internal static unsafe class Program
    {
        static string backing = "";
        static StreamWriter? log;
        static long connection;

        static int Main(string[] args)
        {
            try
            {
                return args.FirstOrDefault() switch
                {
                    "serve" when args.Length >= 3 => Serve(args[1], args[2], args.Skip(3).ToArray()),
                    "state" when args.Length == 2 => State(args[1]),
                    "unregister" when args.Length == 2 => Check(CfUnregisterSyncRoot(Path.GetFullPath(args[1])), "CfUnregisterSyncRoot"),
                    _ => Usage(),
                };
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"CloudSyncRoot: {e.GetType().Name}: {e.Message}");
                return 1;
            }
        }

        static int Usage()
        {
            Console.Error.WriteLine("usage: CloudSyncRoot serve ROOT BACKING [--hydrate REL]... [--log FILE] [--ready FILE] [--stop FILE] [--minutes N] | state ROOT | unregister ROOT");
            return 2;
        }

        static int Check(int hr, string what)
        {
            if (hr != 0) throw new InvalidOperationException($"{what}: 0x{hr:x8}");
            Console.WriteLine($"{what}: ok");
            return 0;
        }

        static void Log(string line)
        {
            var text = $"{DateTime.UtcNow:HH:mm:ss.fff} {line}";
            lock (Console.Out)
            {
                Console.WriteLine(text);
                log?.WriteLine(text);
                log?.Flush();
            }
        }

        static int Serve(string root, string backingDir, string[] options)
        {
            root = Path.GetFullPath(root);
            backing = Path.GetFullPath(backingDir);
            var hydrate = new List<string>();
            string? ready = null, stop = null;
            double minutes = 30;
            for (int i = 0; i < options.Length; i++)
            {
                var value = i + 1 < options.Length ? options[i + 1] : throw new ArgumentException($"{options[i]} needs a value");
                switch (options[i])
                {
                    case "--hydrate": hydrate.Add(value); break;
                    case "--log": log = new StreamWriter(value, append: false, new UTF8Encoding(false)); break;
                    case "--ready": ready = value; break;
                    case "--stop": stop = value; break;
                    case "--minutes": minutes = double.Parse(value, System.Globalization.CultureInfo.InvariantCulture); break;
                    default: throw new ArgumentException($"unknown option {options[i]}");
                }
                i++;
            }
            if (!Directory.Exists(backing)) throw new DirectoryNotFoundException(backing);
            Directory.CreateDirectory(root);
            if (Directory.EnumerateFileSystemEntries(root).Any()) throw new IOException($"{root} is not empty");

            Register(root);
            try
            {
                Connect(root);
                try
                {
                    int files = 0, folders = 0;
                    Populate(root, backing, ref files, ref folders);
                    Log($"placeholders: {files} files, {folders} folders, all online-only");
                    foreach (var rel in hydrate)
                    {
                        var path = Path.Combine(root, rel);
                        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        int hr = CfHydratePlaceholder(handle.DangerousGetHandle(), 0, -1, 0, IntPtr.Zero);
                        Log(hr == 0 ? $"hydrated {rel}" : $"hydrate {rel}: 0x{hr:x8}");
                        if (hr != 0) throw new InvalidOperationException($"CfHydratePlaceholder {rel}: 0x{hr:x8}");
                    }
                    if (ready != null) File.WriteAllText(ready, "ready\n");
                    Log($"serving {root} from {backing}");
                    var until = DateTime.UtcNow.AddMinutes(minutes);
                    while ((stop == null || !File.Exists(stop)) && DateTime.UtcNow < until) Thread.Sleep(250);
                    Log(stop != null && File.Exists(stop) ? "asked to stop" : $"stopping after {minutes} minutes");
                    // Emptied while connected: a placeholder whose provider is gone can refuse it.
                    try
                    {
                        foreach (var entry in Directory.EnumerateFileSystemEntries(root)) Delete(entry);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        Log($"could not empty {root}: {e.Message}");
                    }
                }
                finally
                {
                    Log($"CfDisconnectSyncRoot: 0x{CfDisconnectSyncRoot(connection):x8}");
                }
            }
            finally
            {
                int hr = CfUnregisterSyncRoot(root);
                Log($"CfUnregisterSyncRoot: 0x{hr:x8}");
                try { Directory.Delete(root, true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log($"could not remove {root}: {e.Message}"); }
                log?.Dispose();
            }
            return 0;
        }

        static void Delete(string path)
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            if ((attributes & FileAttributes.Directory) != 0)
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(path)) Delete(entry);
                Directory.Delete(path);
            }
            else File.Delete(path);
        }

        // ---- registration --------------------------------------------------------------------

        static void Register(string root)
        {
            var identity = Encoding.Unicode.GetBytes("oni-moono-sandbox-check");
            fixed (char* name = "Moono sandbox check")
            fixed (char* version = "1.0")
            fixed (byte* id = identity)
            {
                var registration = new SyncRegistration
                {
                    StructSize = sizeof(SyncRegistration),
                    ProviderName = name,
                    ProviderVersion = version,
                    SyncRootIdentity = id,
                    SyncRootIdentityLength = identity.Length,
                    ProviderId = new Guid("5d0b8f3e-4f0a-4c1e-9d4e-6f6e692d6d6f"),
                };
                // Hydration progressive (data as it arrives, as OneDrive's); population always
                // full: every placeholder is made here up front, none asked for.
                var policies = new SyncPolicies
                {
                    StructSize = sizeof(SyncPolicies),
                    HydrationPrimary = 1 /* PROGRESSIVE */,
                    PopulationPrimary = 3 /* ALWAYS_FULL */,
                };
                int hr = CfRegisterSyncRoot(root, &registration, &policies, 0x2 /* DISABLE_ON_DEMAND_POPULATION_ON_ROOT */);
                if (hr != 0) throw new InvalidOperationException($"CfRegisterSyncRoot {root}: 0x{hr:x8}");
                Log($"registered {root} as a sync root");
            }
        }

        static void Connect(string root)
        {
            var table = stackalloc CallbackRegistration[3];
            table[0] = new CallbackRegistration { Type = 0 /* FETCH_DATA */, Callback = (IntPtr)(delegate* unmanaged<CallbackInfo*, CallbackParameters*, void>)&OnFetchData };
            table[1] = new CallbackRegistration { Type = 2 /* CANCEL_FETCH_DATA */, Callback = (IntPtr)(delegate* unmanaged<CallbackInfo*, CallbackParameters*, void>)&OnCancelFetchData };
            table[2] = new CallbackRegistration { Type = unchecked((int)0xFFFFFFFF) /* NONE: the end */ };
            int hr = CfConnectSyncRoot(root, table, IntPtr.Zero, 0x2 | 0x4 /* REQUIRE_PROCESS_INFO, REQUIRE_FULL_FILE_PATH */, out connection);
            if (hr != 0) throw new InvalidOperationException($"CfConnectSyncRoot {root}: 0x{hr:x8}");
            Log("connected");
        }

        /// The placeholders of `source`'s entries in `target`, folders first (their own entries
        /// made in them after).
        static void Populate(string target, string source, ref int files, ref int folders)
        {
            foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
            {
                var rel = Path.GetRelativePath(backing, entry.FullName);
                bool folder = (entry.Attributes & FileAttributes.Directory) != 0;
                var identity = Encoding.Unicode.GetBytes(rel);
                fixed (char* name = entry.Name)
                fixed (byte* id = identity)
                {
                    var info = new PlaceholderCreateInfo
                    {
                        RelativeFileName = name,
                        CreationTime = entry.CreationTimeUtc.ToFileTimeUtc(),
                        LastAccessTime = entry.LastAccessTimeUtc.ToFileTimeUtc(),
                        LastWriteTime = entry.LastWriteTimeUtc.ToFileTimeUtc(),
                        ChangeTime = entry.LastWriteTimeUtc.ToFileTimeUtc(),
                        FileAttributes = folder ? 0x10u /* DIRECTORY */ : 0x80u /* NORMAL */,
                        FileSize = folder ? 0 : ((FileInfo)entry).Length,
                        FileIdentity = id,
                        FileIdentityLength = identity.Length,
                        Flags = 0x2u /* MARK_IN_SYNC */ | (folder ? 0x1u /* DISABLE_ON_DEMAND_POPULATION */ : 0),
                    };
                    int hr = CfCreatePlaceholders(target, &info, 1, 0, out _);
                    if (hr != 0 || info.Result != 0) throw new InvalidOperationException($"CfCreatePlaceholders {rel}: 0x{hr:x8} 0x{info.Result:x8}");
                }
                if (folder)
                {
                    folders++;
                    Populate(Path.Combine(target, entry.Name), entry.FullName, ref files, ref folders);
                }
                else files++;
            }
        }

        // ---- the callbacks -------------------------------------------------------------------

        const int StatusUnsuccessful = unchecked((int)0xC0000001);

        [UnmanagedCallersOnly]
        static void OnFetchData(CallbackInfo* info, CallbackParameters* p)
        {
            string rel = info->FileIdentity == null ? "?" : new string((char*)info->FileIdentity, 0, info->FileIdentityLength / 2);
            long offset = p->RequiredFileOffset, length = p->RequiredLength;
            string who = Who(info->ProcessInfo);
            try
            {
                using var source = new FileStream(Path.Combine(backing, rel), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                long end = Math.Min(offset + length, source.Length);
                var buffer = new byte[1 << 20];
                source.Position = offset;
                for (long at = offset; at < end;)
                {
                    int n = source.Read(buffer, 0, (int)Math.Min(buffer.Length, end - at));
                    if (n <= 0) throw new EndOfStreamException();
                    Transfer(info, buffer, at, n, 0);
                    at += n;
                }
                Log($"fetch {rel} [{offset}, +{length}) for {who}: served");
            }
            catch (Exception e)
            {
                Transfer(info, null, offset, length, StatusUnsuccessful);
                Log($"fetch {rel} [{offset}, +{length}) for {who}: FAILED {e.GetType().Name}: {e.Message}");
            }
        }

        [UnmanagedCallersOnly]
        static void OnCancelFetchData(CallbackInfo* info, CallbackParameters* p)
        {
            string rel = info->FileIdentity == null ? "?" : new string((char*)info->FileIdentity, 0, info->FileIdentityLength / 2);
            Log($"fetch {rel} canceled");
        }

        static void Transfer(CallbackInfo* info, byte[]? data, long offset, long length, int status)
        {
            fixed (byte* buffer = data)
            {
                var op = new OperationInfo
                {
                    StructSize = sizeof(OperationInfo),
                    Type = 0 /* TRANSFER_DATA */,
                    ConnectionKey = info->ConnectionKey,
                    TransferKey = info->TransferKey,
                    RequestKey = info->RequestKey,
                };
                var parameters = new TransferDataParameters
                {
                    ParamSize = sizeof(TransferDataParameters),
                    CompletionStatus = status,
                    Buffer = buffer,
                    Offset = offset,
                    Length = length,
                };
                int hr = CfExecute(&op, &parameters);
                if (hr != 0) Log($"CfExecute TRANSFER_DATA at {offset} (+{length}): 0x{hr:x8}");
            }
        }

        /// "pid N IMAGE (an AppContainer's)" for the log.
        static string Who(ProcessInfo* process)
        {
            if (process == null) return "an unknown process";
            var image = process->ImagePath == null ? "?" : new string(process->ImagePath);
            bool? container = null;
            var handle = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, process->ProcessId);
            if (handle != IntPtr.Zero)
            {
                if (OpenProcessToken(handle, 0x8 /* TOKEN_QUERY */, out var token))
                {
                    int value, size;
                    if (GetTokenInformation(token, 29 /* TokenIsAppContainer */, &value, 4, out size)) container = value != 0;
                    CloseHandle(token);
                }
                CloseHandle(handle);
            }
            return $"pid {process->ProcessId} {image}{(container == true ? " (an AppContainer's)" : container == false ? " (not an AppContainer's)" : "")}";
        }

        // ---- state ---------------------------------------------------------------------------

        const uint Pinned = 0x80000, Unpinned = 0x100000, RecallOnOpen = 0x40000, RecallOnDataAccess = 0x400000, ReparsePoint = 0x400, Offline = 0x1000;

        static int State(string root)
        {
            root = Path.GetFullPath(root);
            // Placeholders shown as what they are: a process is otherwise shown a hydrated one
            // as a plain file.
            RtlSetProcessPlaceholderCompatibilityMode(2 /* PHCM_EXPOSE_PLACEHOLDERS */);
            foreach (var path in Directory.EnumerateFileSystemEntries(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }).Order(StringComparer.OrdinalIgnoreCase))
            {
                uint a = (uint)File.GetAttributes(path);
                var kind = (a & 0x10) != 0 ? "folder"
                    : (a & (RecallOnDataAccess | Offline)) != 0 ? "dehydrated"
                    : (a & ReparsePoint) != 0 ? "hydrated"
                    : "plain";
                Console.WriteLine($"{kind} {Path.GetRelativePath(root, path)} 0x{a:x}");
            }
            return 0;
        }

        // ---- cfapi ---------------------------------------------------------------------------

        [StructLayout(LayoutKind.Sequential)]
        struct SyncRegistration
        {
            public int StructSize;
            public char* ProviderName, ProviderVersion;
            public byte* SyncRootIdentity;
            public int SyncRootIdentityLength;
            public byte* FileIdentity;
            public int FileIdentityLength;
            public Guid ProviderId;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SyncPolicies
        {
            public int StructSize;
            public ushort HydrationPrimary, HydrationModifier, PopulationPrimary, PopulationModifier;
            public int InSync, HardLink, PlaceholderManagement;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct CallbackRegistration
        {
            public int Type;
            public IntPtr Callback;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct CallbackInfo
        {
            public int StructSize;
            public long ConnectionKey;
            public IntPtr CallbackContext;
            public char* VolumeGuidName, VolumeDosName;
            public int VolumeSerialNumber;
            public long SyncRootFileId;
            public byte* SyncRootIdentity;
            public int SyncRootIdentityLength;
            public long FileId, FileSize;
            public byte* FileIdentity;
            public int FileIdentityLength;
            public char* NormalizedPath;
            public long TransferKey;
            public byte PriorityHint;
            public IntPtr CorrelationVector;
            public ProcessInfo* ProcessInfo;
            public long RequestKey;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInfo
        {
            public int StructSize, ProcessId;
            public char* ImagePath, PackageName, ApplicationId, CommandLine;
            public int SessionId;
        }

        /// CF_CALLBACK_PARAMETERS with its FetchData member.
        [StructLayout(LayoutKind.Sequential)]
        struct CallbackParameters
        {
            public int ParamSize, Padding;
            public int Flags;
            public long RequiredFileOffset, RequiredLength, OptionalFileOffset, OptionalLength, LastDehydrationTime;
            public int LastDehydrationReason;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct OperationInfo
        {
            public int StructSize, Type;
            public long ConnectionKey, TransferKey;
            public IntPtr CorrelationVector, SyncStatus;
            public long RequestKey;
        }

        /// CF_OPERATION_PARAMETERS with its TransferData member.
        [StructLayout(LayoutKind.Sequential)]
        struct TransferDataParameters
        {
            public int ParamSize, Padding;
            public int Flags, CompletionStatus;
            public byte* Buffer;
            public long Offset, Length;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PlaceholderCreateInfo
        {
            public char* RelativeFileName;
            public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime;
            public uint FileAttributes;
            public long FileSize;
            public byte* FileIdentity;
            public int FileIdentityLength;
            public uint Flags;
            public int Result;
            public long CreateUsn;
        }

        [DllImport("cldapi.dll", CharSet = CharSet.Unicode)] static extern int CfRegisterSyncRoot(string path, SyncRegistration* registration, SyncPolicies* policies, int flags);
        [DllImport("cldapi.dll", CharSet = CharSet.Unicode)] static extern int CfUnregisterSyncRoot(string path);
        [DllImport("cldapi.dll", CharSet = CharSet.Unicode)] static extern int CfConnectSyncRoot(string path, CallbackRegistration* table, IntPtr context, int flags, out long key);
        [DllImport("cldapi.dll")] static extern int CfDisconnectSyncRoot(long key);
        [DllImport("cldapi.dll", CharSet = CharSet.Unicode)] static extern int CfCreatePlaceholders(string baseDirectory, PlaceholderCreateInfo* infos, int count, int flags, out int processed);
        [DllImport("cldapi.dll")] static extern int CfExecute(OperationInfo* info, TransferDataParameters* parameters);
        [DllImport("cldapi.dll")] static extern int CfHydratePlaceholder(IntPtr file, long offset, long length, int flags, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(IntPtr token, int infoClass, void* info, int size, out int returned);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("ntdll.dll")] static extern sbyte RtlSetProcessPlaceholderCompatibilityMode(sbyte mode);
    }
}
