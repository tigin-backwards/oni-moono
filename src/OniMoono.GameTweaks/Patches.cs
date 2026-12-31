using HarmonyLib;

namespace OniMoono.GameTweaks
{
    /// The host's entry point (OniMoono.Host.GameTweaks): installs a tweak of this assembly by name.
    public static class Patches
    {
        public static bool Install(Harmony harmony, string name)
        {
            switch (name)
            {
                case OffscreenConveyors.Name: OffscreenConveyors.Install(harmony); return true;
                case FastSaveTypeChecks.Name: FastSaveTypeChecks.Install(harmony); return true;
                case FastAnimCleanup.Name: FastAnimCleanup.Install(harmony); return true;
                case CullAnimBatches.Name: CullAnimBatches.Install(harmony); return true;
                case FastSublimation.Name: FastSublimation.Install(harmony); return true;
                case FastAnimEvents.Name: FastAnimEvents.Install(harmony); return true;
                case FastSymbolOverrides.Name: FastSymbolOverrides.Install(harmony); return true;
                case FastJobs.Name: FastJobs.Install(harmony); return true;
                case FastOffsetTables.Name: FastOffsetTables.Install(harmony); return true;
                case InstantReachability.Name: InstantReachability.Install(harmony); return true;
                case OffWorldFallers.Name: OffWorldFallers.Install(harmony); return true;
                case FastPartitionerCleanup.Name: FastPartitionerCleanup.Install(harmony); return true;
                case FastPartitionerEvents.Name: FastPartitionerEvents.Install(harmony); return true;
                case FastFoodSearch.Name: FastFoodSearch.Install(harmony); return true;
                case FastConduitSorts.Name: FastConduitSorts.Install(harmony); return true;
                case FastAnimBatches.Name: FastAnimBatches.Install(harmony); return true;
                case FastConveyorPaths.Name: FastConveyorPaths.Install(harmony); return true;
                case BrainRate.Name: BrainRate.Install(harmony); return true;
                case MoreCritterTurns.Name: MoreCritterTurns.Install(harmony); return true;
                case CritterNeedsFirst.Name: CritterNeedsFirst.Install(harmony); return true;
                case PausedSim.Name: PausedSim.Install(harmony); return true;
                case SimStepPace.Name: SimStepPace.Install(harmony); return true;
                case LowFpsTiming.Name: LowFpsTiming.Install(harmony); return true;
                case ProbeRepair.Name: ProbeRepair.Install(harmony); return true;
                case FastLoadScreen.Name: FastLoadScreen.Install(harmony); return true;
                case FixLoadScreenClicks.Name: FixLoadScreenClicks.Install(harmony); return true;
                case FastSmiLookups.Name: FastSmiLookups.Install(harmony); return true;
                case FastSaveRoots.Name: FastSaveRoots.Install(harmony); return true;
                case TrimAnimLists.Name: TrimAnimLists.Install(harmony); return true;
                case OneShotPiles.Name: OneShotPiles.Install(harmony); return true;
                case FetchByCell.Name: FetchByCell.Install(harmony); return true;
                case TimelapseSnapshots.Name: TimelapseSnapshots.Install(harmony); return true;
                case SharedDuplicates.Name: SharedDuplicates.Install(harmony); return true;
                case CompactReports.Name: CompactReports.Install(harmony); return true;
                case FastPipeRebuilds.Name: FastPipeRebuilds.Install(harmony); return true;
                case CompactReportDays.Name: CompactReportDays.Install(harmony); return true;
                case OwnWorkshopItem.Name: OwnWorkshopItem.Install(harmony); return true;
                case VerifiedModUpdates.Name: VerifiedModUpdates.Install(harmony); return true;
                case LoadSaveAtStart.Name: LoadSaveAtStart.Install(harmony); return true;
                case GameDataFolder.Name: GameDataFolder.Install(harmony); return true;
                case TimelapseWrites.Name: TimelapseWrites.Install(harmony); return true;
                case TableScrollJumps.Name: TableScrollJumps.Install(harmony); return true;
                case PartitionerSlotQuarantine.Name: PartitionerSlotQuarantine.Install(harmony); return true;
                case SimDataCheck.Name: SimDataCheck.Install(harmony); return true;
                case FailedLoadShutdown.Name: FailedLoadShutdown.Install(harmony); return true;
                case SceneChangeGc.Name: SceneChangeGc.Install(harmony); return true;
                case LoadPump.Name: LoadPump.Install(harmony); return true;
                case FailedLoadDialog.Name: FailedLoadDialog.Install(harmony); return true;
                case SoundFallback.Name: SoundFallback.Install(harmony); return true;
                case LazyTableRefresh.Name: LazyTableRefresh.Install(harmony); return true;
                case FastOverlayRemovals.Name: FastOverlayRemovals.Install(harmony); return true;
                case FastCrowdingChecks.Name: FastCrowdingChecks.Install(harmony); return true;
                case FastClosestItems.Name: FastClosestItems.Install(harmony); return true;
                case FastErrandsTab.Name: FastErrandsTab.Install(harmony); return true;
                case FastArmBatches.Name: FastArmBatches.Install(harmony); return true;
                case FastTableRows.Name: FastTableRows.Install(harmony); return true;
                case DirectRailBridges.Name: DirectRailBridges.Install(harmony); return true;
                case FastAnimFrames.Name: FastAnimFrames.Install(harmony); return true;
                case FastConveyorSteps.Name: FastConveyorSteps.Install(harmony); return true;
                case OldColonyRelease.Name: OldColonyRelease.Install(harmony); return true;
                case DestroyedItemRelease.Name: DestroyedItemRelease.Install(harmony); return true;
                case BaggedCritterCrash.Name: BaggedCritterCrash.Install(harmony); return true;
                case SweepyDockCrash.Name: SweepyDockCrash.Install(harmony); return true;
                case SavedTwiceCrash.Name: SavedTwiceCrash.Install(harmony); return true;
                case DuplicantAtlases.Name: DuplicantAtlases.Install(harmony); return true;
                case CrashBlame.Name: CrashBlame.Install(harmony); return true;
                case KeepModsAfterCrash.Name: KeepModsAfterCrash.Install(harmony); return true;
                case NoModSafeMode.Name: NoModSafeMode.Install(harmony); return true;
                default: return false;
            }
        }
    }
}
