# Moono

English | [简体中文](README.zh-CN.md) | [한국어](README.ko.md) | [Русский](README.ru.md) | [Deutsch](README.de.md) | [Português (Brasil)](README.pt-BR.md) | [日本語](README.ja.md) | [Français](README.fr.md) | [Español](README.es.md) | [Tiếng Việt](README.vi.md)

An unofficial, super fast, super sussy replacement for the Unity layer of Oxygen Not Included,
artisanally crafted by Claude. On a late-game colony the game runs at up to 13× the original's
frame rate ([Performance](#performance)).

<p align="center"><img src="docs/images/moo-comet.webp" alt="A Gassy Moo falling as a comet" height="240"></p>

I did this mostly for fun, to see how far Oxygen Not Included's performance can go on a modern
.NET runtime (CoreCLR).

Moono runs Klei's original DLLs, patched at load where Mono and .NET
[differ](docs/ARCHITECTURE.md). Everything they need from Unity is reimplemented here.

Beyond performance, Moono adds platform features that the original doesn't have: an optional
security sandbox that limits which files, programs and websites mods can reach, a custom
launcher, and an integrated mod manager.

## Setup

You need your own copy of the game on Steam, on Windows, Linux, or macOS on Apple Silicon
(macOS 15 or later; Intel Macs are not supported). Only Steam copies are supported
directly. Copies from elsewhere, such as the Epic Games Store or WeGame (China), may work when
you start Moono with `--game "<game folder>"` ([details](docs/INSTALL-MODES.md#direct-launch---game)), but they aren't tested.

Moono replaces the engine instead of patching the game, so it can't ship as an ordinary Harmony
mod. The Workshop item or a setup script hooks it into the game's Steam launch options, and you still start the game
from Steam as usual.

### From the Steam Workshop (Option A)

Subscribe to [Moono on the Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3837112063)
and start the game from Steam. Click **Install & copy launch option** when Moono asks, paste the
line into Oxygen Not Included's **Launch Options** in Steam, then quit and press Play. Moono then
updates itself with the Workshop item.

### From GitHub Releases (Option B)

1. Download the latest release from the
   [releases page](https://github.com/tigin-backwards/oni-moono/releases/latest):
   `oni-moono-…-windows-x64.zip`, `oni-moono-…-linux-x64.zip`, or
   `oni-moono-…-osx-arm64.zip`, and extract it anywhere.
   Or clone this repository and run `build.cmd` (Windows) or `./build.sh` (Linux, macOS),
   which builds the player and then runs the setup. Releases are for the game's current update,
   U60; for U59, use [2026.11.19.03](https://github.com/tigin-backwards/oni-moono/releases/tag/v2026.11.19.03).
2. Run the setup script in the extracted `oni-moono` folder:
   - Windows: double-click `setup.cmd` (it runs `setup.ps1` and keeps the window open)
   - Linux: `./setup.sh`
   - macOS: `bash setup.sh` in Terminal

   It finds your Oxygen Not Included install through Steam, prints one line for the game's
   launch options, and puts it on your clipboard where it can.
3. In Steam, right-click Oxygen Not Included → Properties → Launch Options, and paste that line.
   Then press Play in Steam as usual.

   ![Steam's Properties dialog with the Launch Options box](docs/images/steam-launch-options.png)

   - **Updating:** get the new version and run the setup again. The launch options and your
     tweak choices stay the same.
   - **Going back:** clear the launch options to return to the original game.

**Or skip the setup (Windows and Linux).** Start Moono straight from the extracted `oni-moono`
folder:
- Windows: double-click `player\OniMoono.exe`
- Linux: double-click `oni-moono.desktop`

It finds your game through Steam, and starts Steam if it isn't running. You can make a shortcut
to it. The one thing you give up is Steam's overlay (Shift+Tab), because Steam only adds it to
games it starts itself. To update, press **Update** on the update badge in the game's main menu,
or extract the new version in place of the old folder; Steam's Play button keeps starting the
original game.

Either way, choose the optional tweaks (below) in the game, in **Moono Tweaks** on the main
menu, under Mods.

On Linux, Steam installed as a Flatpak or a snap runs games in a sandbox that can't see most of
your home folder. The setup notices and installs the player inside the sandbox's folder. Snap is
tested, Flatpak isn't yet.

On a Mac, the setup also removes the download's quarantine from the extracted folder, so macOS
lets the player start ([details](docs/INSTALL-MODES.md#macos)).

You'll need a Vulkan 1.3 graphics driver, or OpenGL 4.5 as the fallback (on a Mac, Moono uses
Metal). The game uses your normal Steam account, DLCs, saves,
settings and mods.

### Linux: manual setup for Flatpak or snap Steam

`setup.sh` already installs the player inside a Flatpak or snap Steam's sandbox. Follow these
steps instead if you'd rather not run a script outside the sandbox. They don't cover building the
player from scratch. For the build steps, see the build scripts or
[docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

<details>
<summary>Show the steps</summary>

The example paths match those used by `setup.sh`, with `~/Downloads/oni-moono/` as the location
of the downloaded and extracted files. You can choose different paths, but update them
consistently in the commands and Steam launch options below.

1. **Locate the game folder.** It must contain `OxygenNotIncluded` and
   `OxygenNotIncluded_Data/Managed`. Common Steam library locations include:

   - Default Steam: `~/.steam/steam/steamapps/common/OxygenNotIncluded` or
     `~/.local/share/Steam/steamapps/common/OxygenNotIncluded`
   - Snap Steam: `~/snap/steam/common/.local/share/Steam/steamapps/common/OxygenNotIncluded`
   - Flatpak Steam:
     `~/.var/app/com.valvesoftware.Steam/.local/share/Steam/steamapps/common/OxygenNotIncluded`

   If the game is in another Steam library, use that library's `steamapps/common/OxygenNotIncluded`
   folder instead. Confirm that `OxygenNotIncluded` is the Linux executable; a Windows installation
   via compatibility tools (Proton) will not work.

2. **Place the player where Steam can access it.** In the downloaded archive, the `player` folder
   should contain the `OniMoono` executable and its accompanying files.

   (The `rm -rf` commands in the following examples remove a previous `player` folder, in case you
   are updating. Check the path before running them, or use your file manager instead.)

   For a regular Steam installation, you can leave the `player` folder where you extracted the
   archive (`setup.sh` does so), or copy it somewhere convenient:

   ```bash
   # Default Steam
   mkdir -p "$HOME/.local/bin/oni-moono"
   rm -rf "$HOME/.local/bin/oni-moono/player"
   cp -rp "$HOME/Downloads/oni-moono/player" "$HOME/.local/bin/oni-moono/player"
   ```

   Snap and Flatpak Steam run in sandboxes and may not be able to access files elsewhere in your
   home folder. Copy the player into Steam's sandbox-visible location:

   ```bash
   # Snap Steam
   mkdir -p "$HOME/snap/steam/common/oni-moono"
   rm -rf "$HOME/snap/steam/common/oni-moono/player"
   cp -rp "$HOME/Downloads/oni-moono/player" "$HOME/snap/steam/common/oni-moono/player"
   ```

   ```bash
   # Flatpak Steam
   mkdir -p "$HOME/.var/app/com.valvesoftware.Steam/data/oni-moono"
   rm -rf "$HOME/.var/app/com.valvesoftware.Steam/data/oni-moono/player"
   cp -rp "$HOME/Downloads/oni-moono/player" \
     "$HOME/.var/app/com.valvesoftware.Steam/data/oni-moono/player"
   ```

3. **Check the executable bit.** The player binary `OniMoono` must be executable. Set it if needed,
   using the path where you placed the player:

   ```bash
   chmod +x "$HOME/.local/bin/oni-moono/player/OniMoono"
   ```

   For Snap or Flatpak, use the corresponding paths above. Check that the file exists and is
   executable with `ls -l`.

4. **Set Steam's launch options.** In Steam, right-click Oxygen Not Included → Properties → Launch
   Options. Enter one line, replacing the example path with the full path to your player:

   ```text
   "/home/your-username/.local/bin/oni-moono/player/OniMoono" -- %command%
   ```

   For Snap, the executable path is typically:

   ```text
   "/home/your-username/snap/steam/common/oni-moono/player/OniMoono" -- %command%
   ```

   For Flatpak, it is typically:

   ```text
   "/home/your-username/.var/app/com.valvesoftware.Steam/data/oni-moono/player/OniMoono" -- %command%
   ```

   Replace `/home/your-username` with your actual home folder path. Do not use a literal `~` or
   `$HOME` in the launch options. Keep the quotes around the executable path, especially if it
   contains spaces.

Press Play in Steam. If the game does not start, check that the launch options path matches the
player's actual location, `OniMoono` has its execute bit set, and the game folder contains the
Linux build. If that doesn't help, launch Steam from a terminal and watch the output for a hint
after clicking Play.

For updates, press **Update** on the update badge in the game's main menu, or download the new
release archive and repeat the steps, replacing the `player` folder.

To remove Moono and return to the original game, remove the `player` folder from where you put
it, and clear the launch options in Steam.

</details>

## Performance

Moono runs the same game code 3–4.5× faster before any tweaks, and up to 13× faster with them.
Three things do it:

- **An engine built around how ONI uses it.** The game makes over a million small engine calls
  every frame: looking up an object's position, its components, or whether it still exists.
  Moono answers these calls about 15× faster than Unity.
- **CoreCLR instead of the very garbage Mono runtime that Unity ships.** Memory handling and the
  built-in libraries take about a fifth of the time.
- **50+ tweaks** that replace slow parts of the game's code. Most give exactly the same
  results; a few differ in ways you won't see.

On a late-game Spaced Out colony with every DLC (cycle 17,000+), on Windows, on the same machine, back to back, with every Moono tweak on:

| | Original | Moono | |
|---|---|---|---|
| Frame rate at speed&nbsp;3 | about 11&nbsp;fps | about 144&nbsp;fps | about 13× |
| Loading the save | 2&nbsp;min&nbsp;22&nbsp;s | about 25&nbsp;s | about 5.5× faster |
| Autosave freeze | about 26&nbsp;s | about 2.2&nbsp;s | about 12× shorter |
| Starting the game, to the main menu (every DLC, second launch) | about 17.4&nbsp;s | about 10.3&nbsp;s | about 1.7× faster |

How much faster it runs depends on your hardware. Moono removes the runtime's overhead, so the
faster your CPU, the more of the gain you see. On slower machines, you'll get bottlenecked by other
things sooner: running out of memory, or the game's C++ simulation itself, which Moono doesn't
speed up (particularly on very large custom maps).

Garbage-collection hitches are mostly gone: collections now run in the background, spread
across every core, and their pauses are about a quarter as long.

The late-game colony at speed 3: about 11 fps in the original, about 136 in Moono.

https://github.com/user-attachments/assets/5775cbda-42b6-49cb-b178-669fdbeb9f0a

Starting the game to the main menu, every DLC, second launch: 17.5 s in the original, 9.8 s in
Moono.

https://github.com/user-attachments/assets/e5293dda-2aa1-4dd9-9ef8-eeaa8808e7dd

An autosave on the late-game colony: the original freezes for about 25 s, Moono for about 2.1 s.

https://github.com/user-attachments/assets/99767c1f-8600-467c-94c3-f92398aa833d

The temperature overlay on the late-game colony, panning: about 7 fps in the original, about 57 in Moono.

https://github.com/user-attachments/assets/02076cf7-15ec-406a-889d-254ceb7a3e61

A mid-game colony at speed 3: about 28 fps in the original, about 126 in Moono.

https://github.com/user-attachments/assets/f73ebf1a-8440-4579-ab2a-0b2eaa2a6853

For a more detailed breakdown, see [docs/PERFORMANCE.md](docs/PERFORMANCE.md).

### Tweaks

Moono also speeds up some of the game's code. Most tweaks don't change gameplay and are on by
default; five do, and are off. Toggle them in **Moono Tweaks** on the main menu. Full list:
[docs/TWEAKS.md](docs/TWEAKS.md).

![The main menu with the Moono Tweaks button under Mods](docs/images/main-menu.webp)

<p align="center"><img src="docs/images/moono-tweaks.webp" alt="The Moono Tweaks screen, a list of tweaks with checkboxes"></p>

## Launcher

Moono has an optional launcher, a window that opens before the game. In it you can:

- start the game, continue your last colony or load another save
- turn mods on and off, change their settings and see which ones have updates
- choose when mods update: in the game as usual, before it starts, or by hand
- add mods from the Workshop or GitHub, and roll a mod back to an earlier version the launcher
  kept
- read [onimaxxing](https://onimaxxing.com)'s security analysis of a Workshop mod
- change graphics settings and tweaks

It's off by default. To turn it on, open **Moono Tweaks** on the main menu and switch on **Use
the Moono launcher** under System. More in [docs/LAUNCHER.md](docs/LAUNCHER.md).

![The launcher's Play page: the last colony with Play, Continue and Load, two mod updates and a refused website](docs/images/launcher-play.webp)

![The launcher's Mods page: a list of mods with their updates, and the selected mod's details and security analysis](docs/images/launcher-mods.webp)

![The launcher's Simulation page: tweaks with a switch each, what they do and what they gain](docs/images/launcher-tweaks.webp)

## Security sandbox

Mods in Oxygen Not Included are inherently unsafe, as they can do anything on your computer
that the game can. This means a malicious mod can download and execute code from a remote host
and do all sorts of naughty things, like exfiltrate login tokens to impersonate you or encrypt
your personal files (ransomware). A mod with security flaws could also expose your system to
strangers online.

The optional security sandbox prevents the game from starting additional programs and accessing
files outside the game's folders, and restricts its access to the internet. Its level sets
which websites the game can reach:

- **Relaxed**: any website
- **Standard**: the game's sites, sites that mods commonly use, and the ones you allow
- **Strict**: the game's sites and the ones you allow

The launcher's Sandbox page lists what was refused in the last week, by mod, with a button to
allow it.

![The launcher's Sandbox page: the four levels, what was refused recently, and the allowed URLs and folders](docs/images/launcher-sandbox.webp)

## Save compatibility

Saves from the original game should load, and saves made here should still load in the
original game (including ones written with the `fast-save-compression` tweak).

Saves come out about 14% larger: the `fast-save-compression` tweak compresses them faster but a
little less tightly, which takes seconds off every save.

## Mod compatibility

Most mods should work, since the game's code and its Harmony load as shipped. See
[docs/MOD_COMPATIBILITY.md](docs/MOD_COMPATIBILITY.md) for what has been tested. If a mod breaks,
[file an issue](#issues) with your log.

## Could Klei do this?

Possibly. In the age of agents the initial prototype took about 5 days, so it isn't the
insurmountable task it might once have looked like.

However, some of the wins come from CoreCLR itself, which Unity 7's CoreCLR move should bring to
the original game too, eventually (it's been in Soon™ territory for years).

This also rebuilds only what the game needs to run. Everything that Klei's development workflow
needs from Unity would be lost:
- the editor
- Unity's shader tooling
- the asset bundle build pipeline
- profiling and debugging tools
- the general, accumulated knowledge of how Unity behaves

The optional tweaks are a different story. They are potential optimizations that probably also
apply to the original game. I haven't measured them there, though, and their gains could differ
on Mono. The engine-side wins are probably not possible to port to the original game, as it
would require building Unity from source.

## Contributing

Feel free to slop. See [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

## Issues

[File an issue](https://github.com/tigin-backwards/oni-moono/issues), and please attach your log and the save you were playing.

The log is `Player.log` in:
- Windows: `%USERPROFILE%\AppData\LocalLow\Klei\Oxygen Not Included\`
- Linux: `~/.config/unity3d/Klei/Oxygen Not Included/`
- macOS: `~/Library/Logs/Klei/Oxygen Not Included/`

Saves are `.sav` files in a folder named after the colony, under:
- Windows: `Documents\Klei\OxygenNotIncluded\cloud_save_files\<your Steam ID>\` (or
  `save_files\` for saves kept off Steam Cloud)
- Linux: `~/.config/unity3d/Klei/Oxygen Not Included/cloud_save_files/<your Steam ID>/` (or
  `save_files/`)
- macOS: `~/Library/Application Support/unity.Klei.Oxygen Not Included/cloud_save_files/<your Steam ID>/`
  (or `save_files/`)

With Steam installed as a snap on Linux, both folders are under `~/snap/steam/common/` instead
of `~`. With Flatpak Steam, `~/.config/` becomes `~/.var/app/com.valvesoftware.Steam/config/`.

## License

All rights reserved.

Built on [BRUTAL](https://github.com/ahwootech/BRUTAL), Copyright (c) 2024 Ahwoo Limited.
Oxygen Not Included is © Klei Entertainment. Moono is unofficial, and not affiliated with or
endorsed by Klei Entertainment, Unity Technologies, or the Mono project.

Moono is written without Unity's source code: no Unity C# reference source, decompiled Unity
assemblies or disassembled engine binaries are used. Unity's UI packages (uGUI, TextMeshPro,
Timeline) are reimplemented clean-room: their behavior is measured from the outside, written up
as specs in [docs/cleanroom](docs/cleanroom), and implemented from those specs. Code from
open-source projects (Mono, Mesa, SGI's GLU) is used under their licenses; see
[NOTICE.txt](NOTICE.txt) and [docs/LICENSING.md](docs/LICENSING.md).

## Unsigned releases

The releases are not signed, so to Windows every new one is an unknown program from the
internet. Extracting it or running setup may hold things up for a cloud antivirus scan, or show
"Windows protected your PC" (click More info → Run anyway). That's okay and expected for sussy
software like this. To skip most of it, right-click the downloaded zip → Properties → tick
Unblock before extracting.
