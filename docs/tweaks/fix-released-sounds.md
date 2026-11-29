# The released sounds fix (retired)

`fix-released-sounds` cleared the handles of FMOD event instances the game had released but went
on calling (issues #78, #72, #73 and #58). It was retired with U60 764961, which ships the fix
sent to Klei. A launch option naming it, or `fmod-stale-handles` before it, is ignored with a
line on stderr; a settings file's entry is kept and ignored.
