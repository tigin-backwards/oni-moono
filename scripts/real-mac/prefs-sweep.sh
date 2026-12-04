#!/usr/bin/env bash
# The macOS sandbox's preference sweep (docs/SANDBOX-MACOS.md, "Preferences"), on the Mac in the
# logged-in user's session: the user's preferences set to values that differ from the defaults
# (language and region, dark mode and accent color, font smoothing, reduce motion, increase
# contrast, cursor size; each saved first and restored on exit), then the game three times on its
# own folders, resuming the early-base fixture, full screen: outside the sandbox, inside it
# (strict), outside again, each with the prefs probe (TestPrefsProbeMac). The sandboxed start
# stores a PlayerPrefs value the third start reads back. During the sandboxed start every
# sandbox refusal (the kernel's reports) and Game Mode's log are kept. OUT gets each start's
# Player.log, the refusals grouped by operation, and the probe's lines side by side.
#   bash scripts/real-mac/prefs-sweep.sh PLAYER GAME STEAM_DOUBLE SAVE OUT [FRAMES]
set -u
player=$1 game=$2 steam=$3 save=$4 out=$5 frames=${6:-2400}
mkdir -p "$out"
out=$(cd "$out" && pwd -P)
support="$HOME/Library/Application Support"
data="$support/unity.Klei.Oxygen Not Included"
[ -d "$support/Klei/Oxygen Not Included" ] && data="$support/Klei/Oxygen Not Included"
logs="$HOME/Library/Logs/Klei/Oxygen Not Included"
mkdir -p "$data" "$logs"
stamp=$(date +%s)

# ----- the preferences: saved, set, restored on exit -----
saved="$out/saved-prefs.txt"
: > "$saved"
keep() { # DOMAIN KEY
    if v=$(defaults export "$1" - 2> /dev/null | plutil -extract "$2" raw -o - - 2> /dev/null); then echo "$1|$2|present" >> "$saved"; else echo "$1|$2|absent" >> "$saved"; fi
    defaults export "$1" "$out/domain-$1.plist" 2> /dev/null
}
for k in AppleLanguages AppleLocale AppleInterfaceStyle AppleAccentColor AppleHighlightColor AppleFontSmoothing; do keep NSGlobalDomain "$k"; done
for k in reduceMotion increaseContrast mouseDriverCursorSize; do keep com.apple.universalaccess "$k"; done
cp "$data/kplayerprefs.yaml" "$out/kplayerprefs.yaml.before" 2> /dev/null
restore() {
    # The domains as they were (export/import keeps every key's type), then the probe's key gone.
    defaults import NSGlobalDomain "$out/domain-NSGlobalDomain.plist" 2> /dev/null
    defaults import com.apple.universalaccess "$out/domain-com.apple.universalaccess.plist" 2> /dev/null
    # Import merges: a key that wasn't there before is deleted.
    while IFS='|' read -r domain key state; do
        [ "$state" = absent ] && defaults delete "$domain" "$key" 2> /dev/null
    done < "$saved"
    defaults delete "unity.Klei.Oxygen Not Included" MoonoPrefsProbe 2> /dev/null
    if [ -f "$out/kplayerprefs.yaml.before" ]; then cp "$out/kplayerprefs.yaml.before" "$data/kplayerprefs.yaml"; else rm -f "$data/kplayerprefs.yaml"; fi
    rm -rf "$data/cloud_save_files/76561197960265729/prefs-sweep"
    for k in AppleInterfaceStyle AppleLanguages AppleLocale; do echo "after restore: $k = $(defaults read NSGlobalDomain "$k" 2>&1 | tr -d '\n ')"; done
    echo "restored the preferences"
}
trap restore EXIT
defaults write NSGlobalDomain AppleLanguages -array de-DE en-US
defaults write NSGlobalDomain AppleLocale de_DE
defaults write NSGlobalDomain AppleInterfaceStyle Dark
defaults write NSGlobalDomain AppleAccentColor -int 1
defaults write NSGlobalDomain AppleFontSmoothing -int 0
for kv in "reduceMotion -bool true" "increaseContrast -bool true" "mouseDriverCursorSize -float 1.5"; do
    # shellcheck disable=SC2086  # KEY TYPE VALUE
    defaults write com.apple.universalaccess $kv 2> /dev/null || echo "universalaccess: $kv not writable here (privacy protection)" | tee -a "$out/notes.txt"
done

# The save to resume.
mkdir -p "$data/cloud_save_files/76561197960265729/prefs-sweep"
cp "$save" "$data/cloud_save_files/76561197960265729/prefs-sweep/prefs-sweep.sav"
printf 'strings:\n  AutoResumeSaveFile: %s\nints:\n  FullScreen: 1\nfloats:\n  Volume_Master: 0\n' "'$data/cloud_save_files/76561197960265729/prefs-sweep/prefs-sweep.sav'" > "$data/kplayerprefs.yaml"

# run NAME SANDBOX SET
run() {
    local name=$1 sandbox=$2 set=$3 start
    start=$(date '+%Y-%m-%d %H:%M:%S')
    local streams=()
    if [ "$sandbox" != off ]; then
        /usr/bin/log stream --style compact --predicate 'eventMessage CONTAINS "Sandbox: OniMoono("' > "$out/$name-denials.txt" 2>&1 &
        streams+=($!)
    fi
    /usr/bin/log stream --style compact --predicate 'process == "gamepolicyd"' > "$out/$name-gamemode.txt" 2>&1 &
    streams+=($!)
    sleep 2
    env ONI_NO_CONTENT=1 ONI_HOST_NO_DIALOG=1 ONI_MOONO_CRASH_DIALOG=off ONI_UPDATE_RELEASES_URL=none ONI_MOONO_SANDBOX_NO_OPEN=1 \
        ONI_TEST_PREFS_PROBE=1 ${set:+ONI_TEST_PREFS_PROBE_SET=$set} \
        timeout 420 "$player" --sandbox "$sandbox" --game "$game" --native-override "steam_api=$steam" --splash none --log-paths full --no-tweaks-menu \
        --frames "$frames" -screen-width 1920 -screen-height 1080 -screen-fullscreen 1 > "$out/$name.out" 2>&1 < /dev/null
    echo "== $name ($sandbox): exit $?"
    sleep 2
    kill "${streams[@]}" 2> /dev/null
    cp "$logs/Player.log" "$out/$name-Player.log"
    grep 'prefs probe:' "$out/$name-Player.log" | sed 's/^.*prefs probe: //' > "$out/$name-probe.txt"
    grep -E 'start messages:|Game mode|game mode' "$out/$name-Player.log" "$out/$name-gamemode.txt" 2> /dev/null | sed 's/^[^:]*://' | grep -i -E 'start messages|game mode (enabled|status)' | head -3 > "$out/$name-extra.txt"
    : "$start"
}

run outside off "outside-$stamp"
run inside strict "inside-$stamp"
echo "after the sandboxed start: $(defaults read 'unity.Klei.Oxygen Not Included' MoonoPrefsProbe 2>&1)" | tee "$out/playerprefs.txt"
run again off ""

# The refusals, by operation and target (pids and numbers folded).
sed -E 's/^.*Sandbox: OniMoono\([0-9]+\) //; s/[0-9]{4,}/N/g' "$out/inside-denials.txt" 2> /dev/null | grep '^deny' | sort | uniq -c | sort -rn > "$out/inside-denials-grouped.txt"
echo "== the probe, outside | inside | again"
paste -d'|' "$out/outside-probe.txt" "$out/inside-probe.txt" "$out/again-probe.txt" | awk -F'|' '{ split($1, a, " = "); split($2, b, " = "); split($3, c, " = "); mark = (a[2] == b[2]) ? "  " : "!="; printf "%s %-45s %s | %s | %s\n", mark, a[1], a[2], b[2], c[2] }'
echo "== start messages and Game Mode"
for n in outside inside again; do echo "$n: $(tr '\n' ' ' < "$out/$n-extra.txt")"; done
echo "== refusals during the sandboxed start ($(wc -l < "$out/inside-denials-grouped.txt") kinds)"
head -60 "$out/inside-denials-grouped.txt"
