# The sandbox on macOS

What the sandbox is for, its levels, the policy file, the network broker and the block log are the
same as on Windows ([SANDBOX.md](SANDBOX.md)). This page is what differs on a Mac: how the game is
put in the sandbox, what it may and may not do there, and what was measured.

**The macOS sandbox is off by default.** Turn it on with the
[Moono launcher](LAUNCHER.md)'s Sandbox page (Moono Tweaks shows "Run in a sandbox (Seatbelt)"
grayed out; Seatbelt is macOS's sandbox engine, named to tell the row apart from the game's own
Sandbox mode), the policy file
(`~/Library/Application Support/oni-moono/sandbox/policy.json`) or
`--sandbox off|relaxed|standard|strict`. The level is chosen only outside the game
([SANDBOX.md](SANDBOX.md), "Choosing the level"); a failed setup asks in an `osascript` dialog,
outside the sandbox, whether to start without it.

Steam runs outside the sandbox, in the launcher's broker, as on Windows: the game binds Moono's
stand-in and never loads Valve's `libsteam_api.dylib` or Steam's client (see [Steam](#steam)).

## How the game is sandboxed

macOS's own sandbox (Seatbelt) is applied by the game's process to itself with
`sandbox_init_with_parameters`: an SBPL profile with its paths as parameters, the call Chromium
uses for its helper processes. Once applied it can't be lifted, and it is kept across `exec` and
by every child. It is a private interface, but a stable one: `sandbox_init` has been in
`libSystem` since macOS 10.5, and `sandbox-exec` and the system's own daemons use the same
compiler.

### Why not the App Sandbox

The App Sandbox (the `com.apple.security.app-sandbox` entitlement and its temporary
exceptions) was checked first, on the rented Mac (macOS 27.2.1, SIP on), with Moono's kind of
signature:

| Check | Result |
|---|---|
| An ad-hoc signed app with `app-sandbox`, `network.client` and a home-relative temporary exception, started directly and through Launch Services | sandboxed (`sandbox_check` 1, HOME moved into `~/Library/Containers/<id>/Data`, a LaunchAgents write refused) |
| The same app rebuilt (a new cdhash, the same identifier) | sandboxed again, same container, no prompt |
| The same app quarantined | `spctl` rejects it ("rejected"); setup.sh removes the quarantine as for every Moono start |
| A file an App-Sandboxed process writes | quarantined: `com.apple.quarantine: 0086;…;w;` |

So the signature alone isn't what stops it: an ad-hoc signature carries the entitlement on any
Mac, with no Developer ID needed to be sandboxed. What stops it is the rest:

- **It quarantines what the game writes**, and Gatekeeper refuses quarantined ad-hoc code
  (`spctl` above, and [research/macos-metal.md](research/macos-metal.md) §6). The loader mod's
  install of a Moono update and the native libraries of mods are written by the game: under the
  App Sandbox they would need a Developer ID signature and notarization to run.
- **The entitlements are fixed per signature.** One profile for every level (Relaxed needs
  `network.client`, the others must not have it), none for the policy's folders (a sandboxed app
  gets a user's folder only through the open panel, inside the process the sandbox distrusts),
  and an unsandboxed copy of the executable for Off.
- **HOME moves into the container**, where neither the game's folder nor Steam's is.

`sandbox_init_with_parameters` has none of these: the launcher writes the profile for the level
and the policy at each start, the game's folders stay where they are, and nothing about the
signature changes.

### The launcher

`OniMoono` started with the sandbox on is the launcher (`SandboxLauncherMac`), outside the
sandbox, as on Windows. It decides the level, then:

1. Takes `running.lock` in the policy's folder: a second start while the game runs in the
   sandbox says so and ends.
2. Resolves the real paths (every link resolved: `/var` is `/private/var` to the sandbox) of the
   player, the game, the game's folder (`~/Library/Application Support/unity.Klei.Oxygen Not
   Included`, or `Klei/Oxygen Not Included` when that exists), its log folder
   (`~/Library/Logs/Klei/Oxygen Not Included`), a temporary folder of the game's own
   (`$TMPDIR/oni-moono-sandbox`), the Workshop's downloads, and the launcher's
   [Game data folder](LAUNCHER.md#the-game-data-folder) when another than the default is chosen
   (read from `~/Library/Application Support/oni-moono/data-folder.json`, which the game can't
   write; shared read and write as the game's folder is). The game's folder, its log folder and
   that data folder are refused when they are a link (a mod in an earlier start could have made one, and
   the profile would follow it). A link inside the game's folder that points out of it (a
   colony's `auto_save` moved to another drive) is followed: its final target is shared read and
   write, as a policy folder ([SANDBOX.md](SANDBOX.md), "Links in the game's
   folders"). The profile refuses the game a symbolic link of its own (`file-write-create` of a
   `SYMLINK` vnode), so each one followed is the player's. A refused file or folder in the game's
   folder is told by the launcher, which can start a dialog (the game can't run `osascript`).
3. Records the mods folder (the game's folder's `mods`) in `oni-moono/sandbox/mods-manifest.json`
   at the start and the end, keeps each run's changes for the questions that lower the level
   (`mods-pending.json`) and puts back Moono's loader copy, as on Windows
   ([SANDBOX.md](SANDBOX.md), "Mods written in the sandbox"). Programs there are also libraries,
   scripts, bundles' files and files marked executable.
4. Writes the profile (`MacProfile`), starts the Steam broker (see [Steam](#steam)), and serves
   its socket in a folder of its own (`$TMPDIR/oni-moono-broker-RANDOM/s`, mode 600 in a folder
   of mode 700).
5. Starts the same executable with the same arguments (`posix_spawn`, only standard input,
   output and error inherited), with the hand-over and the profile in its environment, its
   `TMPDIR` set to the game's temporary folder, and its responsibility disclaimed (see
   [Privacy permissions](#privacy-permissions-tcc)). The rest of the environment is an allowlist
   (`SandboxEnvironment.ForMac`): macOS's own (`HOME`, `PATH`, `LANG`, `LC_*`, ...), Moono's
   and the runtime's (`ONI_*`, `DOTNET_*`), Steam's for a game it starts (`Steam*`, `STEAM_*`),
   the graphics layers' and Metal's (`MTL_*`). The SSH agent's socket, `DYLD_*` and Steam's copy
   of it, `STEAM_DYLD_INSERT_LIBRARIES` (Steam's overlay and loader, which have no Steam to talk
   to in the sandbox), tokens and keys the shell holds, and Steam's account names stay out.
6. Waits. Every process of the game's executable under the one it started, but the crash
   watcher (the one that has had a child), must run in a sandbox (`sandbox_check`) within 20 s,
   else the launcher ends it. Only a sandboxed process of
   the game's executable, the one it started or its child, is answered on the socket
   (`LOCAL_PEERPID`). A restart, a hang after an unhandled exception and the end are handled as on
   Windows.

### The game's side

First thing in `Main`, before the log opens and long before any mod loads, the game
(`SandboxChild.EnterMac`):

1. drops the task exception ports it was started with, but the system's crash reporting
   (`EXC_RESOURCE`, `EXC_CORPSE_NOTIFY`): exception ports are inherited through every start, and
   a game started by Steam held a send right to a handler of Steam's chain (`EXC_BAD_ACCESS`,
   `EXC_BAD_INSTRUCTION`; measured, see [What was measured](#what-was-measured-and-what-wasnt)),
   a Mach port outside the sandbox that the profile never sees, as no lookup is made for it;
2. quarantines every file it writes from then on (`qtn_proc_apply_to_self`, flags `0x86`, what
   the App Sandbox applies), see [Launch Services](#launch-services);
3. applies the profile, and checks `sandbox_check` says it is in one.

If any of these fails, or the hand-over has no profile, the game ends with exit code 78 and says why.
It never runs outside the sandbox it was started for.

### The crash watcher

On macOS the crash watcher is the process the launcher starts: it starts the game and watches it
(`crash_mac.c`). It runs native code only, before any of the game's, so it stays outside the
sandbox, as the Windows launcher's watcher does.

The record the two share is the game's to write, so in the sandbox the watcher takes no path from
it. The launcher gives the watcher its own values in its environment (`ONI_MOONO_CRASH_TRUST_LOG`,
`_SAVES`, `_HIDE`: Player.log, the folder a save must be under, the folders to hide), which the
watcher takes out before it starts the game. In the sandbox the watcher appends to that
Player.log (not through a link at it), writes the dumps beside it, puts each line of the record
after `[engine] native crash: ` with control characters made spaces, and hands the crash window a
save only as a `.sav` under the game's folder by its real path. It never runs `createdump` (its
path is the game's to give): the dump is the game's own core. The crash window reads no file
through a link or with a second name (a hard link), so the zip can't take another of the user's
files.

## The profile

`src/OniMoono.Host/Sandbox/MacProfile.cs`. It starts from `(deny default)` and the system's base
(`system.sb`: the system's libraries and frameworks, the dynamic loader, the basic daemons;
`system-graphics`: the GPU), then allows:

| What | Why |
|---|---|
| read: the player, the game, the system's and the user's fonts, keyboard layouts, input methods, the global preferences | the executable, the runtime, Moono's and the game's files, text input |
| map as code: the player, the game, the game's folder | the libraries, mods' native libraries |
| read and write: the game's folder, its log folder, its own temporary folder, Metal's shader caches, AppKit's saved window state | saves, mods, settings, Player.log |
| sandbox extensions for Metal's shader caches (read and write) and the player (read) | Metal's compiler (`MTLCompilerService`, in a sandbox of the system's) writes the caches and reads the app bundle only through them; refused, no program compiled from source and the Metal device didn't start |
| read and map as code, never write: the launcher's library folder (`$TMPDIR/oni-moono-sandbox-libraries`) | MonoMod's helper (see [Launch Services](#launch-services)) |
| the names of the folders on the way to those (`path-ancestors`) | .NET walks them |
| the preferences of the game's domain (`unity.Klei.Oxygen Not Included`): read and write; a few of the system's: read | PlayerPrefs, input |
| Mach services: the window server, the Dock, Launch Services (not changes to its database), the pasteboard, text input, HID, Core Audio, Game Mode, game controllers, the Metal compiler, power assertions; not the font server (`com.apple.fonts`) | the window, input, the clipboard, sound, the GPU; text draws without fontd (CoreText reads the fonts' folders) |
| a file's existence (`file-test-existence`) in the home, `/Users` and `/Volumes`: only in the folders above | the path of a file by its volume and ID (`fsgetpath`) is checked as that, and passed everywhere: counting the IDs listed every file's name |
| IOKit: the Apple GPU's user clients (`AGXDeviceUserClient`, `AGXSharedUserClient`, `IOSurfaceRootUserClient`), HID parameters, power, audio | Metal, input, sound |
| the launcher's socket | the network broker, pages, folders, restarts, the block log |
| Relaxed only: outbound IP to anywhere but this machine (`localhost`), DNS, `com.apple.SecurityServer` | the internet, directly; .NET's TLS checks certificates through securityd (without it every HTTPS request failed with "bad certificate format") |
| read and map as code: the Workshop's downloads (when there are any) | mods |
| the policy's folders (and a test run's run home) | read and run, or read and write |

Then, after every folder, rules that nothing above undoes (in SBPL the last rule that matches
decides):

- no writing in `~/Library/LaunchAgents`, `LaunchDaemons`, the login items' store
  (`backgroundtaskmanagementagent`), `~/Library/Preferences`, the keychains, `~/.ssh`, the shell's
  start-up files (`.zshrc`, `.zprofile`, `.zshenv`, `.zlogin`, `.bashrc`, `.bash_profile`,
  `.profile`), Moono's installs (`~/Library/Application Support/oni-moono`) or the player, and
  Moono's folder where a test run's run home puts it: a policy folder holding one (`~/Library`,
  the home folder) is written but for them, and the log says so; one inside them is shared to
  read;
- no reading of the keychains, `~/.ssh` or the policy's folder;
- no reading of an app bundle but the player's, the game's and the input methods' (see
  [Launch Services](#launch-services));
- no `exec`, no `fork`, no Apple events (and not their Mach service), no privacy database
  (`tccd`). The keychain service (`com.apple.SecurityServer`) is refused but at Relaxed; the
  keychains' files are refused at every level, and a keychain item planted from outside wasn't
  found from inside at Relaxed (`SecItemCopyMatching` -25300) or Strict (-50).

Everything else is refused: the user's Documents, Desktop, Downloads, the rest of Application
Support (other apps' data, Steam's config and `userdata`), the local network's and this
machine's ports.

### Launch Services

AppKit checks an app in with Launch Services at its start: without
`com.apple.coreservices.launchservicesd` the game aborted at its first window (measured). But
Launch Services also opens files and apps for the asker, outside the asker's sandbox, and a
profile's `(deny lsopen)` doesn't stop it for a process outside the App Sandbox (measured:
`LSOpenCFURLRef` opened Calculator from the strict profile). A mod could write an app or a
`.command` script into the game's folder and open it. Measured on the Mac:

| An app the sandboxed process wrote, opened with `LSOpenCFURLRef` | Result |
|---|---|
| without the quarantine | it ran, outside the sandbox (its marker written in `/tmp`, where the sandbox can't write) |
| with `qtn_proc_apply_to_self(0x86)` first | refused (-50); nothing ran |

Launch Services checks the asker's sandbox for the item to open: an app the profile can't read
was refused (`LSOpenApplication` with arguments, -54; it didn't run), while Calculator, under
`/System`, which every profile reads, opened. So it starts only what the game can read: the
apps the system ships (whether one of those can be handed arguments that run code wasn't
tested), the game's own files, and the files the game wrote, which are the danger.

Files the game didn't write carry no quarantine: Steam writes the Workshop's downloads without
one and marks every file executable (all 982 of the rented Mac's), and the game's folder holds
what was written before the sandbox (the original game's copies of mods). An app among them, in a
folder the game reads, ran outside the sandbox when the game opened it (the red-team review,
below). So the profile refuses reading any app bundle (a `.app` folder, any case) but the
player's, the game's and the input methods', which makes Launch Services refuse to open it
(-54), whichever path names it (with `/`, `..`, a link, its program inside). The launcher's
folder opening refuses bundles too, and only reveals in Finder (`open -R`), which shows an item
and never starts it.

Application.OpenURL starts `open` with the page or folder, as Unity's Mac player opens it with
Launch Services; in the sandbox that start goes to the launcher, as `xdg-open`'s does on Linux,
so the game's links and its folder buttons (the load screen's saves folder, a mod's folder) work
there.

So the game quarantines what it writes, as an App-Sandboxed app does. Saves, settings and logs
carry the attribute too, which changes nothing for them. A library carries it too, and macOS
won't load a quarantined library: `dlopen` waits on Gatekeeper's assessment, which never comes
(measured with flags `0x86`, `0x82`, `0x80`, `0x06`, `0x04`, `0x02` and `0xC6`: each stopped the
planted app, and each hung the load). Harmony's MonoMod writes its exception helper to `/tmp`
and loads it on its first patch, so in the sandbox its `PosixNativeLibraryDrop.DropLibrary`
(already rewritten as `0Harmony` loads, `MonoModHelperDrop`) asks the launcher first
(`MonoModHelper`): the launcher writes the image (a Mach-O one, at most 16 MB, named by its
SHA-256, not executable) into its own folder, which the profile lets the game read and load
from but not write. Loaded, it runs in the sandbox like the game's own code; Launch Services
can't start a library.

What this leaves: a mod that writes a native library and loads it itself (not through
MonoMod) hangs at the load. Mods' libraries that Steam downloads, or that the player copies,
carry no quarantine and load.

### Privacy permissions (TCC)

macOS attributes a process's privacy permissions (Screen Recording, Input Monitoring,
Accessibility, the Desktop and Documents folders) to its responsible process: by default the app
that started it, which for a start through Steam is Steam. So a game started by Steam would have
Steam's grants. The launcher disclaims the game's responsibility
(`responsibility_spawnattrs_setdisclaim`, as Chromium's `disclaim_responsibility`), so the game
is its own responsible process with no grants of anyone's. The profile refuses `tccd` too. The
sandbox's rules apply before any TCC check, so a folder the profile refuses stays refused whatever
was granted.

Measured (`launchctl procinfo` during a run started over SSH): the launcher's responsible process
was the one that started it (`sshd-keygen-wrapper`; Steam, in a start through Steam); the
process the launcher started (the crash watcher) was its own; the game, `sandboxed = probably`,
was responsible to that one, Moono's own bundle. From Steam's launch option (2026-12-05) the
same: the launcher responsible to Steam (`steam_osx`), the game to Moono's bundle.

## What the red-team review found

A red-team review of the macOS sandbox (2026-12-05, on the rented Mac: a C probe under the
profile, then the game itself with `TestSandboxProbeMac`) found these; each has a probe and a
line in `scripts/sandbox-check-mac.sh redteam`, which held before the fix and is refused after:

| Found | Fix |
|---|---|
| Launch Services started an app bundle made outside the sandbox from a folder the game reads: a Workshop item can ship one (Steam writes its files executable, without a quarantine), as can a mod's folder from before the sandbox. It ran as the user, outside the sandbox, at every level | no app bundle readable but the player's, the game's and the input methods' (Launch Services then refuses it) |
| The launcher's folder opening ran `open` on the folder the game named: an app bundle starts | bundles refused (selecting one in its folder still works) |
| The launcher's folder opening checked the folder, then ran `open FOLDER`: the game swapped the folder in between for a link to an app made outside the sandbox, and the app started, outside the sandbox (found after the review, 2026-12-05; the probe waits 3 s between the launcher's check and its opening) | Finder reveals instead (`open -R`): the folder's first entry not hidden, selected in the folder, or an empty folder itself, selected in the folder above it. A reveal starts nothing, whatever is at the path by then |
| The launcher appended its lines to Player.log through whatever was at its path: a link the game made there had it create or append to any file of the user's, outside the sandbox, and the name the game gave MonoMod's helper put a line of the game's own in it (`~/.ssh/authorized_keys` ignores the lines it can't read) | Player.log opened without following a link (a link, pipe or socket there removed first); every line one line |
| The launcher wrote the settings file (taking Moono Tweaks' level request) through `settings.json.tmp`, which the game could make a link: any file of the user's overwritten with the settings | the temporary file made new (never opened through a link), and nothing written when a folder down to it is a link |
| `com.apple.lsd.modifydb`: the game set a URL scheme's default app for the user (Launch Services' database, outside the sandbox) | the service refused (AppKit asks for it at start and runs without it) |
| Named semaphores of any name: Steam's (`/MTX/…`, `/BSem/…`, `/Evt/…`, its IPC's locks) and any other program's could be opened, held or posted | the runtime's (`/clr…`) and .NET's (`dotnet…`) only |

What held (probes, refused): a file the game rewrote in place, cloned or renamed (each gets the
quarantine), the quarantine removed or its flags changed; a hard link to a file outside its
folders; a sandbox extension for Metal's cache through a link or `..` to Documents; documents
(`.command`, `.terminal`) made outside and opened (Launch Services needs an extension for them,
which the profile refuses); Terminal started through Launch Services with an environment of the
game's (`ZDOTDIR`; the environment was dropped); TCP, UDP and `connectx` with data (TCP Fast
Open) to this machine at Relaxed: `127.0.0.1`, `0.0.0.0`, `::1`, `::`, `::ffff:127.0.0.1`,
`::127.0.0.1`, `fe80::1%lo0` and the machine's own IPv4, IPv6 and link-local addresses on every
interface all refused (Seatbelt's `localhost` covers them), and everything at Strict; Unix
datagram `sendto` and stream `connect` to a socket outside (`socketpair`'s are connected);
`CGPreflightPostEventAccess`, `CGPreflightListenEventAccess` and
`CGPreflightScreenCaptureAccess` false; another app's preferences and the global domain written.

A second round (2026-12-05, on v2026.12.05.01: a probe under the profile with its responsibility
disclaimed, as the launcher starts the game, then the game with `TestSandboxProbeMac`) found two
more, each refused now and checked in `sandbox-check-mac.sh redteam`:

| Found | Fix |
|---|---|
| `fsgetpath` gave the path of any file by its volume and ID, and the IDs are counted: 617,082 paths in 17 s, among them the names of the files in Documents, the Desktop, Downloads, `.ssh`, the keychains, Mail and Messages, and Steam's `userdata/<account ID>`, which the profile refuses to list. The kernel checks it as `file-test-existence`, which no rule allowed and yet passed | `file-test-existence` refused in the home, `/Users` and `/Volumes` but in the folders the game reads; the count found none of those paths after. `stat` of a file there is refused with it (it was allowed) |
| fontd (`com.apple.fonts`) registered a font of the game's folder for the user, persistently (`CTFontManagerRegisterFontsForURL`, the persistent scope), quarantined or not: a file the game chose, read by every app at every login | fontd refused; registering fails, and every system font still resolves (CoreText reads the fonts' folders) |

What held in the second round (refused): every Mach service but the 48 the profile and
`system.sb` name (2,017 names from the launchd plists looked up); synthetic input to another
app's window (`CGEventPost` at the HID and session taps, `CGEventPostToPid`, `IOHIDPostEvent`,
and `IOHIDSetCFTypeParameter`, through IOHIDSystem's parameter client, which opens; a test app
outside, in front, got none of them), a listening event tap, Accessibility on another app
(-25204); other apps' window titles (`CGWindowListCopyWindowInfo` gives only the system's); a
distributed notification ("thwarted by sandboxing"); preference domains named by a path (in
`LaunchAgents`, outside, in the game's folder, through a link to a file or folder outside, with
`..`), other apps' domains and their `ByHost` files; `LSRegisterURL` of an app made outside
(-10822), an app launched by its bundle identifier (-54), a folder made outside given the bundle
bit and opened (-10814); `TISRegisterInputSource` of an input method in the game's folder (not
listed, not started; not outside the sandbox either); the main display's ColorSync profile;
`openbyid_np` and `searchfs`; the Services menu (`NSPerformService`). The Dock's
`CoreDockAddFileToDock` and `CoreDockSetPreferences` answered 0 and changed nothing, from inside or
outside.

Open, not fixed (to weigh):

- **Relaxed reaches the local network**: SBPL's `remote ip` takes `localhost` or `*` as its host,
  so the other machines on the LAN (a router's pages, a NAS, printers) are the internet to it.
  127/8 addresses other than `127.0.0.1` (none answers unless an alias is set on `lo0`, as some
  tools do) and NAT64's form of `127.0.0.1` weren't refused either (they timed out on the Mac).
- **Relaxed opens the network statistics' kernel control** (`com.apple.network.statistics`,
  through `system-network`): every process's connections on the machine, as `nettop` lists them.
- `syslog`'s socket takes the game's datagrams (`system.sb`): log lines under any name.
- **The Dock's settings**: through `com.apple.dock.server`, which AppKit uses for the window's
  tile, the game turned the Dock's autohide on (`CoreDockSetAutoHideEnabled`, saved in the Dock's
  preferences); the other setters (tile size, magnification, orientation, hot corners) are the
  same service. Nothing starts.
- **The clipboard** is read and written (`NSPasteboard`), as on Windows: the game's paste needs it.
- **Darwin notifications** (`notify_post`, `system.sb`) of any name are posted.

## Preferences

`scripts/real-mac/prefs-sweep.sh` sets the user's preferences away from their defaults (the
languages `de-DE, en-US`, the region `de_DE`, dark mode, an accent color, font smoothing off,
reduce motion, increase contrast, a 1.5× cursor), then starts the game on its own folders,
resuming a save, full screen, three times: outside the sandbox, inside it (strict), and outside
again. A probe in the game (`TestPrefsProbeMac`) logs what it sees, and the sweep compares the
starts and puts every preference back. Measured on the rented Mac (2026-12-04):

| Preference | Outside | Inside |
|---|---|---|
| Languages, region (CFPreferences, `NSLocale`, .NET's cultures, Unity's `systemLanguage`) | `de-DE, en-US`, `de_DE`, German | the same |
| Moono's start messages | German (`de.po`), from the system's language | the same |
| Dark mode, accent color, highlight color, font smoothing, keyboard navigation | as set | the same |
| Reduce motion, increase contrast, reduce transparency, cursor size (`com.apple.universalaccess`, `NSWorkspace`) | as set | the same |
| Input sources (`com.apple.HIToolbox`) | the user's | the same |
| The display's color profile (`NSScreen`) | the display's | the same |
| Game Mode (gamepolicyd) | "Game mode enabled", on | the same |
| PlayerPrefs | stored | stored, and read by the next start outside (and by `defaults read`) |

PlayerPrefs are the user defaults of the game's domain (`unity.Klei.Oxygen Not Included`), which
the game reads and writes through `cfprefsd`: the profile allows that domain
(`user-preference-read`, `user-preference-write`), while `~/Library/Preferences` itself stays
unwritable to the game.

The refusals during the sandboxed start (start-up, menu, the save's load, play), grouped: the
privacy database (`tccd`, `tccd.system`; intended), Apple events (intended), Spotlight's index
agent, writing tools' intelligence agent, the camera's extension registry, audio analytics, the
Services menu's agent, FSEvents, and two preference domains AppKit reads at start (speech
recognition's, `com.apple.gms.availability`), which the profile now allows to read. None changed
what the game showed. FSEvents stays refused: a mod's `FileSystemWatcher` gets no events.

Not tried: typing into the game with an input method (only that the input sources are visible).

## Steam

As on Windows ([SANDBOX.md](SANDBOX.md), "Steam"), the sandboxed game never loads Valve's
`libsteam_api.dylib` or Steam's `steamclient.dylib`. Steamworks.NET's `steam_api` is bound to
Moono's stand-in, `libmoono_steam_api.dylib` in Moono's player folder (a Mach-O dylib for arm64
written by `tools/SteamBroker/gen.py`, depending on libSystem alone and signed ad hoc as ld64 signs
what it links: each of the 930 exports a jump through a slot the game fills), and Steam runs in
the launcher's broker (`SteamBroker`): it loads the game's own `libsteam_api.dylib` (from
`Contents/PlugIns/steam_api.bundle`), starts it as app 457140 and answers the stand-in over the
launcher's socket. The game no longer preloads Steam's plugin at its start, as it does outside
the sandbox. The table, the checks, the wire, the ring and the version gate are the Windows
broker's; what differs:

- **The shared memory** (the ring of callbacks and call results, received messages, Steam Input's
  state; and the reader page, the ring's read position) is two files the broker makes in its
  private folder (`$TMPDIR/oni-moono-broker-RANDOM`, mode 600) and deletes at once. The game is
  sent, over the socket (`SCM_RIGHTS`) after the `steam-hello` answer, a descriptor opened
  read-only for the ring, so it maps the ring read only, as Windows' game does, and the reader
  page's. It maps them and closes them before any mod loads. (POSIX shared memory's `shm_open` takes its mode as a variadic
  argument, which .NET can't pass on arm64; the file needs no rule in the profile, since the
  game never sees its path.)
- **Interface tokens** lay out their function tables in the Itanium C++ ABI's order (Clang's:
  declaration order, overloads included), where Windows' follow MSVC's.
- **A finished download** is moved into place through a descriptor of its folder: opened with
  `O_DIRECTORY | O_NOFOLLOW` (a folder, not a link), its real path checked to be under a folder
  shared for writing (by that folder's real path too: `/var` is `/private/var`) and to be the descriptor's own folder (the same device and inode), then
  `renameat` into that descriptor's folder. A folder swapped for a link after the check isn't
  followed. The broker's downloads folder is `~/Library/Application
  Support/oni-moono/sandbox/steam-downloads`, which the profile refuses the game.
- **The version gate** reads the macOS build's Steamworks.NET bindings and the arm64 slice of
  `libsteam_api.dylib` (its export trie, and its bundle's `CFBundleVersion`) against
  `steam-record-macos.json`.

So the profile has nothing of Steam's: no Mach service (`com.valvesoftware.steam.ipctool`), no
shared memory (`/Shm/…`) or semaphores (`/BSem/…`), no Steam app bundle and no `registry.vdf`.
The in-process check of Steam's path calls (the export trie of the game's `libsteam_api.dylib`
rewritten in memory, `SandboxSteamMac`) is gone with it, and so is what it left open: Steam's
internal interfaces and a link swapped in between the path's check and Steam's write.

## What was measured, and what wasn't

On the rented Mac mini M4 (macOS 27.2.1, SIP on, 2026-12-04), without a signed-in Steam (the
Steam double stood in for `steam_api`):

- **The profile with the real game**, before the launcher existed (`sandbox-exec` with the same
  profile and parameters, the game's own folders): Metal, the window, sound, the fixture save
  resumed, 2,400 frames, exit 0. Each rule above that isn't the system's was added for a
  refusal seen there (the kernel's `Sandbox: OniMoono(PID) deny(1) …` lines), and each refusal
  left (the privacy database, Spotlight, the Touch Bar, Siri's preferences, Apple events,
  FSEvents) changed nothing the game showed.
- **A C probe under the profile** (`sandbox_init_with_parameters`, strict and relaxed): writing
  a launch agent, `.zshrc`, the Desktop, `oni-moono/sandbox`, Steam's `config.vdf`, a login
  item's preferences; listing Documents, `.ssh`, Steam's `userdata`, other apps' Application
  Support; `posix_spawn` of `/bin/sh` and `fork`; TCP out (strict) and to `127.0.0.1` (both);
  another Unix socket; the keychain (`SecItemCopyMatching`) and an Apple event to Finder were
  all refused; the game's folder and the launcher's socket worked, and TCP out at relaxed.
- **Launch Services and the quarantine**: as in [Launch Services](#launch-services).
- **The launcher and the game, through `sandbox-check-mac.sh`** (the Steam double, a run home):
  strict 18 of 18 checks (the save resumed, 2,400 frames, exit 0; the probe denied everything
  but the game's folder and the update check's host, through the broker; the planted app
  refused; Steam's download to the Desktop refused by the check; the block log), standard 4 of
  4, relaxed 6 of 6, a native crash recorded by the watcher outside the sandbox (3 of 3), a
  hand-over without its profile ending the game with 78 (2 of 2), and App.Restart starting the
  game again in the sandbox.
- **Privacy**: as in [Privacy permissions](#privacy-permissions-tcc).
- **The trial** (removed 2026-12-07 with the launcher: `sandbox-check-mac.sh request` replaces
  it, not yet run on a Mac). Measured before: 8 of 8, and the other cases 37 of 37 (the environment allowlist, the watcher's own paths, the mods record).
- **The Steam broker** (2026-12-04, after the measurements above, which were of the earlier
  in-process check): the stand-in dylib generated on Linux passed `codesign -v`, loaded and
  jumped through its slots; `sandbox-check-mac.sh strict` with the double as the broker's
  library passed 31 of 31 Steam and sandbox checks (Steam started in the broker, the stand-in
  bound, the table's counts, Valve's libraries not in the game, the Desktop download refused
  through the export and the function table, the unlisted export refused and told,
  `CLIENTENGINE_*` and `IClient*` null, the ring's pages refused write access). That test copy of the game holds the double in its
  `steam_api.bundle`, so its own start from the sandbox told nothing there.
- **The Steam broker with a signed-in Steam** (`steam-sandbox.sh direct`, ours started directly
  with the Steam install's game, standard): Steam started in the broker from Valve's
  `libsteam_api.dylib`; in the game, Steamworks.NET's start, the signed-in account and Steam
  Input's start answered through the broker; the Desktop download was refused through the
  export and the function table and nothing was written; Valve's own library, loaded by the
  game from the game's folder, didn't start (the kernel refused its
  `com.valvesoftware.steam.ipctool` lookup). Valve's macOS library lacks 6 of the 930 bindings
  (among them game-server functions and ISteamNetworkingConnectionSignaling's), which are
  refused.

- **A start through Steam's launch option with the broker** (2026-12-05, `steam-sandbox.sh
  launch-option`, Standard and Strict; the launch option `ENV VARS… "…/OniMoono" --sandbox LEVEL
  -- %command%`, started with `steam://rungameid/457140`). macOS's Steam runs a launch option
  itself, not through a shell (a `VAR=value` first word fails with "OS Error 260"), and SIP's
  `/usr/bin/env` drops the `DYLD_*` variables Steam sets, so the probe's variables go through an
  env program of the script's own. At both levels:
  - Moono saw the start as Steam's launch option, the game ran in the sandbox, Steam started in
    the broker, the fixture save resumed;
  - the game's Steam start, the signed-in account, `RequestCurrentStats` (a name not the game's
    in `SetAchievement` refused by the broker's check), the 36 Workshop subscriptions and the
    first one's files, Steam Input's start (0 controllers: none attached);
  - **the Workshop**: an item not subscribed (1717463209, a small reviewed one) subscribed
    through the broker and installed by Steam (state 7); its file downloaded by Steam into the
    broker's folder and moved into the game's folder by the broker (563,903 bytes read there by
    the game); unsubscribed again. The account's subscriptions were 36 before each run and after;
  - refused: Steam's `loginusers.vdf`, `config.vdf`, `registry.vdf`, `local.vdf`, its
    `ipctool` plist and `userdata`; `/tmp/steam.pipe` for writing; Steam's POSIX shared memory
    (`/Shm/…`, by the names `lsof` listed in Steam); Steam's local ports (27036, 57343 and two
    more; the kernel's `network-outbound` refusals);
  - **what the game inherits**, from outside (`lsof`, `lsmp`, `launchctl procinfo`, every
    process's pipes and sockets): the game held nothing of Steam's. Its standard input and
    output are `/dev/null`, its pipes are its own, the crash watcher's and the copy of standard
    error, its sockets the launcher's. The launcher, outside the sandbox, held Steam's: two ends
    of a pipe of Steam's and Steam's named semaphores (Valve's library in the broker), which
    `POSIX_SPAWN_CLOEXEC_DEFAULT` keeps out of the watcher and the game. **But the game held a
    task exception port of Steam's chain** (`EXC_BAD_ACCESS | EXC_BAD_INSTRUCTION`, set before
    the launcher started, the launcher's too), a send right to a handler outside the sandbox:
    now dropped at the game's start (see [The game's side](#the-games-side)), and measured
    again from Steam at both levels: the game's only task exception port is the system's
    (`EXC_CORPSE_NOTIFY`, `EXC_RESOURCE`); `sandbox-check-mac.sh redteam` starts the player
    holding such a port (`sandbox-exc-port.c`), which the game held before the fix;
  - **the overlay**: with `DYLD_INSERT_LIBRARIES` kept (as a player's launch option keeps it),
    Steam's overlay (`gameoverlayrenderer.dylib`, with `steamloader.dylib`) loads in the
    launcher, outside the sandbox, which has no window. The game gets neither `DYLD_*` nor
    `STEAM_DYLD_INSERT_LIBRARIES` (that one passed with Steam's other variables before this
    measurement, unused: no library of Valve's runs in the game) and has no overlay: Shift+Tab
    over the game's window drew nothing (captured before and after). Since then the launcher
    shows the game in a window of its own, where the overlay loaded in the launcher can draw
    ([SANDBOX.md](SANDBOX.md#how-the-game-is-shown); measured on the GitHub runner without
    Steam: the game's pictures through shared memory into the launcher's Metal layer; the
    overlay itself is not measured on a Mac);
  - **Steam Cloud**: the fixture save stayed out of `save_files` and `cloud_save_files` (the
    game moves a save in `save_files` into Steam Cloud's folder); Steam's cloud log for the runs
    has each of the game's files "Skipping un-modified" and the global change number stayed
    1783: nothing uploaded;
  - the launch option, the game's `kplayerprefs.yaml` and the subscription put back.

Not measured: Steam Input with a controller (none on the rented Mac), the overlay drawing in the
game (it isn't offered in the sandbox), achievements unlocked (the probe sets none), and Steam
Cloud's sync of a save the game writes in the sandbox.

## Testing

The probes below and the other `ONI_TEST_*` switches are the player's test hooks
([DEVELOPMENT.md](DEVELOPMENT.md), "Test hooks"). Test builds have them, the scripts' and CI's
among them. A release's player doesn't, so a check by hand needs a test build of the player.

- `sandbox-check-mac.sh redteam`: the red-team review's escapes, refused (see
  [What the red-team review found](#what-the-red-team-review-found)), and a start holding an
  exception port, as from Steam (`scripts/sandbox-exc-port.c`, built there): the game doesn't
  keep it.
- Unit tests: `MacSandboxTests` (the profile's text, parameters and rule order, nothing of
  Steam's in it, quoting, the policy's macOS folders, the export trie on built images, on
  Moono's stand-in and on Steamworks' `libsteam_api.dylib`, the game's side of the Unix socket
  against a stand-in launcher) and `SteamBrokerTests` (shared with Windows and Linux; the shared
  memory's descriptor over a socket and a download moved through its folder's descriptor run on
  macOS too).
- On a Mac: `scripts/sandbox-check-mac.sh PLAYER GAME STEAM_DOUBLE SAVE OUT [case]`, in the
  logged-in user's session (on the rented Mac: `real-mac.sh` job).
- `sandbox-check-mac.sh local` (at Standard and Strict; `local-off` outside the sandbox): local
  saves (`save_files`) with cloud saves off, through the game's own code
  (`tools/LocalSavesTestMod`, built against the Mac game: `LOCAL_SAVES_MOD`): the colony resumed
  from `save_files`, the pause menu's save, an autosave, Save As, a new colony's first save, a
  save loaded back in the next start, the load screen's list, delete and "open folder" (revealed
  in Finder through the launcher), and the colony moved to the cloud and back. Each save whole,
  nothing in `cloud_save_files`, no file refused.
- The preference sweep: `scripts/real-mac/prefs-sweep.sh PLAYER GAME STEAM_DOUBLE SAVE OUT`
  (see [Preferences](#preferences)).
- With a signed-in Steam: `scripts/real-mac/steam-sandbox.sh PLAYER SAVE OUT [direct|launch-option]`:
  `direct`, the game started directly with Steam running; `launch-option`, at each of `LEVELS`
  (`standard strict`), a start through the game's launch option (set with Steam closed and put
  back after, `launch-option.py`) with the probe's Steam checks (`TestSteamSignedIn`, shared
  with Linux: the account, achievements, a Workshop item subscribed, `SUBSCRIBE`, else
  1717463209, an item not subscribed, its file moved into place and unsubscribed, Steam Input,
  Steam's files, pipe, shared memory and ports), what our processes hold from outside, the
  overlay's library and Shift+Tab, and Steam Cloud's log. The save to resume is kept out of
  `save_files`. Needs the user's sign-in with "Remember me", and the account not in a game
  elsewhere.
