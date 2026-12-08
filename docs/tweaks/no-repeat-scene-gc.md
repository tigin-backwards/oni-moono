# The collection at a scene change

When the game changes scene (Save and Quit to the main menu, loading another colony),
`App.LateUpdate` runs `Resources.UnloadUnusedAssets(); GC.Collect();` before
`SceneManager.LoadScene`. Unity's `UnloadUnusedAssets` runs no managed collection, so the
game's `GC.Collect` is the only one there.

Ours finds the unused assets by collecting: `AssetUnloader.UnloadUnused` runs `GC.Collect`,
`GC.WaitForPendingFinalizers` and `GC.Collect` again, then unloads what the collector reclaimed.
The game's `GC.Collect` right after it is a third full blocking collection of the same heap,
with nothing changed in between. On a large colony the two before it took 5.2 s (a 6 GB heap),
so the third adds about half that again. Long enough, all together, for Windows to call the
window hung (#192).

`no-repeat-scene-gc` is always on, whatever tweaks are chosen, and has no row in Moono Tweaks.
It skips the game's `GC.Collect` there when a full collection completed during
`UnloadUnusedAssets` (the gen2 collection count moved over the call). The game's collection
runs as before when:

- `UnloadUnusedAssets` ran none (a mod's prefix that skips it).
- Another owner patches `App.LateUpdate` or `UnloadUnusedAssets` (it may put work between the
  two or rely on the collection; `ForeignPatches.Find`).

The engine's two collections are unchanged, so assets kept alive only by a finalizer still
unload as before. The log says `no-repeat-scene-gc: skipped the scene change's GC.Collect` at
each scene change it shortens. `SceneChangeGc.Skipped` and `Collected` count them for tests.
