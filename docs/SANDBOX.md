# The sandbox (Windows)

Moono can run the game in a Windows sandbox: a less-privileged AppContainer (LPAC). It's off by
default. Choose its level with Moono Tweaks' "Run in a sandbox (AppContainer)" (General), or for
one start with the launch option `--sandbox off|relaxed|standard|strict`.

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
files and credential stores. It isn't built to stop a mod written against this sandbox and Steam
on purpose: Steam stays reachable, and Steam can be made to reach out or to start programs (see
[What still gets through](#what-still-gets-through)).

## What the game can and can't do in it

The game can:

- read and write its own folders: `Documents\Klei\OxygenNotIncluded` (saves, mods, settings) and
  `AppData\LocalLow\Klei\Oxygen Not Included` (Player.log, Moono's settings);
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
- read the clipboard's owner's windows or other processes' window handles, desktops and global
  atoms (the job's UI limits).

## What still gets through

Stated plainly, so it can be weighed:

- **Steam.** The game is connected to Steam, the user's Steam. Through public Steamworks a mod can
  send data out (ISteamHTTP makes any HTTP request from steam.exe; Workshop uploads, Cloud,
  lobbies), and through Steam's internal interfaces (IClient*), which answer the sandbox as they
  answer any game, it can set a game's launch options to a command Steam runs at that game's next
  start, launch apps and shortcuts, and open URLs. That is an escape for a mod written for it. The
  sandbox accepts it rather than putting a broker in front of Steam's whole API.
- **Program Files is readable**, as for every LPAC process, and Steam lives there:
  `config.vdf`, `loginusers.vdf`, the `ssfn` files, `userdata` and Steam's logs can be read. So
  can the rest of Program Files and Windows.
- **The screen.** The game can read the screen's pixels (as any program on the desktop can draw
  and read them).
- **The keyboard hook.** A global low-level keyboard hook (`WH_KEYBOARD_LL`) installs from the
  sandbox. Whether it receives keys typed into other programs at medium integrity was not
  measured (Windows' integrity design says it shouldn't).
- **The clipboard.** The game can read the clipboard: the job limit that stops it
  (`JOB_OBJECT_UILIMIT_READCLIPBOARD`) also stops pasting into the game, so it is left off.
- **Allowed hosts.** What the policy allows (Klei's login, items, metrics and news, by default;
  the common mod sites at Standard) any mod may reach too. At Relaxed, any mod reaches the whole
  internet: it can send what the game can read, and download what it likes into the game's
  folders (it still can't run it).
- **Steam's file calls, from below the API.** The calls that make Steam read or write a path the
  game names (a Workshop download to a folder, an upload's content and previews, a screenshot)
  are checked in steam_api64 (see [Steam](#steam)). This stops mods that use the Steamworks API
  (Steamworks.NET or steam_api64's exports). A mod written specifically against steamclient's
  internals, or one that calls Steam's interfaces through their function tables instead of
  steam_api64's exports, can still bypass it: the same accepted category as the IClient*
  launch options above. A folder in the game's folders swapped for a junction after the check
  and before Steam writes is not caught either: Steam's download writes later, as the user.

## What doesn't work in it

- At Standard and Strict: mods that use the internet, unless their sites are allowed (the common
  ones are at Standard; others go in the policy, see below). A refused request fails as an
  unreachable host does, and is logged.
- At Standard and Strict: mods that open raw sockets (not HTTP through .NET): refused. At Relaxed
  they work.
- The Steam overlay, Steam Input (controllers through Steam) and Remote Play. Their shared
  objects (`SteamController_*`, `SteamXInput_mem`, `SteamGameStream_PID_mem`, the overlay's
  `GameOverlay_*`, each with `-IPCWrapper`) are made by the game, and in the sandbox they land in
  the container's own object folder, where Steam doesn't look. Links like Steam's connection's
  don't help: those point the game at objects Steam made, and these the game makes itself,
  where the sandbox may not create objects. Measured with Steam connected: the container's
  folder held `SteamGameStream_PID_mem-IPCWrapper` and `SteamXInput_mem-IPCWrapper`, and no
  overlay object (that test game was not started by Steam, which may matter for the overlay). So the
  overlay is off in the sandbox.
- Programs the game or a mod starts (the game starts none in normal play; Moono's Restarter is
  replaced, see [Restart](#restart)). A refused start returns as a start that started nothing
  (`Process.Start` gives null, or false), never an exception into a mod that doesn't catch one.
- Fast-fail crashes (`__fastfail`, /GS) get no dump through Windows Error Reporting's helper: the
  game can't register it from the sandbox. The crash watcher still records the exit.

The Klei account, items, metrics, news and the game's own crash reports work: their hosts are on
the default list.

## Choosing the level

The policy file decides (see below); the game's settings file only asks. Moono Tweaks runs in the
game, where a mod can write the settings file too, so:

- A tighter level chosen in Moono Tweaks (toward Strict) takes effect at the next start.
- A looser one (toward Off) asks at the next start, in a Windows question from the launcher,
  outside the sandbox: "The game asked to change Moono's sandbox from strict to relaxed, which
  lets mods do more. A mod can ask for this too." (for Off: "The game asked to turn off Moono's
  sandbox."). Yes changes it; No keeps the level. A mod can't answer it: the game isn't running
  then, and from the sandbox it couldn't send input to the question anyway. Test runs
  (`ONI_HOST_NO_DIALOG=1`) show no question and keep the level.
- The launcher answers the request either way and takes it out of the settings file; the screen
  shows the level the game runs at.
- `--sandbox LEVEL` decides one start without changing the policy.
- Once off (chosen in Moono Tweaks and confirmed, or `"level": "off"` in the policy file), the
  next start takes back everything of the sandbox's: the folder grants kept between starts, the
  ledger and the AppContainer profile. Moving between the sandboxed levels keeps the folder
  grants.
- Before deleting Moono (uninstalling), run `OniMoono.exe --sandbox-revoke` (it takes everything
  back the same way, and refuses while the game runs in the sandbox), or turn the sandbox off and
  start once.

When the sandbox can't be set up (a folder whose permissions Moono can't change, for example),
the launcher says why and asks whether to turn it off and start the game without it. No starts
nothing. It never falls back to an unsandboxed start by itself: the player chose the sandbox to
be safe, and a silent fallback would take that away.

## The policy file

`%LOCALAPPDATA%\oni-moono\sandbox\policy.json`. The sandbox is never given that folder, so only
what runs outside it changes the file: the launcher, or the player in a text editor. A file that
can't be read leaves the sandbox off, and the log says why.

Blocks stay blocked. Moono has no screen or question for allowing a host or a folder, and won't:
allowing anything is the player's own edit of this file, made knowing what it opens. A mod that
needs a site works once its host is added here by hand.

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
  ]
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
    (at a `/`: `https://example.org/files` covers `/files/a`, not `/filesystem`).
- `openHosts`: the pages the game may open in the browser, as `hosts`.
- `folders`: more folders for the sandbox, `read` or `read-write`. A folder that holds a program
  (an `.exe`, `.dll`, script or shortcut, in the first 20,000 files) is shared to read only, and
  the log says so: a mod could otherwise plant a program the player runs later.

Always allowed: Moono's own update check
(`https://api.github.com/repos/tigin-backwards/oni-moono/releases`).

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
`store.steampowered.com`, `steamcommunity.com`, `store.epicgames.com`, `www.wegame.com.cn` (the
pages the game's buttons open).

### Common mod sites

At Standard (and in Relaxed's browser list), from a scan of 2,860 Workshop mods:

| `hosts` entry | What mods use it for |
|---|---|
| `https://raw.githubusercontent.com/Sgt-Imalas/Sgt_Imalas-Oni-Mods/master/ModVersionData.json` (that file) | Sgt_Imalas's mods' check for newer versions |
| `https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/` (paths under it) | mods that look up Workshop items: their own update checks, mod lists and collections |
| `cdn.steamusercontent.com` | the Workshop files those lookups point to |
| `images.steamusercontent.com` | the Workshop's preview pictures |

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
  title and Workshop ID from its folder under `mods`), "the game or Moono (no mod's code on the
  stack)", or "unknown (no managed caller)" when the refusal came from native code. Under it, the
  stack from the mod's first frame (8 frames), and on each kind's first line the block log's path.
  The log's path hiding applies, as to every line. At start, one line names the block log and
  what it holds.
- **In the launcher's block log**, `%LOCALAPPDATA%\oni-moono\sandbox\blocked.jsonl`, one JSON
  object a line. The launcher writes it; the sandbox has no grant on it. It is a record for
  reading: nothing acts on it. To allow a host it names, add it to the policy file by hand.

  ```json
  {"kind":"network","target":"evil.example","url":"https://evil.example/upload","detail":"not on the allowlist",
   "who":"Evil Mod (Workshop 123456, EvilMod)","mod":"Evil Mod","assembly":"EvilMod","workshopId":"123456",
   "stack":["at EvilMod.Updater.Check (EvilMod)"],"error":null,"time":"2026-12-03T19:30:00.0000000Z"}
  ```

  `kind`, `target`, `detail`, `who`, `mod`, `assembly`, `workshopId`, `stack`, `error` and `time`
  as above; `url` for network and browser refusals. The network's refusals are the broker's own;
  the others come from the game over the launcher's pipe. A record with `repeated` in place of the
  rest counts the refusals of that kind and target left out since the last line.

Each kind and target is told in full 5 times, then counted: one line with the count at most every
10 minutes, in each log. So a mod that loops can't fill either. At 1 MB the block log becomes
`blocked.jsonl.1` (one kept).

What is seen, and where:

| Kind | Seen at |
|---|---|
| `network` | the broker (every request, every redirect); a raw socket's refusal (SocketException) |
| `browser` | the broker (pages not on `openHosts`) |
| `folder` | the broker (folders to open in Explorer outside the game's folders, or through a junction or link) |
| `file`, `registry` | .NET's exceptions as they are thrown (UnauthorizedAccessException, SecurityException) |
| `process` | `Process.Start`, with its command line (pages, folders and restarts go to the launcher instead) |
| `com` | .NET's COMException with access denied or a class refused (0x80070005, 0x80004015) |
| `steam` | the launcher or the game when Steam can't be shared, prepared or reached; a path the game hands Steam outside its folders |

A refusal native code meets (a mod's own DLL calling Windows) raises no .NET exception and is
not seen. Window messages and hooks across the integrity level fail without anything to catch.
The telling never changes what the refused call does: it fails as it would.

## How it's built

### The launcher

`OniMoono.exe` started with the sandbox on is the launcher (`src/OniMoono.Host/Sandbox/SandboxLauncher.cs`),
at the player's own (medium) integrity. Program.Main reaches it after the launch step (Steam,
the game's folder, the installed version) and the settings, before the log opens. It:

1. Takes a mutex (`Local\OniMoono.Sandbox.Running`): a second start while the game runs in the
   sandbox says so and ends.
2. Makes or reuses the AppContainer profile `OniMoono.Sandbox` (a test run's: one per run home).
3. Resolves the real folders (Documents, LocalLow; a test run's run home), makes the game's two
   folders and its PlayerPrefs key when missing, and finds Steam (`ActiveProcess`'s pid, which
   must be `steam.exe`, and `SteamClientDll64`).
4. Revokes what the ledger (`%LOCALAPPDATA%\oni-moono\sandbox\grants.json`) lists that this
   start doesn't keep, writes the ledger again, then grants (below), each logged. A folder grant
   kept from an earlier start is checked, not made again. A grant on one of Steam's objects that
   fails drops Steam (the game runs without it); any other is a setup failure.
5. Applies Auto HDR's registry entries for the game's executable (the game can't).
6. Serves its pipe (`\\.\pipe\oni-moono-sandbox-RANDOM`; read and write for the container's SID
   and the user, low integrity may write; only the running game's process is answered).
7. Starts the game: `OniMoono.exe` with the same arguments, suspended, in the container (LPAC:
   `PROC_THREAD_ATTRIBUTE_ALL_APPLICATION_PACKAGES_POLICY` opted out), with the capabilities
   `registryRead`, `lpacCom`, `lpacMedia`, `lpacServicesManagement` and `lpacAppExperience` (at Relaxed also
   `internetClient` and `lpacIdentityServices`), the child-process block,
   and only the crash watcher's handles (and its standard output, when that is a pipe or a file)
   to inherit. It joins a job that ends it when the launcher's handle closes (the launcher's end
   ends it), that sets no error dialog on an unhandled exception, and that has the UI limits
   `HANDLES | GLOBALATOMS | DESKTOP` (0x61). Then the Steam links, the crash watcher, and the
   game runs.
8. Waits. A game that said it is ending (an unhandled exception) and still runs 30 s later is
   ended. A game that asked to restart is started again (at most 20 times).
9. Revokes the start's own grants (each checked: no entry of the container's left), keeps the
   folder grants in the ledger, and appends its lines to Player.log.

Why the capabilities: `registryRead` for time zones and Vulkan's driver lookup; `lpacCom` for
COM, which the sound uses; `lpacMedia` and `lpacServicesManagement` for the sound device's
change notices, without which FMOD doesn't start; `lpacAppExperience` for the window's visual
style (below). At Relaxed, `internetClient` for the internet
and `lpacIdentityServices` for TLS in the game (without it Windows' TLS, SChannel, doesn't load:
"the requested security package does not exist").

Why the UI limits are 0x61, not 0x63: `READCLIPBOARD` (0x2) also stops the game's own paste.

### The grants

To the container's SID alone, never to anyone else. The folders' are kept between starts; the
rest are made at each start and taken back when the game ends.

| What | Rights | Why |
|---|---|---|
| Moono's player folder | read and run, inherited | the executable, runtime and Moono's assemblies |
| the game's folder | read and run, inherited | the game's files (none when every LPAC process reads it: Program Files) |
| the Workshop's downloads (`steamapps\workshop\content\457140`) | read and run, inherited | subscribed mods (none when every LPAC process reads it and each item's folder: an item's folder can lack the entry for them) |
| `Documents\Klei\OxygenNotIncluded` | modify, inherited | saves, mods, `kplayerprefs.yaml` |
| `AppData\LocalLow\Klei\Oxygen Not Included` | modify, inherited | Player.log, Moono's settings |
| the policy's folders | read and run, or modify | the player's choice |
| `HKEY_CURRENT_USER` itself | read its permissions | opening any key under it opens it first |
| `HKCU\Software\Klei\Oxygen Not Included` (made first) | full | PlayerPrefs |
| `HKCU\Software\Valve\Steam\ActiveProcess` | read | Steam's process and client library |
| `steam.exe` | wait, limited query | Steam's client checks Steam runs |
| `Steam3Master_SharedMemFile` | map for writing | Steam's connection block |
| `Steam3Master_SharedMemLock` | wait | its lock |
| `Steam3Master_SharedMemConnect` | set | its signal |
| the session's theme sections | map for reading, through the `lpacAppExperience` capability (no entry made) | the window's visual style (below) |

The four Steam rows are on Steam's live objects, granted again at every start.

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
taken out of the policy, another player folder after an update) is revoked.

**Revoke.** The start's own grants (the keys, Steam's process and objects) are revoked when the
game ends: the container's own allow and deny entries, nobody else's, no inherited one
(`Acl.Revoke`), counted again after. The ledger lists the kept folders and the start's own grants,
written before the first grant. A launcher that died (killed, a power cut) leaves its own grants
in it, and the next start revokes them first. Steam's objects that are gone count as revoked.
Turning the sandbox off, or `--sandbox-revoke`, revokes everything the ledger lists, kept folders
too, deletes the ledger and the AppContainer profile.

### Steam

Steam's client connects to steam.exe by opening its process and pushing four of its own handles
into it with `DuplicateHandle`, which needs `PROCESS_DUP_HANDLE` on Steam: full control of
Steam, which the sandbox never gets (and Steam's integrity label refuses a low process anyway).
So the game (`SandboxSteam`) loads `steam_api64.dll` and Steam's client libraries
(`steamclient64`, `tier0_s64`, `vstdlib_s64`) before the game starts Steam and replaces two
imports by name:

- `OpenProcess`: steam_api64's `PROCESS_QUERY_INFORMATION` (refused by the label) becomes
  `PROCESS_QUERY_LIMITED_INFORMATION`; the `PROCESS_DUP_HANDLE` open of steam.exe becomes the
  wait-and-query the launcher granted.
- `DuplicateHandle` into that steam.exe handle: sent to the launcher (`dup`), which holds
  `PROCESS_DUP_HANDLE` on Steam and duplicates from the game's process into Steam only, with
  options 0 and only the access masks Steam's client uses (`0x1F0003`, `GENERIC_READ`,
  `GENERIC_WRITE`).

steam.exe acts on the paths the game hands it as the user, outside the sandbox: a Workshop file
downloaded to a path (`UGCDownloadToLocation`) was written to the Desktop and the Startup folder
in a test. So steam_api64's exports that hand Steam a path are replaced too, in its export table
(what Steamworks.NET and any GetProcAddress caller find), before the game looks them up:

| Export | Steam | Allowed paths | Refused |
|---|---|---|---|
| `ISteamRemoteStorage_UGCDownloadToLocation` | writes the download | the folders shared for writing: `Documents\Klei\OxygenNotIncluded`, LocalLow's, the policy's read-write folders | no call handle (`k_uAPICallInvalid`) |
| `ISteamUGC_BInitWorkshopForGameServer` | writes a server's Workshop folder | as above | false |
| `ISteamUGC_SetItemContent`, `SetItemPreview`, `AddItemPreviewFile`, `UpdateItemPreviewFile` | uploads the files | every folder shared with the sandbox | false |
| `ISteamScreenshots_AddScreenshotToLibrary`, `AddVRScreenshotToLibrary` | uploads the pictures | as above | no screenshot (0) |

A path is allowed only as written: a full path on this computer's drives, without `..`, short
(8.3) names, a `\\?\` or UNC prefix or a stream, and no junction or symbolic link below the
shared folder (`GrantedPaths`). A refusal is a `steam` block with the path and the mod's stack.
When steam_api64 lacks one of these exports, Steam is left out of the sandbox (fail closed).

The client's unqualified names (`Steam3Master_*`) resolve in the container's object folder, so
the launcher puts links there to the session's objects. Nothing depends on a Steam build's
addresses, but it relies on these undocumented names and calls. When Valve changes them, Steam
doesn't connect and the game runs without it, as it does when Steam isn't running: fail closed.
The log says so (`sandbox blocked: steam`).

### The network broker

At Standard and Strict (at Relaxed the game reaches the internet itself): AppContainer networking
is all or nothing, and loopback exemptions need an administrator. So the game has no network at
all, and every HTTP request it makes through .NET is sent by the launcher
(`BrokerService`). In the game, `SocketsHttpHandler.SendAsync` and `Send` are replaced
(`SandboxNet`): HttpClient, HttpWebRequest, WebClient and the engine's UnityWebRequest all end
there. The request goes over the pipe with its method, URL, headers and body, and the caller
(the mod on the stack). The launcher:

- refuses a URL the policy doesn't allow, and records it;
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
- it is a folder (for `/select`, the item is shown selected in its folder).

The launcher then opens the folder (and the item) without sharing its deletion, so neither it nor
a folder above it can be swapped for a file or a link while Explorer opens it, and checks that the
handle's final path is still under the game's folder. Explorer gets the folder alone
(`explorer.exe FOLDER`, never the shell's file associations), or `SHOpenFolderAndSelectItems` for
an item. A file is never handed to the shell. Anything else is a `folder` block, and the start
returns as one that started nothing.

### The game's side

`SandboxChild` (in the game) reads the launcher's hand-over from `ONI_MOONO_SANDBOX` and:

- answers known folders as the launcher found them (Documents and the profile the user's, local
  and roaming application data the container's own), before anything looks one up: the container
  can't look up known folders, and the log's path hiding needs them;
- skips the launch step, and takes LocalLow and the PlayerPrefs key from the hand-over;
- writes the launcher's lines to Player.log (`hello`), then its own;
- installs the network route, the `Process.Start` route, the block reports and Steam's imports.

### The crash watcher

The game can't start the crash watcher (§7 of ARCHITECTURE.md, "Native crashes"), so the
launcher does: `moono_crash_child_prepare` (crash.c) makes the shared record, the dump events
and the standard error pipe before the game starts; the game inherits them and adopts them
(`ONI_MOONO_CRASH_CHILD`, `crash_adopt`) in place of starting a watcher. Once the game exists,
`moono_crash_child_watch` starts the watcher for it, outside the sandbox, and puts the watcher's
handle in the record. The watcher writes the crash record to Player.log, the dumps, and shows the
crash window, whose upload runs from there too. The update check is fetched by the launcher
(always allowed).

A crashed game in the sandbox stayed alive for minutes: the runtime's fatal error goes to Windows
Error Reporting, which can't do its work for an LPAC process and keeps it waiting. So the game
sets `SEM_NOGPFAULTERRORBOX` and runs in a job with `DIE_ON_UNHANDLED_EXCEPTION`, and the watcher
(given the right to end the game, for the sandbox only) ends it once its fatal error's dump is 20 s
old and it still runs, with the fault's code; the record says so. A managed exception that ends
the game tells the launcher first (`exiting`), which ends a game still running 30 s later.

### Restart

The game's restart (the mods screen, the language) starts `Restarter.exe`, which the sandbox
refuses. In the sandbox, that `Process.Start` sends `restart` to the launcher instead, and the
game quits as before; the launcher starts it again with the same arguments once it has exited.
The DLC screen restarts through Steam (`Application.OpenURL("steam://rungameid/457140")`, then
App.Quit): the same `restart`. Other `steam://` links are refused.

## Testing

- Unit tests: `SandboxTests` (the access lists, the plan and its grant list, the revoke, the
  ledger and which grants a start keeps or revokes, the kept grant's check, the policy, its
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
  grants and makes again one changed in between; each case's own grants are revoked at its end, and
  `--sandbox-revoke` leaves no grant and no test profile.
  Steam is left out there (`ONI_MOONO_SANDBOX_NO_STEAM=1`): runq stops a job whose game Steam
  tracks. The Steam check and the escape probe ran apart from it, as the investigation did.
