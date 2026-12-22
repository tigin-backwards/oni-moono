using System;
using System.Reflection;
using HarmonyLib;
using OniMoono.Tweaks;

namespace OniMoono.GameTweaks
{
    /// Always on (not a Moono Tweaks row), #219: a sound device FMOD can't open no longer keeps
    /// the game at the Klei logo. The game starts, without sound if need be, says so in
    /// Player.log, and tells the player on the main menu when it has no sound.
    ///
    /// In the original, a failed FMOD start throws SystemNotInitializedException out of
    /// FMODUnity's RuntimeManager.Initialize, and the RuntimeManager keeps that exception and
    /// throws it at every later use. KFMOD.Initialize catches the first, but its
    /// CollectSoundDescriptions uses the RuntimeManager again outside the catch, so
    /// LaunchInitializer.Update throws every frame before it disables itself: the logo stays,
    /// with no error screen (the issue's log: 3,047 frames of it). Initialize retries a failed
    /// Studio::System::initialize once with FMOD's NOSOUND output, but not a failed
    /// Studio::System::create. On Windows, create fails with ERR_OUTPUT_INIT, whatever the output
    /// type, when Windows refuses FMOD the device-change notices it registers for at its first
    /// create (OniMoono.Host.GameTweaks.FmodDeviceNotices): the issue's log, and Moono's Windows
    /// sandbox without lpacMedia and lpacServicesManagement.
    ///
    /// Here, on Windows, a prefix on RuntimeManager.Initialize has the host make the notices
    /// optional before FMOD's first create when Windows refuses them to this process (the
    /// host's DeviceNotices: FMOD then starts as it does without Windows' audio service, with
    /// sound when its WASAPI output opens). A finalizer takes an output error that still comes
    /// (ERR_OUTPUT_*, FMOD's failures to open or drive the device), logs it with where it came
    /// from, and runs Initialize again with the platform's output type answered as NOSOUND (a
    /// postfix on Platform.GetOutputType), so Studio and its banks load without a device. When
    /// that start succeeds the exception is dropped and the game goes on; otherwise the last
    /// exception goes on as before. Any other error, and a start that succeeds the first time,
    /// is left as it is. FMOD's own create and initialize failures are logged (FMODUnity logs
    /// none: the game's LoggingLevel is NONE), as is FMODUnity's own retry with no sound output
    /// (Initialize's result tells it; silent in the original, and left so), and the host's
    /// "sound device:" line (OniMoono.Host.SoundDevice) says what Windows gave the game. When
    /// this fallback started FMOD with no sound output, the game's confirm dialog says so once
    /// the main menu spawns (MainMenu.OnSpawn), once a session; its text is Moono's
    /// translations', as the failed-load dialog's.
    [GameMember(GameUse.Prefix | GameUse.Finalizer, "FMOD.RESULT FMODUnity.RuntimeManager::Initialize()")]
    [GameMember(GameUse.Postfix, "FMOD.OUTPUTTYPE FMODUnity.Platform::GetOutputType()")]
    [GameMember(GameUse.Postfix, "System.Void MainMenu::OnSpawn()")]
    [GameMember(GameUse.Postfix, "FMOD.RESULT FMOD.Studio.System::create(FMOD.Studio.System&)")]
    [GameMember(GameUse.Postfix, "FMOD.RESULT FMOD.Studio.System::initialize(System.Int32,FMOD.Studio.INITFLAGS,FMOD.INITFLAGS,System.IntPtr)")]
    public static class SoundFallback
    {
        public const string Name = "sound-fallback";

        /// Set by the host on Windows (OniMoono.Host.GameTweaks.FmodDeviceNotices.Prepare): before
        /// FMOD's first create, makes Windows' device-change notices optional for FMOD when Windows
        /// refuses them; what it did, or null.
        public static Func<string> DeviceNotices;
        static bool prepared;

        static MethodInfo initialize;
        /// Set once an output error made the game start with no sound output.
        static bool noSound, retrying, toTell;

        /// For tests (E2eDriver's state reads): the fallback's starts without sound, and the dialogs shown.
        public static int Fallbacks, Shown;

        public static void Install(Harmony harmony)
        {
            initialize = AccessTools.DeclaredMethod(typeof(FMODUnity.RuntimeManager), "Initialize", Type.EmptyTypes)
                ?? throw new MissingMethodException("FMODUnity.RuntimeManager", "Initialize");
            var outputType = AccessTools.DeclaredMethod(typeof(FMODUnity.Platform), "GetOutputType", Type.EmptyTypes)
                ?? throw new MissingMethodException("FMODUnity.Platform", "GetOutputType");
            harmony.Patch(initialize, prefix: new HarmonyMethod(typeof(SoundFallback), nameof(Initializing)),
                finalizer: new HarmonyMethod(typeof(SoundFallback), nameof(Initialized)));
            harmony.Patch(outputType, postfix: new HarmonyMethod(typeof(SoundFallback), nameof(OutputType)));
            // FMODUnity's own log of a failed initialize is off in the game's settings (LoggingLevel NONE).
            harmony.Patch(AccessTools.DeclaredMethod(typeof(FMOD.Studio.System), nameof(FMOD.Studio.System.create), new[] { typeof(FMOD.Studio.System).MakeByRefType() }),
                postfix: new HarmonyMethod(typeof(SoundFallback), nameof(Created)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(FMOD.Studio.System), nameof(FMOD.Studio.System.initialize)),
                postfix: new HarmonyMethod(typeof(SoundFallback), nameof(StudioInitialized)));
            harmony.Patch(AccessTools.Method(typeof(MainMenu), "OnSpawn"),
                postfix: new HarmonyMethod(typeof(SoundFallback), nameof(MenuSpawned)));
        }

        static bool OutputError(FMOD.RESULT result) => result == FMOD.RESULT.ERR_OUTPUT_INIT || result == FMOD.RESULT.ERR_OUTPUT_ALLOCATED
            || result == FMOD.RESULT.ERR_OUTPUT_CREATEBUFFER || result == FMOD.RESULT.ERR_OUTPUT_DRIVERCALL || result == FMOD.RESULT.ERR_OUTPUT_FORMAT;

        /// The Studio system the last create made, for the output line once it initializes.
        static FMOD.Studio.System studio;

        /// Studio::System::create: a failure, logged; the system kept.
        static void Created(FMOD.RESULT __result, FMOD.Studio.System __0)
        {
            if (__result != FMOD.RESULT.OK) global::Debug.Log($"[Moono] sound: FMOD Studio::System::create returned {__result}");
            else studio = __0;
        }

        /// Studio::System::initialize: a failure, logged; else what FMOD plays through (#227: a
        /// start with no output device is silent without an error), from FMOD's own answers.
        static void StudioInitialized(FMOD.RESULT __result)
        {
            if (__result != FMOD.RESULT.OK)
            {
                global::Debug.Log($"[Moono] sound: FMOD Studio::System::initialize returned {__result}");
                return;
            }
            try { global::Debug.Log("[Moono] sound: FMOD plays through " + Output()); }
            catch (Exception e) { global::Debug.Log($"[Moono] sound: FMOD's output unknown: {e.GetType().Name}: {e.Message}"); }
        }

        /// "WASAPI, driver 0 of 4: 'Speakers (Realtek(R) Audio)', 48000 Hz, 2 channel(s)".
        static string Output()
        {
            var r = studio.getCoreSystem(out FMOD.System core);
            if (r != FMOD.RESULT.OK) return $"(its core system unknown: {r})";
            string output = core.getOutput(out FMOD.OUTPUTTYPE type) == FMOD.RESULT.OK ? type.ToString() : "an unknown output";
            r = core.getNumDrivers(out int count);
            if (r != FMOD.RESULT.OK) return $"{output}, its drivers unknown ({r})";
            if (count == 0) return $"{output}, with no driver (silent)";
            r = core.getDriver(out int driver);
            if (r != FMOD.RESULT.OK) return $"{output}, {count} driver(s), the one in use unknown ({r})";
            r = core.getDriverInfo(driver, out string name, 256, out _, out int rate, out _, out int channels);
            return r != FMOD.RESULT.OK
                ? $"{output}, driver {driver} of {count} ({r} for its details)"
                : $"{output}, driver {driver} of {count}: '{name}', {rate} Hz, {channels} channel(s)";
        }

        static void OutputType(ref FMOD.OUTPUTTYPE __result)
        {
            if (noSound) __result = FMOD.OUTPUTTYPE.NOSOUND;
        }

        static void Initializing()
        {
            if (prepared || DeviceNotices == null) return;
            prepared = true;
            try
            {
                if (DeviceNotices() is { } done) global::Debug.LogWarning("[Moono] sound: " + done);
            }
            catch (Exception e)
            {
                global::Debug.LogWarning($"[Moono] sound: the device-change notices check failed: {e.GetType().Name}: {e.Message}");
            }
        }

        static Exception Initialized(Exception __exception, FMODUnity.RuntimeManager __instance, ref FMOD.RESULT __result)
        {
            if (retrying) return __exception;
            var failure = __exception;
            if (failure is FMODUnity.SystemNotInitializedException e && OutputError(e.Result) && !noSound)
            {
                global::Debug.LogWarning($"[Moono] sound: FMOD didn't start ({e.Result} in {e.Location}); starting it again with no sound output");
                noSound = true;
                failure = Retry(__instance, ref __result);
            }
            if (failure != null)
            {
                if (failure != __exception) global::Debug.LogWarning($"[Moono] sound: FMOD didn't start ({failure.Message}); the game can't go on");
                return failure;
            }
            if (noSound)
            {
                Fallbacks++;
                toTell = true;
                global::Debug.LogWarning("[Moono] sound: FMOD started with no sound output; the game plays without sound");
            }
            // Initialize returns its first error when its own retry with no sound output started
            // FMOD: silent in the original (as in Linux test runs, whose ALSA output can't open),
            // and only logged here.
            else if (OutputError(__result)) global::Debug.Log($"[Moono] sound: FMOD started with no sound output (FMODUnity's own retry, after {__result})");
            return null;
        }

        /// RuntimeManager.Initialize again: null, or what it threw.
        static Exception Retry(FMODUnity.RuntimeManager manager, ref FMOD.RESULT result)
        {
            retrying = true;
            try
            {
                result = (FMOD.RESULT)initialize.Invoke(manager, null);
                return null;
            }
            catch (TargetInvocationException t) when (t.InnerException != null)
            {
                return t.InnerException;
            }
            finally
            {
                retrying = false;
            }
        }

        static void MenuSpawned(MainMenu __instance)
        {
            if (!toTell) return;
            toTell = false;
            string title, body;
            try
            {
                // MoonoTweaksMenu puts Moono's strings in the game's language into the game's table
                // as the menu loads (MainMenu.OnPrefabInit); English when the menu is off.
                static string Ui(string name, string english) =>
                    Strings.TryGet("STRINGS.MOONO.TWEAKS.UI." + name, out var entry) && !string.IsNullOrEmpty(entry.String) ? entry.String : english;
                title = Ui("SOUND_OFF_TITLE", "NO SOUND");
                body = Ui("SOUND_OFF_BODY", "The game couldn't open your sound device, so it plays without sound.\n\nIf you play in Moono's sandbox, starting the game without it may bring the sound back. Please report this on Moono's GitHub page with your Player.log.");
            }
            catch (Exception e)
            {
                global::Debug.LogWarning("[Moono] sound: no dialog, the text could not be made: " + e.Message);
                return;
            }
            var canvas = Global.Instance != null && Global.Instance.globalCanvas != null ? Global.Instance.globalCanvas : __instance.gameObject;
            var dialog = (ConfirmDialogScreen)KScreenManager.Instance.StartScreen(ScreenPrefabs.Instance.ConfirmDialogScreen.gameObject, canvas);
            dialog.gameObject.name = "MoonoSoundOffDialog";
            dialog.PopupConfirmDialog(body, null, null, title_text: title);
            Shown++;
        }
    }
}
