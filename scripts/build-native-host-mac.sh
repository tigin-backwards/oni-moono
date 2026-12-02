#!/usr/bin/env bash
# Builds the macOS player's executable, src/OniMoono.NativeHost (ARCHITECTURE §2, "The macOS
# executable"), with clang on a Mac (Xcode's command line tools): arm64, built for macOS 11.0 and
# refusing to start below the player's minimum, 15.0 (build-mac.sh). Checks the Mach-O file (the
# architecture, its five exports, the deployment target, the SDK it records, the embedded
# Info.plist, no library outside the system) and copies it to DEST, over the SDK's apphost, with
# SDL 3 and SDL3_ttf (BRUTAL's osx-arm64 builds, which only the crash window loads) beside it when
# they are not there yet.
#   scripts/build-native-host-mac.sh DEST/OniMoono
# ARCH=x86_64 builds the Intel executable (verification only, docs/research/macos-metal.md §22);
# BRUTAL has no x86_64 SDL, so MAC_SDL_DIR then names a folder holding x86_64 builds of
# libSDL3.0.dylib and libSDL3_ttf.0.dylib (the Intel runner takes Homebrew's).
set -euo pipefail
source "$(dirname "$0")/env.sh"
dest="$1"
[ "$(uname -s)" = Darwin ] || { echo "build-native-host-mac: needs macOS and clang" >&2; exit 3; }
src="$root/src/OniMoono.NativeHost"
stage="$(mktemp -d)"
trap 'rm -rf "$stage"' EXIT
cp "$src/"*.c "$src/"*.h "$src/exports_mac.list" "$src/Info-mac.plist" "$src/build-mac.sh" "$src/fonts/"*.ttf "$src/crash-moo.png" "$root/src/OniMoono.Host/Moo.ico" "$stage/"
arch="${ARCH:-arm64}"
(cd "$stage" && ARCH="$arch" sh ./build-mac.sh)
exe="$stage/OniMoono"
file "$exe" | grep -q "Mach-O 64-bit executable $arch" || { echo "build-native-host-mac: not an $arch executable: $(file "$exe")" >&2; exit 1; }
minos=$(otool -l "$exe" | awk '/LC_BUILD_VERSION/ { b = 1 } b && $1 == "minos" { print $2; exit }')
[ "$minos" = 11.0 ] || { echo "build-native-host-mac: built for macOS ${minos:-?}, not 11.0" >&2; exit 1; }
# The SDK recorded as Klei's player's, for the original's window style (build-mac.sh).
sdk=$(otool -l "$exe" | awk '/LC_BUILD_VERSION/ { b = 1 } b && $1 == "sdk" { print $2; exit }')
[ "$sdk" = 13.1 ] || { echo "build-native-host-mac: SDK ${sdk:-?} recorded, not 13.1" >&2; exit 1; }
exports=$(nm -gU "$exe" | awk '{print $3}' | grep -c '^_moono_crash_') || true
[ "$exports" = 5 ] || { echo "build-native-host-mac: $exports moono_crash_ exports, not 5" >&2; exit 1; }
plist=$(otool -X -s __TEXT __info_plist "$exe" | wc -l | tr -d ' ')
[ "$plist" -gt 0 ] || { echo "build-native-host-mac: no __TEXT,__info_plist section" >&2; exit 1; }
libraries=$(otool -L "$exe" | tail -n +2 | awk '{print $1}' | grep -v -E '^/usr/lib/|^/System/Library/' || true)
[ -z "$libraries" ] || { echo "build-native-host-mac: links outside the system: $libraries" >&2; exit 1; }
mkdir -p "$(dirname "$dest")"
cp "$exe" "$dest"
packages="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
for lib in ahwoo.brutal.sdl.native/*/runtimes/osx-arm64/native/libSDL3.0.dylib ahwoo.brutal.sdl.ttf.native/*/runtimes/osx-arm64/native/libSDL3_ttf.0.dylib; do
    name=$(basename "$lib")
    if [ "$arch" != arm64 ]; then
        # The arm64 copies the publish brought (osx-arm64's) give way to MAC_SDL_DIR's.
        cp "${MAC_SDL_DIR:?MAC_SDL_DIR: x86_64 SDL 3 and SDL3_ttf}/$name" "$(dirname "$dest")/$name"
        continue
    fi
    [ -f "$(dirname "$dest")/$name" ] && continue
    # shellcheck disable=SC2086  # $lib is a glob on purpose
    found=$(ls "$packages"/$lib 2> /dev/null | sort | tail -1) || true
    [ -n "$found" ] && cp "$found" "$(dirname "$dest")/" || echo "build-native-host-mac: no $name in $packages (the crash window needs it)" >&2
done
echo "ok   $dest: $arch, macOS $minos, $(du -k "$exe" | cut -f1) KB, $exports exports, $(otool -L "$exe" | tail -n +2 | wc -l | tr -d ' ') system libraries"
