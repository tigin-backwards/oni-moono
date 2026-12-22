#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using OniMoono.Engine;

namespace OniMoono.Host
{
    /// One line at start on Windows about the sound output FMOD will open (#219): the default
    /// render endpoint as Windows' audio stack shows it to the game's process (in the sandbox,
    /// the sandbox's view), what kind it is (form factor, bus: HDAUDIO, USB, BTHENUM, a virtual
    /// device's SWD or ROOT), its shared-mode mix format, spatial sound (ISpatialAudioClient's
    /// dynamic objects: 0 is off), and whether a shared-mode stream on it initializes, as FMOD's
    /// WASAPI output does, and whether device-change notices register (FMOD's first
    /// Studio::System::create registers for them and fails without them: the sound fallback's
    /// FmodDeviceNotices). Any step that fails is named with its HRESULT, so a report of a game
    /// without sound (or one FMOD could not start, the sound fallback's case) says where.
    ///
    /// On its own thread (a few COM calls and an audio client's set-up, about as long as the
    /// first frames), started before the game's patches; the client is released before FMOD
    /// starts, unstarted. The endpoint's description is logged and its adapter's name, but a
    /// Bluetooth device's name is not: people name those after themselves.
    internal static unsafe class SoundDevice
    {
        static Thread? thread;
        /// Windows' answer to the check's device-change notices (0: registered), once it has run.
        static int? notices;

        public static void Start()
        {
            if (!OperatingSystem.IsWindows()) return;
            thread = new Thread(() =>
            {
                try { EngineLog.Engine($"sound device (Windows {Environment.OSVersion.Version}): " + Describe()); }
                catch (Exception e) { EngineLog.Engine($"sound device: {e.GetType().Name}: {e.Message}"); }
            })
            { IsBackground = true, Name = "Sound device check" };
            thread.Start();
        }

        /// Whether Windows refuses this process an MMDeviceEnumerator or its device-change notices,
        /// as FMOD's first Studio::System::create asks for them: the HRESULT of the refusal, 0 when
        /// both are given. The check's answer when it has run, else asked here.
        public static int NoticesRefusal()
        {
            if (thread != null && thread.Join(0) && notices is { } known) return known;
            Guid clsid = ClsidEnumerator, iid = IidEnumerator;
            nint enumerator = 0;
            int hr = CoCreateInstance(&clsid, 0, 1, &iid, &enumerator);
            if (hr < 0) return hr;
            try { return Register(enumerator); }
            finally { Release(enumerator); }
        }

        static readonly Guid ClsidEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
        static readonly Guid IidEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
        static readonly Guid IidAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
        static readonly Guid IidSpatialClient = new("BBF8E066-AAAA-49BE-9A4D-FD2A858EA27F");
        static readonly Guid DeviceKeys = new("A45C254E-DF1C-4EFD-8020-67D146A850E0");
        static readonly Guid InterfaceKeys = new("026E516E-B814-414B-83CD-856D6FEF4822");
        static readonly Guid EndpointKeys = new("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E");

        static readonly string[] FormFactors = ["remote network device", "speakers", "line level", "headphones", "microphone", "headset", "handset", "digital passthrough", "S/PDIF", "HDMI or DisplayPort", "unknown form factor"];

        static string Describe()
        {
            int hr = CoInitializeEx(0, 0 /* COINIT_MULTITHREADED */);
            bool uninit = hr >= 0;
            try
            {
                var parts = new List<string>();
                nint enumerator = 0;
                Guid clsid = ClsidEnumerator, iid = IidEnumerator;
                hr = CoCreateInstance(&clsid, 0, 1 /* CLSCTX_INPROC_SERVER */, &iid, &enumerator);
                if (hr < 0)
                {
                    notices = hr;
                    return $"MMDeviceEnumerator not created (0x{hr:X8})";
                }
                try
                {
                    // EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE)
                    nint collection = 0;
                    hr = ((delegate* unmanaged[Stdcall]<nint, int, uint, nint*, int>)VT(enumerator)[3])(enumerator, 0, 1, &collection);
                    int refusal = Register(enumerator);
                    notices = refusal;
                    string noticesText = refusal < 0 ? $"device-change notices refused (0x{refusal:X8})" : "device-change notices register";
                    uint count = 0;
                    if (hr >= 0)
                    {
                        ((delegate* unmanaged[Stdcall]<nint, uint*, int>)VT(collection)[3])(collection, &count);
                        Release(collection);
                    }
                    // GetDefaultAudioEndpoint(eRender, eConsole)
                    nint device = 0;
                    hr = ((delegate* unmanaged[Stdcall]<nint, int, int, nint*, int>)VT(enumerator)[4])(enumerator, 0, 0, &device);
                    if (hr < 0) return $"{noticesText}; {count} active output(s), no default output (0x{hr:X8})";
                    try
                    {
                        parts.Add(noticesText);
                        parts.Add($"{count} active output(s); default {Endpoint(device)}");
                        parts.Add(Client(device));
                        parts.Add(Spatial(device));
                    }
                    finally { Release(device); }
                }
                finally { Release(enumerator); }
                return string.Join("; ", parts);
            }
            finally { if (uninit) CoUninitialize(); }
        }

        /// "'Speakers' (Realtek(R) Audio, HDAUDIO, speakers)".
        static string Endpoint(nint device)
        {
            nint store = 0;
            int hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)VT(device)[4])(device, 0 /* STGM_READ */, &store);
            if (hr < 0) return $"(its properties unreadable, 0x{hr:X8})";
            try
            {
                string desc = Text(store, DeviceKeys, 2) ?? "?";
                string bus = Text(store, DeviceKeys, 24) ?? "?";
                string? adapter = Text(store, InterfaceKeys, 2);
                uint? form = Number(store, EndpointKeys, 0);
                bool bluetooth = bus.StartsWith("BTH", StringComparison.OrdinalIgnoreCase);
                var what = new List<string>();
                if (adapter != null) what.Add(bluetooth ? "a Bluetooth device" : adapter);
                what.Add(bus);
                if (form is { } f) what.Add(f < FormFactors.Length ? FormFactors[f] : $"form factor {f}");
                return $"'{desc}' ({string.Join(", ", what)})";
            }
            finally { Release(store); }
        }

        /// The mix format, and whether a shared-mode stream in it initializes (FMOD's WASAPI
        /// output opens one).
        static string Client(nint device)
        {
            Guid iid = IidAudioClient;
            nint client = 0;
            int hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, uint, nint, nint*, int>)VT(device)[3])(device, &iid, 23 /* CLSCTX_ALL */, 0, &client);
            if (hr < 0) return $"audio client not activated (0x{hr:X8})";
            try
            {
                nint format = 0;
                hr = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)VT(client)[8])(client, &format);
                if (hr < 0) return $"mix format unreadable (0x{hr:X8})";
                try
                {
                    ushort tag = *(ushort*)format, channels = *(ushort*)(format + 2), bits = *(ushort*)(format + 14);
                    uint rate = *(uint*)(format + 4);
                    string kind = tag == 3 ? "float" : tag == 1 ? "PCM" : tag == 0xFFFE ? Extensible(format) : $"format 0x{tag:X4}";
                    // Initialize(AUDCLNT_SHAREMODE_SHARED, 0, 20 ms, 0, format, null)
                    hr = ((delegate* unmanaged[Stdcall]<nint, int, uint, long, long, nint, nint, int>)VT(client)[3])(client, 0, 0, 200_000, 0, format, 0);
                    return $"mix format {rate} Hz, {channels} channel(s), {bits}-bit {kind}; a shared stream {(hr >= 0 ? "opens" : $"does not open (0x{hr:X8})")}";
                }
                finally { CoTaskMemFree(format); }
            }
            finally { Release(client); }
        }

        static string Extensible(nint format)
        {
            var sub = *(Guid*)(format + 24);
            // KSDATAFORMAT_SUBTYPE_PCM {00000001-0000-0010-8000-00aa00389b71}, _IEEE_FLOAT {00000003-...}
            var bytes = sub.ToByteArray();
            return bytes[0] == 3 ? "float" : bytes[0] == 1 ? "PCM" : $"subformat {sub}";
        }

        static string Spatial(nint device)
        {
            Guid iid = IidSpatialClient;
            nint spatial = 0;
            int hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, uint, nint, nint*, int>)VT(device)[3])(device, &iid, 23, 0, &spatial);
            if (hr < 0) return $"spatial sound unknown (0x{hr:X8})";
            try
            {
                uint objects = 0;
                hr = ((delegate* unmanaged[Stdcall]<nint, uint*, int>)VT(spatial)[5])(spatial, &objects);
                return hr < 0 ? $"spatial sound unknown (0x{hr:X8})" : objects == 0 ? "spatial sound off" : $"spatial sound on ({objects} dynamic objects)";
            }
            finally { Release(spatial); }
        }

        static readonly Guid IidNotificationClient = new("7991EEC9-7E89-4D85-8390-6C703CEC60C0");
        static readonly Guid IidUnknown = new("00000000-0000-0000-C000-000000000046");

        /// RegisterEndpointNotificationCallback with a client that ignores every notice, then
        /// unregistered: its HRESULT.
        static int Register(nint enumerator)
        {
            // Native memory never freed: Windows may hold the client until it has unregistered.
            var vtable = (void**)NativeMemory.Alloc((nuint)(8 * sizeof(void*)));
            vtable[0] = (delegate* unmanaged<nint, Guid*, nint*, int>)&ClientQuery;
            vtable[1] = (delegate* unmanaged<nint, uint>)&ClientRef;
            vtable[2] = (delegate* unmanaged<nint, uint>)&ClientRef;
            vtable[3] = (delegate* unmanaged<nint, nint, uint, int>)&ClientNotice;
            vtable[4] = (delegate* unmanaged<nint, nint, int>)&ClientNotice;
            vtable[5] = (delegate* unmanaged<nint, nint, int>)&ClientNotice;
            vtable[6] = (delegate* unmanaged<nint, int, int, nint, int>)&ClientNotice;
            vtable[7] = (delegate* unmanaged<nint, nint, PropertyKey, int>)&ClientNotice;
            var client = (void**)NativeMemory.Alloc((nuint)sizeof(void*));
            client[0] = vtable;
            if (TestHookSeam.SoundNoticesRefused) return unchecked((int)0x80004005);
            int hr = ((delegate* unmanaged[Stdcall]<nint, nint, int>)VT(enumerator)[6])(enumerator, (nint)client);
            if (hr >= 0) ((delegate* unmanaged[Stdcall]<nint, nint, int>)VT(enumerator)[7])(enumerator, (nint)client);
            return hr < 0 ? hr : 0;
        }

        [UnmanagedCallersOnly]
        static int ClientQuery(nint self, Guid* iid, nint* result)
        {
            if (*iid == IidUnknown || *iid == IidNotificationClient) { *result = self; return 0; }
            *result = 0;
            return unchecked((int)0x80004002);
        }

        [UnmanagedCallersOnly] static uint ClientRef(nint self) => 1;
        [UnmanagedCallersOnly] static int ClientNotice(nint self, nint a, uint b) => 0;
        [UnmanagedCallersOnly] static int ClientNotice(nint self, nint a) => 0;
        [UnmanagedCallersOnly] static int ClientNotice(nint self, int a, int b, nint c) => 0;
        [UnmanagedCallersOnly] static int ClientNotice(nint self, nint a, PropertyKey b) => 0;

        [StructLayout(LayoutKind.Sequential)]
        struct PropertyKey { public Guid Fmtid; public uint Pid; }

        /// IPropertyStore.GetValue into a PROPVARIANT (24 bytes: its type, then its value at 8).
        static string? Text(nint store, Guid fmtid, uint pid)
        {
            var key = new PropertyKey { Fmtid = fmtid, Pid = pid };
            byte* value = stackalloc byte[24];
            new Span<byte>(value, 24).Clear();
            if (((delegate* unmanaged[Stdcall]<nint, PropertyKey*, byte*, int>)VT(store)[5])(store, &key, value) < 0) return null;
            try { return *(ushort*)value == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(*(nint*)(value + 8)) : null; }
            finally { PropVariantClear(value); }
        }

        static uint? Number(nint store, Guid fmtid, uint pid)
        {
            var key = new PropertyKey { Fmtid = fmtid, Pid = pid };
            byte* value = stackalloc byte[24];
            new Span<byte>(value, 24).Clear();
            if (((delegate* unmanaged[Stdcall]<nint, PropertyKey*, byte*, int>)VT(store)[5])(store, &key, value) < 0) return null;
            try { return *(ushort*)value == 19 /* VT_UI4 */ ? *(uint*)(value + 8) : null; }
            finally { PropVariantClear(value); }
        }

        static void** VT(nint o) => *(void***)o;
        static void Release(nint o) => ((delegate* unmanaged[Stdcall]<nint, uint>)VT(o)[2])(o);

        [DllImport("ole32.dll")] static extern int CoInitializeEx(nint reserved, uint coinit);
        [DllImport("ole32.dll")] static extern void CoUninitialize();
        [DllImport("ole32.dll")] static extern int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, nint* result);
        [DllImport("ole32.dll")] static extern void CoTaskMemFree(nint p);
        [DllImport("ole32.dll")] static extern int PropVariantClear(byte* value);
    }
}
