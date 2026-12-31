# The sandbox (Windows)

Linux has the same sandbox, built from Linux's own tools: [SANDBOX-LINUX.md](SANDBOX-LINUX.md).

Moono can run the game in a Windows sandbox: a less-privileged AppContainer (LPAC). It's off by
default. Choose its level on the [Moono launcher](LAUNCHER.md)'s Sandbox page, or for
one start with the launch option `--sandbox off|relaxed|standard|strict`.

On macOS the sandbox is a Seatbelt profile with the same levels and policy file:
[SANDBOX-MACOS.md](SANDBOX-MACOS.md).

## The levels

| Level | Programs and your files | Internet |
|---|---|---|
| Off (default) | not sandboxed | everything |
| Relaxed | sandboxed | everything, directly (the `internetClient` capability: raw sockets, websockets and UDP too); never the local machine or network |
| Standard | sandboxed | the game's sites, [common mod sites](#common-mod-sites) and the policy file's, through the launcher |
| Strict | sandboxed | the game's sites and the policy file's, through the launcher |

At every sandboxed level the game opens only the allowed pages in the browser (Relaxed and
Standard: the game's, the common mods' and the policy file's; Strict: the game's and the policy
file's), and only folders in the game's own folders in Explorer (see
[Opening folders](#opening-folders)). Everything else on this page holds at all three.

The sandbox is for mods. A mod is code that runs in the game with the player's rights. The
sandbox stops the commodity kind of malicious mod: one that starts a program, uses the internet
directly, persists through the Run key, a scheduled task or a service, or reads the player's
files and credential stores. Steam is reached through a broker outside the sandbox that answers
the public Steamworks calls a table allows and checks the risky ones; Steam's internals are out
of reach (see [What still gets through](#what-still-gets-through)).

## What the game can and can't do in it

The game can:

- read and write its own folders: `Documents\Klei\OxygenNotIncluded` (saves, mods, settings; the
  launcher's [Game data folder](LAUNCHER.md#the-game-data-folder) when another is chosen) and
  `AppData\LocalLow\Klei\Oxygen Not Included` (Player.log, Moono's settings); and the log named
  with `--log`, that file alone (#234; on macOS the folder it is in);
- read and write its PlayerPrefs (`HKEY_CURRENT_USER\Software\Klei\Oxygen Not Included`);
- read Moono's player, the game's files and the Workshop's downloads;
- read what every LPAC process reads: Program Files, Windows, the GPU drivers;
- use Steam, through the launcher (see [Steam](#steam));
- reach the hosts the policy allows, through the launcher (see [The network broker](#the-network-broker));
  at Relaxed, the internet itself;
- open the web pages the policy allows in the browser, and its own folders in Explorer, through
  the launcher;
- restart itself (App.Restart, and Steam's `steam://rungameid/457140`), through the launcher.

The game can't (each measured from inside the sandbox):

- start a program, directly (the job's child-process block) or through Windows: WMI's
  `Win32_Process.Create`, the Task Scheduler, the shell's windows (COM), the service manager;
- write the Run key or any other registry key of the user's, or make new ones;
- reach the internet or the local machine directly: DNS, TCP, UDP, loopback (Steam's local ports
  too) are all refused, as AppContainers without the network capabilities are (at Relaxed the
  internet is reached; the local machine and network still aren't);
- have Steam write a file outside its folders, or upload one from outside them, through the
  Steamworks API (see [Steam](#steam));
- read the user's files: Documents (but the game's folder), Desktop, Downloads, browser profiles,
  Discord, `.ssh`, Windows' Credential Manager, `%LOCALAPPDATA%\Steam\local.vdf`;
- send messages or input to other programs' windows, or hook their messages
  (`SetWindowsHookEx(WH_GETMESSAGE)`), across the integrity level;
- read desktops or global atoms (the job's UI limits).

## What still gets through

Stated plainly, so it can be weighed:

- **Public Steamworks calls, by design.** The game is connected to the user's Steam through the
  broker (see [Steam](#steam)), and the calls the table forwards reach it: a mod can read the
  friends list and persona names, set rich presence, make friends-only lobbies, join a lobby a
  friend is in or invited the player to (any lobby with `"steamPublicLobbies": true`), send data
  to lobby members, and subscribe to Workshop items (rate-limited and logged). So a mod can send
  what the game can read to anyone in a lobby it joined: by default, the player's friends and
  whoever is in their lobbies. Each is
  checked as [Steam](#steam) lists. `GetLaunchCommandLine` is forwarded: a mod can read the
  command line Steam started the game with (a friend's join string among it). ISteamHTTP, the
  HTML surface, Cloud files, uploads' creation and every Steam call the table doesn't list are
  refused.
- **Program Files is readable**, as for every LPAC process, and Steam lives there:
  `config.vdf`, `loginusers.vdf`, the `ssfn` files, `userdata` and Steam's logs can be read. So
  can the rest of Program Files and Windows.
- **The screen.** The game can read the screen's pixels (as any program on the desktop can draw
  and read them).
- **The keyboard hook.** A global low-level keyboard hook (`WH_KEYBOARD_LL`) installs from the
  sandbox. Whether it receives keys typed into other programs at medium integrity was not
  measured (Windows' integrity design says it shouldn't).
- **Other windows' titles and text.** The game can find other programs' windows and read their
  titles and text (read only: messages and input to them stay blocked across the integrity
  level), such as a browser tab's or a chat window's title. The job limit that stops it (`JOB_OBJECT_UILIMIT_HANDLES`) also keeps CJK IMEs such as
  Microsoft Pinyin and the Japanese IME from activating in the game (ActivateKeyboardLayout
  fails with error 5), so it is left off.
- **The clipboard.** The game can read the clipboard: the job limit that stops it
  (`JOB_OBJECT_UILIMIT_READCLIPBOARD`) also stops pasting into the game, so it is left off.
- **Allowed hosts.** What the policy allows (Klei's login, items, metrics and news, by default;
  the common mod sites at Standard) any mod may reach too. At Relaxed, any mod reaches the whole
  internet: it can send what the game can read, and download what it likes into the game's
  folders (it still can't run it).
- **The crash watcher reads the game's memory.** For its dumps it parses the game's memory with
  dbghelp and the runtime's own data library (mscordaccore.dll, from Moono's folder, see
  [The crash watcher](#the-crash-watcher)), outside the sandbox. A mod could shape the game's
  memory to hit a bug in either library, and its code would then run in the watcher, outside the
  sandbox.
- **The State Repository.** `lpacAppExperience` lets the game add app execution aliases and
  Start tiles of the user's; the launcher checks for them after the game ([The State
  Repository](#the-state-repository)).
- **Windows' text input server.** `lpacAppExperience` also lets the game connect to ctfmon's
  server (`msctf.serverDefault1`), which every window with text input in the session shares.
  IMEs need it: without it Pinyin turns on but types plain letters, and no other capability or
  grant a launcher can make opens it. In 2019 that protocol let one client act on another's
  window (CVE-2019-1162, since fixed); a new bug in it would lead out of the sandbox. No escape
  through it was found.
- **Windows' brokers and services.** By their permissions, `lpacCom` lets the game reach
  Windows' RuntimeBroker (the broker every app container uses), `lpacMedia` the media session
  service (NPSMSvc), and `lpacAppExperience` 96 Windows Runtime classes of the State Repository
  and the capability access manager; about 200 RPC ports and AMD's graphics driver's pipe accept
  its connection. Each checks what it is asked against the caller. A survey from inside found no
  program start or file write outside the sandbox through them, but it didn't audit each RPC
  interface (see [What the review found](#what-the-review-found-and-the-fixes)).
- **A mod can plant another mod.** The game writes its own mods folder, so a mod in the sandbox
  can add or change a mod there and turn it on. In the sandbox it stays sandboxed. Before you
  turn the sandbox off or loosen it in the launcher, Moono lists every mod added or changed
  during sandboxed play and asks; the original game, started without Moono, runs them without
  asking (see [Mods written in the sandbox](#mods-written-in-the-sandbox)).

Closed since the broker (each was an escape for a mod written for it, measured before):
Steam's internal interfaces (IClient*: a game's launch options set to a command Steam runs, apps
and shortcuts launched, URLs opened), ISteamHTTP's requests from steam.exe, a Workshop download
written outside the game's folders by calling the interface's function table instead of the
export, and a folder swapped for a junction between the check and Steam's write. Valve's
steam_api64 and Steam's client don't load in the game, and the sandbox has none of Steam's
objects, so there is nothing in the game for such a mod to call. Steam's overlay library
(`gameoverlayrenderer64.dll`) does load in the game when Steam starts Moono: it follows
`CreateProcess` into the sandboxed game (measured 2026-12-07 with the user's Steam,
[research/sandbox-overlay.md](research/sandbox-overlay.md#steams-overlay-dll-in-the-sandboxed-game-windows)).
It can't reach Steam from the container, but its code runs there; keeping it out is open.

## What doesn't work in it

- At Standard and Strict: mods that use the internet, unless their sites are allowed (the common
  ones are at Standard; others go in the policy, see below). A refused request fails as an
  unreachable host does, and is logged.
- At Standard and Strict: mods that open raw sockets (not HTTP through .NET): refused. At Relaxed
  they work.
- Mods' direct-IP and LAN multiplayer (ONI Together's LAN mode and its Riptide transport, for
  example): turn the sandbox off. At Relaxed a client reaches a host on a public address but not
  one on the local network (on macOS, both); hosting doesn't work sandboxed.
- Workshop subscriptions: at most 10 a minute, subscribing and unsubscribing together. A mod that
  subscribes to more at once (a multiplayer mod fetching the host's mods, for example) gets the
  rest refused, and logged.
- Remote Play: not measured. Steam's overlay works, through the launcher (see [How the game is
  shown](#how-the-game-is-shown)). Steam Input runs in the broker, outside the sandbox, and its
  state reaches the game through the broker; not measured with a controller yet.
- Programs the game or a mod starts (the game starts none in normal play; Moono's Restarter is
  replaced, see [Restart](#restart)). A refused start returns as a start that started nothing
  (`Process.Start` gives null, or false), never an exception into a mod that doesn't catch one.
- Fast-fail crashes (`__fastfail`, /GS) get no dump through Windows Error Reporting's helper: the
  game can't register it from the sandbox. The crash watcher still records the exit.

The Klei account, items, metrics, news and the game's own crash reports work: their hosts are on
the default list.

## How the game is shown

In the sandbox the launcher, outside it, shows the game: it owns the visible window and its swap
chain, and the game renders into an image the launcher shares with it. Steam's overlay, which
Steam loads into the launcher, then draws over the game, Shift+Tab and F12 included. The design,
the measurements and the prior art: [research/sandbox-overlay.md](research/sandbox-overlay.md).

- **Windows:** the launcher makes a Direct3D 11 texture (an NT handle and a keyed mutex) on the
  game's GPU and duplicates its handle into the game. Vulkan imports it; Direct3D 11 opens it and
  copies its back buffer into it. The launcher copies it into its swap chain and presents.
- **Linux:** the launcher exports Vulkan memory as a descriptor over its socket (and two
  semaphores where the driver shares them) and presents through a swapchain on its window. The
  game then has no display: no X11 socket or `DISPLAY` reaches the sandbox, which closes the X11
  hole of [SANDBOX-LINUX.md](SANDBOX-LINUX.md#what-still-gets-through) for it.
  Without a display, GLFW gives the game one made-up 1920x1080 monitor, so the launcher sends
  its primary monitor's mode, video modes and DPI as the game's window opens, and the game takes
  them for its own: its resolutions, its fullscreen size and the pointer match the real monitor.
  A monitor plugged in or changed later reaches the game at its next start.
- **macOS:** the launcher shares memory (a descriptor, as the Steam ring's), which both sides
  wrap in a Metal buffer; the launcher copies it into its `CAMetalLayer`. The game has no
  display here either, so the launcher sends its main display as on Linux, in pixels: its
  desktop mode and resolutions as Klei's Mac player lists them, and its DPI. On a Retina display
  the launcher's window, sized in points, takes the game's sizes and gives the pointer's
  positions in pixels, so the game renders and shows pixel for pixel, as it does outside the
  sandbox.
- **Input:** the window's events (keys, characters, the mouse, focus, size, the IME's
  composition) go to the game as fixed records; the game's requests (the cursor, the IME's state
  and caret, the window's size and mode, the clipboard on Linux and macOS) come back as fixed
  records the launcher checks before it reads anything more. The launcher never reads the
  game's memory: it makes the shared images itself and only copies them on the GPU.
- **The smooth camera** (Moono Tweaks) runs its display thread in the launcher on Windows and
  Linux, so the map keeps moving while the game's collections stop it: the game sends each
  frame's layers through the shared image and its camera data as a fixed record the launcher
  checks. Pan keys and the wheel move the view in the launcher at once, by the game's bindings,
  which the game sends when they change
  ([tweaks/smooth-camera.md](tweaks/smooth-camera.md#in-the-sandbox)).
- **Exclusive full screen** is a borderless window the monitor's size in the sandbox: no
  display mode is changed. The game's option still offers it and reports a fullscreen window.
- **The game presents itself** (and Steam's overlay isn't available) with OpenGL, which draws
  to the game's own window: chosen in Moono Tweaks or `--renderer opengl`, or Windows' last
  fallback when Vulkan and Direct3D 11 can't start; on Linux also when no Vulkan device shares
  memory by descriptor, or the only one is software (lavapipe) without `--renderer vulkan`; on
  macOS with a renderer other than Metal. The log says why (`sandbox: the game presents its
  pictures itself (…)`). On Windows a failure to share the picture after the start does the
  same.
- **`--sandbox-present-game`** turns it off for one start, for diagnosis: the game presents
  itself, as before. It isn't in Moono Tweaks.
- **Hangs:** the launcher's window keeps answering Windows when the game hangs, so its close
  button asks whether to end the game when the game's window does not answer (as Windows' "not
  responding" box does); the crash watcher writes its hang dump as before.
- **Steam's overlay library** loads in the sandboxed game as well on Windows (Steam follows
  `CreateProcess`; see [What still gets through](#what-still-gets-through)); it can't reach
  Steam from the container. The overlay that draws is the launcher's.

## Preferences and integrations

What of Windows' settings and other programs' integrations still reaches the game in the sandbox.
Each row was measured from inside the game, outside the sandbox and in it at Standard with the
same settings (`scripts/sandbox-audit-windows.sh`: a test GPU preference and compatibility layer
for the staged executable, never the user's own entries; the trace of every refused open, below),
Windows 11 25H2 with an NVIDIA and an AMD GPU, December 2026.

| Setting or integration | In the sandbox | How |
|---|---|---|
| Per-program GPU preference (Settings > Display > Graphics: `UserGpuPreferences`) | works | DXGI reads it in the game; the key's entry for `registryRead` lets it. `GpuPreference=1` picked the AMD GPU and `2` the NVIDIA one, as outside |
| Auto HDR (Moono's option) | fixed | Direct3D reads the executable's `BufferUpgrade` behaviors from `HKCU\Software\Microsoft\Direct3D\OniMoono` in the game, which was refused; now shared to read, with `Direct3D` itself |
| Compatibility layers (Properties > Compatibility: fullscreen optimizations off, DPI override) | works | Windows hands them to the game in its environment (`__COMPAT_LAYER`) when the launcher starts it: `DPIUNAWARE` made the game DPI unaware, as outside. DirectX's database helper can't read the Layers key itself (no entry for the sandbox); whether fullscreen optimizations end up off was not measured on its own |
| Windows' theme, light or dark | fixed | `lpacAppExperience` ([The grants](#the-grants)) |
| Text Services Framework (IMEs, the language bar) | fixed | the same `lpacAppExperience`: without it the game reached no TSF server (`msctf.serverDefault1` refused) and saw 1 input profile of the 30 |
| A CJK IME's composition | fixed | Microsoft Pinyin and the Japanese IME failed to activate for a thread of the game (ActivateKeyboardLayout error 5, E_FAIL) and were accepted outside. The cause was the job's UI limit `HANDLES`, now left off ([What still gets through](#what-still-gets-through)); without it both activate at Strict, with no extra capability (`lpacIME` and `imeSystem` changed nothing). The test drove them through Text Services Framework's keystroke manager, without the focus |
| Keyboard layouts | works | the same layouts as outside |
| High contrast, cursor size and scheme, text and pointer settings | works | from Windows itself (`SystemParametersInfo`, the cursors Windows loaded); `Control Panel` keys are readable through `registryRead`. The arrow cursor's bitmap was the same |
| Text scaling (Accessibility > Text size) | works | readable (`registryRead`); the game doesn't use it |
| Fonts installed for the user (`%LOCALAPPDATA%\Microsoft\Windows\Fonts`) | fixed | the folder had no entry for the sandbox, and the game looked in the container's own LOCALAPPDATA: Moono's font lookup and DirectWrite didn't see them (GDI did). Now shared to read, and handed to the game's font lookup |
| NVIDIA driver profiles (NVIDIA Control Panel, NVIDIA App) | partly fixed | the drivers in the game read `ProgramData\NVIDIA Corporation\Drs` and map NVIDIA's settings section (`Global\{52813408-…}`): both refused. Now the folder and a read-only map of the section are shared, and the Vulkan driver (the default renderer) maps it as outside. The drivers' read-write opens of `nvdrssel.bin` and `nvAppTimestamps`, and the Direct3D driver's open of the section for writing, stay refused. Whether a profile's setting takes effect was not measured (it needs a test profile in the user's driver database) |
| NVIDIA's Direct3D shader cache (`LocalLow\NVIDIA\DXCache`) | not supported | written by the driver for every program; sharing it for writing would let a mod plant cache files other games load. Only the Direct3D 11 renderer uses it |
| AMD driver hotkeys (`HKCU\Software\AMD\HKIDs`) | not supported | the driver writes the key; nothing measured depends on it |
| Audio: the output list, the default device and its changes, spatial sound, exclusive mode | works | the same devices, default and communications devices; device-change notices register; Windows Sonic and exclusive mode answer as outside. The default device was not switched during a run |
| Communications ducking, Game Mode, Game Bar and its recording | not affected | Windows applies them outside the game (the audio service, the Game Bar's own process). The game can't read their keys (`GameConfigStore`, `GameBar`), and nothing in it tried |
| HDR and color: the display's color space and luminance | works | DXGI reports the same for each output |
| The monitor's color profile (`GetICMProfile`) | not supported | fails in the sandbox; the game doesn't use it, and Windows' own color management happens outside the game |
| Controllers through XInput | not verified | no controller was connected. XInput loads Windows' input host, whose broker connection (`CoreMessagingRegistrar`) was refused before `lpacAppExperience` and not after |
| Controllers through DirectInput (other gamepads, joysticks) | not supported | every HID device's open is refused (22 of 22); DirectInput listed 2 devices of 17. No grant or capability for them was found: the devices' own access lists decide, and Windows gives AppContainers devices through its device broker, for packaged apps. The game reads none: GLFW's joysticks stay off, in the sandbox and outside it (controllers go through Steam Input) |
| Steam overlay | works | in the launcher's window, which shows the game ([How the game is shown](#how-the-game-is-shown)); not with OpenGL or `--sandbox-present-game` |
| Remote Play | not measured | Steam's capture would hook the launcher's present, as the overlay does |
| RivaTuner Statistics Server (RTSS, MSI Afterburner's OSD) | not supported | its Vulkan layer (in Program Files) loads in the game, but its shared memory (`RTSSSharedMemoryV2`) has no entry for the sandbox. Sharing it would hand a mod RTSS's own memory, which RTSS reads and its hooks write: RTSS's attack surface |
| NVIDIA overlay and in-game capture (ShadowPlay) | not measured | its capture library (`nvspcap64.dll`, System32) loads in the launcher, which presents the game's pictures, and in the game, where its log and shared objects are refused or not found. Recording the desktop or the window from outside works |
| OBS game capture | not supported (not measured) | OBS loads its hook from `ProgramData\obs-studio-hook`, which gives no entry to LPAC processes (from OBS's source; not installed here). OBS's window and display capture need nothing in the game |
| Discord overlay | not affected (not measured) | the current overlay is a window of Discord's own over the game; the old one injected a DLL from Discord's folder, which the sandbox can't read |

A program outside that wants the game to open one of its objects has to give the sandbox an entry
on it: a stand-in section with the default access list was refused (unqualified and by its full
name), and one with entries for `ALL APPLICATION PACKAGES` and `ALL RESTRICTED APPLICATION
PACKAGES` opened. The sandbox gives no such entries on other programs' objects, but NVIDIA's settings
section to read (above): each is that program's attack surface.

**The trace.** `ONI_TEST_SANDBOX_AUDIT` loads `tools/SandboxAudit` into the game (the test
hooks', in test builds only): it patches ntdll's system calls that open registry keys, files and named objects, and logs
each refused open with the modules on the caller's stack. What the sandboxed game is still refused
(start-up, the menu, loading a save, play), by component, beside the rows above:

- Windows Defender's scan of loaded code (amsi): its policy keys and service; the scan still runs.
- The NVIDIA OpenGL and Vulkan driver: the event log's keys, devices' `Device Parameters`,
  `\\.\NvAdminDevice`, `umdlogs`; the Direct3D driver: `NVIDIA/Ansel` (not found, as outside).
- Windows Error Reporting's helper key (see [What doesn't work in it](#what-doesnt-work-in-it)).
- The shell's counters (`windows_shell_global_counters`), the certificate store's MUI cache,
  `ECCParameters`, the LSA's lookup (`lsapolicylookup`, `LSARPC_ENDPOINT`): nothing measured
  depends on them.
- DirectInput's own keys (`HKCU\Software\Microsoft\DirectInput`).

**Shader caches.** The drivers' caches under `%LOCALAPPDATA%` (NVIDIA's DXCache and GLCache,
AMD's) aren't writable from the sandbox. For Vulkan the drivers keep their cache in the
container's own folder instead (`Packages\<profile>\AC\NVIDIA\GLCache`, `AC\AMD\VkCache`), and
Moono's `vulkan-pipelines.bin` persists there too, so a second sandboxed start is as fast as an
unsandboxed one. Direct3D 11's DXCache isn't kept at all, which costs nothing measurable (35
programs, about 50 ms). The first start with a new profile loads about 1 s slower on Vulkan
while those caches fill. Measured on an RTX 3090 (runq j0014556: load 2.59 s unsandboxed, 3.52 s
on a new profile, 2.60 s on its second start).

## Choosing the level

The policy file decides (see below), and only what runs outside the game writes it: the
[Moono launcher](LAUNCHER.md)'s Sandbox page, or the player in a text editor. The launcher shows
before the game at every start while the sandbox has a level, so a level that doesn't suit the
game is changed there before the next Play.

- The level chosen in the launcher applies from that Play. Choosing it there is the player's own
  act, outside the game, and there is no trial: a mod can't request or lower it. A looser level
  asks first only when sandboxed runs changed programs or mods in the mods folder, listing them
  (see [Mods written in the sandbox](#mods-written-in-the-sandbox)).
- The game's settings file has no say. Moono Tweaks shows the sandbox's row grayed out ("In the
  launcher"). A `"sandbox"` entry in `settings.json` (an older Moono Tweaks', or a mod's) is
  ignored and taken out, with a line in the log.
- A policy file from an older Moono may hold a level on trial (`"probation"`): it is ignored,
  the level is the file's, and the key is left out when the launcher writes the file again.
- `--sandbox LEVEL` decides one start without changing the policy.
- Once off (in the launcher, or `"level": "off"` in the policy file), the next start takes back
  everything of the sandbox's: the folder grants kept between starts, the ledger and the
  AppContainer profile. Moving between the sandboxed levels keeps the folder grants.
- Before deleting Moono (uninstalling), run `OniMoono.exe --sandbox-revoke` (it takes everything
  back the same way, and refuses while the game runs in the sandbox), or turn the sandbox off and
  start once.

When the sandbox can't be set up (a folder whose permissions Moono can't change, for example),
a message with an OK button says why, and the game doesn't start: to play without the sandbox, the
player turns it off in the launcher. It never falls back to an unsandboxed start by itself: the
player chose the sandbox to be safe. The message (a Windows message box; zenity
or kdialog on Linux, a dialog on macOS) is in the player's language with the English text from
Moono's program below it, so a translation can't change what it says: the language is a code
from the game's settings, read only as a `.po` in Moono's own `translations` folder. The setup runs
after the launcher's window closed, so the message is a dialog of its own. When the cause is none
of those Moono knows how to fix, the crash window opens in place of the message, with the log to
report (ARCHITECTURE §7, "The crash window").

**Drives without permissions.** A folder the sandbox needs (Moono's, the game's, the Workshop's,
`Documents\Klei\OxygenNotIncluded` or the launcher's Game data folder, LocalLow's, the policy's) on a drive whose file system keeps
no Windows permissions (exFAT, FAT32: the volume's flags lack `FILE_PERSISTENT_ACLS`) is such a
failure, found before anything is granted. There is no access list to grant on there, and none to
keep the game from the rest of that drive. The message gives the reason in the player's
language: "D:\SteamLibrary\steamapps\common\OxygenNotIncluded is on a drive with the exFAT file
system, which doesn't support Windows permissions, so the sandbox can't be used with it. To use
the sandbox, move it to an NTFS drive." The volume is the one the folder's handle leads to, past
junctions and mounted folders. Test runs (`ONI_HOST_NO_DIALOG=1`) write the message's text to
standard error.

**Files that don't take the folder's grant.** The grant on the game's folder (and Moono's player
folder) reaches what they hold through Windows' inheritance, which misses two kinds of file:

- one whose permissions are protected (inheritance turned off), as a copying tool, a restored
  backup or a program setting its own can leave them;
- one moved in from another folder of the same drive after the grant: a move keeps the
  permissions the file had there. Steam stages an update's changed files in
  `steamapps\downloading` before they replace the game's; moved in, a game update after the
  first sandboxed start leaves them (`Assembly-CSharp.dll`, `Assembly-CSharp-firstpass.dll`)
  without the grant, while the kept grant's check, which reads the folder's own access list,
  still passes. (In the Windows check, a file moved in with PowerShell's `Move-Item` even
  arrived with its inheritance off.)

The game then couldn't read the file and ended with an `UnauthorizedAccessException` as its
assembly loaded (crashes#30). So each start reads the access list of every file and folder in
those two folders (junctions and links left out), after the grants and before the game starts,
and checks that the container's SID, `ALL RESTRICTED APPLICATION PACKAGES` and the capabilities
together may read and run it: the game's 1,836 files and folders in about 40 ms, Moono's 125 in
about 10 ms (measured).
What isn't readable is logged (`sandbox: FOLDER: N of M files and folders not readable in the
sandbox: …`) and granted:

- one that takes its folder's permissions: its permissions are set again as they are, and
  Windows adds what its folder passes on, the grant among them (setting the folder's list again
  doesn't: Windows passes nothing on when that list is unchanged, measured);
- one with protected permissions (or in a folder every LPAC process reads, which has no grant
  to pass on): a grant of its own (`grant file …`), read and run, a folder's passed on to what
  it holds. These are kept like the folder grants and listed in the ledger, kept while the
  folder is shared, and revoked with it.

Then it checks again, and gives what is still not readable a grant of its own. A file still not
readable then (Windows refused the change: its permissions don't let the player's account
change them) is a setup failure, with the message in the
player's language: "D:\SteamLibrary\steamapps\common\OxygenNotIncluded\OxygenNotIncluded_Data\Managed\0Harmony.dll
can't be shared with the sandbox: its permissions don't follow those of its folder, and Windows
didn't let Moono change them. To use the sandbox, reset the permissions of
D:\SteamLibrary\steamapps\common\OxygenNotIncluded and everything in it (in a Command Prompt run
as administrator: icacls "…" /reset /t)." As for any setup failure, the game doesn't start
outside the sandbox unless the player turns it off.

The game checks too, in or out of the sandbox: before its assemblies load it opens each file of
`ScriptingAssemblies.json` (and the few Moono always reads) to read, and one refused (access
denied: its permissions, an antivirus) is a message naming it and an exit with 2, not a .NET
exception. When the game ends before it took the launcher's lines (as it starts), the launcher
appends them to Player.log at the end, so the grants and checks are in the log.

**Documents in OneDrive.** OneDrive's Files On-Demand (and other providers on Windows' Cloud
Files API) keep the files of a synced Documents folder as placeholders, some online-only. The
sandbox works there, measured with a stand-in provider on the same API (`tools/CloudSyncRoot`, at
Strict, Standard and Relaxed; OneDrive itself wasn't installed):

- The launcher's folder grant passes through the placeholders without downloading any: a file
  nothing read stayed online-only and holds the inherited entry, through two starts and the
  revoke.
- The game reads online-only files from the sandbox (the save it resumes, `kplayerprefs.yaml`,
  `mods.json`, a mod's files): Windows asks the provider, which runs outside, and the read waits
  for the download. The provider sees an AppContainer's process.
- New saves are written there, and files the game rewrites (`kplayerprefs.yaml`, `mods.json`)
  become ordinary files the provider uploads.
- A second start keeps the grant (the kept grant's check reads the folder's access list, which
  downloads nothing), and `--sandbox-revoke` takes it back.

A provider that isn't running fails the read of an online-only file, in or out of the sandbox.

**Local saves and Steam Cloud saves.** The game keeps colonies in two folders under its own:
`save_files\COLONY` (local) and `cloud_save_files\STEAMID\COLONY` (Steam Cloud, which Steam syncs).
The sandbox grants the game's whole folder, so both work the same, and moving between them is a
rename inside it:

- A new colony goes where the colony destination screen's cloud toggle says, which starts from
  the options' "Save to cloud by default" (`SavesDefaultToCloud` in `kplayerprefs.yaml`); Save As
  and autosaves stay in the colony's folder, wherever it is.
- The load screen's cloud and local buttons move a colony's folder between the two
  (`Directory.Move`), and its "Convert all" buttons move every colony and set that option.
- Each time the load screen lists colonies, a colony with saves in both folders (the same colony
  ID, not the same name) has its local saves moved into the cloud folder: "Found overlapped
  cloud/local saves … moving to cloud". This is the game's own behavior, outside the sandbox too.

Measured at Standard with cloud saves off in the options and the default game tweaks
(`scripts/sandbox-check-windows.sh local`, and the Linux and macOS scripts' `local` cases): a
colony resumed from `save_files` and saved, then loaded again in a second start and saved. Every
save was whole, nothing landed in `cloud_save_files`, and no file was refused.

**Documents elsewhere.** The launcher asks Windows for the Documents folder
(`SHGetKnownFolderPath`, as `Environment.GetFolderPath` does), so a Documents folder redirected
to OneDrive or another drive is the one granted, and the game is handed that same path. The
`local-drive` case runs with the run home's Documents on another drive and passes.
`Documents\Klei\OxygenNotIncluded` itself can't be a junction or link (a setup failure, see
[The launcher](#the-launcher)): move or redirect Documents, not the game's folder, or choose
another folder in the launcher's Game data folder.

**The launcher's Game data folder.** When the player moves the game's data out of Documents
([LAUNCHER.md](LAUNCHER.md#the-game-data-folder)), the grant follows it: the chosen folder gets
the read and write grant in `Documents\Klei\OxygenNotIncluded`'s place, with the same checks (no
junction or link, a drive with Windows permissions; the move itself refuses such a target while
the sandbox is on), and its mods folder is the one the sandbox watches. The choice is read from
`oni-moono\data-folder.json` in `%LOCALAPPDATA%`, which the sandboxed game can't write, never from
`settings.json`, which it can: a mod can't point the next start's grant at another folder. The
folder is always a `Klei\OxygenNotIncluded` folder, so it is never a whole drive or the user's
folder.

**Links in the game's folders.** A junction or link inside the game's folders that points out of
them (a colony's `auto_save` moved to another drive) is followed on every system: at each start
the launcher walks the game's folders (8 folders deep, 20,000 entries, 32 links at most), shares
each link's final target read and write, as the folder holding it, and logs `sandbox: following
link LINK → TARGET (read and write)`. On Windows the target's grant is kept and taken back like a
policy folder's; a target on a drive without permissions (exFAT, FAT32) can't be shared and is
logged as not followed. The game can't make such a link itself (below; macOS's profile refuses a
symbolic link), so each one is the player's; one made while the game runs is followed from the
next start.

## The policy file

`%LOCALAPPDATA%\oni-moono\sandbox\policy.json`. The sandbox is never given that folder, so only
what runs outside it changes the file: the launcher, or the player in a text editor. When it
can't be read (a damaged file), the game doesn't start: the launcher opens, and choosing a level on
its Sandbox page writes a new file and keeps the damaged one as `policy.json.unreadable`. With
`--launcher off` a message says so; `--sandbox LEVEL` starts the game at that level for once.

Blocks stay blocked while the game runs: Moono never asks during play. Allowing a host or a
folder is the player's choice, made outside the game, in the launcher's Sandbox section
([docs/LAUNCHER.md](LAUNCHER.md)) or by editing this file. A mod that needs a site or a folder
works from the next start once it is added.

```json
{
  "version": 1,
  "level": "standard",
  "useDefaults": true,
  "hosts": ["api.example.com", "https://example.org/files/", "*.cdn.example.net"],
  "openHosts": ["example.org"],
  "folders": [
    { "path": "D:\\Music", "access": "read" },
    { "path": "D:\\Screenshots", "access": "read-write" }
  ],
  "steamUnknown": "refuse",
  "steamPublicLobbies": false
}
```

- `level`: `off`, `relaxed`, `standard` or `strict` ([The levels](#the-levels)). A file from
  before the levels has `enabled` instead: `true` reads as `strict` (what it allowed), `false` as
  `off`, and the launcher writes the file again with `level`.
- `useDefaults`: the built-in lists below apply too (false: only this file's, at every level).
- `hosts`: what the game may reach through the launcher. An entry is:
  - a host name, `api.example.com`: https and http on their usual ports;
  - a wildcard for one domain's subdomains, `*.cdn.example.net` (not the domain itself);
  - a URL prefix, `https://example.org/files/`: that scheme, host and port, and paths under it
    (at a `/`: `https://example.org/files` covers `/files/a`, not `/filesystem`). A path with a
    `/` or `\` written as `%2F` or `%5C` is refused: servers read it as a separator, so
    `/files/..%2F..%2Fother` would reach any path of the host.
- `openHosts`: the pages the game may open in the browser, as `hosts`.
- `folders`: more folders for the sandbox, `read` or `read-write`. A folder that holds a program
  (an `.exe`, `.dll`, script or shortcut, in the first 20,000 files) is shared to read only, and
  the log says so: a mod could otherwise plant a program the player runs later. Moono's own
  folders are never written, whatever the file says: `%LOCALAPPDATA%\oni-moono` (this file, the
  block log, the grant ledger, the versioned installs) and Moono's player folder. A folder set to
  `read-write` that holds one (`%LOCALAPPDATA%`, the user's folder, `C:\`), is one, or is inside
  one is shared to read only, and the log says so (`sandbox: refused: FOLDER: not shared for
  writing, it holds Moono's folder ...`): the sandbox's grants are allow entries only, so no folder
  below a shared one can be left out. On Linux the same (Landlock only allows); on macOS a folder
  holding one is still written but for Moono's folders, which the profile's deny rules keep
  ([SANDBOX-MACOS.md](SANDBOX-MACOS.md)). The launcher's Sandbox section adds (by the system's
  folder picker or a typed path), switches and removes them, and says so on a folder set to read
  and write that holds a program, on one that no longer exists, and on a broad one (a whole
  drive, the user's folder, Documents, Desktop, Downloads, AppData): a warning, never a refusal.
- `steamUnknown`: `refuse` (the default) or `forward`: what the Steam broker does with the Steam
  calls its table doesn't list (see [Steam](#steam)).
- `steamPublicLobbies`: public multiplayer lobbies: lobby browsers, and joining players who
  aren't friends. `false` (the default) makes a public Steam lobby a mod creates
  friends-only, and the game joins only lobbies a friend is in or the player was invited to (see
  the Lobbies check in [Steam](#steam)). `true` allows public lobbies and joining any lobby, as
  ONI Together's lobby browser and OniOnline's room list need.

Always allowed: Moono's own update check
(`https://api.github.com/repos/tigin-backwards/oni-moono/releases`), a GET or HEAD of that URL
alone, without an `Authorization` or `Cookie` header. Paths under it take a POST from any GitHub
account (a reaction to a release), and an account's requests count in what GitHub shows it (its
rate limit): either would carry data out.

The default `hosts`, each from the game's code:

| Host | What the game uses it for |
|---|---|
| `login.kleientertainment.com` | the Klei account's login (KleiAccount) |
| `items.kleientertainment.com` | Klei items: the supply closet, gifts (KleiItems) |
| `oni.metrics.klei.com` | the metrics the player agreed to send (KleiMetrics) |
| `motd.klei.com` | the main menu's news (MotdDataFetchRequest) |
| `klei-motd.klei.com` | the news' pictures |
| `games-feedback.klei.com` | the game's own crash reports (KCrashReporter) |

The default `openHosts`: `forums.kleientertainment.com`, `support.klei.com`,
`support.kleientertainment.com`, `accounts.klei.com`, `www.kleientertainment.com`,
`store.epicgames.com`, `www.wegame.com.cn`, and of Steam's sites only the paths the game's buttons
open: `https://store.steampowered.com/app` (the DLC store pages),
`https://steamcommunity.com/sharedfiles/filedetails` (a mod's Workshop page) and
`http(s)://steamcommunity.com/workshop/browse` (the mods, language and scenario screens). The rest
of Steam's sites is left out: their link filter (`steamcommunity.com/linkfilter/?url=`) forwards
to any page.

### Common mod sites

At Standard (and in Relaxed's browser list), from a scan of 2,860 Workshop mods:

| `hosts` entry | What mods use it for |
|---|---|
| `raw.githubusercontent.com`, `gist.githubusercontent.com`, `objects.githubusercontent.com` | files in GitHub repositories and gists, and release downloads (GitHub's redirect for them): mods' version checks (Sgt_Imalas's mods among them) and downloads. These hosts only serve content: what a mod downloads runs in the same sandbox, and they offer no channel to read back what is sent |
| `https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/` (paths under it) | mods that look up Workshop items: their own update checks, mod lists and collections |
| `cdn.steamusercontent.com` | the Workshop files those lookups point to |
| `images.steamusercontent.com` | the Workshop's preview pictures |

`api.github.com`, `github.com` and `gist.github.com` are left out as hosts to fetch: with a token
in a mod, they create gists, issues and files, a way to send the player's data out.

| `openHosts` entry | What mods open |
|---|---|
| `github.com` | a mod's source and issue pages |
| `discord.gg` | a mod's Discord invite |
| `www.patreon.com` | a modder's Patreon page |

## The block log

Every refusal the sandbox sees is told twice:

- **In Player.log**, one line beginning `[engine] sandbox blocked:`:

  ```
  [engine] sandbox blocked: network evil.example by Evil Mod (Workshop 123456, EvilMod): not on the allowlist
      at EvilMod.Updater.Check (EvilMod)
      at EvilMod.Patches.Postfix (EvilMod)
      (all blocks: C:\Users\…\AppData\Local\oni-moono\sandbox\blocked.jsonl)
  ```

  `KIND` is `network`, `browser`, `folder`, `file`, `registry`, `process`, `com` or `steam`;
  `TARGET` the host, path, key, command line or class; `WHO` the mod whose code is first on the stack (its
  title and Workshop ID from its folder under `mods`), or the mod whose DLL made the call (its
  title, then the DLL's name), "Game or Moono" when no mod's code is on the stack, or "Unknown
  caller" when the refusal came from native code. Under it, the stack from the mod's
  first frame (8 frames), or the DLL and the call's offset in it, and on each kind's first line
  the block log's path.
  The log's path hiding applies, as to every line. At start, one line names the block log and
  what it holds.
- **In the launcher's block log**, `%LOCALAPPDATA%\oni-moono\sandbox\blocked.jsonl`, one JSON
  object a line. The launcher writes it; the sandbox has no grant on it. It is a record for
  reading: nothing acts on it. To allow a host or a folder it names, press Allow beside it in the
  launcher's Sandbox section, or add it to the policy file by hand.

  ```json
  {"kind":"network","target":"evil.example","url":"https://evil.example/upload","detail":"not on the allowlist",
   "who":"Evil Mod (Workshop 123456, EvilMod)","mod":"Evil Mod","assembly":"EvilMod","workshopId":"123456",
   "stack":["at EvilMod.Updater.Check (EvilMod)"],"error":null,"time":"2026-12-03T19:30:00.0000000Z"}
  ```

  `kind`, `target`, `detail`, `who`, `mod`, `assembly`, `workshopId`, `stack`, `error` and `time`
  as above; `url` for network and browser refusals. The network's refusals are the broker's own;
  the others come from the game over the launcher's pipe. A record with `repeated` in place of the
  rest counts the refusals of that kind and target left out since the last line.

  What the game sends is untrusted: a mod in the game can send anything over the pipe. The
  launcher keeps only the fields above, writes it as a record of its own, and does nothing else
  with it. `kind` must be one of the kinds above, else it is `other`. Each text is cut (`target`
  and `detail` to 512 characters, `url` to 1,024, `who` to 256), and its control characters,
  line breaks, Unicode line separators and direction marks are replaced by `?`. `stack` keeps
  8 lines at most, and `workshopId` digits only. A record is a few KB at most and always one
  line, in this file and in the launcher's lines in Player.log. `time` and `repeated` are always
  the launcher's.

Each kind and target is told in full 5 times, then counted: one line with the count at most every
10 minutes, in each log. The limiter tells 2,000 kinds and targets apart (each cut to 512
characters). Past them, new targets of a kind are counted together as `KIND (more targets)`, and
past 32 of those, everything new as one count. So a mod that loops, over one target or new ones,
or sends records of its own over the pipe, can't fill either log or grow the launcher's memory.
At 1 MB the block log becomes `blocked.jsonl.1` (one kept).

The mod a record names is who the game says it was: the mod whose code is first on the stack,
as the game in the sandbox found it. A mod can call through another mod's code, or put its own
name aside, so a record can blame a mod that did nothing. Read `who` as a lead, not as proof.

What is seen, and where:

| Kind | Seen at |
|---|---|
| `network` | the broker (every request, every redirect); a raw socket's refusal (SocketException); a mod's own `socket`, `WSASocketW` and `connect`, and at standard and strict its `WinHttpSendRequest`, `InternetOpenUrlW` and `HttpSendRequestW` (below) |
| `browser` | the broker (pages not on `openHosts`) |
| `folder` | the broker (folders to open in Explorer outside the game's folders, or through a junction or link) |
| `file`, `registry` | .NET's exceptions as they are thrown (UnauthorizedAccessException, SecurityException); a mod's own `CreateFileW`, `CreateFileA`, `RegOpenKeyExW` and `RegCreateKeyExW` (below) |
| `process` | `Process.Start`, with its command line (pages, folders and restarts go to the launcher instead); a mod's own `CreateProcessW`, `CreateProcessA`, `WinExec`, `ShellExecuteExW` and `ShellExecuteW` (below) |
| `com` | .NET's COMException with access denied or a class refused (0x80070005, 0x80004015); a mod's own `CoCreateInstance` (below) |
| `steam` | the game: a Steam call the table refuses or the broker's check refuses (named by export, with the mod), a lookup of an interface that isn't public; the broker when Steam doesn't start |

### Refusals in native code (Windows)

A mod that calls Windows itself, with a P/Invoke of its own or from a DLL it ships, raises no
.NET exception when the sandbox refuses it. On Windows the game watches a few of those calls:
`CreateProcessW`, `CreateProcessA`, `WinExec`, `ShellExecuteExW`, `ShellExecuteW`, `CreateFileW`,
`CreateFileA`, Winsock's `socket`, `WSASocketW` and `connect`, `CoCreateInstance`, `RegOpenKeyExW`, `RegCreateKeyExW`,
`WinHttpSendRequest`, `InternetOpenUrlW` and `HttpSendRequestW`. A call refused by the sandbox
(access denied, a child process blocked, `WSAEACCES`, `E_ACCESSDENIED`, or an HTTP call that couldn't connect at a level
without the internet) is told as above. Its `detail` is the function and how it was called:

```
[engine] sandbox blocked: process cmd.exe /c calc by Evil Mod (Workshop 123456, EvilMod): CreateProcessW through a P/Invoke (error 367: The process creation has been blocked.)
    at EvilMod.Native.Run (EvilMod)
[engine] sandbox blocked: file C:\Users\…\Desktop\x.txt by Evil Mod (Workshop 123456, evil.dll): CreateFileW from native code (error 5: Access is denied.)
    at evil.dll+0x1a2b (evil.dll)
```

How they are seen (`src/OniMoono.NativeHost/sandbox_blocks.c`, `Sandbox/NativeBlocks.cs`):

- OniMoonoHost.dll (the native host OniMoono.exe loads) points the runtime's (coreclr.dll's) import of `GetProcAddress` and
  `LoadLibraryEx` at its own functions. The runtime binds every P/Invoke through them, so a mod's
  P/Invoke of one of the functions above is handed a stand-in that calls Windows' function.
- When a DLL loads from the mods folder, its import table, and those of the DLLs it brought from
  there, is pointed at the same stand-ins.
- No code is patched and no trampoline made. The stand-ins are OniMoonoHost.dll's own code. The
  addresses of Windows' functions they call are kept in a page that is read-only, except for the
  moment a newly loaded DLL's functions are added.

Who called decides whether it is told:

- A call from a DLL in the mods folder is that mod's.
- A call from no module (compiled .NET code) is told only when the first managed frame is a mod
  assembly's: the mod's own P/Invoke. .NET's own calls (`File`, `Socket`, `RegistryKey`) are
  told once, as their exceptions are thrown.
- A call from any other module is never told: the game's plugins, the runtime, and Windows' own
  DLLs talking to their services (an RPC to a policy service, a KnownDlls lookup, a read of
  another user's keys). Those refusals are Windows', not a mod's, and are noise.
- Nothing is told on a thread that holds the loader lock (a DLL's `DllMain`, its thread attach
  and detach), from inside a report, or after the game's runtime has ended.

The stand-ins only look. Each calls Windows' function with the same arguments and returns its
result unchanged, with the thread's last error (`GetLastError`, `WSAGetLastError`) as Windows
left it. They allow nothing and refuse nothing. The refusal is the AppContainer's, enforced by
Windows whether the stand-ins see it or not.

Telling is best-effort. A mod's code runs in the game's process and can go around the stand-ins:
call `ntdll` or the kernel directly, find a function's address without `GetProcAddress`, load a
DLL from outside the mods folder, or undo the import tables. It then goes untold, still refused.
Window messages and hooks across the integrity level fail without anything to catch. At
relaxed, a failed HTTP call is a host that didn't answer as often as a refusal, so only the
socket and connect refusals are told there. Linux and macOS have no stand-ins yet; Linux's watcher
tells some native refusals itself.

The cost: the install takes under 1 ms at start. A call through a stand-in that succeeds costs one
extra jump: 20,000 opens of a file took the same time through the stand-in as through Windows'
own `CreateFileW` (about 45 µs each in the sandbox). Only a refused call costs more: a lookup of
the caller, and for a P/Invoke, a stack walk.

The telling never changes what the refused call does: it fails as it would.

## Mods written in the sandbox

The mods folder, `Documents\Klei\OxygenNotIncluded\mods`, is the game's: the sandbox may write
it, and the original game and Moono without the sandbox run what is in it. So a mod in the
sandbox can leave a program there (a new mod's DLL, a changed one, the loader mod's copy) or
enable a mod in `mods.json`, and it runs without the sandbox later. The launcher:

- at each sandboxed start and end, records the folder's program files (their paths, sizes, file
  IDs, write times, NTFS update sequence numbers and the SHA-256 of their first 16 MB; programs as for the policy's folders:
  `.dll`, `.exe`, scripts, shortcuts), its junctions and links (their targets, not followed) and
  the mods `mods.json` enables, in `%LOCALAPPDATA%\oni-moono\sandbox\mods-manifest.json`, where
  the sandbox has no grant. A cloud file that is online-only (OneDrive's Files On-Demand) is
  recorded by its size, ID and time without being opened, so the record downloads nothing; the
  game downloads it when it loads it. A file over 16 MB counts as changed when its first 16 MB,
  its size, its ID, its write time or its update sequence number changed (a write time, and the
  change time, can be set back; the update sequence number can't);
- at the end, logs each program added, changed or removed, each junction or link added, changed
  or removed, and each mod enabled during the run: `sandbox: while the game ran in the sandbox,
  the mods folder: added: Local\X\X.dll (it runs without the sandbox: ...)`, and keeps the run's
  changes in `%LOCALAPPDATA%\oni-moono\sandbox\mods-pending.json` until the player says yes to
  a looser level: each run's are added, so a later run's record doesn't hide them;
- in the question before a looser level chosen in the launcher, lists the changes kept from sandboxed runs, what changed since the last sandboxed
  start, and the Workshop items the game subscribed to in the sandbox, and says these will run
  without the sandbox. Mod titles and paths there
  lose control, bidirectional and line separator characters and are cut to 80 and 160
  characters, so a title can't fake the question's text. A file in a Workshop item's copy
  (`mods\Steam\ID\...`) that is the same as Steam's own download of it
  (`steamapps\workshop\content\457140\ID\...`), or gone where Steam's download has none, is the
  original game's update, not listed;
- checks Moono's own loader mod: a `MoonoLoader.dll` in the game's copy of Moono's Workshop item
  that differs from Steam's download of the same version is put back from Steam's, at each
  sandboxed start and end. A copy of an older version is the original game's to refresh and is
  left, unless its loader changed since the last sandboxed start. Nothing is put back through a
  junction or link anywhere from the game's folder down (`mods`, `mods\Steam`, the item's folder,
  the loader): where the game can make one (macOS), Steam's loader would be written wherever it
  points.

The versioned install never installs Moono from a folder the game writes either (the game's
Documents folder, its mods folder with the game's copy of the Workshop item among them, LocalLow's
folder and the policy's read-write folders): only from Steam's download of the item or a folder a
release's setup gives. An install whose recorded source is the game's copy moves to Steam's copy.

## The State Repository

`lpacAppExperience` (every level: the window frame's visual style and text input need it) also
lets the game write some of Windows' State Repository tables, among them the user's app
execution aliases (`AppExecutionAliasUser`: a command name, such as `wt.exe`, that starts an
installed app) and secondary tiles (`SecondaryTile`: a pinned Start tile that starts an app with
its arguments). A mod could add one there that the player later runs outside the sandbox.

As a backstop the launcher records both tables before the game starts and again once it ended
(about 20 ms each), and logs what changed:

- an alias added while the game ran (a name the user didn't have) is deleted: `sandbox: State
  Repository: app execution alias NAME (app ID) added while the game ran: deleted`;
- a tile added while the game ran is deleted when the State Repository lets the launcher; it
  refuses that to the user too (access denied, measured on Windows 11 25H2), so in practice the
  line says it could not be deleted and to check Start's tiles;
- an alias or tile changed or removed is logged, not put back.

Its limits:

- It runs after the game: what a mod adds exists while the game runs, and stays when the launcher
  is ended before it can check (a crash of the launcher, a power cut).
- It finds additions by comparing, so an app installed while the game runs loses its new alias
  (reinstalling or repairing the app brings it back), and a tile pinned meanwhile is reported.
- It goes through the State Repository's internal Windows Runtime classes, as the game reaches
  them. Their interfaces are checked by ID first; on a Windows build where they differ, nothing is
  called and the log says the State Repository is not checked.
- Other State Repository tables `lpacAppExperience` reaches are not watched.

## What the review found, and the fixes

A red-team review of the sandbox (2026-12) found these, each confirmed by a benign probe
(`tools/SandboxEscapeTestMod`, `scripts/sandbox-check-windows.sh escape`); each probe now fails:

| Found | Fix | The probe, before and after |
|---|---|---|
| The crash watcher loaded `mscordaccore.dll` from the folder of the `coreclr.dll` the game's loader list named, at medium integrity | Only from Moono's own folder, when the mapped runtime is that folder's | loaded the probe's DLL (integrity 0x2000, not in an app container); not loaded |
| The watcher used the record's log path, text, save path, WER value and hidden folders | The launcher's values ([The crash watcher](#the-crash-watcher)) | appended the probe's line to a file outside; nothing appended, the text kept in the watcher's line |
| A `SelectedLanguageCode` naming a path read any `.po` as the sandbox message's text | Codes only, from Moono's folder; English shown too | the message's text from the game's folder; English |
| The container could make a server instance of the launcher's pipe | `0x12019b`, first instance | created; refused (error 5) |
| A mod could leave programs in the mods folder for later runs outside the sandbox | Recorded and named ([Mods written in the sandbox](#mods-written-in-the-sandbox)) | not named; named |
| The versioned install could install from the game's copy of the item | Never from a folder the game writes | (unit test) |
| The game had the launcher's whole environment | Cut to what it needs | (unit test) |
| `store.steampowered.com` and `steamcommunity.com` opened any page | Their buttons' paths only | (unit test) |
| Explorer, opening a folder of the game's, read files the game wrote | Such folders refused | (unit test) |

Measured from inside the sandbox (the escape check, and a survey from the test mod):

- A junction, a symbolic link and a hard link from the mods folder to a folder outside are all
  refused: Windows lets a sandboxed process make a junction only to a folder it can write, a
  hard link only to a file it can write, and a symbolic link not at all. So the launcher's writes
  and grants in the game's folders can't be sent outside through one made in the sandbox.
- COM classes run out of process: by their launch and access permissions, five let the
  container's capabilities in: RuntimeBroker and the per-app RuntimeBroker (`lpacCom`), the media
  session manager, NPSMSvc (`lpacMedia`), and DataExchangeHost and uimgrbroker
  (`lpacAppExperience`). None of the 310 COM and Windows Runtime classes a service serves
  activated from inside without `lpacAppExperience`.
- **With `lpacAppExperience`** (in the game's capabilities since it gave the window its visual
  style), 96 Windows Runtime classes served by services hand their factory to the game from
  inside, at Strict: the app State Repository's (`Windows.Internal.StateRepository.*`: packages,
  app execution aliases, protocols, file type associations, the repository's manager), the
  capability access manager's (`Windows.Internal.CapabilityAccess.*`, camsvc: consent and its
  management, usage history; also `Windows.Internal.AI.Agents.Mcp.*`), and
  `Windows.System.User`. Each service checks its caller again in each method; what those
  methods let a caller with this capability read or change (a consent, a protocol's or an
  alias's registration) was not looked into. That is the largest surface the sandbox opens to
  Windows' services, and it should be audited, or the capability replaced, before the sandbox
  is relied on.
- Named pipes: 2 of 410 opened. `SmartAllocSrv_1`, read and write, is AMD's graphics driver's
  (`atieclxx.exe`); one more with a GUID name answered busy, which means its access check passed.
  What AMD's pipe does with a client was not looked into.
- ALPC ports: 196 of 362 in `\RPC Control` accept a connection. They are COM's per-process ports
  (`OLE...`), RPC's (`LRPC-...`), and the endpoint mapper, Plug and Play (`ntsvcs`), the
  activation kernel and the audio services (`Audiosrv`, `AudioClientRpc`, `AudioDeviceGraph`,
  spatial sound), which every app container uses. A connection only passes the port's own access
  list: each RPC interface on it checks its caller again, and an interface-by-interface audit of
  these was not done. No program start or file write outside the sandbox was found through any of
  them.

### The macOS review, cross-checked

The macOS sandbox's red-team review ([SANDBOX-MACOS.md](SANDBOX-MACOS.md#what-the-red-team-review-found))
found launcher bugs in code Windows shares. Checked here with the escape check's `redteam`,
`swap` and `objects` cases (`scripts/sandbox-check-windows.sh escape`), 2026-12-05:

| Found | Fix | The probe, before and after |
|---|---|---|
| The launcher's folder opening showed a folder named with a class ID (`x.{F02C1A0D-…}`): Explorer shows it as that class's shell folder, here the Network's, which browses the local network as the player | refused, and any folder below one | opened; refused |
| A folder holding a saved search (`.search-ms`) was opened, though Explorer reads it as it reads a search connector | refused, as the other files Explorer reads | opened; refused |
| The launcher's lines in Player.log name what the game gave (a Steam download's path, which the delivery's refusal logs as given): a new line in it started a line of the game's | each line one line (control characters and line separators as spaces) | (unit test) |
| Folder opening: the game can swap the checked folder before Explorer opens it, as on macOS and Linux. Another folder with a saved search, swapped in before the launcher holds the folder, was refused (the check runs again on the held folder), and a junction the game can't make (error 5). But the hold read only attributes, which Windows checks no sharing against: the game renamed the held folder, so it could put a file at its path, which `explorer.exe FOLDER` opens as a double click does | the hold reads the folder too, so it can't be renamed; Explorer only reveals (`SHOpenFolderAndSelectItems`: the folder's first entry selected in it, an empty folder selected in the folder above it), never `explorer.exe FOLDER` | the held folder renamed; refused (the folder above it refused both times) |

What held (probes, refused): a hard link at `settings.json.tmp` or at Player.log's name to a file
outside (error 5: a hard link only to a file the container can write), and a junction there to
`\RPC Control`, the object manager's folder where anyone can make a link naming any file (error 5:
the container makes no junction, to a folder of its own either, as the `swap` case found). So the launcher's writes into the game's folders
(Player.log, the settings file, the loader mod's copy) can't be sent outside, and the settings
file's temporary file is made new anyway (`PlayerSettings.Write`). Named objects: of the 4,444
mutexes, events, semaphores and sections in the session's and the global `BaseNamedObjects`
(Steam running), none of Steam's 71 opened; 36 did, each Windows' own made for app containers
(the text services' `MSCTF.*` and `CTF.*`, the shell's caches, the COM catalog's and the running
object table's, Defender's and the service manager's events) or `FSync*V1`'s.

### The network broker's review

A red-team round on the launcher's pipe and network broker (2026-12-05), with the escape check's
`broker` and `brokercrash` cases (`scripts/sandbox-check-windows.sh escape`, at Strict):

| Found | Fix | The probe, before and after |
|---|---|---|
| A header's value with a line break was sent as it was: .NET's handler writes a value added without validation unchanged, line breaks too. A blank line in one ended the request and began a second, to any path of the allowed host on the same connection (GitHub's API answers both), so the update check's URL reached all of `api.github.com` at every level, `POST /gists` with a token in a mod among it; a `Host` line could also front another site on the same servers (GitHub Pages through `raw.githubusercontent.com`) | a header whose name or value holds a line break or NUL is refused, as is a request the launcher can't read | sent (status 200); refused |
| The update check's entry was a prefix: a POST under it (`/releases/ID/reactions`) reached GitHub, which takes one from any account | a GET or HEAD of that URL alone, with no account | sent (status 401, GitHub asking for an account); refused |
| A prefix entry held only for .NET's reading of the path: `https://steamcommunity.com/sharedfiles/filedetails/..%2F..%2Flinkfilter/?url=…` is under the Workshop's path to .NET, and Steam's link filter to Steam's server, which goes on to any page (the browser, and Steam's overlay through `ActivateGameOverlayToWebPage`) | a prefix refuses `%2F` and `%5C` in the path | opened; refused |
| Steam's overlay (`ActivateGameOverlayToWebPage`) gets the game's text, not .NET's reading of it: a browser drops tabs and line breaks from a URL, so `/sharedfiles/filedetails/.<tab>./.<tab>./linkfilter/` was under the Workshop's path to the check (`.%09.`) and Steam's link filter to the overlay | a page with whitespace, a control character or `\` is refused | (unit test: passed; refused) |
| A request the launcher couldn't read (an empty method, a header without a name) threw an exception the pipe's thread didn't catch, which ends the launcher, and the game with it (its own grants then wait for the next start's revoke; Linux's and macOS's launchers had the same filter) | answered as a bad request; the pipe's threads catch everything | (unit test: ArgumentException, NullReferenceException); answered, the launcher still answers |

What held: a URL with user information (`https://allowed@evil`) is refused, `%2e%2e` segments are
taken out by .NET before the check (`/releases/%2e%2e/…` is checked as the path it leads to, and
GitHub's API doesn't read `%2F` as a separator), an IDN or a trailing dot is compared in its
ASCII form, a redirect is checked again, and the network handler sends no credentials of the
player's (no default credentials, no cookies). Fronting through the other allowed hosts' servers
was refused by them (CloudFront: 421, Akamai: 400 and 403).

## How it's built

### The launcher

`OniMoono.exe` started with the sandbox on is the launcher (`src/OniMoono.Host/Sandbox/SandboxLauncher.cs`),
at the player's own (medium) integrity. Program.Main reaches it after the launch step (Steam,
the game's folder, the installed version) and the settings, before the log opens. It:

1. Takes a mutex (`Local\OniMoono.Sandbox.Running`): a second start while the game runs in the
   sandbox says so and ends.
2. Makes or reuses the AppContainer profile `OniMoono.Sandbox` (a test run's: one per run home).
3. Resolves the real folders (Documents, LocalLow; a test run's run home), makes the game's two
   folders and its PlayerPrefs key when missing. Either of the game's two folders that is a
   junction or link is a setup failure: a mod could have made it in an earlier start, and the
   grant would follow it.
4. Revokes what the ledger (`%LOCALAPPDATA%\oni-moono\sandbox\grants.json`) lists that this
   start doesn't keep, writes the ledger again, then grants (below), each logged. A folder grant
   kept from an earlier start is checked, not made again. A grant that fails is a setup failure,
   but a preference's, which is logged and left out. Before that it applies Auto HDR's registry
   entries for the game's executable (the game can't), as the grants are planned after them:
   they share the Direct3D key those entries make.
5. Records the mods folder and checks the loader mod's copy
   ([Mods written in the sandbox](#mods-written-in-the-sandbox)).
6. Starts the Steam broker (see [Steam](#steam)), then serves its pipe
   (`\\.\pipe\oni-moono-sandbox-RANDOM`). The container may read and write it (`0x12019b`: not
   `FILE_APPEND_DATA`, which on a pipe is the right to make a server instance of it); the user
   has full access; low integrity may write. The first instance is made with
   `FILE_FLAG_FIRST_PIPE_INSTANCE`, and each next one before a connected one is handed over (the
   Steam broker's lasting connections too), so the name is always the launcher's. Only the
   running game's process is answered.
7. Starts the game: `OniMoono.exe` with the same arguments and an environment of the
   launcher's cut to what Windows, the runtime, Steam and Moono read (Windows' own variables,
   `ONI_*`, `DOTNET_*`, `COMPlus_*`, Steam's for a game it starts but the account name, the
   graphics drivers' and layers'; `SandboxEnvironment`), so a token in the player's shell stays
   out. Suspended, in the container (LPAC:
   `PROC_THREAD_ATTRIBUTE_ALL_APPLICATION_PACKAGES_POLICY` opted out), with the capabilities
   `registryRead`, `lpacCom`, `lpacMedia`, `lpacServicesManagement` and `lpacAppExperience` (at Relaxed also
   `internetClient` and `lpacIdentityServices`), the child-process block,
   and only the crash watcher's handles (and its standard output, when that is a pipe or a file)
   to inherit. It joins a job that ends it when the launcher's handle closes (the launcher's end
   ends it), that sets no error dialog on an unhandled exception, and that has the UI limits
   `GLOBALATOMS | DESKTOP` (0x60). Then the crash watcher, and the
   game runs.
8. Waits. A game that said it is ending (an unhandled exception) and still runs 30 s later is
   ended. A game that asked to restart is started again (at most 20 times).
9. Records the mods folder again and logs what changed in it during the run, checks the loader
   mod's copy again, revokes the start's own grants (each checked: no entry of the container's
   left), keeps the folder grants in the ledger, and appends its lines to Player.log.

Why the capabilities: `registryRead` for time zones and Vulkan's driver lookup; `lpacCom` for
COM, which the sound uses; `lpacMedia` and `lpacServicesManagement` for the sound device's
change notices, without which FMOD doesn't start (since #219 the game then starts, sound
included when the device opens: [sound-fallback](tweaks/sound-fallback.md)); `lpacAppExperience` for the window's visual
style (below), which also lets the game reach Text Services Framework (IMEs). At Relaxed, `internetClient` for the internet
and `lpacIdentityServices` for TLS in the game (without it Windows' TLS, SChannel, doesn't load:
"the requested security package does not exist").

Why the UI limits are 0x60, not 0x63: `READCLIPBOARD` (0x2) also stops the game's own paste,
and `HANDLES` (0x1) keeps CJK IMEs from activating (see [What still gets through](#what-still-gets-through)).

### The grants

To the container's SID alone, never to anyone else. The folders' are kept between starts; the
rest are made at each start and taken back when the game ends.

| What | Rights | Why |
|---|---|---|
| Moono's player folder | read and run, inherited | the executable, runtime and Moono's assemblies |
| the game's folder | read and run, inherited | the game's files (none when every LPAC process reads it: Program Files) |
| the Workshop's downloads (`steamapps\workshop\content\457140`) | read and run, inherited | subscribed mods (none when every LPAC process reads it and each item's folder: an item's folder can lack the entry for them) |
| `Documents\Klei\OxygenNotIncluded` (or the launcher's Game data folder) | modify, inherited | saves, mods, `kplayerprefs.yaml` |
| `AppData\LocalLow\Klei\Oxygen Not Included` | modify, inherited | Player.log, Moono's settings |
| `--log`'s file, outside the folders above | modify | the log |
| the policy's folders | read and run, or modify | the player's choice |
| `HKEY_CURRENT_USER` itself | read its permissions | opening any key under it opens it first |
| `HKCU\Software\Klei\Oxygen Not Included` (made first) | full | PlayerPrefs |
| the session's theme sections | map for reading, through the `lpacAppExperience` capability (no entry made) | the window's visual style (below) |
| `HKCU\Software\Microsoft\Direct3D`, and its `OniMoono` key | read, when they exist | Direct3D's per-program behaviors: Auto HDR's ([Preferences and integrations](#preferences-and-integrations)) |
| `%LOCALAPPDATA%\Microsoft\Windows\Fonts` | read and run, inherited, when it exists | the fonts installed for the user |
| `ProgramData\NVIDIA Corporation\Drs` | read and run, inherited, when it exists | NVIDIA's driver profiles |
| NVIDIA's settings section (`\BaseNamedObjects\{52813408-3561-4705-820a-2b3b78be92ba}`) | map for reading | the driver's profiles in memory |

Nothing of Steam's is granted: the broker, outside the sandbox, talks to Steam. The last four
rows are the preferences': each is left out when what it names doesn't exist, and one that can't
be granted is logged (`sandbox: not shared:`) and the game starts without it. None of them is a
folder Steam may upload from or write to. What a mod gains from them: the Direct3D behaviors
Windows and Moono set for programs (other programs' names among them), the user's font files,
and NVIDIA's profile settings, all to read. NVIDIA's folder and section give everyone full
control already; the sandbox gets read only, so it can't change a profile another program loads.

**The visual style.** Windows keeps the current theme in sections in the session's namespace
(`\Sessions\N\Windows\ThemeSection`, and `Theme<number>` for each theme loaded), which every
process maps to draw its windows. Their access lists give map-read and query to the user's logon,
to every AppContainer (`ALL APPLICATION PACKAGES`) and to the `lpacAppExperience` capability, not
to `ALL RESTRICTED APPLICATION PACKAGES`. Without it the game's window had the classic (Windows
2000) frame: `IsThemeActive` false, `OpenThemeData` failing, DWM not drawing the frame. A grant to
the container's SID can't replace it: Administrators own the sections and the user may only read
them (the launcher's open for changing the list is refused), and a theme changed while the game
runs makes a new section. So the capability, and what it opens was measured (Windows 11 24H2:
the objects, registry keys and files whose access list names it, of those the user can read):

- the theme sections: map for reading, query;
- `HKCU\Software\Classes\Local Settings\...\AppModel\Repository\Packages`: read, the installed
  Store apps' names, applications, and file and link associations;
- `Microsoft\Windows\Caches\*.db` in ProgramData and the user's LocalAppData: read, the shell's
  caches of the same apps.

No entry gives it any write. A mod with it can read the current theme and which Store apps are
installed. Services that check the capability themselves aren't seen by the scan; the escape
probe runs with it (start a program, WMI, the Task Scheduler, the shell's windows, the Run key,
the network: all still denied).

**Folder grants are kept.** A folder grant is set with Windows' inheritance, which passes it to
every file in the folder: about 4 s for 60,000 files each way (measured), at start and at the
end, every start. So folder grants stay after the game exits, and the next start skips both. An
entry for the container's SID gives nothing to anyone else: only a process in this AppContainer
has that SID, and the launcher starts the only one. Each start checks every kept folder: the
container's own entries on it must be exactly the one allow entry it made (same rights, same
inheritance). One changed, removed or doubled is made again; one the plan no longer has (a folder
taken out of the policy, another player folder after an update) is revoked. The files in Moono's
and the game's folder are checked after that ("Files that don't take the folder's grant" in [Choosing the level](#choosing-the-level)).

**Revoke.** The start's own grants (the keys) are revoked when the
game ends: the container's own allow and deny entries, nobody else's, no inherited one
(`Acl.Revoke`), counted again after. The ledger lists the kept folders and the start's own grants,
written before the first grant. A launcher that died (killed, a power cut) leaves its own grants
in it, and the next start revokes them first. Grants an earlier version made on Steam's process
and objects are revoked the same way; ones whose object is gone count as revoked.
Turning the sandbox off, or `--sandbox-revoke`, revokes everything the ledger lists, kept folders
too, deletes the ledger and the AppContainer profile.

### Steam

The sandboxed game never loads Valve's `steam_api64.dll` or Steam's client. Steamworks.NET's
`steam_api64` is bound to Moono's stand-in (`moono_steam_api64.dll` in Moono's player folder:
`SteamStandIn`), and Steam runs in the launcher, the broker (`SteamBroker`): it loads the game's
own `steam_api64.dll` (nothing in the game's folder is changed), starts it as app 457140, takes
its callbacks by manual dispatch, and answers the stand-in over the launcher's pipe (the same
pipe: the container's SID, the game's process ID checked). A test run's `--native-override
steam_api64=…` double is the broker's library in place of Valve's (only in a test run; see below).

Linux and macOS run the same broker in their launchers, with the same table, checks, wire, ring
and version gate: their stand-ins are `libmoono_steam_api.so` (ELF, x86-64) and
`libmoono_steam_api.dylib` (Mach-O, arm64, signed ad hoc), bound for Steamworks.NET's
`steam_api`, and Valve's library there is the game's `libsteam_api.so` or `libsteam_api.dylib`
(a test run's double: `--native-override steam_api=…`). What differs (the shared memory sent as a
descriptor over the launcher's socket, the function tables in the Itanium C++ ABI's order, a
download moved through its folder's descriptor) is in [SANDBOX-LINUX.md](SANDBOX-LINUX.md#steam)
and [SANDBOX-MACOS.md](SANDBOX-MACOS.md#steam).

The stand-in exports each of the 930 functions the game's Steamworks.NET binds (generated by
`tools/SteamBroker/gen.py` from Steamworks.NET's bindings and the SDK's `steam_api.json`). Each
export is one of four, from a reviewed table, `src/OniMoono.Host/Sandbox/Steam/steam-exports.json`:

| Class | What happens | How many |
|---|---|---|
| `forward` | the broker calls Valve's export: read-only lookups, lobby reads, rich presence cleared… | 59 |
| `check` | the broker checks the call first (below), then calls it | 61 |
| `local` | answered in the game: the pipe and user handles, interface lookups, callbacks, Steam Input's per-frame state, received network messages, Steam's state at start | 58 |
| `refuse` | never called: zero (false, null, no handle), and a `steam` block naming the export and the mod | 179 listed, and every export not listed: 752 in all |

The table, one line an export:

```json
"SteamAPI_ISteamFriends_GetPersonaName": ["forward", "read-only"],
"SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation": ["check", "path canonicalized by the broker …"],
"SteamAPI_ISteamUserStats_ResetAllStats": ["refuse", "Klei's debug reset only; a mod could wipe the player's achievements"],
```

and `callbacks`, the callback IDs the broker passes to the game (35: the ones the game and mods
register, and Steam's connection, overlay and Steam Input notices). Callbacks not listed (Steam's
internal ones, HTTP's, authentication tickets', relay status) are dropped; a call's result passes
when the call was the game's.

**Allowing an export** is a one-line change of its row to `forward` (or `check` with a check
added in `SteamChecks`), in a Moono build. The table is built into Moono, so a mod can't change
it. The policy file's `"steamUnknown": "forward"` forwards every export the table doesn't list
(those whose pointers the stand-in can carry); the default is `"refuse"`. The table's own
refusals stay refused either way (ISteamHTTP, the HTML surface, ISteamClient beyond the public
interfaces, game servers, the stats reset), and so do these, which act as the player beyond the
game:

- chat: `ReplyToFriendMessage`, `SendClanChatMessage`, `SetListenForFriendsMessages`, and
  `SetPersonaName`;
- the Workshop as an author: `CreateItem`, `StartItemUpdate`, `SubmitItemUpdate`, `DeleteItem`,
  and Remote Storage's `DeletePublishedFile`, `PublishWorkshopFile`, `PublishVideo`,
  `CreatePublishedFileUpdateRequest`, `CommitPublishedFileUpdate`;
- Steam Cloud: `FileShare` and `SetCloudEnabledForApp`;
- invites carrying a connect string, which a friend's game starts with:
  `ActivateGameOverlayInviteDialogConnectString`, `InviteUserToGame`, and Remote Play Together's
  `BSendRemotePlayTogetherInvite`;
- `SetInputActionManifestFilePath` and `CheckFileSignature`, paths Steam reads outside the
  sandbox, and `StartVoiceRecording`, the microphone;
- connections and sockets around the broker's peer checks: `ConnectByIPAddress`,
  `CreateListenSocketIP`, `ConnectToHostedDedicatedServer`,
  `CreateHostedDedicatedServerListenSocket`, `CreateListenSocketP2PFakeIP`;
- `SubscribePublishedFile` (a subscription around the rate limit), `CreateBeacon` (a public party
  beacon with a connect string), `RequestStoreAuthURL` (a URL that signs the player in to the
  store) and `ActivateGameOverlayToUser` (overlay dialogs that chat with, add or remove a user).

Connection options (`SteamNetworkingConfigValue_t`, which can hold callbacks: a function pointer
Valve's library would call in the launcher) are carried as counted arrays and pass only through
the broker's option check (`ConnectP2P`, `CreateListenSocketP2P`: a short list of plain values);
an export that takes them is never forwarded unchecked. No other forwarded or checked export
takes a function pointer or a callback: the stand-in can't carry one, so they are refused.

What `"forward"` still opens, for a player who sets it: everything else the table doesn't list,
such as lobby chat (`SendLobbyChatMsg`), voice (`GetVoice`), Steam Cloud's other calls
(`FileWrite`, `FileDelete`), Workshop votes and favorites, the stats and leaderboards, other
networking interfaces, and inventory. Leave it at `"refuse"` unless a mod needs one of these.

Rich presence's `connect` key passes only clearing it or a lobby's `+connect_lobby ID`: Steam puts
`connect` after the game's executable when a friend joins, and the game itself never sets it.
Moono doesn't read its own options after the game's executable either (only Unity's, but for
`-logFile`), with `--` before it or without (`OniMoono %command%`), and `--native-override`
works only in a test run, told by the environment (`scripts/contain.sh`, runq, or
`ONI_HOST_NO_DIALOG=1`; not `--run-home`, since the command line isn't the tester's alone): a
release player ignores it and logs that it did.

**The checks**, in the broker, where the game can't reach them:

- Paths Steam writes or reads as the user: `UGCDownloadToLocation` only into the folders shared
  for writing, the Workshop upload's content and previews and the screenshots only from the
  folders shared with the sandbox (`GrantedPaths`: a full path on this computer's drives, no `..`,
  short names, streams, `\\?\` or UNC prefixes or devices' names, no junction or link below the
  folder). A download goes to the broker's folder (`%LOCALAPPDATA%\oni-moono\sandbox\steam-downloads`)
  and is moved into place when Steam is done, through a handle on the target folder opened
  without sharing its deletion and checked again (a folder swapped for a junction meanwhile is
  refused: the result says access denied). The moved file then gets the permissions its new
  folder hands down, as a file made there would (the sandbox's grant among them), not the broker's
  folder's, so the game can read it. A folder on another drive than the broker's downloads is
  refused.
- Handles the game made: Workshop queries (`CreateQueryUGCDetailsRequest`, at most 1,000 items),
  the files of the items they found (`UGCDownload`, `UGCDownloadToLocation`), the files Steam
  downloaded (`UGCRead`), its listen sockets, poll groups and connections. A connection arriving
  on one of its listen sockets it may read, put in a poll group or close before accepting it.
- Peers: peer-to-peer packets, connections and ISteamNetworkingMessages' sessions and messages
  only with members of a lobby the game is in; packet and message sizes and P2P channels capped
  (messages are read on at most 64 channels); the relay can't be turned off (it hides the player's address);
  connection options from a short list (no callbacks).
- Lobbies: only friends-only, private or invisible ones (a public one is made friends-only unless
  the policy's `"steamPublicLobbies": true`); data and settings only on a lobby the game is in
  (owns, for its type, limit and joinability), within Steam's key and value limits; invites to
  friends. Joining (`JoinLobby`) only a lobby the game made or entered this run, one Steam
  handed it when the player accepted an invite or joined a friend (`GameLobbyJoinRequested_t`,
  `GameRichPresenceJoinRequested_t`'s `+connect_lobby ID`), one named by `+connect_lobby ID` on
  the game's command line, or one a friend is in at the time (their game's lobby); any lobby with
  the policy's `"steamPublicLobbies": true`. Lobby lists (`RequestLobbyList`) still pass, so a
  browser shows strangers' lobbies but can't join them. A refused join still gets its answer, a
  `LobbyEnter_t` that says not allowed, so the mod doesn't wait for one, and a `steam` block
  naming the mod.
- Apps: DLC, license and subscription questions only about the game and its DLCs; the content
  marked corrupt once a session; achievements only the game's.
- Workshop subscriptions: at most 10 a minute, each logged and kept in
  `%LOCALAPPDATA%\oni-moono\sandbox\subscriptions.json` for the question before a looser level,
  which lists them ("subscribed during sandboxed runs") until the player says yes; unsubscribing
  only from a subscribed item; downloads only of subscribed items.
- The overlay: only Steam's documented dialogs, and web pages only on the policy's `openHosts`.
- Lengths and sizes: every string at most 64 KB, everything the broker reads at most 4 MB, every
  buffer it writes at most 16 MB; each array's length counted again from the call's values.

**Interface lookups** are answered in the game: a token for each public interface's version
string (`SteamClient020`, `SteamUGC`'s, …), whose function table holds the stand-in's entry points
in the interface's order, so a call through the table is the export's call. Any other version
string (Steam's internal `CLIENTENGINE_*`, `IClient*`) gets null and a `steam` block, and
`GetISteamGenericInterface` is refused.

**What the game asks every frame** comes from memory the broker shares with the game (a section
whose handle the game gets with map-read access only): a ring of callbacks and call results, the messages
received on the game's connections and peer-to-peer channels (handed to the game as the
stand-in's own `SteamNetworkingMessage_t`, released by the stand-in), and Steam Input's
controllers and action states. The broker pumps Steam every 5 ms. The one value the game writes,
the ring's read position, is on a page of its own (a second section, the only one the game maps
writable). The broker keeps its write position and the controller snapshot's count to itself: it
publishes them and never reads them back. Before each record it checks the read position, unsigned,
against its own write position (at most the ring's size behind it); a position outside that drops
the record, so nothing the game writes becomes an offset or a length in the launcher. Offsets
come from the broker's own position, masked to the ring's power-of-two size.

Both sections are named (a random name) with a security descriptor that grants the user alone,
no app container. An unnamed section has none, so the game could duplicate its own read handle
with write access (measured); with the descriptor that upgrade is refused, as are a writable
view and an open by name (the sandbox's probe tries the first two).

**The version gate.** The stand-in and the table were made for the game's Steamworks.NET 20.1.0
(Steamworks SDK 1.53a) and its `steam_api64.dll` 6.91.21.57: a record of each binding's
signature and the library's exports and version (`steam-record.json`; Linux's and macOS's
builds have their own, `steam-record-linux.json` and `steam-record-macos.json`, with their
Steamworks.NET's bindings and `libsteam_api`'s exports). At each start the launcher
reads the installed game's bindings: one whose signature changed, or one the record lacks, is
refused (a `steam` block: "signature changed since the broker was generated"), and Steam stays on
for everything else; an export the game's library lacks is refused too. `scripts/check-steam.sh`
(in check.sh) fails on any difference in the frozen builds of each system, so the stand-in is made again
([GAME-UPDATES.md](GAME-UPDATES.md)). Steam client updates need nothing: the broker uses Valve's
own `steam_api64` outside the sandbox, so nothing depends on steamclient's internals (the old
handle-duplication through `Steam3Master_*` is gone).

**When Steam isn't there.** When Steam doesn't start in the broker (Steam not running, Valve's
library missing), the game's `SteamAPI_Init` fails, as it does outside the sandbox without Steam
(the game then quits, as the game does). When the broker can't be reached mid-game, every Steam
call returns nothing from then on: fail closed. `ONI_MOONO_SANDBOX_NO_STEAM=1` leaves the broker
out.

The broker ends with the launcher, which ends with the game.

### The network broker

At Standard and Strict (at Relaxed the game reaches the internet itself): AppContainer networking
is all or nothing, and loopback exemptions need an administrator. So the game has no network at
all, and every HTTP request it makes through .NET is sent by the launcher
(`BrokerService`). In the game, `SocketsHttpHandler.SendAsync` and `Send` are replaced
(`SandboxNet`): HttpClient, HttpWebRequest, WebClient and the engine's UnityWebRequest all end
there. The request goes over the pipe with its method, URL, headers and body, and the caller
(the mod on the stack). The launcher:

- refuses a URL the policy doesn't allow, and records it;
- refuses a header whose name or value holds a line break or NUL (it would be sent as it is: a
  second request after the first, or a `Host` of its own), and a request it can't read;
- sends the request itself (TLS is the launcher's), with no redirects of its own: each redirect
  is checked against the policy again, a redirect to a host not allowed is refused, and
  `Authorization` and `Cookie` are dropped when the host changes;
- follows at most the handler's `MaxAutomaticRedirections` (32 at most), and none when the game's
  handler doesn't follow redirects;
- refuses a request body over 64 MB and an answer over 256 MB, and gives up after 100 s by
  default (the game's own HttpClient timeout still applies);
- decompresses, and answers status, headers and body. The game's handler keeps its cookies.

A refused request fails in the game as an unreachable host does (HttpRequestException). Raw
sockets fail: the sandbox has no network capability.

Pages the game opens (`Process.Start` with an http or https URL: Application.OpenURL,
App.OpenWebURL) go to the launcher too, at every level, which opens those `openHosts` allows in
the browser.

### Opening folders

The game's own buttons (the saves', the logs', a mod's folder on the mods screen) and mods' (PLib's
"Manual config", in 593 of the scanned mods; Ony's and Sgt_Imalas's folder buttons) open a folder:
`Application.OpenURL("file:///…")`, `Process.Start(folder)` or
`Process.Start("explorer.exe", folder)` (also `/select,ITEM`). In the sandbox these go to the
launcher (`folder`), which shows the folder in Explorer when:

- it is in one of the game's own folders: `Documents\Klei\OxygenNotIncluded`, LocalLow's, the
  game's folder or the Workshop's downloads;
- the path is plain (`GrantedPaths`, as for Steam above, and no comma: Explorer reads commas as
  its own separators), and no part of it below that folder is a junction or symbolic link;
- it is a folder (for `/select`, the item is shown selected in its folder), and neither it nor a
  folder above it below that folder is named with a class ID (`x.{GUID}`), which Explorer shows
  as that class's shell folder (the Network's, a control panel);
- in the game's Documents and LocalLow folders, which the game writes: it holds, at any depth, no
  file Explorer reads to show it (`desktop.ini`, a shortcut `.lnk`, an Internet shortcut `.url`, a
  shell command file `.scf`, a library `.library-ms`, a search connector `.searchConnector-ms`,
  a saved search `.search-ms`, a pinned site `.website`, a program information file `.pif`, or a
  theme `.theme`, `.themepack`, `.deskthemepack`). Their
  icon paths can point at a share or a WebDAV server, which Explorer reaches as the player,
  outside the sandbox;
- in the Workshop's downloads: none of those files at any depth (an item can ship one, and Steam
  can update an item while it is shown).

The check runs again just before Explorer starts, once the folder is held (below). A file a mod
writes into the folder after that is not caught, and Explorer keeps reading the folder for as
long as its window is open (it shows what is added), so the game can add one then.

The launcher then opens the folder (and the item) without sharing its deletion, so neither it nor
a folder above it can be renamed or swapped for a file or a link while Explorer opens it, and
checks that the handle is a folder, not a link, and that its final path is still under the game's
folder. Explorer only reveals (`SHOpenFolderAndSelectItems`): the item, or the folder's first
entry not hidden, selected in the folder, or an empty folder selected in the folder above it. A
reveal never opens what it shows, so nothing at the path can run, whatever is there by then. A
file is never handed to the shell. Anything else is a `folder` block, and the start returns as
one that started nothing.

The game can swap the folder between the check and the hold: move it away and put another folder
at its path. The check runs again on the folder held, so a folder holding a saved search is
refused. The game can't make a junction (error 5, to a folder of its own too). Until 2026-12-05
the hold read only the folder's attributes, and Windows checks such a handle's sharing against
nothing: the game could rename the held folder (not the folder above it) and put a file at its
path, which `explorer.exe FOLDER`, as the launcher ran it then, would have opened as a double
click does. After Explorer has the folder the hold ends, and the game can do what it can to any
folder Explorer shows (above). `sandbox-check-windows.sh escape` checks the swaps with the
launcher waiting 3 s between its check and the hold.

### The game's side

`SandboxChild` (in the game) reads the launcher's hand-over from `ONI_MOONO_SANDBOX` and:

- answers known folders as the launcher found them (Documents and the profile the user's, local
  and roaming application data the container's own), before anything looks one up: the container
  can't look up known folders, and the log's path hiding needs them;
- skips the launch step, and takes LocalLow and the PlayerPrefs key from the hand-over;
- writes the launcher's lines to Player.log (`hello`), then its own;
- installs the network route, the `Process.Start` route, the block reports and Steam's imports.
- points Harmony's debug log (`HARMONY_LOG_FILE`), which a mod may turn on while it loads, at
  `harmony.log.txt` in the game's log folder: its default, the Desktop, is refused, and the mod
  would then fail to load.

### The crash watcher

The game can't start the crash watcher (§7 of ARCHITECTURE.md, "Native crashes"), so the
launcher does: `moono_crash_child_prepare` (crash.c) makes the shared record, the dump events
and the standard error pipe before the game starts; the game inherits them and adopts them
(`ONI_MOONO_CRASH_CHILD`, `crash_adopt`) in place of starting a watcher. Once the game exists,
`moono_crash_child_watch` starts the watcher for it, outside the sandbox, and puts the watcher's
handle in the record. The watcher writes the crash record to Player.log, the dumps, and shows the
crash window, whose upload runs from there too. The update check is fetched by the launcher
(always allowed).

The record is the game's to write, so in the sandbox the watcher trusts no path in it. The
launcher gives the watcher its own values in a second mapping the game has no handle to
(`moono_crash_child_trust`): Player.log's path (the dumps go beside it), the folder a save must
be in, and the personal folders the log hides. The watcher:

- appends to that Player.log only, and writes, prunes and lists dumps beside it only, opening
  neither through a reparse point at the file; it also turns on Windows' redirection trust
  (`ProcessRedirectionTrustPolicy`, where Windows has it), so it follows no junction a process
  that isn't an administrator made;
- takes the record's fault text up to its own size whatever its length field says, up to the
  first NUL, with control characters and Unicode line separators made spaces, and puts each of
  its lines after `[engine] native crash: `, so the game can't start a line of another kind;
- takes the version, game build, GPU, language and module names cut to their fields, without
  control characters;
- zips or uploads a save only when it is a plain path to a `.sav` file under the game's
  Documents folder, where it really is (its final path); the crash window's zip, upload, "show
  in folder" and dragging use only these paths;
- never deletes the Windows Error Reporting registry value the record names (the game can't
  register one from the sandbox).

The watcher reads the record's text and strings once, after the game's process has ended, into
copies of its own. No other process of the game's can hold the record then: the sandbox starts
none, and the launcher passes none of the game's handles to another process. Even a writer left
over couldn't change a path the watcher uses, as none comes from the record.

Outside the sandbox the game can write anything the watcher can, so the record's paths are used
as before; the text's cut and line rule hold there too.

For a dump, the watcher reads the runtime's data with its data library, `mscordaccore.dll`. It
loads it from its own folder (Moono's player) only, or in the versioned install, where the
watcher is the entry point, from one of the version folders beside it (`player\VERSION`), never
from a path the game names (its loader list, which the game can rewrite). It loads it only when
the image the kernel has mapped where the game says its runtime is (`GetMappedFileName`,
compared by volume and file id) is the `coreclr.dll` of that same folder. Otherwise the dump
goes without the runtime's data. This holds in and out of the sandbox.

A crashed game in the sandbox stayed alive for minutes: the runtime's fatal error goes to Windows
Error Reporting, which can't do its work for an LPAC process and keeps it waiting. So the game
sets `SEM_NOGPFAULTERRORBOX` and runs in a job with `DIE_ON_UNHANDLED_EXCEPTION`, and the watcher
(given the right to end the game, for the sandbox only) ends it once its fatal error's dump is 20 s
old and it still runs, with the fault's code; the record says so. A managed exception that ends
the game tells the launcher first (`exiting`), which ends a game still running 30 s later.

#### Our filter first, and what that does not open

Native faults on any thread reach our unhandled-exception filter, as SimDLL's and other modules'
own filters are set aside (ARCHITECTURE.md §7, "Ours stays the top-level filter"). That changes
which filter in the game's process runs, nothing else:

- **It grants nothing.** No capability, grant, pipe operation or launcher action is added. A mod
  could already call SetUnhandledExceptionFilter in the game's process; keeping ours first only
  decides whose in-process filter runs.
- **The watcher trusts the record no more than before.** More crashes now reach it, through the
  same record: the watcher still uses the launcher's values only (`moono_crash_child_trust`),
  takes the text capped and cleaned, loads `mscordaccore.dll` from Moono's folder only, and opens
  no file the record names. A mod that crashes on purpose, as often as it likes and from any
  thread, with a forged exception record or a corrupted heap, gets a crash record and nothing
  more (the escape check's crash-record and runtime-data probes, run again with this change).
- **The hooks give a mod nothing to use.** They are import table entries pointing at our code,
  which is read-only; there is no trampoline. What they go by (our base, the runtime's, Windows'
  function) is in a page that is read-only once filled. The new export only reads which modules
  asked; none unhooks the filter, stops the watcher or moves the dumps. The load hook runs under
  the loader lock and only reads the new module's headers and rewrites its import entries: it
  loads and runs nothing, from the mods folder or elsewhere.
- **The filter runs on the faulting thread as before.** It is the same filter: it copies the
  fault into the shared record and waits for our formatter thread and the watcher's dump. The
  faulting thread allocates nothing (from the managed heap or any other), takes no lock, and calls
  no mod code, including the filter it set aside (never chained to). Its waits are bounded (10 s
  for the formatter, 60 s for the dump), so a lock a mod's code holds (the loader lock, which the
  formatter's module names take) costs at most part of the record, never the end of the game.
- **Outside the sandbox** the same code runs at medium integrity, and the same holds: a mod's DLL
  can make our filter and the watcher record a crash, and nothing more. (Out there a mod can
  already do anything the player can.)

### Restart

The game's restart (the mods screen, the language) starts `Restarter.exe`, which the sandbox
refuses. In the sandbox, that `Process.Start` sends `restart` to the launcher instead, and the
game quits as before; the launcher starts it again with the same arguments once it has exited.
The DLC screen restarts through Steam (`Application.OpenURL("steam://rungameid/457140")`, then
App.Quit): the same `restart`. Other `steam://` links are refused.

### The GitHub updater

On a [GitHub install](INSTALL-MODES.md#github-install) the launcher serves four more requests
(`BrokerService.IsUpdaterOp`, `Install.UpdaterService`):

- `update`: install Latest, which the launcher resolves itself;
- `use-version` with a version name, or `latest`: switch to it, downloading it when needed;
- `update-cancel`;
- `update-status`: the job's phase, bytes done and to fetch, the failure, and the install's
  versions and pin, which the game's dialogs poll.

They carry version names, never URLs, and are not HTTP requests through the network broker: the
updater's GitHub hosts are never opened to the game, and the broker's entries are unchanged. The
launcher validates every request (a strict release name; installed, or a release whose
`moono-release.json` it fetched from that tag; for this game build) and asks nothing outside the
game, rollbacks included. It writes the pin and the new player folder, which are outside the
game's grants on all three systems. On the `restart` that follows a finished job it ends its run
as on a normal end (grants revoked, log appended), writes `state\switch` and exits with 77, and the
entry point starts the new version. A plain `restart` is unchanged. Any other install answers
`no-updater`.

| The game in the sandbox can't… | Because |
|---|---|
| install anything but a real release for this game build | the launcher resolves Latest itself and fetches each version's `moono-release.json` from its tag |
| write the pin or the install | `state\` and `github\player` are outside its grants |
| point the updater at another URL | the URL is a constant, redirects go only to GitHub's asset hosts, and the tag must have the strict form |
| tamper with the download | it runs in the launcher into a folder the game can only read |
| use the updater for network access | the requests carry a version name, never a URL |

## Testing

The probes below and the other `ONI_TEST_*` switches are the player's test hooks
([DEVELOPMENT.md](DEVELOPMENT.md), "Test hooks"). Test builds have them, the scripts' and CI's
among them. A release's player doesn't, so a check by hand needs a test build of the player.

- Unit tests: `SteamBrokerTests` (the generated stand-in's exports, descriptors and function
  tables; the table's defaults, the policy's `steamUnknown` and the version gate's refusals; the
  wire and its recounted arrays; every check: paths with folders and links of their own,
  including a folder swapped for a link before the download is moved, query handles, lobby
  members, networking messages, lobbies and each way to join one, the refused join's answer,
  apps, subscriptions' rate; the callbacks' filter; the ring and the controller
  snapshot), and `SandboxTests` (the access lists, the plan and its grant list, the revoke, the
  ledger and which grants a start keeps or revokes, the kept grant's check, the folders on drives
  without permissions, files that don't take the folder's grant and their own grants, the policy, its
  levels and the migration from `enabled`, what each level fetches and opens, the question before
  a looser level, the broker with a stand-in network: an allowed host, a blocked host, a redirect
  to a blocked host, the block log; where each `Process.Start` goes, and the folder and Steam path
  checks with folders and links of their own).
- On Windows: `scripts/sandbox-check-windows.sh` (through runq, kind windows): the game in the
  sandbox reaches the main menu and loads a save with its window's frame in the visual style, its probe reaching the game's host and a common
  mod host at Standard, only the game's at Strict, and at Relaxed any host directly but not the
  local machine; a test mod's unguarded `Process.Start("explorer.exe", its mods folder)` opens
  it through the launcher (checked, not shown: `ONI_MOONO_SANDBOX_NO_OPEN=1`) and its refused
  program returns null, without a crash; a native crash in it is recorded by the watcher outside;
  App.Restart and `steam://rungameid/457140` start it again; a second start keeps the folder
  grants and makes again one changed in between; Documents as a cloud sync root (`cloud`, at
  Strict by default, `CLOUD_LEVEL` for another level: `tools/CloudSyncRoot` serves placeholders,
  some online-only, from a backing folder; the game resumes an online-only save and runs an
  online-only mod, served to its AppContainer process (the launcher's record of the mods folder
  doesn't open it), writes a save there, and the grants,
  their check at a second start and the revoke download nothing; the provider then unregisters
  the sync root); local saves (`local`, `local-drive`: "Local saves and Steam Cloud saves"
  above); files that don't take the folder's grant (`inherit`: the game copied into the job's
  stage, a protected `Assembly-CSharp-firstpass.dll` granted on its own, an `Assembly-CSharp.dll`
  moved in from a sibling folder after the first start found though the kept grant's check passed,
  and one whose permissions the user may not change stopping the start with the message);
  each case's own grants are revoked at its end, and `--sandbox-revoke` leaves no grant
  and no test profile; the escapes above (`escape`): the crash record pointed outside,
  the runtime's data library named by the loader list, a server instance of the launcher's
  pipe, links out of the mods folder, a program left in the mods folder (named at the end),
  a language code naming a file of the game's, and the macOS review's cross-check (hard links
  at the files the launcher writes, a junction to `\RPC Control`, folders named with a class ID
  or holding a saved search, other programs' named objects: `scripts/sandbox-objects.ps1` lists
  them outside), and the network broker's review (a header with a line break, a POST under the
  update check's URL, a `%2F` out of an allowed page's path, requests the launcher can't read).
  Steam goes through the broker there with the offline Steam double as the broker's library
  (runq stops a job whose game the user's Steam tracks), and the probe checks the Steam escapes:
  Valve's libraries not in the game, a Workshop download to the Desktop refused through the
  export and through the interface's function table, an export the table doesn't list refused
  and told, `CLIENTENGINE_*` and `IClient*` lookups null, and Valve's own library, loaded by the
  game from its folder, not starting. The runs with the user's Steam ran apart from runq.
  The menu case also sets a GPU preference for the staged executable (`GpuPreference=2`, taken
  back at the end) and checks that DXGI's first adapter is the high-performance one in the game,
  that Text Services Framework offers its text services, and that Direct3D's key and the user's
  fonts are shared.
- e2e's sandbox lane: `scripts/e2e.py --sandbox standard SPEC` (Linux; Windows through
  `scripts/e2e-windows/run.py`) runs ours in the sandbox, compared with the original as usual
  ([The e2e tunnel](#the-e2e-tunnel), [tests/e2e/README.md](../tests/e2e/README.md#the-sandbox-lane)).
  Mod specs and `scripts/mod-sweep.py` run ours there at `standard` by default (`--sandbox off`
  runs them outside it).
- The preferences' audit: `scripts/sandbox-audit-windows.sh` (through runq, kind windows, about
  10 minutes), the game with `tools/SandboxAudit` outside the sandbox and in it, with the test
  settings of [Preferences and integrations](#preferences-and-integrations); its job folder holds
  the trace and the probe's lines of both, and their difference. Every setting it makes is taken
  back, and it compares both keys' values with their state before.
- In CI: `sandbox-exfat.yml` (by hand, on a Windows runner, `scripts/sandbox-exfat-ci.sh`): exFAT
  and FAT32 virtual disks, the Steam library with the game on exFAT, then the run home's
  Documents on exFAT and on FAT32; each start stops before any grant with the drive's reason,
  and `--sandbox-revoke` leaves nothing.

### The e2e tunnel

The e2e specs drive the game through OniMcp (an in-game MCP server) and E2eDriver (our test
mod), each on a port on 127.0.0.1. The sandboxed game can't listen on a port or reach the local
machine, and that stays so: the specs reach the game through the launcher instead, over the
pipe (Windows) or socket (Linux) the game already uses for the network, Steam and the block log.
It is a test hook (`TestTunnel`, `ONI_TEST_SANDBOX_TUNNEL=stdio`): a release's player doesn't
have it, and `scripts/check-release-clean.py` fails a package holding its op or first line.

- **The runner's end** is the launcher's standard input and output, which the runner started it
  with: the launcher takes them at its start (its own lines go to standard error from then on,
  and the game inherits neither). No port, socket or named pipe is made for the tunnel, so
  nothing else on the machine, a browser page included, can reach it.
- **The game's end**: the game (a test build, with the variable) connects to the launcher's pipe
  twice before mods load, with the ops `test-tunnel` (its frames to the runner) and
  `test-tunnel-down` (the runner's to it): one direction a connection, as a synchronous pipe
  handle on Windows runs one call at a time. The launcher passes whole frames between those
  connections and its standard streams, for one game at a time. A launcher without the
  hooks answers the op as any unknown one.
- **OniMcp** loads with its `HttpListener` classes pointed at the hooks' own
  (`TestTunnelHttp`), which take the tunnel's connections in place of a port: one HTTP request
  a connection. Its file is unchanged; the copy in memory is the test game's only.
  **E2eDriver** takes them from the AppDomain's `OniMoono.TestTunnel.E2eDriver`.
- **What the sandbox passes on**: only Moono's own variables (`ONI_*`) reach the game, so
  E2eDriver's settings in other variables (`E2E_DRIVER_TOKEN`, `E2E_GLOBALS_WATCH` …) don't.
  Pages and folders the game asks for are checked by the launcher and not shown
  (`ONI_MOONO_SANDBOX_NO_OPEN=1`).

The sandbox's rules, grants and broker are the same with the tunnel as without it.

