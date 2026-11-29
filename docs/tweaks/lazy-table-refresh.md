# Table rows in sight

`lazy-table-refresh` (Graphics & overlays) changes when a table screen's rows are brought up to
date. It is on by default but left out of `exact`, as it changes when the game's code runs.

**The once-a-second update.** Once a second the render 1000 ms bucket marks every column of the
table screens dirty (`TableColumn.Render1000ms`), and the open table's next `ScreenUpdate` runs
each column's load action on the widget of every row. On a colony of 200 Duplicants that is
thousands of widgets in one frame, most of them scrolled out of sight. With the tweak:

- That frame updates the rows within the table's scroll view or within one view's height of it,
  in the game's order, and marks the others stale.
- Each frame, before the canvases are laid out and drawn (`Canvas.preWillRenderCanvases`), a
  stale row that has come that close (scrolled, the view resized, the rows laid out again)
  brings every stale row up to date, with the load actions each missed, in the same order. A
  row's texts changing lays the whole table out again, so catching rows up one or two a frame
  while a list scrolls would lay it out every frame.
- While the list is being scrolled (it moved within the last 1.5 seconds) the update is the
  game's, of every row, as that lays the table out once a second and no more.
- Sorting the rows first brings every stale row up to date.

**Opening a table.** The same goes for the frame in which a table goes through its rows
(`TableScreen.RefreshRows`: each time it is opened, and when a Duplicant is added or removed).
The game then runs every load action of every row it already has, 17,000 of them for
Consumables on a colony of 200 Duplicants. With the tweak:

- A row the table already had runs them only when it is near sight, before the rows are sorted
  and laid out or, when that brought it near, right after.
- The others are marked stale for every column and caught up as above.
- A row made in that frame is loaded as the game loads it, and a table opened for the first
  time is the game's throughout.

**What differs.** A row scrolled into view shows values read as it comes into view, at most a
second newer than the game would show. A mod reading the text of widgets out of sight would
read older values. Every row and object stays as the game made it.

**Verify.** With `ONI_TWEAK_VERIFY=1` each update also runs the game's, of every row, and the
widgets of the rows in sight must read the same after both (texts, sprites, colours, toggles'
states, active objects). No stale row may lie in the view in any frame.

**Other mods.** The tweak stands down when another mod patches the table's `ScreenUpdate`,
`SortRows` or `RefreshRows`, a row's `RefreshColumns`, or the columns' `Render1000ms`,
`MarkDirty` or `MarkClean`.

Measured on Windows (Vulkan, speed 3, exact tweaks with and without it, two launches each,
2026-11-13), the once-a-second update's cost over the two frames around it, and the mean frame,
off → on:

| Table | 200 Duplicants: update | Still | Scrolling | 50 Duplicants: update | Still | Scrolling |
|---|---|---|---|---|---|---|
| Consumables | 22.0 → 1.7 ms | 40.5 → 37.1 ms | 81.8 → 75.0 ms | 8.4 → 5.9 ms | 18.6 → 16.7 ms | 30.8 → 26.2 ms |
| Vitals | 20.3 → 15.1 ms | 18.9 → 15.0 ms | 32.1 → 22.2 ms | 6.6 → 4.0 ms | 11.6 → 12.2 ms | 14.6 → 14.2 ms |
| Priorities | 3.2 → 1.6 ms | 35.5 → 33.7 ms | 49.3 → 46.0 ms | 0.9 → 2.0 ms | 13.3 → 14.3 ms | 17.5 → 17.8 ms |

The other figures moved within the launches' spread (about 2 ms on this machine that day); the
Schedule screen, which is not a table of this kind, ran the same with and without it.
