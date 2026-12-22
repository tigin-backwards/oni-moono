# Mods kept on after a crash

**`keep-mods-after-crash`** stops the game from turning mods off by itself:

- **After a crash.** The crash window still lists the mods and marks the ones to blame
  ([`fix-crash-blame`](fix-crash-blame.md)), but leaves them on. Its switches still turn a mod
  off or on when clicked.
- **After a failed load.** A mod whose content fails to load at start-up stays on. The game
  still logs `Failed to load mod NAME...disabling` and still shows its dialog naming the mod,
  but counts no crash for it in `mods.json` and saves nothing.

Off by default (the original turns mods off), and left out of `exact`. Each mod it leaves on is a
line in Player.log: `[engine] keep-mods-after-crash: NAME: left on after the crash ...`.

Test: [`crash-blame.yaml`](../../tests/e2e/crash-blame.yaml).
