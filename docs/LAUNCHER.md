# The Moono launcher

The launcher is a window before the game: Play, the mods and their updates, the sandbox, and the
same settings as Moono Tweaks. It is off by default. Turn it on with Moono Tweaks' **Use the
Moono launcher** (System), or for one start with `--launcher on`.

- **Off:** the game starts as before.
- **On:** the launcher shows at every start. Play starts the game. Turn it off in the launcher's
  System, or in Moono Tweaks.
- **The sandbox needs it.** The sandbox's level is chosen on the launcher's Sandbox page. While
  the policy file has a level, the launcher shows at every start whatever the settings file
  says, and Use the Moono launcher stays on.

## Pages

The sidebar: Play, Mods (how many are on), Sandbox (its level), Graphics, System,
then the tweaks' sections under Tweaks. At the bottom, Moono's version (its release page) and
the game's build.

- **Play.** Play (the main menu; always the primary button, as on the game's menu, and Enter's),
  Continue (the colony the main menu's Resume would load, with its picture, cycle and when it was
  last played) and Load… (a colony picker). That colony's picture fills the page's top, without
  the black around it, and fades into the page, where the colony's name stands. It does nothing
  when clicked: Continue does. Its place is kept while the saves are read, so nothing jumps. (In
  a contrast theme, or for a save without a picture, a card shows the colony instead, and a click
  on it continues.) Then cards only for
  what needs you: mods broken on this game version, mod updates, websites the sandbox refused. Below, whether a
  newer Moono is out (its version is in the sidebar) and What's new: the release notes, newest first (the Workshop item's notes file when Steam brings Moono, else
  GitHub's releases list), with All releases on GitHub. On a GitHub install, Versions beside it
  ([Versions](#versions)).
- **Mods.** Every installed mod, Workshop and local: its preview, name, version, source, author
  (a Workshop mod's: the name onimaxxing's catalog gives for the mod or another of its uploader's,
  else the uploader's Steam name, kept in `oni-moono/authors.json`), on or off, and at the row's right end its status when it has one:
  a problem first (Flagged by onimaxxing, Broken on this game version, Removed from the Workshop,
  an update running or failed, Files may be missing, Paused, Update available), else, while the
  list is sorted by it, when the Workshop last updated it ("Updated 3 days ago", a date after 30
  days; the mod's panel always has it). Filters, a search (names and authors), a sort (name A–Z or
  Z–A, date added, recently updated, enabled first; the Mod column's header flips A–Z and Z–A), Update for one mod, Update all, and
  a pause button at a Workshop row's end. Check for updates and Add mod beside the page's title, and under it Updates: In game,
  Before Play or Manual ([Paused mods and Manual](#paused-mods-and-manual)). The selected mod's panel, right of a line down
  the page and scrolled apart from the list: its preview, its author
  (a link to their Workshop page), Open folder, its Workshop page, a Workshop mod's Updates (its status, Update now, Pause or
  Resume updates), its description, its newest release notes, and onimaxxing's security analysis.
- **Sandbox.** The level (Off, Relaxed, Standard, Strict), what the sandbox refused in the last
  week (Allow adds a refused website, or the folder of a refused folder or file, to read), the
  allowed URLs (a host, a `*.` wildcard host or a URL prefix: Add, Remove), and the allowed
  folders (docs/SANDBOX.md, "The policy file"): each with Read or Read and write, and Remove.
  Add takes a typed full path, or with none typed opens the system's folder picker
  (`SDL_ShowOpenFolderDialog`); a new folder is shared to read. A folder set to Read and write
  that holds a program says so: the sandbox shares it to read (the same check, run in the
  background). A broad folder gets a warning on its row, and under the field while it is typed:
  a whole drive ("This gives mods your whole D: drive."), the user's folder or one holding it,
  Documents, Desktop, Downloads or the application data folders (AppData; `~/.config`,
  `~/.local`; `~/Library`). A folder that no longer exists says so. Neither is refused. Each change is written to `policy.json` at once and applies from the next start.
- **Graphics, System, the tweaks' sections.** The rows of Moono Tweaks, written to the
  same `settings.json` at each change. A row the launch options set, or a tweak the last game run
  found unavailable on this game version, is grayed out.
- **System's folders.** Under System's rows, the Game data folder
  ([The game data folder](#the-game-data-folder)), then each folder with its path and Open (the
  system's file manager). A folder that doesn't exist is left out.
  - Saves: where the game puts a new colony. That is `cloud_save_files/STEAM_ID` while the
    game's Default to cloud saves is on (`SavesDefaultToCloud` in `kplayerprefs.yaml`), else
    `save_files`.
  - Mods: the game's `mods` folder.
  - Logs and crash reports: the folder of `Player.log`, where crash reports and dumps are
    written too.
  - Moono settings: the `oni-moono` folder with `settings.json`, `mods-installed.json` and
    `launcher.log`.
  - Game files: the game's install folder.
  - Moono: the `oni-moono` folder with Moono's installed versions (`%LOCALAPPDATA%`,
    `~/.local/share` or `~/Library/Application Support`, or the running install's).

  While Hide personal paths in the log is on (the default), paths show as `Player.log` writes
  them: the home folder as `%USERPROFILE%` or `~`, a Steam ID as `<steam id>`.

Changes apply when you press Play.

## Search

The field at the sidebar's top searches the whole launcher (`LauncherSearch.cs`). While it has
text, the results take the page's place, under their headings:

- **Go to.** The pages and parts of them (Load a colony, Allowed folders, Game data folder, each
  folder…). A press goes there, with the keyboard on that part.
- **Mods.** By name or author, the first 6, each with its check box and Update. A press opens the
  mod on the Mods page; the heading and Show all open the Mods page with the same search.
- **The options and tweaks**, under their sections, each with its switch or choices, which work
  there as on the section's page. The heading opens the section.

Every word has to match, in any order and whatever the case (`SearchMatch.cs`), as in the in-game
Moono Tweaks screen. A tweak is searched by its title, line, tooltip, choices, launch option and
English title. What matches in the title comes first. The words found are marked. Down goes to
the first result, and Enter opens it (on a tweak it goes to the switch, and changes nothing).
Escape or × empties the field and brings back the page as it was. Back returns to a search left
through one of its results.

## The game data folder

The game keeps its data in one folder: saves, mods and `mods.json`, `kplayerprefs.yaml`, key
bindings, unlocks, retired colonies, blueprints and mods' config files. It is
`Documents\Klei\OxygenNotIncluded` on Windows, where OneDrive often syncs it, and Unity's persistent
data folder on Linux (`~/.config/unity3d/Klei/Oxygen Not Included`) and macOS
(`~/Library/Application Support/unity.Klei.Oxygen Not Included`). System's Game data folder
moves it (#210):

- **Default:** the game's folder.
- **Local app data** (Windows): `%LOCALAPPDATA%\Klei\OxygenNotIncluded`, outside Documents and
  OneDrive.
- **Custom…:** the system's folder picker; the data goes to `Klei\OxygenNotIncluded` in the chosen
  folder, as in Documents. A folder that is one already is used itself, never nested: a
  `Klei\OxygenNotIncluded` (or `Klei/Oxygen Not Included`), a `Klei` folder (its
  `OxygenNotIncluded`), or a folder holding the game's `kplayerprefs.yaml`.

Under the choices, "Now in:" names the folder the game uses; a chosen one that differs shows apart
as "Chosen:", so a canceled or failed move leaves no doubt. For any folder but the default the row
says "This disables Steam Cloud for saves." Choosing changes nothing. **Move files** checks the
folders, asks, then moves.

**What moves.** The whole folder. On Linux and macOS that folder also holds what stays:
`Player.log` and `Player-prev.log`, Unity's `prefs`, Moono's `oni-moono` settings, crash reports and
Klei's `Agreements` (the data collection choice, which the game reads through
`Util.GetKleiRootPath`, not moved). Workshop mods stay in Steam's library.

**Steam Cloud.** Klei's Auto-Cloud rule for the game is fixed to the default folder's
`cloud_save_files/STEAM_ID`, so cloud saves can't follow. Moving away from the default:

- each cloud colony becomes a local one, as the load screen's Convert all to local does
  (`LoadScreen.ConvertColonyToLocal`: its folder moved to `save_files`; a name already there gets
  " (cloud)"), and Steam removes the cloud copies;
- `SavesDefaultToCloud` in `kplayerprefs.yaml` is set to `Disabled`;
- while that folder is active the game runs as without Steam Cloud
  ([game-data-folder](tweaks/game-data-folder.md)): its cloud and local buttons don't show.

Moving back to Default converts nothing back to the cloud; the game's own buttons do that.

**The question.** The file count and size, the cloud colonies that become local, "Files stored
only online will be downloaded." when OneDrive's Files On-Demand keeps some online only, and, for
a copy, that the old folder is kept.

**A target that holds game data** (settings, saves or mods; for Default, anything: a run of the
original game leaves a `kplayerprefs.yaml` there) is merged into by Move files, file by file:

- a file only the current folder has comes in;
- a file both have with the same size and SHA-256 is skipped;
- a file both have that differs comes from the current folder (the one the player has been
  using), and the target's is first moved, never deleted, to a kept `OxygenNotIncluded.replaced-DATE`
  folder beside it (on Linux and macOS `… .replaced-DATE`), by the same relative path. So is a
  target's file where the current folder has a folder of that name, or the other way round;
- the target's other files stay.

The question says what happens before Move, for example "3 files in FOLDER will be replaced by
your current ones (kept in ….replaced-DATE)." and how many identical files are skipped. **Use this
folder** stays as the other way: the game switches to the target as it is, nothing copied or
merged. After the merge System lists the replaced files' folder with its size, date, the folder
they were replaced in and Delete (asks first), as the kept old folders.

**The current folder missing** (its drive unplugged): any choice is a switch, not a move of
nothing: "FOLDER isn't there. Switch to Default?", and Switch records it as Use this folder does.
No folder is made for the missing one.

**Checks before anything changes** (`DataFolderMove.PreCheck`):

- the game isn't running, and no mod update or mod copy is in progress;
- the target isn't the current folder, inside it or holding it, nor in or around Moono's, the
  game's or the Workshop's folders (or LocalLow's Moono settings on Windows);
- the target and its `Klei` folder aren't a link or junction, and the game data holds none (the
  sandbox shares no folder through a link);
- the target is empty, or holds game data (a merge, or Use this folder), or is the default;
- Moono can write there, and the path leaves the game's files under Windows' 260 characters;
- with the sandbox on, the target's drive keeps Windows permissions (not exFAT or FAT32);
- across drives: free space for the copy and 64 MB more.

**The move** (`DataFolderMove.Run`):

1. A journal, `oni-moono/data-folder-move.json` in the local application data folder (outside
   both data folders), is written before anything changes, and again before each step.
2. On one drive, with no file online only: the folder (or each entry) is renamed. A merge first
   renames the target's files that are replaced to its `.replaced-DATE` folder (on the target's
   drive), then brings in each entry the target lacks (a folder whole).
3. Across drives: every file copied with its times, then each copy read back and checked against
   the original's size and SHA-256. The progress shows with Cancel.
4. The cloud colonies are made local in the new folder.
5. Only then the active folder is recorded, in `oni-moono/data-folder.json` beside the sandbox's
   policy folder, where the sandboxed game can't write (settings.json is in a folder it can).
6. After a copy, the old folder is renamed `OxygenNotIncluded.moved-DATE` (on Linux and macOS a
   `… .moved-DATE` folder with the entries that moved); so are the identical files a merge by
   renames left behind. System lists it with its size, date, the folder it came from and Delete,
   which asks first (the path under the question, where it wraps), then deletes in the background
   (the window keeps drawing; the folder's buttons wait for it). The done dialog has **Delete old
   folder** beside Close, which asks the same; when the old folder is in OneDrive it says OneDrive
   keeps syncing it until it is deleted. Nothing is deleted by itself.

A failure or Cancel before step 5 undoes everything: a merge's replaced files go back first, renames
go back, the partial copy is deleted, the record stays, and the dialog names the file (in use by another program, the drive full, a
copy that doesn't match, an online-only file whose cloud app isn't running). Closing the window
during the move cancels it: the window stays until the undo ends, then closes. Closing it during
the check, or the check's Cancel, drops the check: a later one never takes its outcome. A move cut short
(a crash, a power loss, the launcher killed) is finished or undone from the journal at the next
start, by the launcher or by the game, before anything reads the folder: before the switch it is
undone, after it finished; `launcher.log` and `Player.log` say which, and the launcher tells the
player once at its next start ("A game data folder move was cut short": undone, the data still in
FOLDER, or finished, the data now in FOLDER). The undo deletes a copy only while its original is
still there, moves an entry back only where nothing is, and puts a replaced file back only once
what came in its place is undone; one it can't put back stays in the `.replaced-DATE` folder,
listed on System.

**At the game's start.** The game reads the record (in the sandbox, its launcher hands it over)
and `Util.RootFolder` answers the folder from the first read, before `kplayerprefs.yaml`,
`mods.json` and the mods are read. A recorded folder that isn't there (its drive unplugged) stops
the start with a message, rather than a new empty folder. So does a record that can't be read (a
damaged `data-folder.json`): where the data is isn't known, so neither the game nor the launcher's
Play starts with the default's. The launcher opens on its own in either case (when it isn't off by
`--launcher off`), Play goes to System, and System says why. With the record damaged, a choice's
button is **Use this folder**, which asks, then writes a new record and keeps the damaged one as
`data-folder.json.unreadable`. The original game, without Moono,
keeps using the default folder.

**Older Moono versions.** A version from before this setting (v2026.12.15.02 and older) would use
the default folder. While another folder is set, Moono doesn't start one: the versions dialogs gray
it, and a pinned one is passed over for the newest version that knows the setting
([INSTALL-MODES.md](INSTALL-MODES.md#versions-older-than-the-game-data-folder)). An older version
started from its own folder can't be stopped: set the folder back to Default before going back to
one by hand.

**Mods that build the path themselves.** Mods that use `Util.RootFolder`,
`KMod.Manager.GetDirectory` or their own folder follow the move (PLib's options do). A survey of
2,902 Workshop mods' code (December 2026) found 24 that build `Documents\Klei\OxygenNotIncluded`
themselves from `Environment.SpecialFolder.Personal` and use it, all under 4,000 subscribers
(Antigravity, Advanced Storage, Critter Settings Manager, Auto Rename Dupes, Plant Settings
Manager, StorageNetwork, Worldgen Designer among them). Their own config files stay in Documents
on Windows. On Linux and macOS, two mods put files in the mods folder through
`Application.persistentDataPath` (Wandering Star, Better Build Menu). No mod calls
`Util.GetKleiRootPath`.

## Mods

The on/off is the game's own (`mods/mods.json`, each mod's `enabledForDlc`), for the DLC
context the game's Mods screen shows: Spaced Out's when it is installed and not turned off on
the main menu, else the base game's. The launcher writes it only while the original game isn't
running (it writes the file when it quits).

The Workshop data comes from Steam's own API (ISteamUGC), with the game's `steam_api` started
in the launcher as the game (app 457140), its callbacks taken by manual dispatch as the
sandbox's broker takes them: the subscribed items, their state and download progress, their
page details (title, description, preview), and the updates ("Mod updates" below).
Steam is let go before the game starts (in the sandbox the broker starts it again). Without
Steam the list shows from `mods.json` and the mods' folders.

**Formatted text.** A mod's description and release notes, and Moono's What's new, are drawn
with their formatting (`MarkedText`): headings, bold, italic, underline, strikethrough, bullet
and numbered lists, quotes, code, rules and links. Descriptions are the Workshop's BBCode;
Steam's change notes page is HTML, turned back into BBCode; Moono's releases are Markdown.
Lines written as a list (`- like this`) are list items. Pictures and videos are left out,
tables and spoilers are plain text, and brackets that are no Workshop tag (`[WIP]`) stay. A
link opens in the browser, only for `http` and `https`; hovering shows the address it really
goes to, without Steam's redirect page. The whole text is selected and copied as one.
Descriptions are cut at 700 characters and release notes at 600.

**Rich text.** Mod titles and descriptions may hold TextMeshPro's rich-text tags, which the
game's Mods screen draws (ModsScreen.BuildDisplay sets the title on a LocText). The launcher
draws `<color>` (with its `<#RRGGBB>` shorthand, `#RGB(A)`, `#RRGGBB(AA)` and TextMeshPro's
named colors), `<b>` and `<i>` wherever it shows a mod's title or description (`RichText`); it
drops the other tags TextMeshPro knows (`<size>`, `<u>`, `<sprite>`, ...), makes `<br>` a line
break and keeps `<noparse>`'s text. What TextMeshPro wouldn't read as a tag (`<3`, an unknown
name, an unreadable color) stays text, as in the game. Bold is the semibold
face, each word where the plain text has it, and italic is the text's picture slanted
(SDL_ttf's own italic runs small letters into each other), so a styled title takes the same
room as its plain text. The search, sorting, screen readers, selection and copying, and the log use the
visible text. A color is drawn as given unless it is under 4.5:1 on a surface text sits on (the
palette's own rule, "Contrast" below); then it is mixed toward the text color just far enough,
so its hue still shows.

Moono's own Workshop item ([INSTALL-MODES.md](INSTALL-MODES.md)) is no mod: the launcher tells
it by its `moono.json` marker in Steam's install (else in the game's copy), never by its ID, and
leaves it out as the game does (`OwnWorkshopItem`). It isn't listed, checked for updates,
added, copied or removed by the sync. Its `mods.json` entry and `mods/Steam/<id>` copy stay as
they are: the original game runs the item's loader mod from that copy. What earlier launchers
recorded of it (its record and history in `mods-installed.json`, its kept copies in
`mod-versions`) is dropped. An item Steam hasn't downloaded yet can't be told until it has.

- **Subscriptions:** the list is `mods.json`'s mods with Steam's subscribed items
  (GetSubscribedItems). An item subscribed but not in `mods.json` yet shows with its check box
  disabled, and while Steam downloads it its row shows the download's progress. With Updates
  set to Before Play (the sync below) the launcher adds it once Steam has installed it, and Play
  waits for those downloads (with its Play without updating); off, the game adds it, off, on its
  next start. A mod unsubscribed while the launcher is open leaves the list. Changes made while
  the launcher is open, in a browser or in Steam, show without a restart: Steam's subscribed, unsubscribed and item-installed
  callbacks (1321, 1322, 3405) read the list again once they stop for 0.5 s (a collection sends
  one an item; at most 3 s after the first), and the new items' page details (title, preview)
  are asked for together, without Check for updates' once-a-minute limit. Should Steam not send
  them, the window taking the focus (SDL's focus-gained event, on Windows, Linux and macOS)
  reads the subscribed items again and the list when they changed. The launcher listens; it
  never subscribes or unsubscribes.

- **Sync (Updates set to Before Play):** the setting is the player's "the launcher updates my
  mods", so with it on the launcher also does the game's start-up sync of its Workshop mods
  itself, from what Steam already has on disk, so the game finds nothing to do and never asks
  for a restart. It runs when Steam's items or their details are read again, when the setting
  is turned on, and before Play; never while the game runs, nor for a mod an update is busy
  with or a paused mod; one log line a change. It decides as the game does (KMod.Steam.UpdateMods,
  KMod.Manager.Subscribe, Unsubscribe and LoadModDBAndInitialize, build 766861):
  - subscribed, no entry: once Steam has installed it, Steam's copy is copied whole to
    `mods/Steam/ID` as KMod.Mod.Install does, and an entry added at the list's end, off, in the
    shape the game writes (`label` with the platform, ID, the upload's `rtimeUpdated` as
    `version` and the mod's title; `status` 1, Installed; `enabled`, `enabledForDlc`,
    `crash_count`, `reinstall_path`). The row is then a normal one: turning it on only sets
    its `enabledForDlc`, as the game's Mods screen does.
  - an entry whose `label.version` isn't the upload's, whose kinds of content (ModArchive's
    port of the game's scan: DLLs, strings, translations, animations, layerable files) differ
    from Steam's copy's, or whose status is NotInstalled, ReinstallPending or CannotInstall:
    Steam's copy copied over it (the update's install, which keeps the mod's config files),
    `label.version` the upload's, Installed; on or off as it was. UninstallPending: the same,
    turned off (the game uninstalls it, then adds it anew, off).
  - an entry no subscribed item matches: what KMod.Manager.Unsubscribe does, `mods/Steam/ID`
    deleted and the entry removed; when the folder can't be deleted, UninstallPending and off.
  - Local and Dev mods, and Corrupted entries: nothing.

  Steam's copy is used only when Steam says it is installed, not downloading or out of date,
  and its install is the upload the details name, so a version and its files never disagree;
  newer uploads stay with Update. A roll back keeps `label.version` and the kinds of content
  (Roll back refuses another kind), so the game keeps it and so does the sync. In the other
  modes the launcher writes none of this and leaves it all to the game.

- **Update available:** the game's copy (`mods.json`'s `label.version`, the upload time of the
  copy the game unpacked) is older than the Workshop's upload; for a mod without that, Steam's
  item state says so or its install is older than the upload. A removed or private item says
  Removed from the Workshop instead. With Updates set to Before Play (In game is the default;
  `settings.json`'s `modUpdates`), Play downloads them first, with their progress and Play
  without updating. It never updates Moono itself. A paused mod's newer upload waits: its row
  says Paused, with the upload's date under it.
- **Updates:** how Workshop mods update, a segmented control under the page's title, the chosen
  mode's line under it ([Paused mods and Manual](#paused-mods-and-manual)):
  - **In game** (the default): "No change from the original game. Requires a game restart on mod
    updates." The game's own start-up sync updates the mods.
  - **Before Play:** "Moono updates mods before the game starts. No game restart on mod
    updates." The launcher's sync and updates before Play, as above.
  - **Manual:** "Disables all mod updates, for those who want fine control." Only Update and
    Update all change a mod.

  `settings.json`'s `modUpdates` is `"before-play"` or `"manual"` (none: In game). A file from
  before the modes has `updateModsBeforePlay`: true is read as Before Play, false or none as In
  game. Before Play also writes `"updateModsBeforePlay": true`, so an older Moono reads it the
  same.
- **Release notes:** the Workshop's change notes (its changelog page: Steam's API has none), the
  newest one; for an update, the version onimaxxing has and the one installed. Steam
  rate-limits those pages, so the launcher asks politely (ReleaseNotesStore): only for the
  selected mod, once it stayed selected 300 ms, one request at a time, compressed, and keeps
  what came on disk by the mod and its upload (`oni-moono/notes/ID-UPDATED.json`), so a mod's
  notes are fetched once an upload. A refusal (429, with its Retry-After) or a failure is
  asked again after 2, 5 and 15 seconds, then says "Couldn't load the release notes." with
  Retry; it is never shown as "no notes", nor kept.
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

## Mod settings

A mod with PLib settings has a Settings button in its panel. It opens the mod's options in the
launcher: switches, numbers (a slider beside those with a range), text and lists, under the mod's
own headings, with a search above 12 options, Reset to defaults, Cancel and Save.
Every mod is read in the background when the Mods page opens, so the button is there as soon as a
mod is selected.

- **No mod code runs.** `ModSettingsReader` reads the DLL's metadata and instructions with
  Mono.Cecil: the class given to `RegisterOptions`, its `[Option]`, `[Limit]` and `[ConfigFile]`
  attributes, and the defaults its constructor sets. A default the constructor works out (or sets
  after a branch) isn't known and shows as "Mod default".
- **Texts** come from the mod's `LocString` fields, the strings it registers by key and its `.po`
  files, in the launcher's language when the mod has it. A name in braces (`{SOLIDTRANSFERARM}`)
  is filled in with what the mod's code pairs it with, else the game's name for that id; one only
  the running game knows (`{Hotkey}`) stays. An option without a text shows its property's name.
- **What stays in the game:** colors, buttons, custom controls and options built in code. The
  dialog says so when a mod has some; a mod with nothing else has no Settings button.
- **Saving** (`ModSettingsFile`) reads the settings file again, puts in only the options changed
  and moves the new file over the old one. Unknown content stays (but comments, which PLib drops too), an enum keeps its form (name or
  number). Nothing is written while the game runs, to a file that can't be read, outside the
  `mods` folder or through a link in it: a sandboxed mod chooses the file's name, and the launcher
  runs outside the sandbox.

## Continue and Load

Continue and Load start the game straight into a colony, past the main menu.

- **Continue** loads the save the main menu's Resume would: the newest save whose DLC fits the
  DLC that is on, as `SaveLoader.GetLatestSaveForCurrentDLC` picks it, if the Resume button would
  show for it (not from a newer game). Clicking the colony card under the buttons does the same.
- **Load…** lists the colonies last played first, one row per colony folder: a chevron, its
  picture, name, cycle, when it was last played, its DLC, and how many saves it has at the
  right. The heading counts them ("214 colonies · 5,012 saves", "12 of 214 colonies" while
  searching). The search has the typing when the picker opens and filters the colonies by name,
  ignoring case. A click on a colony opens or closes it (several can be open); an open one lists
  all of its saves, newest first, each with a Load at its right, and a click on a save loads it.
  A save the game wouldn't load says why in amber and can't be picked; so does a colony none of
  whose saves would. On the keyboard the rows are one group: Down from the search goes to the
  first colony, Up and Down move, Enter, Space or Right opens a colony (Right again goes to its
  first save), Left closes it (on a save, goes to its colony), Enter on a save loads it. Escape
  clears the search, then closes. The picker shows no keyboard hints.
- Saves are read from `save_files` and `cloud_save_files`, headers only, on up to four threads
  off the window's, and kept by file and write time. The picker draws only the rows in view, and
  each colony picture is read and decoded off the window's thread the first time its row shows,
  four at a time.
- With 5,000 saves in 200 colonies (Linux, Xvfb, a release build), the headers take about
  100 ms in the background, the picker's first frame 30 ms (most of it shaping its text for the
  first time), a scrolling frame 0.2 ms (0.5 ms at the 95th percentile) and a keystroke in the
  search at most 2.3 ms. The game's Load screen reads every header two to four times on its main
  thread each time it opens (two reads: 240-340 ms for the same saves with the game's own code
  on .NET 10), lists 20 colonies a page and decodes their pictures there too; with 4,637 saves
  the original took 1.5-2.3 s to open it ([research/load-screen-many-saves.md](research/load-screen-many-saves.md)).

The launcher passes `--load-save PATH` to the game (through the sandbox too), and
[load-save-at-start](tweaks/load-save-at-start.md) has the main menu resume it as the game's
own Resume does. Play still goes to the main menu.

## Mod updates

ONI's Workshop mods are legacy items: one zip each, which Steam's ISteamUGC::DownloadItem
supports only in part ("will not work with legacy ISteamRemoteStorage workshop items", though it
often does). And the game copies a mod into `mods/Steam/ID` only when `label.version` changes,
so a stale copy there can outlive a fixed Steam install. An update (`ModUpdates`) therefore runs
these steps, each logged with Steam's EResult to `oni-moono/launcher.log`:

The Workshop's details come in queries of 50 mods (7 for 320), one at a time, with the full
descriptions (so the panel's text doesn't change after a mod is selected), from the Workshop
itself, not Steam's cache: when the launcher opens, kept for its session, and again on Check for updates
(once a minute at most). Busy, Limit Exceeded or no answer in 10 seconds asks again after 2, 5 and 15
seconds, then the page says Couldn't check for updates, with Retry; the rows keep what they last
knew. The log has each check's query count and time.

1. **The current upload,** from the Workshop uncached: its update time, file handle and size. A
   removed or private item ends here: Couldn't update: not on the Workshop.
2. **Steam first:** with Steam's state Needs Update, DownloadItem at high priority, and its
   DownloadItemResult_t. Never asked again while Steam has the item downloading or pending. 30
   seconds with no bytes and no Downloading state asks once more, then moves to step 4; so does
   an overall limit (2 minutes, and a minute for each 6 MB) and a failing result.
3. **Steam's install checked:** its time no older than the upload's (less 10 minutes, Mod
   Updater's margin) and its file the upload's size.
4. **Else the upload directly:** ISteamRemoteStorage::UGCDownloadToLocation of the upload's file
   (the legacy path; the game's own repair of a corrupt mod and Mod Updater use it) to
   `oni-moono/mod-updates/ID.zip`, its size checked and opened as a zip. Then, only while the
   game isn't running, Steam's own legacy file (GetItemInstallInfo's path) is replaced with it
   the way the game's SteamUGCService.ForceDownloadContent does (a file beside it, swapped in),
   so the upload, Steam's copy and the game's agree and the game's start-up sync has nothing to
   copy or download again.
5. **The game's copy,** from Steam's install or the download, as the game installs one
   (KMod.Mod.Install): `mods/Steam/ID` replaced, made beside the old one and swapped in,
   with `mods.json`'s `label.version` the upload's time, `status` Installed and no
   `reinstall_path`. The game's next start then finds its copy current
   (KMod.Manager.Subscribe compares `label.version`) and keeps it. Only while the original game isn't running: otherwise the row says Installs
   when the game closes and the launcher installs it then.

   The game deletes a mod's config files when it reinstalls one; the launcher keeps them, as
   GitHub updates do: files only the old folder has go into the new copy, and the upload's own
   files win. Code (`.dll`), content folders, `archived_versions` and `mod.yaml`/`mod_info.yaml`
   are never kept. If a kept file would change the kinds of content the game finds (so the game
   would reinstall the mod at its start), none are kept and the log says why. A failed install
   leaves the old folder as it was.

   The copy (hundreds of MB for some mods) is made off the window's thread, so the window and
   the screen reader keep working; the row says Installing until it is done, and Play waits for
   it. The launcher's disk work on mods (these copies, Steam's replaced file, the records, the
   sync's reinstalls and removals) runs one job at a time, and every write of `mods.json` and
   `mods-installed.json` reads, changes and writes the file under one lock. The game is checked
   again just before the copy; started meanwhile, the row says Installs when the game closes.

After each install the launcher records it in `oni-moono/mods-installed.json`, beside
`settings.json`. The record holds the upload's file handle and time, and a SHA-256 of its content (each
file's path and bytes, in order: the same for the zip and for it unpacked). The file is written
whole through a temporary file. A recorded mod is out of date when the Workshop's upload isn't
the recorded one, or the game unpacked another copy since (`label.version`). Steam's flags and
install time are hints only. When the record is of an older upload but Steam's install and the
game's copy are both of the current one (Steam and the game updated the mod themselves), the
mod is current and the record is written again from Steam's install. The hash isn't compared
with the game's copy: mods write their config files into their folders.

With Updates set to Before Play, the game also leaves out its own forced downloads, which judge
by Steam's install time
([verified-mod-updates](tweaks/verified-mod-updates.md)). Otherwise a mod the launcher updated
directly could be reinstalled, with a restart prompt, at every start.

The row shows Queued, Downloading N%, Installing, then Updated only once the game's copy is the
upload; else Couldn't update and the reason (offline, Steam error N, not on the Workshop, the
download's size, not a zip, timed out), with Retry. Before Play waits for the updates
still running (each step retries a stall or a timeout once by itself). When one fails, Play stays
off and the page says what and why ("Couldn't update DGSM (Steam error 2)", "Couldn't check for
updates (Steam is offline)"), with Retry, which has the keyboard's focus (Enter retries), and
Play without updating; the game starts only when the updates succeed or the player chooses.
Pressed before the first check of the Workshop has answered, Play waits for it ("Checking for
updates…", with Play without updating), so an early Play or Enter doesn't skip the updates.
Local and dev mods are never touched by Before Play; a local mod from GitHub updates when
its Update is pressed (next section). A Workshop mod rolled back to a kept copy is left out of
Before Play: its row says Update available, and its Update (or Update all) is the player's. So is
a paused mod, until it is resumed.

### Files may be missing

Steam's Verify integrity doesn't cover Workshop items, and Steam keeps no per-file hashes of
them. So when the launcher opens, off the window's thread and without the network
(`WorkshopFiles`), it compares each installed Workshop mod with what Steam recorded in
`steamapps/workshop/appworkshop_457140.acf`:

- **Steam's install** against the item's `size`, the sum of its files' sizes to the byte (72
  items on two machines, every one exact). A legacy item (`ugchandle`, every ONI mod) is one zip,
  `UGCHANDLE_legacy.bin`, of that size; one of another size that still opens as a whole zip is
  another upload (the direct update below put it there) and is fine. A SteamPipe item (a
  manifest) is a folder whose files must add up to at least that size.
- **The game's copy** (`mods/Steam/ID`) against Steam's install, when its `label.version` says
  it was made from that upload: every file of Steam's must be there, a DLL at its size. Mods
  rewrite their config files, and add their own, so other sizes and extra files are fine.
- **Structure:** Steam's folder or the game's copy missing or empty.

A mod that fails says Files may be missing, in amber, is listed under Needs a look, and gets an
Update button even with no update. Player.log has a line for each (`mods: NAME (Workshop ID):
files may be missing: WHY`): the launcher's when it shows, else the game's own check at its
start, off its main thread. The Update is the one above: Steam's install, when whole, makes the
game's copy again; else the item's files come again, with the download's progress in the button.
The mod is checked again once it ends.

What makes Steam fetch an item's files again, tried on Linux's Steam client (a file deleted,
cut, or the item's folder deleted, then `DownloadItem(id, true)`, then Steam restarted):

- **Legacy items:** nothing. DownloadItem answers OK in under a second (`workshop_log.txt`:
  "Download item ID result : OK") and downloads nothing; GetItemState still says Installed and
  GetItemInstallInfo still names the deleted file. A restart of Steam doesn't notice either. The
  update downloads the upload with `UGCDownloadToLocation`, as the game's own repair does, and
  puts it back as Steam's file (its folder made again). The file was the upload's to the byte,
  and Steam kept it after a restart and the next DownloadItem.
- **SteamPipe items:** DownloadItem at high priority checks the files: a deleted or cut file
  came back in a second, with GetItemDownloadInfo's bytes (0 of 352, then 352 of 352: the
  missing chunk only) and DownloadItemResult_t OK. The update asks for it once, then installs.

Steam's own files (`appworkshop_457140.acf`) are never written. The launcher's Steam runs
outside the sandbox, so none of this goes through the sandbox's Steam broker.

## Paused mods and Manual

A Workshop mod can be held at the copy installed: **paused** (In game and Before Play), or
every Workshop mod in **Manual**. A held mod changes only when the player presses its Update
(or Update all, Update now). The hold isn't the launcher's alone: the game's own start-up sync
and mods that update other mods (Mod Updater, PeterHan's ModUpdateDate, which queries the
Workshop itself and downloads with `SteamUGC.DownloadItem` or
`SteamRemoteStorage.UGCDownloadToLocation`, then copies the files) meet it too.

- **The pause.** A Workshop row has a pause button at its end (a tooltip says Pause updates or
  Resume updates; a screen reader hears "Pause updates for NAME"). A paused row's status says
  Paused, with "Newer upload DATE waits" under it while the Workshop has a newer upload, else
  "Kept at DATE" (the installed upload's). It has no Update button: Resume first. The panel's
  Updates: for a mod with a newer upload, Update now and Pause updates; for a paused one, Resume
  updates only; for a current one, Pause updates. The Paused tab lists them, with their count.
  A paused mod isn't counted under Out of date, nor updated by Update all or Before Play.
  Resuming one in Before Play runs the sync at once. The Versions list and Roll back are as
  before.
- **Manual.** The pause buttons and the Paused tab go, every mod being held. The pauses are
  kept and come back when the player leaves Manual. A row with a newer upload says Update
  available (paused or not), and the panel has Update now only. The Play page has no mod-update
  card then, but one line, "3 of your mods have newer uploads.", and Review updates, which opens
  Mods on Out of date. It never holds Play.
- **Leaving Manual** with newer uploads waiting (not counting paused mods) asks first: "Switching
  to in-game updating: 3 mods have newer uploads and will update the next time the game opens.
  This is not reversible." (to Before Play: "Switching to updating before Play: 3 mods have newer
  uploads and will update before the game starts. This is not reversible."), with Stay in Manual
  and Switch.
- **Where it's kept.** `settings.json`: `modUpdates` and `pausedMods` (Workshop IDs). The player
  reads them at every start, with or without the launcher.

**How the hold works.** The game and every mod reach the Workshop through Steamworks.NET, and
Moono ships its own build of it ([PORT.md](../src/ThirdParty/Steamworks.NET/PORT.md)), in the
sandbox or not. At its start the player holds each Workshop entry of `mods.json` that is
installed (status Installed, with a `label.version`) and paused, or every one in Manual; Moono's
own Workshop item never. For a held item:

- a query's result (`ISteamUGC::GetQueryUGCResult`) gives the installed copy's upload time
  (`label.version`) as `m_rtimeUpdated` when the upload is newer, so the game's
  KMod.Manager.Subscribe finds the same version and Mod Updater nothing newer;
- `GetItemState` never says Needs Update;
- `GetItemInstallInfo` gives the installed copy's time, and the game's copy (`mods/Steam/ID`) as
  the folder. Steam itself keeps downloading the newest upload into its own install; the game
  would otherwise scan that one's kinds of content and reinstall the mod when they differ;
- `DownloadItem`, and `UGCDownload` or `UGCDownloadToLocation` of the item's upload file (as a
  query named it), are refused.

The launcher talks to Steam on its own (outside the game), so it still sees the newest upload.
An item subscribed but not installed yet isn't held: the game adds it as before. A mod that
calls `steam_api64` itself (its own P/Invoke, not through Steamworks.NET) isn't covered.

`Player.log` has a line at the start: the mode and each paused mod with its kept copy's date
(`mods: updates In game, 1 paused: NAME (Workshop ID) kept 2026-12-03 10:12 UTC`; in Manual the
count held), and one when a query first names a held mod's newer upload (`mods: NAME (Workshop
ID) held: kept DATE, newest upload DATE`), and for each refused download. The game's own Mods
screen shows nothing of it.

Not done: a warning when a mod another enabled mod depends on is paused. Neither `mod_info.yaml`
nor the launcher's Workshop query has the dependencies (Steam's required items need the query's
children, which the launcher doesn't ask for yet).

## Local mods from GitHub

Many mods are also released on GitHub, and some only there. A local mod (`mods/Local`; never
`mods/Dev`, and never another loader's folder such as `mods/SideLoaded`) can name where its
updates come from, and the launcher then offers them. Updates are manual: the row says Update
available, and nothing is installed until Update is pressed. There is no auto-update and no
pinning, and these mods are not part of Before Play.

- **An update manifest.** A mod's `LauncherMetadata.json` names one, in either of the two formats
  in use: the flat one (`UpdateIndexName`, `UpdateIndexURL`, `RepoURL`, `Author`) and the
  nested one of ONI-ModLauncher (`ModStaticId`, `Authors`, `Updates.UpdateIndexUrl`). The
  manifest lists `mods` with `staticID`, `version`, `minimumSupportedBuild`, `modName` and
  `downloadURL`; it is read leniently (a trailing comma, as published, is fine). The mod's
  entry is the one with its `mod.yaml` static ID; a copy whose ID the manifest doesn't list is
  offered nothing. An entry without a download on GitHub shows its version only.
- **Plain GitHub releases.** A mod added from a GitHub link records the repository, the zip's
  name with its version and build numbers left out (`SurvivalNotRequired_1.2.6.zip` matches
  `SurvivalNotRequired_1.2.7.zip`), its static ID, its folder in the zip and the release.
  The update is the newest release (not a pre-release) with a zip of that name, but only once
  the zip is opened and holds a mod with the same static ID; a zip of that name without it is
  skipped. When no recent release has the zip, the row says Lost on GitHub. Nothing is guessed.

Versions are free-form: the launcher compares them for difference only, and the newer one is the
later release. A version whose `minimumSupportedBuild` is above the game's build is skipped, and
the panel says which build it needs.

**What it asks.** api.github.com answers 60 requests an hour without an account, so it is asked
only on Check for updates (once a minute at most) and when adding a mod, with the last answer's
ETag (`If-None-Match`; a 304 isn't counted). The answers are kept in
`oni-moono/github/`, the last check's findings in `oni-moono/github-updates.json`, so a row
says Update available across launches without asking again. When the limit is used up the page
says until when; when GitHub can't be reached it says so, and the panel links to the release
page and copies the download link, as the Moono updater does.

**Integrity.** Every downloaded file, zip or manifest, must match the SHA-256 the API lists for
its release asset (`"digest": "sha256:…"`); a file without one isn't fetched, and a mismatch is
rejected with a plain error. A manifest hosted elsewhere can't be checked: its versions show, its
downloads aren't offered.

**Mirrors.** For places where github.com downloads are slow or blocked, System's Download through
takes a mirror's address, a proxy that takes the github.com link after it
(`https://mirror.example/https://github.com/…`). Only the files' bytes go through it: the
release list and each file's SHA-256 still come from api.github.com, so a mirror can't swap a
file. A pasted mirror link in Add mod (a prefix proxy embedding the github.com link, or a host
mirror keeping GitHub's path) resolves back to the repository, and the github.com repository is
what is stored.

**Zips.** A mod's folder is the one holding `mod.yaml` (else `mod_info.yaml`) closest to the
zip's top: files at the top, one top folder, or a bundle of several (listed, to pick one or
more); `archived_versions/` is not a mod. The static ID is `mod.yaml`'s `staticID`, else the
game's `<folder>.Local`, so such a mod keeps its folder's name. Version and
`minimumSupportedBuild` come from `mod_info.yaml`. Zips and folders are untrusted: a path
outside the mod's folder, an absolute path, a link, a repeated entry, more than 50,000 files,
2 GB unpacked or a zip over 512 MB is refused, and nothing in them is run. .NET reads Deflate64
(SurvivalNotRequired 1.2.6's zip uses it). .rar, .7z, .tar.gz and source-only releases aren't
supported.

**Installing.** The update is unpacked beside the mod's folder and swapped in, as the game
installs a mod. Files only the current folder has (a mod's config, its settings folder) are
carried over; old code (`.dll`), content folders (`anim`, `strings`, `worldgen`…),
`archived_versions` and `mod.yaml`/`mod_info.yaml` are not. Workshop updates and the sync keep
a mod's config files the same way. Only while the game isn't running.

**Security analysis.** A GitHub mod's says Not reviewed: GitHub uploads are not reviewed by
onimaxxing.

## Kept versions and roll back

When the launcher replaces a mod (a GitHub update, a Workshop update it installs, a roll back),
it first keeps the replaced copy as a zip in `oni-moono/mod-versions/<Local|Steam>/<mod>/<content
hash>.zip`, beside `settings.json` and outside `mods/`, so the game never loads it. The last three
per mod are kept; older ones are deleted. Logs the mod wrote into its folder (`*.log`, `log.txt`,
a `logs` folder) are left out, so a changed log doesn't make a second copy of the same version.
Each install is recorded in
`oni-moono/mods-installed.json` (its `installed` object, beside the Workshop records): version,
date, the build it needs, where it came from (Workshop, GitHub, a file) and the kept copies.

The panel's Versions lists the installed copy, then the kept ones, each with Roll back. A trash
icon beside it, drawn while the pointer is in the row or the keyboard is on one of its buttons,
deletes that copy after a question ("Delete 1.5.2?"). Roll back
asks "Roll back to 1.5.2?" (Cancel, Roll back), keeps the current copy, swaps the kept one in as
an update is, and carries over the current folder's own files. The row then offers the newer
version again: nothing is pinned.

A Workshop mod's roll back must survive the game's start-up sync. KMod.Manager.Subscribe
reinstalls a mod from Steam when its `label.version` (the upload's time) or its
`available_content` differs from the installed one. `available_content` isn't saved: the game
scans the installed folder for it (DLLs, strings, translations, animations, layerable files).
So the launcher leaves `label.version` as it is and refuses a roll back whose kept copy has other
kinds of content than the current upload ("it has other kinds of content than the Workshop's
upload…"); a kept copy of the same kinds stays. The record marks it rolled back, so its row says
Update available even though `label.version` is current.

## Adding a mod

Add mod, beside Check for updates, opens a panel in the side panel's place:

- **From a file:** a mod's zip or folder, chosen with the system's picker (zips, or a folder's
  `mod.yaml`) or dropped on the window. Several at once open together, each mod with a check box,
  and one Install adds the checked ones. A file that can't be opened is named above them; of
  several versions of one mod only one can be checked, at first the newest.
- **From GitHub:** a release or repository link. A release with an update manifest lists its
  mods, with a search; otherwise the release's zips (a repository link: its recent releases'
  zips). Picking one downloads it (checked against its SHA-256) and opens it.

Before Install the panel shows the version, the game build it needs (an older game can't install
it), where it goes (`mods/Local/<static ID, else the zip's folder>`) and its security analysis:
Not reviewed. Install writes the folder and a `mods.json` entry as the game's KMod.Local makes one
(`label.version`: Mono's hash of the folder's name), off: turn it on in the list. Only while
the game isn't running. A folder that holds another mod is refused.

**The same static ID twice.** The game never compares static IDs: it loads both mods, each
with that ID as its Harmony ID, so their patches would run twice. The panel warns, naming the
installed mod, and the new one is installed off.

Under the sources, the opened mod's details and Install are pinned to the panel's bottom while
the list above them scrolls, so a long list never hides Install; details taller than about half
the panel scroll on their own. When everything fits, they follow the list.

The sources end with "Only use mods from authors you trust." and, while the sandbox is off, a
line about it with a link to the Sandbox page.

## Versions

On an install that has the GitHub updater (a [GitHub install](INSTALL-MODES.md#github-install),
or a release's player, which makes one on its first Update), the Play
page's bottom line has **Versions** beside What's new, and What's new has **Other versions…**.
Both open the game's versions dialog, here before the game: a version that crashes on start or
never reaches the main menu can be switched from without the game.

- **The same rows and rules as the game's dialog.** The launcher asks the same updater
  (`GitHubUpdate.Versions`, `GitHubUpdate.Send`, `Install.UpdaterService`), so nothing is decided
  twice. Each row is a version and its tags (latest, playing, installed, pinned); a release for
  another game update is grayed and can't be used. Choosing a row shows its release notes.
- **Use this version** switches to the chosen version, downloading it first when needed; it is
  pinned unless it is the newest for the game. **Back to latest** unpins. **Update** (shown when
  the update check found a newer release) unpins and installs the newest.
- **Inline.** The job's progress shows above the buttons: the version, the step ("Downloading
  1.2 MB of 7.6 MB") and a bar, with **Cancel**. A failure shows its reason and details there,
  with **Retry** where trying again can help. The texts are the game dialog's, in the game's
  language.
- **No restart.** Once a job is done the dialog says "Moono 2026.12.20.01 starts when you press
  Play", and Play starts it: `state\current` names it and the launcher starts the install's
  entry point (`UpdaterService.StartAfterLauncher`, `Program.RunLauncher`) in place of the game
  it would start, in the sandbox too at the policy's level. Play or Quit with a job running
  cancels it.
- **Keyboard and screen readers** as the Load picker: Tab reaches the rows, Up and Down move
  along them, Enter chooses one, Escape closes the dialog (or cancels a running job). The rows
  are a list's items named by the version and its tags, the chosen one selected, a grayed one
  disabled; the bar is a progress indicator.
- **A custom game data folder.** While the [game data folder](#the-game-data-folder) isn't the
  default, a version older than that setting is grayed with "needs the Default game data
  folder", and choosing it shows "Set the game data folder back to Default to use this version."
  above its notes ([INSTALL-MODES.md](INSTALL-MODES.md#versions-older-than-the-game-data-folder)).
- The launcher stays off by default. The game's versions dialog and `--use-version` work as
  before.

## Keyboard, pointer and contrast

- **Keyboard.** Tab and Shift+Tab move through everything in reading order: the sidebar, then the
  page's controls. A group is one Tab stop whose members the arrow keys move between: the
  sidebar, the Play page's cards, the filter chips, the mod list, the Load picker's rows, the
  level cards and a setting's choices. Enter or Space presses the focused control; on a mod's
  row Enter selects it and Space turns it on or off, and its own buttons (pause, Update) are
  Tab's or Right's next stop. A key held down presses once. Ctrl+F (Cmd+F) goes to the page's search, else
  the sidebar's; pressed again there, the sidebar's.
  Page Down and Page Up go through a list a page at a time, Home and End to its first and last
  row; elsewhere they scroll the page. In the mod list, the Load picker and Add mod's list,
  typing goes to the next name that begins so (`NameTyping.cs`; Space still turns a mod on or off
  unless the name goes on with one). The Menu key (Shift+F10) opens the right click's menu. A
  dialog opens with the focus on its main button (Cancel when the main one deletes or lowers the
  sandbox), an open menu on the choice in use; closed, they give it back to what had it before.
  Where the focused control goes (a removed row's button), Tab goes on from the one before it. A
  focused control shows its tooltip as the pointer's does.
  Escape closes the What's new and lower-level dialogs and
  clears a field. A click on the page behind What's new, Load game, Versions or a mod's settings
  closes it too, but not while a version installs or a setting isn't saved; a dialog with a
  question waits for its answer. Enter on the Play page plays when nothing else has the focus. The focus ring
  (the text color, 2 units outside the control, as the crash window draws it; 3 units wide with
  a contrast setting) shows only while
  the keyboard is used: a press of the pointer hides it, as the crash window's
  `keyboard_used`. A control the keyboard reaches in a scrolled list is scrolled into view.
- **Back and forward.** The mouse's side buttons, Alt+Left and Alt+Right (Cmd+[ and Cmd+] on
  macOS) or a keyboard's own keys go through the pages as a browser does, each as it was left: its
  scroll, the chosen mod and filter, Add mod's pane (`PageHistory.cs`). Back closes an open menu
  or dialog first, but not a mod's settings or work under way.
- **Pointer.** A hand over everything that clicks, a text beam over fields, the arrow
  elsewhere. Every control has a hover look (the crash window's accent), a pressed look and a
  disabled one; check boxes, switches, chips and links take presses in at least 32 units
  around them.
- **Touchscreens.** A finger moved up or down scrolls what it is on, which runs on when the finger
  lifts (not with reduced motion) and stops at the next touch (`TouchScroll.cs`); it then presses
  nothing. A double tap selects a word, and a finger held still opens the right click's menu.
- **Text size.** Windows' text size (Settings, Accessibility) makes the whole window larger, as a
  browser's zoom does, as far as its pages still fit the display. A change shows at once.
- **Selectable text.** Read-only text can be selected and copied, as on a web page: headings,
  descriptions, status lines, empty states, the mod panel, the Sandbox page and the dialogs'
  text. Text inside a control isn't, so a press there does what the control does: buttons,
  links, tabs, the sidebar's pages, menu items, the mod rows, the Play page's cards and the
  Load picker's rows. Tooltips aren't selectable either (they close when the pointer leaves
  what they describe). A drag selects (past a panel's edge it scrolls) and goes on into the
  texts around it, in the order they are drawn, within the part of the window it began in (the
  sidebar, the page, the side panel or the dialog; `TextSelection.cs`); Shift+click takes the
  selection there. Texts are copied a line each, those side by side with a space between. A
  double click selects a word and a triple click a paragraph, and dragged on from there it goes
  by whole words or paragraphs; Ctrl+C (Cmd+C) copies and Ctrl+A
  selects the text the selection began in. The selection goes with another page or mod, or when a dialog opens or
  closes.
  Text cut with an ellipsis is copied whole, and whole in a tooltip. A right click's menu copies
  (the paragraph under the pointer when nothing there is selected) or selects all of the text; on
  a link that opens a web page, it copies the address.
- **Text fields.** The searches, the site field and the mod sources' fields edit as each system's
  text boxes do. Windows and Linux: Ctrl+Z undoes, Ctrl+Y or Ctrl+Shift+Z redoes, Ctrl with the
  arrows moves by words and with Backspace or Delete deletes one, Ctrl+A, C, X and V (and
  Ctrl+Insert, Shift+Insert and Shift+Delete) select all, copy, paste and cut; Ctrl+Alt (AltGr)
  types characters. macOS: Cmd for the commands, Cmd+Shift+Z redoes, Option for words, Cmd with
  the arrows for the line's start and end and with Backspace to delete to the start, Ctrl+A and
  Ctrl+E the line's start and end. Home, End and Shift extend the selection; typing or a paste
  replaces it, and a paste's line breaks become spaces. Typing is undone a word at a time; a
  paste, a cut, a deleted word or selection and Escape's clear are a step each. In a field whose
  text is saved as it is typed (Download through, a mod's settings) Escape leaves it as it is. A field keeps
  its history until its text is replaced from outside (a site added). A click places the caret,
  Shift+click extends the selection, a drag selects (past the field's edges the text scrolls),
  a double click selects a word (dragged on, whole words), a triple click all of it, and Tab into a field selects its
  text. Text longer than the field scrolls to keep the caret in view. An input method's
  composition shows underlined at the caret, its candidates under the field. A right
  click's menu has Undo, Cut, Copy, Paste and Select all.
- **Undo.** Reset section and Turn all off become Undo until a row of the section changes.
- **Messages.** A short message at the bottom stays 4 seconds; one that says what went wrong at
  least 10, longer the longer it is, and for as long as the pointer is on it.
- **The window's place.** It opens where it was closed, with the same size, and maximized if it
  was (`launcher-state.json`, `WindowPlace.cs`): whole on its display, centered when that monitor
  is gone, and smaller than its least size on a display that has no room for it. `-monitor N`
  still picks the display, and the window keeps its place when it was on that one.
- **Contrast.** All text, muted and disabled included, is at least 4.5:1 on every surface it
  sits on (the window, the sidebar, panels, a hovered or selected row, a field), the controls'
  outlines and the focus ring at least 3:1 (`LauncherUiTests` checks the palette, the contrast
  variants below included).
- **Contrast themes.** With a Windows contrast theme on (Settings, Accessibility, Contrast
  themes) the launcher draws in its colors (`SystemContrast`, `Theme.FromSystem`): the window
  and its text, the disabled text for muted text and dividers, the button text for the
  controls' outlines, the link color for links, the selection's colors for the primary button
  and the title bar's caption buttons under the pointer (close included, not red), and the
  window's text for the focus ring. A hovered or selected row is the window tinted as far as
  every text color keeps 4.5:1 on it. A system color that falls short of the contrast its use
  needs gives way to the window's text. A change of theme shows at once. macOS' Increase
  contrast (and GNOME's high contrast, read when the launcher opens) keeps the launcher's
  colors with the text at full contrast, stronger dividers and outlines, and a wider focus
  ring.
- **Scaling.** The window follows the display's scale (Windows' 125 % or 150 %, a Retina
  screen's 2): its logical size is its pixels over the scale, so text and controls keep their
  size; the smallest window is 900 × 600 units.
- **Screen readers.** Every page reaches screen readers through each system's accessibility API
  ([Screen readers](#screen-readers)).

## Progress on the taskbar

While the launcher downloads or installs mods (Update before Play, an update from the Mods
page, a new subscription's add, a GitHub update or roll back, Add mod) the taskbar button on Windows and the Dock icon on macOS show its progress (`TaskbarProgress`,
`TaskbarIcon`): the mean of the mods that ran since it showed, a download by its bytes and an
ended one as done, or a busy bar while nothing is known yet (queued mods, Add mod). When the
last one ends the progress goes; on Windows a failed one shows the red bar for 3 seconds
first. Windows sets it through `ITaskbarList3` once Explorer made the window's button (again
after Explorer restarts); macOS draws a progress bar over the app's icon in the Dock. Without
either it logs one line and goes on. Linux shows none: its docks read a D-Bus signal
(`com.canonical.Unity.LauncherEntry`) that the launcher has no light way to send, and the
launcher's window doesn't belong to the menu entry `setup.sh` writes.

## Title bar

On Windows and macOS the launcher draws its own title bar: a 32-unit strip (macOS: its 28-point
title bar) with the app's icon and "Moono" above the sidebar, in the window's colors. The
sidebar's large icon and name give way to it. Linux keeps the window manager's title bar.

- **Windows.** The window keeps its native frame: the shadow, Windows 11's round corners and
  the edges that resize it. A subclass of SDL's window procedure (`WinTitleBar`, installed
  before AccessKit's) gives the caption's height to the client area and answers
  `WM_NCHITTEST` (`TitleBar.HitTest`): the top edge resizes, the strip is the caption, and the
  drawn minimize, maximize (restore) and close buttons are Windows' own caption buttons. So a
  drag moves the window and snaps it, a double click maximizes or restores, a right click or
  Alt+Space opens the system menu, Win+arrows work, and hovering maximize shows Windows 11's
  snap layouts. The buttons are 46 units wide, in Windows 11's look: a faint tint under the
  pointer, close red (#C42B1C) with a white glyph, the restore glyph while maximized. Their
  hover and press come from Windows' non-client mouse messages; a click sends the system
  menu's command. Maximized, the client area is the monitor's work area (a taskbar that hides
  itself keeps 2 pixels to come back on). Screen readers see the three buttons as buttons
  named Minimize, Maximize (Restore) and Close.
- **macOS.** The title bar stays the system's, transparent over the content with its title
  hidden. The traffic lights stay native and the strip leaves room for them. The title bar
  drags the window and its double click does what the system's setting says.
- **Inactive window.** The name and the button glyphs dim while the window doesn't have the
  focus, unless the pointer is on a button.
- **Scaling.** The strip and its buttons follow the display's scale, on another monitor's too,
  and the glyphs' straight lines stay on whole pixels at 100, 150 and 200 %.

## Screen readers

The launcher gives screen readers a tree of its window through AccessKit
(github.com/AccessKit/accesskit-c, built from source by `scripts/build-accesskit.sh`): UI
Automation on Windows (Narrator, NVDA), AT-SPI on Linux (Orca) and NSAccessibility on macOS
(VoiceOver).

- **What they read.** The sidebar's pages and tweak sections as tabs, the selected one marked;
  buttons, links, check boxes, switches (on or off), the sandbox's levels and a setting's choices
  as radio buttons, headings and text; the mod list as a list whose rows say their place
  ("2 of 40"), are selected or not and hold the mod's check box; the sort's menu; the Load
  picker's colonies as a tree whose items open to their saves, a save that can't be loaded
  disabled with the reason; the toast as a polite live region. Text fields (the searches, the
  Sandbox page's website) give their value, caret and selection, and the placeholder as their
  name. Names are the drawn text, so they follow the launcher's language
  ([Translations](#translations)). Each element's box follows the display's scale.
- **What they do.** A screen reader's press, focus, open or close, scroll, and a field's value,
  typed text or selection go the same way the keyboard and pointer do: a press is Enter on the
  control. The tree's focus is the keyboard's. The What's new, lower-level and Load dialogs are
  modal: the page under them is left out of the tree.
- **Only while one listens.** The tree is built only while an assistive client is active
  (Windows asks for it, AT-SPI's `IsEnabled` is on, VoiceOver asks); otherwise a frame does no
  extra work. Building it adds about 0.1 ms to a frame's build (median 0.2 to 0.5 ms without it, 0.3 to 0.5 ms with it, per page, measured on Linux). `oni-moono/launcher.log` notes when a screen
  reader turns it on and off.
- **Without it.** A missing or broken library, or `ONI_LAUNCHER_A11Y=0`, leaves the launcher as
  it was and logs "no screen-reader support" once. On Linux without a session bus or AT-SPI
  nothing waits: AccessKit connects on its own thread.
- **The sandbox.** The launcher runs outside the sandbox (the sandboxed game is its child), so
  UI Automation reaches it as any other window: with the sandbox on, screen readers read the
  launcher the same. The game's window, which the launcher presents in the sandbox, exposes no
  tree; the game's UI has none of its own.
- **Size.** `accesskit.dll` 0.45 MB (0.21 MB in the zip), `libaccesskit.so` 2.01 MB
  (0.85 MB); `libaccesskit.dylib` is built on macOS runners (`.github/workflows/macos-launcher.yml` logs its size).

- **Known gaps.** AccessKit's AT-SPI adapter has no expanded state yet: Orca hears a colony
  open by its saves appearing. UI Automation reports the keyboard focus only while the window
  has the system's focus.

## Copies without Steam

An Epic copy (or any copy without `steam_api`) has no Steam client and no Workshop. The launcher
starts no Steam there, and the same holds for a Steam copy while Steam doesn't answer:

- The Play page shows no mod-update card. (The store is told by EOS's SDK or the Epic Games
  Launcher's `.egstore` folder.)
- The Mods page lists the local mods (`mods/Local`, `mods/Dev`, often Workshop mods copied by
  hand) with their own preview (`preview.png`, else a tile) and their `mod.yaml` description.
  Update, Update all, Check for updates, Updates and the pause buttons, the Out of date and Paused filters, the
  Workshop page and the release notes are left out, except for local mods from GitHub, whose
  Check for updates and Update work without Steam.
- **Security analysis.** onimaxxing reviews Workshop uploads; local mods aren't analyzed.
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
- **The window.** SDL 3 and SDL3_ttf (our builds, as the crash window uses them on Linux
  and macOS; beside the player on Windows too), drawn with SDL's renderer by a small toolkit of
  ours (`src/OniMoono.Host/Launcher`): the crash window's palette and fonts (Gabarito, Red Hat
  Mono), dark or light as the system is, the system's fonts for other scripts after them
  ("Translations"). Loaded only when
  the launcher opens, so a start without it loads neither. A window that can't open (no
  display, no SDL) logs why and the game starts as without the launcher. On macOS it registers
  `ApplePersistenceIgnoreState` as the game's window does: after a run that crashed, AppKit
  asks no "reopen its windows?" question, which held the window before its first frame.
- **Frames.** A frame is drawn when an event comes, four times a second when nothing happens,
  and at the display's rate while something moves or Steam's overlay is open (the overlay
  draws only in the window's presents; Steam's FPS counter reads the low idle rate otherwise).
  Mod previews are read and decoded on worker threads, the rows' thumbnails scaled down there,
  so a frame only uploads them.
- **Why not the crash window's code.** The crash window is native C per system (Direct2D on
  Windows, our own rasterizer on Linux and macOS) and shows one dialog. The launcher's pages
  read and write what is all .NET already (the settings and its catalog, the policy file, the
  block log, the update check, Steam's broker code), and need lists, scrolling, text fields and
  pictures on three systems. One managed toolkit over SDL draws them the same everywhere.
- **The game's UI isn't involved.** Mods that patch the game's UI don't reach the launcher.

## Translations

- **Which language.** The one the game would use, read before it starts as its
  `Localization.Initialize` reads it: `SelectedLanguageType` in `kplayerprefs.yaml` (a language
  the game ships, such as `ru_klei`; a translation mod, whose `strings.po` header names the
  language; or none). Without a choice the game shows English, and so does the launcher: the game
  never goes by the system's language. A language Moono has no translation for stays English.
  The launcher's log names the choice (`launcher: language ru (...)`).
- **The text.** The launcher's own strings (`STRINGS.MOONO.LAUNCHER.…`, LauncherText) are in
  `translations/moono.pot` with the Moono Tweaks screen's, and each `translations/CODE.po` holds
  their translations, the same files the in-game screen and the messages before the game read.
  The Tweaks pages show the catalog's translated rows, sections and choices, as the in-game
  screen does. A string a translation lacks, or whose placeholders differ, shows in English.
  Dates follow the language's `DATE_FORMAT` (a .NET date format; numbers, not English month
  names). A few rare technical reasons (Steam's error details, a download's size check) and
  onimaxxing's own texts stay English.
- **Fonts.** Gabarito has Latin only. Cyrillic, Vietnamese's letters and CJK come from the
  system's fonts after it, as for mod names in other scripts: Segoe UI, Microsoft YaHei, Yu
  Gothic and Malgun Gothic on Windows; DejaVu Sans and fontconfig's font for each language on
  Linux (`FontConfig.cs`), which also finds the player's fonts in Steam's Linux container
  (`/run/host/fonts` there), on NixOS and in the home folder; Arial, PingFang or Hiragino, Apple
  SD Gothic Neo and last Arial Unicode on macOS. The language's own CJK font comes before the
  others, so shared Han characters take its shapes. The game's own CJK fonts are
  TextMeshPro atlases SDL_ttf can't read, so no font is shipped for them. A Linux system without
  a CJK font shows boxes for Chinese, Japanese and Korean.
- **Fitting.** Buttons grow to their label; a label that still doesn't fit is cut with an
  ellipsis and logged (`launcher: text: ID's label doesn't fit`), as is a string missing from the
  language's .po (`launcher: text: no CODE translation of KEY`).

## Testing

- `scripts/check-launcher.sh` (a linux-player job): every page drawn, then a script of clicks
  whose writes it checks (a tweak's switch, the sandbox's level, a typed and an allowed website,
  an allowed file's folder, a typed folder switched to Read and write and its program note, a
  typed broad folder's warning, a folder no longer there, a mod's check box), then the keyboard alone: every page from the sidebar, a control on each
  reached by Tab, Space on a mod's row and a switch, Enter on a level card and What's new,
  Escape closing it, a folder added by Enter, its access switched by the arrows and Space, and
  removed by Enter; then the Load picker's search, opening a colony and loading a save, by the
  pointer and by the keyboard (`ONI_LAUNCHER_NO_GAME=1`: Play ends there, without the game, and
  an original game running on the machine, another test's, doesn't count as the player's);
  then a text field's editing (typing, undo and redo, a word deleted, Shift selecting, cut,
  paste, double, triple and Shift clicks, a drag, a long text scrolling, Escape's clear undone);
  then the Game data folder (`pick:PATH` as if the picker gave PATH; script steps wait while a
  move runs); then Updates with a sample Workshop update waiting (Manual written, the Play page's line and
  Review updates, leaving Manual asked first, a row paused by the pointer and resumed by the
  keyboard); then Add mod (a zip dropped, installed off, a newer zip replacing it, Roll back putting the kept
  copy back); a mod title in rich text (the search and a copy see its visible text); Add mod's
  Install and details in sight under a 40-mod list scrolled to its end
  (`ONI_LAUNCHER_SAMPLE_GITHUB=N`: any GitHub link finds a sample manifest of N mods, no
  network); then Versions on a GitHub install (`ONI_TEST_GITHUB_INSTALL`, e2e's local release
  server): the list, a switch by the pointer that Play then starts, a failed switch's reason by
  the keyboard, Back to latest unpinning, Escape closing it; then the pages, Add mod and the Load picker in German, Japanese and Russian, chosen in
  `kplayerprefs.yaml` as the game writes it: no string untranslated, no button label cut.
  Each launcher run ends after 120 s (a FAIL naming its log), and each run's `launcher.log` is
  kept in `OUT/logs/`; the macOS workflow uploads them with the captures.
- Screen readers: `scripts/check-launcher.sh` also reads and drives the window through AT-SPI
  on a private bus (`scripts/launcher-atspi.py`: the Play page, a mod's row and check box, the
  site field's text and caret, a switch, Versions' list, the Load tree, each acted on through
  the API; with a sample Workshop mod, the update modes as a radio group and a row's pause button), and
  starts once without any bus. `scripts/check-launcher-windows.sh` (a windows job, after
  `scripts/build-windows.sh debug`) does the same through UI Automation
  (`scripts/launcher-uia.ps1`), on the second monitor without the focus, after the title bar's
  checks (`scripts/launcher-titlebar.ps1`: the frame, `WM_NCHITTEST` at the edges, the strip
  and the buttons, the buttons through UI Automation; `-Maximize`, by hand only, also the
  maximized client area, as maximizing asks Windows to activate the window);
  `.github/workflows/macos-launcher.yml` through Accessibility (`scripts/mac-launcher-a11y.py`).
- `tests/e2e/launcher-play.yaml`: Play starts the game, which shows no launcher of its own.
- `tests/e2e/launcher-data-folder.yaml` and `launcher-data-folder-back.yaml` (Windows,
  `scripts/e2e-windows/run.py`; the first with and without `--sandbox`): Local app data moved by
  the keyboard, then Continue loads and saves the colony there and Documents gets nothing; and the
  move back to Default. `launcher-data-folder-custom.yaml` and `launcher-data-folder-custom-back.yaml`
  do the same on Linux (with and without `--sandbox`) and macOS (`scripts/e2e-macos/run.py`) with a
  custom folder in the run home (`pick:`): the default folder keeps only what stays.
  `launcher-data-folder-merge.yaml` (Windows) and `launcher-data-folder-custom-merge.yaml` (Linux,
  macOS) start with the data in a custom folder and an older copy of the save and a
  `kplayerprefs.yaml` in the default (`data_folder:`), merge back to Default and load the current
  save; the default's own are in its `.replaced-DATE` folder. `scripts/check-launcher.sh` covers the
  merge's question, the replaced files' row and Delete, a copy's Delete old folder, a missing
  folder's switch, a damaged record's Use this folder and the told recovery.
  `scripts/sandbox-check-mac.sh … datafolder` plays the local saves case in the macOS sandbox from
  a custom folder.
- `ONI_LAUNCHER_SCRIPT="page:sandbox;click:level:Strict;capture:FILE;quit"`: steps one a frame
  (LauncherWindow.RunStep; held while a game data folder move runs, but for `wait:`, `capture:`,
  `click:data-cancel`, `key:escape` and `close`):
  `page:`, `click:` a widget's id, `pick:` a folder (the Game data folder's picker), `hover:` one
  (no press),
  `type:`, `drop:` a path or several with `|` between (as if dropped on the window), `touch:` a widget and `swipe:N`
  (a finger held on it, moved N units down; `release` lifts it), `back` and `forward`, `key:enter|escape|tab|shift+tab|space|up|down|left|right`, `wheel:N` (notches, negative
  down), `tabto:` and `arrowto:` a widget (Tab or Down until it has the focus), `focus:` (logs
  whether it has), `has:` (`*END` in place of an id: the widget whose id ends so), `visible:`
  (logs whether it was drawn inside the window),
  `capture:`, `play`, `quit`, `close` (the window's close button). `ONI_LAUNCHER=on` shows the launcher as `--launcher on` does.
- `ONI_LAUNCHER_CAPTURE=DIR` draws each page and writes it to `DIR/NAME.png`, then closes
  (`ONI_LAUNCHER_AUTOPLAY=1`: as if Play was pressed). `ONI_LAUNCHER_THEME=light|dark` picks
  the theme; `ONI_LAUNCHER_CONTRAST=aquatic|desert|dusk|night-sky` draws as in that Windows 11
  contrast theme, `increase` as with Increase contrast, `off` as without (the system's setting
  is never changed for a capture); `ONI_LAUNCHER_PROGRESS=0.4|busy` holds the taskbar's
  progress there; `ONI_LAUNCHER_SIZE=WxH` sizes the window (in units);
  `ONI_LAUNCHER_TEXT_SIZE=150` draws as with Windows' text size at 150 %; `ONI_LAUNCHER_STEAM=off`
  leaves Steam alone; `ONI_LAUNCHER_OFFLINE=1` fetches no
  previews or notes and never asks GitHub; `ONI_ONIMAXXING_CATALOG=FILE` reads the catalog from a file.
- `ONI_LAUNCHER_MOVES=1` logs `moved: ID by X,Y on PAGE` for each widget drawn somewhere else
  than in the frame before on the same page, with the same mod, dialog and window size: something
  that came late and pushed it. `ONI_LAUNCHER_SLOW=N` makes the background reads (the saves, the
  mods' settings, the catalog, a kept data folder's size) take N ms longer, so that a page is
  drawn before they end.
- `ONI_LAUNCHER_TRACE=1` logs a line per frame: what woke it (an event or the wait's timeout)
  and after how long, the events taken, the frame's build and present in ms, the bytes
  allocated, the texts shaped (a page's first frame shapes its own), and the time from the
  frame's first input event to the end of its present.
- Test runs (`ONI_HOST_NO_DIALOG=1`) show no launcher unless `--launcher on` asks, and open no
  page or folder (`Sdl.Open`: an Open button or a link a script's key lands on only writes a
  line to stderr), so a test never puts a browser or file manager window on the desktop.
- The unit tests: `LauncherTests` (the decision, the settings, the policy, the block log, the
  mods list, the catalog), `ModUpdatesTests` (each update path against a made-up Steam, the
  details' batches and backoff), `ModSourcesTests` (both `LauncherMetadata.json` formats, the
  manifest with its trailing comma, links and mirrors, asset names, zip layouts and refused
  paths, the SHA-256 check, kept copies' rotation, carry-over, the shared records file),
  `TweakTranslationTests.LauncherVersionsText` (Versions' progress, failures and rows),
  `GitHubUpdaterTests.PlayAfterALauncherSwitchStartsTheEntryPoint`,
  `DataFolderTests` (the game data folder's pre-check, its rename and copy, the cloud colonies,
  and faults: a full disk, a locked file, a copy that reads back changed, Cancel, a crash before
  and after the switch recovered from the journal, a target with other files or with game data,
  moving back to Default),
  `ModHoldsTests` (the settings' mode and pauses and their migration from Update before Play,
  the mode and pause rules, which mods are held, the hold in Steamworks.NET: a query's result
  rewritten, downloads refused, other items untouched),
  `LauncherUiTests` (the pointer and look per state, the hit
  targets, the palette's contrast), `RichTextTests` (the tags as TextMeshPro reads them, cuts,
  the colors' contrast).

## Not done yet

- macOS: the window and the sandbox's launcher run on macOS too, untested there (no Mac here).
