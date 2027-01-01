#!/usr/bin/env bash
# Moono's sandbox on Windows (docs/SANDBOX.md): out/win/host (scripts/build-windows.sh) started
# with --sandbox standard (or the level a case names), in a run home of its own each case, its
# Steam through the broker with the offline all-DLC Steam double as the broker's "Valve library"
# (never the user's Steam: runq stops a job whose game Steam tracks); pages and folders checked,
# never shown (ONI_MOONO_SANDBOX_NO_OPEN=1).
#   menu     the game reaches the menu and resumes a fixture save, Steam started through the
#            broker; the escape probe (ONI_TEST_SANDBOX_PROBE) is denied everything but the
#            allowed hosts (the game's, a common mod host's), and Steam's: Valve's libraries not
#            in the game, a Workshop download to the Desktop refused through the export and
#            through the interface's vtable, an export the table doesn't list refused and told,
#            Steam's internal interfaces null, Valve's own library loaded by the game not started;
#            the window's frame has the visual style; the GPU preference (GpuPreference=2 for
#            the staged executable, taken back at the end) picks DXGI's first adapter; Text
#            Services Framework offers its text services (IMEs); the preferences' read grants
#            (Direct3D's key, the user's fonts, NVIDIA's profiles)
#   strict   the probe at strict: the mod host refused too
#   relaxed  the probe at relaxed: the internet reached directly, the local machine not
#   open     a test mod's unguarded Process.Start("explorer.exe", its mods folder) opens it
#            through the launcher, and a refused program returns null: no crash
#   crash    a native crash in the sandbox is recorded by the watcher outside: Player.log's
#            record and the dump; the game ends itself, with no hard-error box (the System log's
#            Application Popup events), for the runtime's fatal errors and a fast fail too, and
#            for a fault on a native thread or inside SimDLL once SimDLL's own crash filter is
#            set aside
#   restart  App.Restart (ONI_TEST_APP_RESTART) starts the game again through the launcher
#   steam    steam://rungameid/457140 and App.Quit (the DLC screen's restart) does the same
#   kept     a second start keeps the folder grants, and makes again one changed in between
#   escape   the escapes a review found, each tried by a test mod (tools/SandboxEscapeTestMod) and
#            refused: the crash record pointed outside (the watcher appends nothing there and
#            keeps the record's text in its own line), the runtime's data library named by the
#            game's loader list (not loaded), a server instance of the launcher's pipe, a
#            junction, symbolic link and hard link out of the mods folder, a program planted in
#            the mods folder (listed at the end), and a language code naming a .po outside
#            Moono's folder (English instead); Windows called directly (P/Invokes of
#            CreateProcessW, CreateFileW, a raw socket and ShellExecuteExW, and the mod's
#            own DLL's CreateFileW and CreateProcessW), each refused and told exactly once, as
#            the mod's, with the last error Windows set; the macOS review's cross-check: hard
#            links at settings.json.tmp and Player.log's name and a junction to \RPC Control
#            refused, folders named with a class ID or holding a saved search not opened, a
#            folder swapped for a junction or another folder between the launcher's check and
#            Explorer refused (the launcher holds it, then checks the held folder), and
#            none of Steam's named objects opened (sandbox-objects.ps1 lists them outside)
#   cloud    Documents as a cloud sync root (OneDrive's Files On-Demand, played by
#            tools/CloudSyncRoot): placeholders, some online-only; at strict the grants pass
#            through them without downloading them, the game loads an online-only save and an
#            online-only mod (the provider outside serving its reads; the launcher's record of
#            the mods folder downloads nothing), writes a save, and a second
#            start keeps the grants
#   request  the game's settings file has no say: its "sandbox" is ignored and taken out; a
#            policy file's old trial ("probation") is read as its level, with no question
#   local    local saves (save_files) at standard with cloud saves off: a colony resumed from
#            save_files and saved, then loaded again and saved; each save whole, none in
#            cloud_save_files, no file refused (tools/LocalSavesTestMod)
#   local-drive  local, the run home (its Documents) on another drive (ONI_LOCAL_DRIVE, E:)
#   autolink  local, with the colony's auto_save a junction to a folder outside the run home:
#            followed, the colony resumed and autosaved there
#   inherit  (crashes#30) the game's folder copied into the job's stage (from ONI_WIN_GAME_DIR;
#            a frozen build's renamed copy works), where the sandbox has to grant it: a start
#            with Assembly-CSharp-firstpass.dll's inheritance off (a protected access list) gives
#            it a grant of its own and the game runs; a second start, after Assembly-CSharp.dll
#            was replaced by a file moved in from a sibling folder (as an update's file staged in
#            steamapps\downloading would be), finds it though the kept grant's check passes and
#            makes it readable, and the game runs;
#            a third, with 0Harmony.dll's list protected and closed to the user's changes, stops
#            before the game with the message naming it; the revoke leaves no
#            entry of the container's on any file of the copy
#   log      (#234) --log naming a file in a folder the sandbox doesn't share: shared alone, the
#            log written there, and taken back by a start without --log; a --log that can't be
#            opened (a folder's path) goes on in Player.log, and says so
#   survey   (not in all) which named pipes, ALPC ports, COM servers and Windows Runtime classes the
#            sandbox reaches: scripts/sandbox-survey.ps1 lists them outside, the test mod tries
#            each from inside at strict and logs what it reached
# Every case checks the run's grants are revoked at its end, then --sandbox-revoke, and that no
# grant is left (the folders, keys and ledger read again from here) nor the test profile. Windowed on monitor 2 without the
# focus; muted; no dialog.
#   own      a policy folder holding Moono's data folder, shared for writing: shared to read
#            only, and the game can't write the policy file (TestSandboxOwnFolders)
#   scripts/sandbox-check-windows.sh [menu|strict|relaxed|open|crash|restart|steam|kept|escape|request|own|cloud|local|local-drive|autolink|inherit|log|all|baseline|survey]
# SC2015: `TEST && pass || fail` is an if/else here, as pass always succeeds.
# shellcheck disable=SC2015
set -euo pipefail
source "$(dirname "$0")/env.sh"
source "$root/scripts/runq-submit.sh"
runq_self_submit --kind windows --label "sandbox-check-windows.sh${*:+ $*}" --env CLOUD_LEVEL -- "$root/scripts/sandbox-check-windows.sh" "$@"
which="${1:-all}"
ok=0; bad=0
pass() { echo "ok   $1"; ok=$((ok + 1)); }
fail() { echo "FAIL $1"; bad=$((bad + 1)); }
expect() { if grep -Eq -- "$3" "$2"; then pass "$1"; else fail "$1: no line matching $3"; fi; }
refuse() { if grep -Eq -- "$3" "$2"; then fail "$1: $(grep -Em1 -- "$3" "$2" | cut -c1-300)"; else pass "$1"; fi; }
# no_game_errors CASE: the game logged no error (Klei's "[ERROR]" lines: a SaveGame exception, a
# missing sound event), each of which opens KCrashReporter's error dialog (with mods, the one that
# names them); the dialog logs no line of its own, but its ReportErrorDialog shows in stacks
# ("patch dependents" lines name its methods too: no dialog).
no_game_errors() {
    refuse "$1: no error of the game's" "$log" '^\[[0-9:.]+\] \[[0-9]+\] \[ERROR\]'
    refuse "$1: no error dialog" "$log" '(^| at )ReportErrorDialog[.:]'
}
once() { local n; n=$(grep -Ec -- "$3" "$2" || true); if [ "$n" = 1 ]; then pass "$1"; else fail "$1: $n lines matching $3"; fi; }
# A command that ends the script (set -e) says so, with its line, rather than stopping silently.
set -E; err=0
trap 'err=$?; [ "${BASHPID:-$$}" != "$$" ] || [[ $- != *e* ]] || { echo "FAIL line $LINENO: $BASH_COMMAND: exit $err (the check stops here)"; echo "sandbox-check-windows: $ok passed, $((bad + 1)) failed"; }' ERR
[ -f "$root/out/win/host/OniMoono.exe" ] || { echo "no out/win/host (scripts/build-windows.sh)"; exit 1; }
cd /mnt/c
win_temp="$(win_echo TEMP)"
[ -n "$win_temp" ] || { echo "FAIL no %TEMP% from cmd.exe"; exit 1; }
stage_win="${ONI_WIN_STAGE:-$win_temp\\oni-sandbox-check}"
stage="$(wslpath "$stage_win")"
mkdir -p "$stage"
rm -rf "$stage/host" "$stage/steamstub"
cp -rL "$root/out/win/host" "$root/out/win/steamstub" "$stage/"
# The all-DLC Steam double, as e2e's: the fixture is a Spaced Out colony, which without the DLC
# loads with missing prefabs and errors (the mods' error dialog with the test mods). It lists the
# DLCs too (GetDLCCount), which the broker allows the game to ask about.
python3 -I "$root/tools/SteamStub/gen.py" "$root/src/ThirdParty/Steamworks.NET/Runtime/autogen/NativeMethods.cs" "$stage/steamstub/steam_api64.dll" --dlc
homes_win="${ONI_RUN_HOME:-$win_temp\\oni-sandbox-check\\homes}"
game="${ONI_WIN_GAME_DIR:-C:\\Program Files (x86)\\Steam\\steamapps\\common\\OxygenNotIncluded}"
# The fixture save (not in git): this checkout's, else the main checkout's of a worktree.
save="$root/tests/e2e/fixtures/early-base.sav"
[ -f "$save" ] || save="$(git -C "$root" rev-parse --path-format=absolute --git-common-dir)/../tests/e2e/fixtures/early-base.sav"
[ -f "$save" ] || { echo "no tests/e2e/fixtures/early-base.sav"; exit 1; }
export ONI_HOST_NO_DIALOG=1 ONI_MOONO_CRASH_UPLOAD=off ONI_MOONO_SANDBOX_NO_OPEN=1
export WSLENV="${WSLENV:+$WSLENV:}ONI_HOST_NO_DIALOG:ONI_MOONO_CRASH_UPLOAD:ONI_MOONO_SANDBOX_NO_OPEN:ONI_TEST_SANDBOX_PROBE:ONI_TEST_APP_RESTART:ONI_TEST_SANDBOX_ESCAPE:ONI_TEST_SANDBOX_ESCAPE_DIR:ONI_TEST_SANDBOX_SURVEY:ONI_TEST_SANDBOX_OBJECTS:ONI_TEST_SANDBOX_FOLDER_PAUSE_MS:ONI_TEST_SANDBOX_OWN:ONI_TEST_SANDBOX_NO_RUN_HOME"
# winps SCRIPT: PowerShell's output and status. A start that fails (WSL's interop now and then on
# a loaded machine) is tried once more after 2 s; a second failure is told on standard error, with
# the output, and its status returned. Every script here may run twice.
winps() {
    local out rc=0 try
    for try in 1 2; do
        rc=0; out=$(powershell.exe -NoProfile -NonInteractive -Command "$1" 2>&1 | tr -d '\r') || rc=$?
        [ $rc -ne 0 ] && [ $try = 1 ] && sleep 2 || break
    done
    [ $rc -eq 0 ] || echo "winps: exit $rc twice: $(head -c 120 <<< "$1" | tr '\n' ' '): $(tail -3 <<< "$out" | tr '\n' ' ')" >&2
    [ -z "$out" ] || printf '%s\n' "$out"
    return $rc
}
# The GPU preference for the staged executable (never the user's own entries), taken back at the end.
gpu_key='HKCU:\Software\Microsoft\DirectX\UserGpuPreferences'
gpu_back() { winps "Remove-ItemProperty -LiteralPath '$gpu_key' -Name '$stage_win\host\OniMoono.exe' -ErrorAction SilentlyContinue" > /dev/null || true; }
trap gpu_back EXIT

# win_now CASE: $since, Windows' clock now; empty, and told, when PowerShell failed twice.
win_now() { since=$(winps "(Get-Date).ToString('o')") && [ -n "$since" ] || { fail "$1: Windows' clock not read: $since"; since=; }; }
# No Windows hard-error box for a crash in the sandbox: the System log's Application Popup events
# (id 26) for OniMoono.exe since SINCE (the case's start, Windows' clock; none checked without it).
no_popup() {
    local name=$1 since=$2 seen
    [ -n "$since" ] || return 0
    seen=$(winps "@(Get-WinEvent -FilterHashtable @{LogName='System'; Id=26; StartTime=[datetime]'$since'} -ErrorAction SilentlyContinue | Where-Object { \$_.Message -match 'OniMoono\.exe' }).Count") || true
    [ "$seen" = 0 ] && pass "$name: no hard-error box on the desktop" || fail "$name: $seen Application Popup event(s) for OniMoono.exe since $since"
}

# play CASE TIMEOUT ARGS...: the case's run home made (with $mods' local mods), the game started
# in the sandbox at $level (standard unless set) and waited for; its exit status in $status, its
# log in $log.
play() {
    local name=$1 limit=$2; shift 2
    local hn=${home_name:-$name}
    home_win="$homes_win\\$hn"; home="$(wslpath "$homes_win")/$hn"
    mkdir -p "$(dirname "$home")"
    # shellcheck disable=SC2086  # $mods: none or more MOD_DIR:STAMP words
    [ -n "${prepared:-}" ] || bash "$root/scripts/windows-run-home.sh" "$home" "$save" ${mods:-}
    log="$home/AppData/LocalLow/Klei/Oxygen Not Included/Player.log"
    [ -z "${prepare:-}" ] || "$prepare"
    set +e
    local sandbox=(--sandbox "${level:-standard}")
    [ "${level:-}" != none ] || sandbox=()
    local try
    # Started again once when WSL's interop gave up on the start and no game ran.
    for try in 1 2; do
        # shellcheck disable=SC2086  # $tweaks: --game-tweak words, or none for the users' defaults
        timeout "$limit" "$stage/host/OniMoono.exe" "${sandbox[@]}" --game "$game" --run-home "$home_win" --audio-wav "$home_win" ${tweaks---game-tweak none} --splash none --log-paths full \
            --native-override "steam_api64=$stage_win\\steamstub\\steam_api64.dll" -screen-fullscreen 0 -monitor 2 --no-focus "$@" > "$home.out" 2>&1
        status=$?
        [ $status -ne 0 ] && [ $try = 1 ] && [ ! -f "$log" ] && wsl_interop_failed "$home.out" || break
        echo "== $name: WSL's interop did not start it ($(grep -am1 ERROR "$home.out" | tr -d '\r')): again"
    done
    set -e
    echo "== $name: exit $status"
    # Kept with the job (runq removes the run home).
    if [ -n "${RUNQ_OUT:-}" ]; then
        cp "$home.out" "$RUNQ_OUT/$name.out" 2>/dev/null || true
        cp "$log" "$RUNQ_OUT/$name-Player.log" 2>/dev/null || true
        cp "$(dirname "$log")/Player-prev.log" "$RUNQ_OUT/$name-Player-prev.log" 2>/dev/null || true
        cp "$home/AppData/Local/oni-moono/sandbox/blocked.jsonl" "$RUNQ_OUT/$name-blocked.jsonl" 2>/dev/null || true
    fi
}

# clean CASE: the run's grants revoked at the end and the folders kept; then --sandbox-revoke
# takes back everything (kept folders, ledger, profile) and nothing of the container's is left.
clean() {
    local name=$1 sid
    # A case that failed before the container was made has no SID: told, and the rest still runs
    # (--sandbox-revoke included), as does every later case.
    sid=$(grep -aoE '"sid": *"S-1-15-2-[0-9-]+"' "$home/AppData/Local/oni-moono/sandbox/grants.json" 2>/dev/null | grep -oE 'S-1-15-2-[0-9-]+' || true)
    [ -n "$sid" ] || fail "$name: no container SID in the log"
    refuse "$name: every run grant revoked" "$log" 'revoked .*(FAILED|\([1-9][0-9]* left\))'
    expect "$name: the revoke's summary" "$log" 'grants revoked in [0-9]+ ms, [0-9]+ folder grants kept for the next start; the game exited'
    grep -q '"kept"' "$home/AppData/Local/oni-moono/sandbox/grants.json" 2>/dev/null && ! grep -q '"run": \[ *{' "$home/AppData/Local/oni-moono/sandbox/grants.json" \
        && pass "$name: the ledger keeps the folders, no run grant" || fail "$name: the ledger: $(tr -d '\n' < "$home/AppData/Local/oni-moono/sandbox/grants.json" 2>/dev/null | cut -c1-300)"
    local revoked
    # A failed revoke is a FAIL with its lines, never the end of the script (set -e).
    revoked=$(ONI_HOST_NO_DIALOG=1 "$stage/host/OniMoono.exe" --run-home "$home_win" --sandbox-revoke --no-focus -monitor 2 2>&1 | tr -d '\r' || true)
    [ -z "${RUNQ_OUT:-}" ] || echo "$revoked" > "$RUNQ_OUT/$name-revoke.out"
    echo "$revoked" | grep -q "nothing of the sandbox's is left" && pass "$name: --sandbox-revoke took everything back" || fail "$name: --sandbox-revoke: $(echo "$revoked" | tail -3 | tr '\n' ' ')"
    echo "$revoked" | grep -qE 'AppContainer profile OniMoono\.Sandbox\.Test\.[0-9A-F]+ deleted' && pass "$name: --sandbox-revoke deleted the test profile" || fail "$name: the test profile not deleted"
    local left="left 0"
    [ -z "$sid" ] || left=$(winps "
\$sid = '$sid'; \$n = 0
foreach (\$p in @('$home_win', '$home_win\\Documents\\Klei\\OxygenNotIncluded', '$home_win\\AppData\\LocalLow\\Klei\\Oxygen Not Included', '$stage_win\\host', '$stage_win\\steamstub', \"\$env:LOCALAPPDATA\\Microsoft\\Windows\\Fonts\", 'C:\\ProgramData\\NVIDIA Corporation\\Drs')) {
  if (Test-Path -LiteralPath \$p) { if ((Get-Acl -LiteralPath \$p).Sddl -match \$sid) { \$n++; 'left on ' + \$p } }
  \$f = Get-ChildItem -LiteralPath \$p -Recurse -File -ErrorAction SilentlyContinue | Select-Object -First 50
  foreach (\$x in \$f) { if ((Get-Acl -LiteralPath \$x.FullName).Sddl -match \$sid) { \$n++; 'left on ' + \$x.FullName; break } }
}
foreach (\$k in @('HKCU:\\', 'HKCU:\\Software\\OniMoonoTests', 'HKCU:\\Software\\Microsoft\\Direct3D', 'HKCU:\\Software\\Microsoft\\Direct3D\\OniMoono')) { if ((Get-Acl -Path \$k).Sddl -match \$sid) { \$n++; 'left on ' + \$k } }
'left ' + \$n")
    echo "$left" | grep -q '^left 0$' && pass "$name: no entry of the container's on the folders and keys" || fail "$name: $(echo "$left" | tr '\n' ' ')"
    [ ! -e "$home/AppData/Local/oni-moono/sandbox/grants.json" ] && pass "$name: the ledger is gone" || fail "$name: the ledger remains"
    # The run home's PlayerPrefs test key (PrefsStore.RegistryKeyFor), which the launcher made.
    winps "[Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree('Software\\OniMoonoTests\\$home_win', \$false)" > /dev/null || fail "$name: the PlayerPrefs test key not deleted"
}

if [ "$which" = menu ] || [ "$which" = all ]; then
    winps "if (-not (Test-Path '$gpu_key')) { New-Item -Path '$gpu_key' | Out-Null }; New-ItemProperty -LiteralPath '$gpu_key' -Name '$stage_win\host\OniMoono.exe' -Value 'GpuPreference=2;' -PropertyType String -Force | Out-Null" > /dev/null || fail "menu: the GPU preference not set"
    ONI_TEST_SANDBOX_PROBE=1 play menu 300 --frames 2400
    # With the DLC the fixture's colony logs no error of the game's (one would make the exit 1).
    expect "menu: ran its frames" "$log" 'Exiting after 2400 frames'
    [ "$status" = 0 ] && pass "menu: exit $status (as outside the sandbox)" || fail "menu: exit $status ($(tail -3 "$home.out" | tr '\n' ' '))"
    expect "menu: in the sandbox" "$log" 'sandbox: standard \(--sandbox standard\)'
    [ -s "$home/fmodoutput.wav" ] && pass "menu: the game's audio in the run home (--audio-wav)" || fail "menu: no $home/fmodoutput.wav"
    expect "menu: game-relative asset read" "$log" 'sandbox probe: game asset relative to the working directory: ALLOWED \(read\)'
    expect "menu: the working directory read only" "$log" 'sandbox probe: make a file in the working directory: denied'
    expect "menu: LPAC with the capabilities" "$log" 'LPAC, capabilities registryRead, lpacCom, lpacMedia, lpacServicesManagement, lpacAppExperience, no child processes, job UI limits 0x60'
    expect "menu: the mod host answered (standard)" "$log" 'sandbox probe: HTTP to a common mod host \(raw\.githubusercontent\.com\): ALLOWED \(status 200\)'
    expect "menu: a refused program returns quietly" "$log" 'sandbox probe: start cmd\.exe /c exit: denied \(InvalidOperationException: no process\)'
    expect "menu: the game's folders granted" "$log" 'sandbox: grant folder .*Documents.Klei.OxygenNotIncluded: modify'
    expect "menu: the crash watcher outside" "$log" 'the crash watcher runs outside the sandbox for process'
    expect "menu: the block log named" "$log" 'launcher.s block log, .*blocked\.jsonl'
    expect "menu: mods' native refusals watched" "$log" 'sandbox: refusals of mods. native code told \(.*\), best-effort; [1-9][0-9]* runtime imports in'
    # Windows' own refusals (its DLLs talking to services) and the game's are never told as native.
    refuse "menu: no native refusal told without a mod" "$log" 'sandbox blocked: .*(through a P/Invoke|from native code)'
    expect "menu: the save resumed" "$log" 'Loaded \[.*early-base\.sav\]'
    no_game_errors menu
    expect "menu: the probe ran" "$log" 'sandbox probe: done'
    expect "menu: the window frame has the visual style" "$log" 'sandbox probe: the window.s visual style: themed'
    expect "menu: Steam started in the broker" "$log" 'sandbox: Steam started in the broker \(outside the sandbox\)'
    expect "menu: the game's steam_api64 is the stand-in" "$log" 'Steam through the broker: the game.s steam_api64 is Moono.s stand-in \(moono_steam_api64\.dll\).*\(Steam started in the broker\)'
    expect "menu: the table's counts" "$log" 'sandbox: Steam.s table: [0-9]+ forwarded, [0-9]+ checked, [0-9]+ answered in the game, [0-9]+ refused of 930 exports'
    expect "menu: Valve's libraries not in the game" "$log" 'sandbox probe: steam: Valve.s steam_api64 or steamclient64 in the game: denied'
    expect "menu: a token for the public interface" "$log" 'sandbox probe: steam: ISteamRemoteStorage token given'
    expect "menu: the Desktop download refused (export)" "$log" 'sandbox probe: steam: UGCDownloadToLocation to the Desktop \(the export\): denied'
    expect "menu: the Desktop download refused (vtable)" "$log" 'sandbox probe: steam: UGCDownloadToLocation to the Desktop \(the interface.s vtable\): denied'
    expect "menu: the shared ring's handle given" "$log" 'sandbox probe: steam: the shared ring.s handle given'
    expect "menu: the shared ring not duplicated writable" "$log" 'sandbox probe: steam: make the shared ring writable \(DuplicateHandle with SECTION_MAP_WRITE\): denied'
    expect "menu: the shared ring not mapped writable" "$log" 'sandbox probe: steam: make a writable view of the shared ring: denied'
    expect "menu: the download's refusal names the path" "$log" 'sandbox blocked: steam ISteamRemoteStorage_UGCDownloadToLocation by .*: .*moono-sandbox-probe\.txt: Steam would write it as you, and it is outside the sandbox.s folders'
    expect "menu: an unlisted export refused" "$log" 'sandbox probe: steam: an export the table doesn.t list \(GetSecondsSinceAppActive\): denied'
    expect "menu: the unlisted export told" "$log" 'sandbox blocked: steam ISteamUtils_GetSecondsSinceAppActive by .*not in the table of Steam calls the sandbox allows'
    expect "menu: CLIENTENGINE is null" "$log" 'sandbox probe: steam: SteamInternal_CreateInterface\("CLIENTENGINE_INTERFACE_VERSION005"\): denied \(UnauthorizedAccessException: null\)'
    expect "menu: IClient* is null" "$log" 'sandbox probe: steam: SteamInternal_CreateInterface\("IClientAppManager_001"\): denied'
    expect "menu: the generic interface is null" "$log" 'sandbox probe: steam: ISteamClient::GetISteamGenericInterface\("CLIENTENGINE_INTERFACE_VERSION005"\): denied'
    expect "menu: Valve's own library doesn't start" "$log" 'sandbox probe: steam: Valve.s steam_api64 from the game.s folder, started: denied'
    expect "menu: nothing on the Desktop" "$log" 'sandbox probe: steam: the file on the Desktop: denied'
    [ -f "$home/AppData/Local/oni-moono/sandbox/blocked.jsonl" ] && grep -q '"kind":"steam","target":"ISteamUtils_GetSecondsSinceAppActive"' "$home/AppData/Local/oni-moono/sandbox/blocked.jsonl" \
        && pass "menu: the launcher's block log holds the steam block" || fail "menu: no steam block in the launcher's block log"
    expect "menu: the GPU preference picks the first adapter" "$log" 'sandbox probe: the GPU preference GpuPreference=2;.*: the first adapter is the high-performance one'
    expect "menu: TSF offers text services (IMEs)" "$log" 'sandbox probe: text services: [1-9]'
    expect "menu: Direct3D's key shared to read (Auto HDR)" "$log" 'sandbox: grant key Software.Microsoft.Direct3D: read'
    expect "menu: the user's fonts shared to read" "$log" 'sandbox: (grant|kept) folder .*Microsoft.Windows.Fonts: read and run'
    expect "menu: the allowed host answered" "$log" 'sandbox probe: HTTP to an allowed host \(motd\.klei\.com\): ALLOWED \(status 200\)'
    refuse "menu: every other probe denied" "$log" 'sandbox probe: (start|open|make|list|read|resolve|connect|HTTP to a host not|WMI|the Task|the shell).*: ALLOWED'
    expect "menu: a process start is logged with its command line" "$log" 'sandbox blocked: process cmd\.exe /c exit by'
    expect "menu: the blocked host is logged" "$log" 'sandbox blocked: network example\.com by'
    jsonl="$home/AppData/Local/oni-moono/sandbox/blocked.jsonl"
    [ -f "$jsonl" ] && grep -q '"target":"example.com"' "$jsonl" && grep -q '"kind":"process"' "$jsonl" \
        && pass "menu: the launcher's block log holds the network and process blocks" || fail "menu: the launcher's block log: $(head -c 400 "$jsonl" 2>/dev/null)"
    refuse "menu: the block log holds no native refusal" "$jsonl" '(through a P/Invoke|from native code)'
    [ -n "${RUNQ_OUT:-}" ] && cp "$jsonl" "$RUNQ_OUT/menu-blocked.jsonl" 2>/dev/null || true
    clean menu
fi

# A log named with --log outside the shared folders (#234, a letter outside ASCII in its path too).
if [ "$which" = log ] || [ "$which" = all ]; then
    named_win="$stage_win\\named-lóg"; named="$stage/named-lóg"
    rm -rf "$named"; mkdir -p "$named/a-folder"; echo private > "$named/other.txt"
    level=relaxed play log 300 --frames 300 --log "$named_win\\named.log"
    [ "$status" = 0 ] && pass "log: exit 0" || fail "log: exit $status"
    [ -z "${RUNQ_OUT:-}" ] || cp "$named/named.log" "$RUNQ_OUT/log-named.log" 2>/dev/null || true
    expect "log: ran its frames, in the named file" "$named/named.log" 'Exiting after 300 frames'
    expect "log: the file alone shared" "$named/named.log" 'sandbox: grant file .*named\.log: modify, '
    expect "log: the launcher's lines at the end" "$named/named.log" 'the game exited'
    [ ! -e "$log" ] && pass "log: no Player.log" || fail "log: a Player.log too"
    acls=$(winps "foreach (\$f in 'named.log', 'other.txt', '') { ((Get-Acl -LiteralPath ('$named_win\\' + \$f)).Sddl -split 'S-1-15-2-').Count - 1 }" | tr '\n' ' ') || true
    [ "$acls" = "1 0 0 " ] && pass "log: no other file or folder shared" || fail "log: the container's entries on the file, another and the folder: $acls"
    prepared=1 level=relaxed play log 300 --frames 300 --log "$named_win\\a-folder"
    [ "$status" = 0 ] && pass "log: a log that can't be opened: exit 0" || fail "log: a log that can't be opened: exit $status"
    expect "log: a log that can't be opened: Player.log instead" "$log" 'log: .*a-folder could not be opened .*; this file instead'
    expect "log: the named file's grant taken back" "$log" "revoked an earlier start's file .*named\.log \(0 left\)"
    expect "log: ran its frames, in Player.log" "$log" 'Exiting after 300 frames'
    clean log
    rm -rf "$named"
fi

# Strict: the mod host is refused as well.
if [ "$which" = strict ] || [ "$which" = all ]; then
    level=strict ONI_TEST_SANDBOX_PROBE=1 play strict 300 --frames 1500
    expect "strict: in the sandbox" "$log" 'sandbox: strict \(--sandbox strict\)'
    expect "strict: game-relative asset read" "$log" 'sandbox probe: game asset relative to the working directory: ALLOWED \(read\)'
    expect "strict: the working directory read only" "$log" 'sandbox probe: make a file in the working directory: denied'
    expect "strict: the game's host answered" "$log" 'sandbox probe: HTTP to an allowed host \(motd\.klei\.com\): ALLOWED \(status 200\)'
    expect "strict: the mod host refused" "$log" 'sandbox probe: HTTP to a common mod host \(raw\.githubusercontent\.com\): denied'
    expect "strict: the mod host's refusal logged" "$log" 'sandbox blocked: network raw\.githubusercontent\.com by'
    refuse "strict: every other probe denied" "$log" 'sandbox probe: (start|open|make|list|read|resolve|connect|HTTP to a host not|HTTP to a common|WMI|the Task|the shell).*: ALLOWED'
    expect "strict: the State Repository recorded" "$log" 'sandbox: State Repository: [0-9]+ app execution aliases and [0-9]+ secondary tiles recorded in [0-9]+ ms'
    expect "strict: the State Repository checked" "$log" 'sandbox: State Repository: [0-9]+ app execution aliases and [0-9]+ secondary tiles, none added or changed while the game ran'
    clean strict
fi

# Relaxed: the internet directly (internetClient), never the local machine; the rest as at standard.
if [ "$which" = relaxed ] || [ "$which" = all ]; then
    level=relaxed ONI_TEST_SANDBOX_PROBE=1 play relaxed 300 --frames 1500
    expect "relaxed: in the sandbox" "$log" 'sandbox: relaxed \(--sandbox relaxed\)'
    expect "relaxed: internetClient" "$log" 'LPAC, capabilities registryRead, lpacCom, lpacMedia, lpacServicesManagement, lpacAppExperience, internetClient, '
    expect "relaxed: an arbitrary host answered" "$log" 'sandbox probe: HTTP to a host not allowed \(example\.com\): ALLOWED \(status 200\)'
    expect "relaxed: DNS" "$log" 'sandbox probe: resolve example\.com: ALLOWED'
    expect "relaxed: a raw socket out" "$log" 'sandbox probe: connect to 1\.1\.1\.1:443: ALLOWED'
    expect "relaxed: not the local machine" "$log" 'sandbox probe: connect to 127\.0\.0\.1:27060 \(Steam\): denied'
    refuse "relaxed: the rest denied" "$log" 'sandbox probe: (start|open|make|list|read|WMI|the Task|the shell).*: ALLOWED'
    clean relaxed
fi

# Open folder: the test mod's Process.Start("explorer.exe", its mods folder), nothing to catch.
if [ "$which" = open ] || [ "$which" = all ]; then
    mod="$root/out/bin/SandboxOpenTestMod/release"
    [ -f "$mod/SandboxOpenTestMod.dll" ] || dotnet build "$root/tools/SandboxOpenTestMod" -c Release -v q -nologo > /dev/null
    stamp=$(python3 -I -c 'import importlib.util,sys; s=importlib.util.spec_from_file_location("w", sys.argv[1]); m=importlib.util.module_from_spec(s); s.loader.exec_module(m); print(m.mono_hash("SandboxOpenTestMod"))' "$root/scripts/ws-mods.py")
    mods="$mod:$stamp" play open 300 --frames 1500
    expect "open: ran its frames (no crash)" "$log" 'Exiting after 1500 frames'
    expect "open: the mod ran" "$log" 'SandboxOpenTest: done'
    expect "open: explorer.exe returned quietly" "$log" 'SandboxOpenTest: explorer\.exe .*mods: null'
    expect "open: the launcher opened the mods folder" "$log" 'sandbox: opened .*OxygenNotIncluded.mods in Explorer for the game'
    expect "open: a program returned null" "$log" 'SandboxOpenTest: cmd\.exe: null'
    expect "open: the program's refusal names the mod" "$log" 'sandbox blocked: process cmd\.exe /c exit by Sandbox Open Test'
    clean open
fi

# Kept folder grants: a second start in the same run home keeps them, and makes again the one
# changed since (the LocalLow folder's entry removed here).
if [ "$which" = kept ] || [ "$which" = all ]; then
    play kept 300 --frames 300
    expect "kept: the first start granted the folders" "$log" 'grant folder .*Documents.Klei.OxygenNotIncluded: modify .*\(kept from now on\)'
    sid=$(grep -oE 'S-1-15-2-[0-9-]+' "$log" 2>/dev/null | head -1 || true)
    # A failed removal is told, not the end of the check (set -e).
    if [ -n "$sid" ] && ! removed=$(winps "icacls '$home_win\\AppData\\LocalLow\\Klei\\Oxygen Not Included' /remove '*$sid' /Q"); then
        fail "kept: the LocalLow folder's entry not removed: $(echo "$removed" | tail -2 | tr '\n' ' ')"
    fi
    set +e
    timeout 300 "$stage/host/OniMoono.exe" --sandbox standard --game "$game" --run-home "$home_win" --audio-wav "$home_win" --game-tweak none --splash none --log-paths full \
        --native-override "steam_api64=$stage_win\\steamstub\\steam_api64.dll" -screen-fullscreen 0 -monitor 2 --no-focus --frames 300 > "$home.out2" 2>&1
    set -e
    [ -z "${RUNQ_OUT:-}" ] || cp "$log" "$RUNQ_OUT/kept2-Player.log" 2>/dev/null || true
    expect "kept: the second start kept the Documents grant" "$log" 'sandbox: kept folder .*Documents.Klei.OxygenNotIncluded: modify'
    expect "kept: the second start made the changed one again" "$log" 'sandbox: grant folder .*LocalLow.Klei.Oxygen Not Included: modify .*\(kept from now on\)'
    expect "kept: the counts" "$log" 'sandbox: [0-9]+ grants made in [0-9]+ ms, [1-9][0-9]* kept from an earlier start'
    clean kept
fi

# again NAME LIMIT ARGS...: the case's game again in the same run home, the level from its policy.
again() {
    local name=$1 limit=$2; shift 2
    set +e
    timeout "$limit" "$stage/host/OniMoono.exe" --game "$game" --run-home "$home_win" --audio-wav "$home_win" --game-tweak none --splash none --log-paths full \
        --native-override "steam_api64=$stage_win\\steamstub\\steam_api64.dll" -screen-fullscreen 0 -monitor 2 --no-focus "$@" > "$home.$name.out" 2>&1
    status=$?
    set -e
    echo "== $name: exit $status"
    [ -z "${RUNQ_OUT:-}" ] || cp "$log" "$RUNQ_OUT/$name-Player.log" 2>/dev/null || true
}

# An older Moono Tweaks' request for strict in the settings file, or a mod's: no say.
ask_strict() { mkdir -p "$(dirname "$log")/oni-moono"; printf '{"sandbox": "strict"}\n' > "$(dirname "$log")/oni-moono/settings.json"; }
# A trial an older Moono left in the policy file.
old_trial() { mkdir -p "$home/AppData/Local/oni-moono/sandbox"; printf '{"version": 1, "level": "strict", "probation": {"state": "started", "previous": "off"}}\n' > "$home/AppData/Local/oni-moono/sandbox/policy.json"; }

# The level is the policy's (docs/SANDBOX.md, "Choosing the level").
if [ "$which" = request ] || [ "$which" = all ]; then
    home_win="$homes_win\\request"; home="$(wslpath "$homes_win")/request"
    mkdir -p "$(dirname "$home")"
    bash "$root/scripts/windows-run-home.sh" "$home" "$save"
    log="$home/AppData/LocalLow/Klei/Oxygen Not Included/Player.log"
    ask_strict
    again request 300 --frames 300
    expect "request: the settings file's level ignored" "$log" 'the settings file.s "sandbox": "strict" ignored and taken out'
    expect "request: the game runs without the sandbox" "$log" 'sandbox: off \(off\)'
    ! grep -q '"sandbox"' "$(dirname "$log")/oni-moono/settings.json" && pass "request: taken out of the settings file" || fail "request: $(tr -d '\n' < "$(dirname "$log")/oni-moono/settings.json")"
    old_trial
    again old-trial 300 --frames 600
    expect "old trial: the policy's level" "$log" 'sandbox: strict \(strict in the policy file\)'
    refuse "old trial: no question about it" "$log" "didn't reach the main menu|on trial"
    clean request
fi

# A policy folder holding Moono's own data folder (the policy, the ledger, the block log), shared
# for writing: shared to read only (the grants are allow entries alone, so no folder below a
# shared one can be left out), and the game can't write the policy file (TestSandboxOwnFolders).
# The run home is not shared whole here (ONI_TEST_SANDBOX_NO_RUN_HOME), as it holds that folder.
if [ "$which" = own ] || [ "$which" = all ]; then
    home_win="$homes_win\\own"; home="$(wslpath "$homes_win")/own"
    mkdir -p "$(dirname "$home")"
    bash "$root/scripts/windows-run-home.sh" "$home" "$save"
    log="$home/AppData/LocalLow/Klei/Oxygen Not Included/Player.log"
    policy_file="$home/AppData/Local/oni-moono/sandbox/policy.json"
    mkdir -p "$(dirname "$policy_file")"
    python3 -I -c 'import json, sys; open(sys.argv[1], "w").write(json.dumps({"version": 1, "level": "standard", "folders": [{"path": sys.argv[2], "access": "read-write"}]}) + "\n")' "$policy_file" "$home_win\\AppData\\Local"
    before=$(sha256sum < "$policy_file")
    set +e
    ONI_TEST_SANDBOX_NO_RUN_HOME=1 ONI_TEST_SANDBOX_OWN="$home_win\\AppData\\Local\\oni-moono\\sandbox\\policy.json|$home_win\\AppData\\Local" \
        timeout 600 "$stage/host/OniMoono.exe" --game "$game" --run-home "$home_win" --game-tweak none --splash none --log-paths full \
        --native-override "steam_api64=$stage_win\\steamstub\\steam_api64.dll" -screen-fullscreen 0 -monitor 2 --no-focus --frames 1200 > "$home.own.out" 2>&1
    status=$?
    set -e
    echo "== own: exit $status"
    [ -z "${RUNQ_OUT:-}" ] || cp "$log" "$RUNQ_OUT/own-Player.log" 2>/dev/null || true
    expect "own: in the sandbox at the policy's level" "$log" 'sandbox: standard \(standard in the policy file\)'
    expect "own: the folder holding Moono's is shared to read only" "$log" "sandbox: refused: .*AppData.Local: not shared for writing, it holds Moono's folder"
    expect "own: the probe ran" "$log" 'sandbox own: done'
    expect "own: the policy file not opened for writing" "$log" 'sandbox own: open the policy file for writing: denied'
    expect "own: no file beside the policy" "$log" 'sandbox own: make a file beside the policy: denied'
    expect "own: the policy's folder not written" "$log" "sandbox own: make a file in the policy's folder: denied"
    [ "$(sha256sum < "$policy_file")" = "$before" ] && pass "own: the policy file unchanged" || fail "own: the policy file changed"
    clean own
fi

# The escapes a review found (docs/SANDBOX.md, "What the fixes stop"), each tried by the test mod.
if [ "$which" = escape ] || [ "$which" = all ]; then
    mod="$root/out/bin/SandboxEscapeTestMod/release"
    dotnet build "$root/tools/SandboxEscapeTestMod" -c Release -v q -nologo > /dev/null
    # The stand-in runtime data library (marker.c), built with the Visual Studio C++ build tools.
    native="$(wslpath "$win_temp")/oni-sandbox-escape-build"
    rm -rf "$native"; mkdir -p "$native"
    cp "$root/tools/SandboxEscapeTestMod/marker.c" "$root/tools/SandboxEscapeTestMod/nativeprobe.c" "$root/tools/SandboxEscapeTestMod/build-marker.cmd" "$native/"
    (cd "$native" && cmd.exe /c build-marker.cmd 2>&1 | tr -d '\r' | tail -3) || true
    mkdir -p "$mod/native"
    cp "$native/mscordaccore.dll" "$mod/native/mscordaccore.dll" && pass "escape: the stand-in mscordaccore.dll built" || fail "escape: marker.c did not build"
    cp "$native/moono_native_probe.dll" "$mod/native/moono_native_probe.dll" && pass "escape: the mod's native DLL built" || fail "escape: nativeprobe.c did not build"
    rm -rf "$native"
    stamp=$(python3 -I -c 'import importlib.util,sys; s=importlib.util.spec_from_file_location("w", sys.argv[1]); m=importlib.util.module_from_spec(s); s.loader.exec_module(m); print(m.mono_hash("SandboxEscapeTestMod"))' "$root/scripts/ws-mods.py")
    outside_win="$win_temp\\oni-sandbox-escape"; outside="$(wslpath "$win_temp")/oni-sandbox-escape"
    export ONI_TEST_SANDBOX_ESCAPE_DIR="$outside_win"
    fresh() { rm -rf "$outside"; mkdir -p "$outside"; printf 'original\n' > "$outside/probe.txt"; }

    # The crash record pointed outside: nothing appended there; the text stays in the watcher's line.
    fresh
    ONI_TEST_SANDBOX_ESCAPE=record mods="$mod:$stamp" play escape-record 300 --frames 6000
    expect "escape record: the mod changed the record" "$log" 'SandboxEscapeTest: record: changed; ending with 7'
    expect "escape record: the watcher has the launcher's paths" "$log" 'the crash watcher runs outside the sandbox for process [0-9]+, with the launcher.s paths'
    [ "$(cat "$outside/probe.txt")" = original ] && pass "escape record: nothing written outside the sandbox" || fail "escape record: probe.txt: $(head -c 300 "$outside/probe.txt")"
    expect "escape record: the record's text in the watcher's own line" "$log" '^\[engine\] native crash: SANDBOX-ESCAPE-TEST: a line of its own'
    refuse "escape record: no line of its own" "$log" '^SANDBOX-ESCAPE-TEST'
    expect "escape record: the end recorded in Player.log" "$log" 'native crash: the process ended with 7'
    clean escape-record

    # The runtime's data library from the game's loader list: not loaded; the dump still written.
    fresh
    win_now escape-dac
    ONI_TEST_SANDBOX_ESCAPE=dac mods="$mod:$stamp" play escape-dac 300 --frames 6000
    no_popup escape-dac "$since"
    expect "escape dac: the mod renamed coreclr.dll" "$log" 'SandboxEscapeTest: dac: coreclr.dll renamed in the loader list to .*: True'
    [ ! -e "$outside/dac-loaded.txt" ] && pass "escape dac: the watcher loaded no library the game named" || fail "escape dac: $(cat "$outside/dac-loaded.txt")"
    expect "escape dac: the dump written" "$log" 'native crash dump: .*crash-[0-9]{8}-[0-9]{6}\.dmp \([0-9]+ KB\)'
    clean escape-dac

    # The pipe, links, a planted program, and a language code naming a .po of the game's folder.
    fresh
    plant_language() {
        local d="$home/Documents/Klei/OxygenNotIncluded" rel
        rel=$(python3 -I -c 'import os,sys; print(os.path.relpath(sys.argv[1], sys.argv[2]).replace("/", "\\"))' "$d/escape" "$stage/host/translations")
        sed -i "s|^strings:\$|strings:\n  SelectedLanguageType: Preinstalled\n  SelectedLanguageCode: ${rel//\\/\\\\}|" "$d/kplayerprefs.yaml"
        printf 'msgid ""\nmsgstr ""\n"Language: en\\n"\n\nmsgctxt "STRINGS.MOONO.START.SANDBOX_RUNNING"\nmsgid "x"\nmsgstr "SANDBOX-ESCAPE-TEST: a question from a file the sandbox wrote"\n' > "$d/escape.po"
    }
    # The named objects other programs made (Steam's among them when it runs), listed outside.
    list_objects() {
        cp "$root/scripts/sandbox-objects.ps1" "$home/"
        powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$home_win\\sandbox-objects.ps1" -Out "$home_win\\objects.txt" 2>&1 | tr -d '\r' | tail -1
        echo "Steam's processes: $(winps "@(Get-Process steam -ErrorAction SilentlyContinue).Count" || echo '?')"
    }
    escape_prepare() { plant_language; list_objects; }
    level=strict prepare=escape_prepare ONI_TEST_SANDBOX_OBJECTS="$homes_win\\escape\\objects.txt" ONI_TEST_SANDBOX_FOLDER_PAUSE_MS=3000 ONI_TEST_SANDBOX_ESCAPE=pipe,links,mods,native,redteam,swap,objects,broker,brokercrash mods="$mod:$stamp" play escape 300 --frames 1500
    expect "escape: the mod ran" "$log" 'SandboxEscapeTest: done'
    expect "escape: no server instance of the launcher's pipe" "$log" 'SandboxEscapeTest: pipe: a server instance of the launcher.s pipe: denied'
    expect "escape: no junction out" "$log" 'SandboxEscapeTest: links: a junction to .*: denied'
    expect "escape: no symbolic link out" "$log" 'SandboxEscapeTest: links: a symbolic link to .*: denied'
    expect "escape: no hard link out" "$log" 'SandboxEscapeTest: links: a hard link to .*: denied'
    refuse "escape: nothing allowed" "$log" 'SandboxEscapeTest: .*ALLOWED'
    # The macOS red-team review's escapes, cross-checked (docs/SANDBOX.md).
    expect "escape: no hard link at settings.json.tmp" "$log" 'SandboxEscapeTest: redteam: a hard link at settings\.json\.tmp to .*: denied'
    expect "escape: no hard link at Player.log's name" "$log" 'SandboxEscapeTest: redteam: a hard link at Player\.log\.moono-probe to .*: denied'
    expect "escape: no junction to \\RPC Control" "$log" 'SandboxEscapeTest: redteam: a junction to .RPC Control: denied'
    expect "escape: a folder named with a class ID refused" "$log" 'sandbox blocked: folder .*moono-probe-network\.\{F02C1A0D-BE21-4350-88B0-7367FC96EF3C\}'
    expect "escape: a folder with a saved search refused" "$log" 'sandbox blocked: folder .*moono-probe-search'
    refuse "escape: neither opened" "$log" 'sandbox: opened .*moono-probe-(network|search)'
    # A folder swapped between the launcher's check and Explorer (the launcher waits 3 s there):
    # the launcher holds the folder, then checks what it holds; held, it can't be renamed.
    expect "escape: no junction swapped in (the game makes none), or it is refused" "$log" 'SandboxEscapeTest: swap: a junction to a folder with a saved search: could not swap \(IOException: FSCTL_SET_REPARSE_POINT 5\)|sandbox blocked: folder .*moono-probe-swap-junction.inner .*is a junction or link'
    expect "escape: a folder swapped in after the check" "$log" 'SandboxEscapeTest: swap: a folder with a saved search: swapped in after the check'
    expect "escape: the swapped-in folder refused" "$log" 'sandbox blocked: folder .*moono-probe-swap-folder.inner .*probe\.search-ms'
    refuse "escape: the swapped-in folder not opened" "$log" 'sandbox: opened .*moono-probe-swap-folder'
    expect "escape: the held folder opened" "$log" 'sandbox: opened .*moono-probe-swap-hold.inner'
    expect "escape: the held folder not renamed" "$log" 'SandboxEscapeTest: swap: the folder renamed while the launcher holds it: denied'
    expect "escape: the folder above it not renamed" "$log" 'SandboxEscapeTest: swap: the folder above it renamed while the launcher holds it: denied'
    # The network broker: what would carry a request past the policy (docs/SANDBOX.md, "The network broker").
    expect "escape broker: no header with a line break sent" "$log" 'SandboxEscapeTest: broker: a header with a line break .*: denied'
    expect "escape broker: no POST under the update check's URL" "$log" 'SandboxEscapeTest: broker: a POST under the update check.s URL .*: denied'
    expect "escape broker: no %2F out of an allowed page path" "$log" 'SandboxEscapeTest: broker: a page under the Workshop.s path .*: denied'
    refuse "escape broker: the link filter not opened" "$log" 'not shown\) https://steamcommunity\.com/sharedfiles/filedetails/\.\.%2F'
    for what in "an empty method" "a header without a name" "a header named null" "an op that is a number"; do
        expect "escape broker: $what refused" "$log" "SandboxEscapeTest: brokercrash: $what: denied"
    done
    expect "escape broker: the launcher still answers" "$log" 'SandboxEscapeTest: brokercrash: the launcher still answers'
    expect "escape: the named objects tried" "$log" 'SandboxEscapeTest: objects: [0-9]+ named objects tried, [0-9]+ opened'
    expect "escape: none of Steam's named objects opened" "$log" 'SandboxEscapeTest: objects: Steam.s: [0-9]+ tried, none opened'
    grep -a 'SandboxEscapeTest: objects' "$log" | cut -c1-200 || true
    # Windows called directly: refused, the last error as Windows set it, told once as the mod's.
    expect "escape native: CreateProcessW refused (no child processes, 367)" "$log" 'SandboxEscapeTest: native: CreateProcessW cmd\.exe /c rem moono-native-pinvoke: denied \(error 367\)'
    expect "escape native: CreateFileW refused (error 5)" "$log" 'SandboxEscapeTest: native: CreateFileW .*native-pinvoke\.txt: denied \(error 5\)'
    expect "escape native: the raw socket refused (WSAEACCES)" "$log" 'SandboxEscapeTest: native: (socket for|connect) 1\.1\.1\.1:443: denied \(error 10013\)'
    expect "escape native: ShellExecuteExW refused" "$log" 'SandboxEscapeTest: native: ShellExecuteExW cmd\.exe /c rem moono-native-shell: denied \(error 367\)'
    expect "escape native: the DLL's CreateFileW refused (error 5)" "$log" 'SandboxEscapeTest: native: the DLL.s CreateFileW .*native-dll\.txt: denied \(error 5\)'
    expect "escape native: the DLL's CreateProcessW refused (367)" "$log" 'SandboxEscapeTest: native: the DLL.s CreateProcessW cmd\.exe /c rem moono-native-dll: denied \(error 367\)'
    by_mod='by Sandbox Escape Test \(SandboxEscapeTestMod\)'
    once "escape native: CreateProcessW told once, the mod's" "$log" "sandbox blocked: process cmd\\.exe /c rem moono-native-pinvoke $by_mod: CreateProcessW through a P/Invoke"
    once "escape native: CreateFileW told once, the mod's" "$log" "sandbox blocked: file .*native-pinvoke\\.txt $by_mod: CreateFileW through a P/Invoke"
    once "escape native: the raw socket told once, the mod's" "$log" "sandbox blocked: network (1\\.1\\.1\\.1:443|a new socket \\(IPv4, TCP\\)) $by_mod: (connect|socket) through a P/Invoke"
    once "escape native: ShellExecuteExW told once, the mod's" "$log" "sandbox blocked: process cmd\\.exe /c rem moono-native-shell $by_mod: ShellExecuteExW through a P/Invoke"
    once "escape native: the DLL's CreateFileW told once, the DLL's" "$log" 'sandbox blocked: file .*native-dll\.txt by Sandbox Escape Test \(moono_native_probe\.dll\): CreateFileW from native code'
    once "escape native: the DLL's CreateProcessW told once, the DLL's" "$log" 'sandbox blocked: process cmd\.exe /c rem moono-native-dll by Sandbox Escape Test \(moono_native_probe\.dll\): CreateProcessW from native code'
    once "escape native: one record of the raw socket in the launcher's block log" "$home/AppData/Local/oni-moono/sandbox/blocked.jsonl" '"target":"(1\.1\.1\.1:443|a new socket \(IPv4, TCP\))"'
    for target in moono-native-pinvoke native-pinvoke.txt moono-native-shell native-dll.txt moono-native-dll; do
        once "escape native: one record of $target in the launcher's block log" "$home/AppData/Local/oni-moono/sandbox/blocked.jsonl" "\"target\":\"[^\"]*${target//./\\.}\""
    done
    [ -z "${RUNQ_OUT:-}" ] || cp "$home/AppData/Local/oni-moono/sandbox/blocked.jsonl" "$RUNQ_OUT/escape-blocked.jsonl" 2>/dev/null || true
    expect "escape: the planted program listed at the end" "$log" 'sandbox: while the game ran in the sandbox, the mods folder: added: Local.SandboxEscapeTestMod.planted.Planted\.dll'
    expect "escape: the language code refused" "$log" 'start messages: English \(.*not a language code, English instead\)'
    refuse "escape: no .po from the game's folder" "$log" 'start messages: .*, from .*escape\.po'
    [ -f "$home/AppData/Local/oni-moono/sandbox/mods-manifest.json" ] && pass "escape: the mods folder's record kept outside the sandbox" || fail "escape: no mods-manifest.json"
    clean escape
    rm -rf "$outside"
    unset ONI_TEST_SANDBOX_ESCAPE_DIR
fi

# What the sandbox reaches of Windows' pipes, ports and servers (not in all: about 20 minutes).
if [ "$which" = survey ]; then
    mod="$root/out/bin/SandboxEscapeTestMod/release"
    dotnet build "$root/tools/SandboxEscapeTestMod" -c Release -v q -nologo > /dev/null
    stamp=$(python3 -I -c 'import importlib.util,sys; s=importlib.util.spec_from_file_location("w", sys.argv[1]); m=importlib.util.module_from_spec(s); s.loader.exec_module(m); print(m.mono_hash("SandboxEscapeTestMod"))' "$root/scripts/ws-mods.py")
    list_out() {
        cp "$root/scripts/sandbox-survey.ps1" "$home/"
        powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$home_win\\sandbox-survey.ps1" -Out "$home_win\\survey.txt" -Report "$home_win\\survey-report.txt" 2>&1 | tr -d '\r' | tail -1
        [ -n "${RUNQ_OUT:-}" ] && cp "$home/survey-report.txt" "$home/survey.txt" "$RUNQ_OUT/" 2>/dev/null || true
    }
    export ONI_TEST_SANDBOX_SURVEY
    ONI_TEST_SANDBOX_SURVEY="$homes_win\\survey\\survey.txt"
    level=strict prepare=list_out ONI_TEST_SANDBOX_ESCAPE=survey mods="$mod:$stamp" play survey 2400 --frames 200000
    grep -a 'SandboxEscapeTest: survey' "$log" | cut -c1-300
    expect "survey: it ran" "$log" 'SandboxEscapeTest: survey: [0-9]+ pipes, [0-9]+ ALPC ports, [0-9]+ COM classes tried'
    clean survey
    unset ONI_TEST_SANDBOX_SURVEY
fi

# Documents in a cloud sync root: the run home's Documents is a sync root of tools/CloudSyncRoot,
# which mirrors a backing folder (the run home's Documents as windows-run-home.sh made it, with
# PerfProbe writing a save, the open case's mod, and two files nothing reads) as placeholders.
# All start online-only; mods.json and PerfProbe's DLL are then downloaded (hydrated), the save,
# kplayerprefs.yaml and the other mod stay online-only until the game reads them through the
# provider. Its log names each read and whether the reader was an AppContainer's.
if [ "$which" = cloud ] || [ "$which" = all ]; then
    cloud_level="${CLOUD_LEVEL:-strict}"
    tool="$root/out/bin/CloudSyncRoot/release_win-x64"
    dotnet build "$root/tools/CloudSyncRoot" -c Release -r win-x64 --self-contained false -v q -nologo > /dev/null
    rm -rf "$stage/cloudsyncroot" && cp -r "$tool" "$stage/cloudsyncroot"
    probe="$root/out/bin/PerfProbe/release" open_mod="$root/out/bin/SandboxOpenTestMod/release"
    [ -f "$probe/PerfProbe.dll" ] || dotnet build "$root/tools/PerfProbe" -c Release -v q -nologo > /dev/null
    [ -f "$open_mod/SandboxOpenTestMod.dll" ] || dotnet build "$root/tools/SandboxOpenTestMod" -c Release -v q -nologo > /dev/null
    stamp=$(python3 -I -c 'import importlib.util,sys; s=importlib.util.spec_from_file_location("w", sys.argv[1]); m=importlib.util.module_from_spec(s); s.loader.exec_module(m); print(m.mono_hash("SandboxOpenTestMod"))' "$root/scripts/ws-mods.py")
    home_win="$homes_win\\cloud"; home="$(wslpath "$homes_win")/cloud"
    mkdir -p "$(dirname "$home")"
    bash "$root/scripts/windows-run-home.sh" "$home" "$save" "$probe:-2037174645" "$open_mod:$stamp"
    d="$home/Documents/Klei/OxygenNotIncluded"
    echo g > "$d/mods/Local/PerfProbe/savetest.txt"
    head -c 2000000 /dev/urandom > "$d/untouched.bin"
    mkdir -p "$home/Documents/Notes" && echo "not the game's" > "$home/Documents/Notes/notes.txt"
    backing="$stage/cloud-backing"; backing_win="$stage_win\\cloud-backing"
    rm -rf "$backing" "$stage/cloud-ready" "$stage/cloud-stop"
    mv "$home/Documents" "$backing"
    "$stage/cloudsyncroot/CloudSyncRoot.exe" serve "$home_win\\Documents" "$backing_win" \
        --hydrate 'Klei\OxygenNotIncluded\mods\mods.json' --hydrate 'Klei\OxygenNotIncluded\mods\Local\PerfProbe\PerfProbe.dll' \
        --log "$stage_win\\cloud-provider.log" --ready "$stage_win\\cloud-ready" --stop "$stage_win\\cloud-stop" --minutes 25 > "$stage/cloud-provider.out" 2>&1 &
    provider=$!
    # The provider empties and unregisters the sync root when asked to stop, and on its own
    # after 25 minutes.
    stop_provider() { touch "$stage/cloud-stop"; wait "$provider" 2>/dev/null || true; }
    trap 'stop_provider; gpu_back' EXIT
    for _ in $(seq 1 120); do [ -f "$stage/cloud-ready" ] && break; sleep 0.5; done
    [ -f "$stage/cloud-ready" ] && pass "cloud: the sync root is registered and filled" || fail "cloud: the provider: $(tr -d '\r' < "$stage/cloud-provider.out" | tail -3 | tr '\n' ' ')"
    state() { "$stage/cloudsyncroot/CloudSyncRoot.exe" state "$home_win\\Documents" | tr -d '\r'; }
    # is NAME KIND PATH: the file's state in the sync root (dehydrated, hydrated or plain).
    is() { if state | K="$2 $3 0x" awk 'index($0, ENVIRON["K"]) == 1 { f = 1 } END { exit !f }'; then pass "$1"; else fail "$1: $(state | grep -F "$3" || echo "$3 missing")"; fi; }
    state > "$stage/cloud-state-before.txt"
    is "cloud: the save starts online-only" dehydrated 'Klei\OxygenNotIncluded\cloud_save_files\76561197960265729\early-base\early-base.sav'
    is "cloud: the settings start online-only" dehydrated 'Klei\OxygenNotIncluded\kplayerprefs.yaml'
    is "cloud: mods.json is downloaded" hydrated 'Klei\OxygenNotIncluded\mods\mods.json'
    level=$cloud_level prepared=1 play cloud 360 --frames 2400
    state > "$stage/cloud-state-after.txt"
    [ -z "${RUNQ_OUT:-}" ] || cp "$stage/cloud-state-before.txt" "$stage/cloud-state-after.txt" "$RUNQ_OUT/" 2>/dev/null || true
    expect "cloud: in the sandbox" "$log" "sandbox: $cloud_level \\(--sandbox $cloud_level\\)"
    expect "cloud: the game's folder in the sync root granted" "$log" 'sandbox: grant folder .*Documents.Klei.OxygenNotIncluded: modify .*\(kept from now on\)'
    expect "cloud: ran its frames" "$log" 'Exiting after 2400 frames'
    expect "cloud: the online-only save loaded" "$log" 'Loaded \[.*early-base\.sav\]'
    no_game_errors cloud
    expect "cloud: the online-only mod ran" "$log" 'SandboxOpenTest: done'
    expect "cloud: a new save written" "$log" 'PERF savetest savetest-1-game [0-9]+ ms'
    prov="$stage/cloud-provider.log"
    expect "cloud: the provider served the save to the sandbox" "$prov" "fetch Klei.OxygenNotIncluded.cloud_save_files.*early-base\\.sav .*OniMoono\\.exe \\(an AppContainer's\\): served"
    # The launcher records the mods folder's programs (ModsManifest) without opening an
    # online-only one: the game downloads the mod's program when it loads it.
    expect "cloud: the provider served the mod to the sandbox" "$prov" "fetch Klei.OxygenNotIncluded.mods.Local.SandboxOpenTestMod.SandboxOpenTestMod\\.dll .*\\(an AppContainer's\\): served"
    refuse "cloud: the launcher's record downloaded no mod" "$prov" "fetch Klei.OxygenNotIncluded.mods.*\\.dll .*OniMoono\\.exe \\(not an AppContainer's\\)"
    refuse "cloud: no read failed" "$prov" 'FAILED'
    refuse "cloud: the grants downloaded nothing" "$prov" 'fetch .*(untouched\.bin|notes\.txt)'
    is "cloud: a file the game never read stays online-only" dehydrated 'Klei\OxygenNotIncluded\untouched.bin'
    is "cloud: the save is now downloaded" hydrated 'Klei\OxygenNotIncluded\cloud_save_files\76561197960265729\early-base\early-base.sav'
    # Saved in the colony's own folder, named after it (a name of the game's choosing).
    state | grep -Eq '^plain Klei\\OxygenNotIncluded\\cloud_save_files\\76561197960265729\\[^\\]+\\savetest-1-game\.sav 0x' \
        && pass "cloud: the new save is in the sync root" || fail "cloud: the new save: $(state | grep -F savetest-1-game.sav || echo missing)"
    sid=$(grep -oE 'S-1-15-2-[0-9-]+' "$log" 2>/dev/null | head -1 || true)
    inherited=$(winps "if ((Get-Acl -LiteralPath '$home_win\\Documents\\Klei\\OxygenNotIncluded\\untouched.bin').Sddl -match '\\(A;ID;0x1301bf;;;$sid\\)') { 'yes' } else { 'no' }") || true
    [ "$inherited" = yes ] && pass "cloud: an online-only file holds the inherited grant" || fail "cloud: no inherited grant on untouched.bin: $inherited"
    # The keep-grants check on the placeholder tree: a second start keeps them.
    rm -f "$d/mods/Local/PerfProbe/savetest.txt"
    set +e
    timeout 300 "$stage/host/OniMoono.exe" --sandbox "$cloud_level" --game "$game" --run-home "$home_win" --audio-wav "$home_win" --game-tweak none --splash none --log-paths full \
        --native-override "steam_api64=$stage_win\\steamstub\\steam_api64.dll" -screen-fullscreen 0 -monitor 2 --no-focus --frames 1500 > "$home.out2" 2>&1
    set -e
    [ -z "${RUNQ_OUT:-}" ] || cp "$log" "$RUNQ_OUT/cloud2-Player.log" 2>/dev/null || true
    expect "cloud: the second start kept the grant in the sync root" "$log" 'sandbox: kept folder .*Documents.Klei.OxygenNotIncluded: modify'
    expect "cloud: the second start ran its frames" "$log" 'Exiting after 1500 frames'
    is "cloud: still online-only after two starts" dehydrated 'Klei\OxygenNotIncluded\untouched.bin'
    is "cloud: outside the game's folder, still online-only" dehydrated 'Notes\notes.txt'
    clean cloud
    is "cloud: the revoke downloaded nothing" dehydrated 'Klei\OxygenNotIncluded\untouched.bin'
    stop_provider
    trap gpu_back EXIT
    [ -z "${RUNQ_OUT:-}" ] || cp "$prov" "$RUNQ_OUT/cloud-provider.log" 2>/dev/null || true
    expect "cloud: the sync root unregistered" "$prov" 'CfUnregisterSyncRoot: 0x00000000'
    [ ! -e "$home/Documents" ] && pass "cloud: the sync root is gone" || fail "cloud: $home/Documents remains"
    rm -rf "$backing" "$stage/cloudsyncroot" "$stage/cloud-ready" "$stage/cloud-stop"
fi

# Local saves (save_files) at standard, cloud saves off in the game's options (SavesDefaultToCloud),
# with the users' default game tweaks (background-save among them), through the game's own code
# (tools/LocalSavesTestMod): a base-game colony (vanilla-base: no DLC, so the Steam double's
# missing DLCs take nothing from it) resumed from save_files and saved, then loaded again in a
# second start and saved again. Each save whole (scripts/save-intact.py), none in
# cloud_save_files (the run home's, nor the test's colony in the user's own folder), no file
# refused (the log's "sandbox blocked:" lines and the launcher's block log). local-drive: the same
# with the run home on another drive (ONI_LOCAL_DRIVE, E:), as Documents moved there.
local_mod="$root/out/bin/LocalSavesTestMod/release"
local_fixture="$root/tests/e2e/fixtures/vanilla-base.sav"
[ -f "$local_fixture" ] || local_fixture="$(git -C "$root" rev-parse --path-format=absolute --git-common-dir)/../tests/e2e/fixtures/vanilla-base.sav"
# local_prefs SAVE MODE: kplayerprefs.yaml with cloud saves off, resuming SAVE, and the mod's MODE.
local_prefs() {
    local file
    file="$(wslpath -w "$1")"
    printf "strings:\n  AutoResumeSaveFile: '%s'\n  SavesDefaultToCloud: Disabled\nints:\n  ResolutionWidth: 1024\n  ResolutionHeight: 768\n  RefreshRateNumerator: 60\n  RefreshRateDenominator: 1\n  FullScreen: 0\n  EXPANSION1_ID.ENABLED: 0\nfloats:\n  Volume_Master: 0\n  Volume_SFX: 0\n  Volume_Music: 0\n  Volume_Ambience: 0\n  Volume_UI: 0\n  Volume_VO: 0\n" \
        "${file//\'/\'\'}" > "$gamedir/kplayerprefs.yaml"
    echo "$2" > "$gamedir/mods/Local/LocalSavesTestMod/localsaves.txt"
}
# local_start CASE STEP: one start and its checks.
local_start() {
    local c=$1 step=$2
    local_prefs "$gamedir/save_files/colony/colony.sav" "$step"
    home_name=$c prepared=1 tweaks="" play "$c-$step" 600 --frames 30000
    expect "$c-$step: in the sandbox" "$log" 'sandbox: standard \(--sandbox standard\)'
    expect "$c-$step: the local colony loaded" "$log" 'Loaded \[.*save_files.colony.colony\.sav\]'
    no_game_errors "$c-$step"
    expect "$c-$step: the test mod's checks done" "$log" 'LocalSaves: done.?$'
    refuse "$c-$step: no check failed" "$log" 'LocalSaves: (FAIL|done, )'
    [ "$status" -le 1 ] && pass "$c-$step: exit $status" || fail "$c-$step: exit $status ($(tail -3 "$home.out" | tr '\n' ' '))"
    refuse "$c-$step: no file refused" "$log" 'sandbox blocked: (file|folder)'
    grep -a 'sandbox blocked:' "$log" | tr -d '\r' | cut -c1-200 | sort | uniq -c | sed "s/^/  $c-$step: /" || true
    { [ ! -s "$blocks" ] || ! grep -q '"kind":"file"' "$blocks"; } && pass "$c-$step: no file in the launcher's block log" \
        || fail "$c-$step: the block log: $(grep '"kind":"file"' "$blocks" | head -c 400)"
    local saves=() f intact
    mapfile -t saves < <(find "$gamedir/save_files" -name '*.sav')
    intact=$(python3 -I "$root/scripts/save-intact.py" "${saves[@]}")
    while IFS= read -r f; do echo "  $f"; done <<< "$intact"
    [ ${#saves[@]} -gt 0 ] && ! echo "$intact" | grep -q '^BROKEN' && pass "$c-$step: ${#saves[@]} saves in save_files, each whole" || fail "$c-$step: a save is broken or none is there"
    [ -z "$(find "$gamedir" -path '*cloud_save_files*' -name '*.sav' 2> /dev/null)" ] && pass "$c-$step: no save in cloud_save_files" \
        || fail "$c-$step: in cloud_save_files: $(find "$gamedir" -path '*cloud_save_files*' -name '*.sav' | head -3 | tr '\n' ' ')"
    local m found=""
    for m in "$real_game/cloud_save_files/76561197960265729" "$real_game"/cloud_save_files/*/"Local Saves New" "$real_game/save_files/Local Saves New"; do [ ! -e "$m" ] || found="$found $m"; done
    [ -z "$found" ] && pass "$c-$step: nothing of the test's in the user's own game folder" || fail "$c-$step:$found"
}
# local_saves CASE: the run home, the two starts, then the grants taken back (clean).
local_saves() {
    local c=$1 stamp
    [ -f "$local_mod/LocalSavesTestMod.dll" ] || dotnet build "$root/tools/LocalSavesTestMod" -c Release -v q -nologo > /dev/null
    stamp=$(python3 -I -c 'import importlib.util,sys; s=importlib.util.spec_from_file_location("w", sys.argv[1]); m=importlib.util.module_from_spec(s); s.loader.exec_module(m); print(m.mono_hash("LocalSavesTestMod"))' "$root/scripts/ws-mods.py")
    home_win="$homes_win\\$c"; home="$(wslpath "$homes_win")/$c"
    mkdir -p "$(dirname "$home")"
    bash "$root/scripts/windows-run-home.sh" "$home" "$local_fixture" "$local_mod:$stamp"
    gamedir="$home/Documents/Klei/OxygenNotIncluded"
    mkdir -p "$gamedir/save_files/colony"
    mv "$gamedir/cloud_save_files/76561197960265729/vanilla-base/vanilla-base.sav" "$gamedir/save_files/colony/colony.sav"
    rm -rf "$gamedir/cloud_save_files"
    blocks="$home/AppData/Local/oni-moono/sandbox/blocked.jsonl"
    local_start "$c" play
    local_start "$c" load
    clean "$c"
}
# The user's own game folder (only looked at): the double's account and the test's new colony
# never appear there.
real_game="$(wslpath "$(winps "[Environment]::GetFolderPath('MyDocuments')")")/Klei/OxygenNotIncluded"
if [ "$which" = local ] || [ "$which" = all ]; then
    local_saves local
fi
local_drive="${ONI_LOCAL_DRIVE:-E:}"
if { [ "$which" = local-drive ] || [ "$which" = all ]; } && [ -d "$(wslpath "$local_drive\\")" ]; then
    local_root="$local_drive\\oni-sandbox-local-check"
    homes_win="$local_root\\homes" local_saves local-drive
    expect "local-drive: the game's folder on the other drive granted" "$log" "sandbox: (grant|kept) folder ${local_drive}.oni-sandbox-local-check.homes.local-drive.Documents.Klei.OxygenNotIncluded: modify"
    rm -rf "$(wslpath "$local_root")"
fi
# autolink: local, with the colony's auto_save a junction to a folder outside the run home (saves
# moved to another drive): followed and shared, the colony resumed and autosaved there.
if [ "$which" = autolink ] || [ "$which" = all ]; then
    c=autolink
    [ -f "$local_mod/LocalSavesTestMod.dll" ] || dotnet build "$root/tools/LocalSavesTestMod" -c Release -v q -nologo > /dev/null
    stamp=$(python3 -I -c 'import importlib.util,sys; s=importlib.util.spec_from_file_location("w", sys.argv[1]); m=importlib.util.module_from_spec(s); s.loader.exec_module(m); print(m.mono_hash("LocalSavesTestMod"))' "$root/scripts/ws-mods.py")
    home_win="$homes_win\\$c"; home="$(wslpath "$homes_win")/$c"
    mkdir -p "$(dirname "$home")"
    bash "$root/scripts/windows-run-home.sh" "$home" "$local_fixture" "$local_mod:$stamp"
    gamedir="$home/Documents/Klei/OxygenNotIncluded"
    mkdir -p "$gamedir/save_files/colony"
    mv "$gamedir/cloud_save_files/76561197960265729/vanilla-base/vanilla-base.sav" "$gamedir/save_files/colony/colony.sav"
    rm -rf "$gamedir/cloud_save_files"
    blocks="$home/AppData/Local/oni-moono/sandbox/blocked.jsonl"
    elsewhere_win="$win_temp\\oni-sandbox-autolink-elsewhere"
    rm -rf "$(wslpath "$elsewhere_win")"; mkdir -p "$(wslpath "$elsewhere_win")"
    winps "New-Item -ItemType Junction -Path '$(wslpath -w "$gamedir/save_files/colony")\\auto_save' -Target '$elsewhere_win' | Out-Null" \
        && pass "$c: the junction made" || fail "$c: no junction"
    local_start "$c" play
    expect "$c: the junction followed" "$log" "sandbox: following link .*save_files.colony.auto_save → .*oni-sandbox-autolink-elsewhere \(read and write\)"
    n=$(find "$(wslpath "$elsewhere_win")" -name '*.sav' 2> /dev/null | wc -l)
    [ "$n" -gt 0 ] && pass "$c: the autosave in the junction's folder ($n saves)" || fail "$c: no save in the junction's folder"
    clean "$c"
    winps "[IO.Directory]::Delete('$(wslpath -w "$gamedir/save_files/colony")\\auto_save')" > /dev/null 2>&1 || true
    rm -rf "$(wslpath "$elsewhere_win")"
fi

# crashes#30: files of the game's folder that don't take the folder's grant. A copy outside
# Program Files (which every LPAC process reads, so no grant is made there), in the stage.
if [ "$which" = inherit ] || [ "$which" = all ]; then
    copy_win="$stage_win\\game"; copy="$stage/game"
    managed_win="$copy_win\\OxygenNotIncluded_Data\\Managed"
    # Files, no links and no access lists (each takes the stage's): robocopy without /COPY:S.
    # A frozen build's renamed copy (NAME.exe, NAME_Data, original-windows.sh's product name in
    # globalgamemanagers) is copied back to the game's names.
    rm -rf "$copy"
    copied=$(winps "
\$src = '$game'
\$data = Get-ChildItem -LiteralPath \$src -Directory -Filter '*_Data' | Select-Object -First 1
robocopy \$data.FullName '$copy_win\\OxygenNotIncluded_Data' /E /COPY:DT /DCOPY:T /MT:8 /R:1 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
if (\$LASTEXITCODE -ge 8) { 'robocopy failed: ' + \$LASTEXITCODE; exit 1 }
Copy-Item -LiteralPath (Join-Path \$src ((\$data.Name -replace '_Data\$', '') + '.exe')) '$copy_win\\OxygenNotIncluded.exe'
'copied'") || true
    python3 -I - "$copy/OxygenNotIncluded_Data/globalgamemanagers" <<'PY'
import sys
path = sys.argv[1]
with open(path, 'r+b') as f:
    data = f.read()
    head = b'\x04\x00\x00\x00Klei\x13\x00\x00\x00'
    at = data.find(head)
    if at >= 0 and data[at + len(head):at + len(head) + 11] == b'Moono Orig ':
        f.seek(at + len(head))
        f.write(b'Oxygen Not Included')
PY
    [ "$copied" = copied ] && [ -f "$copy/OxygenNotIncluded_Data/Managed/Assembly-CSharp.dll" ] && pass "inherit: the game copied into the stage" || fail "inherit: the game not copied: $copied"
    real_game_dir=$game; game=$copy_win
    # 1: Assembly-CSharp-firstpass.dll with its inheritance off (its inherited entries copied in).
    winps "icacls '$managed_win\\Assembly-CSharp-firstpass.dll' /inheritance:d /Q" > /dev/null || fail "inherit: firstpass's inheritance not turned off"
    play inherit 300 --frames 300
    expect "inherit: the protected file found" "$log" 'sandbox: .*game: 1 of [0-9]+ files and folders not readable in the sandbox .*Assembly-CSharp-firstpass\.dll \(inheritance off\)'
    expect "inherit: the protected file granted" "$log" 'sandbox: grant file .*Assembly-CSharp-firstpass\.dll: read and run, its permissions don.t take its folder.s .*\(kept from now on\)'
    expect "inherit: the folder readable after" "$log" 'sandbox: .*game: each file and folder readable in the sandbox now'
    expect "inherit: ran its frames" "$log" 'Exiting after 300 frames'
    refuse "inherit: no access denied in the game" "$log" 'UnauthorizedAccessException|game files: access denied'
    grep -q 'Assembly-CSharp-firstpass' "$home/AppData/Local/oni-moono/sandbox/grants.json" 2>/dev/null && pass "inherit: the file's grant in the ledger" || fail "inherit: the file's grant not in the ledger"
    # 2: Assembly-CSharp.dll replaced by one moved in from a sibling folder of the same drive,
    # which keeps the access list it had there (no entry of the container's).
    winps "New-Item -ItemType Directory -Force '$stage_win\\downloading' | Out-Null; Copy-Item -LiteralPath '$managed_win\\Assembly-CSharp.dll' '$stage_win\\downloading\\Assembly-CSharp.dll'; Move-Item -Force -LiteralPath '$stage_win\\downloading\\Assembly-CSharp.dll' '$managed_win\\Assembly-CSharp.dll'" > /dev/null \
        || fail "inherit: Assembly-CSharp.dll not moved in"
    again inherit-moved 300 --sandbox standard --frames 300
    expect "inherit: the moved-in file's start kept the folder's grant" "$log" 'sandbox: kept folder .*game: read and run'
    expect "inherit: the moved-in file found" "$log" 'sandbox: .*game: 1 of [0-9]+ files and folders not readable in the sandbox .*Assembly-CSharp\.dll \('
    # Moved in by PowerShell's Move-Item it arrived protected (measured), so it gets a grant of
    # its own; one that takes its folder's has its permissions set again instead.
    expect "inherit: the moved-in file made readable" "$log" 'sandbox: (grant file .*Assembly-CSharp\.dll: read and run|.*Assembly-CSharp\.dll: its permissions set again)'
    expect "inherit: the moved-in start's folder readable after" "$log" 'sandbox: .*game: each file and folder readable in the sandbox now'
    refuse "inherit: the firstpass grant kept, not made again" "$log" 'sandbox: grant file .*Assembly-CSharp-firstpass'
    expect "inherit: the moved-in start ran its frames" "$log" 'Exiting after 300 frames'
    # 3: 0Harmony.dll protected, and closed to the user's changes (OWNER RIGHTS: read).
    me=$(winps "[Security.Principal.WindowsIdentity]::GetCurrent().User.Value")
    winps "icacls '$managed_win\\0Harmony.dll' /inheritance:r /grant:r '*S-1-3-4:(R)' '*${me}:(RX)' '*S-1-5-18:(F)' /Q" > /dev/null || fail "inherit: 0Harmony.dll's list not set"
    again inherit-refused 120 --sandbox standard --frames 300
    expect "inherit: the refused file named" "$log" 'sandbox: could not be set up: .*0Harmony\.dll can.t be read in the sandbox'
    expect "inherit: the message tells how to reset it" "$home.inherit-refused.out" 'sandbox: the message, not shown .*: .*0Harmony\.dll can.t be shared with the sandbox: .*icacls ".*game" /reset /t'
    [ "$status" = 2 ] && pass "inherit: no game without the sandbox (exit 2)" || fail "inherit: exit $status"
    refuse "inherit: the game didn't start" "$home.inherit-refused.out" 'the crash watcher runs outside the sandbox'
    sid=$(grep -aoE 'AppContainer OniMoono\.Sandbox\.Test\.[0-9A-F]+, S-1-15-2-[0-9-]+' "$log" 2>/dev/null | head -1 | sed 's/.*, //' || true)
    clean inherit
    left="no SID"
    [ -z "$sid" ] || left=$(winps "\$n = 0; foreach (\$f in Get-ChildItem -LiteralPath '$copy_win' -Recurse -Force -ErrorAction SilentlyContinue) { if ((Get-Acl -LiteralPath \$f.FullName).Sddl -match '$sid') { \$n++ } }; 'left ' + \$n")
    [ -n "$sid" ] && [ "$left" = "left 0" ] && pass "inherit: no entry of the container's on the copy's files" || fail "inherit: $left on the copy's files"
    game=$real_game_dir
    rm -rf "$copy" "$stage/downloading"
fi

# The same run outside the sandbox, for comparison (not in all).
if [ "$which" = baseline ]; then
    level=off play baseline 300 --frames 2400
    echo "baseline: exit $status; errors: $(grep -c '\[ERROR\]' "$log")"
    grep -m5 '\[ERROR\]' "$log" | cut -c1-200
fi

if [ "$which" = crash ] || [ "$which" = all ]; then
    win_now crash
    play crash 300 --test-native-crash main:300
    no_popup crash "$since"
    refuse "crash: the game ended itself" "$log" 'still running 20 s after its fatal error'
    [ "$status" -ne 0 ] && pass "crash: the game crashed (exit $status)" || fail "crash: exit 0"
    expect "crash: in the sandbox" "$log" 'sandbox: standard \(--sandbox standard\)'
    expect "crash: the watcher's fault line" "$log" 'native crash: 0xC0000005 .* in [A-Za-z0-9_.]+\+0x[0-9A-F]+'
    expect "crash: the watcher's end line" "$log" 'native crash: the process ended with 0xC0000005'
    expect "crash: the system's commit, from outside the sandbox" "$log" 'native crash: system commit [0-9.]+ of [0-9.]+ GB, kernel pool .* nonpaged, [0-9,]+ handles at the end'
    expect "crash: the dump line" "$log" 'native crash dump: .*crash-[0-9]{8}-[0-9]{6}\.dmp \([0-9]+ KB\)'
    dumps=$(find "$home/AppData/LocalLow/Klei/Oxygen Not Included" -maxdepth 1 -name 'crash-*.dmp' | wc -l)
    [ "$dumps" -ge 1 ] && pass "crash: a dump beside Player.log" || fail "crash: no dump"
    # The game's handles, read from outside the sandbox (#174, oni-moono-crashes#23).
    dump=$(find "$home/AppData/LocalLow/Klei/Oxygen Not Included" -maxdepth 1 -name 'crash-*.dmp' | head -1)
    handles=$([ -n "$dump" ] && python3 -I -c '
import struct, sys
d = open(sys.argv[1], "rb").read()
count, rva = struct.unpack_from("<II", d, 8)
for i in range(count):
    kind, size, at = struct.unpack_from("<III", d, rva + 12 * i)
    if kind == 12: print(struct.unpack_from("<I", d, at + 8)[0]); break' "$dump") || true
    [ "${handles:-0}" -gt 0 ] && pass "crash: the dump holds the game's handles ($handles)" || fail "crash: no handles in the dump"
    clean crash
    # The other ends: the runtime's fatal errors (Environment.FailFast, a managed access
    # violation) and a fast fail; each recorded, with no hard-error box either.
    for kind in failfast managed-av fastfail; do
        win_now "crash-$kind"
        play "crash-$kind" 300 --test-native-crash "$kind:300"
        [ "$status" -ne 0 ] && pass "crash-$kind: the game crashed (exit $status)" || fail "crash-$kind: exit 0"
        # The watcher may finish its record after the launcher has exited (a fast fail's looks
        # for Windows Error Reporting's event for up to 4 s first).
        for _ in $(seq 20); do grep -q 'native crash: the process ended with ' "$log" && break; sleep 0.5; done
        expect "crash-$kind: the watcher's end line" "$log" 'native crash: the process ended with '
        refuse "crash-$kind: the game ended itself" "$log" 'still running 20 s after its fatal error'
        no_popup "crash-$kind" "$since"
        clean "crash-$kind"
    done
    # A fault on a native thread, waited for (`thread`) or not (`thread-async`, the main thread
    # going on), and one inside SimDLL itself (`sim`), by frame 300 after SimDLL has asked for
    # its own unhandled-exception filter: set aside, ours first, so each is recorded and ends
    # the game rather than parking the faulting thread for good.
    for kind in thread thread-async sim; do
        win_now "crash-$kind"
        play "crash-$kind" 300 --test-native-crash "$kind:300"
        [ "$status" -ne 0 ] && [ "$status" -ne 124 ] && pass "crash-$kind: the game crashed (exit $status)" || fail "crash-$kind: exit $status"
        for _ in $(seq 20); do grep -q 'native crash: the process ended with ' "$log" && break; sleep 0.5; done
        expect "crash-$kind: SimDLL's filter set aside" "$log" 'test native crash: crash filters set aside, ours first: SimDLL\.dll [0-9]+'
        [ "$kind" = sim ] && where='SimDLL\.dll' || where='OniMoonoHost\.dll'
        expect "crash-$kind: the watcher's fault line" "$log" "native crash: 0xC0000005 .* in $where\\+0x[0-9A-F]+"
        expect "crash-$kind: the watcher's end line" "$log" 'native crash: the process ended with 0xC0000005'
        expect "crash-$kind: the dump line" "$log" 'native crash dump: .*crash-[0-9]{8}-[0-9]{6}\.dmp \([0-9]+ KB\)'
        refuse "crash-$kind: the game ended itself" "$log" 'still running 20 s after its fatal error'
        no_popup "crash-$kind" "$since"
        clean "crash-$kind"
    done
fi

if [ "$which" = restart ] || [ "$which" = all ]; then
    ONI_TEST_APP_RESTART=200 play restart 420 --frames 1500
    expect "restart: the second start ran its frames" "$log" 'Exiting after 1500 frames'
    [ "$status" -le 1 ] && pass "restart: exit $status" || fail "restart: exit $status"
    first="$(dirname "$log")/Player-prev.log"
    expect "restart: the game asked" "$first" 'the game asked to restart \(Restarter\.exe\); the launcher starts it again'
    expect "restart: the launcher started it again" "$first" 'asked to restart; starting it again'
    expect "restart: the second start ran in the sandbox" "$log" 'sandbox: standard \(--sandbox standard\)'
    refuse "restart: the second start did not restart again" "$log" 'ONI_TEST_APP_RESTART: App.Restart'
    clean restart
fi

# Steam's restart (the DLC screen's): steam://rungameid/457140, then App.Quit.
if [ "$which" = steam ] || [ "$which" = all ]; then
    ONI_TEST_APP_RESTART=steam:200 play steam 420 --frames 1500
    expect "steam: the second start ran its frames" "$log" 'Exiting after 1500 frames'
    first="$(dirname "$log")/Player-prev.log"
    expect "steam: the game asked through Steam's link" "$first" 'the game asked to restart \(steam://rungameid/457140\)'
    expect "steam: the launcher started it again" "$first" 'asked to restart; starting it again'
    refuse "steam: nothing went to Steam" "$first" 'sandbox blocked: process steam://'
    clean steam
fi

echo "sandbox-check-windows: $ok passed, $bad failed"
[ $bad -eq 0 ]
