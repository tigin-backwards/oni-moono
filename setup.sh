#!/usr/bin/env bash
# One-time setup for playing Oxygen Not Included on Moono (Linux, and macOS on Apple Silicon).
#
# Finds the game through Steam's libraries, takes the player beside this script (a release's
# player/, or out/player that ./build.sh built in a clone of the repository), and prints the
# line to paste into the game's Steam launch options unless every Steam account here already has
# it (read from Steam's localconfig.vdf, never written). Run it again after updating. It builds
# nothing and downloads nothing: in a folder with no player it says where to get one.
# It offers to add Moono to the applications menu (docs/INSTALL-MODES.md, Linux launcher):
# --menu adds it without asking, --no-menu doesn't ask, --remove-menu removes it and does
# nothing else.
# On macOS (docs/INSTALL-MODES.md, macOS) there is no menu entry, and the release's files lose
# the quarantine a browser download gave them (docs/research/macos-metal.md §6).
# A release asks whether to keep Moono up to date from GitHub releases (a GitHub install,
# docs/INSTALL-MODES.md): yes runs the player's --install-versioned, and the launch options start
# that install's entry point. --github answers yes without asking, --no-github no; without a
# terminal, no.
#   ./setup.sh [--menu | --no-menu | --remove-menu] [--github | --no-github] [GAME_DIR]
# (--print-game, for build.sh: print the game's folder, found as above, and stop.)
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

say() { printf '%s\n' "$*"; }
die() { printf 'setup: %s\n' "$*" >&2; exit 1; }

mac=0
[ "$(uname -s)" = Darwin ] && mac=1
# Where Steam lives, depending on how it was installed (Linux: package, Valve's installer, snap,
# Flatpak; macOS: the one place).
if [ $mac -eq 1 ]; then
    steam_roots=("$HOME/Library/Application Support/Steam")
    game_data="OxygenNotIncluded.app/Contents/Resources/Data"
else
    steam_roots=("$HOME/.steam/steam" "$HOME/.local/share/Steam" "$HOME/snap/steam/common/.local/share/Steam"
                 "$HOME/.var/app/com.valvesoftware.Steam/.local/share/Steam")
    game_data="OxygenNotIncluded_Data"
fi

# The game: the argument, or the first Steam library holding it.
find_game()
{
    local steam lib
    for steam in "${steam_roots[@]}"; do
        [ -f "$steam/steamapps/libraryfolders.vdf" ] || continue
        while IFS= read -r lib; do
            [ -d "$lib/steamapps/common/OxygenNotIncluded/$game_data" ] && { echo "$lib/steamapps/common/OxygenNotIncluded"; return; }
        done < <(sed -n 's/^[[:space:]]*"path"[[:space:]]*"\(.*\)"[[:space:]]*$/\1/p' "$steam/steamapps/libraryfolders.vdf")
    done
}

# The applications menu's entry (XDG): its own name, apart from the versioned install's
# oni-moono.desktop (docs/INSTALL-MODES.md), and the icon it shows.
data="${XDG_DATA_HOME:-$HOME/.local/share}"
menu_entry="$data/applications/oni-moono-player.desktop"
menu_icon="$data/icons/hicolor/96x96/apps/oni-moono.png"
menu=ask; given=""; print_game=0; github=ask
for arg in "$@"; do
    case "$arg" in
        --print-game) print_game=1 ;;
        --menu) menu=yes ;;
        --no-menu) menu=no ;;
        --github) github=yes ;;
        --no-github) github=no ;;
        --remove-menu)
            [ $mac -eq 0 ] || { say "On macOS Moono adds no menu entry."; exit 0; }
            rm -f "$menu_entry" "$menu_icon"
            say "Moono is no longer in the applications menu."
            exit 0 ;;
        -*) die "unknown option $arg (./setup.sh [--menu | --no-menu | --remove-menu] [--github | --no-github] [GAME_DIR])" ;;
        *) given=$arg ;;
    esac
done

if [ $mac -eq 1 ]; then platform=osx-arm64.zip; else platform=linux-x64.zip; fi
if [ $print_game -eq 1 ]; then
    # For build.sh: everything but the game's folder goes to stderr.
    exec 3>&1 1>&2
elif [ -x "$here/player/OniMoono" ]; then
    player="$here/player" # a release
elif [ -x "$here/out/player/OniMoono" ]; then
    player="$here/out/player" # a clone, built by ./build.sh
else
    # Moono's source code (a clone, or GitHub's "Source code" archive), not yet built.
    die "this folder has no player, only Moono's source code. Download oni-moono-…-$platform from
  https://github.com/tigin-backwards/oni-moono/releases/latest (not \"Source code\"), extract it
  and run its setup.sh; or run ./build.sh here to build the player from source."
fi

[ $print_game -eq 1 ] || say "Moono: Oxygen Not Included on its own engine (unofficial). Setup."
if [ $mac -eq 1 ]; then
    # The Mac player is built for Apple Silicon alone (arm64; uname -m says x86_64 under Rosetta too).
    [ "$(uname -m)" = arm64 ] || die "on macOS Moono needs an Apple Silicon Mac (this one is $(uname -m))"
    [ "$menu" = yes ] && say "On macOS Moono adds no menu entry."
    menu=no
fi
game="${given:-$(find_game)}"
# A Mac game given as its bundle: the folder holding it.
[ $mac -eq 1 ] && [ "${game%/}" != "${game%.app}" ] && [ "$(basename "${game%/}")" = OxygenNotIncluded.app ] && game=$(dirname "${game%/}")
script=setup.sh; [ $print_game -eq 0 ] || script=build.sh
[ -n "$game" ] || die "Oxygen Not Included wasn't found in any Steam library; install it, or pass its directory: ./$script /path/to/OxygenNotIncluded"
[ -d "$game/$game_data/Managed" ] || die "$game isn't an Oxygen Not Included install (no $game_data/Managed)"
[ $mac -eq 1 ] || [ -x "$game/OxygenNotIncluded" ] || die "$game is the Windows build; on Linux, Steam has to install the Linux one"
if [ $print_game -eq 1 ]; then printf '%s\n' "$game" >&3; exit 0; fi
say "Game: $game"

if [ "$player" = "$here/player" ]; then
    # Extracted over a release from before the Moono name, player/ still holds that player
    # (OniBrutal and its OniBrutal.* assemblies), which this one doesn't use.
    rm -f "$player/OniBrutal" "$player"/OniBrutal.*
    # macOS: a browser download is quarantined (com.apple.quarantine on every file the archive
    # held, as Archive Utility and tar extract it), and Gatekeeper then refuses to start the
    # player's ad-hoc-signed programs when Steam runs it. Running setup is the approval.
    # grep reads to the end (no -q): with -q xattr dies of SIGPIPE at the first match, and
    # pipefail then makes the test false.
    if [ $mac -eq 1 ] && xattr -r "$here" 2>/dev/null | grep 'com\.apple\.quarantine' > /dev/null; then
        xattr -dr com.apple.quarantine "$here"
        say "Removed macOS's download quarantine from Moono's files ($here), so Steam can start the player."
    fi
fi

# Steam in a sandbox runs the game where only some of the home folder can be read: a Flatpak
# Steam sees its own ~/.var/app folder, a snap Steam no hidden folders. The player is installed
# into the sandbox's own folder then (ONI_STEAM_SANDBOX=flatpak|snap|none overrides the guess
# made from where the game is installed).
sandbox="${ONI_STEAM_SANDBOX:-}"
if [ -z "$sandbox" ]; then
    case "$game" in
        "$HOME/.var/app/com.valvesoftware.Steam/"*) sandbox=flatpak ;;
        "$HOME/snap/steam/"*) sandbox=snap ;;
        *) sandbox=none ;;
    esac
fi
case "$sandbox" in
    flatpak) inside="$HOME/.var/app/com.valvesoftware.Steam/data/oni-moono/player" ;;
    snap) inside="$HOME/snap/steam/common/oni-moono/player" ;;
    *) inside="" ;;
esac
# A release (not a clone's build) can update itself from GitHub releases: a GitHub install.
[ "$player" = "$here/player" ] || github=no
if [ "$github" = ask ]; then
    if [ -t 0 ]; then
        read -r -p "Keep Moono up to date from GitHub releases? [y/N] " answer || answer=n
        case "$answer" in [yY]*) github=yes ;; *) github=no ;; esac
    else github=no
    fi
fi
exe="$player/OniMoono"
if [ "$github" = yes ]; then
    # In the Steam sandbox's own folder too (the player's folder, with github for player).
    root=()
    [ -z "$inside" ] || root=("$(dirname "$inside")/github")
    out=$("$player/OniMoono" --install-versioned ${root[@]+"${root[@]}"}) || { printf '%s\n' "$out"; die "Moono could not be installed for updates from GitHub (see above)"; }
    printf '%s\n' "$out" | grep -v '^entry: ' || true
    exe=$(printf '%s\n' "$out" | sed -n 's/^entry: //p' | tail -n 1)
    [ -n "$exe" ] || die "Moono's --install-versioned named no entry point"
elif [ -n "$inside" ]; then
    rm -rf "$inside"; mkdir -p "$(dirname "$inside")"
    cp -r "$player" "$inside"
    player="$inside"
    exe="$player/OniMoono"
    say "Steam runs as a $sandbox here: the player is installed where it can see it ($player)."
fi

launch="\"$exe\" -- %command%"

# desktop_arg STRING: STRING as one argument of a desktop entry's Exec, as the specification
# quotes it: in double quotes with \ " ` $ escaped, then the key file's own \ escaped, % doubled.
desktop_arg()
{
    local s=$1
    s=${s//\\/\\\\}; s=${s//\"/\\\"}; s=${s//\`/\\\`}; s=${s//\$/\\\$}
    s=${s//\\/\\\\}; s=${s//%/%%}
    printf '"%s"' "$s"
}

# The applications menu: asked once on a terminal; an entry made before is kept up to date.
if [ "$menu" = ask ]; then
    if [ -f "$menu_entry" ]; then menu=yes
    elif [ -t 0 ]; then
        read -r -p "Add Moono to the applications menu? [Y/n] " answer || answer=n
        case "$answer" in [nN]*) menu=no ;; *) menu=yes ;; esac
    else menu=no
    fi
fi
if [ "$menu" = yes ]; then
    mkdir -p "$(dirname "$menu_entry")" "$(dirname "$menu_icon")"
    for icon in "$here/player/Moo.png" "$here/src/OniMoono.Desktop/Moo.png"; do
        [ -f "$icon" ] && { cp "$icon" "$menu_icon"; break; }
    done
    printf '%s\n' "[Desktop Entry]" "Type=Application" "Name=Oxygen Not Included (Moono)" "Comment=Oxygen Not Included on Moono" \
        "Exec=$(desktop_arg "$exe")" "Icon=$menu_icon" "Terminal=false" "Categories=Game;" \
        "StartupWMClass=OxygenNotIncluded" > "$menu_entry"
    say "In the applications menu: Oxygen Not Included (Moono). To remove it: ./setup.sh --remove-menu"
fi

# What each Steam account here has as the game's launch options, read (never written) from its
# localconfig.vdf: Steam keeps them under Software/Valve/Steam/apps/457140, and the account's
# name under friends/PersonaName. Prints "persona<TAB>options" per account.
read_launch_options()
{
    # The whole file as one string, read line by line: macOS's awk has no NUL record separator.
    awk '
    { text = text $0 "\n" }
    END {
        $0 = text
        n = 0; depth = 0; key = ""; haskey = 0; persona = ""; options = ""; i = 1; len = length($0)
        while (i <= len) {
            c = substr($0, i, 1)
            if (c == "{") { path[++depth] = tolower(key); haskey = 0; i++; continue }
            if (c == "}") { if (depth > 0) depth--; haskey = 0; i++; continue }
            if (c != "\"") { i++; continue }
            v = ""; i++
            while (i <= len) {
                c = substr($0, i, 1)
                if (c == "\\") { v = v substr($0, i + 1, 1); i += 2; continue }
                if (c == "\"") { i++; break }
                v = v c; i++
            }
            if (!haskey) { key = v; haskey = 1; continue }
            where = ""
            for (d = 1; d <= depth; d++) where = where (d > 1 ? "/" : "") path[d]
            if (where == "userlocalconfigstore/friends" && key == "PersonaName") persona = v
            if (where == "userlocalconfigstore/software/valve/steam/apps/457140" && key == "LaunchOptions") options = v
            haskey = 0
        }
        printf "%s\t%s\n", persona, options
    }' "$1"
}

accounts=""
for steam in "${steam_roots[@]}"; do
    for config in "$steam"/userdata/*/config/localconfig.vdf; do
        [ -f "$config" ] || continue
        accounts+="$(read_launch_options "$config")"$'\n'
    done
done
# One Steam install can be reached through several of those paths (~/.steam/steam is a link).
accounts=$(printf '%s' "$accounts" | sort -u)
# Set: the options start this player for the game (other options of the user's may be there too).
is_set() { [[ "$1" == *"\"$exe\""* && "$1" == *"%command%"* ]]; }
# Old: the options start the player from before the Moono name (oni-brutal's OniBrutal).
old_player() { [[ "$1" == *"/OniBrutal\""* && "$1" == *"%command%"* ]]; }
found=0; unset_count=0
while IFS=$'\t' read -r persona options; do
    [ -n "$persona$options" ] || continue
    found=1
    is_set "$options" || unset_count=$((unset_count + 1))
done <<< "$accounts"

say ""
while IFS=$'\t' read -r persona options; do
    [ -n "$persona$options" ] || continue
    if is_set "$options"; then
        say "Steam already starts Oxygen Not Included on Moono for $persona."
        # Options from before the Moono Tweaks screen: they still work, and win over the screen.
        if [[ "$options" == *"--game-tweak"* || "$options" == *"--splash"* || "$options" == *"--frame-stats"* ]]; then
            say "  Its launch options choose the tweaks, so the game's Moono Tweaks screen can't change those."
            say "  To choose them in the game instead, set the launch options to: $launch"
        fi
    elif old_player "$options"; then say "$persona: the launch options point at the old oni-brutal install; paste the new line."
    elif [ -n "$options" ]; then say "$persona: the launch options are set to something else: $options"
    else say "$persona: no launch options yet."
    fi
done <<< "$accounts"
if [ $found -eq 1 ] && [ $unset_count -eq 0 ]; then
    say ""
    say "Done. Nothing else to do: press Play in Steam. The optional tweaks are on the main menu: Moono Tweaks."
    say "To play the original game again, clear the launch options (right-click Oxygen Not Included → Properties)."
    exit 0
fi

# On the clipboard where a clipboard tool exists: copied from a terminal, a long line can pick
# up its wrapping.
copied=""
for tool in "pbcopy" "wl-copy" "xclip -selection clipboard" "xsel --clipboard --input"; do
    command -v "${tool%% *}" >/dev/null 2>&1 && printf '%s' "$launch" | $tool 2>/dev/null && { copied=1; break; }
done
[ $found -eq 1 ] && say ""
if [ -n "$copied" ]; then
    say "Done. The launch options are on your clipboard. In Steam: right-click Oxygen Not Included →"
    say "Properties → Launch Options, and paste them. They are:"
else
    say "Done. In Steam: right-click Oxygen Not Included → Properties → Launch Options, and paste:"
fi
say ""
say "    $launch"
say ""
say "Then press Play as usual. The optional tweaks are on the main menu: Moono Tweaks."
say "To play the original game again, clear the launch options."
