#!/usr/bin/env bash
# Builds Moono's player from source (Linux, and macOS on Apple Silicon), then runs setup.sh.
#
# For a clone of the repository (or GitHub's "Source code" archive); a release has the player
# built already, and its setup.sh is all it needs. Uses a .NET SDK of the version global.json
# pins (a later patch release works too): one already installed, or one installed into ~/.dotnet
# (no root needed). Builds the self-contained player into out/player, with Moono's own OniMoono
# where a C compiler is there, then runs ./setup.sh with the same arguments, which installs it
# for Steam.
#   ./build.sh [--menu | --no-menu | --remove-menu] [GAME_DIR]
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# A player to play, as a release's: without the test hooks (docs/DEVELOPMENT.md, "Test hooks").
export MOONO_TEST_HOOKS=0

say() { printf '%s\n' "$*"; }
die() { printf 'build: %s\n' "$*" >&2; exit 1; }

releases=https://github.com/tigin-backwards/oni-moono/releases/latest
mac=0
[ "$(uname -s)" = Darwin ] && mac=1
for arg in "$@"; do
    # Nothing to build for removing the menu entry.
    [ "$arg" = --remove-menu ] && exec bash "$here/setup.sh" "$@"
done
[ -f "$here/global.json" ] && [ -d "$here/src/OniMoono.Host" ] || die "this folder has no source code to build; run ./setup.sh"

say "Moono: Oxygen Not Included on its own engine (unofficial). Building the player from source."
# The game, found as setup.sh finds it: the build reads its assemblies.
game=$(bash "$here/setup.sh" --print-game "$@") || exit 1
say "Game: $game"

# A .NET SDK of the version global.json pins (a later patch release works too): one already
# installed, or one installed into ~/.dotnet (no root needed).
version=$(sed -n 's/.*"version"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' "$here/global.json")
want=${version%??} # 10.0.402 -> 10.0.4
dotnet=""
for candidate in "$HOME/.dotnet/dotnet" "$(command -v dotnet || true)"; do
    [ -n "$candidate" ] && [ -x "$candidate" ] && "$candidate" --list-sdks 2>/dev/null | grep -q "^$want" && { dotnet=$candidate; break; }
done
if [ -z "$dotnet" ]; then
    say "No .NET SDK $version here: installing it into ~/.dotnet (no root needed)."
    say "Downloading Microsoft's installer from https://dot.net/v1/dotnet-install.sh, then the SDK (about 250 MB)"
    say "from builds.dotnet.microsoft.com. This can take a while. If the download is slow or fails, a release"
    say "needs no SDK: $releases"
    installer=$(mktemp)
    curl -fL --progress-bar https://dot.net/v1/dotnet-install.sh -o "$installer" || die "couldn't download the .NET installer"
    bash "$installer" --version "$version" --install-dir "$HOME/.dotnet" || die "installing the .NET SDK $version failed"
    rm -f "$installer"
    dotnet="$HOME/.dotnet/dotnet"
fi
DOTNET_ROOT="$(dirname "$dotnet")"
export DOTNET_ROOT DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

rid=linux-x64; game_dir=$game
# The Linux player's native libraries are compiled in a container (scripts/build-native-libs-unix.sh).
if [ $mac -eq 0 ] && [ -z "${ONI_NATIVE_LIBS:-}" ] && ! command -v docker > /dev/null; then
    die "building the Linux player's native libraries needs Docker. Without it, extract a Linux release ($releases) and set ONI_NATIVE_LIBS to its player folder; or play the release itself, which needs no build"
fi
# The Mac player's are compiled with Xcode's command line tools.
if [ $mac -eq 1 ] && [ -z "${ONI_NATIVE_LIBS:-}" ] && ! xcrun --find clang > /dev/null 2>&1; then
    die "building the Mac player's native libraries needs Xcode's command line tools (xcode-select --install). Without them, extract a macOS release ($releases) and set ONI_NATIVE_LIBS to its player folder; or play the release itself, which needs no build"
fi
[ -z "${ONI_NATIVE_LIBS:-}" ] || ONI_NATIVE_LIBS="$(cd "$ONI_NATIVE_LIBS" && pwd)" || die "ONI_NATIVE_LIBS names no folder"
if [ $mac -eq 1 ]; then
    # The build reads the game's assemblies from OxygenNotIncluded_Data/Managed, Linux's and
    # Windows' layout: a folder that has the bundle's data folder under that name.
    rid=osx-arm64; game_dir=$(mktemp -d)
    ln -s "$game/OxygenNotIncluded.app/Contents/Resources/Data" "$game_dir/OxygenNotIncluded_Data"
fi
say "Building the player: NuGet packages from nuget.org, then the build (a few minutes the first time)..."
# Self-contained: it carries its own .NET runtime, so it runs where Steam starts it (a snap's
# Steam can't see ~/.dotnet).
# The output is shown only if the build fails.
if ! output=$("$dotnet" build "$here/src/OniMoono.Host" -c Release -r "$rid" --self-contained true -p:OniGameDir="$game_dir" -v q -nologo 2>&1); then
    printf '%s\n' "$output" >&2
    die "the build failed"
fi
[ "$game_dir" = "$game" ] || rm -rf "$game_dir"
player="$here/out/player"
rm -rf "$player"
cp -r "$here/out/bin/OniMoono.Host/release_$rid" "$player"
rm -f "$player"/FacadeGen*
# OniMoono for a player built here: Moono's own executable (src/OniMoono.NativeHost), which
# records a crash in native code in Player.log, with a dump, and shows the crash window. It
# needs a C compiler, which the .NET SDK doesn't include; without one the SDK's OniMoono
# stays, which plays the same but records no such crash (a release's player has ours).
if [ $mac -eq 1 ]; then
    # The Mac's: built with clang from Xcode's command line tools (xcode-select --install).
    if xcrun --find clang > /dev/null 2>&1; then
        if ! output=$("$here/scripts/build-native-host-mac.sh" "$player/OniMoono" 2>&1); then
            printf '%s\n' "$output" >&2
            die "building OniMoono (src/OniMoono.NativeHost) failed"
        fi
    else
        say "No C compiler (xcode-select --install): OniMoono is the .NET SDK's, which records no crash in native code and shows no crash window (a release's player does)."
    fi
elif command -v cc > /dev/null; then
    native=$(mktemp -d)
    cp "$here/src/OniMoono.NativeHost/"*.c "$here/src/OniMoono.NativeHost/"*.h "$here/src/OniMoono.NativeHost/fonts_linux.S" \
       "$here/src/OniMoono.NativeHost/exports_linux.list" "$here/src/OniMoono.NativeHost/build-linux.sh" \
       "$here/src/OniMoono.NativeHost/fonts/"*.ttf "$here/src/OniMoono.NativeHost/crash-moo.png" "$here/src/OniMoono.Host/Moo.ico" "$native/"
    if output=$(cd "$native" && CC=cc sh ./build-linux.sh 2>&1); then
        cp "$native/OniMoono" "$player/OniMoono"
    else
        printf '%s\n' "$output" >&2
        die "building OniMoono (src/OniMoono.NativeHost) failed"
    fi
    rm -rf "$native"
else
    say "No C compiler (cc): OniMoono is the .NET SDK's, which records no crash in native code and shows no crash window (a release's player does)."
fi
say "Built: $player"
say ""

exec bash "$here/setup.sh" "$@"
