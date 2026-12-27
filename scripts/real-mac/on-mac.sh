#!/usr/bin/env bash
# The rented Mac's own half of scripts/real-mac/real-mac.sh (docs/research/macos-metal.md §19):
# run there over SSH from the copy of the repository in ~/oni-real-mac/src. Everything it
# installs or changes lives under ~/oni-real-mac, or is listed by `wipe`, which undoes it.
#   on-mac.sh setup                 the machine for 24 hours of tests: never sleeps (pmset, a
#                                   caffeinate job), no screen saver, Spotlight off, Screen Sharing
#                                   on, Klei's hosts blocked in /etc/hosts (as mac-original.py
#                                   lists them), Xcode's licence and command line tools, Homebrew
#                                   with zstd and Python, global.json's .NET SDK, dotnet-trace
#   on-mac.sh unpack                content/ (copied from the Linux machine) checked against its
#                                   SHA256SUMS, then unpacked: game/player (every texture, the
#                                   full banks laid over it), game/stripped; the fixtures placed
#   on-mac.sh build                 ours (the osx-arm64 host published, the native host over its
#                                   apphost), E2eDriver and PerfProbe against the Mac build, the
#                                   Steam double, tools/MacInput; then mac-original.py prepare
#   on-mac.sh job NAME DIR -- CMD   CMD in the logged-in user's GUI session (launchctl asuser),
#                                   detached, its output in DIR/NAME.log and its exit code in
#                                   DIR/NAME.exit
#   on-mac.sh follow NAME DIR       that log until the exit code is there; exits with it
#   on-mac.sh status                what is set up, as KEY=VALUE lines
#   on-mac.sh access                the privacy grants of commands started over SSH (vnc.py grant)
#   on-mac.sh retina-display create|remove   a 2x virtual display (BetterDisplay), made the main one
#   on-mac.sh devtools on|off       DevToolsSecurity, which lets createdump read the game
#   on-mac.sh quiet                 before a part (each job does it): the banners on screen
#                                   cleared (NotificationCenter restarted), crash alerts off and
#                                   system dialogs left on screen closed, and the pointer parked
#                                   in the main display's bottom right corner (macinput, once
#                                   Accessibility is granted), where e2e.py parks it before a shot
#   on-mac.sh jpack                 the Japanese Language Pack downloaded with SteamCMD
#                                   (anonymous) and unpacked to src/out/ws through the mod gate,
#                                   as the macos-real-art workflow fetches it
#   on-mac.sh wipe                  everything above undone and the game's, Steam's and our files
#                                   removed; then what is left, listed
# Needs passwordless sudo, which real-mac.sh's prepare grants for the lease and wipe takes back.
set -uo pipefail
base="$HOME/oni-real-mac"
src="$base/src"
marker="# oni-real-mac"
klei_hosts=(oni.metrics.klei.com games-feedback.klei.com motd.klei.com accounts.klei.com login.kleientertainment.com items.kleientertainment.com)
sudoers=/etc/sudoers.d/oni-real-mac

say() { echo "on-mac: $*"; }
die() { echo "on-mac: $*" >&2; exit 1; }
need_sudo() { sudo -n true 2> /dev/null || die "no passwordless sudo (real-mac.sh prepare grants it)"; }

# The tools' environment, also sourced by jobs.
write_env() {
    mkdir -p "$base"
    local brew=/opt/homebrew/bin
    cat > "$base/env.sh" << EOF
export PATH="$base/dotnet:$base/tools:$brew:/usr/bin:/bin:/usr/sbin:/sbin"
export DOTNET_ROOT="$base/dotnet" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
export ONI_GAME_DIR="$base/content/refs"
export PY="$brew/python3"
EOF
}

setup() {
    need_sudo
    write_env
    # Never asleep: the lease is spent on runs, and a sleeping Mac drops VNC and SSH.
    sudo -n pmset -a sleep 0 displaysleep 0 disksleep 0 powernap 0 autorestart 1 > /dev/null
    launchctl list oni-real-mac.caffeinate > /dev/null 2>&1 || launchctl submit -l oni-real-mac.caffeinate -- /usr/bin/caffeinate -dimsu
    defaults -currentHost write com.apple.screensaver idleTime -int 0
    # Spotlight indexing the game's files would run beside the measurements (as CI turns it off).
    sudo -n mdutil -a -i off > /dev/null 2>&1 || true
    # Screen Sharing (VNC) for the hands-on parts; Scaleway's image normally has it on.
    if ! nc -z localhost 5900 2> /dev/null; then
        sudo -n launchctl enable system/com.apple.screensharing
        sudo -n launchctl bootstrap system /System/Library/LaunchDaemons/com.apple.screensharing.plist 2> /dev/null || true
    fi
    # Klei's hosts: a fresh profile has the game's data collection on until its privacy file is
    # written, and the original must not reach Klei's servers (mac-original.py's KLEI_HOSTS).
    for h in "${klei_hosts[@]}"; do
        grep -q "^0.0.0.0 $h $marker\$" /etc/hosts || echo "0.0.0.0 $h $marker" | sudo -n tee -a /etc/hosts > /dev/null
    done
    sudo -n dscacheutil -flushcache
    # Xcode (Scaleway's images carry it) or the command line tools: clang and swiftc.
    if xcode-select -p 2> /dev/null | grep -q Xcode.app; then
        sudo -n xcodebuild -license accept 2> /dev/null || true
        sudo -n xcodebuild -runFirstLaunch > /dev/null 2>&1 || true
    elif ! xcode-select -p > /dev/null 2>&1; then
        say "installing the command line tools"
        touch /tmp/.com.apple.dt.CommandLineTools.installondemand.in-progress
        label=$(softwareupdate -l 2> /dev/null | sed -n 's/^\* Label: \(Command Line Tools.*\)$/\1/p' | tail -1)
        [ -n "$label" ] && sudo -n softwareupdate -i "$label" > /dev/null
        rm -f /tmp/.com.apple.dt.CommandLineTools.installondemand.in-progress
    fi
    if [ ! -x /opt/homebrew/bin/brew ]; then
        say "installing Homebrew"
        NONINTERACTIVE=1 /bin/bash -c "$(curl -fsSL https://raw.githubusercontent.com/Homebrew/install/HEAD/install.sh)" > "$base/homebrew-install.log" 2>&1 \
            || die "Homebrew's install failed ($base/homebrew-install.log)"
    fi
    HOMEBREW_NO_AUTO_UPDATE=1 /opt/homebrew/bin/brew install -q zstd bash python@3.13 > /dev/null || die "brew install failed"
    ln -sf "$(/opt/homebrew/bin/brew --prefix python@3.13)/bin/python3.13" /opt/homebrew/bin/python3
    # Exactly global.json's SDK in a folder of its own, as the macOS workflows' setup-dotnet.
    local version
    version=$(/opt/homebrew/bin/python3 -I -c 'import json, sys; print(json.load(open(sys.argv[1]))["sdk"]["version"])' "$src/global.json")
    if [ "$("$base/dotnet/dotnet" --version 2> /dev/null)" != "$version" ]; then
        say "installing the .NET SDK $version"
        curl -fsSL https://dot.net/v1/dotnet-install.sh -o "$base/dotnet-install.sh"
        bash "$base/dotnet-install.sh" --version "$version" --install-dir "$base/dotnet" > /dev/null || die "the .NET SDK did not install"
    fi
    mkdir -p "$base/tools"
    [ -x "$base/tools/dotnet-trace" ] || DOTNET_ROOT="$base/dotnet" "$base/dotnet/dotnet" tool install dotnet-trace --version '9.*' --tool-path "$base/tools" > /dev/null || true
    status
}

unpack() {
    local content="$base/content" game="$base/game"
    # shellcheck disable=SC1091
    source "$base/env.sh"
    if [ ! -f "$content/SHA256SUMS" ]; then
        # The token mode's fetch unpacked here itself (fetch-game-content.py checks the hashes).
        [ -d "$game/player/OxygenNotIncluded.app" ] || die "no $content/SHA256SUMS and no game: real-mac.sh prepare copies the content first"
    fi
    [ ! -f "$content/SHA256SUMS" ] || (cd "$content" && awk '{print $1 "  " $2}' SHA256SUMS | shasum -a 256 -c --quiet) \
        || die "the content's hashes differ from SHA256SUMS"
    [ ! -f "$content/SHA256SUMS" ] || while read -r _ asset part; do
        local dest="$game/$part"
        [ -f "$dest/.unpacked-$asset" ] && continue
        say "unpacking $part"
        rm -rf "$dest"; mkdir -p "$dest"
        zstd -d -q -c "$content/$asset" | tar -x -C "$dest" --strip-components=1 || die "unpacking $asset failed"
        touch "$dest/.unpacked-$asset"
    done < "$content/SHA256SUMS"
    local data="$game/player/OxygenNotIncluded.app/Contents/Resources/Data"
    if [ -d "$game/banks" ] && [ ! -f "$game/player/.banks" ]; then
        cp "$game/banks"/*.bank "$data/StreamingAssets/" && touch "$game/player/.banks"
    fi
    mkdir -p "$src/tests/e2e/fixtures"
    cp "$content/fixtures/"*.sav "$src/tests/e2e/fixtures/"
    xattr -cr "$game" 2> /dev/null || true
    say "unpacked: $(du -sh "$game" | cut -f1)"
}

build() {
    # shellcheck disable=SC1091
    source "$base/env.sh"
    local app="$base/game/player/OxygenNotIncluded.app"
    local managed="$app/Contents/Resources/Data/Managed"
    cd "$src" || die "no $src"
    say "building ours at $(cat "$src/.commit" 2> /dev/null)"
    dotnet publish src/OniMoono.Host -c Release -r osx-arm64 --self-contained -o "$base/host" -v q -nologo -clp:ErrorsOnly || die "publish failed"
    scripts/build-native-host-mac.sh "$base/host/OniMoono" || die "the native host did not build"
    dotnet build tools/E2eDriver -c Release -v q -nologo -clp:ErrorsOnly -p:OniManaged="$managed" || die "E2eDriver did not build"
    dotnet build tools/PerfProbe -c Release -v q -nologo -clp:ErrorsOnly -p:OniManaged="$managed" || die "PerfProbe did not build"
    tools/SteamStub/build.sh --dlc > "$base/steam-double.txt" || die "the Steam double did not build"
    swiftc -O tools/MacInput/MacInput.swift -o "$base/tools/macinput" || die "MacInput did not build"
    dotnet build-server shutdown > /dev/null 2>&1 || true
    "$PY" -I scripts/mac-original.py prepare --app "$app" --steam "$(cat "$base/steam-double.txt")" || die "mac-original.py prepare failed"
    say "built: $base/host/OniMoono, E2eDriver, PerfProbe, $(cat "$base/steam-double.txt"), $base/tools/macinput"
}

# The screen as captures should find it: no notification banner left over (Xcode's "Multiple
# Extensions Added" showed in the first captures; Do Not Disturb has no command, so it is turned
# on over VNC in Control Center for the lease) and no tooltip from a pointer resting on the game.
quiet() {
    killall NotificationCenter 2> /dev/null || true
    local helper="$base/tools/macinput" corner
    [ -x "$helper" ] || { say "quiet: no macinput yet, the pointer stays where it is"; return 0; }
    # The main display's frame in points (the first screen), its bottom right corner one point in.
    corner=$("$helper" <<< screens 2> /dev/null | /opt/homebrew/bin/python3 -I -c 'import json, sys
s = json.loads(sys.stdin.readline())["screens"][0]["frame"]
print(int(s["x"] + s["w"] - 1), int(s["y"] + s["h"] - 1))' 2> /dev/null) || corner=""
    if [ -z "$corner" ]; then say "quiet: macinput gave no screen; the pointer stays where it is"; return 0; fi
    # A system dialog left on screen holds the key window over any app made frontmost: the
    # "quit unexpectedly" alerts of the dumps part's deliberate crashes (UserNotificationCenter)
    # and createdump's "Developer Tools Access" prompt (SecurityAgent) took the keyboard from the
    # occlusion checks (macos-metal.md §19.8). Crash alerts are off for the lease; any left are
    # closed (launchd starts the process again when it is needed).
    defaults write com.apple.CrashReporter DialogType none
    local proc pid shown
    for proc in UserNotificationCenter SecurityAgent; do
        for pid in $(pgrep -x "$proc"); do
            shown=$("$helper" <<< "windows $pid" 2> /dev/null | /opt/homebrew/bin/python3 -I -c 'import json, sys
print(len(json.loads(sys.stdin.readline()).get("windows", [])))' 2> /dev/null) || shown=0
            if [ "${shown:-0}" -gt 0 ]; then
                # SecurityAgent ignores SIGTERM with a prompt up (measured); SIGKILL cancels it.
                kill "$pid" 2> /dev/null
                sleep 1
                kill -0 "$pid" 2> /dev/null && { kill -9 "$pid" 2> /dev/null || sudo -n kill -9 "$pid" 2> /dev/null; sleep 2; }
                if kill -0 "$pid" 2> /dev/null; then say "quiet: $proc's $shown window(s) left on screen stay (pid $pid)"
                else say "quiet: closed $proc's $shown window(s) left on screen"; fi
            fi
        done
    done
    # Posting needs the helper's Accessibility grant; without it the event goes nowhere, so the
    # pointer's place afterwards says whether it moved.
    local at
    at=$(printf 'move %s\ncursor\n' "$corner" | "$helper" 2> /dev/null | tail -1 | /opt/homebrew/bin/python3 -I -c 'import json, sys
c = json.loads(sys.stdin.readline())
print(int(c["x"]), int(c["y"]))' 2> /dev/null) || at=""
    if [ "$at" = "$corner" ]; then
        say "quiet: banners cleared, pointer parked at $corner"
    else
        say "quiet: macinput could not move the pointer (Accessibility not granted to it?)"
    fi
}

jpack() {
    # shellcheck disable=SC1091
    source "$base/env.sh"
    cd "$src" || die "no $src"
    local steamcmd="$src/out/local-tools/steamcmd" venv="$base/venv"
    if [ ! -x "$steamcmd/steamcmd.sh" ]; then
        mkdir -p "$steamcmd"
        curl -fsSL https://steamcdn-a.akamaihd.net/client/installer/steamcmd_osx.tar.gz | tar -xz -C "$steamcmd" || die "SteamCMD did not download"
    fi
    # The workflow's Python packages for run.py, in a venv of the lease's own.
    [ -x "$venv/bin/python3" ] || { "$PY" -m venv "$venv" && "$venv/bin/pip" install -q pyyaml==6.0.3 pillow==12.0.0; } || die "the venv did not install"
    # SteamCMD's own folders under ~/oni-real-mac (wipe removes them), not in the Steam folder
    # whose signed-in users mac-runs.py's guard looks for.
    mkdir -p "$base/steamcmd-home"
    HOME="$base/steamcmd-home" ONI_STEAMCMD_SNAP="" "$venv/bin/python3" -I scripts/e2e-macos/run.py --download-mods mods/928606476-japanese-language-pack \
        || die "the Japanese Language Pack did not download, or the mod gate did not pass it"
    say "jpack: $(ls "$src/out/ws/928606476" | wc -l | tr -d ' ') files in $src/out/ws/928606476"
}

# job NAME DIR -- CMD...: CMD in the GUI session (launchctl asuser: the user's Aqua session, where
# windows and Metal layers reach the window server), detached from this SSH session.
job() {
    local name=$1 dir=$2
    shift 3
    need_sudo
    [ "$(stat -f%Su /dev/console)" = "$USER" ] || die "no GUI session for $USER (log in over VNC, or real-mac.sh prepare --autologin, then reboot)"
    mkdir -p "$dir"
    rm -f "$dir/$name.exit"
    # A command named $PY (real-mac.sh's word for the tools' Python) is env.sh's.
    # shellcheck disable=SC2016  # the literal word
    [ "$1" = '$PY' ] && set -- /opt/homebrew/bin/python3 "${@:2}"
    {
        echo "#!/bin/bash"
        echo "source $(printf %q "$base/env.sh")"
        echo "cd $(printf %q "$src")"
        echo "bash $(printf %q "$src/scripts/real-mac/on-mac.sh") quiet"
        printf '%q ' "$@"
        echo
        echo "echo \$? > $(printf %q "$dir/$name.exit")"
    } > "$dir/$name.sh"
    sudo -n launchctl asuser "$(id -u)" sudo -n -u "$USER" /bin/bash -c "nohup /bin/bash $(printf %q "$dir/$name.sh") > $(printf %q "$dir/$name.log") 2>&1 < /dev/null &"
    say "job $name started (log $dir/$name.log)"
}

follow() {
    local name=$1 dir=$2
    touch "$dir/$name.log"
    tail -n +1 -f "$dir/$name.log" &
    local tailer=$!
    while [ ! -s "$dir/$name.exit" ]; do sleep 5; done
    sleep 1
    kill "$tailer" 2> /dev/null
    local code
    code=$(cat "$dir/$name.exit")
    say "job $name ended with $code"
    return "$code"
}

status() {
    echo "console_user=$(stat -f%Su /dev/console)"
    echo "user=$USER"
    echo "macos=$(sw_vers -productVersion)"
    echo "cpu=$(sysctl -n machdep.cpu.brand_string)"
    echo "memory_gb=$(($(sysctl -n hw.memsize) / 1000000000))"
    echo "disk_free=$(df -h "$HOME" | tail -1 | awk '{print $4}')"
    echo "sudo_nopasswd=$(sudo -n true 2> /dev/null && echo yes || echo no)"
    echo "autologin=$(sudo -n sysadminctl -autologin status 2>&1 | tail -1)"
    echo "screen_sharing=$(nc -z localhost 5900 2> /dev/null && echo on || echo off)"
    echo "sleep=$(pmset -g | awk '$1 == "sleep" {print $2}')"
    echo "caffeinate=$(launchctl list oni-real-mac.caffeinate > /dev/null 2>&1 && echo on || echo off)"
    echo "klei_hosts_blocked=$(grep -c "$marker" /etc/hosts)"
    echo "xcode=$(xcode-select -p 2> /dev/null || echo none)"
    echo "xctrace=$(xcrun --find xctrace 2> /dev/null || echo none)"
    echo "brew=$([ -x /opt/homebrew/bin/brew ] && echo yes || echo no)"
    echo "dotnet=$("$base/dotnet/dotnet" --version 2> /dev/null || echo none)"
    echo "devtools_security=$(DevToolsSecurity -status 2>&1 | tail -1)"
    echo "built=$([ -x "$base/host/OniMoono" ] && cat "$src/.commit" 2> /dev/null || echo no)"
    echo "steam=$([ -d "$HOME/Library/Application Support/Steam" ] && echo present || echo none)"
}

# What macOS grants commands started over SSH (TCC attributes them to sshd-keygen-wrapper):
# macinput's Accessibility, PostEvent and ListenEvent checks, and Screen Recording. Not in status:
# while Accessibility is not granted, the check starts universalAccessAuthWarn.
access() {
    echo "macinput_access=$("$base/tools/macinput" <<< access 2> /dev/null || echo none)"
    echo "screen_capture=$(/usr/bin/swift -e 'import CoreGraphics; print(CGPreflightScreenCaptureAccess())' 2> /dev/null || echo unknown)"
}

retina_display() {
    local brew=/opt/homebrew/bin/brew cli=/opt/homebrew/bin/betterdisplaycli name=OniRetina
    case "$1" in
        create)
            HOMEBREW_NO_AUTO_UPDATE=1 "$brew" install -q --cask betterdisplay > /dev/null || die "BetterDisplay did not install"
            HOMEBREW_NO_AUTO_UPDATE=1 "$brew" install -q waydabber/betterdisplay/betterdisplaycli > /dev/null || die "betterdisplaycli did not install"
            xattr -dr com.apple.quarantine /Applications/BetterDisplay.app 2> /dev/null || true
            sudo -n launchctl asuser "$(id -u)" sudo -n -u "$USER" open -a BetterDisplay
            sleep 10
            "$cli" create -deviceType=virtualScreen -virtualScreenName="$name" -aspectWidth=16 -aspectHeight=9 || true
            "$cli" set -name="$name" -connected=on
            sleep 3
            "$cli" set -name="$name" -hiDPI=on
            "$cli" set -name="$name" -resolution=1920x1080
            "$cli" set -name="$name" -main=on || say "could not make $name the main display: do it in System Settings > Displays over VNC"
            sleep 3
            "$base/tools/macinput" <<< screens
            ;;
        remove)
            [ -x "$cli" ] || return 0
            "$cli" set -name="$name" -main=off 2> /dev/null
            "$cli" set -name="$name" -connected=off 2> /dev/null
            "$cli" discard -name="$name" 2> /dev/null
            "$base/tools/macinput" <<< screens 2> /dev/null
            ;;
        *) die "retina-display create|remove" ;;
    esac
}

devtools() {
    need_sudo
    case "$1" in
        on) sudo -n DevToolsSecurity -enable ;;
        off) sudo -n DevToolsSecurity -disable ;;
        *) die "devtools on|off" ;;
    esac
    DevToolsSecurity -status
}

wipe() {
    need_sudo
    say "removing the game's, Steam's and our files"
    pkill -x steam_osx 2> /dev/null
    pkill -f "$base/host/OniMoono" 2> /dev/null
    retina_display remove > /dev/null 2>&1
    local support="$HOME/Library/Application Support"
    rm -rf "$base" "$support/unity.Klei.Oxygen Not Included" "$support/Klei" "$HOME/Library/Logs/Klei" \
        "$HOME/Library/Preferences/unity.Klei.Oxygen Not Included.plist" "$HOME/Library/Caches/unity.Klei.Oxygen Not Included" \
        "$HOME/Library/Logs/Moono" "$support/Steam" "$HOME/Library/Preferences/com.valvesoftware.steam.plist" \
        "$HOME/Library/Caches/com.valvesoftware.steam" "$HOME/.nuget" "$HOME/.dotnet" "$HOME/.local/share/NuGet" "$HOME/.cache/oni-moono" \
        "$HOME/Library/Caches/Homebrew" "$HOME/Library/Logs/Homebrew"
    rm -rf "$(getconf DARWIN_USER_TEMP_DIR)/unity.Klei.Oxygen Not Included" "$(getconf DARWIN_USER_CACHE_DIR)/com.apple.metal/"*OniMoono* \
        "$(getconf DARWIN_USER_CACHE_DIR)/com.apple.metal/"*Oxygen* 2> /dev/null
    sudo -n rm -rf /Applications/Steam.app /Applications/BetterDisplay.app
    find "$HOME/Library/Logs/DiagnosticReports" \( -iname '*OniMoono*' -o -iname '*Oxygen*' -o -iname '*steam*' \) -delete 2> /dev/null
    defaults delete "unity.Klei.Oxygen Not Included" > /dev/null 2>&1
    defaults delete com.apple.CrashReporter DialogType > /dev/null 2>&1
    say "undoing the machine's settings"
    launchctl remove oni-real-mac.caffeinate 2> /dev/null
    sudo -n sed -i '' "/$marker\$/d" /etc/hosts && sudo -n dscacheutil -flushcache
    sudo -n DevToolsSecurity -disable > /dev/null 2>&1
    sudo -n mdutil -a -i on > /dev/null 2>&1
    sudo -n sysadminctl -autologin off > /dev/null 2>&1
    # vnc.py grant's privacy grants (sshd-keygen-wrapper, macinput): the user's entries reset.
    for service in Accessibility PostEvent ListenEvent ScreenCapture; do
        tccutil reset "$service" > /dev/null 2>&1
        sudo -n tccutil reset "$service" > /dev/null 2>&1
    done
    sudo -n rm -f /etc/kcpassword
    say "what is left"
    echo "home_size=$(du -sh "$HOME" 2> /dev/null | cut -f1)"
    echo "leftover_files:"
    find "$HOME" /Applications -maxdepth 6 \( -iname '*oxygen*' -o -iname '*moono*' -o -iname '*klei*' -o -iname '*steam*' -o -iname 'oni-real-mac*' \) \
        -not -path "$HOME/Library/Containers/*" 2> /dev/null | head -50 | sed 's/^/  /'
    echo "hosts_entries=$(grep -c "$marker" /etc/hosts)"
    echo "autologin=$(sudo -n sysadminctl -autologin status 2>&1 | tail -1)"
    echo "kcpassword=$([ -e /etc/kcpassword ] && echo present || echo none)"
    echo "devtools_security=$(DevToolsSecurity -status 2>&1 | tail -1)"
    echo "homebrew=$([ -x /opt/homebrew/bin/brew ] && echo "installed (left: no game or private data)" || echo none)"
    echo "xcode=$(xcode-select -p 2> /dev/null || echo none)"
    # Last: the passwordless sudo the lease had.
    sudo -n rm -f "$sudoers"
    echo "sudo_nopasswd=$(sudo -n true 2> /dev/null && echo "still (another rule)" || echo removed)"
}

case "${1:-}" in
    setup) setup ;;
    unpack) unpack ;;
    build) build ;;
    job) [ "${4:-}" = -- ] || die "job NAME DIR -- CMD..."; shift; job "$@" ;;
    follow) follow "$2" "$3" ;;
    status) status ;;
    access) access ;;
    retina-display) retina_display "${2:-}" ;;
    devtools) devtools "${2:-}" ;;
    quiet) quiet ;;
    jpack) jpack ;;
    wipe) wipe ;;
    write-env) write_env ;;
    *) sed -n '2,32p' "$0"; exit 2 ;;
esac
