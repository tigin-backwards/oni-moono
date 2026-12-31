# Tweaks for contributors

How the game tweaks are written, checked and translated, and each tweak's design notes. For
players, the tweaks and their options are in [TWEAKS.md](../TWEAKS.md).

## Design notes

Notes on how a tweak works and how it differs from the original, one file a tweak:

- [The smooth camera](smooth-camera.md) (an option: `--smooth-camera`)
- [The colony summary a save writes](background-save.md) (`background-save`)
- [Past days' report entries](compact-report-entries.md) (`compact-report-entries`)
- [The report history in a save](compact-report-history.md) (`compact-report-history`)
- [Critter turns](critter-needs-first.md) (`critter-needs-first`)
- [The sim after a failed load or a quit to the menu](defer-failed-load-shutdown.md) (`defer-failed-load-shutdown`)
- [The main menu after a save fails to load](failed-load-dialog.md) (`failed-load-dialog`)
- [Conveyor bridge moves](direct-rail-bridges.md) (`direct-rail-bridges`)
- [Animation events](fast-anim-events.md) (`fast-anim-events`)
- [The Load screen](fast-load-screen.md) (`fast-load-screen`)
- [Pipe network rebuilds](fast-pipe-rebuilds.md) (`fast-pipe-rebuilds`)
- [Table rows as they are built](fast-table-rows.md) (`fast-table-rows`)
- [Fetch checks by pile](fetch-by-cell.md) (`fetch-by-cell`)
- [The dig marker memory fix (retired)](fix-dig-marker-memory.md) (`fix-dig-marker-memory`)
- [The bagged critter crash fix](fix-bagged-critter-crash.md) (`fix-bagged-critter-crash`)
- [The Sweepy dock crash fix](fix-sweepy-dock-crash.md) (`fix-sweepy-dock-crash`)
- [The fix for items saved twice](fix-saved-twice-crash.md) (`fix-saved-twice-crash`)
- [The destroyed item memory fix](fix-destroyed-item-memory.md) (`fix-destroyed-item-memory`)
- [The Duplicant atlas fix](fix-duplicant-atlases.md) (`fix-duplicant-atlases`)
- [The Load screen click fix](fix-load-screen-clicks.md) (`fix-load-screen-clicks`)
- [The old colony memory fix](fix-old-colony-memory.md) (`fix-old-colony-memory`)
- [The released sounds fix (retired)](fix-released-sounds.md) (`fix-released-sounds`)
- [The sound pile fix](fix-sound-piles.md) (`fix-sound-piles`)
- [The table scroll fix](fix-table-scroll.md) (`fix-table-scroll`)
- [The colony snapshot fix](fix-timelapse-snapshots.md) (`fix-timelapse-snapshots`)
- [The sound memory guard (retired)](fmod-quarantine.md) (`fmod-quarantine`)
- [The FMOD steal fix](fmod-steal-fix.md) (`fmod-steal-fix`)
- [Instant reachability](instant-reachability.md) (`instant-reachability`)
- [Table rows in sight](lazy-table-refresh.md) (`lazy-table-refresh`)
- [The loading screen](loading-animation.md) (`loading-animation`)
- [Accurate timing at low FPS](low-fps-timing.md) (`low-fps-timing`)
- [More critter turns](more-critter-turns.md) (`more-critter-turns`)
- [The collection at a scene change](no-repeat-scene-gc.md) (`no-repeat-scene-gc`)
- [Items lost below a world](off-world-fallers.md) (`off-world-fallers`)
- [The window during a save's read](pump-during-loads.md) (`pump-during-loads`)
- [Partitioner slots held until the next scan](partitioner-slot-quarantine.md) (`partitioner-slot-quarantine`)
- [The sandbox](sandbox.md) (`sandbox`, Windows)
- [The game without its sound device](sound-fallback.md) (`sound-fallback`)
- [Incremental path probes](path-probe-repair.md) (`path-probe-repair`)
- [Faster paused game](paused-sim.md) (`paused-sim`)
- [Simulation not tied to FPS](sim-step-pace.md) (`sim-step-pace`)
- [Colony images written in the background](wait-timelapse-writes.md) (`wait-timelapse-writes`)
- [Forced mod downloads with the launcher's updates](verified-mod-updates.md) (`verified-mod-updates`)
- [Loading the launcher's save at start](load-save-at-start.md) (`load-save-at-start`)
- [The launcher's game data folder](game-data-folder.md) (`game-data-folder`)
- [Crash blame](fix-crash-blame.md) (`fix-crash-blame`)
- [Mods kept on after a crash](keep-mods-after-crash.md) (`keep-mods-after-crash`)
- [Mod Safe Mode](mod-safe-mode.md) (`mod-safe-mode`)

## How "exactly the same" is checked

Each exact tweak has a verify mode (`ONI_TWEAK_VERIFY=1`). The tweak still takes its shortcut,
but the game's own work is done as well and the two are compared, bit for bit where the result
is data. QA's verify stage runs a late-game colony with every tweak on in this mode, every
overlay opened in turn, for at least 10 game minutes, and fails on any mismatch.

### Sampled checks

`fast-symbol-overrides` and `fast-anim-batches` also check themselves in every session, so a
player's `Player.log` shows whether they drifted from the original game on that machine. Each
of them runs its verify mode's checks on a sample instead of on everything:

- `fast-symbol-overrides`: one kept application (a Duplicant's override application replayed
  from its kept calls) every 8 frames, picked anew each time. The lookups are redone and must
  give the kept calls, and every block entry the calls wrote must still hold its value. A check
  costs about as much as 20 replayed applications.
- `fast-anim-batches`: each frame, one controller a worker wrote ahead (its instance data redone
  and compared byte for byte, its symbol block's slot and bytes), one override block written
  after the game's loop (its version unchanged since the loop reached it), and one batch's
  controllers (none written ahead and left unreached by the loop).

The checks allocate nothing and log nothing while they find no difference, but a line at the
first check (`NAME: sampled checks on`). The first 5 mismatches are logged in detail
(`NAME: sampled check mismatch N: ...`, with the object's name, prefab, animation, the symbol or
byte and both values); after that, a line a minute while more come (`NAME: sampled checks: N
mismatches in M checks over the last minute`). With `ONI_TWEAK_TIMING=1` each tweak adds the
checks' time a frame and the longest check every 600 frames.

- `ONI_TWEAK_SAMPLE_VERIFY=0` turns them off. `ONI_TWEAK_VERIFY=1` replaces them with the full
  checks.
- `ONI_TWEAK_TEST_SAMPLE_CORRUPT=1` (test runs) spoils one result of each tweak once, at a
  sampled check, which must report it ([`anim-sample-checks-detect.yaml`](../../tests/e2e/anim-sample-checks-detect.yaml)).

Measured on a late-game Spaced Out colony (Linux, `ONI_TWEAK_TIMING=1`, steady 600-frame
windows): `fast-symbol-overrides` 0.005 ms a frame, its longest check 0.09 ms;
`fast-anim-batches` 0.003 ms a frame, its longest check 0.03 to 0.15 ms. The first check of
each costs more once, in the first seconds of the colony (1.7 and 0.5 ms: compiling the check,
and the scratch texture). Specs: [`anim-sample-checks.yaml`](../../tests/e2e/anim-sample-checks.yaml)
and [`anim-sample-checks-vanilla.yaml`](../../tests/e2e/anim-sample-checks-vanilla.yaml) (no
mismatch).

## Writing a tweak

A tweak's class (the one with its `Name` constant) declares every game member it relies on with
`[GameMember(...)]`, so a game update that changes one turns the tweak off instead of breaking
the game ([ARCHITECTURE.md](../ARCHITECTURE.md#6-configuration-and-paths), "How game tweaks install"):

- each method it patches, by the kind of patch (`Prefix`, `Postfix`, `Transpiler` with its
  `Rewrites`, `Finalizer`; `Replaces` too for a prefix that can skip the method);
- each member or type it reaches by name (`Uses`): `AccessTools.Field(typeof(Grid), "x")`,
  `AccessTools.TypeByName("NavType")`, `Traverse`, `Type.GetMethod("x")` and the like. A name
  written as `nameof(...)` needs one too: the compiler checks only that the name exists, not
  the member's signature;
- each game method its code reimplements without patching it (`Mirrors`, with the method's
  fingerprint for each frozen build), with `[MirrorsGame("signature")]` on that code.

`scripts/check-tweaks.sh` (in check.sh) fails on a lookup or a mirror that is not declared and
prints the line to add. `--check-tweaks review` prints the fingerprints. A lookup whose type or
name is computed is listed as not checked. Once you've checked it, mark its method
`[NameLookupReviewed("why")]`.

### The screen's text

Each row in `GameTweakNames.Rows` has a `Title`, an `Effect` (the line under the title) and a
`Detail` (the tooltip):

- The line says what the player notices, in one short sentence (about 10 words). Not how it
  works.
- The tooltip holds only what helps decide: the trade-off, what differs from the original game
  ("as in the original" where it matches), and when the tweak turns itself off for a mod. Leave
  it empty when there is nothing to add.
- No mechanism, internals or code terms.
- Bug fixes say what the bug looked like in game.
- One idea per sentence. No colon chains, no setup-then-payoff pairs, no padding, no "own".
- Gains go in the measured line (`TweakGain`), not in the text.

Examples:

- `fast-conduit-sorts`: "Pipes and rails no longer re-sort every building's update each
  second." → "Less work sorting pipe and rail buildings each second." The tooltip about
  repeating the last sort's reordering is gone.
- `partitioner-slot-quarantine`: "Piles of falling debris no longer make Duplicants mistake an
  item for an errand, or crash Moono." → "Lots of falling debris doesn't make Duplicants mix up
  items and errands, or crash the game." The tooltip about reused object numbers is gone.
- `post-load-gc`: the tooltip "The memory cleanup that would pause the game about a minute into
  play runs at the end of the load instead, while the game is still paused." → "Loading takes a
  fraction of a second longer. Only with Fast garbage collection."
- `direct-rail-bridges`: a five-sentence tooltip on rail tiles, germs and egg state → "What the
  rails carry is unchanged. The Conveyor overlay may draw two overlapping items in the other
  order. Off while a mod changes how rails store items."

The same rules apply to the crash window and other text the player sees. Release notes follow
[RELEASES.md](../RELEASES.md#writing-the-release-notes), "Writing the release notes".

## Translating Moono Tweaks

The screen shows the game's language when the player has a translation for it, and English
otherwise. Translations are `.po` files in the game's format, in `translations/` (beside the
player in a release): `zh.po` is Simplified Chinese, `ko.po` Korean and `ru.po` Russian (the
game's own languages besides English), `de.po` German, `pt.po` Brazilian Portuguese, `ja.po`
Japanese, `fr.po` French and `es.po` Spanish (the most-used translation mods' languages). The
player picks the file named after the game's language code (`Localization.GetLocale().Code`),
then that code's part before `_` or `-`. The code is `zh`, `ko` or `ru` for the game's own
Chinese, Korean and Russian, and also `zh` for a translation mod whose language contains it
(Traditional Chinese packs too). For other translation mods it is the `Language:` header of the
mod's `strings.po`, such as `de` or `pt_BR` (which finds `pt.po`).

Each string has a key (`msgctxt`, such as `STRINGS.MOONO.TWEAKS.ROWS.FAST_JOBS.TITLE`), the
English it was translated from (`msgid`) and its translation (`msgstr`). A string that is
missing, empty, or whose placeholders (`{0}`) or tags differ from the English shows in English.
Launch options and paths are not translated.

To add a language:
1. Copy `translations/moono.pot` to `translations/CODE.po` (CODE as above) and fill in each
   `msgstr`. Only `\"` and `\n` work as escapes.
2. Run the catalog tests:
   `out/bin/OniMoono.UnityEngine.Tests/debug/OniMoono.UnityEngine.Tests -class OniMoono.Tests.TweakTranslationTests -showLiveOutput`
   (after `scripts/check.sh` or a build). They fail on an unknown key or a placeholder that does
   not match the English, and list the strings that are missing or were translated from older
   English (stale).

These eight cover the whole catalog: a string added without its translation in each fails `TweakTranslationTests.CompleteTranslationsCoverTheCatalog`, which names it
(`moono-tweaks-search-zh.yaml` expects every row in Chinese).

The same files translate the Workshop loader mod's dialog (`STRINGS.MOONO.LOADER.*`,
`src/MoonoLoader/LoaderStrings.cs`; docs/INSTALL-MODES.md), which reads them from the item.

They also translate the messages the player shows before the game loads
(`STRINGS.MOONO.START.*`, `src/OniMoono.Host/Launch/StartText.cs`): a Moono build for another
game version, a game install missing files, and the standalone launch's (no game found, Steam
not running). The game's translations are not loaded then, so the player picks the language
itself:

1. The game's choice in `kplayerprefs.yaml` in its settings folder
   (`Documents\Klei\OxygenNotIncluded` on Windows, `~/.config/unity3d/Klei/Oxygen Not Included`
   on Linux): `SelectedLanguageType` `Preinstalled` with `SelectedLanguageCode` (`zh_klei` is
   `zh`), `UGC` with the translation mod's `strings.po` header, or `None` for English.
2. Without a choice there (no file, no key, a damaged file, a translation mod not found): the
   system's UI language.

The file is then found as above. Player.log's `start messages:` line says which language was
chosen and why.

And they translate the Moono launcher (`STRINGS.MOONO.LAUNCHER.*`,
`src/OniMoono.Host/Launcher/LauncherText.cs`; docs/LAUNCHER.md, "Translations"), whose Tweaks
pages show the catalog's strings too. The launcher takes the game's choice in
`kplayerprefs.yaml` as above but, as the game, shows English without one (not the system's
language).

When the English changes in `src/OniMoono.Host/GameTweaks/GameTweakNames.cs`, `TweakStrings.cs`,
`LoaderStrings.cs`, `StartText.cs` or `LauncherText.cs`,
run the unit tests with `ONI_UPDATE_DOCS=1` to regenerate `moono.pot`; the tests then list each
translation's stale strings.
