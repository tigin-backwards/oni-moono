#nullable disable
using System;

namespace OniMoono.GameTweaks
{
    /// The engine's thread classes (OniMoono.Engine.ThreadQos: macOS QoS, nothing elsewhere) for
    /// the threads the tweaks start. This assembly has no reference to the engine's, so it binds
    /// by name; the unit tests compile the direct call in.
    internal static class HostThreadQos
    {
        /// OniMoono.Engine.ThreadRole's values.
        public const int FrameHelper = 1, Loading = 2;

#if NET
        public static void Enter(int role, string name = null) => OniMoono.Engine.ThreadQos.EnterRole(role, name);
#else
        static Action<int, string> enter;
        static volatile bool bound;

        /// The calling thread's class for `role` (`name` for the log, else the thread's own).
        public static void Enter(int role, string name = null)
        {
            if (!bound) Bind();
            enter?.Invoke(role, name);
        }

        static void Bind()
        {
            try
            {
                if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX)
                    && Type.GetType("OniMoono.Engine.ThreadQos, OniMoono.UnityEngine", false)?.GetMethod("EnterRole") is { } method)
                    enter = (Action<int, string>)Delegate.CreateDelegate(typeof(Action<int, string>), method);
            }
            catch (Exception) { enter = null; }
            bound = true;
        }
#endif
    }
}
