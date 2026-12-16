# The launcher's game data folder

`game-data-folder` has no row in Moono Tweaks. It is part of the launcher's Game data folder
([LAUNCHER.md](../LAUNCHER.md#the-game-data-folder), #210) and installs only while a folder other
than the game's default is active. Otherwise it isn't installed and the game runs its own code.

## What the original does

- `Util.RootFolder` is where the game builds every path to its data: saves (`SaveLoader`), mods
  (`KMod.Manager.GetDirectory`), `kplayerprefs.yaml`, key bindings, unlocks, retired colonies,
  blueprints. On Windows it is `Documents\Klei\OxygenNotIncluded`, elsewhere Unity's persistent
  data folder.
- `Util.GetKleiRootPath` is the folder above it on Windows. It also holds Klei's `Agreements` (the
  data collection choice, shared by Klei's games).
- With Steam signed in, `SaveLoader.GetCloudSavesAvailable` is true: new colonies go to
  `cloud_save_files/STEAM_ID` by default, the new colony's screen, the load screen and the options
  show cloud and local buttons, and each time the load screen lists colonies it moves a colony's
  local saves into the cloud folder when it has saves in both (`CheckCloudLocalOverlap`).

## What Moono changes

- A prefix on `Util.RootFolder` answers the launcher's folder. The host installs it with the other
  tweaks, before any game code runs, so no caller has inlined the original and the first read
  (`kplayerprefs.yaml`, `mods.json`, the mods) already gets it. `Util.GetKleiRootPath` is left
  alone, so the `Agreements` stay where Klei's other games read them.
- A prefix on `SaveLoader.GetCloudSavesAvailable` answers false. Steam's Auto-Cloud for the game is
  fixed to the default folder, so cloud saves elsewhere would never sync. The game then runs as it
  does without Steam Cloud: no cloud or local buttons, new colonies in `save_files`, and no colony
  moved into the cloud folder.

`Player.log` has a line on the first read: `[Moono] game-data-folder: the game's data folder is
PATH (the launcher's choice); Steam Cloud saves are off`.

The host doesn't start the game when the launcher's record of the folder can't be read, as when
the folder is missing: the default may hold no data or older data, so the player chooses on the
launcher's System page first. Moving back to Default merges into whatever the default holds (a
run of the original game there makes its own `kplayerprefs.yaml`), the current files winning and
the default's own kept in `OxygenNotIncluded.replaced-DATE` (LAUNCHER.md).

## Older Moono versions

Only Moono versions from this setting on install this tweak. An older one runs the game's own
`Util.RootFolder`, so it would use the default folder, and its sandbox would grant that folder.
While another folder is set, Moono doesn't start such a version from an install: the versions
dialogs gray it, and a pinned one is passed over for the newest version newer than v2026.12.15.02,
the last release without the setting
([INSTALL-MODES.md](../INSTALL-MODES.md#versions-older-than-the-game-data-folder)).

An older version has no such check itself. Started from its own folder (an extracted release, or
another install), it uses the default folder. To go back to one by hand, first set the game data
folder back to Default in the launcher, which moves the data back.
