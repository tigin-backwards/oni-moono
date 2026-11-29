# The table scroll fix

`fix-table-scroll` keeps a table screen's columns where they were scrolled. It is on by default,
in the Bug fixes group and left out of `exact`.

Each row of a table screen (Consumables, Vitals, Priorities and the like) scrolls its columns
in a ScrollRect of its own, and the game keeps them in step: a row whose scroll position changed
sends it to `TableScreen.SetScrollersDirty`, which moves every row there. The row's scroller
object also holds the layout group that places the row's columns, so whenever the table's rows
are laid out again, the default ("New Duplicants") row's columns go back to their start. Its
ScrollRect reports position 0 at the next LateUpdate, and `SetScrollersDirty` moves every row to
the first columns. While the columns are scrolled sideways that happens every second or so: the
table jumps back for a frame, or stays back until the next notch of the wheel. Frame-by-frame
captures show it in the original on Direct3D 11 and Vulkan, and in Moono on Vulkan and OpenGL.

With the tweak, once a row's layout group has placed its columns, they go back to the table's
scroll position (the game's own target, as `PositionScrollers` sets it), so a layout pass no
longer scrolls a row and no row that was not scrolled moves the others. Scrolling with the wheel,
dragging a row or the header's scrollbar, and the table zeroing its columns as it opens are as
before. The tweak stands down, with a line in `Player.log`, when another mod patches
`TableScreen.SetScrollersDirty`, `TableScreen.PositionScrollers` or the layout groups' placing.
`tests/e2e/fix-table-scroll.yaml` scrolls Consumables' columns with the wheel while the game runs
and checks that they never move back.
