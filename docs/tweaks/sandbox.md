# The sandbox

`sandbox` (Moono Tweaks' "Run in a sandbox (AppContainer)", General; `--sandbox on|off`) runs
the game in a Windows LPAC AppContainer, so mods can't start programs, use the internet directly,
persist, or read the player's files. Windows only, off by default, from the next start. It is an
option, not a `--game-tweak`: it changes nothing in the game's code.

Turning it on in the screen takes effect at the next start. Turning it off is a request: the
screen runs in the game, where a mod can write its settings file too, so the launcher asks the
player at the next start, outside the sandbox, before it turns the sandbox off.

What it stops, what still gets through (Steam among them), what doesn't work in it, the policy
file, the block log and how it is built: [SANDBOX.md](../SANDBOX.md).
