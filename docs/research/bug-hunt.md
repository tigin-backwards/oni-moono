# Bug hunt

Rounds of testing over seven areas, weakest first. A bug counts when it is real and happens
again on a second try. The original game is run too: a bug it shares is recorded as the game's.

Areas: 1 setups unlike ours, 2 old large colonies, 3 long Windows sessions on a real graphics
card, 4 launcher and sandbox, 5 tweaks with popular mods, 6 the periodic e2e tests, 7 complex
code with few tests.

## Round 1 (2026-12-30 to 31, build 1c82cb5f4): areas 1, 2, 6 and 7

### Tested, no bug

- The launcher installed in and run from a folder with spaces, accents, Chinese, `#`, `%20`,
  `'` and `&` in its name.
- The unit tests with German, Thai, Arabic, Turkish, Persian and US English as the system
  language: 17, 15, 51, 17, 52 and 0 differences. All but the data folder's dates (below) are
  numbers in log lines and in the tests' text, or the test library's own searches. The launcher's
  sizes use the player's format, as they should.
- Thai text searches: .NET finds `"*"`, `"/"`, `"("` and `"\n"` at position 0 of any text under a
  Thai culture. The game sets the invariant culture as it starts (ARCHITECTURE D60), before mods
  load, and the host's code compares ordinally, so nothing is exposed.
- Two old colonies (617 cycles with 17 Duplicants, 1,273 with 19) with the default tweaks, each
  saved, loaded and saved again three times with a cycle of play between. Of the first, the
  first save and its reload's were compared, of the second the last: no cell differs, and no
  object or stored item is lost or doubled. What differs is what a load does in the game:
  errands end (carried things are dropped), stacks merge, and a pitcher pump's water, a
  mirror of the liquid under it, is empty until the game runs.
- Two more (323 and 1,240 cycles) can't be played without their mods, here or in the original:
  it aborts while loading the first and stops on its crash screen after loading the second.
- Read, nothing to test: the sandbox's Windows launcher (`SandboxLauncher.cs`) and the
  launcher's save list. A save folder that can't be read hides the saves in the game too.

### Bugs of ours

Each has a test that fails before its fix and passes after it.

| Bug | How to see it | Test |
| --- | --- | --- |
| The launcher shows symbols for Chinese, Japanese and Korean when Steam's Linux container starts it | The launcher in Chinese inside the sniper container, which has only DejaVu | `LauncherFontTests` |
| A mod's YAML is misread when it is added or updated in the launcher | `minimumSupportedBuild: 471531 # comment` reads as 0, a `\|` description as its marker | `ModSourcesTests`, `MarkedTextTests` |
| The sandbox's mod watcher reads a file's ID from the wrong place | A changed file over 16 MB in the mods folder | `SandboxTests` |
| A `mods.json` holding an array stops a sandboxed start's mod check | Replace the file's content with `[]` | `SandboxTests` |
| On Linux and macOS the preferences file is written in place | A full disk while saving empties it | `PlayerPrefsStoreTests` |
| `fast-serialization` runs before mods' patches of `SerializeData` | Festive Halloween Spices can't keep its spices out of the save | `save-hooks` |
| Two mods from one GitHub zip can't update together | Update all with both offered: they write one file, and the first to end deletes it | `ModSourcesTests` |
| A moved data folder's kept copy is dated in the system language's calendar (2569 in Thai) | Move the game data folder on a Thai system | `DataFolderTests` |
| Adding a bundle that fails partway doesn't show the mods it installed | A bundle whose second mod's folder is taken | `ModSourcesTests` |

### Decided

- A damaged sandbox settings file started the game with the sandbox off, as docs/SANDBOX.md
  said. The user chose to refuse the start: the launcher opens and asks for a level.

## Round 2 (2026-12-31, build 0fd760a0f): area 5, the tweaks that didn't step aside for mods

### Tested

- `tests/e2e/tweaks-stand-aside.yaml`: a mod that counts its calls on the methods the eight older
  tweaks patch. The original gave it every call; ours gave it none on the methods they replace.
- `tests/e2e/fast-offset-tables-no-fetch.yaml`: items made and destroyed while a mod replaces
  `FetchManager.UpdatePickups`, as Jlib does.
- The Workshop mods we have, read for patches of these methods
  ([tweak-step-aside-audit.md](tweak-step-aside-audit.md)).

### Bugs of ours

| Bug | How to see it | Test |
| --- | --- | --- |
| Eight tweaks replace or skip a game method a mod patches, and the mod's code doesn't run | A mod with a prefix on `Sublimates.Sim200ms`, for one | `tweaks-stand-aside` |
| `fast-offset-tables` keeps every item in memory while a mod replaces the fetch update | Jlib loaded, items made and destroyed | `fast-offset-tables-no-fetch` |

## Round 3 (2026-12-31, build 1c82cb5f4 with round 1's fixes): area 4, damaged files

### Tested

- The launcher started with each of its 17 files damaged in up to 18 ways (empty, cut, binary,
  zeros, a folder in its place, unreadable, wrong types, nulls, huge and negative numbers, a
  byte order mark, a name twice), and a save with eight broken headers. Each start opened Play,
  the Load picker, Mods with a mod's details and check box, Sandbox with a level, and a tweak's
  switch. 266 starts; 261 without a fault. `settings.json` and `policy.json` were added after:
  36 more starts, 2 with the repeated-name fault below.
- Random keys, clicks, text, wheel turns and dropped files over every page, 60 to 220 steps each:
  476 sessions, no fault. (A first batch named pages that don't exist and doesn't count.)
- Correction: the profile these used had no saves and an empty mod list, so the Load picker and Mods
  had little to show. Round 8 ran them again with both.

### Bugs of ours

| Bug | How to see it | Test |
| --- | --- | --- |
| A name twice in one of the launcher's JSON files (an edited file) skips the launcher, and in `data-folder.json`, `settings.json` or `policy.json` ends Moono at the start | `{"folder":"/a","folder":"/b"}` | `DataFolderTests` |
| A NUL in `data-folder.json`'s folder ends Moono at the start | `{"folder":"/a\u0000b"}` | `DataFolderTests` |

Swept: every file the host reads as JSON goes through `JsonText.cs` now, where a repeated name is
damage like any other.

## Round 4 (2026-12-31, build 0fd760a0f): area 3, long Windows sessions

### Tested

- A colony of 1,275 cycles playing at speed 3 with default tweaks on an RTX 3090 (610.88), once
  each with Direct3D 11 (its debug layer on), Vulkan and OpenGL: 84,000 frames, 27 to 37 minutes.
  Every 5 seconds a resize, a drag through ten sizes, a flight across the map, an overlay,
  minimize and restore, maximized, borderless or back to a window. Never focused (`--no-focus`), so
  alt-tab by keyboard, sleep and a monitor going away are not covered.
- Memory (private) after the first ten minutes: 9.5 to 10.1 GB with Direct3D 11, 10.1 to 10.7 with
  Vulkan, 10.6 to 11.3 with OpenGL; the growth is mostly the colony's managed heap and slows down.
- Open handles by type, once a minute: events move between 740 and 1,013, no type keeps growing.
- Direct3D 11's debug layer: no warning or error. No exception or error line in any log.
- The same with the colony paused (a "Mod differences" window, by mistake): Vulkan twice and
  Direct3D 11 once, clean too.

### Bugs of ours

None found.

## Round 5 (2026-12-31, build 1c82cb5f4): area 2, old and large colonies

Tested on v2026.12.30.03 and the original game, build 766861 on Linux, default tweaks. A colony
of 2,391 cycles and one of 50 Duplicants and 1,992 cycles, each loaded, played, saved and loaded
again. The logs held no errors and no duplicate-ID warnings. The second colony then ran the same
steps in both players: 60 seconds of play, save, load, save again without unpausing.

No bug of ours. What the second save changed, and why:

- Germ counts of about 150 objects, Duplicants among them, and germs on 60 to 70 that had none:
  the original changes 145 and 62. The totals in the map's cells stay the same in both.
- "Popped ear drums" is gone from Duplicants no longer under high pressure: the original too
  (`PressureMonitor`).
- The effect of eating rehydrated food is lost on load. The game's own bug: the effect is never
  registered in `Db.effects` (`FoodRehydratorConfig`), so any load drops it.

## Round 6 (2026-12-31, rounds 1 to 3's fixes): area 4, failed downloads and a full disk

### Tested

- Every download the launcher makes, read for what happens when the answer stops, breaks off or is
  somebody else's page: the updater, GitHub mods, Add mod, security ratings, preview pictures,
  release notes and the release list.
- The launcher on a disk with 0 to 40 KB free, 12 runs over its pages with a mod, a tweak and the
  sandbox level changed: no file of the player's was lost or cut short, and each home started again
  once there was space. (Without saves, as in round 3; again in round 8 with them.)
- Both players on a disk full from the start, and one that fills up at the main menu. Full from
  the start, the original ends with code 1 after 14 seconds. Full at the menu, it plays on.

### Bugs of ours

| Bug | How to see it | Test |
| --- | --- | --- |
| A GitHub answer that stops partway leaves "Checking" for up to 5 minutes, then nothing is said; one that breaks off, or a filtering proxy's page, says nothing at all | a server that sends half an answer | `ModSourcesTests` |
| Security ratings cut short count as good for a day; ratings that can't be saved are dropped for the broken file | half of `catalog-BUILD.json`, or a full disk | `LauncherCacheTests` |
| A preview picture cut short stays missing until the mod's next update | half of `previews/ID.img` | `LauncherCacheTests` |
| The launcher crashes as it closes on a full disk (4 of 4 runs), Play included | no byte free | full-disk runs |
| Moono crashes at the start on a full disk, and any line the game logs throws in the game's code once the disk is full | no byte free | `CappedLogFileTests` |

After the fix, Moono on a disk full from the start gets to the game's own error and ends with
code 1, as the original does.

## Round 7 (2026-12-31, build ce93c066e): areas 5 and 7, engine functions newer mods use; #248

### Tested

- The sweep of 3,200 mods for engine functions ours lacks (`scripts/apisurface.sh`): each of the 61
  missing references looked up in the mod's code, to see what fails for a player.
- Two mods in both games: MultiCore Optimizer and Blueprints Expanded. The web request settings a
  trading mod's chat uses, by UnityProbe against a loopback server over 8 redirect statuses; the
  mod itself was not run.
- The colony of Round 5 left alone, in ours too: after 2.5 cycles 19 of 19 Duplicants live in both,
  six of them below 2,000 kcal in each. The later losses are the colony's.

### Bugs of ours, fixed

- With MultiCore Optimizer (3836529420) the game quit while loading: a patch attribute names a text
  class (`TMP_UpdateManager`) that ours lacked. It loads now, 54 of its 55 patches applied; the last
  patches how the original's text class works inside, and the mod skips it.
- Letters with a wide shadow stood in dark boxes (Blueprints Expanded's counts, #248). 33.7% of the
  pixels around a count differed from the original's before, 3.7% after, by 19 levels at most.
- Web requests after a redirect: `url`, the error past the limit, the method and body, and a login
  header on the same host now go as in the original; `redirectLimit` was missing.
- Small members, each used by one mod: unity-api-gaps.md, "Since then".

### Left open

- Unity's own audio output, scene loading with a mode, and what unity-api-gaps.md lists as open.

## Round 8 (2026-12-31, build 2b3c15b9a): areas 4, 6 and 7, no network; random calls to the engine

### Tested

- The launcher without a network, 3 ways: no interface, a network that drops everything, and a sign-in
  page that answers every request. Every page opened and closed at once.
- Round 3 and 6's launcher runs again, now with mods and saves: 284 starts with damaged files, 1,324
  sessions of random input, 18 on a full disk. No fault.
- 33 groups of engine functions (transforms, rects, quaternions, vectors, colors, curves, gradients,
  random numbers, bounds, meshes, textures, UI layout, JSON) with the same random arguments in both
  players, 60 calls each (UnityProbe `random`, `tools/UnityProbe/random-check.py`), and 125 single
  questions on what differed.
- The Workshop specs (`launcher-added-subscription`, `u60-m1-*`, `u60-m2-corrupt-zip`), both players: they
  need the Steam double built with `--dlc --ugc` in `QA_U57_STEAM` and in `E2E_ORIGINAL`'s copy, and
  time out at the restart dialog without it. `u60-w2-restart` ends in a failure by design.
- The periodic tests that had no recent result. Three failed as the original does or by its frame rate:
  `u60-w2-restart`, `a3-vista-starts`, `i3-key-pan`. Two were outdated and are corrected:
  `u60-x5-aquatic-logic` (the Trampoline asks for 1 kg of Rubber since 766861) and
  `r5-overlay-targets` (a reload's Mod Differences dialog, about the test tools' own Jlib, took
  its keys). `issue-48-fast-track` is skipped: Fast Track does not run on U60.

### Bugs of ours, fixed

| Bug | How to see it | Test |
| --- | --- | --- |
| On a network that drops everything, the mod reviews ask for ten catalogs in turn, 10 seconds each | a default route that leads nowhere | `LauncherCacheTests` |
| "Up to date" though the update check got no answer; What's new stays empty until a restart | the launcher offline | no-network runs |
| On Linux the launcher closed, and the crash window closed early with exit code 1, when a program pasting from it had closed its own window by the time the answer came; the crash window's exit code was wrong for such a request on closing too, 3 of 40 times | copy in the window, paste from a window that closes at once (`scripts/x11-paste-gone.py`) | `check-launcher.sh`, `check-native-crash.sh`, `X11ErrorsTests` |
| Setting `rotation`, or a new parent that keeps the place in the world, under a mirrored or unevenly scaled parent leaves the object turned or sized wrong; under a scale of 0 its position is lost | parent scale (-1, 1, 1) or (1, 2, 1) | `RandomCallsTests` |
| `JsonUtility.FromJson` drops AnimationCurve, Gradient and RectOffset fields, and a Vector3 as the root | a mod's settings with a curve | `RandomCallsTests` |
| `GetPixelBilinear` is half a texel off; `GetPixel` and `SetPixel` mirror where the original clamps; formats without green, blue or alpha read 0 there, not 1 | any texture | `RandomCallsTests` |
| Mip levels made by `Apply` round differently, and odd sizes take the wrong texels | a 5x3 texture | `RandomCallsTests` |
| Curves: wrap mode Default clamped, not looped; `AddKey(time, value)` left the tangents flat | `new AnimationCurve().AddKey(1, 2)` | `RandomCallsTests` |
| `FromToRotation`, `Slerp` between opposite directions, `Random.insideUnitSphere` and `rotation`, `HSVToRGB` far outside 0 to 1, `IntersectRay` from inside, gradient key times, and numbers too big in JSON | | `RandomCallsTests` |

### The original's own

- On Linux a colony freezes for good when a program pasting text copied in the game has closed its window
  by the time the answer comes: Xlib's `exit(1)` never finishes. The original did, 1 of 1 runs, as ours,
  1 of 1. Ours goes on since the launcher's fix, whose X error handler both use (25 such pastes).

### Left different

- Where `PackTextures` puts each texture (33 of 60): the rects it returns are right for its atlas.
- `LookRotation` with an up vector within 0.001 degrees of forward: which side counts as parallel follows no
  threshold found.
- Odd-sized integer mip levels: one texel in ten is one step higher.
- The pixels of an RGB9e5Float texture can't be read or set.
- Positions far out (around 1,000,000) differ in the last digits.

## Round 9 (2026-12-31, build 89e5014f5): areas 1 and 3 again

### Tested

- The launcher (30 starts) and the sandboxed game to its main menu (30) on Linux under setups unlike
  ours: an X server without RANDR, GLX, MIT-SHM, RENDER, XInput, XKB, Composite, SYNC or XTEST, 640x480,
  16-bit color, 300 dpi; C, Turkish and unknown locales; `HOME` missing, unset or read-only; no usable
  `TMPDIR`, cache, data or runtime folder; a dead D-Bus, an empty `PATH`, a bad time zone, no display.
  Only a missing display and, for the game, missing GLX stop it, with a message that says so.
  (Xvfb itself crashes without XFIXES, so that one says nothing.)

### Bugs of ours, fixed

| Bug | How to see it | Test |
| --- | --- | --- |
| In the sandbox on Linux and macOS the game lost the launcher's answer now and then: 4 of 41 starts, after which it ran without the network, browser and Steam, or quit at once as without Steam (1 of them). A message ended with a write of no bytes, which fails when the launcher has answered and closed already | 3,000 messages: 20 lost, 0 since | `SandboxTests.AMessageEndsWithItsLastByte` |

**A crash named after the wrong file (Windows).** The full check failed one line in three runs of
four: a fault made on purpose in SimDLL was recorded in KERNELBASE.dll. SimDLL catches a fault in a
part of its messages and raises it again (a C++ `throw;`); the recorder replaced the first record
with the second, whose place is RaiseException's. It now keeps the first (`raised_again` in
crash.c): 6 of 6 name SimDLL.dll after it, 0 of 2 before. `--test-native-crash raised-again` makes
one every time and fails with the old code. One past report names KERNELBASE.dll
(oni-moono-crashes#3), for another reason: the runtime's own raise after a null reference.

**Event messages, a colony in play (area 3).** Alt-tab, sleep, display, lock and theme messages
posted to the window: Vulkan 318, D3D11 352, OpenGL 300. All three exit 0, with no errors.

## Round 10 (2027-01-01, build da8ef4cb6): area 4, the Strict sandbox with mods; the updater

### Tested

- The 36 most used mods with a spec, in Moono at Strict (until now only Standard was played). 29
  pass, and one is skipped by the mod gate. None of the 6 failures is Strict's: Blueprints,
  Multiplayer Mod and Speed Control are broken upstream, Geyser Calculated Average Output Tooltip
  is broken by U60 (it quits the original too; the table said it works), and the specs of Mod
  Updater and No Drop were at fault (a row count that fails in the original too; too short a wait
  for a Duplicant's next errand, 4 of 4 after).
- The updater, read for a full disk and a connection that breaks or goes silent.

### Bugs of ours

| Bug | How to see it | Test |
| --- | --- | --- |
| An update whose connection goes silent never ends: Cancel and the limit of 30 seconds without data do nothing, and no other update can start | a server that sends 40 KB of the zip and stays open | `GitHubUpdaterTests.ASilentAnswerCanBeCanceled`, `ASilentAnswerEndsByItself` |

A plain `Stream.Read` of an answer heeds no token. The launcher's and the sandbox's other
downloads read with `ReadAsync` and a token.

## Round 11 (2027-01-01, build 7cbfcf7cf): areas 5 and 2, many mods at once; every tweak with popular mods

### Tested

On Linux with the game's build 766861.

- Four sets of 24 to 30 popular mods at once (111 from the table's first 185 ranks), with a
  player's default tweaks, in both players: a cycle of play, a save, a load, a save without
  unpausing, half a cycle more. Two of the sets again in a colony of 19 Duplicants and 1,274
  cycles, with half as much play. All pass, and our logs have no error that the original's lack.
- What loading changes between the two saves, compared for one set in the small colony and one in
  the old one: the same kinds of fields in both players, for about as many objects.
- The specs of 88 popular mods in Moono with `--game-tweak performance`. They run with
  `--game-tweak exact` otherwise, so without `instant-reachability` and the bug fixes that players
  have by default. 87 pass; the other mod no longer works in the original either.

Mods left out of the sets because the original fails with them too: Buildable Natural Tile and
Rational Priority (below), and one of two Free Resource Buildings mods, which add the same
building.

### Bugs of ours

None found.

### The mod table

Three mods it called working were broken by later U60 builds, in both players: Buildable Natural
Tile, Rational Priority and Material Selection Properties. Their results were from October. More
of the results from before build 762107 may be out of date in the same way. No Research Alerts'
spec looked for the Planter Box in the Food category; it is in Farming now.

## Round 12 (2027-01-01, build c943cb36c): areas 7 and 4, writes that fail

### Tested

- Every place the host and launcher write a settings, state or cache file, read for what happens
  when the write fails (a full disk, files of another user). The settings, the sandbox's policy,
  the mods' records and the caches are handled.
- A Workshop install started on a full disk, for real, with the fix: as it was, without
  `state/current`, and with an update waiting. All three open the launcher; the update installs once
  there is room.
- `UnityWebRequest` at 27 file names with spaces, `#`, `%`, `?`, `+`, accents and the like, each by
  10 ways of writing its address, in both players (UnityProbe `fileurl`); folders, missing and locked
  files, other methods, and downloads to a full disk.
- 12,000 damaged mod zips read and unpacked (`ModArchive`): each failure is one the launcher shows.

### Bugs of ours

| Bug | How to see it | Test |
| --- | --- | --- |
| A versioned install (the Workshop's or GitHub's) doesn't start when its `state` folder can't be written: each start rewrote `state/current`, and nothing caught the failure. Play and Restart after an update failed the same way | no room on the install's disk, or `state` owned by another user | `InstallTests.AStateThatCantBeWrittenPlaysOn`, `GitHubUpdaterTests.UpdateInstallsLatestUnpinsAndSwitches` |
| On Linux and macOS a mod's file asked for as `"file:///" + path` is not found | `UnityWebRequest.Get("file:///" + "/tmp/x")` | `WebRequestTests.FileAddresses` |
| A file whose name or folder holds `#`, `?` or `%20` is not found by `new Uri(path)`, or another file is read | a mod folder named `My Mod #2` | `WebRequestTests.FileByUriReadsAnyName` |
| A file read answers with code 0, and a missing one with a connection error; the original says 200 and 404 | | `WebRequestTests.FileAddresses`, `FileRequestsTakeGetAlone` |
| A download to a file on a full disk never ends | `DownloadHandlerFile("/dev/full")` | `WebRequestTests.DownloadToAFullDiskEnds` |

A state that hasn't changed is no longer written. A switch that can't be recorded waits for a
later start, and the running version plays.

Left different in file addresses: a backslash in a name on Linux (the original takes it for a
slash), the kind of exception for `file:/path` with accents, and a small download to a full disk,
which the original calls a success though nothing is written. The rules were measured on Linux.

**Seen once, not reproduced.** On a macOS runner (e740a20be, build job "Metal device") the player
aborted 5 s into a start: a NullReferenceException in `ConcurrentDictionary.TryAddInternal`, called
from `AllocMemDelegateHolder.GetRealInvokePtr`, Harmony's hook into the JIT. No other failed macOS
run since 2026-12-14 (97 of them) has it.

## Round 13 (2027-01-01, build 8f926050c): areas 1 and 3, Windows

### Tested

- Round 12's file addresses on Windows, in both players: 27 names by 10 ways, `C:\` paths with
  backslashes, locked files, folders and network paths to this computer.
- The sandboxed game on Windows with its folder and the player's profile named with accents, Chinese,
  `#`, `+`, `%`, `&`, `^`, brackets and the like: a colony loads, plays, autosaves, saves and loads
  again, every save whole, and the sandbox's grants are taken back (`sandbox-check-windows.sh local`).
  With a `;` in Moono's own folder .NET doesn't start, as no .NET program does: it separates the
  runtime's list of files. Windows allows none in an account's name.
- A colony in the sandbox (Standard) on an RTX 3090 with Vulkan and with D3D11 and its debug layer:
  36,000 frames at 60 a second, most of them at speed 3, with resizes, minimizing, maximizing,
  borderless, overlays, and Windows' alt-tab, sleep, lock, display and theme messages. The window
  always answered, the logs held no errors, the memory stayed level and the pictures are right.

### Bugs of ours, fixed

| Bug | How to see it | Test |
| --- | --- | --- |
| On Windows a mod's file by its path or `new Uri(path)` is "Malformed URL" when the path holds a `+` and a space (or another character an address escapes) | `C:\Users\A B\mods\x+y\z.png` | `WebRequestTests.PathsKeptAsWritten`, `FileByUriReadsAnyName` on Windows |

A folder asked for as a file answers 404 on Windows, not 200 with an error as on Linux. Left
different: a name with a colon, which .NET opens as a file's second stream and Mono refuses.

## Round 14 (2027-01-01, build 82f9a9597): area 2, the two largest colonies

Tested on Linux with the default tweaks: a colony of 17,629 cycles with 107,000 objects and a Spaced
Out one of 17,078 cycles with 86,000. Each was saved and loaded again three times with 240 seconds
of play in between, and played for 60 seconds, saved, loaded and saved in the original. The logs
held no errors and no duplicate-ID warnings.

No bug of ours. In the first colony the last save and its reload's were compared object by object,
and the reload changes the same kinds of things in the original: carried items are dropped, logic
gates and valves start over, and a few cells of water above their boiling point turn to steam. In
the second the totals were compared: the cells' mass is the same, no object is doubled, and what is
missing is the mirrored liquid of pitcher pumps (Round 1).

**The game's own: a hot airlock can lose its heat on a reload.** Two Mechanized Airlocks of 519 and
523 K came back at 300 K. A load opens them, and until the game runs again their temperature reads
0 K. A save made while still paused writes the default, 300 K, and the tiles close at it ("Invalid
cell modification (zero temp with non-zero mass)"). The original does the same with the same save,
at the same two doors.

## Round 15 (2027-01-01, build 85a96ad3e): area 7, how text is laid out

`Unity.TextMeshPro`'s layout is large, every label goes through it, and its tests covered the cases
someone had run into. Both players laid out 3,935 texts: every rich-text tag in 26 forms, tags within
tags, one tag round a few words, and mixes as the game and mods write them. Ours matched 1,048 of
the 2,000 in the last two groups. Each difference below happens every time.

**Ours, fixed:**
- Colored words in a half-faded label were drawn fully solid. They fade with it now.
- `<align>` without a value threw while the text was laid out.
- `<color=yellow>` was the wrong yellow.
- `<size=50%>` inside another was halved twice, and `<size=+4>` added twice.
- After `<alpha>`, the next color tag kept the alpha.
- `<rotate>` and `maxVisibleWords` did nothing, and `<scale>`, `<cr>`, `<shy>` and `<zwj>` were shown
  as text.
- `<pos=50%>` made a label's preferred width infinite.
- A carriage return did not take the pen back.
- `<page>` broke the line outside Page mode, and `<br />` lost its "/>".
- Closing `<voffset>`, `<margin>`, `<line-height>`, `<mspace>` and others went back to the tag before
  instead of to none.
- The wrong place or height: superscripts within superscripts, italic superscripts, bold in centered
  lines, indents after a line feed, margins on wrapped lines, percentages in `<line-height>`, and
  auto-sized labels' preferred height with `<size>` in them.
- Links that were cut off or never closed counted as links.
- A line could break after a minus sign ("-", "25% Stress").

Then the game's own 7,196 strings with a tag or a line break were laid out in both. Four differed,
fixed above; the rest are the same to the character.

`TmpMeasuredTests` lays out 2,325 of the texts and compares every character with the original's;
1,113 of the 1,866 it could compare before the fix differed then. 98 of the 3,935 still differ: malformed numbers,
texts cut at a line's first character, and mixes of three or more tags that change a line's height.
The rules are in `docs/cleanroom/textmeshpro.md` ("Tags and lines against random texts").

**Not ours to match:** 14 of the game's strings are highlighted here and plain in the original
("Planetoid", "Green Signal"). The game builds them from `UI.PRE_KEYWORD` and the like, which are
still null there: Mono runs a class's static constructor before the one that uses it has got that
far, and .NET runs it at first use. Ours are what the game's code says.

## Round 16 (2027-01-02, build a71ae5cbe): areas 1 and 7, translations, UI layout and math

### Tested

- The game's Chinese, Korean, Russian and English strings (about 19,000 each), laid out at the sizes
  and widths labels have, in both players. With the fixes all 75,834 break their lines alike.
- 600 made-up panels: layout groups, fitters, texts and pictures inside each other, then changed;
  grids, children resized by code, and font sizes through auto-size going on and off.
- 30 groups of math and Transform functions with made-up arguments, 80 calls each.

### Bugs of ours, fixed

| Bug | How to see it | Test |
| --- | --- | --- |
| Chinese and Korean lines break at other characters (117 strings) | a full-width mark, or Hangul after a Latin letter, at a line's end | `UiMeasuredTests` `breaks` |
| A layout group doesn't notice a child resized from code | `child.sizeDelta = …` | `driven` |
| A grid with fixed rows leaves its last rows empty | 5 children in 4 rows | `grids` |
| A child the group doesn't size gets a wrong size when its anchors were stretched | stretched child, `childControlWidth` off | `panels` |
| Turning auto-size off goes back to the font size from before | `enableAutoSizing = true; fontSize = 16; enableAutoSizing = false` | `sizes` |
| Angles within 0.26° of straight up or down read as 90°, the other two folded into one | `Quaternion.Euler(89.8f, 20f, 30f).eulerAngles` | `MathMeasuredTests` `euler-edge` |
| Under a mirrored parent (a negative scale) directions aren't mirrored, and `Translate`, `Rotate`, `LookAt` and `RotateAround` go the wrong way | a child of an object with scale (-1, 1, 1): `child.TransformDirection(v)` | `directions` |
| Messages reach inactive objects | `SendMessage` to an inactive object | `messages` |
| A perceptual gradient isn't rounded to 8 bits, and may leave 0 to 1; of two keys at one time the last counted | `GradientMode.PerceptualBlend` | `gradient-mode`, `gradient` |
| `Bounds.IntersectRay` is imprecise for a box far from the origin, `Vector3.Slerp` between opposite vectors | | `bounds`, `fromto-edge` |
| `Vector2Int.Clamp` with a minimum over the maximum | | `vec-more` |
| Functions that were missing | `Vector3.RotateTowards`, `Matrix4x4.rotation`, `GeometryUtility` and others | `unity-api-gaps.md`, "Since then" |

The original's `LookRotation` with an up vector almost along the view goes either way within rounding
noise; that is left out of the comparison, as is one digit of Perlin noise far from the origin.
