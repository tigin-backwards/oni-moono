using System;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using KMod;
using UnityEngine;

namespace SimFaultTestMod
{
    /// A native fault on a background thread during play, the same in both players: once a colony
    /// has run Unpause frames, it runs at speed 3; once the sim has run 10 s, a new native thread
    /// (CreateThread, never attached to the runtime) faults while the main thread goes on. Mode
    /// (mode.txt beside the mod, else `thread`): `thread` starts that thread at the C library's
    /// strlen with the address 8 (Windows: ucrtbase's through CreateThread; Linux: glibc's through
    /// pthread_create); `standin` loads SimDLL_RS.sim from the mod's folder with LoadLibrary (a
    /// stand-in for a replacement SimDLL, standin.c), which sets its own unhandled-exception filter
    /// when the colony loads, as SIM_Initialize does, and faults on a thread of its own. Each 60
    /// frames after, a `SimFault:` line: the frame, the game clock (the sim still ticking),
    /// KCrashReporter's pending report, error screen and hasReportedError.
    public sealed class Mod : UserMod2
    {
        const int Unpause = 120;
        static int FireAt = 600;
        static float clockAtUnpause;
        static int frame;
        static bool fired;
        static float clockAtFire;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int Call();

        [DllImport("kernel32", SetLastError = true)]
        static extern IntPtr CreateThread(IntPtr attributes, UIntPtr stack, IntPtr start, IntPtr parameter, uint flags, out uint id);

        [DllImport("libc.so.6")]
        static extern IntPtr dlsym(IntPtr handle, string name);

        [DllImport("libc.so.6")]
        static extern int pthread_create(out IntPtr thread, IntPtr attributes, IntPtr start, IntPtr argument);

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryW(string name);

        [DllImport("kernel32", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern IntPtr GetProcAddress(IntPtr module, string name);

        static string mode = "thread", folder;
        static IntPtr standin;

        public override void OnLoad(Harmony harmony)
        {
            base.OnLoad(harmony);
            folder = path;
            var modeFile = System.IO.Path.Combine(folder, "mode.txt");
            if (System.IO.File.Exists(modeFile)) mode = System.IO.File.ReadAllText(modeFile).Trim();
            Debug.Log("SimFault: mode " + mode);
            // A prefix: on some saves Game.Update throws every frame once the sim runs a while (the
            // game's ConversationManager.Sim200ms, in both players), which would skip a postfix.
            harmony.Patch(AccessTools.Method(typeof(Game), "Update"), prefix: new HarmonyMethod(typeof(Mod), nameof(BeforeUpdate)));
            Debug.Log("SimFault: loaded");
        }

        static void BeforeUpdate()
        {
            frame++;
            var speed = SpeedControlScreen.Instance;
            if (frame == 1 && mode == "standin")
            {
                standin = LoadLibraryW(System.IO.Path.Combine(folder, "SimDLL_RS.sim"));
                IntPtr install = standin == IntPtr.Zero ? IntPtr.Zero : GetProcAddress(standin, "standin_install");
                int done = install == IntPtr.Zero ? 0 : Marshal.GetDelegateForFunctionPointer<Call>(install)();
                Debug.Log("SimFault: standin " + (standin == IntPtr.Zero ? "FAILED " + Marshal.GetLastWin32Error() : "loaded, its filter set: " + done));
            }
            if (!fired && frame >= Unpause && speed != null)
            {
                // Each pause held (the load's dialogs) takes an Unpause of its own.
                if (frame == Unpause) { speed.SetSpeed(2); clockAtUnpause = GameClock.Instance.GetTime(); }
                if (speed.IsPaused) speed.Unpause(false);
                if (frame == Unpause) Debug.Log("SimFault: unpausing at speed 3, clock " + clockAtUnpause);
            }
            if (!fired && frame >= Unpause && (GameClock.Instance.GetTime() > clockAtUnpause + 10f || frame == Unpause + 3 * FireAt))
            {
                FireAt = frame - Unpause;
                fired = true;
                clockAtFire = GameClock.Instance.GetTime();
                uint id = 0;
                IntPtr strlen = IntPtr.Zero, thread = IntPtr.Zero;
                if (mode == "standin")
                {
                    IntPtr faultAt = standin == IntPtr.Zero ? IntPtr.Zero : GetProcAddress(standin, "standin_fault_thread");
                    thread = (IntPtr)(faultAt == IntPtr.Zero ? 0 : Marshal.GetDelegateForFunctionPointer<Call>(faultAt)());
                }
                else if (Application.platform == RuntimePlatform.WindowsPlayer)
                {
                    strlen = GetProcAddress(LoadLibraryW("ucrtbase.dll"), "strlen");
                    thread = CreateThread(IntPtr.Zero, UIntPtr.Zero, strlen, (IntPtr)8, 0, out id);
                }
                else
                {
                    // Linux (glibc 2.34 and later: dlsym and pthread_create are libc's).
                    strlen = dlsym(IntPtr.Zero, "strlen");
                    int error = pthread_create(out thread, IntPtr.Zero, strlen, (IntPtr)8);
                    if (error != 0) thread = IntPtr.Zero;
                }
                Debug.Log("SimFault: fired (" + mode + "): strlen " + strlen.ToString("x") + ", thread " + id + (thread == IntPtr.Zero ? " FAILED " + Marshal.GetLastWin32Error() : "")
                          + ", frame " + Time.frameCount + ", clock " + clockAtFire + ", paused " + (speed == null || speed.IsPaused));
            }
            if (fired && (frame - Unpause - FireAt) % 60 == 0 && frame > Unpause + FireAt)
            {
                var type = typeof(KCrashReporter);
                object pending = type.GetField("pendingReport", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
                var reporter = Global.Instance != null ? Global.Instance.GetComponent<KCrashReporter>() : null;
                object screen = reporter != null ? type.GetField("errorScreen", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(reporter) : null;
                Debug.Log("SimFault: frame " + Time.frameCount + ", +" + (frame - Unpause - FireAt) + " frames, clock " + GameClock.Instance.GetTime()
                          + " (+" + (GameClock.Instance.GetTime() - clockAtFire) + "), paused " + (speed == null || speed.IsPaused)
                          + ", pendingReport " + (pending != null) + ", reporter " + (reporter != null) + ", errorScreen " + (screen != null && (UnityEngine.Object)screen != null)
                          + (screen is GameObject go && go != null ? " active " + go.activeInHierarchy : "")
                          + ", hasReportedError " + KCrashReporter.hasReportedError);
            }
        }
    }
}
