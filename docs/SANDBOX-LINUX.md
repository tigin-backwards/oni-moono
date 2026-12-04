# The sandbox on Linux

**In testing:** Moono Tweaks doesn't show the sandbox's row on Linux yet. It works through the
policy file's `level` and the launch option `--sandbox off|relaxed|standard|strict`, which the
tests and the checks with a real Steam use.

The Linux sandbox has the Windows one's levels, policy file, block log, Moono Tweaks row ("Run in
a sandbox (Landlock)" here) and `--sandbox off|relaxed|standard|strict` ([SANDBOX.md](SANDBOX.md)); this page is what differs. It
is built from Linux's own tools: Landlock (which files the game may use), seccomp (which system
calls it may make) and the game's crash watcher, which stays outside and answers the game's
socket connections.

It needs Linux 5.13 or later with Landlock among its security modules (the kernel's `lsm=` list;
Linux 6.7 or later for its network rules, 6.12 for its scopes), and Yama's `ptrace_scope` at 0 or
1 (the default). The launcher checks; distributions differ in whether Landlock is on, and that was
not surveyed. Where it can't run, the launcher says why and asks whether to start without
it, as on Windows.

## The levels on Linux

| Level | Programs and your files | Internet |
|---|---|---|
| Off (default) | not sandboxed | everything |
| Relaxed | sandboxed | the game's own sockets, every connect checked by the watcher: the internet, never the local machine or network (but the name servers `/etc/resolv.conf` names, on port 53) |
| Standard | sandboxed | no socket of its own to the internet; the game's sites, common mod sites and the policy file's, through the launcher |
| Strict | sandboxed | as Standard, without the mod sites |

## What the game can and can't do in it

The game can:

- read and write its own folder, `~/.config/unity3d/Klei/Oxygen Not Included` (saves, mods,
  settings, Player.log), and its own cache and temporary folders
  (`~/.local/share/oni-moono/sandbox-game`, as `XDG_CACHE_HOME` and `TMPDIR`);
- read Moono's player, the game's files and the Workshop's downloads;
- read the system's folders: `/usr`, `/lib*`, `/etc`, `/opt`, `/sys`, `/proc` (and NixOS's and
  the Steam Runtime's equivalents);
- read a few files of the user's that the game's libraries read: the X server's key
  (`.Xauthority`, `XAUTHORITY`), X and Mesa settings, the sound server's key, Vulkan's layers
  (`~/.config/vulkan`, `~/.local/share/vulkan`), Steam's client libraries and its `steam.pid`;
- use the GPU (`/dev/dri`, NVIDIA's devices, WSL's `/dev/dxg`), sound (`/dev/snd`), game
  controllers (`/dev/input`) and shared memory (`/dev/shm`);
- connect to the display (X11's socket, Wayland's), the sound server (PulseAudio's or PipeWire's)
  and the launcher;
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
  terminal it was started from (TIOCSTI).

## What still gets through

Stated plainly, so it can be weighed:

- **X11.** Any program the X server accepts can read the screen, read the keyboard as you type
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

  On Wayland the compositor gives no client other clients' input or pixels; the game, an XWayland
  program, still sees the other XWayland programs.
- **The sound server.** The game connects to PulseAudio (or PipeWire's PulseAudio service) to
  play sound, and that connection can also record: the microphone, and what other programs play.
- **Steam.** As on Windows: the game is connected to the user's Steam, and Steam's API (ISteamHTTP,
  the Workshop, Cloud) and its internal interfaces answer the sandbox as they answer any game.
  Steam's calls that take a path are checked (see [Steam](#steam)); a mod written against
  Steam's internals can still get past that.
- **The system's files are readable**: `/usr`, `/etc`, `/opt`, `/sys` and `/proc` (other
  processes' command lines, the system's hardware), as for any program. Nothing of the user's
  home folder but the few files above.
- **Shared memory.** `/dev/shm` is read and write for the game (Steam's connection and the sound
  server's need it), so other programs' shared memory files there are too.
- **The environment.** The game inherits the launcher's environment variables (but the session
  bus's, ssh-agent's and the keyring's addresses, which it can't use anyway). A secret kept in an
  environment variable is the game's to read.
- **Allowed hosts**, as on Windows; at Relaxed the whole internet, and datagrams (UDP) the game
  sends with `sendmsg` to an address are not checked: only connects and `sendto` with no
  address are.

## What doesn't work in it

- At Standard and Strict: mods that use the internet unless their sites are allowed, and raw
  sockets, as on Windows.
- GameMode, obs-vkcapture's in-game capture, and anything else that needs the session bus or a
  socket of its own (see [Preferences and integrations](#preferences-and-integrations)).
- Programs the game or a mod starts, as on Windows. Moono's Restarter is replaced (see
  [Restart](#restart)).
- The Steam overlay (preloaded by Steam, `gameoverlayrenderer.so`): its library is readable, but
  it was not measured with a real Steam (see [What was not measured](#what-was-not-measured)).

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
| Input methods (IBus, Fcitx) | through XIM: works | GLFW takes text through the X server's XIM, which IBus's and Fcitx's XIM front ends answer over the display; `XMODIFIERS` passes through. Their D-Bus front ends (`GTK_IM_MODULE`) aren't used by the game, and the session bus isn't shared. The candidate window is the input method's own, outside. Not measured: no input method on the test machine |
| GPU choice, driver settings | as outside | `DRI_PRIME`, `__NV_PRIME_RENDER_OFFLOAD`, `MESA_VK_DEVICE_SELECT` pass through; `/etc/drirc`, `~/.drirc`, NVIDIA's `~/.nv/nvidia-application-profiles-rc` read only; the shader caches go to the game's own cache folder |
| Vulkan layers | load | `/usr/share/vulkan`, `/etc/vulkan`, `~/.config/vulkan`, `~/.local/share/vulkan` read only (measured: Mesa's device-select layer) |
| MangoHud | draws; no logging or `exec` | its layer and `~/.config/MangoHud` (or `MANGOHUD_CONFIGFILE`) read only; its log folder isn't writable, its media info (D-Bus) and `exec` items are refused |
| The Steam overlay | its libraries load | `gameoverlayrenderer.so` (`LD_PRELOAD`) and Steam's `ubuntu12_64` read only, `/dev/shm` shared; whether it draws and talks to Steam needs a real Steam |
| OBS | capture from outside works; the in-game layer doesn't | obs-vkcapture's layer talks to OBS over an abstract socket the sandbox doesn't share (OBS would take what the game sends it). OBS's own window or screen capture (XComposite, PipeWire) runs outside and is unaffected |
| GameMode | off | `gamemoderun` asks gamemoded over D-Bus, which the sandbox doesn't share: the session bus also reaches systemd (`StartTransientUnit` starts any program) and the portal (opens files and URIs), so it stays closed |
| Sound | as outside | PulseAudio's or PipeWire's socket, `~/.config/pulse` (the cookie, client settings) read only; the default sink is the server's to change. Not measured with a sound server (the tests are silent) |
| Controllers | as outside | `/dev/input` (GLFW's joysticks, Steam Input's virtual pads) read, write and ioctl; `/dev/hidraw*` not shared (writing to a HID device can reach its firmware) |
| Accessibility (AT-SPI) | not used by the game | the AT-SPI bus is reached through the session bus; the crash window, which speaks to screen readers, runs outside the sandbox |

## The policy file

`~/.local/share/oni-moono/sandbox/policy.json` (`XDG_DATA_HOME`; for a snap Steam,
`~/snap/steam/common/.local/share/...`), the same format as on Windows. A folder in `folders` is a
full Linux path (`/home/me/Music`); a Windows one is skipped, and the log says so. A folder holding
a program (an executable file, a script, a `.desktop` entry, a library, a Windows program, in its
first 20,000 files) is shared to read only, as on Windows.

The block log is `~/.local/share/oni-moono/sandbox/blocked.jsonl`, as on Windows, with one more
`KIND`: `socket`, a Unix socket the sandbox doesn't share (the session bus, say). Refusals the
game's managed code meets are told in Player.log as they happen, with the mod on the stack. So is
a socket's refusal: the watcher answers every connect, so it sees native code's too (a library's,
a mod's own), and records those in the block log with `"native": true` and in Player.log when the
game ends.

A level turned on or made stricter is on trial, as on Windows
([Probation](SANDBOX.md#probation)): once the game reaches its main menu the launcher asks (zenity
or kdialog) whether to keep it, and waits for the answer even after the game has ended; no answer
keeps it. A trial that ended before the answer is asked about at the next start ("Start without
the sandbox?"), and only a Yes goes back. `--sandbox LEVEL` starts no trial.

Nothing is granted on disk on Linux, so nothing is taken back: the rules last as long as the
game's process. `--sandbox-revoke` says so and does nothing.

## How it's built

### The launcher

`OniMoono` started with the sandbox on is the launcher (`Sandbox/SandboxLinux.cs`), outside the
sandbox. It decides the level as on Windows (its questions are desktop dialogs: zenity or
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
  layers', and Moono's and the runtime's. A token or key in the player's shell stays out, and so
  do `DBUS_SESSION_BUS_ADDRESS`, `SSH_AUTH_SOCK` and the keyring's address.

The game's folder is refused when it is a link. The question before a looser level shows the
English text beside the translation, and lists what changed in the mods folder since the last
sandboxed start (see [Mods written in the sandbox](SANDBOX.md#mods-written-in-the-sandbox)): the
launcher records the folder's programs and enabled mods at each sandboxed start and end, in
`mods-manifest.json` beside the policy, as on Windows.

It waits for the game, starts it again when it asked to restart, ends it 30 s after it said it
was ending (an unhandled exception) if it still runs, and appends its lines to Player.log.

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
  operations don't pass through seccomp) and the terminal's TIOCSTI refused; sockets: Unix (not
  datagram, whose `sendto` could reach any path unchecked) and netlink, and the internet's at
  Relaxed; `connect` and `bind` handed to the watcher (a user notification).
- `no_new_privs`, so nothing the game runs could gain privileges (it runs nothing anyway).

The game applies them or doesn't start (exit 78, the reason on standard error and to the
launcher). A game handed the sandbox's hand-over that finds no rules in place ends too.

### The watcher

The watcher is the game's parent and outside the sandbox. Landlock has no rule for connecting
to a Unix socket by its path, so a sandboxed game could otherwise reach the session bus and have
systemd start a program. So the game's `connect` and `bind` wait for the watcher, which reads the
address and:

- allows the sockets the launcher named: the X display's (`/tmp/.X11-unix/XN` and Linux's
  abstract twin), Wayland's, the sound server's (`PULSE_SERVER`, `$XDG_RUNTIME_DIR/pulse/native`,
  `pipewire-0`) and the launcher's broker; at Relaxed also nscd's and systemd-resolved's;
- allows the internet at Relaxed, but not the local machine or network (loopback, private and
  link-local addresses, multicast), the name servers' port 53 excepted;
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
`createdump` on the game (`PR_SET_PTRACER` lets it) while the game waits. The record, the dump and
the crash window are then the watcher's as outside the sandbox.

### Steam

Steam's client library (`steamclient.so`, loaded from `~/.steam/sdk64`) talks to Steam through
shared memory and semaphores in `/dev/shm` (`u1000-Shm_*`, `ValveIPCSharedObj-Steam`), which the
sandbox shares, and reads `~/.steam/steam.pid`. So it connects without help.

Steam writes and reads paths the game names, as the user and outside the sandbox: a Workshop
download (`UGCDownloadToLocation`) goes wherever the game says. As on Windows, `libsteam_api.so`'s
exports that take a path (`SteamFileCalls`) are replaced, here in its ELF symbol table (what
`dlsym`, and so the game's and any mod's P/Invokes, find): a download only into the game's
writable folders, an upload only from its folders. When they can't be replaced, Steam's library
isn't loaded at all and the game runs without Steam.

### The game's side

`SandboxChild` as on Windows (Linux's folders need no redirection), and `SandboxLinuxChild`: the
rules the native side applied, logged first (`sandbox: applied before the runtime started:
Landlock ABI 7: ...`), and Steam's library to check.

### Restart

App.Restart starts the player's `Restarter` script, and the DLC screen `xdg-open
steam://rungameid/457140`; in the sandbox both ask the launcher, which starts the game again once
it has exited, as on Windows. `xdg-open` with a web page or a folder goes to the launcher too.

## Where it runs

Measured on Linux 6.18 (Landlock ABI 7, Yama 1):

| Environment | Result |
|---|---|
| A plain start (`--game`, the test runs) | works at every level: the menu, a save, the escape probe, a native crash's record and dump, both restarts |
| Snap Steam (`snap run --shell steam`) | the rules apply and the watcher answers connects (a native probe: files, programs, sockets, internet refused; the display allowed). That machine (WSL) enforces no AppArmor or seccomp of snapd's, so a desktop's snap confinement was not part of it |
| A Docker container (its default seccomp profile; the Steam Runtime's sniper image) | the rules apply, but the profile refuses `pidfd_getfd`, so the watcher can't answer connects: the launcher's check says so and the sandbox doesn't start there |
| pressure-vessel (the Steam client's own `steamrt3c` runtime, its `run` script) | the game ran sandboxed there: the menu, the fixture save, 2,400 frames, the escape probe all denied but the allowed hosts and the display. Two things were needed and are in the plan: the targets of `/etc`'s links (`ld.so.cache` lives in `/var/pressure-vessel`) and the `LD_LIBRARY_PATH` folders. That runtime is the client's and lacks the C++ library .NET needs; the test lent it the host's. The games' runtime (sniper) was not installed |
| Native Steam, Flatpak Steam | not measured: no Steam session, no Flatpak on the test machine |

What should hold for the games' runtime, by design: pressure-vessel adds no seccomp filter of its
own and keeps the host's kernel (measured above), and its sockets are named in `DISPLAY` and
`PULSE_SERVER`, which the plan reads; `/run/host` and `/run/pressure-vessel` are readable. Flatpak's own seccomp filter is the
open question: if it refuses `pidfd_getfd` or `process_vm_readv` as Docker's does, the launcher's
check stops the sandbox there with that reason. (The watcher could then make the socket itself
and put it in the game's place, `SECCOMP_IOCTL_NOTIF_ADDFD`, reading the address through
`/proc/PID/mem`; not built.) Flatpak's `/app` and runtime paths are not in the plan yet.

### What was not measured

- A real Steam: `SteamAPI_Init` under the rules (Steam's shared memory, `steam.pid`, the
  `kill(pid, 0)` Steam's client may use to see Steam runs, which Landlock's signal scope
  refuses with EPERM), the overlay, Steam Input, and `UGCDownloadToLocation` writing outside
  the sandbox before the check (the check itself was measured, on the offline Steam double).
- Wayland: the test runs use Xvfb.
- Sound through a real PulseAudio or PipeWire: the test runs are silent (no sound server).
- NVIDIA's and AMD's drivers on real hardware (the test machine is WSL's GPU).

## Testing

- Unit tests: `SandboxTests` (the Linux plan, its folders and sockets, the policy's Linux
  folders, Linux's case-sensitive paths, the routes of `xdg-open` and the Restarter).
- `scripts/sandbox-check-linux.sh` (through runq, kind linux-player; on an Xvfb of its own,
  muted): the game in the sandbox reaches the menu and loads a save at each level; the escape
  probe (`ONI_TEST_SANDBOX_PROBE=1`, `TestSandboxProbeLinux`) is denied everything but the allowed
  hosts and the display; a test mod's unguarded `Process.Start` returns quietly; a native crash
  is recorded and dumped by the watcher outside; App.Restart and Steam's restart start it again;
  a level chosen in Moono Tweaks is on trial and kept at the menu, a trial that ended before the
  answer is asked about again, and the player's No goes back.
