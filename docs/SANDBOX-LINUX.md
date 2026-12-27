# The sandbox on Linux

**Off by default.** Turn it on with the [Moono launcher](LAUNCHER.md)'s Sandbox page,
the policy file's `level`, or the launch option `--sandbox off|relaxed|standard|strict`. The level is
chosen only there, outside the game ([SANDBOX.md](SANDBOX.md#choosing-the-level)).

The Linux sandbox has the Windows one's levels, policy file, block log, Moono Tweaks row ("Run in
a sandbox (Landlock)" here, grayed out: the launcher chooses the level) and `--sandbox off|relaxed|standard|strict` ([SANDBOX.md](SANDBOX.md)); this page is what differs. It
is built from Linux's own tools: Landlock (which files the game may use), seccomp (which system
calls it may make) and the game's crash watcher, which stays outside and answers the game's
socket connections.

It needs Linux 5.13 or later with Landlock among its security modules (the kernel's `lsm=` list;
Linux 6.7 or later for its network rules, 6.12 for its scopes), and Yama's `ptrace_scope` at 0 or
1 (the default). Before Linux 6.2 (Landlock's ABI 3) Landlock can't refuse truncating a file, so
seccomp refuses `truncate` and an open for reading with `O_TRUNC` there. The launcher checks;
distributions differ in whether Landlock is on, and that was not surveyed. Where it can't run, the launcher says why and asks whether to start without
it, as on Windows.

## The levels on Linux

| Level | Programs and your files | Internet |
|---|---|---|
| Off (default) | not sandboxed | everything |
| Relaxed | sandboxed | the game's own sockets, every connect checked by the watcher: the internet, never the local machine or network, its own addresses and networks included (but the name servers `/etc/resolv.conf` names, on port 53) |
| Standard | sandboxed | no socket of its own to the internet; the game's sites, common mod sites and the policy file's, through the launcher |
| Strict | sandboxed | as Standard, without the mod sites |

## What the game can and can't do in it

The game can:

- read and write the launcher's [Game data folder](LAUNCHER.md#the-game-data-folder) when
  another than the default is chosen (read from `~/.local/share/oni-moono/data-folder.json`,
  which the game can't write; refused when it is a link, its links followed as the game folder's);
- read and write its own folder, `~/.config/unity3d/Klei/Oxygen Not Included` (saves, mods,
  settings, Player.log), and its own cache and temporary folders
  (`~/.local/share/oni-moono/sandbox-game`, as `XDG_CACHE_HOME` and `TMPDIR`);
- read Moono's player, the game's files and the Workshop's downloads;
- read the system's folders: `/usr`, `/lib*`, `/etc`, `/opt`, `/sys`, `/proc` (and NixOS's and
  the Steam Runtime's equivalents);
- read a few files of the user's that the game's libraries read: the X server's key
  (`.Xauthority`, `XAUTHORITY`), X and Mesa settings, the sound server's key, Vulkan's layers
  (`~/.config/vulkan`, `~/.local/share/vulkan`);
- use the GPU (`/dev/dri`, NVIDIA's devices, WSL's `/dev/dxg`), sound (`/dev/snd`) and game
  controllers (their `/dev/input` devices alone: never a keyboard's or a mouse's);
- connect to the display (X11's socket, Wayland's) and the launcher, and play sound through the
  launcher's filter (see [Sound](#sound));
- use Steam (see [Steam](#steam));
- reach the hosts the policy allows, through the launcher, and open the pages it allows in the
  browser and the game's own folders in the file manager, through the launcher.

The game can't (each measured from inside the sandbox, `scripts/sandbox-check-linux.sh`):

- start a program, by .NET (`Process.Start`: refused quietly, as on Windows) or natively
  (`execve`, `posix_spawn`: refused), or fork a process of its own (threads only);
- persist: write `~/.config/autostart`, a systemd user unit, `~/.bashrc` or `~/.profile` (or any
  other file outside its folders), `/tmp`; there is no cron without a program to run;
- read the user's files: the home folder (listing it is refused), `~/.ssh`, `~/Documents`,
  browser profiles, Steam's `config.vdf` and logins;
- reach the session bus (D-Bus, through which `systemd --user` starts programs), systemd's user
  manager, the keyring, ssh-agent or any other socket of the user's, abstract ones included;
- at Standard and Strict, use the internet or the local network directly: an internet socket
  can't even be made, so names don't resolve either;
- read another process's memory or environment, trace it, or send it a signal (Landlock's
  scopes, Linux 6.12 and later; before, a signal to another of the user's processes gets through);
- make namespaces, mount anything, use io_uring, BPF, the kernel's keyrings or type into the
  terminal it was started from (TIOCSTI);
- end its watcher or go on without it: no seccomp listener of its own, no limits on another
  process (`prlimit`), and the game ends with the watcher;
- at Relaxed, open a port of its own (`listen`) for others to connect to;
- send a datagram to a Unix socket, or list the Wi-Fi networks around it (generic netlink) or
  every socket on the machine (sock_diag).

## What still gets through

Stated plainly, so it can be weighed:

- **X11, when the game draws with OpenGL.** With Vulkan the launcher shows the game and the game
  has no display at all: no X11 or Wayland socket and no `DISPLAY` in the sandbox, its clipboard
  the launcher's ([SANDBOX.md](SANDBOX.md#how-the-game-is-shown)). With OpenGL (chosen, or no
  Vulkan device that shares memory by descriptor) it keeps its display, and this holds: any
  program the X server accepts can read the screen, read the keyboard as you type
  into other programs, read the clipboard, and send keys and clicks to other programs' windows
  (the XTEST extension), so a mod could type a command into an open terminal.

  The X server's `SECURITY` extension was measured as the fix and doesn't work for a game: an
  untrusted client (an authorization from `XSecurityGenerateAuthorization`, which the server
  revokes when the client that made it disconnects, so the launcher would hold it) loses XTEST,
  the root window's pixels and the keymap, but also every extension a game draws with. The X
  server (Xvfb, xorg-server 21) offered such a client only BIG-REQUESTS: no GLX, DRI3, Present,
  MIT-SHM, RENDER, XInput or XKEYBOARD. The game under it: OpenGL can't make a window (no GLX),
  and Vulkan (llvmpipe) made its swap chain, then the X server closed the connection. Opening
  those extensions to untrusted clients would take a change to the system's X server policy
  (`SecurityPolicy`), and XInput alone would hand back the keylogging.

  On Wayland, GNOME's compositor gives no client other clients' input or pixels; the game, an
  XWayland program, still sees the other XWayland programs. wlroots' compositors (Sway,
  Hyprland) offer screen capture, a virtual keyboard and the clipboard to every client (not
  measured; see [What the red-team review found](#what-the-red-team-review-found)).
- **The sound server, as far as playing goes.** The game plays through the launcher's filter
  (see [Sound](#sound)): it can play sound at any time, and it sees the server's sinks, sources
  and cards (the names of the sound devices) and its own streams. It can't record, load modules,
  change the server's settings, or read or touch other programs' streams and recordings.
- **Public Steamworks calls, by design**, as on Windows: the game is connected to the user's
  Steam through the launcher's broker, and the calls its table forwards reach it, each checked
  ([SANDBOX.md](SANDBOX.md), "Steam"). Steam's internal interfaces, ISteamHTTP and every call the
  table doesn't list are refused (see [Steam](#steam)).
- **The system's files are readable**: `/usr`, `/etc`, `/opt`, `/sys` and `/proc` (other
  processes' command lines, the system's hardware), as for any program. Nothing of the user's
  home folder but the few files above.
- **The environment, in part.** The game gets an allowlist of the launcher's environment
  variables (see [The launcher](#the-launcher)): a secret kept in one whose name is on it (`ONI_*`,
  `STEAM_*`, `XDG_*`, ...) is the game's to read. The rest, the session bus's, ssh-agent's and the
  keyring's addresses among them, stays out.
- **Allowed hosts**, as on Windows; at Relaxed the whole internet. At Relaxed, datagrams (UDP)
  the game sends to an address (`sendto`, `sendmsg`) are not checked, so a mod can reach the
  local network over UDP; connects are checked. Checking every send would slow each display
  flush, so this stays an accepted gap.

## What doesn't work in it

- At Standard and Strict: mods that use the internet unless their sites are allowed, and raw
  sockets, as on Windows.
- GameMode, obs-vkcapture's in-game capture, and anything else that needs the session bus or a
  socket of its own (see [Preferences and integrations](#preferences-and-integrations)).
- Programs the game or a mod starts, as on Windows. Moono's Restarter is replaced (see
  [Restart](#restart)).
- The Steam overlay in the game's own window: `gameoverlayrenderer.so` is taken out of the
  game's `LD_PRELOAD` (it has no Steam to talk to in the sandbox). The overlay works in the
  launcher's window, which shows the game when it draws with Vulkan ([SANDBOX.md](SANDBOX.md#how-the-game-is-shown);
  measured with a real Steam: Shift+Tab opened it over the game's menu). Steam Input runs in the broker and its state reaches the game (its start measured with a real
  Steam, no controller attached; not measured with a controller).

## Preferences and integrations

What of the desktop the game still sees in the sandbox. Every refusal during start-up, the menu, a
load and play was found by tracing the unsandboxed game's file and socket calls (a seccomp
tracer, the same run as the test's) and checking each path against the rules: the game itself
meets none but the ones listed here as wanted. "Measured" is in the test runs (Xvfb, no sound
server, no input method, no overlay installed); the rest is by design and needs a real desktop
session to confirm.

| What | In the sandbox | How, and why it's safe |
|---|---|---|
| Language and locale | as outside | `LANG`/`LC_*` pass through; `/usr/lib/locale` is read; the game's choice is in its own folder |
| PlayerPrefs, Moono's settings | kept between starts (measured: the restart's second start) | `kplayerprefs.yaml` and `oni-moono/settings.json` are in the game's folder |
| Text scaling, X resources | as outside | the X server's `Xft.dpi` and XSETTINGS come over the display's socket; `~/.Xresources` and `~/.Xdefaults` are read only |
| Dark mode, GTK and Qt themes, fonts | not used by the game | the game draws its own UI with its own fonts; no fontconfig, no GTK or Qt is loaded (traced). Moono's dialogs (zenity, kdialog) run outside the sandbox with the desktop's theme |
| Cursor theme and size | as outside | `~/.icons`, `~/.local/share/icons`, `XCURSOR_PATH` and `/usr/share/icons` read only; `XCURSOR_THEME`/`XCURSOR_SIZE` pass through |
| Input methods (IBus, Fcitx) | through XIM: works | GLFW takes text through the X server's XIM, which IBus's and Fcitx's XIM front ends answer over the display; `XMODIFIERS` passes through. Their D-Bus front ends (`GTK_IM_MODULE`) aren't used by the game, and the session bus isn't shared. The candidate window is the input method's own, outside. Measured with Fcitx 5 and Pinyin on Xvfb, outside the sandbox; the text needs a UTF-8 locale, which Moono picks when the user's isn't installed (`LinuxLocale`, #220) |
| GPU choice, driver settings | as outside | `DRI_PRIME`, `__NV_PRIME_RENDER_OFFLOAD`, `MESA_VK_DEVICE_SELECT` pass through; `/etc/drirc`, `~/.drirc`, NVIDIA's `~/.nv/nvidia-application-profiles-rc` read only; the shader caches go to the game's own cache folder |
| Vulkan layers | load | `/usr/share/vulkan`, `/etc/vulkan`, `~/.config/vulkan`, `~/.local/share/vulkan` read only (measured: Mesa's device-select layer) |
| MangoHud | draws; no logging or `exec` | its layer and `~/.config/MangoHud` (or `MANGOHUD_CONFIGFILE`) read only; its log folder isn't writable, its media info (D-Bus) and `exec` items are refused |
| The Steam overlay | works with Vulkan | in the launcher's window, which shows the game ([SANDBOX.md](SANDBOX.md#how-the-game-is-shown)); `gameoverlayrenderer.so` stays out of the game's `LD_PRELOAD`. With OpenGL the game keeps its own window and display, without the overlay |
| OBS | capture from outside works; the in-game layer doesn't | obs-vkcapture's layer talks to OBS over an abstract socket the sandbox doesn't share (OBS would take what the game sends it). OBS's own window or screen capture (XComposite, PipeWire) runs outside and is unaffected |
| GameMode | off | `gamemoderun` asks gamemoded over D-Bus, which the sandbox doesn't share: the session bus also reaches systemd (`StartTransientUnit` starts any program) and the portal (opens files and URIs), so it stays closed |
| Sound | played; no recording | through the launcher's filter to PulseAudio or pipewire-pulse (see [Sound](#sound)); `~/.config/pulse` (client settings) read only; the default sink is the server's to change. No memory or descriptors shared with the server: the audio goes over the socket. Measured in a container (PipeWire 1.0.5): the game's own stream reached the server |
| Controllers | as outside, when plugged in before the game starts | `/dev/input`'s joysticks and gamepads (by their capabilities: a joystick's or gamepad's buttons, or X and Y axes; nothing of a keyboard's keys, a mouse's buttons or relative axes, or a touchpad's or pen's tools), their event and joystick devices read, write (rumble) and ioctl; the folder's names listed, nothing else in it. A keyboard's or mouse's device is never shared, whatever groups the player is in: written to, it types and clicks into every program (Wayland's too), and read, it logs keys. Landlock's rules are made at the start, so a controller plugged in later is seen at the next start. `/dev/hidraw*` not shared (writing to a HID device can reach its firmware). Steam Input reaches the game through the broker, not these devices |
| Accessibility (AT-SPI) | not used by the game | the AT-SPI bus is reached through the session bus; the crash window, which speaks to screen readers, runs outside the sandbox |

## The policy file

`~/.local/share/oni-moono/sandbox/policy.json` (`XDG_DATA_HOME`; for a snap Steam,
`~/snap/steam/common/.local/share/...`), the same format as on Windows. A folder in `folders` is a
full Linux path (`/home/me/Music`); a Windows one is skipped, and the log says so. A folder holding
a program (an executable file, a script, a `.desktop` entry, a library, a Windows program, in its
first 20,000 files) is shared to read only, as on Windows, and so is one that holds Moono's own
data folder (`~/.local/share/oni-moono`: the policy, the block log, the game's cache) or its
player's, is one, or is inside one: Landlock's rules only allow, so a folder below a shared one
can't be left out. The log says why (`the policy's FOLDER is shared to read only: it holds
Moono's folder ...`).

The block log is `~/.local/share/oni-moono/sandbox/blocked.jsonl`, as on Windows, with one more
`KIND`: `socket`, a Unix socket the sandbox doesn't share (the session bus, say). Refusals the
game's managed code meets are told in Player.log as they happen, with the mod on the stack. So is
a socket's refusal: the watcher answers every connect, so it sees native code's too (a library's,
a mod's own), and records those in the block log with `"native": true` and in Player.log when the
game ends.

Nothing is granted on disk on Linux, so nothing is taken back: the rules last as long as the
game's process. `--sandbox-revoke` says so and does nothing.

## How it's built

### The launcher

`OniMoono` started with the sandbox on is the launcher (`Sandbox/SandboxLinux.cs`), outside the
sandbox. It decides the level as on Windows (its messages are desktop dialogs: zenity or
kdialog), checks this system can run the sandbox (OniMoono's `moono_sandbox_support`: Landlock's
ABI, Yama, seccomp's user notifications), takes a lock beside the policy (one game in the
sandbox at a time), serves its broker on a Unix socket in a folder of its own
(`$XDG_RUNTIME_DIR/oni-moono-sandbox-RANDOM/broker`, mode 0700), and starts the game: `OniMoono`
again, with the hand-over (`ONI_MOONO_SANDBOX`) and the rules (`ONI_MOONO_SANDBOX_RULES`,
`SandboxLinuxPlan`), and:

- `XDG_CACHE_HOME` and `TMPDIR` the game's own folders (Mesa's shader cache lands there);
- `MONOMOD_HelperDropPath` the game's temporary folder: Harmony's MonoMod writes a helper library
  to `/tmp/mm-exhelper.so.XXXXXX` otherwise, the first time a patch needs it;
- `DOTNET_EnableDiagnostics=0`: no diagnostics socket or debugger pipes;
- otherwise only an allowlist of the launcher's environment (`SandboxEnvironment.ForLinux`): the
  session's, locale's, display's, sound server's, input method's, the C library's
  (`LD_LIBRARY_PATH`, `LD_PRELOAD`), Steam's and pressure-vessel's, the graphics drivers' and
  layers', where the system's certificates are (`SSL_CERT_FILE`, `SSL_CERT_DIR`,
  `NIX_SSL_CERT_FILE`), and Moono's and the runtime's. A token or key in the player's shell
  stays out, and so do `DBUS_SESSION_BUS_ADDRESS`, `SSH_AUTH_SOCK` and the keyring's address.

The game's folder is refused when it is a link. A link inside it that points out of it (a
colony's `auto_save` moved to another drive) is followed: at each start the launcher walks the
game's folder (8 folders deep, 20,000 entries, 32 links at most), shares each link's final target
read and write, as the folder holding it, and logs `sandbox: following link LINK → TARGET (read and
write)`. The game can't make a link itself (no `MAKE_SYM`), so each one is the player's; one made
while the game runs is followed from the next start. The game in the sandbox starts no programs,
so it can't show a desktop dialog of its own: a file or folder refused in the game's folder goes
to the launcher, which tells the player once a run (`SandboxDenied`), naming a link not followed
yet and where it points, else with the usual "couldn't write" message. macOS does the same.
The message after a failed setup (zenity or kdialog) shows the
English text beside the translation. For the launcher's question before a looser level (see
[Mods written in the sandbox](SANDBOX.md#mods-written-in-the-sandbox)), the launcher records the folder's programs and enabled mods at each sandboxed start and end, in
`mods-manifest.json` beside the policy, as on Windows.

It waits for the game, starts it again when it asked to restart, ends it 30 s after it said it
was ending (an unhandled exception) if it still runs, and appends its lines to Player.log. The
process it ends is the one the game's hello named only when that is the watcher's child: a mod
naming another of the user's processes is refused and told.

### The rules

The game's `OniMoono` forks its crash watcher first, as every start does (crash_linux.c), and the
forked game starts the executable again (exec, the same process: Steam's overlay, preloaded into
both, then starts afresh). The sandbox's descriptors and rules go through that exec
(`ONI_MOONO_SANDBOX_FDS`, `ONI_MOONO_SANDBOX_RULES`), and the new image applies them before the
.NET runtime loads (`sandbox_linux.c`), so the rules' own refusal of programs never meets the
exec:

- **Landlock**: read for `ro` folders and files, read and write for `rw` ones (no links: a
  link in the game's folder could point a program outside the sandbox at the user's files), and
  read, write and device controls for `dev` ones; nothing else, the program's own `execve`
  included. Its TCP
  rules (ABI 4) refuse the game's own TCP connects and binds, and its scopes (ABI 6) its abstract
  Unix sockets and signals out of the sandbox.
- **seccomp**: `execve` and `execveat` refused, and `fork`, `vfork` and `clone` without
  `CLONE_THREAD` (a process of the game's own could outlive it, still mapping the record it
  shares with the watcher; threads are fine); `ptrace`, other processes' memory
  (`process_vm_readv`), `pidfd_getfd`, namespaces (`unshare`, `setns`, `clone` with namespace
  flags; `clone3`, whose flags seccomp can't see, answers ENOSYS and the C library uses `clone`),
  mounts, keyrings, BPF, `perf_event_open`, `userfaultfd`, modules, `kexec`, io_uring (whose
  operations don't pass through seccomp) and the terminal's TIOCSTI refused; sockets: Unix
  stream and seqpacket only (a datagram's `sendto` could reach any path unchecked: `SOCK_RAW`
  is one too, and so is a datagram `socketpair`), netlink's route and uevent only, and at
  Relaxed the internet's TCP and UDP (SCTP sets up an association in `sendmsg` and
  `setsockopt`, which the watcher doesn't see); `listen` (a socket bound to nothing takes a
  port of its own, past the watcher's bind check and Landlock's TCP rule); TCP Fast Open (`MSG_FASTOPEN`, a connect made in
  `sendto` or `sendmsg`, which Landlock's TCP rule doesn't see either) refused; System V IPC
  (shared memory, semaphores, message queues: an object's ID is all it takes to attach another
  program's, an X client's MIT-SHM image or ALSA dmix's buffer, and Landlock has no rule for it)
  refused as a kernel without it answers (ENOSYS), unless no sound server is there (`sysv`: the
  game's sound then goes through ALSA, whose dmix needs it); `connect` and `bind` handed to the
  watcher (a user notification), and what keeps that so: no seccomp listener of the game's own
  (the kernel refuses a second one while the watcher's is open, but not once it has closed, and
  that filter could then let every connect through), no `prlimit` on another process (Landlock's
  signal scope doesn't cover it, and a CPU time limit ends a process), and the parent-death
  signal (`SIGKILL`) not changed; before Landlock's ABI 3, `truncate`, `openat2` and an open for
  reading with `O_TRUNC`.
- The game ends with its watcher (`PR_SET_PDEATHSIG`), and doesn't start if it has already gone.
- `no_new_privs`, so nothing the game runs could gain privileges (it runs nothing anyway).
- No descriptor but its own: before the exec every one from 3 up is marked close-on-exec
  (`close_range`) but the watcher's channel, the dump's pipes, the crash record's page and a
  copy of standard error, so nothing the launcher held (Steam's libraries', in it, or the
  program that started it) goes through. Standard input, output and error stay (with Steam, its
  log's pipe).

The game applies them or doesn't start (exit 78, the reason on standard error and to the
launcher). A game handed the sandbox's hand-over that finds no rules in place ends too.

### The watcher

The watcher is the game's parent and outside the sandbox. Landlock has no rule for connecting
to a Unix socket by its path, so a sandboxed game could otherwise reach the session bus and have
systemd start a program. So the game's `connect` and `bind` wait for the watcher, which reads the
address and:

- allows the sockets the launcher named: the X display's (`/tmp/.X11-unix/XN` and Linux's
  abstract twin), Wayland's, and the launcher's broker and sound filter (never the sound
  server's own: `PULSE_SERVER`, `$XDG_RUNTIME_DIR/pulse/native`, `pipewire-0`); at Relaxed also nscd's and systemd-resolved's;
- allows the internet at Relaxed, but not the local machine or network (loopback, private and
  link-local addresses, multicast, those through NAT64's and 6to4's prefixes, and the machine's
  own addresses and the networks its interfaces are on: a global IPv6 address reaches the local
  network as a private one does), the name servers' port 53 excepted;
- allows netlink (the network's state, device hot-plug) and refuses every other bind: a
  socket of the game's own for others to connect to, or a port;
- refuses the rest (EACCES) and records it.

It does the allowed connect itself, on the game's own socket (`pidfd_getfd` gives it the same
socket): what it checked is what it connects to, and the game can't change the address in
between. The peer of every socket the game connects is therefore the watcher, which is how the
launcher's broker knows its game: it answers only its own child (`SO_PEERCRED`).

The watcher shares a record with the game (the fault, the stack, the log's path, the save for
the crash zip), which the game writes: a mod could write it too. So once the game has gone (it
forks nothing, so nothing of its own still maps the record) the watcher cuts its texts to their
buffers and uses its own paths: Player.log and the dumps' folder as the launcher and the watcher
named them before the game ran, and the save only when it is a file in the game's folder (links
resolved). Without that, a mod could have the watcher, outside the sandbox, append its text to
`~/.bashrc` (the log's path) or zip `~/.ssh` into a crash report (the save's).

The watcher also writes the crash dump: the runtime starts `createdump` for a native crash, which
the sandbox refuses, so the game's fault handler asks the watcher, which runs the runtime's
`createdump` on the game (`PR_SET_PTRACER` lets it) while the game waits. That `createdump` is
the one the launcher names, beside the runtime it runs on, never one found from the game's
memory map: a mod can map a file named `libcoreclr.so` from its own folder. The record, the dump and
the crash window are then the watcher's as outside the sandbox.

### Sound

Every sound server the game could reach loads a library a client names, and a library the game
writes to its own folder then runs outside the sandbox (measured in Ubuntu 24.04 and Fedora 41
containers):

| Server | How a client has it load a library |
|---|---|
| PulseAudio 16 | `LOAD_MODULE` (`pactl load-module module-ladspa-sink plugin=PATH`); and, with no module loaded by the client, a playback stream's properties: `module-filter-apply` (in Ubuntu's `default.pa`) loads the module `filter.apply` names, with `filter.apply.NAME.parameters` as its arguments |
| PipeWire's pipewire-pulse 1.0.5, 1.2.8 | `LOAD_MODULE`, as PulseAudio's (`module-ladspa-sink` is PipeWire's filter-chain, loaded into pipewire-pulse) |
| PipeWire 1.0.5, 1.2.8 (its own protocol, `pipewire-0`) | `spa-node-factory` with a `library.name` holding `../` |

PipeWire's own sandboxing doesn't close it. A restricted client (`pipewire.access =
"restricted"`, as Flatpak's are) gets WirePlumber's `rx` permissions, and creating an object
from a factory takes only `r`: the restricted client's `create-node` still had PipeWire 1.0.5
load the library (WirePlumber 0.4.17), and so did one on a security context's socket (PipeWire
1.2, `pw-container`, WirePlumber 0.5.11). pipewire-pulse's `client.access` restricts only the
connection it makes to PipeWire for a client: `LOAD_MODULE` runs in pipewire-pulse itself, and
nothing checks it per client (`pulse.allow-module-loading`, from 1.2, is for every client of
the server). PipeWire 1.6.3 (April 2026) loads libraries from its search paths only, which
closes the `../` and the absolute paths; no distribution named here ships it yet.

So the game reaches none of the server's sockets. The launcher listens on one of its own, in
its folder in `$XDG_RUNTIME_DIR` (`.../oni-moono-sandbox-*/sound`), the game's `PULSE_SERVER`,
and passes each connection the game's watcher makes on to the server `PULSE_SERVER` named
outside (or `$XDG_RUNTIME_DIR/pulse/native`): PulseAudio, or PipeWire's pipewire-pulse. It reads
the PulseAudio protocol frame by frame (`SandboxSoundFilter`, `PulseFilter`) and passes on:

- the commands a game playing sound sends: `AUTH`, the client's name and properties, playback
  streams (create, write, drain, cork, flush, latency, buffer sizes, sample rate, their names and
  properties), and the server's, sinks', sources', cards', its own client's and its own streams'
  details (the game's sound engine asks for the sources: their names, not their sound). Which
  client and streams are the game's the filter reads from the server's answers to the game's
  own commands; another program's, asked for by index, get the access error (their names, their
  processes and what they play);
- property lists filtered to `application.*`, `media.*` (but `media.class`, `media.category` and
  `media.type`), `window.*` and `format.*`: never `filter.*`, `module-*`, `node.*`, `target.*`,
  `library.*` or any other a module or PipeWire acts on. `media.role` only as `game`, `music`,
  `video`, `event`, `animation`, `production` or `test`: as `phone`, PulseAudio's
  `module-role-cork` (in its `default.pa`) mutes other programs' music and video while the
  stream plays;
- a new playback stream's sink (a name or index) cleared: the server's default sink plays it.
  pipewire-pulse takes either as the stream's target, any node's, another program's recording
  stream too;
- `AUTH`'s version without its shared-memory and memfd flags, so no memory and no descriptors
  are shared: the audio goes over the socket;
- at most 16 of the game's connections at once (the server takes 64 clients in all, the rest
  stay other programs'), frames of at most 1 MB from the game (libpulse sends audio in 64 KB
  blocks), so a connection holds little of the launcher's memory.

Everything else gets the protocol's access error (`PA_ERR_ACCESS`), told in the block log and
Player.log (`sandbox blocked: socket sound server: LOAD_MODULE by the game`): loading and
unloading modules, recording (the microphone, and what other programs play), the sample cache,
modules' own commands (`EXTENSION`, `SEND_OBJECT_MESSAGE`), defaults, other streams' volumes,
moves and kills, suspends, profiles and ports. A frame in shared memory, one that doesn't
parse and a command tag used twice (libpulse counts them up; the filter matches answers to
commands by them) end the connection, and so does a fault of the filter's: never the launcher. PulseAudio sees the launcher as the client (the same user, its
credentials), so the game needs no cookie.

PipeWire's own socket (`pipewire-0`) isn't shared at all. Where it is the only server (PipeWire
without pipewire-pulse), the game has no sound in the sandbox, at every level, and the launcher
says so in Player.log (`sandbox: sound: no PulseAudio server ...`). With no server at all the
game's sound goes through ALSA's devices, as before. Measured: PipeWire 1.0.5 with
pipewire-pulse (Ubuntu 24.04's, in a container: `scripts/sandbox-check-linux.sh sound`) and
PulseAudio 16.1 (by hand). Not measured: the PipeWire and PulseAudio of other distributions
(Debian 12's 0.3.65, Fedora 41's and SteamOS's 1.2 and later, Ubuntu 22.04's and Mint 21's
PulseAudio 15), which speak the same protocol, and the game's sound heard on real hardware.

### Steam

As on Windows ([SANDBOX.md](SANDBOX.md), "Steam"), the sandboxed game never loads Valve's
`libsteam_api.so` or Steam's `steamclient.so`. Steamworks.NET's `steam_api` is bound to Moono's
stand-in, `libmoono_steam_api.so` in Moono's player folder (an ELF shared object with no
dependencies, written by `tools/SteamBroker/gen.py`: each of the 930 exports a jump through a slot
the game fills), and Steam runs in the launcher's broker (`SteamBroker`): it loads the game's own
`libsteam_api.so` (`Plugins/AnyCPU`), starts it as app 457140 and answers the stand-in over the
launcher's socket, a connection of its own per thread, each connect answered by the watcher as
the others are. The table, the checks, the wire, the ring and the version gate are the Windows
broker's; what differs:

- **The shared memory** (the ring of callbacks and call results, received messages, Steam Input's
  state; and the reader page, the ring's read position) is two memfds the broker makes, sealed
  against shrinking and growing (a game that shrank one would end the broker with SIGBUS), the
  ring's also against any writable mapping but the broker's own (`F_SEAL_FUTURE_WRITE`), so the
  game maps it read only, as Windows' does. Both descriptors go to the game over the socket
  (`SCM_RIGHTS`) after the `steam-hello` answer; the game maps them and closes them before any
  mod loads.
- **Interface tokens** lay out their function tables in the Itanium C++ ABI's order (GCC's and
  Clang's: declaration order, overloads included), where Windows' follow MSVC's (overloads
  grouped in reverse). A call through a token's table is the export's call either way.
- **A finished download** is moved into place through a descriptor of its folder: opened with
  `O_DIRECTORY | O_NOFOLLOW` (a folder, not a link), its path read back from `/proc/self/fd`
  and checked to be under a folder shared for writing (those folders' real paths, resolved
  once when the broker starts, so one granted through a link counts), then `renameat` into that descriptor's
  folder. A folder swapped for a link after the check isn't followed. The broker's downloads
  folder is `~/.local/share/oni-moono/sandbox/steam-downloads`, which the game can't reach; a
  game folder on another file system than it is refused, as another drive is on Windows.
  The game itself asks for such a download only to replace a corrupt mod's file
  (`SteamUGCService.ForceDownloadContent`), beside Steam's own copy in the Workshop's folder,
  which the sandbox shares to read: that one is refused, and the mod stays corrupt until Steam
  downloads it again. Mods are installed from Steam's own download (`DownloadItem`, into the
  Workshop's folder), which the game reads.
- **The version gate** reads the Linux build's Steamworks.NET bindings and `libsteam_api.so`
  (its exports, and its SHA-256 for a version: Linux's has no version resource) against
  `steam-record-linux.json`.

So the game needs nothing of Steam's: no `/dev/shm` (Steam's client shares memory and semaphores
there, which the sandbox shared before the broker), no `~/.steam/steam.pid`, `registry.vdf` or
`sdk64`, no Steam client libraries (`linux64`, `ubuntu12_64`), and no signal to Steam's process
(the `kill(pid, 0)` Steam's client uses to see Steam runs, which Landlock's signal scope refuses).
The overlay is taken out of `LD_PRELOAD` (see [What doesn't work in it](#what-doesnt-work-in-it)).
The in-process check of Steam's path calls (`libsteam_api.so`'s ELF symbol table rewritten) is
gone with it.

### The game's side

`SandboxChild` as on Windows (Linux's folders need no redirection), and `SandboxLinuxChild`: the
rules the native side applied, logged first (`sandbox: applied before the runtime started:
Landlock ABI 7: ...`).

### Restart

App.Restart starts the player's `Restarter` script, and the DLC screen `xdg-open
steam://rungameid/457140`; in the sandbox both ask the launcher, which starts the game again once
it has exited, as on Windows. `xdg-open` with a web page or a folder goes to the launcher too.

The launcher shows a folder through the desktop's file manager service
(`org.freedesktop.FileManager1.ShowFolders` on the session bus, as browsers' "Show in folder"),
which shows folders and starts nothing. Where no file manager answers there, the folder isn't
shown, and the `folder` block says why. `xdg-open` would open what is at the path: the game can
swap the checked folder for a file (a rename in its own folder) before xdg-open reads it, and
GNOME's `gio open` drops the final slash and opens the file with its type's program (KDE's
`kfmclient exec` runs a `.desktop` file).

## What the red-team review found

A red-team review of the Linux sandbox (2026-12-04, Moono's own process as a mod would use it:
managed code and native calls) found these; each has a probe in `TestSandboxProbeLinux` and a
line in `scripts/sandbox-check-linux.sh`, which held before the fix and is refused after:

| Found | Fix |
|---|---|
| The watcher ran `createdump` from beside the first `libcoreclr.so` in the game's memory map: a mod mapping one from its folder, with a `createdump` of its own there, had it run outside the sandbox (a native crash, or the dump request, which the game sends) | the launcher names `createdump` (`createdump` rule); the map isn't read |
| The launcher killed the process the game's hello named, 30 s after the game said it was ending: any of the user's processes | only the watcher's child |
| A Unix `SOCK_RAW` socket is a datagram one (the kernel's), and a datagram `socketpair`'s `sendto` takes an address: both reached any Unix socket's path (journald's, any program's), and before Landlock 6 any abstract one | Unix stream and seqpacket only, for `socket` and `socketpair` |
| At Relaxed, TCP Fast Open (`sendto` with `MSG_FASTOPEN`) connected to the local machine: past the watcher, and past Landlock's TCP rule, whose hook is connect's | `MSG_FASTOPEN` refused |
| At Relaxed, SCTP's associations (in `sendmsg`, `setsockopt`) pass the watcher too | TCP and UDP only |
| At Relaxed, the machine's own global IPv6 (or public IPv4) address, the local network's global IPv6 ones, and NAT64's and 6to4's forms of local addresses counted as the internet | refused |
| `/dev/input` was shared whole, read, write and ioctl: for a player who can open a keyboard's event device (the `input` group, as some gaming distributions set up), writing events typed into any program, Wayland's too, and reading them logged keys | the game controllers' devices alone, by their capabilities (`InputDevices`); the folder listed (`list`), nothing else in it |
| Any netlink family: generic netlink (nl80211's scan results: the Wi-Fi networks around, so where the machine is), sock_diag | route and uevent only |
| Descriptors the launcher held without close-on-exec reached the game, past Landlock and the watcher (the review's open item, measured with a real Steam's start): once Steam's libraries run in the launcher (its broker's client, the overlay Steam preloads), it holds two event polls, an eventfd and a pipe without the mark, and the game held them all | the game marks every descriptor but its own close-on-exec before its exec into the sandbox (`close_range`): none of them in the game, measured again from Steam; the probe checks one the test's shell opens |

What held (probes, refused): what the watcher's `/proc/PID/fd` entries name, its `environ` and
`maps` (Landlock's and Yama's ptrace rules; listing its `fd` folder works, the user's own, and
shows only how many it has); a signal to the watcher (Landlock's scope); a symbolic link in
the game's folder (no `MAKE_SYM`) and a hard link to a system file there (`REFER` only within
its folders); an x32 system call; programs, natively and by .NET. By design and not probed: i386
system calls (the filter kills the process), `clone3`, and the Steam broker's download through a
folder swapped for a link (a unit test). `chmod` works in the game's folders (Landlock has no
right for it), and no process outside the sandbox runs a file from them while the game runs
(the `createdump` above was the one way; later runs without the sandbox are
[Mods written in the sandbox](SANDBOX.md#mods-written-in-the-sandbox)).

Open, not fixed (to weigh):

- **createdump and the runtime's DAC run outside on the game's memory**, which a mod controls:
  a parsing bug in them would be a way out. The dump could be written by a process inside the
  sandbox (refused programs aside), or not at all at Strict.
- The game's `block` records can claim to be the watcher's (`"native": true`): its own lines in
  the block log and Player.log, nothing more.

### The second Linux review

A second red-team review (2026-12-05), with probes in `TestSandboxProbeLinux` and cases in
`scripts/sandbox-check-linux.sh` (`watcher`, `oldabi`, `relaxed`), each run before and after
the fix:

| Found | Fix | The probe, before and after |
|---|---|---|
| The game could end its watcher, then let its own connects through: `prlimit` on the watcher (its parent, the user's process; Landlock's scopes cover signals, not limits) set its CPU time limit to 1 s, refused connects spent it, and the kernel ended it. With the watcher's listener closed, seccomp let the game make a listener of its own, whose filter answered every connect "go on": the session bus, and any other socket of the user's. Before Linux 6.12 a signal ended the watcher just as well | the game's filter refuses a seccomp listener of its own and `prlimit` on another process; the game ends with its watcher (`PR_SET_PDEATHSIG`, which it can't change) | `watcher`: the watcher ended in seconds, a listener made, the session bus and a socket outside connected; now `prlimit` and the listener refused, and the watcher ended from outside takes the game with it. `oldabi`: the watcher signaled to end (allowed there), the game ended with it |
| Before Linux 6.2 (Landlock's ABI 3), truncation: `truncate` emptied any file of the user's, and an open for reading with `O_TRUNC` one the game may read (the X server's key, the game's files) | seccomp refuses those, and `openat2`, whose flags it can't see, there | `oldabi` (ABI 2 on this Linux, a test switch): a file outside truncated, the X server's key's stand-in emptied; now both refused |
| At Relaxed, `listen` on a TCP socket bound to nothing took a port of its own (the kernel's autobind), on every interface: past the watcher's bind check and Landlock's TCP rule | `listen` refused | `relaxed`: listening on a port; now refused |

| The sound server loads a library a client names: PulseAudio 16 and pipewire-pulse 1.0 through `LOAD_MODULE` (`module-ladspa-sink plugin=PATH`), PulseAudio also through a playback stream's `filter.apply` properties, PipeWire 1.0 through `spa-node-factory`'s `library.name` with `../`; the sandbox shared `pulse/native`, `pipewire-0` and `PULSE_SERVER` as they were | the launcher's filter in between, playback only, and no socket of the server's (see [Sound](#sound)) | measured in containers before (each a constructor run in the server: `pulseaudio`, `pipewire-pulse`, `pipewire`); `sound` (PipeWire 1.0.5 and pipewire-pulse): the server's sockets refused, `LOAD_MODULE` and recording answered access denied, the probe's stream played without its `filter.apply` properties, the server's modules unchanged |

Open, not fixed (to weigh):

- **Wayland compositors with protocols for every client**: wlroots' (Sway, Hyprland) offer
  screen capture, a virtual keyboard and pointer and the clipboard to any client, so the X11
  hole is there for a Wayland client too. Wayland's `security-context-v1` (a socket the
  launcher would make for the game) has the compositor treat a client as sandboxed. Not
  measured: the tests run on Xvfb.

### The sound filter's review

A red-team review of the sound filter (2026-12-05), as the game would attack it on its socket:
a fuzzer (`SandboxSoundFuzzTests`: random and mutated frames and tagstructs against a model of
what the server reads, and the same over the socket, split down to single bytes), and each
finding measured against PipeWire 1.0.5's pipewire-pulse and PulseAudio 16.1 (in containers,
`scripts/sandbox-sound-server.sh`) before and after the fix. The `sound` case's probes:

| Found | Fix | The probe, before and after |
|---|---|---|
| `GET_CLIENT_INFO` and `GET_SINK_INPUT_INFO` passed with any index: the game read every other program's client and stream (its binary, process, user, and `media.name`: the video or song it plays), on both servers | the game's own only, from the server's answers to its commands | another program's (a `pacat` outside): read, now refused |
| A playback stream's sink, by name or index, became the stream's target in pipewire-pulse whatever it named: named as another program's recording stream (a `parec`, a voice call's microphone), WirePlumber linked the game's stream into it, so the game's sound went into the other program's recording (PulseAudio: sinks only) | the sink left to the server (its default): the filter clears the name and index | PipeWire's links: the probe's stream into the `parec`'s input, now into the sink |
| A stream's `media.role` of `phone` had PulseAudio's `module-role-cork` (loaded by its `default.pa`) mute other programs' music and video while it played (pipewire-pulse: no effect) | `media.role` only as a role no module acts on | a phone stream kept its role, now played without it |
| No limit on the game's connections but the server's 64 clients (pipewire-pulse's too), which then left the user's other programs none; each could hold a 16 MB frame of the launcher's memory: 64 held 1.1 GB | 16 connections, 1 MB frames from the game (the same 64 connections: 58 MB) | 20 connections all made, now 16 at most; a 2 MB frame passed, now the connection ends |
| A fault of the filter's in a connection's thread (none found) would have ended the launcher, an unhandled exception | it ends the connection | |

What held: the tagstruct walk matches the server's (every type's size, `f` formats and nested
property lists, strings without terminators, `x` lengths and counts to the frame's end, invalid
UTF-8 keys), with no exception, hang or large allocation in 60 million fuzzed frames and 30,000
fuzzed connections; the commands that name a stream (cork, flush, delete, its name and
properties, buffer sizes) by channel reach the client's own streams only, on both servers; the
sinks' and sources' details by index or name are devices' only (a stream's index or name finds
nothing); `AUTH`'s flags are stripped however
often it comes and at any version; the game's descriptors and credentials don't pass through
(the filter reads no ancillary data); the socket is in a folder of the user's alone, and only
the game's watcher is answered.

Open, not fixed (to weigh): pipewire-pulse names the game's stream's node after its
`application.name`, which the game chooses. A program that asks to record from a node by a name
that names no source (a sink's name, or a device unplugged since) can be linked to the game's
stream of that name instead (measured with a sink's name). A source of that name, when there
is one, wins.

### The macOS review, cross-checked

The macOS sandbox's red-team review ([SANDBOX-MACOS.md](SANDBOX-MACOS.md#what-the-red-team-review-found))
found launcher bugs in code Linux shares. Checked here with probes in `TestSandboxProbeLinux`
(`sandbox-check-linux.sh menu`), 2026-12-05:

| Found | Fix | The probe, before and after |
|---|---|---|
| The launcher's lines in Player.log name what the game gave: a folder named with a new line, opened by the launcher, put a line of the game's own in it | each line one line (control characters and line separators as spaces) | `MOONO-PROBE-INJECTED` a line of its own; inside the launcher's line |
| Folder opening ran `xdg-open FOLDER/`, and the game can swap the folder for a file after the check: GNOME's `gio open` drops the final slash and opens the file with its type's program (measured: `xdg-open x.desktop/` started the `application/x-desktop` handler), KDE's `kfmclient exec` runs a `.desktop` file | FileManager1's `ShowFolders` only, which starts nothing; without it the folder isn't shown (a `folder` block) | `sandbox-check-linux.sh swap` (no FileManager1, a stand-in xdg-open): xdg-open given `moono-swap/`, a `.desktop` file there a second later; nothing given to xdg-open |
| System V IPC: the game attached shared memory, read a semaphore and a message queue another program made (`ipcmk`), as it could an X client's MIT-SHM image or ALSA dmix's buffer and locks | refused (ENOSYS) when a sound server is there; allowed without one, for ALSA's dmix | attached, read, read; each ENOSYS |

What held (probes, refused): a symbolic link at `settings.json.tmp` or at Player.log's name to a
file outside (no `MAKE_SYM`), a hard link there (`REFER` only within the game's folders), so the
launcher's writes into the game's folder (Player.log, the settings file, the loader mod's copy)
can't be sent outside, and the settings file's temporary file is made new anyway
(`PlayerSettings.Write`); a `.desktop` file through the launcher's folder opening (a file, not a
folder); a program the game wrote, run (as a Workshop item's, which Steam writes executable);
a POSIX semaphore (`sem_open`), shared memory (`shm_open`) and Steam's
`/dev/shm/u1000-ValveIPCSharedObj-Steam` (`/dev/shm` isn't shared). No path from the game
reaches a program start outside: the launcher's `open` takes allowed web pages only, its folder
opening folders only, its restart starts the player; the session bus (the desktop's portal,
`gio launch`, systemd) isn't shared.

## Where it runs

Measured on Linux 6.18 (Landlock ABI 7, Yama 1):

| Environment | Result |
|---|---|
| A plain start (`--game`, the test runs) | works at every level: the menu, a save, the escape probe, a native crash's record and dump, both restarts; Steam through the broker with the offline double as its library, its escapes refused (2026-12-04: `sandbox-check-linux.sh all`, 99 of 99 after the red-team review's fixes) |
| Snap Steam (`snap run --shell steam`) | the rules apply and the watcher answers connects (a native probe: files, programs, sockets, internet refused; the display allowed). That machine (WSL) enforces no AppArmor or seccomp of snapd's, so a desktop's snap confinement was not part of it |
| A Docker container (its default seccomp profile; the Steam Runtime's sniper image) | the rules apply, but the profile refuses `pidfd_getfd`, so the watcher can't answer connects: the launcher's check says so and the sandbox doesn't start there |
| pressure-vessel (the Steam client's own `steamrt3c` runtime, its `run` script) | the game ran sandboxed there: the menu, the fixture save, 2,400 frames, the escape probe all denied but the allowed hosts and the display. Two things were needed and are in the plan: the targets of `/etc`'s links (`ld.so.cache` lives in `/var/pressure-vessel`) and the `LD_LIBRARY_PATH` folders. That runtime is the client's and lacks the C++ library .NET needs; the test lent it the host's. The games' runtime (sniper) was not installed |
| Native Steam (Valve's installer, signed in; Xvfb), started from Steam with the launch option `"…/OniMoono" --sandbox standard -- %command%` | works at Standard and Strict (2026-12-04): the broker's `SteamAPI_Init` (28 interfaces), the game's Steam start and account, its Klei login through Steam's ticket, the menu and a save, `RequestCurrentStats` (a `SetAchievement` of a name not the game's refused by the check), Steam Input's `Init` (no controller), the Workshop's 36 subscriptions read, one item subscribed through the broker, installed by Steam and unsubscribed again, and its file downloaded by Steam and moved into the game's folder by the broker (564 KB, read back). Steam's files (`loginusers.vdf`, `config.vdf`, `registry.vdf`, `steam.token`, `userdata`), its `/dev/shm` IPC, `steam.pipe`, its Unix sockets and local ports refused; the escape probe denied all but the display and the allowed hosts. Steam's command runs the game in its runtime (sniper's entry point); Moono, before it in the launch option, starts the game itself on the host. Descriptors: see [What the red-team review found](#what-the-red-team-review-found) |
| NixOS 26.11 in a virtual machine (`steam-run`, the environment its Steam runs in; `nsncd`; software drawing with OpenGL) | the menu, 600 frames, at Relaxed and Standard with v2026.12.25.01: no crash. Relaxed had no HTTPS: `/etc/ssl/certs` links to `/.host-etc`, which the plan now shares (#235) |
| Flatpak Steam | not measured: no Flatpak on the test machine |

What should hold for the games' runtime, by design: pressure-vessel adds no seccomp filter of its
own and keeps the host's kernel (measured above), and its sockets are named in `DISPLAY` and
`PULSE_SERVER`, which the plan reads; `/run/host` and `/run/pressure-vessel` are readable. Flatpak's own seccomp filter is the
open question: if it refuses `pidfd_getfd` or `process_vm_readv` as Docker's does, the launcher's
check stops the sandbox there with that reason. (The watcher could then make the socket itself
and put it in the game's place, `SECCOMP_IOCTL_NOTIF_ADDFD`, reading the address through
`/proc/PID/mem`; not built.) Flatpak's `/app` and runtime paths are not in the plan yet.

### What was not measured

- With a real Steam: Steam Input with a controller, the overlay's absence on a desktop, an
  achievement unlocked (the probe sets none), lobbies and networking, Steam Cloud's sync of a
  sandboxed game's save, and Steam's Flatpak and snap builds signed in.
- Wayland: the test runs use Xvfb.
- Sound on a desktop's own PulseAudio or PipeWire, heard (see [Sound](#sound) for the versions
  measured in containers).
- NVIDIA's and AMD's drivers on real hardware (the test machine is WSL's GPU).

## Testing

The probes below and the other `ONI_TEST_*` switches are the player's test hooks
([DEVELOPMENT.md](DEVELOPMENT.md), "Test hooks"). Test builds have them, the scripts' and CI's
among them. A release's player doesn't, so a check by hand needs a test build of the player.

- Unit tests: `SandboxTests` (the Linux plan, its folders and sockets, nothing of Steam's in it,
  the policy's Linux folders, Linux's case-sensitive paths, the routes of `xdg-open` and the
  Restarter, a folder shown through FileManager1 only, System V IPC only without a sound server, the sound server through the filter only and the filter's commands and properties) and `SteamBrokerTests` (shared with Windows: the table, the wire, the checks, the
  ring; and Linux's own: the stand-in loaded and jumping through its slots, the Itanium
  function tables, the memfd sent over a socket and its seals, a download moved through its
  folder's descriptor and refused through a link).
- `scripts/sandbox-check-linux.sh` (through runq, kind linux-player; on an Xvfb of its own,
  muted): the game in the sandbox reaches the menu and loads a save at each level; the escape
  probe (`ONI_TEST_SANDBOX_PROBE=1`, `TestSandboxProbeLinux`) is denied everything but the allowed
  hosts and the display; a test mod's unguarded `Process.Start` returns quietly; a native crash
  is recorded and dumped by the watcher outside; App.Restart and Steam's restart start it again;
  the settings file's "sandbox" is ignored and taken out, and an older Moono's trial in the
  policy file changes nothing (`request`); a folder the game swaps for a
  `.desktop` file once the launcher answered is handed to nothing (no file manager on the bus);
  the game can't end its watcher or make a seccomp listener of its own, and ends with the
  watcher (`watcher`), also as an older Linux's Landlock (`oldabi`, ABI 2 by the test switch
  `ONI_TEST_SANDBOX_LANDLOCK_ABI`: no file outside truncated, the watcher signaled and the game
  gone with it); with a sound server (`sound`: PipeWire 1.0.5 and pipewire-pulse in Docker,
  `scripts/sandbox-sound-server.sh`, which also starts PulseAudio 16) the game's own stream and
  the probe's (`TestSandboxSoundProbe`) reach the server through the filter, and the probe can't
  reach the server's sockets, load a module, record or pass `filter.apply` on.
  Steam goes through the broker with the offline Steam double as the broker's library, and the
  probe (`TestSteamProbe`) checks the Steam escapes: Valve's libraries not in the game, a Workshop
  download to the Desktop refused through the export and through the interface's function
  table, an export the table doesn't list refused and told, `CLIENTENGINE_*` and `IClient*`
  lookups null, the ring's pages refused write access (`mprotect`), Valve's own library,
  loaded by the game from its folder, not starting, a stranger's lobby not joined (the
  broker's `LobbyEnter_t`, not allowed, reaching the game's `CallResult` as Steam's would) and a
  message to a stranger not sent, each told.
- `scripts/sandbox-check-linux.sh local`: local saves (`save_files`) at Standard with cloud saves
  off, through the game's own code (`tools/LocalSavesTestMod`, default game tweaks): a colony
  resumed from `save_files` and saved, then loaded again and saved. Each save whole
  (`scripts/save-intact.py`), nothing in `cloud_save_files`, no file refused.
- `scripts/sandbox-check-linux.sh first`: at Strict, a first start with no save folder yet (as
  Landlock ABI 1): the game's start-up check of the save folder passes (`tools/LocalSavesTestMod`
  logs it); a colony's `auto_save` a link to a folder elsewhere: followed, the colony resumed and
  autosaved there; a folder the player can't read: refused, and told by the launcher, with no
  dialog program started in the game.
- `scripts/sandbox-steam-linux.sh` (through runq, kind linux-player): the game at Standard with
  the signed-in Linux test Steam (`HOME=~/steam-linux-test`, its Xvfb on :97), which holds a real
  account, in a fresh temp run home; the probe also tries Steam as the game calls it
  (`TestSteamSignedIn`: the account, achievements, the Workshop, Steam Input, a private lobby)
  and what of Steam's it must not reach (its files, `/dev/shm`, `steam.pipe`), and lists the
  game's descriptors. The account must not change:
  - It doesn't start while the account plays ONI elsewhere (the Steam Web API's
    GetPlayerSummaries, the Windows Steam's `gameprocess_log.txt`), or when the run home isn't a
    new temp folder outside the test client's folders (never its Klei folder or
    `cloud_save_files`).
  - No mod loads: the run home's `mods.json` lists none, and the Workshop is refused, so Steam's
    subscriptions never reach the game. The log shows 0 enabled mods and none installed or
    loaded.
  - The broker refuses the calls on the test's list (`ONI_TEST_SANDBOX_STEAM_REFUSE`, a file
    beside the run home, out of the game's reach) before its table and checks: ISteamUGC,
    ISteamRemoteStorage, stat and achievement writes, screenshots, the inventory, the persona
    name, DLC installs and content marked corrupt.
  - After the run, `scripts/steam-account-guard.py` reads Steam's `workshop_log.txt` and
    `cloud_log.txt`: the same subscription count, no Workshop or Steam Cloud upload or delete for
    457140, and no file of the test client's Klei folder added, changed or removed. Any of them
    fails the check.

  Subscribing to an item through the broker (`ONI_TEST_SANDBOX_STEAM_SUBSCRIBE=ID`) and a
  Workshop download moved into place are not part of it: they need a test account.
