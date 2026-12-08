# Loading the launcher's save at start

`load-save-at-start` has no row in Moono Tweaks. It is part of the launcher's Continue and Load
([LAUNCHER.md](../LAUNCHER.md#continue-and-load)) and installs only for a start with
`--load-save PATH`, which the launcher adds when the player presses Continue or picks a colony in
Load. Otherwise it isn't installed and the game runs its own code.

## What the original does

On its first spawn the main menu resumes a save by itself when KPlayerPrefs has the key
`AutoResumeSaveFile` (`MainMenu.OnSpawn`, then `ResumeGame`): it takes the path, deletes the key
and loads the save as the Resume button does (`SaveLoader.SetActiveSaveFilePath`, then
`LoadingOverlay.Load(SaveLoader.LoadScene)`). The Load screen sets the key itself for its
restart-then-load. `KPlayerPrefs.SetString` writes `kplayerprefs.yaml` at once; `DeleteKey`
writes nothing, so the deleted key stays in the file until the next write.

## What Moono changes

A prefix on `MainMenu.OnSpawn`, once per start, puts the launcher's path under that key in
memory only (`KPlayerPrefs.instance.strings`), and the game resumes it its own way. A postfix
takes the key out again, if still there, and writes `kplayerprefs.yaml`. So a start that fails
before the main menu, or crashes during the load, leaves no key behind to load that save on a
later start.

- A save that isn't there any more: the key isn't set, and the main menu shows.
- A save the game can't load: the launcher doesn't offer it (its Resume checks: a newer game's
  save, DLC that isn't on, a base-game colony with Spaced Out on). One that fails anyway ends as
  the game's own failed load does.
- A later trip to the main menu stays there.

## Checks

- `tests/e2e/launcher-continue.yaml` and `launcher-load.yaml`: Continue and Load land in the
  expected colony, with no key left in `kplayerprefs.yaml`.
- `scripts/sandbox-check-linux.sh loadsave`: the sandboxed game gets `--load-save` and loads it.
