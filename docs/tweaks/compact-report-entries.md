# Past days' report entries

Every day's report keeps a list of about 240 entries, and each entry its own list of entries
per Duplicant or building. On a late-game colony (cycle 17,000) that is 4.1 million objects in
187,000 arrays that the game never changes once the day is over, and that every full garbage
collection traces. `compact-report-history` moved their notes into flat arrays;
`compact-report-entries` does the same for the entries themselves:

- **Packing.** After a load, every past day goes into flat arrays of 40 bytes an entry (its
  numbers, its context as an index in a table of strings, its children as a range), and its
  list becomes null. At each night the day that ended goes the same way. Today's report stays
  as the game keeps it. A day of a shape the arrays do not keep exactly (an entry of another
  type, a `gameHash` set, a null in a list) stays as the game has it.
- **Reading.** The game reads a day's list itself in four places, checked at start-up from its
  code: a new day, `DailyReport.GetEntry`, `SaveLoader.GetDailyReportMetrics` (a day from
  `ReportManager.FindReport`) and the stress panel (today's). `GetEntry` on a packed day makes
  that entry again as an object, with its children; `FindReport` makes the whole day. The
  objects made are kept for the last 32 days read, so paging the reports screen shows the
  same objects. A day leaving those 32 is compared with its arrays, and packed again from the
  objects when something wrote to them (a `GetEntry` that added an entry, a mod that changed a
  value).
- **The colony summary.** Each save's colony summary reads 16 entries of every day and keeps
  only numbers. Its calls read the arrays into four scratch entries, reused in turn, instead of
  making 300,000 objects a save.
- **Saving.** `fast-serialization`'s writer for the history writes a packed day from its arrays:
  the same bytes, and the same templates asked for in the same order. A save that goes
  through the game's own writer (`fast-serialization` off, or a mod patching what it stands in
  for) gets every day's list back for that save.

It is off for the session, with one line in `Player.log` (`compact-report-entries: off for this
session: ...`), when:

- a loaded mod reads or writes `DailyReport.reportEntries` itself, takes it as a Harmony
  parameter (`___reportEntries`) or names it in a string (reflection). Mods that read days
  through `GetEntry`, `FindReport`, `YesterdaysReport` and the like keep it on, and so do mods
  that read an entry's `contextEntries`: every entry given out is a whole object;
- another mod patches `DailyReport.GetEntry`, `ReportManager.FindReport` or the colony
  summary's constructor (anything but a postfix);
- the game reads `reportEntries` anywhere else, or its types have other fields.

Of the 18 Workshop mods whose code names the report types, three turn it off: ONI Multiplayer
(3807965885, which mirrors past reports for other players), ONI MCP Server (3807166922, its
colony report tool) and RemoveDailyReports (1870873514). Fast Track, Fast Save (which trims old
days), Vision Not Included, Achievement Tracker, Food Tooltip, Research Requirements, MoreTek and
the others read days through the game's methods, or ship copies of the game's types they never
use on the game's objects.

With `ONI_TWEAK_VERIFY=1` each packed day keeps its original list. Every entry given out, every
day made whole and every colony summary read is compared with it (`compact-report-entries:
verify: N reads compared, 0 mismatches`), and each save writes the history the game's way over
the original lists, whose bytes must be those of the arrays
(`fast-serialization: verify: the report history identical`).
`tests/e2e/compact-report-entries.yaml` compares the history's bytes, every past entry, the
reports screen paged back eight days, a save and its reload with the original's.
