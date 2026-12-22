# No mod safe mode

When a start crashes or is closed while it loads its mods, the game's next start enters mod
safe mode: no mod loads but translations, until the player restarts.

**`no-mod-safe-mode`** turns that off through the game's own switch for it, the player prefs'
`DisableAutoModSafeMode`: while the game reads its mod list at start-up, that switch reads as
on. The player's prefs file is not written, and turning the tweak off brings safe mode back.

Off by default (the original enters safe mode), and left out of `exact`. Player.log has
`[engine] no-mod-safe-mode: the game's DisableAutoModSafeMode switch reads on` at each start.
