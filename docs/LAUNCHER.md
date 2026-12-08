# The Moono launcher

The launcher is a window before the game: Play, the mods and their updates, the sandbox, and the
same settings as Moono Tweaks. It is off by default. Turn it on with Moono Tweaks' **Use the
Moono launcher** (Interface and logs), or for one start with `--launcher on`.

- **Off:** the game starts as before.
- **On:** the launcher shows at every start. Play starts the game. Turn it off in the launcher's
  Interface and logs, or in Moono Tweaks.
- **The sandbox needs it.** The sandbox's level is chosen on the launcher's Sandbox page. While
  the policy file has a level, the launcher shows at every start whatever the settings file
  says, and Use the Moono launcher stays on.

## Pages

The sidebar: Play, Mods (how many are on), Sandbox (its level), Graphics, Interface and logs,
then the tweaks' sections under Tweaks. At the bottom, Moono's version (its release page) and
the game's build.

- **Play.** The Play button, and cards only for what needs you: mods broken on this game
  version, mod updates, websites the sandbox refused. Below, Moono's version and What's new: the
  release notes, newest first (the Workshop item's notes file when Steam brings Moono, else
  GitHub's releases list), with All releases on GitHub.
- **Mods.** Every installed mod, Workshop and local: its preview, name, version, source, on or
  off, and status (Update available, Broken on this game version, Not on the Workshop, Not
  reviewed yet). Filters, a search, Update for one mod, Update all, Check for updates and
  Update before Play. The selected mod's panel: its preview, Open folder, its Workshop page, its
  description, its newest release notes, and onimaxxing's security analysis.
- **Sandbox.** The level (Off, Relaxed, Standard, Strict), what the sandbox refused in the last
  week (Allow adds a refused website), and the allowed URLs (a host, a `*.` wildcard host or a
  URL prefix: Add, Remove).
- **Graphics, Interface and logs, the tweaks' sections.** The rows of Moono Tweaks, written to the
  same `settings.json` at each change. A row the launch options set, or a tweak the last game run
  found unavailable on this game version, is grayed out.

Changes apply when you press Play.

## Mods

The on/off is the game's own (`mods/mods.json`, each mod's `enabledForDlc`), for the DLC
context the game's Mods screen shows: Spaced Out's when it is installed and not turned off on
the main menu, else the base game's. The launcher writes it only while the original game isn't
running (it writes the file when it quits).

The Workshop data comes from Steam's own API (ISteamUGC), with the game's `steam_api` started
in the launcher as the game (app 457140), its callbacks taken by manual dispatch as the
sandbox's broker takes them: the subscribed items, their state and download progress, their
page details (title, description, preview), and DownloadItem at high priority for an update.
Steam is let go before the game starts (in the sandbox the broker starts it again). Without
Steam the list shows from `mods.json` and the mods' folders.

- **Update available:** Steam's item state says so, or the item's page was updated after the
  installed copy. Update before Play (off by default; `settings.json`'s
  `updateModsBeforePlay`), when ticked, makes Play download them first, with their progress and
  Play without updating. It never updates Moono itself.
- **Release notes:** the Workshop's change notes (its changelog page: Steam's API has none), the
  newest one; for an update, the version onimaxxing has and the one installed.
- **Security analysis:** onimaxxing's review, from its public catalog for the game's build
  (`https://cdn.onimaxxing.com/mods-data/BUILD/catalog.json`): one file for every mod, fetched
  whole and kept a day, so the request names no mod of yours. It gives how far the mod reaches
  (onimaxxing's levels: no code, Harmony patches, MonoMod hooks, native calls, native binaries,
  modifies game files), its flags (malware, login data, a chat webhook, obfuscated code,
  broken by the update, doesn't load) and whether its current upload was reviewed. A mod not
  reviewed yet says so, in gray; the launcher holds nothing back and turns nothing off.
  `ONI_ONIMAXXING=off` fetches nothing. The full analysis (each file's findings) is on
  onimaxxing.com, one click away: the launcher doesn't fetch it, as that request would name the
  mod.

## Copies without Steam

An Epic copy (or any copy without `steam_api`) has no Steam client and no Workshop. The launcher
starts no Steam there, and the same holds for a Steam copy while Steam doesn't answer:

- The Play page's header names the store ("Epic" for a copy with EOS's SDK or the Epic Games
  Launcher's `.egstore` folder) and shows no mod-update card.
- The Mods page lists the local mods (`mods/Local`, `mods/Dev`, often Workshop mods copied by
  hand) with their own preview (`preview.png`, else a tile) and their `mod.yaml` description.
  Update, Update all, Check for updates, Update before Play, the Out of date filter, the
  Workshop page and the release notes are left out.
- **Security analysis.** onimaxxing's public catalog names each Workshop mod's static ID, but
  not its files. A local mod whose `mod.yaml` static ID is a Workshop mod's offers Compare
  files: the launcher then reads onimaxxing's review of that mod (its `index.json` and the
  current upload's facts, the requests `scripts/mod-gate.py` makes, naming that one mod) and
  compares the SHA-256 of the mod's DLLs (old versions in `archived_versions` aside) with the
  DLLs the review lists. The same files show the review; others, or no such Workshop mod, say
  "Not reviewed" plainly.
- **The sandbox.** It is set up without Steam's broker: the broker finds no `steam_api` (or no
  Steam), says so, and the game runs without Steam. Measured on Linux with a Steam copy and no
  Steam client, the closest stand-in (no Epic copy was at hand): the sandbox came up at
  Standard, and the game then quit as the original does without Steam (SteamManager's
  `Application.Quit(2)`), which an Epic copy doesn't do: it uses EOS, not Steamworks. Epic's services (EOS) are native code
  in the game that connects by itself: at Standard and Strict the sandbox gives the game no
  network, so EOS can't reach Epic, which likely means no Epic login, achievements or
  online DLC check in the sandbox; Relaxed lets it connect. EOS's overlay is loaded by the SDK in
  the game's own process, not injected by the store as Steam's is, and was not tried in the
  sandbox. All of this is untested on a real Epic copy.

## How it's built

- **Where it runs.** In Moono's own process, before the game (Program.Main, after the launch step
  and the settings, before the sandbox's launcher): the same process that is the sandbox's
  launcher. Play with the sandbox on goes on to the sandbox's launcher, which starts the game in
  it; otherwise this process starts the game again as its child (`ONI_MOONO_LAUNCHED=1`: no
  launcher, no single-instance check, as the launcher made it) and waits for it. Its log is
  `oni-moono/launcher.log` beside `settings.json`, and its lines also reach `Player.log`.
- **The window.** SDL 3 and SDL3_ttf (BRUTAL's builds, as the crash window uses them on Linux
  and macOS; beside the player on Windows too), drawn with SDL's renderer by a small toolkit of
  ours (`src/OniMoono.Host/Launcher`): the crash window's palette and fonts (Gabarito, Red Hat
  Mono), dark or light as the system is, the system's CJK fonts after them. Loaded only when
  the launcher opens, so a start without it loads neither. A window that can't open (no
  display, no SDL) logs why and the game starts as without the launcher.
- **Why not the crash window's code.** The crash window is native C per system (Direct2D on
  Windows, our own rasterizer on Linux and macOS) and shows one dialog. The launcher's pages
  read and write what is all .NET already (the settings and its catalog, the policy file, the
  block log, the update check, Steam's broker code), and need lists, scrolling, text fields and
  pictures on three systems. One managed toolkit over SDL draws them the same everywhere.
- **The game's UI isn't involved.** Mods that patch the game's UI don't reach the launcher.

## Testing

- `scripts/check-launcher.sh` (a linux-player job): every page drawn, then a script of clicks
  whose writes it checks (a tweak's switch, the sandbox's level, a typed and an allowed website,
  a mod's check box).
- `tests/e2e/launcher-play.yaml`: Play starts the game, which shows no launcher of its own.
- `ONI_LAUNCHER_SCRIPT="page:sandbox;click:level:Strict;capture:FILE;quit"`: steps one a frame
  (LauncherWindow.RunStep): `page:`, `click:` a widget's id, `type:`, `key:enter|escape`,
  `capture:`, `play`, `quit`. `ONI_LAUNCHER=on` shows the launcher as `--launcher on` does.
- `ONI_LAUNCHER_CAPTURE=DIR` draws each page and writes it to `DIR/NAME.png`, then closes
  (`ONI_LAUNCHER_AUTOPLAY=1`: as if Play was pressed). `ONI_LAUNCHER_THEME=light|dark` picks
  the theme; `ONI_LAUNCHER_STEAM=off` leaves Steam alone; `ONI_LAUNCHER_OFFLINE=1` fetches no
  previews or notes; `ONI_ONIMAXXING_CATALOG=FILE` reads the catalog from a file.
- Test runs (`ONI_HOST_NO_DIALOG=1`) show no launcher unless `--launcher on` asks.
- The unit tests: `LauncherTests` (the decision, the settings, the policy, the block log, the
  mods list, the catalog).

## Not done yet

- macOS: the window and the sandbox's launcher run on macOS too, untested there (no Mac here).
- Accessibility: SDL has no screen reader support; the crash window's own isn't shared.
- Translations: the launcher's own text is English; the tweak rows' are the catalog's English.
