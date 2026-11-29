# Fetch checks by pile

Off by default, as it can change which of two identical items a Duplicant takes (it is left out
of `exact`).

**In the game.** Each time a Duplicant's brain updates (about 30 times a second in all), the
game rechecks every item that can be fetched: whether this Duplicant may pick it up, the path
cost of its cell, then a sort that keeps the best item of each kind and priority. A late-game
colony can hold tens of thousands of such items in a few thousand piles (one tested colony:
33,600 items in 3,600 cells), so most of that work repeats the same answer for every item in a
pile.

**With `fetch-by-cell`** a pile is the items of one kind, tags and priority in one cell:

- Each pile keeps its best item by the order the game uses within a cell (food quality, then
  freshness), updated as items are added, removed, moved, stored, retagged, reserved or spoil.
- An update checks that best item as the game would, finds each pile's path cost once, keeps
  the cheapest pile of each kind and priority, and writes the result in the game's order.
- Items whose answer can differ from one Duplicant to the next (reserved ones, those in conveyor
  loaders and receptacles) are checked one by one.
- A pile whose best item fails its check falls back to checking all of its items.
- A cell whose items take their work spots from different places (a bottle filler's stored
  water beside a loose bottle) is costed as the game costs it, through the first item there in
  the game's list that the Duplicant may pick up.

Piles on worlds the Duplicant can't reach are skipped. A pile at least a few cells inside a world
(by the largest work-spot offset any item has) on which the Duplicant's last path probe reached
no cell has no path for any item in it, so the game would drop it too.

**What differs.** The result is the game's except for ties. Where two items of one kind have the
same tags, priority, path cost, food quality and freshness, the game's sort picks either of them
and this may pick the other. The merged list the Duplicant's errands read keeps the same order.

**Other mods.** It stands down for the session, logged once (`fetch-by-cell: off (...)`), when
another mod patches the update or what it reads:

- Efficient Supply, CycleTrim and Fast Track's **Optimize Debris Collection** replace the
  update.
- Waste Not, Want Not and Delivery Temperature Limit change its order.
- No Manual Delivery, Forbid Items, Controlled Storage and others change who may pick up an
  item.

The world skip alone stands down while a mod changes path costs or probes (Teleport Suit,
GRAVNet, Fast Track's path cache). With Fast Track's **Reduce Debris Checks** the game's update
never runs, so neither does this.

With `ONI_VERIFY_FETCH_BY_CELL=1` (or `ONI_TWEAK_VERIFY=1`) the game's update runs and is used,
this one runs beside it, and Player.log reports every 30 s
(`fetch-by-cell: N updates; N group results, N ties, 0 differed; ...; N resyncs, 0 mismatches`)
with a line for each result that differs other than by a tie, for each item in a skipped cell
that had a path, and for each difference found when the mirror is checked against the game's
lists (every 5 s in this mode; in play only after a change it tracks came from another thread).
