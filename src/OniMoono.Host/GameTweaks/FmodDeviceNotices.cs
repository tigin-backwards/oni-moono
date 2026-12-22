#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Threading;
using OniMoono.Engine;

namespace OniMoono.Host.GameTweaks
{
    /// sound-fallback's Windows step (OniMoono.GameTweaks.SoundFallback, #219): FMOD started with
    /// Windows' device-change notices optional.
    ///
    /// On Windows, the first Studio::System::create of the process runs FMOD's platform set-up
    /// (fmodstudio.dll 2.03.12, +0x1C7410): it creates an MMDeviceEnumerator and registers a
    /// notification client on it (RegisterEndpointNotificationCallback), to follow the default
    /// device. A refusal of either is ERR_OUTPUT_INIT from create, whatever the output type,
    /// so FMODUnity's retry with no sound output fails the same way. The set-up runs again at
    /// each create until one succeeds, but it keeps the enumerator it made and registers on that
    /// one again, so the decision is made before FMOD's first create (Prepare, from
    /// SoundFallback's prefix on RuntimeManager.Initialize): only when Windows refuses this
    /// process the notices (SoundDevice.NoticesRefusal, the start's check), Install points
    /// fmodstudio.dll's import of CoCreateInstance (its import table entry, nothing else in the
    /// process) at Create: an MMDeviceEnumerator FMOD makes comes wrapped. The wrapper passes
    /// every call on, except that a refused register answers S_OK, logged once with Windows'
    /// answer, and that client's unregister answers S_OK too: FMOD opens its WASAPI output as
    /// usual and is never told of a device change. (#219's first wrapper answered "no audio
    /// service", 0x80070424, which FMOD starts with too, but on its NOSOUND output: silent, #227.)
    /// When the enumerator itself is refused, FMOD gets one that has no devices, whose register
    /// answers 0x80070424 (FMOD's output then starts with none, as it did in the sandbox without
    /// lpacMedia). Other classes and interfaces go through untouched.
    internal static unsafe class FmodDeviceNotices
    {
        static readonly Guid Clsid = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
        static readonly Guid Iid = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
        static readonly Guid IidUnknown = new("00000000-0000-0000-C000-000000000046");
        const int ServiceMissing = unchecked((int)0x80070424), NotFound = unchecked((int)0x80070490), NoInterface = unchecked((int)0x80004002);

        static nint realCreate;
        static void** vtable;
        static int registerLogged, createLogged;

        /// The wrapper: its vtable, the enumerator it wraps (0: none, Windows refused it), its references.
        [StructLayout(LayoutKind.Sequential)]
        struct Wrapper { public void** Vtable; public nint Inner; public int Refs; }

        /// Before FMOD's first create: the hook when Windows refuses the notices; what was done, or
        /// null when nothing was needed.
        public static string? Prepare()
        {
            if (!OperatingSystem.IsWindows()) return null;
            int refusal = SoundDevice.NoticesRefusal();
            if (refusal >= 0) return null;
            var why = Install();
            return why == null
                ? $"Windows refuses this process device-change notices (0x{refusal:X8}), which FMOD fails to start without; FMOD's MMDeviceEnumerator is wrapped so that they are optional"
                : $"Windows refuses this process device-change notices (0x{refusal:X8}), which FMOD fails to start without, and they can't be made optional: {why}";
        }

        /// Null once in (or already in), else why not.
        static string? Install()
        {
            if (!OperatingSystem.IsWindows()) return "not on Windows";
            if (realCreate != 0) return null;
            nint module = 0;
            foreach (var name in new[] { "fmodstudio.dll", "fmodstudioL.dll" })
                if ((module = GetModuleHandleW(name)) != 0) break;
            if (module == 0) return "FMOD Studio's library is not loaded";
            var slot = ImportSlot((byte*)module, "ole32.dll", "CoCreateInstance");
            if (slot == null) return "FMOD Studio's library imports no CoCreateInstance from ole32.dll";
            var v = (void**)NativeMemory.AllocZeroed((nuint)(8 * sizeof(void*)));
            v[0] = (delegate* unmanaged<Wrapper*, Guid*, nint*, int>)&QueryInterface;
            v[1] = (delegate* unmanaged<Wrapper*, uint>)&AddRef;
            v[2] = (delegate* unmanaged<Wrapper*, uint>)&Release;
            v[3] = (delegate* unmanaged<Wrapper*, int, uint, nint*, int>)&EnumAudioEndpoints;
            v[4] = (delegate* unmanaged<Wrapper*, int, int, nint*, int>)&GetDefaultAudioEndpoint;
            v[5] = (delegate* unmanaged<Wrapper*, char*, nint*, int>)&GetDevice;
            v[6] = (delegate* unmanaged<Wrapper*, nint, int>)&Register;
            v[7] = (delegate* unmanaged<Wrapper*, nint, int>)&Unregister;
            vtable = v;
            if (!VirtualProtect(slot, (nuint)sizeof(void*), 0x04 /* PAGE_READWRITE */, out uint old))
                return $"its import table could not be written (error {Marshal.GetLastPInvokeError()})";
            realCreate = (nint)(*slot);
            Volatile.Write(ref *(nint*)slot, (nint)(delegate* unmanaged<Guid*, nint, uint, Guid*, nint*, int>)&Create);
            VirtualProtect(slot, (nuint)sizeof(void*), old, out _);
            return null;
        }

        /// The import address table entry of `dll`'s `function` in the module at `image` (PE32+).
        static void** ImportSlot(byte* image, string dll, string function)
        {
            if (*(ushort*)image != 0x5A4D) return null;
            byte* nt = image + *(int*)(image + 0x3C);
            if (*(uint*)nt != 0x4550 || *(ushort*)(nt + 0x18) != 0x20B) return null;
            uint importRva = *(uint*)(nt + 0x18 + 0x78);
            if (importRva == 0) return null;
            for (byte* d = image + importRva; *(uint*)(d + 12) != 0; d += 20)
            {
                if (!string.Equals(Marshal.PtrToStringAnsi((nint)(image + *(uint*)(d + 12))), dll, StringComparison.OrdinalIgnoreCase)) continue;
                uint names = *(uint*)d != 0 ? *(uint*)d : *(uint*)(d + 16);
                var lookup = (ulong*)(image + names);
                var iat = (void**)(image + *(uint*)(d + 16));
                for (int i = 0; lookup[i] != 0; i++)
                {
                    if ((lookup[i] & 0x8000000000000000UL) != 0) continue;
                    if (Marshal.PtrToStringAnsi((nint)(image + (uint)lookup[i] + 2)) == function) return iat + i;
                }
            }
            return null;
        }

        [UnmanagedCallersOnly]
        static int Create(Guid* clsid, nint outer, uint context, Guid* iid, nint* result)
        {
            int hr = ((delegate* unmanaged<Guid*, nint, uint, Guid*, nint*, int>)realCreate)(clsid, outer, context, iid, result);
            if (*clsid != Clsid || *iid != Iid || outer != 0) return hr;
            if (hr < 0 && Interlocked.Exchange(ref createLogged, 1) == 0)
                EngineLog.Engine($"sound: Windows refused FMOD an MMDeviceEnumerator (0x{hr:X8}); it gets one with no devices");
            var w = (Wrapper*)NativeMemory.AllocZeroed((nuint)sizeof(Wrapper));
            w->Vtable = vtable;
            w->Inner = hr < 0 ? 0 : *result;
            w->Refs = 1;
            *result = (nint)w;
            return 0;
        }

        static void** VT(nint o) => *(void***)o;

        [UnmanagedCallersOnly]
        static int QueryInterface(Wrapper* w, Guid* iid, nint* result)
        {
            if (*iid == IidUnknown || *iid == Iid)
            {
                Interlocked.Increment(ref w->Refs);
                *result = (nint)w;
                return 0;
            }
            if (w->Inner != 0) return ((delegate* unmanaged<nint, Guid*, nint*, int>)VT(w->Inner)[0])(w->Inner, iid, result);
            *result = 0;
            return NoInterface;
        }

        [UnmanagedCallersOnly]
        static uint AddRef(Wrapper* w) => (uint)Interlocked.Increment(ref w->Refs);

        [UnmanagedCallersOnly]
        static uint Release(Wrapper* w)
        {
            int left = Interlocked.Decrement(ref w->Refs);
            if (left == 0)
            {
                if (w->Inner != 0) ((delegate* unmanaged<nint, uint>)VT(w->Inner)[2])(w->Inner);
                NativeMemory.Free(w);
            }
            return (uint)left;
        }

        [UnmanagedCallersOnly]
        static int EnumAudioEndpoints(Wrapper* w, int flow, uint mask, nint* result)
        {
            if (w->Inner != 0) return ((delegate* unmanaged<nint, int, uint, nint*, int>)VT(w->Inner)[3])(w->Inner, flow, mask, result);
            *result = 0;
            return NotFound;
        }

        [UnmanagedCallersOnly]
        static int GetDefaultAudioEndpoint(Wrapper* w, int flow, int role, nint* result)
        {
            if (w->Inner != 0) return ((delegate* unmanaged<nint, int, int, nint*, int>)VT(w->Inner)[4])(w->Inner, flow, role, result);
            *result = 0;
            return NotFound;
        }

        [UnmanagedCallersOnly]
        static int GetDevice(Wrapper* w, char* id, nint* result)
        {
            if (w->Inner != 0) return ((delegate* unmanaged<nint, char*, nint*, int>)VT(w->Inner)[5])(w->Inner, id, result);
            *result = 0;
            return NotFound;
        }

        /// A refused register answers S_OK: FMOD then opens its output as usual and is never told
        /// of a device change (#227). Answering "no audio service" (0x80070424) instead, as at
        /// first (#219), let FMOD start but on its NOSOUND output, silent with no error. Without
        /// an enumerator (Windows refused it) there are no devices anyway, and FMOD gets that answer.
        [UnmanagedCallersOnly]
        static int Register(Wrapper* w, nint client)
        {
            if (w->Inner == 0) return ServiceMissing;
            int hr = TestHookSeam.SoundNoticesRefused ? unchecked((int)0x80004005) : ((delegate* unmanaged<nint, nint, int>)VT(w->Inner)[6])(w->Inner, client);
            if (hr >= 0) return hr;
            if (Interlocked.Exchange(ref registerLogged, 1) == 0)
                EngineLog.Engine($"sound: Windows refused FMOD's device-change notices (0x{hr:X8}); FMOD goes on without them (a new default device is not followed)");
            lock (unregistered) unregistered.Add(client);
            return 0;
        }

        /// The clients whose register was answered S_OK without Windows: their unregister is too.
        static readonly System.Collections.Generic.HashSet<nint> unregistered = new();

        [UnmanagedCallersOnly]
        static int Unregister(Wrapper* w, nint client)
        {
            lock (unregistered)
                if (unregistered.Remove(client)) return 0;
            return w->Inner != 0 ? ((delegate* unmanaged<nint, nint, int>)VT(w->Inner)[7])(w->Inner, client) : NotFound;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandleW(string name);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool VirtualProtect(void* address, nuint size, uint protect, out uint old);
    }
}
