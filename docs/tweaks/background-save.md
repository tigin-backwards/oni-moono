# The colony summary a save writes

Before its own file, every save rewrites the colony's summary (`RetiredColonies/NAME/NAME.json`,
what the main menu's Colony Summaries shows): the Duplicants, the buildings and 16 statistics
with a point for every cycle. The game gathers them, turns them into JSON and writes the file,
all on the main thread.

With `background-save` on, a save still gathers the data on the main thread. The JSON and the
file are made on the save's writer, ahead of the save's own write. The writer runs the game's
serializer straight into UTF-8 in a buffer it keeps, so no string of the whole JSON (19 MB on a
late-game colony) and no byte array of it (9.5 MB) are made for each save. The gathered data is a
snapshot (strings, numbers and collections made for it, nothing of the live game), and the
file's bytes are the same.

- **Readers wait.** The game's reader of those files (`RetireColonyUtility.LoadRetiredColonies`,
  the Colony Summaries screen) waits for the writer first, as the next save, a load and the end
  of the run do.
- **Other callers** of `SaveColonySummaryData` (an achievement, retiring the colony) get the
  game's method. So does a save while another mod patches that method or
  `JsonConvert.DefaultSettings` is set, with a line in `Player.log` (`background-save: the
  colony summary is written on the main thread (...)`).
- **Verify.** With `ONI_TWEAK_VERIFY=1` the JSON is made on the main thread too and its bytes
  compared (`background-save: verify: the colony summary's JSON identical`).

## Saves a mod asks for

The save file itself is written in the background only for the game's own saves (autosaves, the
pause menu, the Save screen). When a mod calls `SaveLoader.Save`, the file is complete before
the call returns, as in the game, since the mod may read it straight away: Oxygen Not Alone's
host reads the save it just made and sends it to joining players. `Player.log` has a line for
each (`background-save: NAME.sav written before the save returned, as MOD asked for it`).
