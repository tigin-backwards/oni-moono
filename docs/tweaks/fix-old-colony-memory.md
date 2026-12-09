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
  of them stays. Two statics are left out of that reset:
  - `TemperatureOverlayInfraredVisualizerBase` keeps the visualizers in sight, the tinted ones and
    those being cleared in three static sets. Every building, Duplicant and item has a
    visualizer, and each reaches the rest of its colony.
  - `Game.SpawnFXParams.Pool` keeps the effect requests it got back with their last fields set:
    the Game's pool of that effect's objects, whose factory holds the Game, and with it the
    colony. It held the colony before the last load, about 155,000 destroyed objects, replaced
    at each load.

  `LeakProbeTestMod`'s holder census (tests/e2e/leak/) finds the same infrared holders in both
  players; the effect pool's chain is longer than its walk and showed in a heap dump.
- **The fix.** After `DestroyInstances`, the tweak empties the three sets and the effect request
  pool. The new colony's visualizers add themselves as they spawn, as on the first load of a
  session, and the temperature overlay draws them as before; the next effect makes a new request,
  as the pool does when it is empty.
- **U60 766087.** Klei's fix for "a memory leak relating to the Temperature Overlay" moves the
  visualizers' clean-up to `OnForcedCleanUp`, which runs during a scene load too, so each
  visualizer leaves the visible and tinted sets itself as its object is destroyed. That covers
  the first static: after a reload the original's sets hold the new colony only, as ours do
  (10,342 visible and 21,983 tinted against ours' 10,337 and 21,984, `fix-old-colony-memory.yaml`
  on Linux). The tweak's clear runs before the old colony's objects are destroyed, so on 766087
  it only does early what their clean-up does next. The effect request pool is unchanged (`Game`
  changed only in its build number), so the tweak stays for it. U60 766861 changes neither
  `Game` (its build number again) nor `KMonoBehaviour`, `Game.SpawnFXParams` or the infrared
  visualizers.
- **After.** With the tweak the same four loads add +423, +26, +26 and +11 MB, the first load's
  being one-time caches (the Load screen's previews, textures the new colony makes). About 3,500
  destroyed objects stay referenced, as before the first load. Loads through the Load screen
  (pause menu, colony, save) measure the same as OniMcp's: +559, +439 and +524 MB without the
  tweak (the original: +1,984, +1,894, +1,586 MB), +394, +23 and +26 MB with it.
- **Checks.** [`tests/e2e/fix-old-colony-memory.yaml`](../../tests/e2e/fix-old-colony-memory.yaml)
  loads the colony again and compares the temperature overlay with the original's;
  [`tests/e2e/leak/leak-reloads.yaml`](../../tests/e2e/leak/leak-reloads.yaml) measures the
  memory (`scripts/leak-report.py`), and
  [`tests/e2e/leak/leak-ui-reloads.yaml`](../../tests/e2e/leak/leak-ui-reloads.yaml) loads through
  the Load screen.
