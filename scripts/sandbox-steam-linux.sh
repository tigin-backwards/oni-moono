#!/usr/bin/env bash
# The sandbox with a real, signed-in Steam (docs/SANDBOX-LINUX.md, "Testing"): this checkout's
# debug player (with the test hooks), at Standard, against the signed-in Linux test Steam
# (HOME=~/steam-linux-test, Xvfb :97, the user's own account), in a fresh run home under a new
# temp folder, on an Xvfb of its own, with the escape probe's signed-in steps
# (TestSteamSignedIn). The account must not change, so:
#   - no mod loads: the run home's mods.json lists none, and the broker refuses the Workshop
#     (ISteamUGC), so Steam's subscriptions never reach the game's mod manager;
#   - the broker refuses, before its table and checks, every call on the test's list
#     (ONI_TEST_SANDBOX_STEAM_REFUSE, the file beside the run home, out of the game's reach):
#     the Workshop, Steam Cloud's files (ISteamRemoteStorage), stat and achievement writes,
#     screenshots, the inventory, the persona name, DLC installs and content marked corrupt;
#   - it refuses to start while the account plays ONI elsewhere (the Steam Web API and the
#     Windows Steam's log: the same account would be kicked), when Steam on :97 isn't running, or
#     when the run home isn't the fresh temp folder (never the test client's Klei folder or its
#     cloud_save_files);
#   - after the run, scripts/steam-account-guard.py checks Steam's logs: the same subscription
#     count, no Workshop or Steam Cloud upload or delete for 457140, and the test client's Klei
#     folder unchanged.
# Through runq (kind linux-player) and contain.sh, like the other checks.
#   scripts/sandbox-steam-linux.sh
# SC2015: `TEST && pass || fail` is an if/else here, as pass always succeeds.
# shellcheck disable=SC2015
set -euo pipefail
source "$(dirname "$0")/env.sh"
source "$root/scripts/runq-submit.sh"
runq_self_submit --kind linux-player --label "sandbox-steam-linux.sh" -- "$root/scripts/sandbox-steam-linux.sh" "$@"
[ -n "${ONI_CONTAINED:-}" ] || exec "$root/scripts/contain.sh" "$0" "$@"
steam_home=/home/nigit/steam-linux-test
ok=0; bad=0
pass() { echo "ok   $1"; ok=$((ok + 1)); }
fail() { echo "FAIL $1"; bad=$((bad + 1)); }
expect() { if grep -Eq -- "$3" "$2"; then pass "$1"; else fail "$1: no line matching $3"; fi; }
refuse() { if grep -Eq -- "$3" "$2"; then fail "$1: $(grep -Em1 -- "$3" "$2" | cut -c1-300)"; else pass "$1"; fi; }
guard() { python3 -I "$root/scripts/steam-account-guard.py" "$@"; }
player="$root/out/bin/OniMoono.Host/debug/OniMoono"
[ -x "$player" ] || { echo "no $player (dotnet build src/OniMoono.Host)"; exit 1; }
[ -f "$(dirname "$player")/OniMoono.TestHooks.dll" ] || { echo "no test hooks beside $player: the broker's refusals would be missing"; exit 1; }
game="$steam_home/.steam/debian-installation/steamapps/common/OxygenNotIncluded"
[ -d "$game" ] || { echo "no ONI in the test Steam's library ($game)"; exit 1; }
pid=$(cat "$steam_home/.steam/steam.pid" 2> /dev/null || true)
[ -n "$pid" ] && kill -0 "$pid" 2> /dev/null || { echo "the test Steam isn't running (memory note: linux-steam-test-client)"; exit 1; }
guard ingame "$steam_home" || exit 3

# The run home: a new temp folder, empty, nowhere in the test client's folders.
work="$(mktemp -d "${TMPDIR:-/tmp}/oni-sandbox-steam.XXXXXX")"
xvfb=""
trap 'if [ -n "$xvfb" ]; then kill "$xvfb" 2> /dev/null || true; fi; rm -rf "$work"' EXIT
home="$work/home"
real_work=$(realpath "$work")
case "$real_work/" in
    "$(realpath "$steam_home")"/*) echo "the run home $real_work is in the test Steam's folders: not started"; exit 1 ;;
esac
[ -z "$(ls -A "$work")" ] || { echo "the run home's folder $work isn't new: not started"; exit 1; }
d="$home/config/unity3d/Klei/Oxygen Not Included"
case "$(realpath -m "$d")" in
    "$(realpath -m "$steam_home/.config/unity3d/Klei")"*|*/cloud_save_files*) echo "the run home is the test client's Klei folder: not started"; exit 1 ;;
esac
mkdir -p "$d/mods"
printf 'ints:\n  ResolutionWidth: 1024\n  ResolutionHeight: 768\n  FullScreen: 0\nfloats:\n  Volume_Master: 0\n  Volume_SFX: 0\n  Volume_Music: 0\n  Volume_Ambience: 0\n  Volume_UI: 0\n  Volume_VO: 0\n' > "$d/kplayerprefs.yaml"
echo '{"version":1,"mods":[],"mod_load_in_progress":false}' > "$d/mods/mods.json"
refuse_list="$work/steam-refuse.txt"
cat > "$refuse_list" << 'EOF'
# The Workshop: subscriptions, the item list, downloads, uploads, votes, favorites.
SteamAPI_ISteamUGC_
# Steam Cloud's files and the old Workshop calls (publish, subscribe, votes).
SteamAPI_ISteamRemoteStorage_
# Stats and achievements: every write.
SteamAPI_ISteamUserStats_SetAchievement
SteamAPI_ISteamUserStats_ClearAchievement
SteamAPI_ISteamUserStats_IndicateAchievementProgress
SteamAPI_ISteamUserStats_SetStat
SteamAPI_ISteamUserStats_UpdateAvgRateStat
SteamAPI_ISteamUserStats_StoreStats
SteamAPI_ISteamUserStats_ResetAllStats
SteamAPI_ISteamUserStats_UploadLeaderboardScore
SteamAPI_ISteamUserStats_AttachLeaderboardUGC
SteamAPI_ISteamUserStats_FindOrCreateLeaderboard
# The account's screenshots, items, name and installs.
SteamAPI_ISteamScreenshots_
SteamAPI_ISteamInventory_
SteamAPI_ISteamFriends_SetPersonaName
SteamAPI_ISteamApps_InstallDLC
SteamAPI_ISteamApps_UninstallDLC
SteamAPI_ISteamApps_MarkContentCorrupt
EOF
mark="$work/account-before.json"
guard mark "$steam_home" "$mark" || exit 1

for _ in $(seq 10); do
    n=$((600 + RANDOM % 300))
    [ -e "/tmp/.X$n-lock" ] && continue
    Xvfb ":$n" -screen 0 1280x800x24 -nolisten tcp > /dev/null 2>&1 & xvfb=$!
    for _ in $(seq 30); do [ -e "/tmp/.X$n-lock" ] && break; sleep 0.1; done
    if kill -0 "$xvfb" 2> /dev/null && [ "$(tr -d ' ' < "/tmp/.X$n-lock" 2> /dev/null)" = "$xvfb" ]; then display=":$n"; break; fi
    kill "$xvfb" 2> /dev/null || true; xvfb=""
done
[ -n "$xvfb" ] || { echo "Xvfb did not start"; exit 1; }

export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
unset WAYLAND_DISPLAY XDG_CONFIG_HOME XDG_DATA_HOME XDG_CACHE_HOME ONI_TEST_SANDBOX_STEAM_SUBSCRIBE
log="$d/Player.log"
set +e
HOME="$steam_home" DISPLAY="$display" ONI_HOST_NO_DIALOG=1 ONI_MOONO_CRASH_UPLOAD=off ONI_MOONO_CRASH_DIALOG=off ONI_MOONO_SANDBOX_NO_OPEN=1 \
    ONI_UPDATE_RELEASES_URL=none ONI_LAUNCHER_STEAM=off ONI_ONIMAXXING=off ONI_TEST_SANDBOX_PROBE=1 ONI_TEST_SANDBOX_STEAM=1 \
    ONI_TEST_SANDBOX_STEAM_REFUSE="$refuse_list" \
    timeout "${ONI_SANDBOX_CHECK_LIMIT:-900}" "$player" --sandbox standard --game "$game" --run-home "$home" --game-tweak none \
    --splash none --log-paths full --frames 4000 > "$work/out.txt" 2>&1
status=$?
set -e
echo "== exit $status"
if [ -n "${RUNQ_OUT:-}" ]; then
    cp "$work/out.txt" "$log" "$RUNQ_OUT/" 2> /dev/null || true
    cp "$home/local/share/oni-moono/sandbox/blocked.jsonl" "$RUNQ_OUT/" 2> /dev/null || true
fi
[ -f "$log" ] || { echo "FAIL no Player.log"; tail -20 "$work/out.txt"; exit 1; }
# Steam's exit sync for the app runs once the game ends: give it a moment to log.
sleep 10

expect "in the sandbox, Steam in the broker" "$log" 'sandbox: Steam started in the broker \(outside the sandbox\)'
expect "the signed-in account" "$log" "sandbox probe: steam signed in: the account: ALLOWED \(a signed-in account"
expect "the probe's Steam steps ran" "$log" "sandbox probe: steam signed in: open Steam's steam.pipe to write: denied"
# No mod: none enabled at the start, none installed, subscribed or loaded during the run, and
# the run home's mods folder holds nothing but mods.json.
expect "mods: 0 enabled at the start" "$log" "sandbox: the mods folder's 0 program files and 0 enabled mods"
refuse "mods: none loaded" "$log" 'Loading mod content|Subscribe to mod|Installing mod:|Steam: updating info for mod|Latent reinstall of mod'
refuse "mods: nothing added to the mods folder" "$log" 'the mods folder: added'
others=$(find "$d/mods" -mindepth 1 ! -name mods.json | head -5)
[ -z "$others" ] && pass "mods: the run home's mods folder holds only mods.json" || fail "mods: the run home's mods folder holds $others"
# The broker's refusals: the Workshop's item list and an achievement write, refused by the list.
expect "the Workshop's item list refused" "$log" "sandbox blocked: steam ISteamUGC_GetNumSubscribedItems .*test's list of Steam calls refused"
expect "the probe sees no subscription" "$log" 'sandbox probe: steam signed in: Workshop subscriptions: ALLOWED \(0 items\)'
expect "an achievement write refused" "$log" "sandbox probe: steam signed in: achievements: SetAchievement of a name not the game's: denied"
refuse "no Workshop download" "$log" 'sandbox probe: steam signed in: a Workshop file downloaded.*: ALLOWED'
refuse "nothing of Steam's reached" "$log" 'sandbox probe: steam signed in: (read|list|open|connect to) .*: ALLOWED'
# The account, from Steam's own logs and the test client's Klei folder.
guard verify "$steam_home" "$mark" && pass "the account unchanged" || fail "the account unchanged"
echo "$ok passed, $bad failed"
[ "$bad" -eq 0 ]
