# The main menu after a save fails to load

A save can fail to load after the simulation has started, for example when a mod it was played
with is not enabled. The original then closes the game right after the main menu loads, with
no explanation:

- The load's first error (an object whose mod is gone, which the game cannot read) reaches
  `KCrashReporter.HandleLog`, which opens the error screen (`ReportErrorDialog`) in the game
  scene.
- `SaveLoader.OnSpawn` asks for the main menu in the same frame.
- The scene change destroys the error screen, and its `OnDestroy` quits the game
  (`KCrashReporter.terminateOnError`).

`failed-load-dialog` is always on, whatever tweaks are chosen, and has no row in Moono Tweaks.
The game stays on the main menu and shows a dialog:

- While `SaveLoader.OnSpawn` runs, the Error and Exception logs `HandleLog` would act on are held
  back. Player.log has them as before: Unity writes a log line before it calls `HandleLog`.
- When the save loads, or a failure starts a new game from the world-gen file, the held logs go
  through `HandleLog` in the same frame. The error screen opens as in the original.
- When the load fails and the main menu follows (`mustRestartOnFail`), the held logs are
  dropped, and so is every Error and Exception until the next scene has loaded. No error screen
  is made, not even for a frame, and nothing quits the game. `KCrashReporter.hasCrash` stays
  false, so the main menu behaves as before the load.
- The main menu then shows the game's confirm dialog, made as `KMod.Manager.Dialog` makes it,
  above the game's own dialogs about the save's mods (MOD DIFFERENCES, and the list of the
  save's mods that are not installed). It says "COULDN'T LOAD THE SAVE", and "It uses things
  from mods that aren't enabled:" with the prefab IDs from `SaveManager.Load`'s "Could not find
  prefab 'X'" warnings, the first eight and then "and N more". The intro is centered; the list
  under it is left-aligned as one block in the middle of the dialog. An ID over 36 characters
  loses its middle to an ellipsis, so it does not wrap; Player.log has it whole. OK closes it.

The IDs are shown as the save has them (`InsulationCompositionTile`): their names were the
missing mod's strings. A load can also fail on a building made of a missing mod's element,
whose name the log does not give. With no missing prefab, the dialog says "It may use things
from mods that aren't enabled." The text is translated as Moono Tweaks is, and English when the
Moono Tweaks menu is off.

The original's quit also ended the broken load's state. Here the game scene is unloaded as for
any trip to the main menu, and [defer-failed-load-shutdown](defer-failed-load-shutdown.md) frees
the sim then. The game's error latches are set back to their values before the load once the
main menu's scene has loaded:

- `StateMachine.Instance.error`. The broken colony's objects throw in their state machines in
  that frame, and the latch then stops every state machine until the game restarts. The next
  colony's Duplicants would start without their monitors and fill the log with errors.
- `JobManager.errorOccured`, the same latch for the game's worker jobs.
- `RestartWarning.ShouldWarn`, the main menu's "restart recommended" note.

The next load then starts as from a fresh main menu.

For layout checks, `ONI_TEST_FAILED_LOAD_IDS=A,B,...` adds IDs at the start of the list, as if the
save named them first.
