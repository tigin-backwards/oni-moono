# The Load screen

Each refresh of the Load screen (opening it, Load more, a conversion between cloud and local)
lists every save twice and reads each one's header four times.

**`fast-load-screen`:**

- **Headers.** A refresh reads each header once. A later read of the same file in the refresh,
  while its listed time is the same, gets a copy of the first. Headers are read ahead on 8
  threads, and still parsed and logged in the game's order. The colonies, their order and the
  log are the game's, and a read that fails is read and logged again as the game would.
- **Previews.** While the screen is shown, a preview whose file has the same bytes as one
  already made gets the same pixels without being decoded or, on U60, drawn and read back from
  the GPU again. Each preview is still read from its file and is a new texture of the game's.
- **Verify.** With `ONI_TWEAK_VERIFY=1` each header and preview kept is checked against the
  game's own read ([measurements](../research/load-screen-many-saves.md#results-2026-11-03)).
