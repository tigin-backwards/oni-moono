# Mod Safe Mode

When a start crashes or is closed while it loads its mods, the game's next start enters mod
safe mode: no mod loads but translations, until the player restarts.

**Mod Safe Mode** is on by default, as in the original. Off (`"modSafeMode": false` in the
settings file), the mods load on that start too, through the game's own switch for it, the
player prefs' `DisableAutoModSafeMode`: while the game reads its mod list at start-up, that
switch reads as on. The player's prefs file is not written, and turning the row on brings safe
mode back. Nothing is patched while it is on.

Player.log has `[engine] mod-safe-mode: off, the game's DisableAutoModSafeMode switch reads on`
at each start with it off. In v2026.12.23.01 this was the tweak `no-mod-safe-mode`; a settings
file that turned that on has Mod Safe Mode off.
