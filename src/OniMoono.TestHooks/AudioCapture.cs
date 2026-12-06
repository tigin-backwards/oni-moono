using System;
using System.IO;
using HarmonyLib;
using OniMoono.Engine;

namespace OniMoono.Host
{
    /// TEST INFRASTRUCTURE (`--audio-wav DIR`), not part of the product: the game's audio goes to
    /// a file instead of the sound device, so test runs never play on the user's speakers (on
    /// Linux scripts/audio-sink does this with a private ALSA device). FMODUnity takes the output
    /// type from its platform settings (`FMODUnity.Platform.GetOutputType`); this answers FMOD's
    /// real-time WAV writer, which mixes at the device rate into DIR/fmodoutput.wav: the file is
    /// the writer's extradriverdata (FMOD.Studio.System.initialize's, which FMODUnity's
    /// RuntimeManager passes as IntPtr.Zero, the writer's fmodoutput.wav in the working
    /// directory). The working directory stays the game's, as without the hook.
    internal static class AudioCapture
    {
        static IntPtr file;

        public static void Install(string dir)
        {
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "fmodoutput.wav");
            // FMOD keeps the name for the system's life: allocated once, never freed.
            file = System.Runtime.InteropServices.Marshal.StringToHGlobalAnsi(path);
            var getOutputType = AccessTools.Method("FMODUnity.Platform:GetOutputType")
                ?? throw new MissingMethodException("FMODUnity.Platform", "GetOutputType");
            var initialize = AccessTools.Method("FMOD.Studio.System:initialize")
                ?? throw new MissingMethodException("FMOD.Studio.System", "initialize");
            var harmony = new Harmony("OniMoono.Host.AudioCapture");
            harmony.Patch(getOutputType, prefix: new HarmonyMethod(typeof(AudioCapture), nameof(Prefix)));
            harmony.Patch(initialize, prefix: new HarmonyMethod(typeof(AudioCapture), nameof(InitializePrefix)));
            EngineLog.Engine($"audio to {path}");
        }

        static void InitializePrefix(ref IntPtr extradriverdata)
        {
            if (extradriverdata == IntPtr.Zero) extradriverdata = file;
        }

        static bool Prefix(ref FMOD.OUTPUTTYPE __result)
        {
            __result = FMOD.OUTPUTTYPE.WAVWRITER;
            return false;
        }
    }
}
