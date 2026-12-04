# The sandbox

`sandbox` (Moono Tweaks' "Run in a sandbox (AppContainer)" on Windows, "Run in a sandbox
(Seatbelt)" on macOS, "Run in a sandbox (Landlock)" on Linux, General;
`--sandbox off|relaxed|standard|strict`) runs the game in a Windows LPAC AppContainer, a macOS
Seatbelt profile ([SANDBOX-MACOS.md](../SANDBOX-MACOS.md)), or on Linux under Landlock and seccomp
([SANDBOX-LINUX.md](../SANDBOX-LINUX.md)),
so mods can't start programs, persist, or read the player's files. Off by default, from the next
start. It is an option, not a `--game-tweak`: it changes nothing in the game's code. On Linux it is
in testing: the row isn't shown there yet, and the policy file and `--sandbox` reach it.

The levels differ in the internet: Relaxed lets the game reach it directly; Standard lets it reach
the game's sites, common mod sites and the policy file's, through the launcher; Strict leaves out
the mod sites.

Choosing a tighter level in the screen takes effect at the next start. A looser one is a request:
the screen runs in the game, where a mod can write its settings file too, so the launcher asks the
player at the next start, outside the sandbox, before it loosens the sandbox.

The levels, what each stops, what still gets through (Steam among them), what doesn't work in it,
the policy file, the block log and how it is built: [SANDBOX.md](../SANDBOX.md); on Linux,
[SANDBOX-LINUX.md](../SANDBOX-LINUX.md).
