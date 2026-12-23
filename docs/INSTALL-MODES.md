# Install modes

How Moono starts and where it is installed. Three ways exist side by side:

| Mode | Started by | Player folder | Updates |
|---|---|---|---|
| Launch options | Steam: `"…\OniMoono.exe" -- %command%` | where setup installed it (`%LOCALAPPDATA%\oni-moono\player`, or `player/` of a release on Linux) | run a newer release's setup |
| Standalone | `OniMoono.exe` itself (Explorer, a shortcut, a terminal; Linux: the launcher `oni-moono.desktop`) | the same, or a versioned install | as the folder it runs from |
| Versioned install | its entry point, `…\oni-moono\versioned\OniMoono.exe` (a shortcut you make, a non-Steam game in Steam, Steam's launch options) | `versioned\player\<version>\` | from Steam's copy of the Workshop item at each start |
| GitHub install | its entry point, `…\oni-moono\github\OniMoono.exe` (Steam's launch options, as setup copies them) | `github\player\<version>\` | from GitHub releases, when you press **Update** on the main menu |

The other two don't change the launch-options route. With `-- %command%`, Moono still takes the
game folder from Steam's command.

## Standalone launch

Started without Steam's `-- %command%` and without `--game` (`src/OniMoono.Host/Launch`):

1. **The game.** Moono finds it through Steam's libraries:
   - Steam's install folder. Windows: the registry's `HKCU\Software\Valve\Steam\SteamPath`.
     Linux: `~/.steam/steam`, `~/.local/share/Steam`, the snap's and the Flatpak's (the places
     setup uses).
   - Each one's `steamapps/libraryfolders.vdf`.
   - In a library, app 457140's `appmanifest_457140.acf` (`installdir`), or the library's
     `steamapps/common/OxygenNotIncluded`.

   With several installs, Moono asks the player once and keeps the choice in
   `oni-moono/launch.json` beside the other Moono data (`%LOCALAPPDATA%` or `~/.local/share`).
   On Windows it asks with a message box per install. On Linux it asks on the terminal, or
   without one in a desktop dialog (see [Linux launcher](#linux-launcher)).
2. **An install Steam hasn't finished** isn't started. That is an install with an update pending
   or not fully installed (`StateFlags` other than 4, or no appmanifest). Steam opens on the
   game's page (`steam://nav/games/details/457140`) to finish it. Moono never uses
   `steam://rungameid/457140`: Steam would start whatever the launch options say, the original
   game included, and Moono's start-up never starts the original game.
3. **Steam** must be running with an account logged in. When it isn't, Moono starts it
   (`-silent`) and waits up to 90 seconds.
4. **`SteamAppId=457140`** is set for the process (and its native environment). The game's
   `SteamAPI.RestartAppIfNecessary(457140)` in `SteamManager.Awake` then returns false, as the
   shipped `steam_appid.txt` makes it when the game's folder is the working directory.

The log says how a start came about: `launch: from Steam's launch options (-- %command%)` (any
start with `--`, Legendary's `--wrapper` included),
`launch: direct (--game)`, or `launch: standalone: the game at …`.

**Steam Cloud.** The game's saves sync through Steam Auto-Cloud:

- The game writes plain files (`cloud_save_files/<account>/` under its save folder).
- Steam syncs them before and after the sessions it starts.
- The account's `userdata/<id>/457140/remotecache.vdf` lists them with `root 2`, the Documents
  folder. There is no `remote/` folder of ISteamRemoteStorage files.

A standalone start is not one Steam started, so its saves sync on the next start from Steam. The
log says so in one line:
`started directly, not by Steam: Steam Cloud syncs on the next start from Steam`.

**Tests** never reach the real Steam (`tests/OniMoono.UnityEngine.Tests/LaunchTests.cs`).
Four variables stand in for it:

- `ONI_MOONO_STEAM_ROOTS`: made-up Steam folders to use in place of the machine's. Their `registry.vdf`
  is the client's state.
- `ONI_MOONO_STEAM_START`: the command to run instead of starting Steam. With none, nothing
  starts.
- `ONI_MOONO_STEAM_OPENED`: the file the steam:// links go to instead of Steam.
- `ONI_MOONO_CHOOSE_GAME`: the install to choose.

## Direct launch (`--game`)

Started with `--game "<folder>"` (and without Steam's `-- %command%`), Moono plays the game in
that folder and doesn't look for it in Steam's libraries:

- **A Steam copy** gets `SteamAppId=457140`, as a standalone start does, so the game's
  `RestartAppIfNecessary(457140)` doesn't hand the start to Steam whatever the working folder
  is. A Steam copy is a folder with `steam_appid.txt`, or with the game's `steam_api` plugin
  (`OxygenNotIncluded_Data/Plugins/x86_64/steam_api64.dll` on Windows,
  `libsteam_api.so` under `OxygenNotIncluded_Data/Plugins` on Linux).
- **Steam** is started and waited for when it isn't running, as in a standalone start. When it
  doesn't come up (or isn't installed), the game starts as it is, without `SteamAppId`. Test and
  tool runs don't start it: a stand-in `steam_api` (`--native-override steam_api=…`), a run home
  (`--run-home`), made-up Steam installs (`ONI_MOONO_STEAM_ROOTS`), a process of
  `scripts/contain.sh`, `--headless`, `--batchmode`, or a check or dump option.
- **Any other copy**, such as Epic's (EOS plugins, no `steam_api`), starts as it is, without
  `SteamAppId`.

On such a copy the [Moono launcher](LAUNCHER.md) runs as on Steam's but without the Workshop:
it starts no Steam (there is no `steam_api`), says "Epic" in the Play page's header when the copy
has EOS's SDK or the Epic Games Launcher's `.egstore` folder, and its Mods page lists the local
mods (`mods/Local`, `mods/Dev`) with their own previews and descriptions, without updates or
Workshop links (LAUNCHER.md, "Copies without Steam"). How to start Moono on an Epic copy, with
its DLC: [Epic copies](#epic-copies).

The log says which in one line, e.g.
`launch: direct (--game): SteamAppId=457140 set (a Steam copy)`.

### Epic copies

Epic's copy logs into Epic with a login code that its starter passes on the command line
(`-AUTH_PASSWORD=CODE -AUTH_TYPE=exchangecode` and the `-epic…` arguments). Its DLC check needs
that login. A code works for one start: a start with a spent code or none can't log in, and the
game starts with every DLC off. The game's log then says `[EPIC] Login result
AuthExchangeCodeNotFound` and `[EPIC] Failed to login, unable to check DLC ownership`, and its
`DLC Information` list is empty.

- **Legendary** (a command-line Epic client) can start Moono with its `--wrapper` option. It puts
  the wrapper before the game's command, so Moono gets `-- GAME_EXE ARGUMENTS` as from Steam's
  `%command%`, with a new code each start:

  ```bat
  legendary launch lotus --wrapper "C:\Users\NAME\AppData\Local\oni-moono\player\OniMoono.exe --"
  ```

  Moono's own options go before the `--` (`--log FILE --`). Launchers built on Legendary, such
  as Heroic, start Moono the same way where they offer a wrapper command.
- **The Epic Games Launcher** can't start Moono. Its additional command-line arguments are added
  to the game's own command: `"…\OniMoono.exe" -- %command%` (Steam's syntax) reaches the
  original game as arguments, and the original game starts.
- **`OniMoono.exe` started directly** finds the game in Steam's libraries, so with both copies
  installed it plays Steam's. `--game "C:\Program Files\Epic Games\OxygenNotIncluded"` plays the
  Epic copy, but with no login code, so its DLC is expected to be off (not tried on an Epic copy).
- **Restarts.** A restart (a mod change, a Moono update, the language) can't use the start's
  code again. When the game was started with one (`-AUTH_TYPE=exchangecode`), Moono doesn't
  start it again: the game's restart buttons (mod changes, language, data collection, Moono's
  update and Moono Tweaks) say Quit, the game closes, and a message says "Please restart the
  game." (`RestartOnce`, #181). To make several changes first, pick Continue (Later in Moono
  Tweaks): they are saved, and the next start has them all.

### Starting from a shortcut

A shortcut or `.bat` file can start Moono on a game folder from anywhere:

```bat
"C:\path\to\OniMoono.exe" --game "C:\Program Files (x86)\Steam\steamapps\common\OxygenNotIncluded"
```

- Steam must be running, logged in with an account that owns the game. When it isn't running,
  Moono starts it and waits up to 90 seconds.
- The game build in the folder must be the one the Moono release supports.

## Versioned install

For a distribution that updates Moono in place, as the Steam Workshop would
(`src/OniMoono.Host/Install`, `src/OniMoono.NativeHost/host.c`):

```
%LOCALAPPDATA%\oni-moono\versioned\        ~/.local/share/oni-moono/versioned/ on Linux
  OniMoono.exe                             the entry point (Linux: OniMoono)
  OniMoonoHost.dll                         Windows: the native host the entry point loads
  Restarter.exe                            Windows: the entry point again, for the game's App.Restart
  player\2026.11.20.01\                    one player per version, never written once there
  player\2026.11.08.01\
  state\current  source  pin  switch       what the entry point and the player read
```

On Linux a Flatpak or snap Steam can't see `~/.local/share`, so the folder is the sandbox's
(`~/.var/app/com.valvesoftware.Steam/data/oni-moono/versioned`,
`~/snap/steam/common/oni-moono/versioned`), as setup does for the player.

**The entry point** picks the version before the .NET runtime loads. A process can host only one
runtime, and each version carries its own (self-contained).

- **Windows:** the entry point is the native host itself (no `OniMoono.dll` beside it, a
  `player\` folder instead). It runs `player\<state\current>\OniMoono.dll` in its own process
  with `ONI_MOONO_INSTALL_ROOT` set, so the GPU exports and the crash records work as from any
  player folder.
- **Linux and macOS:** the entry point is the version's own `OniMoono` too (`host_linux.c`):
  with no `OniMoono.dll` beside it and a `player/` folder, it starts
  `player/<state/current>/OniMoono` (else the newest) as a child with `ONI_MOONO_INSTALL_ROOT`
  set, and starts the then current one again when it exits with code 77 having written
  `state/switch` (at most three times). It stays a small parent rather than hosting the runtime
  itself, so the version's player is the one `App.Restart` names, and that player is the crash
  watcher. A version built with the SDK's apphost (`build.sh` with no C compiler) gets a shell
  script doing the same instead (`PlayerFiles.InstallLinuxEntry`).
- **Restarts.** The game's `App.Restart` (a language change, the mods screen) starts the entry
  point again with the same arguments, so the version is chosen again. On Windows it looks for
  `Restarter.exe` beside the entry point, a copy of it that runs the installed version's
  Restarter; on Linux the host tells the version's Restarter to start the entry point
  ([ARCHITECTURE.md](ARCHITECTURE.md), "Which executable").

The choice needs the game's build and the versions' `mod_info.yaml`, which the player reads:

1. The game's build: `KleiVersion.ChangeList` in its `Assembly-CSharp.dll`, read from the
   metadata without loading it (744825 for U59, 766861 for U60; 763796, 764025, 764961 and 766087
   before its hotfixes).
2. From the source folders (`state\source` and Steam's copy of the item, see
   [Where updates come from](#where-updates-come-from)), the version the game itself would load
   (`ArchiveChoice`, the game's `KMod.Mod.GetMostSuitableArchive`):
   - The candidates are the root and `archived_versions\*` with a `mod_info.yaml`.
   - Their DLC restrictions must allow it. The DLC isn't known before the game starts, so they
     are checked as for none; Moono's name none.
   - Their `APIVersion` must be 2 or 0.
   - Of those, the highest `minimumSupportedBuild` at or below the build wins. With no
     `archived_versions`, the root.
   - A version for a newer game than the installed one is never installed
     ([A game older than the item](#a-game-older-than-the-item)).

   When the version isn't installed yet and is not older than the installed one for this
   game, Moono copies its player into `player\.incoming-…`,
   hashes every file as it reads it, checks it against the version's `SHA256SUMS` manifest, then
   moves the copy to `player\<version>\`
   ([What the installer verifies](#what-the-installer-verifies)). A file missing or not
   matching, or any error while reading the item, ends the install and deletes the copy, and
   the current version plays on.
3. The same rule picks which installed version plays (newest of equals), unless
   `--use-version VERSION` pinned one. That is a rollback by hand to a kept version.
   `--use-version latest` unpins.
4. When that is not the running version, `state\current` names it and the player exits with code
   77 (`state\switch` written): the entry point starts again on it. A game update from U59 to
   U60 switches this way, once.
5. Otherwise it plays, holding `player\<version>\.in-use` open, and prunes: the current version,
   one previous (the newest other version for the game's build) and a pinned one stay, and
   nothing held open is removed. Each version is about 100 MB.
6. Once the launcher or the game's main menu shows, the version has started and the previous one
   is deleted too. A pinned version and the newest for the game's build stay.
   On Windows the start that installs an update leaves it: that version's own process waits for the
   new one to end, so its files are in use, and the next start deletes it. A version's folder is
   renamed before it is deleted, so it goes whole or stays whole.

The entry point updates itself from the chosen version:

- **Windows:** the running `OniMoono.exe` is renamed to `OniMoono.exe.old` (a running exe can be
  renamed, not replaced) and the new one put in place. The next start deletes the `.old`.
  `OniMoonoHost.dll` (first) and `Restarter.exe` are updated the same way. The exe is a stub that
  stays the same between releases, so usually only the DLL changes.
- **Linux:** the new `OniMoono` (or script) is written beside it and renamed over it; a running
  entry point keeps the file it started from.

Moono makes no shortcut. After the first start, start Moono through the entry point,
`%LOCALAPPDATA%\oni-moono\versioned\OniMoono.exe` (Linux: `versioned/OniMoono`, as above), in
one of these ways:

1. A shortcut you make to it (right-click, Send to, Desktop).
2. Steam's "Add a Non-Steam Game to My Library", picking that `OniMoono.exe`. Steam starts it,
   so the overlay works; ONI's Steam Cloud is not synced this way.
3. ONI's launch options in Steam, with the full path (Steam may not expand `%LOCALAPPDATA%`):
   `"C:\Users\<you>\AppData\Local\oni-moono\versioned\OniMoono.exe" -- %command%`, the form
   setup.cmd uses. This gives the overlay and ONI's Steam Cloud.

The Workshop item's `OniMoono.exe` is for the first start only.

**Tests** of the native host set `ONI_HOST_NO_DIALOG=1`. A failure to start then shows no
message box and touches no Player.log. Its line goes to stderr, and to `ONI_HOST_MESSAGES`' file
when set. Without a redirected stderr, a failure is a message box on the desktop.

## GitHub install

A versioned install that takes its versions from GitHub releases instead of the Workshop item
(`src/OniMoono.Host/Install/GitHubSource.cs`, `UpdaterService.cs`, `InstallCommand.cs`; issue
#181). It updates only when you press **Update** in the game: no check, download or window at
start-up.

```
%LOCALAPPDATA%\oni-moono\github\          ~/.local/share/oni-moono/github/ on Linux,
  OniMoono.exe  OniMoonoHost.dll           ~/Library/Application Support/oni-moono/github/ on macOS
  Restarter.exe
  player\2026.12.20.01\  player\2026.12.05.01\
  state\origin  current  pin  switch  forwarders  github.json
```

It is laid out as the [versioned install](#versioned-install), in a root of its own.
`state\origin` holds `github`.

- **Its start** reads no source folder: not Steam's copy of the item, not `state\source`. It
  plays the installed version for the game's build, or the pinned one. A pin that no longer suits
  the game after a game update is cleared, with one message.
- **A Workshop install** (`oni-moono\versioned\`) never shows the Update button or the versions
  dialog and never takes a version from GitHub. With both on one machine they stay separate: the
  launch option decides which one plays.
- `state\forwarders` lists the release folders whose starts forward here (Making one).

### Making one

Every install that isn't the Workshop item's can update itself: the release's player started from
its extracted folder (double-clicked, or by a launch option naming it), and setup's install of it
(`%LOCALAPPDATA%\oni-moono\player`, or `player/` in the release's folder on Linux and macOS). Its
main menu shows the update badge's **Update** and the versions dialog; pressing **Update** is the
consent. There is no question in setup.

- **The first press** from such a player makes the GitHub install, as `--install-versioned` does
  (`src/OniMoono.Host/Install/PlainPlayer.cs`, `UpdaterService`):
  1. It fetches the running release's `moono-release.json` and manifest from its tag.
  2. It copies the running version from the folder it runs from into
     `github\player\<version>\`, every file checked against that manifest. Nothing of it is
     downloaded. A changed file makes nothing, and the update fails as damaged.
  3. It writes the entry point, `state\origin` and `state\current`, and adds the folder to
     `state\forwarders`.
  4. Then it updates that install as below, and the restart plays the new version.
  In the sandbox the launcher does all of it, as with the other updater requests.
- **A press from another folder** uses the existing GitHub install and adds that folder too.
- **Forwarding.** At each start, a release's player whose folder is in `state\forwarders` starts the
  GitHub install's entry point in its place, with the same arguments (`-- %command%` included):
  exec on Linux and macOS, a child whose exit code it returns on Windows. It does so at the start
  of `Main`, before the game's files are read, and the GitHub install's player logs
  "install: forwarded from the release's player in …" in Player.log. Any other extracted copy plays
  its own version, and a moved or deleted folder drops out, since its path starts nothing.
  `--no-forward` plays the folder's own version. So does a folder holding a newer release than
  any the GitHub install has: a newer release downloaded by hand, its setup run over setup's
  folder. Player.log says "this folder forwards to the GitHub install, but its Moono … is newer";
  its next **Update** copies it into the GitHub install, and forwarding resumes.
- **Linux's applications menu.** setup.sh's entry starts the GitHub install's entry point once
  one exists: the first press rewrites an entry that started the player it was pressed in, and
  setup.sh writes it so from then on.
- `--install-versioned [DIR]` still makes one without the game, for scripts: it installs the
  release's player into DIR (default the folder above), and prints the launch-option line and,
  last, `entry: <path>`.
- Only releases with `moono-release.json` can be installed, starting with the first updater
  release. A development build (no release tag) shows no **Update**.

### Pressing Update

When a newer release for your game is out, the main menu's update badge shows, as for any
install. On a GitHub install or a release's player, clicking it opens a dialog with the release's notes and
**Update**, **Other versions…** and **Close**. **Update**:

1. **Resolves Latest itself.** It sends `GET https://github.com/tigin-backwards/oni-moono/releases/latest`
   without following the redirect. The tag must be `vYYYY.MM.DD.NN`. The tag the badge showed is
   display only. The release must be newer than the running version and for this game build (its
   `minimumSupportedBuild` at or below the game's).
2. **Plans.** It fetches the manifest (at most 16 MB) and checks it against
   `moono-release.json`. Each player file whose hash an installed version already has is copied
   from there. Copies, not hardlinks: the Windows sandbox grants each player folder on its own, and
   a hardlink shares one access list.
3. **Fetches the rest from the zip.** It resolves the asset's redirect once (to
   `release-assets.githubusercontent.com` or `objects.githubusercontent.com` only), then:
   - asks for byte 0 to learn the size and test Range;
   - reads the last 64 KB and parses the central directory (Zip64 included);
   - fetches each changed entry with one explicit range, from its local header to the next
     entry. Ranges less than 256 KB apart are merged, and up to 4 run at once.
   Each answer must be 206 with the expected `Content-Range`. A 403 resolves the redirect again.
   Only Stored and Deflate entries are read, never encrypted ones. **Fallback:** a 200 to a
   range, a 501, or a malformed central directory streams the whole zip once, checks it against
   `archiveSha256`, and takes the manifest's files from it.
4. **Verifies and installs.** Every file is hashed as it is written into
   `player\.incoming-<version>-<pid>`. Then `SHA256SUMS`, `mod_info.yaml` and `moono.json` are
   written from `moono-release.json`, and the folder is renamed into place.
5. **Restarts into it.** The pin is cleared, and the game restarts into the new version.

From one release to the next, about 7 MB of a 46 MB Windows zip changed (24 of 306 files).

**In the game,** a dialog shows "Updating Moono to 2026.12.20.01…", a progress bar, **Cancel**, and
under the bar the step: "Copying the files you already have…", then "Downloading 1.2 MB of 7.6 MB"
(sizes in powers of 1,000), "Unpacking…" after a whole-zip download, and "Installing…". The bytes
are counted as they arrive from the zip's answers, and the dialog reads them 4 times a second.
Before the zip's directory says how much is needed, the bar sweeps and the line says "Downloaded 64
KB". Cancel, or no data for 30 seconds, deletes the incoming folder. A failure shows the reason and
keeps the current version: couldn't reach GitHub, GitHub is busy, a damaged download, the antivirus,
no write permission, a full disk, or a version that can't be installed for the game. **Try again**
shows where trying again can help. Player.log has the details. After a failed download (GitHub
unreachable or busy, a damaged download, another error) it also has **Open release page**, the
release's github.com page, and **Copy download link**, the exact link of this platform's zip. Where
github.com loads but its download host doesn't (often in mainland China), the zip can then be
downloaded by hand or through a mirror and extracted as before. The update dialog has a small
**Release page** link beside its first line too. In the sandbox the page opens through the launcher,
as other links do.

**Proxies:** requests use the system proxy (Windows' proxy settings; `HTTPS_PROXY` and
`ALL_PROXY` on Linux and macOS), as .NET's `HttpClient` does by default. Mirrors are not
supported, since the manifest would come from the same untrusted place as the files. Where
GitHub's downloads are reachable only through a mirror, download releases by hand as before.

**Trust:**
- HTTPS to `github.com`, with redirects only to GitHub's asset hosts. No credentials or cookies;
  `User-Agent: OniMoono-updater`.
- The hashes chain: TLS, then `moono-release.json`, then the manifest, then each file.
- No signature check; releases are immutable. Attestations stay a check by hand
  ([RELEASES.md](RELEASES.md#verifying-a-release)).
- The URL is a constant. A test build's hooks can point it at a local server
  (`ONI_TEST_GITHUB_URL`); a release has no hooks.

**Rate limits.** None of these requests are REST API calls, so GitHub's 60 an hour limit isn't
touched. A 429, or a 403 from github.com, says "GitHub is busy" and holds the next try for an
hour (`state\github.json`, which also keeps each tag's `moono-release.json`).

### Other versions

**Other versions…** in the update dialog, and **Versions…** in the Moono Tweaks screen's footer
(GitHub installs only), open the versions dialog; the launcher has the same before the
game ([LAUNCHER.md](LAUNCHER.md#versions)):

- Installed versions, the one playing, and the releases of the update check's list that have
  `moono-release.json`, newest first. It starts nearly empty and fills as releases ship.
- Each row, styled as the Load screen's save rows: the version (it is a date already) and the
  tags `latest`, `playing` and `pinned`. Rows are dark, lighter on hover, and the selected one
  clearly lighter. A release known to be for another game update is grayed, and says so. No size is shown up front: the progress shows the real download ("Downloading 7.6 MB of 7.6 MB")
  once the zip's directory says which bytes are needed.
- Selecting a row shows its notes. **Use this version** switches to it, downloading it first by
  delta when needed. **Back to latest** unpins.
- No question at any sandbox level: the button press is the confirmation.
- A switch to the newest version for the build unpins; any other switch pins the version so the
  next start doesn't move off it. The game restarts into it.
- Pinned with a newer release out, the badge shows; its **Update** unpins and updates.
- `--use-version X` keeps its meaning: it pins an installed version, or `latest`, and never
  downloads.
- While the launcher's game data folder isn't the default, a version older than that setting is
  grayed and can't be used ([Versions older than the game data folder](#versions-older-than-the-game-data-folder)).

The updater checks every request itself, not the game: the version must be a strict release name,
installed or a release whose `moono-release.json` it fetched from that tag, and for this game build
(the highest `minimumSupportedBuild` at or below the game's among the versions it knows).

**Disk use.** A start keeps the current version, one previous and a pinned one; with a pin also
the newest for the build, so **Back to latest** needs no download. Once the launcher or the main
menu shows, the previous one is deleted: one version of about 100 MB stays, or up to three with a
pin. Nothing held open is removed, and a pruned version can be downloaded again by delta.

### In the sandbox

The game only sends requests, carrying version names and never URLs, over the launcher's pipe
(Windows) or socket (Linux, macOS): `update`, `use-version`, `update-cancel` and
`update-status`. The unsandboxed launcher downloads, installs and writes the pin; `state\` and
`github\player` are outside the game's grants. When the game then asks to restart, the launcher
ends its run as on a normal end, writes `state\switch` and exits with 77, and the entry point
starts the new version. At sandbox level Off the game process does the same work itself and
restarts through App.Restart ([SANDBOX.md](SANDBOX.md#the-github-updater)).

**Tests:** `GitHubUpdaterTests` (a local release server with Range support: a delta fetches only
the changed entry, a 200 to a range falls back to the whole zip, a hash mismatch installs nothing,
a redirect to another host and a bad tag are refused, Latest not newer and a release for another
game build install nothing; the keep set; the install from a release folder; the progress of each
step, with the size known, not yet known, after an expired link, and the sizes shown; a
forwarding folder with a newer release plays itself; the versions rows),
`InstallTests.GitHubStartReadsNoSource`, `test_setup_scripts.py`, and the e2e specs
`github-update` and `github-update-progress` (a slow local server: the bar mid-download).

## Linux launcher

The Linux archive has `oni-moono.desktop` beside `setup.sh`. Double-clicked in a file manager,
it starts `player/OniMoono` as a standalone launch, as double-clicking `OniMoono.exe` does on
Windows.

- **`Exec`.** A desktop entry's `Exec` can't be relative, so it runs
  `sh -c '… exec "$(dirname "$1")/player/OniMoono"' oni-moono %k`. `%k` is the entry's path.
  GNOME's (GLib's) and KDE's launchers fill it in, the Steam Deck's desktop mode included.
- **From a clone** of the repository it runs `out/player/OniMoono`, which `./build.sh` builds.
- **Executable bit.** The archive keeps it executable (`scripts/check-linux-archive.py` checks the archive in
  `scripts/release.sh`).
- **Untrusted launchers.** A file manager may ask once before it runs a launcher it didn't
  install. Dolphin (KDE, Steam Deck) asks to execute it. On GNOME, right-click it and choose
  *Allow Launching* where offered. GNOME Files may open it as text instead; the menu entry below
  works there.
- **The applications menu.** `./setup.sh` asks on a terminal whether to add Moono to it. The
  entry is `~/.local/share/applications/oni-moono-player.desktop` (`XDG_DATA_HOME`), with the
  absolute path of the player setup installed and the icon in
  `~/.local/share/icons/hicolor/96x96/apps/`. A later setup keeps an entry it made up to date.
  `--menu` adds it without asking, `--no-menu` doesn't ask, `--remove-menu` removes both files.
  Its name differs from the versioned install's `oni-moono.desktop`.
- **Messages.** Started without a terminal, Moono would say why it can't start only on stderr,
  where nobody sees it. So `StandaloneLaunch.Tell` also shows it in a dialog when stderr isn't a
  terminal (`src/OniMoono.Host/Launch/DesktopDialog.cs`):
  - It uses the first of `zenity`, `kdialog` and `notify-send` that runs. An exit code of 0, or
    1 for a dialog closed, counts; anything else tries the next. With none, stderr alone.
  - With several installs of the game and no terminal to ask on, the choice is a zenity list or
    a kdialog menu. Canceled means none chosen, and Moono says so. With neither, Moono takes
    the first install.
- **No dialogs** in three cases:
  - In test runs (`ONI_MOONO_STEAM_ROOTS` set).
  - With `ONI_HOST_NO_DIALOG=1`, as the Windows host reads it. On Windows it now also keeps the
    player's own message boxes away, and e2e runs set it.
  - Without `DISPLAY` and `WAYLAND_DISPLAY`.

## macOS

Apple Silicon only (osx-arm64; BRUTAL has no x86_64 natives for macOS), macOS 15 or later; Intel
Macs are not supported (no universal or osx-x64 build). A release asset beside the Windows and Linux
archives: release.yml builds it on a macos-latest runner (build.yml's macOS job), attests it and
checks it as the others. `.github/workflows/macos-package.yml` builds and tests the same archive on
each master push. Played through Steam on a real Mac (an M2, macOS 27): Play with the launch
option, Steam's overlay, Steam Cloud, Game Mode and the crash window with its dump all work
([research/macos-metal.md](research/macos-metal.md) §19.11), and ours ran a late-game
colony at 57.5 fps where Klei's Mac player ran it at 9.3 (§19.6, §19.10).

**The archive**, `oni-moono-<version>-osx-arm64.zip` with its `…-osx-arm64.SHA256SUMS`
manifest (`scripts/release.sh`, `MOONO_PLATFORMS=macos`; `scripts/check-macos-archive.py`):

```
oni-moono/
  setup.sh  README.md  NOTICE.txt
  player/   OniMoono (Moono's own executable, arm64), Restarter (a script),
            OniMoono.dll and the rest of the self-contained player, BRUTAL's dylibs
            OniMoono.app/Contents/  Info.plist, MacOS/OniMoono, MacOS/Restarter,
                                    _CodeSignature/CodeResources
```

**The app bundle.** `player/OniMoono.app` holds copies of `player/OniMoono` (as its executable,
and as its Restarter, which runs `player/Restarter`), its ad-hoc seal, and an Info.plist of an
application of the games category (`LSApplicationCategoryType`
`public.app-category.games`, `LSSupportsGameMode`). Every way of starting Moono names
`player/OniMoono` (or the versioned install's entry point, which starts it); at its start it
replaces itself (`execv`, the same process) with the bundle's copy, which finds the player in the
folder holding the bundle. macOS takes a process for a game only from its bundle's Launch
Services record, so this is what turns Game Mode on in a full-screen Space, as for Klei's player
([research/macos-metal.md](research/macos-metal.md) §19.9). The bundle has no symbolic link and
nothing but those four plain files, so the archive, the Workshop and the installs' copies keep it as
it is; a copy that loses the executable bits gets them back as the player's own do.
`ONI_MOONO_MAC_BUNDLE=off` runs without it (no Game Mode).

Every Mach-O file in it is arm64 and signed: OniMoono (`scripts/build-native-host-mac.sh`,
clang's linker signature) and BRUTAL's dylibs ad-hoc, the .NET runtime's by Microsoft. OniMoono
is the native host with its crash watcher (`host_linux.c`'s macOS branches, `crash_mac.c`), with
SDL 3 and SDL3_ttf beside it for the crash window, so the archive is built on a Mac. A zip,
written by Python: no AppleDouble `._` files or extended attributes. Each entry records its Unix
mode, which Archive Utility, `ditto`, `unzip` and `bsdtar` restore, so the executable bits are
kept.

**Finding the game.** The player finds the game's `OxygenNotIncluded.app` the way it does on
Linux (`GameLayout`): from Steam's `%command%`, which names the bundle or its executable
`OxygenNotIncluded.app/Contents/MacOS/Oxygen Not Included` (either works); without it, from
Steam's libraries under `~/Library/Application Support/Steam` ([Standalone
launch](#standalone-launch)); or from `--game`, which takes the bundle or the folder holding it.

**setup.sh** runs on macOS too (bash 3.2, the system's awk, no Python):

- It checks for an arm64 Mac, finds the game in Steam's libraries
  (`steamapps/common/OxygenNotIncluded/OxygenNotIncluded.app`), or takes the folder or the bundle
  as its argument.
- A release's files carry the quarantine of their download (see below): setup removes it from
  the extracted folder (`xattr -dr com.apple.quarantine`) and says so. Running setup is the
  approval.
- From a clone, `./build.sh` builds the osx-arm64 player into `out/player` (the build reads the
  bundle's `Managed` through a temporary `OxygenNotIncluded_Data` link), and Moono's OniMoono
  with clang when Xcode's command line tools are there (else the SDK's apphost stays, as on
  Linux without a C compiler); then it runs setup.sh, which takes `out/player`.
- No menu entry (`--menu` says so). The clipboard is `pbcopy`.
- The launch option has the Linux form, `"/path/to/oni-moono/player/OniMoono" -- %command%`,
  and setup reads each account's `userdata/*/config/localconfig.vdf` under
  `~/Library/Application Support/Steam` as on Linux. Steam on macOS expands `%command%` in a
  launch option that starts another program and passes the game's `OxygenNotIncluded.app`
  bundle after `--`; Play starts ours that way, and ours restarts itself with the bundle (verified
  on a real Mac with a signed-in Steam, [research/macos-metal.md](research/macos-metal.md)
  §19.11). The runner starts the player with the bundle's executable instead, which works too.

**The Workshop item and the loader mod.** A release with a Mac archive gets an `osx-arm64/`
folder in the item like `linux-x64/` (`scripts/workshop-item.py` lays it out when the assets
have it). The loader mod in Klei's Mac game installs it into
`~/Library/Application Support/oni-moono/versioned`; the entry point there is the version's
OniMoono, as on Linux (the shell script `PlayerFiles.EntryScript` for an apphost's), and the
launch option is
`"/Users/<you>/Library/Application Support/oni-moono/versioned/OniMoono" -- %command%`. The
item's `OniMoono.sh` is the first start on macOS too (`sh OniMoono.sh`); it removes a quarantine
from its copy of the player, as setup.sh does ([research/macos-metal.md](research/macos-metal.md)
§6 has what Gatekeeper does on each path). Steam's Workshop downloads on a Mac carry no
quarantine (712 files checked, only `com.apple.provenance`, which Gatekeeper does not act on;
§19.11), so the item's player starts without a prompt. In Klei's Mac game the loader mod runs on
Unity's Mono, whose `RuntimeInformation.ProcessArchitecture` is Arm64 on Apple Silicon (its
mscorlib maps the runtime's `armv8` to it), so `PlayerFiles.PlatformFolder` gives `osx-arm64`
(CI runs the loader in Klei's Mac game: docs/research/macos-metal.md §14.2).
An item without an `osx-arm64` folder (every one before the first release with the Mac archive)
offers nothing on a Mac ([The loader mod](#the-loader-mod)).

## Workshop item

The Workshop item carries one version: a master release, for the current game (U60). U59
players install Moono's last U59 release,
[v2026.11.19.03](https://github.com/tigin-backwards/oni-moono/releases/tag/v2026.11.19.03): the
original U59 game takes a Workshop item only as a zip, so it lists this folder item as failed to
download.

```
<item>/                         the release: minimumSupportedBuild 763796
  mod_info.yaml  moono.json  oni-moono-…-{windows-x64,linux-x64,osx-arm64}.SHA256SUMS
  windows-x64/  linux-x64/  osx-arm64/   the release archives' oni-moono folders
  OniMoono.exe  OniMoono.sh     start here once (Windows: double-click; Linux, macOS: sh OniMoono.sh)
  MoonoLoader.dll               the loader mod, which the original game loads (below)
  release-notes.json            the notes of the releases up to this one, for the "Updated" badge
  verify.ps1  verify.sh  README.md  SHA256SUMS
  attestation/SHA256SUMS.sigstore.json   SHA256SUMS's provenance, for checks by hand (not listed in it)
```

- **The original game loads only the loader mod from it** (below). Its `mod_info.yaml` has
  `APIVersion: 2`, `minimumSupportedBuild` and empty DLC lists, and nothing else at the top is
  content the game scans for (no other `.dll`, no `.po`, `strings`, `anim` and the like).
- **No archived versions.** Until November 2026 the item also had the U59 build in
  `archived_versions/u59`. Since the U60 cut-over `scripts/workshop-item.py` lays out one version
  and the verify scripts refuse an `archived_versions` folder; the installer still handles one.
- **Under Moono, the mod manager skips it:** no mod, no broken-mod entry, no download-failed
  event. The patch is `OniMoono.GameTweaks.OwnWorkshopItem`, a guarded patch of
  `KMod.Steam.MakeModAndReportOutcome`, declared and checked as every game tweak is, and always
  on. A mod the profile's `mods.json` has for it (the original game keeps one) is dropped from
  the list without an event. Moono recognizes the item by `moono.json`'s
  `"workshopItem": "oni-moono"`, not by an ID.
- **The first start** from the item runs `OniMoono.exe` there, which has `moono.json` and
  `windows-x64\player` beside it and no player of its own (it loads the native host from
  `windows-x64\player\OniMoonoHost.dll`: no DLL may be at the item's top):
  1. It copies the root's Windows player to `versioned\player\.bootstrap-<pid>` and starts the
     copy with the item as its source.
  2. The copy installs the version for the game as above, and the entry point.
  3. The copy hands over to the entry point.

  The item's folder itself never runs, so Steam can always update it. Later starts install each
  update from Steam's copy of it ([Where updates come from](#where-updates-come-from)). The
  bootstrap copy checks the files as every start does, so a download Steam hasn't finished
  installs nothing even on the first start.
- **Built in CI** (`.github/workflows/workshop.yml`, run by hand with a release tag):
  - The release's assets are downloaded and verified against their provenance from master.
  - `scripts/workshop-item.py` checks each archive against its manifest while laying them out.
  - `attest.yml` attests the item's `SHA256SUMS` and every file in it.
  - The Sigstore bundle of the attestation naming `SHA256SUMS` goes into the item as
    `attestation/SHA256SUMS.sigstore.json`, and gh checks it before the item becomes the
    `workshop-item` artifact.
  - Nothing goes to Steam.
  - `ci/workshop/verify.sh` or `verify.ps1`, taken from GitHub, checks the item against the
    attested release manifests and its own attested `SHA256SUMS`, the bundle included
    ([RELEASES.md](RELEASES.md#verifying-the-workshop-item)).
- **Size:** about 230 MB in about 610 files (it was about 404 MB with the U59 build).
- **Uninstall:** clear Oxygen Not Included's launch options in Steam. On Windows, with the sandbox
  on, first run `OniMoono.exe --sandbox-revoke` (from `%LOCALAPPDATA%\oni-moono\versioned`), which
  takes back its folder grants and profile ([SANDBOX.md](SANDBOX.md#turning-it-on-and-off)). Then
  delete `%LOCALAPPDATA%\oni-moono` (Linux: `~/.local/share/oni-moono`, or the sandboxed Steam's folder
  above). On Windows, Moono also leaves one registry value naming its crash helper,
  `...\OniMoonoWer.dll` under `HKCU\Software\Microsoft\Windows\Windows Error
  Reporting\RuntimeExceptionHelperModules`; Windows ignores it once the file is gone.
- **Caches:** Moono keeps rewritten game files in `%TEMP%\Klei\Oxygen Not Included\oni-moono`
  (Linux: `~/.cache/Klei/Oxygen Not Included/oni-moono`) so later starts are faster. It deletes
  entries it no longer uses and keeps the folder under about 2 GB. Deleting the folder is safe;
  the next start rebuilds what it needs.

### Where updates come from

The item exists in two places:

- **Steam's copy:** `steamapps\workshop\content\457140\<item id>` in a Steam library. Steam
  downloads the item there and updates it.
- **The game's copy:** the original U60 game copies every subscribed mod into its mods folder
  and loads it from there: `Documents\Klei\OxygenNotIncluded\mods\Steam\<item id>` on Windows,
  `~/.config/unity3d/Klei/Oxygen Not Included/mods/Steam/<item id>` on Linux. The loader mod
  runs from this copy. Only the original game refreshes it, at its next start after it saw the
  item change. Under Moono the mod manager skips the item, so a player who always starts
  through Moono keeps an old copy there.

An install updates from Steam's copy, wherever it was first started from (`SteamItem`,
`VersionedStart`). At each start Moono:

1. Finds Steam's copy. It looks in the library that holds the game (`<library>\steamapps\common\…`)
   and in every library of every Steam install (as [Standalone launch](#standalone-launch) finds
   them), for a folder of `workshop\content\457140` whose `moono.json` says
   `"workshopItem": "oni-moono"`. The ID is not fixed.
2. Leaves that copy alone while Steam still has an update of it to download: the library's
   `steamapps\workshop\appworkshop_457140.acf` then names a `latest_manifest` for the item that
   differs from the installed `manifest`. Player.log says so. Without the file or those
   entries, the copy is read, and the file hashes decide.
3. Looks at Steam's copy and at the recorded folder (`state\source`), and installs from the one
   whose version for the game is newer. When that one fails its checks, the other is tried.
4. Records Steam's copy in `state\source`. An install whose source was the game's copy heals
   this way at its next start: Player.log says
   `install: updates come from Steam's copy of the Workshop item, … (was …)`.

Without a Steam copy (a source folder of another kind, or a Steam install Moono can't find),
the recorded folder alone is used, as before.

Such an install has no update badge on the main menu: the
[update check](TWEAKS.md#update-check) asks GitHub nothing, as the item brings the updates. It
does ask when the item has no version for the game. After an update it shows the
["Updated" badge](TWEAKS.md#the-updated-badge), with the notes from the item's
`release-notes.json`, again without a request. `workshop.yml` writes that file from GitHub's
releases list when it lays out the item, after the release is published: the newest 30
releases up to the item's, each with its tag, title, page and notes, in the form of GitHub's
list.

A version older than the installed one for the game is not installed, so nothing downgrades:
neither a start from the game's old copy (its `OniMoono.exe`, or the loader's install button) nor
an item rolled back at Steam. `--use-version` still pins any installed version.

**Versions before this (up to 2026.11.15.02)** read only `state\source`. An install whose
source is the game's copy stays on its version until one of these is done once:

- Run `OniMoono.exe` (Linux: `sh OniMoono.sh`) in Steam's copy of the item, in
  `steamapps\workshop\content\457140\<item id>`. It records that folder as the source.
- Or start the original game twice with the item enabled (clear the launch options for that):
  the first start sees the update and asks for a restart, the second refreshes the game's copy.

**Tests:** `InstallTests.StaleSourceHealsFromSteamsCopy`, `SteamsCopyIsFoundInItsLibrary`,
`SteamsCopyForANewerGameIsNotInstalled` and `LoaderTests.CopyFromAStaleCopyKeepsTheNewerVersion`,
on made-up Steam folders (`ONI_MOONO_STEAM_ROOTS`).

### A game older than the item

The item has no version for a U59 game. The installer installs nothing from it then, deletes
nothing, and says so (`VersionedStart`, `VersionedInstall.SourceNeedsBuild`;
`InstallTests.ItemWithoutAVersionForTheGame`):

- **An install that already has a U59 version** keeps playing it. Player.log says at each start
  that the item has no version for the game's build and where the releases are. The player is
  told once per game build (`state\no-updates`), in a message box (Windows) or desktop dialog
  (Linux): "Moono's Workshop item is for the U60 update (build …) of Oxygen Not Included and
  later. Your game is the U59 update (build 744825). Version … plays on, without updates from
  the Workshop. Moono for your game is on GitHub: …/releases/tag/v2026.11.19.03", the u59
  line's last release. `ONI_HOST_NO_DIALOG=1`
  keeps the dialog away, as for every message.
- **When that game updates to U60,** the next start installs the item's version and switches to
  it, as before.
- **A first start from the item on a U59 game** (`OniMoono.exe` or `OniMoono.sh` there) installs
  nothing and says: "Moono's Workshop item is for the U60 update … Your game is the U59 update
  (build 744825). Install Moono for your game from a GitHub release instead:
  …/releases/tag/v2026.11.19.03".
- **U59 versions installed from the item** predate this and don't know it. With the
  U60-only item they install the U60 version beside their own (about 105 MB on Windows, unused
  until the game updates), keep playing the U59 version, and say nothing. They update with a
  U59 release's setup.

## Versions older than the game data folder

v2026.12.15.02 is the last release without the launcher's
[game data folder](LAUNCHER.md#the-game-data-folder) setting (#210). A version reads the setting
when it is newer than v2026.12.15.02 (`DataFolderGate.LastWithout`). Versions are compared as the
updater orders them (`VersionedInstall.CompareVersions`): by their numbers, a missing one counting
as 0. A development build is named by its commit's date alone (`scripts/release-version.sh`), so
one dated 2026.12.15 counts as older and one dated 2026.12.16 or later as newer. The running
version is always allowed, whatever its name.

An older version uses the default folder whatever is recorded, and its sandbox grants that
folder. While the recorded folder isn't the default (`DataFolderGate`):

- **At start** (`VersionedStart`, Workshop and GitHub installs): a chosen older version doesn't
  play. For a pinned one (`--use-version`, the versions dialogs), the newest installed version for
  the game's build that is newer plays instead. The pin stays, and a message says so once per
  version: "Moono 2026.12.15.02 is older than the game data folder setting and would not use …
  Moono 2026.12.20.01 plays instead. Set the game data folder back to Default to use
  2026.12.15.02." When no installed version for the game's build is newer (the game switched to
  an older update in Steam), the game doesn't start, and the message says how to get back.
- **Kept versions** stay on disk as before ([Disk use](#other-versions)), so Default brings a
  pinned one back.
- **The updater** (`UpdaterService`) refuses Use this version, Back to latest and Update to an
  older version, by its version, before its archive is downloaded. The failure says "Set the game
  data folder back to Default to use this version."
- **A version switched to before the folder was set** (the launcher's Versions, then the System
  page, then Play) doesn't start: Play starts the running version, and the next start falls back
  as above.
- **The versions dialogs** gray an older version, installed or not, with "needs the Default game
  data folder", and the launcher's shows the sentence above its notes.
- **The Workshop install** has no rollback, and a version older than the installed one is never
  installed from the item ([Where updates come from](#where-updates-come-from)). Only
  `--use-version` reaches an older kept version there, and the start refuses it as above.

Back to Default, nothing is refused.

**What this can't cover.** A version older than the setting has none of these checks. Started
from its own folder (an extracted release, setup's install), from another install on the same
machine, or as an install's current version from before the folder moved, it uses the default
folder. Move the game data folder back to Default before going back to such a version by hand
([game-data-folder](tweaks/game-data-folder.md#older-moono-versions)).

**Tests:** `InstallTests.VersionsNewerThanTheLastReleaseWithoutItSupportTheDataFolder` and
`ACustomDataFolderKeepsOlderVersionsFromStarting`,
`GitHubUpdaterTests.ACustomDataFolderRefusesVersionsOlderThanTheSetting`, and
`check-launcher.sh`'s Versions with a custom folder.

## What the installer verifies

**File hashes, for integrity.** Before a version from the item counts as installed:

- Moono hashes every file of its player as it copies it, and checks it against the version's
  release manifest (`oni-moono-…-<platform>.SHA256SUMS`).
- It reads `moono.json`, `mod_info.yaml` and the manifest once, capped (64 KB for the metadata,
  16 MB for the manifest), and uses the bytes it read.

A file missing or not matching, a manifest path outside the folder, or any error while reading
the item installs nothing. Moono deletes the copy, the current version plays on, and the log
says why.

When the item can't be read at all, Moono tells the player once, in a message box (Windows) or
desktop dialog (Linux): "Moono did not install version … from the Workshop item: the
Workshop item could not be read. Version … plays on; Player.log says why." On a first start with
nothing installed yet, it says "Moono could not be installed: …" and exits.

**Missing files at start.** The installed version keeps its release manifest (`SHA256SUMS` in
`player\<version>\`). Before it starts, every player file the manifest lists must be there
(existence only, nothing hashed or repaired). If any is missing, it doesn't start:

- A message box (Windows) or desktop dialog (Linux) names up to five of them, and says to delete
  the version's folder (`%LOCALAPPDATA%\oni-moono\versioned\player\<version>`) and start the
  game again.
- When every missing file is a program file (`.exe`, `.dll`, `.so`, `OniMoono`), its first
  line says they were likely removed by your antivirus.
- Player.log lists them all.

Versions installed before Moono kept the manifest aren't checked.

**No signature check.** The hashes guard against a download Steam hasn't finished or a corrupt
file. They don't guard against a forged item, because the manifests come from the same item.
Moono trusts the Workshop item as Steam delivers it, as the game trusts any mod. Whoever
controls the Steam account that uploads it controls what Moono installs from it. Versions are
compared only to leave out one older than the installed version, which would never play.

**Checking by hand.** The item and every file in it have SLSA provenance from this repository's
`workshop.yml` (`attestation/SHA256SUMS.sigstore.json` in the item, and GitHub's attestations),
and each version's release manifest has its release's provenance. `ci/workshop/verify.sh` or
`verify.ps1`, fetched from GitHub rather than taken from the item, checks all of it
([RELEASES.md](RELEASES.md#verifying-the-workshop-item)).

**The first install you can be sure of** is a GitHub release's setup
([RELEASES.md](RELEASES.md#verifying-a-release)): the GitHub releases are the root of trust. The
first install from the item runs its own `OniMoono.exe` (or `OniMoono.sh`), and whoever controls
the item also writes its Workshop description, so check the item by hand first if you start
there.

## The loader mod

`MoonoLoader.dll` at the item's root (`src/MoonoLoader`) is a plain `KMod.UserMod2` with the
game's Harmony and nothing else. The original U60 game loads it like any mod while the item is
enabled. Under Moono it does nothing. Moono's player runs the game on .NET with its own
`OniMoono*` assemblies, so the loader returns at once, and Moono leaves the item out of its mod
list anyway.

- **Platforms:** the loader takes the item's player for the game process's OS and CPU
  (`PlayerFiles.PlatformFolder`): `windows-x64`, `linux-x64` or `osx-arm64` (the Mac game on
  Apple Silicon). Where the version has no player for it (an item without an `osx-arm64` folder
  on a Mac, an Intel Mac, an ARM Linux), it shows no dialog and no Mods-screen button and leaves
  the game alone; Player.log has `[MoonoLoader] no Moono player for osx-arm64 in this version:
  nothing to do`. Earlier loaders took every OS but Windows for Linux, so
  on a Mac they offered to install the Linux player.

- **At the main menu,** once each start, it shows the game's info dialog "Play with Moono?"
  (`MoonoDialog`). The dialog has:
  - The text "Moono makes Oxygen Not Included run faster. To play with it:".
  - Three numbered steps: click Install & copy launch option; in Steam, paste it into the
    game's launch options; quit the game and press Play.
  - The launch-option line under step 1, in the box of the game's text field. It is one line,
    shortened in the middle when long: `"…\oni-moono\versioned\OniMoono.exe" -- %command%`.
    A small **Copy** button beside it puts the whole line on the clipboard at any time, before
    the install too, and says "Copied ✓" for two seconds.
  - A muted line: "To stop seeing this, disable the Moono mod."

  It stays open until **Not now** (or Escape), and the game carries on. Nothing is added to the
  main menu itself.
- **Install & copy launch option** installs Moono for this game build, in the game's own process:
  - It copies the version the game loaded the loader from into `versioned\player\<version>\`
    with the installer's code (`src/OniMoono.Host/Install/PlayerFiles.cs`, compiled into both),
    and checks every file against the version's manifest.
  - It puts the entry point in place, and `state\source` names the item's folder. That is the
    game's copy; Moono's next start records Steam's copy in its place
    ([Where updates come from](#where-updates-come-from)).
  - It leaves an installed version as it is. When a newer version than the game's copy is
    already the current one, it installs nothing, and that version and its source stay.
  - A first install copies on a thread of its own (`InstallRun`), so the game does not freeze
    for the copy and its checks: the button says "Installing…" and takes no second click until
    the copy ends. A later click finds the version installed and is done at once.
  - Closing the dialog during the copy lets it finish, without touching the clipboard.
    Quitting the game cuts it off. That leaves only the `player\.incoming-<version>-<pid>`
    folder, which the copy renames into place as its last step and which Moono's next start
    removes; the next click copies again.

  Like the installer, the loader checks no signature: it is code from that same item, which the
  game runs as it runs any mod. The GitHub releases stay the root of trust, as for the first
  install above.

  Then the whole line goes on the clipboard, the Copy button says "Copied ✓", step 1 says "Moono
  installed. Launch option copied.", and the button becomes
  **Close game**, so the player can switch to Steam, paste and come back. Close game quits as
  the main menu's Quit to Desktop does (`App.Quit`). Shown again in the same start, the dialog
  opens that way. Each button keeps one width for all its labels, so nothing moves between
  states. The line is the entry point with its full path, as setup uses:
  `"C:\Users\<you>\AppData\Local\oni-moono\versioned\OniMoono.exe" -- %command%` (Linux:
  `"/home/<you>/.local/share/oni-moono/versioned/OniMoono" -- %command%`, the sandboxed Steam's
  folder for a Flatpak or snap Steam, as `OniMoono.sh` picks it; `ONI_MOONO_INSTALL_ROOT` moves it).

  Steam's properties can be changed while the game runs. No helper process is started and
  Steam's configuration is not touched: the player pastes the line.
- **When the install fails,** the dialog becomes an error, as the game's own error dialogs read
  (`KMod.Manager.Dialog`: a title in capitals, the message, OK). It shows the title "COULDN'T
  INSTALL MOONO", the reason, what to do about it where the player can do something, and the
  error itself in a muted line ("Details: …", one plain sentence in English, `ItemInstall.Plain`;
  Player.log keeps the text as it came). The launch-option line and the steps go, as they
  apply only once Moono is installed. **OK** closes the dialog. Where trying again can help, **Try again** sits
  beside it and runs the install again. When that succeeds, the dialog shows the steps,
  installed, with the line copied. By reason (`ItemInstall.FailureKind`):

  | Reason | When | What to do | Try again |
  |---|---|---|---|
  | Moono's download is incomplete or damaged. | A file of the version is missing or doesn't match its manifest; `moono.json`, the manifest or a file can't be read | In the Steam Workshop, unsubscribe from Moono, restart the game, and subscribe again. | No |
  | This version of Moono has no files for your system. | `moono.json` names no player for the platform | Nothing: the reason and the details only | No |
  | Your antivirus blocked or removed a Moono file by mistake. | See below | Nothing: the reason, and the files in the details | No |
  | Moono can't write to its install folder. | Permission denied writing the install | Check that you can write to the install folder, then try again. | Yes |
  | There isn't enough disk space to install Moono. | A full disk (Windows' `ERROR_DISK_FULL` or `ERROR_HANDLE_DISK_FULL`, ENOSPC) | Free up space on the drive that holds the install folder, then try again. | Yes |
  | Moono could not be installed. | Any other error (a file in use, an unexpected exception) | Close other copies of the game and Moono, then try again. | Yes |

  **An antivirus** is the reason (`ItemInstall.Diagnose`; some engines flag Moono's
  `player/OniMoono.dll`) when:

  - Reading, copying or writing a file fails with Windows' `ERROR_VIRUS_INFECTED` (225) or
    `ERROR_VIRUS_DELETED` (226): HResult `0x800700E1` or `0x800700E2`, whatever the exception's
    type (`PlayerFiles.IsVirusError`).
  - The copy finds a file missing or not matching, and the files that are bad are all program
    files (`.exe`, `.dll`, `.so`, the Linux `OniMoono`; `PlayerFiles.IsProgram`), every other
    player file matching. Steam's copy of the item decides where the loader can find it (where
    Steam says it installed the item, `SteamUGC.GetItemInstallInfo`, as `KMod.Steam.MakeMod`
    asks): each bad file whole there means it was taken after the download, an antivirus; bad
    there too, a damaged download. Without a Steam copy (a local mod, or Steam not saying), each
    bad file must be missing or empty. A program file that is there but different stays a
    damaged download, as a truncated file can't be told from a damaged one without its size.

  Moono's files are not malware: such a detection is a false positive, and the text says so. The
  details line names the files: "Your antivirus wrongly flagged player/OniMoono.dll and blocked
  it." (Windows' error), "player/OniMoono.dll was removed after download." (whole in Steam's
  copy), or "player/OniMoono.dll and player/OniMoono.exe are missing or empty." (up to five, then
  "and N more"). At each start, Moono's own check for missing files
  ([What the installer verifies](#what-the-installer-verifies)) says the same when only program
  files are missing: "…is missing N files, likely removed by your antivirus:".

  Trying again can't fix the first three: the loader reads the game's copy of the item, which the
  game copies again only when the item's version changes (`KMod.Manager.Subscribe`).
  Unsubscribing deletes that copy (`Mod.Uninstall`), which waits while the game has the loader
  loaded, hence the restart; subscribing again then copies the item afresh. Player.log
  has `[MoonoLoader] not installed (KIND): …`. Shown again from the Mods screen after a failure,
  the dialog asks again with the steps.

  **Test hook:** in a test build of the loader (not the Workshop item's, built with
  `-p:MoonoTestHooks=false`), `ONI_MOONO_LOADER_TEST_FAILURE` fails the installs the dialog starts, in turn,
  one way each, through the same classification as a real failure (`ItemInstall.TestFailure`):
  a comma-separated list of `damaged`, `no-player`, `antivirus`, `permission`, `disk-full` and
  `other`. Once
  the list is used up, installs run as usual. `tests/e2e/workshop-loader-errors.yaml` (and
  `-zh`) uses it.
- **The Mods screen:** the item's row has a **Play with Moono** button beside its Manage
  button, which shows the same dialog.
- **Translations:** its text is in the game's language where Moono has a translation: the
  `STRINGS.MOONO.LOADER.*` strings of `translations/CODE.po` (`LoaderStrings`, listed in
  `moono.pot` with the Moono Tweaks screen's, docs/tweaks/README.md), read from the item's player
  folder.
- **Built** by `workshop.yml` from its run's commit, against U60's reference assemblies
  (`ci/game-refs.json`, build 766861), and attested with the rest of the item.
- **Tests:** `LoaderTests` (the install, its failures' kinds and the line, without the game);
  `tests/e2e/workshop-loader.yaml` in the original game with a made-up item as a local mod
  (`workshop-loader-zh.yaml` in Simplified Chinese), `workshop-loader-errors.yaml` for the
  error dialog (`-zh` too), and
  `workshop-loader-moono.yaml` in Moono with it also as a Workshop subscription.
