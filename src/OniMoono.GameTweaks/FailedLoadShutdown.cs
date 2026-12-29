using System;
using HarmonyLib;
using OniMoono.Tweaks;
using UnityEngine.SceneManagement;

namespace OniMoono.GameTweaks
{
    /// Always on (not a Moono Tweaks row), #150: after a save fails to load, or when a colony is
    /// left for the main menu, the sim's memory is freed once the game scene is gone, not while
    /// the colony still updates and draws.
    ///
    /// A save that fails past the sim's start (SaveManager.Load throws: a building of a mod's
    /// element, the mod gone) sets SaveLoader.mustRestartOnFail. SaveLoader.Load's catch then
    /// calls Sim.Shutdown, SaveLoader.OnSpawn calls it again and asks App for the frontend scene.
    /// Sim.Shutdown frees SimDLL's memory (SIM_Shutdown) and sets only Grid.mass to null: Grid's
    /// other pointers (properties, elementIdx, ...) and BackwallManager's stay on the freed
    /// memory. The rest of that frame reads it: the loaded objects spawn (DecorProvider.OnSpawn
    /// through Grid.Transparent), Game.Update steps the sim, App.LateUpdate runs Game.StopBE
    /// (a third Sim.Shutdown) and asks for the frontend, and the LateUpdates after it draw
    /// (World.LateUpdate's GroundRenderer rebuilds every chunk through BackwallManager). The
    /// frontend replaces the game scene at the start of the next frame.
    ///
    /// The original survives the reads because its process heap happens to keep the freed pages
    /// committed. Ours, on the same SimDLL, decommits them and the first read is an access
    /// violation that ends the process. So once a Sim.Shutdown comes from SaveLoader.OnSpawn with
    /// mustRestartOnFail set (the frontend follows), every Sim.Shutdown is skipped, and the game's
    /// Shutdown (SIM_Shutdown, then Grid.mass = null) runs once at SceneManager.sceneUnloaded,
    /// when the game scene's objects are destroyed, before the frontend's load; or at the quit
    /// (Game.IsQuitting). The original calls SIM_Shutdown three times in this flow, and once here
    /// is enough.
    ///
    /// Grid.mass stays on the live sim's array until then, as Grid's other pointers do (#211).
    /// The original's null Grid.mass is no freed page: the objects spawning in that frame read
    /// it through Grid.Mass (Diggable.OnSpawn's GetDigTargetInfo, for a dig errand on a solid
    /// tile) at the cell's offset from address 0, which is past the first 64 KB on any but the
    /// smallest maps. The original ends there with a SIGSEGV, and ours with an
    /// AccessViolationException. With it kept, Grid.IsInitialized reads true for the rest of the
    /// game scene: PropertyTextures.LateUpdate updates its textures from the live sim in that
    /// frame, as in any other.
    ///
    /// Until then the sim must look shut down. Game.Update still steps it in that frame
    /// (UnsafeSim200ms): with no world discovered it sends NewGameFrame with zero active regions,
    /// which the original's shut-down sim ignores after its assert and a live one dereferences
    /// (an access violation in SimDLL). While the shutdown waits, SimMessages.NewGameFrame only
    /// makes its assert, and Sim.HandleMessage returns null as a shut-down sim's does, so
    /// StepTheSim returns null and the game logs "UNEXPECTED!" as in the original. The messages
    /// the spawning and destroyed objects send through SimMessages reach the live sim, as in any
    /// load, and go with it.
    ///
    /// A failure before the sim starts (mustRestartOnFail still false) is left alone: OnSpawn
    /// then starts a new game from the world-gen file, which needs the sim shut down first.
    ///
    /// Leaving a colony for the main menu or another save (LoadScreen.ForceStopGame, then
    /// App.LoadScene) waits the same way (crash #19 of the crash reports). The colony-lost
    /// screen's and the Colony Summary's quit buttons call it from their click, in
    /// EventSystem.Update (execution order -1000), and every critter's
    /// CreatureSimTemperatureTransfer.Update after it in that frame reads
    /// Game.simData.elementChunks, a pointer into the freed sim memory; the LateUpdates read
    /// Grid's. The scene change follows at the start of the next frame.
    ///
    /// At a quit (Game.OnApplicationQuit) the memory goes at once, while the path probe thread
    /// may be mid-flood: the game stops that thread only later, in Game.OnDestroy
    /// (AsyncPathProber.DestroyInstance). A mod's path abilities that read Grid.mass there end
    /// the process (crash #64 of the crash reports). So the thread is stopped first, with the
    /// game's own Manager.Shutdown (it finishes its flood and is joined); the later call finds
    /// it stopped.
    [GameMember(GameUse.Prefix | GameUse.Finalizer, "System.Void SaveLoader::OnSpawn()")]
    [GameMember(GameUse.Prefix | GameUse.Finalizer, "System.Void LoadScreen::ForceStopGame()")]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Void Sim::Shutdown()", "a6beecdc7d28edbe linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "d214128798871df3 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Void SimMessages::NewGameFrame(System.Single,System.Collections.Generic.List`1<Game/SimActiveRegion>)", "eeb957b8b1c87079 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "b49a9bbc73bf2933 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.IntPtr Sim::HandleMessage(SimMessageHashes,System.Int32,System.Byte[])", "3a2c8b26738d3fdc linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "6a76ec5f7ec68212 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Uses, "System.Boolean SaveLoader::mustRestartOnFail")]
    [GameMember(GameUse.Uses, "System.Void AsyncPathProber/Manager::Shutdown()")]
    public static unsafe class FailedLoadShutdown
    {
        public const string Name = "defer-failed-load-shutdown";

        static AccessTools.FieldRef<SaveLoader, bool> mustRestartOnFail;
        static bool inSpawn, inForceStop, pending;

        /// For tests (E2eDriver's state reads): how many Shutdown calls waited for the scene change.
        public static int Deferred;

        public static void Install(Harmony harmony)
        {
            mustRestartOnFail = AccessTools.FieldRefAccess<SaveLoader, bool>("mustRestartOnFail");
            harmony.Patch(AccessTools.Method(typeof(SaveLoader), "OnSpawn"),
                prefix: new HarmonyMethod(typeof(FailedLoadShutdown), nameof(SpawnStarts)),
                finalizer: new HarmonyMethod(typeof(FailedLoadShutdown), nameof(SpawnEnds)));
            harmony.Patch(AccessTools.Method(typeof(LoadScreen), nameof(LoadScreen.ForceStopGame)),
                prefix: new HarmonyMethod(typeof(FailedLoadShutdown), nameof(ForceStopStarts)),
                finalizer: new HarmonyMethod(typeof(FailedLoadShutdown), nameof(ForceStopEnds)));
            harmony.Patch(AccessTools.Method(typeof(Sim), nameof(Sim.Shutdown)),
                prefix: new HarmonyMethod(typeof(FailedLoadShutdown), nameof(BeforeShutdown)) { priority = Priority.First });
            harmony.Patch(AccessTools.Method(typeof(SimMessages), nameof(SimMessages.NewGameFrame)),
                prefix: new HarmonyMethod(typeof(FailedLoadShutdown), nameof(BeforeFrame)) { priority = Priority.First });
            harmony.Patch(AccessTools.Method(typeof(Sim), nameof(Sim.HandleMessage)),
                prefix: new HarmonyMethod(typeof(FailedLoadShutdown), nameof(BeforeMessage)) { priority = Priority.First });
        }

        static void SpawnStarts() => inSpawn = true;

        static void SpawnEnds() => inSpawn = false;

        static void ForceStopStarts() => inForceStop = true;

        static void ForceStopEnds() => inForceStop = false;

        /// False skips the game's Shutdown: from a failed load whose frontend follows or from
        /// ForceStopGame, and every call after it until the game scene is gone. Grid.mass stays
        /// on the live sim's array until then (#211).
        static bool BeforeShutdown()
        {
            if (Game.IsQuitting()) AsyncPathProber.Instance?.Shutdown();
            if (!pending)
            {
                var loader = SaveLoader.Instance;
                bool failedLoad = inSpawn && loader != null && mustRestartOnFail(loader);
                if (!failedLoad && !inForceStop) return true;
                pending = true;
                SceneManager.sceneUnloaded += SceneUnloaded;
            }
            else if (Game.IsQuitting())
            {
                Finish();
                return true;
            }
            Deferred++;
            return false;
        }

        /// The game scene's objects are destroyed: the sim's memory goes.
        static void SceneUnloaded(Scene scene)
        {
            if (!pending) return;
            Finish();
            Sim.Shutdown();
        }

        static void Finish()
        {
            pending = false;
            SceneManager.sceneUnloaded -= SceneUnloaded;
        }

        /// While the shutdown waits, no frame: only the method's assert.
        static bool BeforeFrame(System.Collections.Generic.List<Game.SimActiveRegion> activeRegions)
        {
            if (!pending) return true;
            global::Debug.Assert(activeRegions.Count > 0, "NewGameFrame cannot be called with zero activeRegions");
            return false;
        }

        /// While the shutdown waits, null, as from a shut-down sim.
        static bool BeforeMessage(ref IntPtr __result)
        {
            if (!pending) return true;
            __result = IntPtr.Zero;
            return false;
        }
    }
}
