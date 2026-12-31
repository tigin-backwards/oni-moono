# Tweaks

Moono also speeds up some of the game's code. Most tweaks don't change gameplay and are on by
default. Those that do are off by default: the ones under **changes gameplay** below, and
incremental path probes, which changes only which of two routes of the same cost a Duplicant
takes. Toggle any of them in **Moono Tweaks** on the main menu. Measured gains are in
[PERFORMANCE.md](PERFORMANCE.md#the-tweaks).

How the tweaks work, and how to write and translate one: [tweaks/README.md](tweaks/README.md).

## Choosing them

On the main menu, **Moono Tweaks** (under Mods) has a sidebar of sections and the chosen
section's rows, each with an on/off switch (or its choices) and a line on what it does, and its
measured gain where it is large enough to notice. Hovering a row says how it works and its launch
option. The [Moono launcher](LAUNCHER.md) shows the same sections and writes the same file.

The player's options come first, in two sections:

- **Graphics**:
  - The renderer: auto (the default), Vulkan, Direct3D 11 (Windows only, to opt in to) or
    OpenGL. Auto is Vulkan, falling back to Direct3D 11 on Windows and then OpenGL; on
    integrated graphics Direct3D 11 comes first.
  - For laptops with two GPUs, the graphics card the game draws with (default, discrete or
    integrated; default does what the original does).
  - An [FPS limit](#fps-limit), and a lower one for the background (none by default).
  - [Drawing less in the background](#draw-less-in-the-background) (off by default).
  - On Windows, presenting through Direct3D as the original does (on by default).
  - On Windows, [Auto HDR](#auto-hdr) (as Windows' own switch by default).
  - On Windows, a [dark title bar](#dark-title-bar) for the game in a window (on by default).
- **System**:
  - Using the [Moono launcher](LAUNCHER.md) (off by default).
  - [Running in a sandbox](#the-sandbox), shown here and chosen in the launcher.
  - The Gassy Moo loading splash (on by default).
  - The [update check](#update-check) (on by default).
  - [Mod Safe Mode](tweaks/mod-safe-mode.md), the game's own (on by default).
  - Frame stats in the log (off by default).
  - Hiding personal paths in the log (on by default).
  - On Windows, no flicker on G-Sync and FreeSync monitors when saving or loading (on by default).
  - [Garbage collection](#garbage-collection) (fast by default).
  - On Windows and Linux, [pinning garbage collection threads](#pinned-garbage-collection-threads)
    (auto by default).
  - On Linux, [large memory pages](#large-memory-pages) (off by default).

Then the tweaks' sections, under TWEAKS: those [below](#the-tweaks).

Using the screen:

- **Sections.** A section in the sidebar shows its rows. Its count is its rows, with a dot when
  one of them is off its default. A row off its default says CHANGED beside its title.
- **Turn all off, Reset section.** The section's button turns its tweaks off, or, while a row
  of it is off its default, sets the section back to its defaults.
- **Search.** The search box above the sidebar keeps the rows of every section whose title,
  line, tooltip or tweak name contain what you type, under their sections' headings, and the
  sidebar counts each section's matches. It matches in the game's language, in any case, each
  word separately, as the game's searches do. A section in the sidebar empties it.
- **Reset to defaults** sets every row back to its default.
- **Version.** The title bar's left shows which Moono you run: its release's name
  (`Moono 2026.11.19.01`), or the commit of a build you made yourself.
- **Applying.** Changes apply when the game restarts, which the screen does for you.
- **Unavailable tweaks.** A tweak this build of Moono can't run on your game version (a game
  update changed the code it changes) is off. Its row is grayed out with "Not available on this
  game version", and the game's code runs instead. Your choice for it is kept for when it is
  available again.

Your choices are kept in `oni-moono/settings.json` in the game's data folder, which updates
never touch. That folder is usually `~/.config/unity3d/Klei/Oxygen Not Included` on Linux and
`%USERPROFILE%\AppData\LocalLow\Klei\Oxygen Not Included` on Windows. The file records only
what differs from the defaults, so a default changed by an update still reaches you unless you
chose otherwise.

## Mods that patch the same code

At each main menu, after every mod has made its Harmony patches, Moono looks for mods that patch
the methods the tweaks you have on change:

- Each tweak's Harmony patches (each tweak patches under its own Harmony ID,
  `OniMoono.Host.GameTweaks.NAME`).
- The methods the load-time rewrites of `compact-nav-links` and `paged-path-grids` changed.
- The methods whose patching makes a tweak step aside.

It only shows what it finds. It never turns a tweak on or off. The grades:

- **High**: a mod's transpiler on a method a tweak patches or rewrites, or a mod's prefix that
  can skip the original (returns `bool`) on a method a tweak replaces (with a skipping prefix, a
  transpiler or a rewrite). The row's icon is amber.
- **Low**: anything else (postfixes, finalizers, prefixes that return nothing). The icon is gray.
- **Steps aside**: the tweak turns itself off for such a patch, so there is no conflict and it
  isn't counted: `path-probe-repair` (the probe and what it relies on), `fast-anim-batches` (its
  write path), `fast-symbol-overrides` (its kept calls), `fast-smi-lookups`
  (`StateMachineController.GetSMI`), `fast-save-roots` (`SaveManager.Unregister`),
  `fast-partitioner-events` (the scene partitioner's event, insert, remove and scan; also while
  Fast Track, MoreTek, Colony Performance Fixes or Multiplayer Mod is active), `fast-conduit-sorts`
  (the pipe and rail flows' `Sim200ms`; also while those mods are active),
  `fast-conveyor-paths` (`SolidConduitFlow.TryAdd`),
  `off-world-fallers` (the gravity step, `GravityComponents.FixedUpdate`, for any patch but a
  postfix; see [Items lost below a world](tweaks/off-world-fallers.md)),
  `fast-overlay-removals` (the Decor overlay's handler for removed objects and its grid's
  `Remove`),
  `fast-crowding-checks` (the critters' crowding count, `OvercrowdingMonitor.Occupancy.Analyze`;
  the room updates, `OvercrowdingMonitor.UpdateRegion`, `RoomProber.UpdateRoom` and `ClearRoom`,
  `AssignmentManager.RemoveFromAllGroups`; the single room per joining critter also for patches of
  the room types' set-up or checks, or a mod's own room types, constraints or checks),
  `fast-food-search` (the critters' food search, `SolidConsumerMonitor.FindFood`, for any patch
  but a postfix; the scene partitioner's gather, remove and scan; `Diet.GetDietInfo`; also while
  Fast Track, MoreTek or Multiplayer Mod is active),
  `fast-closest-items` (the Bionic Duplicants' closest-item scan,
  `ClosestPickupableSensor<T>.FindClosestPickupable`, and what it calls for an item:
  `FetchManager.IsFetchablePickup_Exclude`, `Workable.GetNavigationCost` and `GetOffsets`,
  `OffsetTracker.GetOffsets`, `Navigator.GetNavigationCost`),
  `fast-arm-batches` (the auto-sweepers' batch updater, `SolidTransferArmBatchUpdater.Reset` and
  `RunItem`),
  `cull-anim-batches` (the animation batches' draws, `KAnimBatchManager.Render`, and what fills
  an animation group's texture: `KBatchGroupData.WriteAnimData` and `WriteBuildData`,
  `KAnimBatchGroup.InitBuildAndAnimTex` and `GetMaterial`),
  `direct-rail-bridges` (the conveyor bridge's update, the rails' `AddPickupable` and
  `RemovePickupable`, `Pickupable.OnStore` and what it calls for a rail item, the egg's and the
  world inventory's store handlers; see [Conveyor bridge moves](tweaks/direct-rail-bridges.md)),
  `fast-anim-events` (the animation event loop and what it reads; see
  [Animation events](tweaks/fast-anim-events.md)), `fast-pipe-rebuilds` (the pipes' rebuild handlers,
  `Conduit.RefreshInvalidNetworkStatusItem` and the network managers' rebuild; see
  [Pipe network rebuilds](tweaks/fast-pipe-rebuilds.md)),
  `sim-step-pace` (`Game.SimEveryTick` and `UnsafeSim200ms`),
  `paused-sim` (those two and `Game.StepTheSim`; see [Faster paused game](tweaks/paused-sim.md)),
  `low-fps-timing` (each part on its own: the game time cap for `Game.SimEveryTick`, for any
  patch but a postfix; the automation ticks for `LogicCircuitManager.Refresh` and
  `RenderEveryTick` or `Game.SimEveryTick`; leak timing for `WorldDamage.ApplyDamage` and
  `Update`, for any patch but a postfix; see
  [Accurate timing at low FPS](tweaks/low-fps-timing.md)),
  `instant-reachability` (the reachability monitor, the Duplicants' reach table, work cells and
  offsets), `fetch-by-cell` (the fetch groups' update and lists, what makes an item pickable and
  the fetch order; for path costs and probes only its skip of unreachable worlds),
  `fast-table-rows` (the tables' widget lookups and Consumables' scroller refresh),
  `fast-errands-tab` (a building's Errands tab: `BuildingChoresPanel.RefreshDetails`,
  `AddChoreEntry`, `GetChoreEntry` and `GetDupeEntry`, and what its walk calls:
  `ChoreConsumer.GetLastPreconditionSnapshot`, `Chore.Precondition.Context.IsPotentialSuccess`,
  `FetchAreaChore.StatesInstance.SameDestination`),
  `lazy-table-refresh` (the tables' update, sort and row refresh and the columns' dirty marks),
  `fix-table-scroll` (the tables' scroller placing and the layout groups' child placing),
  `fast-serialization` (for the report history only: the serializer's writers),
  `background-save` (for the colony summary only: `RetireColonyUtility.SaveColonySummaryData`),
  `compact-report-entries` (`DailyReport.GetEntry`, `ReportManager.FindReport` and the colony
  summary's constructor, for any patch but a postfix; also while a mod reads past days' entries
  itself, see [Past days' report entries](tweaks/compact-report-entries.md)),
  `fast-save-type-checks` (for its kept component arrays only: another transpiler of
  `SaveLoadRoot.SaveWithoutTransform`; the type checks stay on),
  and the two rewrites for a transpiler they did not review. The icon is the gray disabled sign.
  A tweak that steps aside stays off until the game restarts.

Where overlaps show:

- **The row.** An affected row gets the icon beside its switch, and its tooltip names each mod
  and what it patches ("Fast Track also patches KAnimBatch.UpdateDirty (it can skip the game's
  code). If something looks wrong, turn this tweak off.").
- **Search.** The search box finds a mod's name, which lists the tweaks it overlaps.
- **The main menu.** While a mod has a high-grade overlap, the main menu shows "N overlaps"
  beside **Moono Tweaks** (N counts each tweak and mod once; the update badge moves right of
  it). Clicking it opens the screen.
- **The log.** `Player.log` gets one block, `[Moono] mod overlaps: ...`, with a line per overlap
  (tweak, method, mod and its Harmony ID, patch kind, grade) and what reading them cost.

A mod that skips a patch when its own option is off leaves nothing to find. One that patches
anyway and checks its option while the game runs is flagged whatever the option says: Fast Track
does this for a few patches whose options share one switch (`WorkOrder.Execute` and the
synchronous `PathProber.Run` under Cache Paths or Fast Reachability, `Game.Update`,
`Global.Update`, the music, `KAnimBatch.UpdateDirty`'s mesh renderer choice) and always patches
the `NavGrid` constructor.

## Update check

With **Update check** on (the default), an install from a GitHub release (a release's zip or tar,
setup, a source checkout) makes one network request of its own:

- **The request.** In the background after start-up, a GET of
  `https://api.github.com/repos/tigin-backwards/oni-moono/releases` with a
  `User-Agent: OniMoono-update-check` header and nothing else (no cookies, IDs or details of
  your game). It waits at most 8 seconds.
- **Caching.** The answer is kept for 6 hours in `oni-moono/update-check.json` beside the
  settings file, so most launches ask nothing. On the first launch after Moono updated, a kept
  answer that doesn't list the running release is fetched again, for the "Updated" badge's notes.
  So is one older than the running release (a release published since it was kept, then
  downloaded by hand): the versions list shows it.
- **The badge.** When a newer release for your build is out, a Gassy Moo badge next to **Moono
  Tweaks** on the main menu says so. Hovering it lists what changed in each newer release.
  Clicking it opens the release page in your browser. On a
  [GitHub install](INSTALL-MODES.md#github-install) it opens the update dialog instead:
  **Update** downloads only the files that changed, installs the new version beside the current
  one and restarts into it; **Other versions…** lists the versions to switch to. The Moono
  Tweaks screen's **Versions…** opens that list too.
- **Workshop installs.** An install from the Steam Workshop item (a versioned install,
  [INSTALL-MODES.md](INSTALL-MODES.md#versioned-install)) asks nothing and shows no badge:
  Steam updates the item, and Moono installs the new version from it at the next start. The
  log says `update check: not done, Steam updates this install from the Workshop item (…)`.
  When the item has no version for your game, the check runs as for a GitHub install.
- **Which releases.** A normal build looks at normal releases only, a U60 build at the U60
  pre-releases only. Releases marked "Superseded" are skipped.
- **Offline,** or when GitHub doesn't answer, there is no badge and the log has one line about
  it.
- **Off.** With the check off, Moono makes no network requests of its own. A build made without
  a release tag (a developer build) checks nothing.

### The "Updated" badge

On the first launch after the running Moono version changed, the same slot shows "Moo! Moono
was updated" and the new release's tag, for any install mode:

- **Clicking** opens a dialog with the notes of every release since the version you ran before,
  newest first and in full, so several skipped updates all show. Long notes scroll. Nothing in
  it links to GitHub, as the update is already installed.
- **GOT IT** closes the dialog and hides the badge at once. Escape closes it and keeps the
  badge for this session, so you can read the notes again.
- **It goes away** from the next launch on once clicked, or after 3 launches, whichever comes
  first.
- **An update available wins:** when a newer release is out, the slot shows that instead.
- **The last version run** is kept in `oni-moono/last-version.json` beside the settings file.
  A fresh install records its version and shows nothing. A lower version (a downgrade, or
  `--use-version` pinning an older one) shows nothing and leaves the record as it is, so going
  back up to the newer version shows nothing either.
- **Where the notes come from.** Release notes are written after a release's archives are
  built, so the archives can't carry their own. Instead:
  - A Workshop install reads `release-notes.json` at the item's root, which the Workshop item
    gets from the published releases (`scripts/workshop-item.py`). No network request.
  - A GitHub install with **Update check** on uses the releases list the check reads.
  - With neither (a GitHub install with the check off), the dialog says which version Moono
    updated to and that its notes aren't available.
- **Not tied to the setting.** The badge shows whatever **Update check** is set to, as it makes
  no network request of its own. A developer build shows none.

For tests, `ONI_UPDATE_RELEASES_URL` reads the releases list from elsewhere (a `file://` URL, a
path or an http(s) URL; `none` checks nothing), never cached, and `ONI_UPDATE_TAG` sets the
release the build counts as. `scripts/run.sh` sets `ONI_UPDATE_RELEASES_URL=none`, so test runs
never ask GitHub; `tests/e2e/update-badge.yaml` gives the badge a fixture instead.
`ONI_UPDATE_NOTES` reads the "Updated" badge's notes from a file in place of the Workshop item's,
and `ONI_UPDATE_PREVIOUS` sets the version recorded as last run (`tests/e2e/updated-badge.yaml`;
`UpdatedNoticeTests` for the version logic).

## Garbage collection

**Garbage collection** chooses how the game frees memory it no longer uses. It applies from the
next start.

- **Fast** (the default) is .NET's Server GC with DATAS (dynamic adaptation of the heap count,
  on by default for Server GC since .NET 9), concurrent. It collects on all cores, so pauses are
  rare and short, but it keeps more memory. Its threads stay on one processor each, or not:
  see [Pinned garbage collection threads](#pinned-garbage-collection-threads).
- **Low memory** is .NET's Workstation GC, concurrent: one heap and less RAM (about 0.8 GB less
  in play on a large colony, 0.3-0.4 GB at the load's peak), but it collects about ten times as
  often and a colony takes about 10 s longer to load. It is only worth choosing if your PC is
  short on RAM.

Measurements are in [research/gc-modes.md](research/gc-modes.md). With Fast, the
`post-load-gc` tweak (Saving, below) moves the collection that would pause a large colony about a
minute into play into the load ([research/gc-pauses.md](research/gc-pauses.md)).

The runtime fixes its GC as it starts, before Moono's code runs:

- **Windows and Linux:** Moono's own executable (OniMoono.exe, OniMoono) reads the choice itself
  (`--gc`, else `settings.json`'s `"gc"`) and sets the runtime property `System.GC.Server`
  before starting .NET.
- **macOS, and a Linux player built without a C compiler:** the player starts through .NET's
  own launcher, which reads only `OniMoono.runtimeconfig.json`. When the runtime started with the
  other GC, the player starts itself again in place (the same process, `execve`) with
  `DOTNET_gcServer=0` or `1`, before it opens the log.
- A `DOTNET_gcServer` you set yourself wins over the option.
- `Player.log` has a `gc:` line naming the GC in use (Server GC with DATAS, Workstation
  concurrent GC) and why, and a `gc config:` line with the runtime's GC settings.

### Pinned garbage collection threads

**Pin garbage collection threads** (Windows and Linux) chooses whether each of Fast garbage
collection's threads stays on one processor. It applies from the next start, and only with Fast:
the row is grayed out while Garbage collection is Low memory.

- **Auto** (the default) pins them, except on CPUs with performance and efficiency cores.
- **On** always pins them, which measured a little faster.
- **Off** never pins them. A collection waits for all of its threads, so a pinned thread whose
  processor another program keeps busy can freeze the game for seconds or minutes; unpinned,
  Windows and Linux run it on another processor. Choose Off if the game freezes while something
  else runs at full load.

Moono's executable reads the choice (`--gc-pinning`, else `settings.json`'s `"gcPinning"`) and
sets the runtime property `System.GC.NoAffinitize` before starting .NET, as for Garbage
collection; macOS has no pinned threads. The `gc config:` line ends with the decision and the
setting that made it, for example `GC threads pinned to processors (the gc-pinning option is auto
(default): not a hybrid CPU, 8 cores in 1 efficiency class)`. A `DOTNET_GCNoAffinitize` you set
yourself wins. Measurements are in
[research/gc-modes.md](research/gc-modes.md#pinned-gc-threads-2026-12-06).

## Large memory pages

**Large memory pages** (Linux only, off by default, experimental) moves a colony's memory from
4 KB pages to 2 MB pages after it loads. The processor then looks up fewer addresses, which can
raise the frame rate on large colonies. It applies from the next start.

- The move runs in the background, a little at a time, after every load: about half a
  minute for a very large colony.
- It needs Linux 6.1 or newer. On an older kernel Moono asks for large pages and leaves the rest
  to the kernel, which takes much longer.
- `Player.log` has a `large pages:` line saying how much memory moved and how long it took.

Nothing about the game or its saves changes. Measurements are in
[research/large-pages.md](research/large-pages.md).

## FPS limit

**FPS limit** holds the game to at most that many frames a second, from 30 to 999. Empty (the
default), there is no limit but v-sync's, as in the original. It applies from the next start.

- A limit below what your PC can reach means less heat, fan noise and battery use.
- It works beside v-sync, which still lines frames up with the display. With G-Sync or FreeSync, a
  limit a few FPS below the monitor's refresh rate keeps the game inside the range where the monitor
  follows it.
- It doesn't remove hitches: it only holds back frames that would come too early.
- With the [smooth camera](tweaks/smooth-camera.md) on, the game is limited and the camera still
  moves at the display's rate.

**FPS limit in the background** holds the game to a lower number, from 15 to 999, while you use
another window. Empty (the default), the game runs as it does in front.

- ONI's full screen is a borderless window: it stays where it is when you switch away from it, and
  keeps drawing at full speed. This is for that, for a second monitor and for a minimized game.
- The colony keeps running at its speed. Work done once a frame, such as critters deciding what to
  do, happens less often, as at any lower frame rate.
- Starting the game and loading a colony are not limited.
- With the [smooth camera](tweaks/smooth-camera.md) on, the game is limited and the display is still
  refreshed at its own rate.

In the settings file they are `"maxFrameRate": 120` and `"backgroundMaxFrameRate": 30`. The launch
options `--max-frame-rate N` and `--background-max-frame-rate N` set them for one start and take any
number; 0 is no limit.

## Draw less in the background

With **Draw less in the background** on (it is off by default), Moono draws only about one frame a
second while you use another window. The colony runs on at its speed, with sound. It applies from
the next start.

- When you switch back, the next frame is drawn in full.
- Until then the picture changes about once a second wherever it still shows: on a second monitor, in a recording or a
  stream.
- It saves graphics card work. For less CPU work too, set an
  [FPS limit in the background](#fps-limit) beside it. Without one, the game runs at the monitor's
  refresh rate at most.
- Starting the game, loading a colony, the daily colony snapshots and screenshots are drawn as
  usual.

In the settings file it is `"backgroundDrawLess": true`. The launch option
`--background-draw-less on|off` sets it for one start.

## Dark title bar

**Dark title bar** (Windows only, on by default) gives the game window's title bar the dark slate
of the game's own panels, whatever Windows' light or dark mode is. It is still Windows' title bar,
with its buttons, menu and snap layouts; only its colors are set. Windows 10 has a dark gray bar
instead. Off (`"darkTitleBar": false` in the settings file), the bar is Windows' own, as in the
original. Under a contrast theme the bar is always Windows' own. It applies from the next start,
which the Moono Tweaks screen's restart does.

## Auto HDR

**Auto HDR** (Windows only) lets Windows' Auto HDR brighten the game on an HDR display. Windows
applies Auto HDR only to games on Microsoft's list, which has OxygenNotIncluded.exe and not
OniMoono.exe; the per-app Auto HDR toggle in Windows' Graphics settings doesn't engage for
OniMoono.exe either. Moono adds the registry entries that make it apply (the method of
[ForceAutoHDR](https://github.com/7gxycn08/ForceAutoHDR)), for the OniMoono.exe that runs: for a
Workshop install the entry point `%LOCALAPPDATA%\oni-moono\versioned\OniMoono.exe`.

- **Windows** (the default; `follow`): on while Auto HDR is on in Windows' display settings,
  off otherwise.
- **On**: always, whatever Windows' switch says.
- **Off**: never; Moono removes its entries.

It applies from the next start: Windows reads the entries when the game's swap chain is made. The
screen writes them as it saves, so the restart it offers already has them. Moono removes only
what it added and leaves an Auto HDR setting of your own for OniMoono.exe (the Graphics settings
page's) as it is. `Player.log` has an `auto hdr:` line saying what was done: forced, already
set, removed, not set, or left alone and why. Test runs (`--run-home`) leave the registry alone
unless the command line gives `--auto-hdr`.

## Smooth camera

**Smooth camera** (experimental, off by default) pans and zooms the view between game frames,
so the camera moves at the display's refresh rate when the game runs slower. It uses more video
memory: about 250 MB at 1920x1080 with the normal margin, for the world's picture, its maps
and the margin's pictures. FPS counters that count presented frames, such as Steam's overlay, show the
display's refresh rate while it is on, not the game's frame rate; `--frame-stats` logs the game's
in `Player.log`. The game still handles clicks,
tools and menus on its frames, and screen captures show the screen as it looks.

It needs Vulkan on Linux, or Vulkan with Present through Direct3D on Windows; with another
renderer the row is locked. On macOS it uses Metal, and the view follows the game one frame later.
It applies from the next start. When a mod patches
the camera or the parts of rendering it relies on, it turns itself off for the session and
`Player.log` says which mod. How it works: [tweaks/smooth-camera.md](tweaks/smooth-camera.md).

**Smooth camera margin** (normal by default) sets how far past the screen's edge the world is
drawn, so fast pans stay sharp. Normal draws 1.2 times the screen and adds about 1 ms per game
frame; wide draws 1.4 times and a bit more. With normal, fast pans may show blurry edges; off
blurs them most. The row does nothing without the smooth camera, so it is grayed
out while Smooth camera is off. macOS has no margin row: the last frames' pictures cover the edges.

## The sandbox

**Run in a sandbox** (off by default) runs the game in a sandbox, so mods can't
start programs or read your files outside the game's folders. The row is named after the
system's sandbox, to tell it apart from the game's own Sandbox mode: "Run in a sandbox
(AppContainer)" on Windows, "(Seatbelt)" on macOS and "(Landlock)" on Linux. Its levels differ in
the internet:

- **Off** (the default): no sandbox.
- **Relaxed**: mods reach any website.
- **Standard**: mods reach the game's sites, common mod sites and the sites in the sandbox's
  policy file.
- **Strict**: the game's sites and the policy file's only.

Steam still works, and so does a mod made to misuse it. The level is chosen in the
[Moono launcher](LAUNCHER.md), outside the game, which the sandbox needs: Moono Tweaks shows the
row grayed out ("In the launcher"). With a level set, the launcher shows at every start whatever
the settings file says. `--sandbox LEVEL` still decides one start without the launcher. What it stops and what it doesn't:
[SANDBOX.md](SANDBOX.md); on macOS, [SANDBOX-MACOS.md](SANDBOX-MACOS.md); on Linux,
[SANDBOX-LINUX.md](SANDBOX-LINUX.md).

## When the game crashes

When the game closes unexpectedly, a small window says so, with the error from the crash. It also
opens when the game's graphics can't start, when the sandbox can't start for an unknown reason,
and, on Linux and macOS, when Moono isn't allowed to write one of the game's files.

- **Show details** lists what a report needs: Moono's version, the game's build, Windows or
  your Linux distribution, the GPU and its driver, memory, how long you played, how many mods
  are on, and the files.
- **Report on GitHub** packs `Player.log`, the crash dump if ticked and the save you last
  loaded or saved into `OniMoono-crash-….zip` beside the log and uploads it to onimaxxing.com,
  where only Moono's maintainers can open it. It then opens the crash report form on GitHub in
  your browser with the error, the details, your note and the zip's crash ID filled in: submit
  it. The issue names the crash ID, not a link, so the zip stays private.
- **Send without a GitHub account**, under Report, files the report for you instead: the same
  zip is uploaded, and the error, the crash's lines from the log and your note go to a private
  issue for Moono's maintainers. No browser opens.
- **If the upload doesn't work** (no connection, or the site is busy), the window says so and
  the form opens without the ID: drag the zip from the window into the form's "Crash zip" box,
  then submit it. GitHub takes files up to 25 MB, so a save that doesn't fit is left out of that
  zip. Builds that are no release don't upload.
- **Privacy.** Nothing leaves your computer before you click **Report on GitHub** or **Send
  without a GitHub account**. The upload
  holds `Player.log`, the dump if ticked and the save, nothing else.
  `ONI_MOONO_CRASH_UPLOAD=off` turns the upload off: the zip is then only offered to drag in.
- **The dump** can hold bits of what the game had in memory. Untick it to leave it out.
- **When the game stops responding** (Windows): once Windows marks the game as not responding,
  Moono writes a small dump beside `Player.log` (`hang-….dmp`, the two newest kept). If you
  then close the game, the window offers that dump. If the game recovers, `Player.log` notes
  how long it stopped. `--crash-dumps off` turns dumps off for hangs too.
- **On Linux** the upload needs the system's libcurl (`libcurl.so.4`, which most systems and
  SteamOS have); without it the zip is offered as when the upload doesn't work. The zip can't be
  dragged there: **Show in folder** opens its folder, **Copy path** copies its path, and a copy
  goes into your Downloads folder, where the form's file picker finds it.
- **A file Windows blocked.** The releases are unsigned, and Smart App Control or another app
  control policy may block one of their files. The window then says so, names the file and shows
  where to turn Smart App Control off: Windows Security > App & browser control > Smart App
  Control. **Read more on GitHub** opens the README's "Unsigned releases" section. There's
  nothing to report.
- **The window.** The error and the details can be selected and copied. The window follows the
  system's dark or light mode and its text size.
- **Turning it off.** `--crash-dialog off` turns the window off. `Player.log` still records the
  crash.
- **Memory.** Every 10 minutes in a colony, `Player.log` gets a `memory:` line and a `memory
  counts:` line: where the game's memory is and how much of each thing the colony holds. If
  the game runs out of memory after a long session, they show what grew.

On Linux the window needs Moono's own `OniMoono`, which releases have. A player built by
`build.sh` without a C compiler records no crash in native code and shows no window.

## Launch options

Launch options still work and win over the screen, which then shows those rows as set by the
launch options:
- `--game-tweak exact`: every tweak that leaves the game as the original plays it: all but the
  Changes gameplay and Bug fixes groups (so without `path-probe-repair`, `instant-reachability`,
  `fix-load-screen-clicks`, `fix-sound-piles`, `fix-table-scroll`,
  `partitioner-slot-quarantine`, `fix-old-colony-memory`, `fix-destroyed-item-memory`, `fix-bagged-critter-crash`,
  `fix-sweepy-dock-crash`, `fix-saved-twice-crash` and
  `fix-duplicant-atlases`, which are on by default).
- `--game-tweak performance`: every tweak except those that cost speed, today only
  `more-critter-turns`. Gameplay changes and bug fixes are included. `--game-tweak all`, its older
  name, does the same.
- `--game-tweak none`: no tweaks.
- Tweaks by name: `--game-tweak exact --game-tweak brain-rate`. `--game-tweak -NAME` leaves
  one out of `exact` or `performance`. A tweak that costs speed needs its name:
  `--game-tweak performance --game-tweak more-critter-turns`.
- `--splash moo|none`: the loading splash.
- `--frame-stats`: where each frame's time went, in the log every 60 frames, and every 600 frames
  the game's speed and update, the waits and the machine's state
  ([PERFORMANCE.md](PERFORMANCE.md#frame-stats-in-a-players-log)).
- `--log-paths hidden|full`: Player.log with your user folder, Documents folder, Steam ID,
  Steam name and Klei ID replaced (`%USERPROFILE%` or `~`, `%DOCUMENTS%`, `<steam id>`,
  `<name>`, `<klei id>`, `<epic id>`), or as logged.
- `--gpu default|discrete|integrated`: the graphics card on a laptop with two
  ([ARCHITECTURE.md](ARCHITECTURE.md#2-process-and-assembly-structure), "The GPU option").
- `--renderer auto|vulkan|opengl|d3d11`: the graphics API; auto is Vulkan, or OpenGL when
  Vulkan can't start, the driver is on a short deny list, or an earlier start with this graphics
  card, driver and Moono build never got its first frames on screen (or, on Windows, crashed in
  this version of the Vulkan loader before any graphics card was found). On Windows auto's order is
  Vulkan, Direct3D 11, then OpenGL, and Direct3D 11 first when the GPU it would draw on is
  integrated (the GPU Vulkan's choice picks, a discrete one first, is an integrated one;
  [PERFORMANCE.md](PERFORMANCE.md#direct3d-11-against-vulkan)). vulkan always tries Vulkan;
  d3d11 (Windows; Unity's `-force-d3d11` in the launch options picks it too) tries Direct3D 11,
  the original's renderer on Windows (also the Renderer row's Direct3D 11), and goes on as auto
  when it can't start
  ([ARCHITECTURE.md](ARCHITECTURE.md#35-rendering)). If the renderer stops working in play, the
  game quits with an error; choose another here or under Renderer in Moono Tweaks if it keeps
  happening. Unity's `-force-glcore`, `-force-opengl` and `-force-vulkan` choose too, and
  `-force-feature-level-11-0` makes Direct3D 11 use feature level 11_0.
- `--dxgi on|off`: Windows, frames shown through a Direct3D 11 swap chain or through the
  renderer's own presentation (Vulkan's swapchain, OpenGL's SwapBuffers) ([ARCHITECTURE.md](ARCHITECTURE.md#35-rendering), "Presentation on
  Windows").
- `--smooth-camera on|off`: the [smooth camera](#smooth-camera).
- `--smooth-camera-margin off|normal|wide`: Linux and Windows, the smooth camera's margin (normal by default), the world drawn past the screen's edge toward a pan ([smooth-camera.md](tweaks/smooth-camera.md#what-it-does)).
- `--smooth-camera-cache on|off`: the smooth camera's world cache (on by default), off for comparisons ([smooth-camera.md](tweaks/smooth-camera.md#what-it-does)).
- `--smooth-camera-raw-input on|off`: Windows and Linux (X11 and XWayland windows), outside the sandbox: pan keys, the wheel and pan buttons move the smooth camera's view as they come, from raw input (on by default; [smooth-camera.md](tweaks/smooth-camera.md#raw-input-outside-the-sandbox)).
- `--stall-repeats on|off`: Windows, with Direct3D presentation (Vulkan or OpenGL): while no
  frame comes (an autosave, a load), the last frame is shown again 30 to 60 times a second, so
  G-Sync and FreeSync monitors keep their refresh rate instead of flickering
  ([ARCHITECTURE.md](ARCHITECTURE.md#35-rendering), "Repeats while no frame comes").
- `--gc fast|low-memory`: the [garbage collection](#garbage-collection).
- `--gc-pinning auto|on|off`: Windows and Linux, [pinning garbage collection threads](#pinned-garbage-collection-threads).
- `--large-pages on|off`: Linux, [large memory pages](#large-memory-pages).
- `--auto-hdr follow|on|off`: Windows, [Auto HDR](#auto-hdr) for OniMoono.exe.
- `--sandbox off|relaxed|standard|strict`: Windows, macOS and Linux, [the sandbox](#the-sandbox)'s level for this start, whatever the policy file says.
- `--sandbox-present-game`: in the sandbox the game presents its pictures itself instead of the launcher, for diagnosis; Steam's overlay is then not available ([SANDBOX.md](SANDBOX.md#how-the-game-is-shown)).
- `--sandbox-revoke`: Windows, takes back everything of the sandbox's (before deleting Moono), then exits; macOS and Linux grant nothing to take back.
- `--crash-dialog on|off`: Windows, the [crash window](#when-the-game-crashes).

Arguments for the game itself, a mod's flags for instance, go after `%command%`:
`"…\OniMoono.exe" -- %command% -moddev --my-mod-flag=1`. The game and its mods see everything
after `%command%` as they would in the original player (`Environment.GetCommandLineArgs()`),
and none of Moono's options. Moono's own options go before `--`: after `%command%` Moono reads
none of them (Steam adds a friend's join string there), only Unity's screen, monitor and
renderer arguments. Started without Steam, `--game-arg ARG` passes one argument to
the game, and so does any argument that does not start with `--`.

Older setups put `--game-tweak exact` in the launch options. Remove it (the setup prints the new
line) to choose in the game instead.

At start-up the player logs every option it used and where it came from (default, settings file
or command line).

## With the launcher's Updates set to Before Play

With the launcher on and its Updates set to Before Play, the launcher updates the Workshop mods
before each start. [verified-mod-updates](tweaks/verified-mod-updates.md) then leaves out the
game's forced downloads from Steam's install times. Those downloads would otherwise reinstall
an up-to-date mod, and ask for a restart, at every start. It has no row here: it comes with
the setting. It stays on whatever other mods are installed.

## The tweaks

Grouped as on the screen. Names are as used with `--game-tweak`. A linked title has design
notes. The gains in the screen's tooltips are those below, and the rest are in
[PERFORMANCE.md](PERFORMANCE.md#the-tweaks).

<!-- tweaks:begin: generated from src/OniMoono.Host/GameTweaks/GameTweakNames.cs; ONI_UPDATE_DOCS=1 with the unit tests rewrites it -->

### General (on by default)

- **[Faster Load screen](tweaks/fast-load-screen.md)** (`fast-load-screen`): The Load screen opens faster with many saves. *Measured: Load screen with 4,637 saves opens in ~0.6 s (was ~1.4 s); U60, 4,637 saves, Linux under WSL2, 2026-11-03.*
- **[Moving loading screen](tweaks/loading-animation.md)** (`loading-animation`): The loading screen keeps moving while a colony loads. Also plays animated loading art from mods such as Loading Pip. Loading takes as long as before.
- **[Sound crash guard](tweaks/fmod-steal-fix.md)** (`fmod-steal-fix`): Fixes a sound bug that can crash the game when many sounds play at once. Sound is unchanged.
- **Worldgen as in the original** (`exact-worldgen`): A seed makes the same map as in the original game. Off: borders between biomes can come out slightly different on new maps. Existing saves aren't affected.
- **[Keep mods on when the game crashes](tweaks/keep-mods-after-crash.md)** (`keep-mods-after-crash`): The game doesn't turn mods off by itself after a crash. The crash window still marks the mods to blame, and you can turn them off there. A mod that fails to load stays on too. *Off by default.*

### Saving (on by default)

All but `post-load-gc` together: autosave freeze ~12 s → ~5 s on a large colony; a late-game Spaced Out colony with every DLC (cycle 17,000+), Linux under WSL2, by 2026-10-20.

- **Faster save writing** (`fast-serialization`): Autosaves take less time.
- **Faster save checks** (`fast-save-type-checks`): Autosaves take less time.
- **Faster save compression** (`fast-save-compression`): Saving and loading take seconds less. Save files are about 14% larger and still open in the original game.
- **[Background saving](tweaks/background-save.md)** (`background-save`): The game keeps running while it saves. Quitting waits for the save to finish.
- **No pause when saving** (`no-save-gc`): Skips the memory cleanup pause the game takes after each save.
- **Memory cleanup during loading** (`post-load-gc`): Frees memory during the loading screen instead of a minute into play, avoiding a hitch. Loading takes a fraction of a second longer. Only with Fast garbage collection. *Measured: no ~0.3 s freeze a minute after loading a large colony; loading ~0.2 s longer; a late-game Spaced Out colony with every DLC (cycle 17,000+), Windows, 2026-11-07.*

### Simulation (on by default)

- **Faster worker threads** (`fast-jobs`): Less time lost waking idle threads every frame. *Measured: +11% frame rate on a large colony; a late-game Spaced Out colony with every DLC (cycle 17,000+), Linux under WSL2, by 2026-10-20.*
- **Faster sublimation** (`fast-sublimation`): Items that can't sublimate, such as polluted dirt under full gas, are skipped.
- **Faster radbolt collisions** (`fast-particle-collision`): Less work checking radbolt collisions.
- **Faster pickup checks** (`fast-offset-tables`): Pickup spots are rechecked only when something nearby changes.
- **Faster spatial index cleanup** (`fast-partitioner-cleanup`): Less work in the game's once-a-second cleanup of removed objects.
- **Faster item moves** (`fast-partitioner-events`): Less work when items move or get stored.
- **Faster pipe and rail updates** (`fast-conduit-sorts`): Less work sorting pipe and rail buildings each second.
- **Faster conveyor rebuilds** (`fast-conveyor-paths`): Building or removing conveyor rails doesn't stall the game. *Measured: no hitch on rail edits (was 0.05–0.5 s); a late-game Spaced Out colony with every DLC (cycle 17,000+), Linux under WSL2, 2026-10-25.*
- **[Faster pipe network rebuilds](tweaks/fast-pipe-rebuilds.md)** (`fast-pipe-rebuilds`): Building or removing pipes doesn't stall the game. *Measured: each pipe network rebuild ~25 ms shorter on a colony with 27,000 pipes (~57 → ~32 ms); a late-game base-game colony with 27,000 pipes, Linux under WSL2, 2026-11-10.*
- **Faster critter crowding checks** (`fast-crowding-checks`): Building or digging where many critters roam doesn't stall the game. When a tile or building changes an area, each critter in it counts the area's critters again and remakes the area's room, so a herd of thousands took a long pause. Each count now goes on from the last one and the rooms take less work, with the same result. *Measured: the hitch after a tile change beside 5,000 critters ~1 s → ~0.05 s; a late-game Spaced Out colony with 5,000 critters in one open area, Linux under WSL2, 2026-12-13.*
- **Faster critter meal searches** (`fast-food-search`): Hungry critters look only at the items they can eat. In the original, each one goes through everything around it, other critters included. That adds up where thousands live close together.
- **Faster Bionic supply searches** (`fast-closest-items`): Less work for Bionic Duplicants finding power banks and other supplies. *Measured: a Bionic Duplicant's power bank search ~1.1 → ~0.35 ms, ~0.36 ms a frame with 12 Bionic Duplicants; a late-game Spaced Out colony with 2,300 power banks, Windows, 2026-12-16.*
- **[Faster paused game](tweaks/paused-sim.md)** (`paused-sim`): A paused game does much less work, most of all on large maps. The simulation is asked for news only when something changed. Digging, building and tools still show at once. Off while a mod changes this.
- **Faster auto-sweeper updates** (`fast-arm-batches`): Auto-sweepers' checks spread evenly over the CPU's cores. *Measured: the auto-sweepers' update once a game second ~14 → ~9 ms; a very late colony with 324 auto-sweepers beside large piles, Windows, 2026-12-16.*
- **Compact navigation links** (`compact-nav-links`): Pathfinding data uses much less memory.
- **Faster state machine lookups** (`fast-smi-lookups`): Less work finding an object's state machines.
- **Faster conveyor item moves** (`fast-save-roots`): Items moving between rails and buildings take less work.
- **Paged path grids** (`paged-path-grids`): Each Duplicant's pathfinding data uses memory only where they can walk.
- **Share identical data** (`shared-duplicates`): Repeated names and other identical data are stored once, using less memory. *Measured: ~0.3 GB less memory on a late-game colony; a late-game Spaced Out colony with every DLC (cycle 17,000+), Linux under WSL2, 2026-11-09.*
- **[Compact report history](tweaks/compact-report-history.md)** (`compact-report-history`): Past days' reports use much less memory. *Measured: ~0.9 GB less memory on a late-game colony; loading ~1 s faster; a late-game Spaced Out colony with every DLC (cycle 17,000+), Linux under WSL2, 2026-11-10.*
- **[Compact report entries](tweaks/compact-report-entries.md)** (`compact-report-entries`): Past days' report entries use less memory and shorten memory cleanups. Off while a mod reads past days' reports. *Measured: 4.2 M fewer objects and 7.9 M fewer references for a full memory cleanup to trace on a late-game colony; its pause an estimated ~12% shorter (from a cost model, not timed); a late-game Spaced Out colony with every DLC (cycle 17,000+), Linux under WSL2, 2026-11-17.*
- **[Fetch checks by pile](tweaks/fetch-by-cell.md)** (`fetch-by-cell`): Duplicants check each pile of identical items once when looking for things to fetch. From a pile of equal items, a Duplicant may take a different one than in the original. Off while a mod changes how Duplicants choose what to fetch. *Measured: fetch updates ~8× shorter on a colony with big piles (3.1–3.4 → 0.4 ms each); a late-game Spaced Out colony with 33,600 fetchable items, Windows, 2026-11-08.* *Off by default.*
- **[Direct conveyor bridge moves](tweaks/direct-rail-bridges.md)** (`direct-rail-bridges`): Items crossing conveyor bridges take much less work, which helps colonies with lots of rails. What the rails carry is unchanged. The Conveyor overlay may draw two overlapping items in the other order. Off while a mod changes how rails store items. *On by default; left out of `exact`.*

### Graphics & overlays (on by default)

- **[Update only the table rows in sight](tweaks/lazy-table-refresh.md)** (`lazy-table-refresh`): Tables such as Vitals and Priorities don't stutter with many Duplicants. Rows out of sight update as they scroll into view. Off while a mod changes how tables update. *On by default; left out of `exact`.*
- **[Tables open sooner](tweaks/fast-table-rows.md)** (`fast-table-rows`): Consumables, Vitals and Priorities open much faster with many Duplicants.
- **Smoother errands tab** (`fast-errands-tab`): A building's Errands tab doesn't slow the game when it has many errands. *Measured: a building's Errands tab with 150 errands ~28 → ~2 ms a frame; a mid-game Spaced Out colony with 50 Duplicants, Windows, 2026-12-17.*
- **[Faster animation events](tweaks/fast-anim-events.md)** (`fast-anim-events`): Less work checking animations' sound and effect cues.
- **Quicker animation loops** (`fast-anim-frames`): Less work finding each looping animation's current frame.
- **Faster animation cleanup** (`fast-anim-cleanup`): Less work clearing removed animations.
- **Parallel animation uploads** (`fast-anim-batches`): Animation data for the graphics card is prepared on several threads.
- **Skip unseen animations** (`cull-anim-batches`): Animations out of view aren't drawn. *Measured: a frame ~10.3 → ~9.8 ms, with about 460 of 690 animation draws a frame skipped; a late-game Spaced Out colony with every DLC (cycle 17,000+), Windows, 2026-12-17.*
- **Fewer animation uploads** (`fast-symbol-overrides`): Swapped animation parts are re-sent to the graphics card only when they change.
- **Trimmed animation lists** (`trim-anim-lists`): Animation data uses about 65 MB less memory.
- **Smoother decor overlay** (`fast-overlay-removals`): The Decor overlay doesn't stutter when items are stored or used up.
- **Faster conveyor item drawing** (`fast-conveyor-steps`): Less work drawing items as they move along conveyor rails.

### Changes gameplay (off by default but where marked)

- **[Incremental path probes](tweaks/path-probe-repair.md)** (`path-probe-repair`): Duplicants' path checks use less CPU. Where two routes cost the same, a Duplicant may take the other one. Uses about 0.9 MB per Duplicant. Off with Fast Track's Cache Paths. *On by default.*
- **[Instant reachability checks](tweaks/instant-reachability.md)** (`instant-reachability`): Duplicants notice a newly opened or blocked path at once, using less CPU. Up to 1 s sooner than in the original. *On by default.*
- **Lazy unseen conveyor items** (`off-screen-conveyors`): Items riding rails off screen move a tile at a time instead of smoothly. What the rails carry and how items heat or cool on the way are unchanged.
- **[Simulation not tied to FPS](tweaks/sim-step-pace.md)** (`sim-step-pace`): Above 60 fps, frames don't wait for the simulation. Digging, building and other changes show up about 0.3 s later, as below 60 fps in the original. Off while another mod changes this. *Measured: 112 → 220 fps at normal speed on a large modded colony; a large modded Spaced Out colony, Windows, 2026-11-12.*
- **[Accurate timing at low FPS](tweaks/low-fps-timing.md)** (`low-fps-timing`): At low frame rates or high speeds, timers and automation keep pace with the simulation. Covers automation signals, heat damage and work that waits on an animation. Each part turns off if a mod changes it.
- **Cap critter and Duplicant brain updates** (`brain-rate`): Above 30 fps, critters and Duplicants decide what to do no more often than at 30 fps. Critters may act at slightly different moments than in the original.
- **[More responsive critters](tweaks/more-critter-turns.md)** (`more-critter-turns`): Every critter gets a chance to act at least once every 15 game seconds, even with thousands of them. Ranches may produce more than in the original. Uses more CPU the more critters there are, so the largest colonies may still wait longer.

### Bug fixes (off by default but where marked)

- **[Hungry critters get the next turn](tweaks/critter-needs-first.md)** (`critter-needs-first`): In big colonies at low frame rates, Slicksters and Pufts keep excreting and Beetas still attack. Other critters wait slightly longer for their turn.
- **[Land items lost below a world](tweaks/off-world-fallers.md)** (`off-world-fallers`): Items that fall out of a world, such as from a rocket's chute, land instead of falling forever.
- **[Open a colony once on the Load screen](tweaks/fix-load-screen-clicks.md)** (`fix-load-screen-clicks`): After Load more, clicking a colony doesn't load its saves several times over. *On by default.*
- **[Cap repeated sounds in one tile](tweaks/fix-sound-piles.md)** (`fix-sound-piles`): Hundreds of critters in one tile don't freeze the game with their sounds. A big pile of critters sounds quieter. *On by default.*
- **[Correct daily colony snapshots](tweaks/fix-timelapse-snapshots.md)** (`fix-timelapse-snapshots`): Daily colony snapshots don't get stripes, squeezed lights or stray effects. *On by default.*
- **[Keep table columns where they were scrolled](tweaks/fix-table-scroll.md)** (`fix-table-scroll`): Scrolled table columns don't jump back to the start every second. *On by default.*
- **[No mixed-up errands when debris drops](tweaks/partitioner-slot-quarantine.md)** (`partitioner-slot-quarantine`): Lots of falling debris doesn't make Duplicants mix up items and errands, or crash the game. *On by default.*
- **[Release the last colony on load](tweaks/fix-old-colony-memory.md)** (`fix-old-colony-memory`): Loading a save no longer keeps the colony before it in memory. *On by default.*
- **[Release what is gone](tweaks/fix-destroyed-item-memory.md)** (`fix-destroyed-item-memory`): Items that were used up and critters that died no longer stay in memory. *On by default.*
- **[No crash with bagged critters](tweaks/fix-bagged-critter-crash.md)** (`fix-bagged-critter-crash`): A critter that was wrangled or carried when you saved no longer crashes the game later. *On by default.*
- **[No crash with items in a Sweepy's dock](tweaks/fix-sweepy-dock-crash.md)** (`fix-sweepy-dock-crash`): Duplicants no longer take a Sweepy's items off conveyor rails. That could crash the game later. *On by default.*
- **[No crash with items saved twice](tweaks/fix-saved-twice-crash.md)** (`fix-saved-twice-crash`): An item that ended up in the save twice no longer crashes the game when one copy is used up. *On by default.*
- **[Duplicants without red boxes](tweaks/fix-duplicant-atlases.md)** (`fix-duplicant-atlases`): Duplicants wearing many outfit, hat or mod parts are drawn whole, not with red boxes. *On by default.*
- **[Blame the mods that caused a crash](tweaks/fix-crash-blame.md)** (`fix-crash-blame`): After a crash, the game turns off only the mods that caused it. Mods that may have caused it are marked in orange and stay on. In the original, mods that had nothing to do with the crash were often turned off. *On by default.*
<!-- tweaks:end -->
