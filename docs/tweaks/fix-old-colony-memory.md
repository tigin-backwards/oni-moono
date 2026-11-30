# The old colony memory fix

`fix-old-colony-memory` fixes a bug in the game's code (issue #146): each load of a save kept the
colony that was open before it in memory, in the original game as in Moono. It is on by default,
in the Bug fixes group and left out of `exact`.

- **The bug.** A session that loads a save several times, from a colony or from the main menu,
  grows by a colony each time. Four loads of a mid-game colony in a row, the managed heap after a
  full collection: +1,972, +1,683, +1,558 and +1,943 MB in the original game, +498, +540, +427
  and +513 MB in Moono (its collector keeps less). Every object of each old colony stays
  referenced: about 280,000 destroyed objects a load.
- **Why.** The game tears a colony down in `Game.DestroyInstances`, which resets its static
  managers. The scene's objects skip their own clean-up while a scene loads
  (`KMonoBehaviour.OnDestroy` calls `OnLoadLevel`, not `OnCleanUp`), so whatever a static keeps
  of them stays. `TemperatureOverlayInfraredVisualizerBase` keeps the visualizers in sight, the
  tinted ones and those being cleared in three static sets that `DestroyInstances` does not reset;
  every building, Duplicant and item has a visualizer, and each reaches the rest of its colony.
  `LeakProbeTestMod`'s holder census (tests/e2e/leak/) finds the same holders in both players.
- **The fix.** After `DestroyInstances`, the tweak empties the three sets. The new colony's
  visualizers add themselves as they spawn, as on the first load of a session, and the
  temperature overlay draws them as before.
- **What is left.** With the tweak the same four loads add +530, +359, +21 and +7 MB: about one
  colony (some 155,000 destroyed objects) stays referenced through smaller holders the original
  has too (prefab objects' cached KObjects, the disease containers, event subscriptions), and each
  load replaces it rather than adding to it.
- **Checks.** [`tests/e2e/fix-old-colony-memory.yaml`](../../tests/e2e/fix-old-colony-memory.yaml)
  loads the colony again and compares the temperature overlay with the original's;
  [`tests/e2e/leak/leak-reloads.yaml`](../../tests/e2e/leak/leak-reloads.yaml) measures the
  memory (`scripts/leak-report.py`).
