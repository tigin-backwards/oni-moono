# The loading screen

A save loads inside one engine frame (the scene, the save read, every object made and spawned), so
the game shows no new picture for up to half a minute
([measurements](../research/save-load-and-loading-screen.md)). With `loading-animation` the
presenter thread shows the loading screen again 30 times a second with a thin bar under it, in the
start-up splash's place and colours, until the colony's first frame, on Vulkan and on OpenGL;
nothing is drawn over a game frame. A loading overlay that no scene load follows within 250 ms gets a pulse instead.

The bar:

- **Phases:** the scene switch, the save read, its decompression, the world set up, the objects
  loaded (`SaveManager.Load`), what follows, and the Start pass that spawns every object.
- **What moves it within a phase** is the engine's or .NET's: the zlib stream's position in the
  compressed bytes (with `fast-save-compression`), the reader's position in the decompressed
  body, the engine's Start queue counted.
- **The game's methods** (`SaveLoader.DecompressContents`, `SaveManager.Load`) only mark where a
  phase starts, with prefixes and postfixes that change nothing. When one is missing after a
  game update, or another mod transpiles `SaveManager.Load`, that phase moves by time instead,
  and the load is not affected.
- **Shares.** Each phase takes the share of the bar it took the last time the same save (by path
  and size) was loaded, kept in `oni-moono/load-times.json` (32 saves at most). A save never
  loaded uses a mid-game colony's.
- **Without a count,** the bar moves about 80% of the way through a phase by the phase's
  expected time and creeps on after. It never goes back.

A kanim the loading screen plays (Pip Licks Butt's Pip) keeps playing. When the load starts, the
overlay is drawn once for each frame of the kanim's anim into a separate texture, with only the
frame number in the kanim batch's data changed and put back. The presenter plays them on at
the anim's rate. That costs 3 to 11 ms (at most 50 ms; past that it is not replayed). With
`ONI_TWEAK_VERIFY=1` the first frame replayed is compared with the frame the screen shows, pixel
by pixel, and the log says how many differ.
