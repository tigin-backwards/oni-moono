#!/usr/bin/env bash
# Builds the macOS player's executable, src/OniMoono.NativeHost (ARCHITECTURE §2, "The macOS
# executable"), with clang on a Mac (Xcode's command line tools): arm64, macOS 15. Checks the
# Mach-O file (arm64, its five exports, no library outside the system) and copies it to DEST,
# over the SDK's apphost, with SDL 3 and SDL3_ttf (BRUTAL's osx-arm64 builds, which only the
# crash window loads) beside it when they are not there yet.
#   scripts/build-native-host-mac.sh DEST/OniMoono
set -euo pipefail
source "$(dirname "$0")/env.sh"
dest="$1"
[ "$(uname -s)" = Darwin ] || { echo "build-native-host-mac: needs macOS and clang" >&2; exit 3; }
src="$root/src/OniMoono.NativeHost"
stage="$(mktemp -d)"
trap 'rm -rf "$stage"' EXIT
cp "$src/"*.c "$src/"*.h "$src/exports_mac.list" "$src/build-mac.sh" "$src/fonts/"*.ttf "$src/crash-moo.png" "$root/src/OniMoono.Host/Moo.ico" "$stage/"
(cd "$stage" && sh ./build-mac.sh)
exe="$stage/OniMoono"
file "$exe" | grep -q 'Mach-O 64-bit executable arm64' || { echo "build-native-host-mac: not an arm64 executable: $(file "$exe")" >&2; exit 1; }
exports=$(nm -gU "$exe" | awk '{print $3}' | grep -c '^_moono_crash_') || true
[ "$exports" = 5 ] || { echo "build-native-host-mac: $exports moono_crash_ exports, not 5" >&2; exit 1; }
libraries=$(otool -L "$exe" | tail -n +2 | awk '{print $1}' | grep -v -E '^/usr/lib/|^/System/Library/' || true)
[ -z "$libraries" ] || { echo "build-native-host-mac: links outside the system: $libraries" >&2; exit 1; }
mkdir -p "$(dirname "$dest")"
cp "$exe" "$dest"
packages="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
for lib in ahwoo.brutal.sdl.native/*/runtimes/osx-arm64/native/libSDL3.0.dylib ahwoo.brutal.sdl.ttf.native/*/runtimes/osx-arm64/native/libSDL3_ttf.0.dylib; do
    name=$(basename "$lib")
    [ -f "$(dirname "$dest")/$name" ] && continue
    # shellcheck disable=SC2086  # $lib is a glob on purpose
    found=$(ls "$packages"/$lib 2> /dev/null | sort | tail -1) || true
    [ -n "$found" ] && cp "$found" "$(dirname "$dest")/" || echo "build-native-host-mac: no $name in $packages (the crash window needs it)" >&2
done
echo "ok   $dest: arm64, $(du -k "$exe" | cut -f1) KB, $exports exports, $(otool -L "$exe" | tail -n +2 | wc -l | tr -d ' ') system libraries"
