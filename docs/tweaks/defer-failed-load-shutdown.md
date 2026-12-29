# The sim after a failed load or a quit to the menu

A save can fail to load after the simulation has started, for example a building made of a
mod's element when the mod is gone. The game then shuts the sim down (`Sim.Shutdown`, in
`SaveLoader.Load` and again in `SaveLoader.OnSpawn`) and asks for the main menu, which replaces
the game scene at the start of the next frame. The rest of that frame still uses the colony:

- The objects loaded before the failure spawn and read the cell arrays
  (`DecorProvider.OnSpawn` through `Grid.Transparent`).
- `Game.Update` steps the sim. With no world discovered, it logs two asserts and
  "UNEXPECTED!".
- `App.LateUpdate` runs `Game.StopBE`, which destroys the loaded objects and shuts the sim down
  a third time.
- The LateUpdates after it draw the world. `GroundRenderer` rebuilds every chunk through
  `BackwallManager`.

`Sim.Shutdown` frees the sim's memory and sets only `Grid.mass` to null, so all of these read
freed memory. On Windows the original survives: its process heap happens to keep the freed
pages committed, and the reads get the old values. It logs the load errors and goes back to the
main menu, where it closes ([failed-load-dialog](failed-load-dialog.md) keeps ours open). Ours
decommits them, on the same SimDLL, and the first read was an access violation that ended the
process (#150).

`defer-failed-load-shutdown` is always on, whatever tweaks are chosen, and has no row in Moono
Tweaks. When a shutdown comes from `SaveLoader.OnSpawn` after the sim started (the game's
`mustRestartOnFail`, after which the main menu always follows), that one and every shutdown
after it are skipped. The sim's memory is freed once, when the game scene's objects are destroyed
(`SceneManager.sceneUnloaded`), before the main menu loads, or at the quit.

`Grid.mass` stays on the sim's array until then, like Grid's other pointers (#211). The game's
null `Grid.mass` crashes the original too: a dig errand loaded before the failure reads the
mass of its cell through it as it spawns (`Diggable.OnSpawn`), an address far past the first
page on all but the smallest maps, and the original ends there with a segmentation fault. With
the array kept, `Grid.IsInitialized` stays true for the rest of the game scene, so
`PropertyTextures` updates its textures from the live sim in that frame as in any other.

Until then the sim behaves as a shut-down one. A frame sent to it is dropped after the game's
assert, and its messages get no answer, so the game logs the same "UNEXPECTED!" as in the
original. A live sim would crash on that frame, which has no active regions. The objects'
messages through `SimMessages` reach the live sim, as in any load, and go with it.

A failure before the sim starts is left alone, as the game then starts a new sim from the
world-gen file.

## Leaving a colony

Leaving a colony for the main menu or another save goes through `LoadScreen.ForceStopGame`,
which shuts the sim down, and then asks for the next scene. The colony-lost screen's quit button
and the Colony Summary's call it straight from the click, in `EventSystem.Update`, which runs
before the game's scripts (execution order -1000). The rest of that frame still runs the colony:
every critter's `CreatureSimTemperatureTransfer.Update` reads `Game.simData.elementChunks`, a
pointer into the freed sim memory, and the LateUpdates read Grid's. The original survives these
reads for the same reason as above. Ours ended with an access violation in
`CreatureSimTemperatureTransfer.Update` after a lost colony's quit to the main menu (crash
report #19). A shutdown from `ForceStopGame`, and every one after it, waits for the game scene's
unload in the same way.

## Quitting the game

At a quit, `Game.OnApplicationQuit` frees the sim's memory at once, but the game stops its path
probe thread (`AsyncPathProber`) only later, in `Game.OnDestroy`. A flood under way then goes on
over the freed memory. A robot mod's path abilities read `Grid.mass` for each cell there, and
quitting ended with an access violation (crash report #64). The thread is now stopped before the
memory goes, with the game's own `Manager.Shutdown`: it finishes its flood and ends. The game's
later call finds it already stopped.
