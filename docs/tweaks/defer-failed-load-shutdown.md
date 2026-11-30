# The sim after a save fails to load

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
after it only set `Grid.mass` to null. The sim's memory is freed once, when the game scene's
objects are destroyed (`SceneManager.sceneUnloaded`), before the main menu loads, or at the quit.

Until then the sim behaves as a shut-down one. A frame sent to it is dropped after the game's
assert, and its messages get no answer, so the game logs the same "UNEXPECTED!" as in the
original. A live sim would crash on that frame, which has no active regions. The objects'
messages through `SimMessages` reach the live sim, as in any load, and go with it.

A failure before the sim starts is left alone, as the game then starts a new sim from the
world-gen file.
