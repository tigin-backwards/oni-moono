# Table rows as they are built

`fast-table-rows` (Graphics & overlays, exact, on by default) takes two searches out of the
frame in which a table screen builds its rows, the first time it is opened.

**The first search.** Every cell's load action asks the table which row and which column its
widget belongs to (`TableScreen.GetWidgetRow`, `GetWidgetColumn`). The table remembers each
answer, but finds it the first time by going through its rows, or its columns, in order and
searching each one's widgets for this one. For R rows of C columns that compares widgets about
R²C² / 2 times for the rows and R²C² / 4 for the columns. Consumables has some 80 columns.

With the tweak, before a row's cells are loaded (`TableRow.RefreshColumns`), each of its widgets
is entered in the table's two dictionaries with the row and the column it was made for, so the
game's lookups find every answer at once. The answers are the game's: the first row of the
table's list that holds the widget and the first of its columns that does.

**The second search.** Each of Consumables' food cells also ends its load action with
`ConsumablesTableScreen.refresh_scrollers`, which counts the discovered foods and then shows or
hides the scroll bar and border of every row of the table: every row, for each cell of every row.
Nothing a load action does changes what it reads or writes, so with the tweak it runs for the
first cell of each row a table loads and is skipped for that row's other cells (unless the table
has more rows by then). Outside a row's load it runs every time.

With `ONI_TWEAK_VERIFY=1` each entry is also found the game's way and must be the same, and each
`refresh_scrollers` call that would be skipped runs after all and must leave every row's scroll
bar, border and scroller as they were. The tweak stands down when another mod patches
`GetWidgetRow`, `GetWidgetColumn`, either `ContainsWidget` or `refresh_scrollers`. Measurements are
in [PERFORMANCE.md](../PERFORMANCE.md#opening-a-table-screen).
