using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace OniMoono.Engine
{
    /// What the main thread and the renderer's device thread are in, for the watcher's hang and
    /// crash records (ARCHITECTURE §7, "Breadcrumbs"; crash_common.h's crash_crumbs). The record
    /// is the page the game shares with the watcher process once NativeCrashes attaches it, a
    /// block of our own before that (and without a watcher). On the hot path it is a store or two:
    /// an id per script callback (ScriptInfo's thunks, the coroutines), per coarse phase
    /// (PlayerLoop, the start-up and load steps), per device operation. No allocation and no text
    /// there: a name is made once, with its id (Name), and written to the record then; the
    /// watcher turns ids into names only when it reports.
    internal static unsafe class Breadcrumbs
    {
        // crash_crumbs' layout: eight ints, then the name offsets, then the names.
        const int MainAt = 0, MainSeqAt = 1, PhaseAt = 2, DeviceAt = 3, DeviceSeqAt = 4, NamesAt = 5, DeviceThreadAt = 6, LoadAt = 7;
        public const int HeaderBytes = 32;
        public const int MessageBits = 6;
        public const int NamesMost = 8192;
        public const int PoolBytes = 256 * 1024;
        public const int RecordBytes = HeaderBytes + 4 * NamesMost + PoolBytes;

        /// The record: the shared page's once attached, else a header of our own.
        static int* record = (int*)NativeMemory.AllocZeroed(HeaderBytes);
        static bool attached;
        static readonly object gate = new();
        /// Every name made, in id order (index id - 1), for a record attached later.
        static readonly List<byte[]> names = new();
        static readonly Dictionary<string, int> ids = new(StringComparer.Ordinal);
        static int poolUsed;

        /// The messages, named first so each id is below 1 << MessageBits (ScriptInfo's, and the
        /// engine's other ways into a script).
        static readonly string[] messages =
        [
            "Awake", "OnEnable", "Start", "Update", "LateUpdate", "FixedUpdate", "OnDisable", "OnDestroy", "coroutine",
            "OnPreCull", "OnPreRender", "OnPostRender", "OnGUI", "OnRenderImage", "OnApplicationQuit", "OnApplicationFocus",
            "OnApplicationPause", "OnTransformParentChanged", "OnTransformChildrenChanged", "OnRectTransformDimensionsChange",
            "OnChildRectTransformDimensionsChange", "OnBeforeTransformParentChanged", "OnCanvasGroupChanged",
            "OnCanvasHierarchyChanged", "OnDidApplyAnimationProperties", "OnBecameVisible", "OnBecameInvisible",
        ];

        static readonly int messageCount = NameAll(messages);

        public static readonly int Start = Message("Start"), Coroutine = Message("coroutine");

        static int NameAll(string[] all)
        {
            foreach (var m in all) Name(m);
            return all.Length;
        }

        /// The id of message NAME (one of `messages`), 0 for another.
        public static int Message(string name)
        {
            int id = Array.IndexOf(messages, name) + 1;
            return id > 0 && id <= messageCount ? Name(name) : 0;
        }

        /// The id of NAME, made (and written to the record) the first time. Not for the hot
        /// path: a lookup under a lock.
        public static int Name(string name)
        {
            lock (gate)
            {
                if (ids.TryGetValue(name, out int id)) return id;
                if (names.Count >= NamesMost - 1) return 0;
                var bytes = Encoding.UTF8.GetBytes(name.Length > 190 ? name[..190] : name);
                names.Add(bytes);
                id = names.Count;
                ids[name] = id;
                if (attached) Write(id, bytes);
                return id;
            }
        }

        /// A callback's breadcrumb: TYPE's name id with MESSAGE's id.
        public static int Callback(int type, int message) => type <= 0 || message <= 0 ? 0 : (type << MessageBits) | message;

        /// The callback of script type TYPE and message MESSAGE (its id).
        public static int Callback(Type type, int message) => Callback(Name(type.FullName ?? type.Name), message);

        /// Writes name ID into the attached record, then publishes it.
        static void Write(int id, byte[] bytes)
        {
            if (poolUsed + bytes.Length + 1 > PoolBytes) return;
            byte* pool = (byte*)record + HeaderBytes + 4 * NamesMost;
            bytes.AsSpan().CopyTo(new Span<byte>(pool + poolUsed, bytes.Length));
            pool[poolUsed + bytes.Length] = 0;
            ((uint*)((byte*)record + HeaderBytes))[id] = (uint)poolUsed;
            poolUsed += bytes.Length + 1;
            Volatile.Write(ref record[NamesAt], id);
        }

        /// The watcher's record (RecordBytes long, zeroed), before the scripts run: the names
        /// made so far are written to it and every breadcrumb goes there from now on.
        public static void Attach(void* shared)
        {
            if (shared == null) return;
            lock (gate)
            {
                var own = record;
                record = (int*)shared;
                attached = true;
                poolUsed = 0;
                for (int i = 0; i < names.Count; i++) Write(i + 1, names[i]);
                record[MainAt] = own[MainAt];
                record[PhaseAt] = own[PhaseAt];
                record[DeviceAt] = own[DeviceAt];
                record[DeviceThreadAt] = own[DeviceThreadAt];
                record[LoadAt] = own[LoadAt];
            }
        }

        static int loadFrame;
        static bool loadHooked;

        /// A colony load starts (main thread; SaveLoader.Load, NativeCrashes): until the first
        /// frame after this one, the watcher's hang dump waits while the load moves (crash_common.h,
        /// crash_load_waits; ARCHITECTURE §7, "Hangs"). At its end the log gets the load's longest
        /// gap without window messages (MainThreadPump.LoadEnded).
        public static void LoadBegin()
        {
            loadFrame = UnityEngine.Time.frameCount;
            if (record[LoadAt] == 0) record[LoadAt] = 1;
            Platform.MainThreadPump.LoadStarted();
            if (loadHooked) return;
            loadHooked = true;
            PlayerLoop.FrameStart += LoadEnded;
        }

        static void LoadEnded()
        {
            if (record[LoadAt] == 0 || UnityEngine.Time.frameCount <= loadFrame) return;
            record[LoadAt] = 0;
            if (Platform.MainThreadPump.LoadEnded() is { } gaps) EngineLog.Engine(gaps);
        }

        /// The colony load moved on (main thread; the game's deserializer, OniMoono.GameTweaks'
        /// LoadPump): a store when a load is under way, nothing otherwise.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void LoadProgressed()
        {
            int* r = record;
            int v = r[LoadAt];
            if (v != 0) r[LoadAt] = v + 1 == 0 ? 1 : v + 1;
        }

        /// The colony load's progress count: 0 outside a load (tests).
        internal static int Load => record[LoadAt];

        /// The main thread enters callback CRUMB; returns the one it was in, for Leave.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Enter(int crumb)
        {
            int* r = record;
            int was = r[MainAt];
            r[MainAt] = crumb;
            r[MainSeqAt]++;
            return was;
        }

        /// How many callbacks the main thread has entered (wraps).
        public static int MainSequence => record[MainSeqAt];

        /// The main thread is back in callback WAS (Enter's).
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Leave(int was) => record[MainAt] = was;

        /// The main thread's coarse phase is now name PHASE.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Phase(int phase) => record[PhaseAt] = phase;

        /// The device thread starts operation name OPERATION.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Device(int operation)
        {
            int* r = record;
            r[DeviceAt] = operation;
            r[DeviceSeqAt]++;
        }

        /// The device thread is THREAD (its system id, as dumps name threads).
        public static void DeviceThread(uint thread) => record[DeviceThreadAt] = (int)thread;

        /// The device thread is the calling one (its system id, as NativeCrashes names threads).
        public static void DeviceThreadIsThis()
        {
            try
            {
                if (OperatingSystem.IsWindows()) DeviceThread(GetCurrentThreadId());
                else if (OperatingSystem.IsMacOS())
                {
                    ulong id = 0;
                    pthread_threadid_np(0, &id);
                    DeviceThread((uint)id);
                }
                else DeviceThread((uint)gettid());
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                // No id: the record says no thread.
            }
        }

        [DllImport("kernel32.dll")]
        static extern uint GetCurrentThreadId();

        [DllImport("libc")]
        static extern int gettid();

        [DllImport("libc")]
        static extern int pthread_threadid_np(nint thread, ulong* id);

        /// The main thread's callback now (tests).
        internal static int Current => record[MainAt];

        /// The record's current phase (tests).
        internal static int CurrentPhase => record[PhaseAt];

        /// The device thread's operation now (tests).
        internal static int CurrentDevice => record[DeviceAt];
    }
}
