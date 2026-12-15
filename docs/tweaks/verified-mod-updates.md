# Forced mod downloads with the launcher's updates

`verified-mod-updates` has no row in Moono Tweaks. It is part of the launcher's Updates set to
Before Play ([LAUNCHER.md](../LAUNCHER.md#mod-updates)) and installs only when both hold:

- the launcher is on (`--launcher on`, `"launcher": true` in `settings.json`, or the game was
  started from the launcher), and
- Updates is set to Before Play (`"modUpdates": "before-play"`, or from before the modes
  `"updateModsBeforePlay": true`).

Otherwise it isn't installed and the game runs its own code.

## What the original does

At start-up, after the first query of the Workshop's details, `SteamUGCService.NeedsUpdate`
compares each subscribed item's Steam install time (`GetItemInstallInfo`) with the upload's
`m_rtimeUpdated`. When Steam's time is older, the game forces a `DownloadItem`. When that
finishes, the details are published again as an update, and `KMod.Manager.Update` reinstalls
the mod. For a mod that is on, it marks the mod `ReinstallPending` and asks for a restart.

Steam's install time can stay older than the upload while the files are current: a stale
record of Steam's (`appworkshop_457140.acf`) or a legacy file the launcher replaced itself.
Measured on Linux with a real Steam:

- Steam's state stayed Installed without Needs Update.
- `DownloadItem` finished at once (EResult 1) without downloading anything.
- Steam's install time didn't change.

The original and Moono then reinstall the same files and ask for a restart at every start
(`Update mod …`, then `Latent reinstall of mod …` on the next start).

## What changes

`NeedsUpdate` answers no, so there's no forced download at start-up. The launcher has already
checked every Workshop mod against the Workshop's current upload: it queries without Steam's
cache, keeps its own record (`oni-moono/mods-installed.json`: the upload's file handle, its
time and its content's SHA-256) and updates before Play. Steam's install time adds nothing
then.

Unchanged, as in the original:

- the first details query;
- the re-copy when `mods.json`'s `label.version` differs from the upload (`KMod.Manager.Subscribe`);
- a corrupt mod's re-download (`ForceDownloadContent`);
- a new upload's reinstall and its restart prompt.

## What it gives up

- No forced download during the session. A mod updated on the Workshop while the game runs
  waits for the next launch, when the launcher updates it.
- A mod left out with Play without updating, or one whose update failed, also waits for the
  next launch. Without this tweak the game's forced download might fetch it, if Steam's time
  was older.

## Mods

It doesn't step aside for other mods. With the gate on, the launcher has checked and updated
every Workshop mod, so a forced download from Steam's install time is redundant even where
another updater would have caused one. Another updater's own update of changed content still
applies: the patch stops only the forced download from Steam's install time.

- **Mod Updater** (2018291283), with its auto-update on (its default), takes
  `SteamUGCService`'s clients for its own service, which leaves this patch with nothing to stop.
  When Steam's install time is older than the upload, it reinstalls the mod once per upload,
  then records that and stops. With its auto-update off, the game's service runs, and this
  tweak stops the loop as without it.
- **Mod Manager** (1843965353) patches other methods (a postfix on
  `OnSteamUGCQueryDetailsCompleted`, a prefix on `Manager.Unsubscribe`, `Steam.UpdateMods`).
  Its auto-updater judges by its own log of updates (`ModUpdatesLog`) and Steam's install time
  (`GetItemInstallInfo`), not by `label.version`. When Steam's install time is older than the
  upload, it offers the update at every start, and if accepted it reinstalls the mod once per
  upload. This tweak doesn't change that.

A foreign patch of `NeedsUpdate`, or a `SteamUGCService` gone or of another type, is named in
Player.log (`… (also: OWNER patches SteamUGCService.NeedsUpdate; it stays on)`) and changes
nothing.

Measured on the Linux test Steam, in the loop state (an enabled mod, its content current,
Steam's install time older):

- Standing down for Mod Manager's patches, as first tried, brought the loop back: a reinstall
  and a restart prompt at every start, with its auto-updater off or on.
- With the tweak on, in the loop state, there was no forced download, reinstall or prompt over
  two starts: with Mod Manager (auto-updater off and on) and without other mods.
- A real change of the game's copy (`label.version` older, a stray file) still applies once,
  with one restart prompt, then stays: with Mod Updater (at its defaults) and with Mod Manager
  (auto-updater on).
- With the gate off, the loop is there: a reinstall and a prompt at every start.

## Parity

It changes nothing unless the launcher ran with Updates set to Before Play: the gate keeps it out of
every other start. Within the gate, the only difference is the forced download from Steam's
install time.

Specs: the launcher's mod updates (`ModUpdatesTests`). The loop state was measured on the
Linux test Steam: an enabled mod, the right content, `label.version` the upload's, and Steam's
install time older.
