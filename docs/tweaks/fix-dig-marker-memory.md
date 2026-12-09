# The dig marker memory fix (retired)

`fix-dig-marker-memory` destroyed the copy of its material a dig order's marker left behind each
time the game checked the cell again. While an order waited under sand, mud or anything else
that can fall, `Diggable.OnSolidChanged` ran every 2 game seconds, set the marker's shared
material and read `childRenderer.material` to color it, which copied the material and left the
old copy to no one: a late colony gained about 48,000 materials a minute of play, in the
original game as in Moono. The tweak also destroyed a marker's last copy when it was dug or
canceled.

It was retired with U60 766861. That build's `Diggable.SetDisplayMaterial(UnityEngine.Material)`
sets the shared material only when the hardness changes, and destroys the copy it replaces, so a
waiting order keeps its one copy. On `tests/e2e/dig-marker-materials.yaml` (eight orders under
sand, 60 game seconds), the original on 766087 added 576 materials; on 766861 the original and
Moono without the tweak add none. The game still does not destroy a marker's last copy when it
goes, which leaves one material per dig order.

A launch option naming the tweak is ignored with a line on stderr; a settings file's entry is
kept and ignored.
