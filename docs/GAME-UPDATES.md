# When the game updates

The procedure for a new build of Oxygen Not Included, drawn from the U60 updates
(`docs/research/u60-762230.md`, `u60-763023.md`, `u60-763325.md`, `u60-763612.md`). It applies
to `master`, the branch for the public game (U60 since the U60 cut-over, docs/RELEASES.md); a
future beta would get its own branch (docs/RELEASES.md, "A future beta"). The frozen `u59`
branch takes no updates. BUILD is the new build, OLD the one the branch targets now. Run builds, players and checks through runq
(`RUNQ_OWNER=gameupdate RUNQ_LEVEL=release`, docs/RUNQ.md).

Never write to the live Steam install, Steam's settings, Documents or `%LOCALAPPDATA%\oni-moono`:
read the live install only, and freeze copies.

## The game's code history

Klei's decompiled code for every build is in **oni-archives**
(`%USERPROFILE%\Development\oni-archives`; from WSL,
`$(ls -d /mnt/c/Users/*/Development/oni-archives)`). It replaces `E:\Development\oni-versioning`:
don't read that one, tag it or add builds to it.

- `history/` is a git repository with a tag per build, `UPDATE-BUILD` (`U59-744825`,
  `U60-763612`), from the 2017 alpha to the newest beta. Branch `release` holds public builds,
  `preview` the public_testing betas. A second binary under one ChangeList gets a letter
  (`U57-700386`, `U57-700386b`).
- Each tag holds both assemblies (Assembly-CSharp and -firstpass), one flat file per top-level
  type (`raw/Assembly-CSharp/Game.cs`, not ilspycmd's `-p` layout). `raw/` is ILSpy 11.1 of the
  shipped DLL, for reading and line citations. `norm/` is recompiled and normalized so that two
  builds, beta against release too, differ only where the code did, for diffs. `index/<asm>.tsv`
  has a row per member with hashes; `assets/` holds StreamingAssets' YAML, strings and JSON.
- `builds/manifests/<TAG>.json` lists every stored file of the Windows depot (457141) with its
  sha256 and size, and the build's date and Steam manifest id. `builds/objects` holds the files
  but the heavy assets (no `.assets`, `.resS`, `.resource`, `.bank`, bundles or `levelN`). There
  is no Linux depot.
- **Queries:** the `oni-archives` MCP server: `list_builds`, `find_members` (exact member keys
  first, such as `Game::OnPrefabInit()`), `changed_members A B` (members added, removed and
  changed; use it instead of a `git diff` of whole trees), `member_history`, `get_member`,
  `diff_member`, `diff_type`, `search`, `first_seen` (slow). A tag can also be `latest`,
  `latest-release`, `latest-preview` or a bare build number. The default tree is `norm`; pass
  `tree=raw` for the shipped DLL's text. On Windows, from the repository's root,
  `py tools\archive.py` does the same: `changed A B`, `history MEMBER`, `show MEMBER --tag T
  --tree raw`, `diff MEMBER A B`, `search TEXT --tag T`, `list`, and `materialize TAG DEST` for a
  build's `Managed\` (`--all` for its whole stored tree).
- **Writes:** a build goes in only through `add` (§3). Never write to `history/`, `builds/` or
  the manifests by hand. Anything else, a fix or a rename, is the oni-archives owner's call: ask.
- **One decompiler per comparison.** `cache/decomp` and `out/local-tools/decomp` are ilspycmd
  9.1 and the history is ILSpy 11.1, so comparing them is mostly naming noise. Answer
  cross-build questions from the history; local decompiles are for reading only.
- **Citing game code.** Studies and other docs cite a tag and a member key (`U60-763612`,
  `Game::OnPrefabInit()`) or a line as `BUILD:raw/<asm>/<Type>.cs:N`
  (`763612:raw/Assembly-CSharp/Game.cs:N`), not `uBUILD:File.cs:N` in a private decompile. A
  cross-build finding is reproduced with the `changed_members` or `member_history` call it came
  from (MCP or `archive.py`), named in the doc. Past docs were moved to these forms too: their
  oni-versioning hashes became tags and their private-decompile lines archive lines.

## 1. Identify the build

- [ ] **Changelist:** `KleiVersion.ChangeList` in the new `Assembly-CSharp.dll`, read from its
  metadata without running it (copy the file to a scratch folder first):
  `ilspycmd -t KleiVersion Assembly-CSharp.dll`.
- [ ] **Unity version:** the header of `OxygenNotIncluded_Data/globalgamemanagers`
  (`head -c 80 globalgamemanagers | strings`). If it changed, stop: that needs a new type tree
  database and version check, a much larger job.
- [ ] **Steam build:** `buildid` and the depots' manifests in the live
  `steamapps/appmanifest_457140.acf`.
- [ ] **Did the other Steam branch change?** `py tools\archive.py add` (§3) reads the current
  manifests of both public and public_testing in one Steam login and says which are new. The
  store already records U59's 4837644823067158760 and U60's 5197059997116858289. A new
  public_testing build matters only once Moono follows a beta again; `u59` takes no updates.

## 2. Freeze the build

- [ ] **Windows and Linux:** DepotDownloader 3.x (`E:\oni-builds\depotdownloader`), the saved
  login, into new folders named for the build: `-app 457140 -os windows -all-platforms=false
  -beta public_testing -dir E:\oni-builds\oni-win-BUILD` and `-app 457140 -os linux -beta
  public_testing -dir E:\oni-builds\oni-linux-BUILD` (no `-beta` for a public build). One download at a
  time, and never beside oni-archives' `add`: two sessions on one login drop each other. 3.x warns that it did not use
  `-all-platforms=false`; one platform is its default. Retry a dropped connection; success is its
  `Total downloaded` line, not its exit code. Check that the main depot's manifest and
  `Assembly-CSharp.dll` match the live install's.
- [ ] **macOS:** the same, `-app 457140 -os macos -dir E:\oni-builds\oni-mac-BUILD` (8 depots,
  about 4.3 GB). CI's macOS workflows need it in §5's Mac refs.
- [ ] **Linux-side copies:** `~/projects/oni-linux-BUILD` (the Linux download without the DLC
  `StreamingAssets` entries that `~/projects/oni-dlc-OLD` holds) and `~/projects/oni-dlc-BUILD`
  (those entries from `oni-win-BUILD`).
- [ ] **Test install:** `out/local-tools/u60orig-BUILD` in the main checkout: `u60orig-OLD`'s
  links pointed at the BUILD copies, its DLC-owning Steam double copied as is. No link may point
  into the Steam install.
- [ ] **OniMcp:** `ONI_GAME_DIR=~/projects/oni-linux-BUILD scripts/onimcp.py
  out/local-tools/onimcp-u60-BUILD`.
- [ ] **The isolated Windows original** `E:\oni-builds\BrutalNotIncluded-BUILD`:
  `scripts/e2e-windows/run.py` makes it from `oni-win-BUILD` on the original's first run
  (`ONI_DOORSTOP_SOURCE`: another copy, for Unity Doorstop's `winhttp.dll`).
- [ ] **qa.env:** `out/local-tools/qa.env` of the checkout (and of a QA worktree) names the BUILD
  test install and OniMcp.

## 3. Archive and compare

- [ ] **Add the build to oni-archives:** `py tools\archive.py add --push` in oni-archives, after
  §2's downloads have finished (it logs in with the same Steam account; two sessions on one login
  drop each other). It downloads the new manifests, names the build (a beta after release N is
  N+1), decompiles, commits, gates against the previous build on its branch and pushes. If its
  gate fails it stops before pushing: tell the user rather than editing oni-archives. No
  `E:\Development\U60-BUILD` decompile folders: a tool that needs a build's DLLs gets its
  `Managed\` from `py tools\archive.py materialize TAG DEST`.
- [ ] **Changed files**, OLD against BUILD: `python3 -I scripts/build-diff.py` on the two
  frozen folders of each platform (`/mnt/e/oni-builds/oni-win-OLD oni-win-BUILD`, then
  `oni-linux-OLD oni-linux-BUILD`; `--json OUT` for the lists). It compares every file by
  SHA-256 (`.DepotDownloader` left out) and sorts a changed binary further:
  - **re-signed only:** a PE file (.exe, .dll) whose Authenticode image hash is the same, as
    `PeImageHash.cs` computes it: only the signature changed. Klei re-signs its Windows
    binaries in some builds (59 in 766087).
  - **rebuilt, same code:** a PE or ELF file that is the same once the build's noise is zeroed:
    time stamps, CheckSum, signature, the PDB's GUID, age and path, the ELF build ID, the
    version resource's file and product versions, and the two build numbers (as ASCII,
    UTF-16 and a 32-bit integer; taken from the folder names, or `--builds OLD BUILD`).
    `SimDLL.dll` was, in 766087.
  - **changed:** "data/layout changed, code same" when `.text` is the same, else "code
    changed"; each with the differing bytes per section.

  Re-signed-only and rebuilt-same-code files count as unchanged. Then what changed and what did
  not (firstpass, Unity, BCL, FMOD, SimDLL).
- [ ] **Changed code:** `changed_members OLD BUILD` (MCP, or `py tools\archive.py changed`):
  every member added, removed or changed, bodies included.
- [ ] **Serialized data:** a UnityPy listing of `globalgamemanagers`, `level0`,
  `resources.assets` and `sharedassets*.assets` (type, name, path ID, size and MD5 of each
  object), compared by path ID and by type, name and size (path IDs are dense, so an insertion
  renumbers the rest). A texture's pixels are in the `.resS` file, outside its object's bytes:
  hash each `Texture2D`'s stream data (`m_StreamData` offset and size) too.
- [ ] **AssemblyDiff**, for signatures: OLD against BUILD for Assembly-CSharp (and firstpass
  when changed), the members gone or added; and Linux against Windows of BUILD (one Windows-only
  field, `Global.saveFolderTestResult`, is expected).
- [ ] **Patch notes**, item by item: the code (`BUILD:raw/<asm>/<Type>.cs:N` or a member key) or
  data behind each, and what Moono does differently, if anything.

## 4. Impact on Moono

- [ ] **check-tweaks review:** `scripts/check-tweaks.sh --review` on the four frozen folders
  (`oni-linux-BUILD`, `oni-win-BUILD`, `oni-linux-OLD`, `oni-win-OLD`), then `diff -r` of the
  listings in `out/tweak-review/`. A changed fingerprinted body is reviewed before its hash is
  accepted.
- [ ] **Our hooks into changed code:** grep `src/` for every type in `changed_members OLD
  BUILD`, and check each against the tweaks of its area (fetch, conduits, overlays, rooms, rockets,
  saves).
- [ ] **Engine surface:** what the new code relies on in the engine (coroutines, destruction
  timing, schedulers), checked against ours.
- [ ] **Natives and FMOD:** `fmod-steal-fix` patches only libraries whose hash it knows (on
  Windows the Authenticode image hash, so a build that only re-signs `fmodstudio.dll` needs no
  new row; `FmodStealPatchTests.MatchesTheShippedFiles` says when one does); `check-natives` (in
  check.sh) checks the plugins' entry points.
- [ ] **Steamworks (the sandbox's Steam stand-ins):** `scripts/check-steam.sh` (in check.sh)
  compares each new build's Steamworks.NET bindings and Valve's library (`steam_api64.dll`,
  `libsteam_api.so`, `libsteam_api.dylib`) with its system's record the stand-ins were made for. When Steamworks changed: run `tools/SteamBroker/gen.py` on the new
  Steamworks.NET (its source in `src/ThirdParty/Steamworks.NET`, the SDK's `steam_api.json` in
  `cache/steamworks.net`), review `src/OniMoono.Host/Sandbox/Steam/steam-exports.json` for each
  new or changed export (look hard at any that takes a path, a URL or a function pointer, or
  starts something; a new one stays refused until a row says otherwise), then write the record:
  `out/bin/OniMoono.Host/debug/OniMoono --game /mnt/e/oni-builds/oni-win-BUILD --check-steam write` (and
  `oni-linux-BUILD`, `oni-mac-BUILD`) and copy each to `src/OniMoono.Host/Sandbox/Steam/` (`steam-record.json`,
  `steam-record-linux.json`, `steam-record-macos.json`). Until then the launcher refuses each changed
  export in the sandbox (a `steam` block) and keeps Steam on for the rest.
- [ ] **Mods:** the members AssemblyDiff finds gone; whether U60's removed members
  (`LocText.ModifyLinkStrings`, `PlantAttributes.YieldAmount`) are still gone; onimaxxing's data
  for BUILD (`https://cdn.onimaxxing.com/mods-data/BUILD/catalog.json`). Without it the mod gate
  skips every mod with binaries until `ONI_GAME_BUILD` names a build that has data.

## 5. Retarget the branch

As in `13b5e5b9` and the commits after it (`u60-763023.md`, "Moono's commits for 763023"):

- [ ] OLD → BUILD in `Directory.Build.props`, `scripts/env.sh`, `regen-surface.sh`,
  `unityapi.sh`, `onimcp.py`, `workshop-item.py` (`minimumSupportedBuild`),
  `scripts/e2e-windows/run.py` (`WIN_GAME`, `WIN_ORIG`), `src/OniMoono.Host/Install/GameBuild.cs`,
  `docs/DEVELOPMENT.md`, `docs/INSTALL-MODES.md` and the tests' fallbacks
  (`tests/Shared/GameInstall.cs`, `GameData.cs`, `AnimationTests.cs`,
  `LoadScreenClickBugTests.cs`, `PathGridPagesTests.cs`, `tests/scripts/test_workshop_item.py`).
- [ ] **V1 fixtures:** early-base with bytes 0-3 set to BUILD and BUILD+1, uploaded with
  `scripts/fixtures.py bless PATH --name v1-current.sav` (and `v1-newer.sav`) with `--description`
  and `--build`; the comment in `tests/e2e/u60-v1-build-check.yaml`; the refs repository's
  `saves/README.md`.
- [ ] **Fingerprints:** `linux-BUILD` and `win-BUILD` in every accepted list in `src/` that names
  OLD (once the bodies are reviewed); `fmod-steal-fix`'s range and `docs/tweaks/fmod-steal-fix.md` when the FMOD
  libraries are the same bytes (on Windows, the same bytes but for the signature).
- [ ] **CI refs:** `scripts/make-refs.sh ~/projects/oni-linux-BUILD BUILD <refs clone>`; commit
  and push the refs repository (its README and `saves/README.md` too); `ci/game-refs.json` (BUILD
  the default, OLD kept) with that commit. Check with `scripts/fetch-game-refs.py OUT`.
- [ ] **Stripped game:** the branch's `tools/GameStrip` (Release) `strip
  E:\oni-builds\oni-linux-BUILD OUT/oni-BUILD`; `tar --sort=name --mtime=@0 --owner=0 --group=0
  --numeric-owner --transform s,^oni-BUILD,BUILD,` then zstd -19 (without a `zstd` command, the
  Python `zstandard` module at level 19 makes the same format); a refs release
  `game/BUILD-SHA16` with the archive and its `SHA256SUMS`; `ci/game-content.json`. Check with
  `scripts/fetch-game-content.py game OUT`.
- [ ] **Mac refs** (every macOS workflow fetches these; without them each stops at "macos build
  BUILD is not in game-content.json"). With the branch's `tools/GameStrip` and
  `tools/ShaderSurvey` (Release), from `APP=E:\oni-builds\oni-mac-BUILD/OxygenNotIncluded.app`,
  each folder archived as above without `--transform` (`tar … -cf - DIR | zstd -19`), and each
  release made with `gh release create TAG -R tigin-backwards/oni-moono-refs --latest=false
  ASSET… SHA256SUMS`:
  - the stripped bundle: `GameStrip strip APP OUT/BUILD-mac`, archived as `oni-BUILD-mac.tar.zst`;
  - the shader pack: `ShaderSurvey pack APP/Contents/Resources/Data shaders-BUILD-mac.pack`;
    both in release `game/BUILD-mac-SHA16` (the bundle archive's hash), one `SHA256SUMS`;
  - Klei's own player's bundle: `GameStrip strip-player APP OUT/BUILD-mac-player`, archived as
    `oni-BUILD-mac-player.tar.zst`, release `game/BUILD-mac-player-SHA16`;
  - the banks with their samples: `APP/Contents/Resources/Data/StreamingAssets/*.bank` copied
    into `OUT/BUILD-mac-banks`, archived as `oni-BUILD-mac-banks.tar.zst`, release
    `game/BUILD-mac-banks-SHA16`.

  Then `ci/game-content.json`'s `macos` entry for BUILD (OLD kept): tag, asset, size and SHA-256
  of each, `shaders`, `player` and `banks` included. The macOS workflows take the top-level
  `default_build` unless the `macos` section names its own; that is only a stopgap to keep them on
  OLD while BUILD's Mac refs are missing, so drop it once they are uploaded. Check with
  `scripts/fetch-game-content.py game OUT --platform macos` (and `player`, `banks`, `shaders`).
  `tests/scripts/test_game_content.py` (in `scripts/check.sh`) fails while `Directory.Build.props`' build lacks a Linux or Mac entry,
  either manifest defaults to another build, or the `macos` section's own `default_build` lags.
- [ ] `ci/game-tests/budget/BUILD.txt`, `.github/workflows/workshop.yml`'s refs build,
  `BUDGET_BUILD` in `macos-e2e.yml` and `macos-compat.yml`, `docs/RELEASES.md`.
- [ ] **Mod table:** the build ranges in `scripts/modtable.py`, then
  `scripts/modtable.py > docs/MOD_COMPATIBILITY.md`.
- [ ] Fix what breaks; `scripts/check.sh` green (it runs check-tweaks on every frozen build of
  the branch's update, the older ones included).

## 6. QA

In a worktree of the branch with the retarget, after `dotnet build tools/E2eDriver -c Release`
and `scripts/build-windows.sh release`, with the Windows Steam double in its
`out/local-tools/steamstub-dlc-win/` and a `qa.env` naming BUILD. Jobs of 15 minutes or less.

- [ ] **Linux quick QA**, both players (the Vulkan gate in ours): a list file holding

  ```
  game-update-smoke
  u60-v1-build-check
  u60/vk-gate ours player-args='--renderer vulkan'
  ```

  then `scripts/e2e.py --player both --lanes 3 --list FILE`.
- [ ] **Windows Vulkan smoke** on a late game, ours:
  `scripts/e2e-windows/run.py --player ours tests/e2e/game-update-smoke-late.yaml` (monitor 2,
  `--no-focus`, muted, `ONI_HOST_NO_DIALOG` through runq; never the background flag).
- [ ] A one-off spec for each fix that touches a path a tweak hooks.

`game-update-smoke` and `game-update-smoke-late` name no build: they play whatever game
`qa.env` points at.

## 7. The study

- [ ] `docs/research/u60-BUILD.md`, in the shape of the earlier ones: what replaced what and
  when, the changed and unchanged lists, whether U59 changed, Sources, Summary, The code delta
  (the patch notes as a table, Note | Code | Moono, and the changes the notes do not mention),
  the impact on Moono's tweaks and engine, Mods, the data delta, the frozen copies, what the
  retarget changed, the commits table, and the QA results as a table. Its Sources name the
  oni-archives tags and the `changed_members` call behind the code delta; it cites code as
  "Citing game code" above says.
- [ ] Push the branch; say whether release drafts built for OLD stay valid.

## One-off checks

Checks to run again on a new build, besides the gate (`scripts/check.sh`, the unit tests) and the
parity scenarios in `docs/PARITY.md`. They are too slow or too broad for every change, but the
place a new build can break assumptions this engine makes about its data.

- **Videos, every frame.** The unit tests compare the first 60 frames of each clip with libvpx.
  With a new build, compare every frame of every clip:
  `ONI_FULL_VIDEO_CHECK=1 LD_LIBRARY_PATH=<dir with libvpx.so.9> out/bin/OniMoono.UnityEngine.Tests/debug/OniMoono.UnityEngine.Tests -method OniMoono.Tests.Vp8DecoderTests.ClipsDecodeAsLibvpxDecodesThem`
  (about 17,000 frames, most of an hour in a debug build). Without a system libvpx, Ubuntu's
  package can be unpacked into a scratch directory: `apt-get download libvpx9`, then
  `dpkg-deb -x libvpx9_*.deb <dir>`.
- **Windows and Linux builds alike.** The Windows player assumes the Windows build is the same
  game build as the Linux one (`KleiVersion.ChangeList`) and that its shaders carry OpenGL
  programs; `tools/AssemblyDiff` between the two builds' assemblies and `--check-shaders` on
  Windows show whether that still holds.
