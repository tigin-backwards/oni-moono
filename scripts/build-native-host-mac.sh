#!/usr/bin/env bash
# Builds the macOS player's executable, src/OniMoono.NativeHost (ARCHITECTURE §2, "The macOS
# executable"), with clang on a Mac (Xcode's command line tools): arm64, built for macOS 11.0 and
# refusing to start below the player's minimum, 15.0 (build-mac.sh). Checks the Mach-O file (the
# architecture, its five exports, the deployment target, the SDK it records, the embedded
# Info.plist, no library outside the system) and copies it to DEST, over the SDK's apphost, and
# into the app bundle OniMoono.app beside DEST (for Game Mode, below), with SDL 3 and SDL3_ttf
# (BRUTAL's osx-arm64 builds, which only the crash window loads) beside DEST when they are not
# there yet.
#   scripts/build-native-host-mac.sh DEST/OniMoono
# ARCH=x86_64 builds the Intel executable (verification only, docs/research/macos-metal.md §28);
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
# Five, or four without the test hooks' moono_crash_test (MOONO_TEST_HOOKS=0: a release build).
crash_exports=5; [ "${MOONO_TEST_HOOKS:-}" != 0 ] || crash_exports=4
[ "$exports" = "$crash_exports" ] || { echo "build-native-host-mac: $exports moono_crash_ exports, not $crash_exports" >&2; exit 1; }
if [ "${MOONO_TEST_HOOKS:-}" = 0 ] && nm -gU "$exe" | grep -q '_moono_crash_test$'; then echo "build-native-host-mac: a release build exports moono_crash_test" >&2; exit 1; fi
plist=$(otool -X -s __TEXT __info_plist "$exe" | wc -l | tr -d ' ')
[ "$plist" -gt 0 ] || { echo "build-native-host-mac: no __TEXT,__info_plist section" >&2; exit 1; }
libraries=$(otool -L "$exe" | tail -n +2 | awk '{print $1}' | grep -v -E '^/usr/lib/|^/System/Library/' || true)
[ -z "$libraries" ] || { echo "build-native-host-mac: links outside the system: $libraries" >&2; exit 1; }
mkdir -p "$(dirname "$dest")"
cp "$exe" "$dest"
# The app bundle beside it, OniMoono.app (ARCHITECTURE §2, "The macOS app bundle"): the same
# executable in Contents/MacOS, which DEST hands over to at its start, so that Launch Services
# registers the game as an application of the games category and Game Mode turns on in a
# full-screen Space (docs/research/macos-metal.md §19.9). Contents/Info.plist is the embedded one
# with CFBundlePackageType APPL. Contents/MacOS/Restarter, where the game's App.Restart looks for
# it, is the executable again (named so, it runs the player's Restarter script): the bundle is
# sealed ad hoc, and a seal takes only signed programs in Contents/MacOS, which a script is only
# by extended attributes no archive keeps. No Contents/Resources (GLFW would make it the working
# folder), no symbolic link: plain files, which the archives, the Workshop and the installs' copies
# keep whole, signature and seal (Contents/_CodeSignature/CodeResources) included.
bundle="$(dirname "$dest")/OniMoono.app"
rm -rf "$bundle"
mkdir -p "$bundle/Contents/MacOS"
cp "$exe" "$bundle/Contents/MacOS/OniMoono"
cp "$exe" "$bundle/Contents/MacOS/Restarter"
cp "$src/Info-mac.plist" "$bundle/Contents/Info.plist"
plutil -insert CFBundlePackageType -string APPL "$bundle/Contents/Info.plist"
plutil -lint -s "$bundle/Contents/Info.plist"
codesign -f -s - "$bundle/Contents/MacOS/Restarter"
codesign -f -s - "$bundle"
codesign --verify --strict --deep "$bundle" || { echo "build-native-host-mac: $bundle's signature does not verify" >&2; exit 1; }
[ "$(plutil -extract LSApplicationCategoryType raw "$bundle/Contents/Info.plist")" = public.app-category.games ] || { echo "build-native-host-mac: $bundle has no games category" >&2; exit 1; }
# The bundle's minimum macOS is the executable's own check's (build-mac.sh's min).
want=$(sed -n 's/^min="\(.*\)"$/\1/p' "$src/build-mac.sh")
[ "$(plutil -extract LSMinimumSystemVersion raw "$bundle/Contents/Info.plist")" = "$want" ] || { echo "build-native-host-mac: LSMinimumSystemVersion is not $want" >&2; exit 1; }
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
echo "ok   $dest and $bundle: $arch, macOS $minos, $(du -k "$exe" | cut -f1) KB, $exports exports, $(otool -L "$exe" | tail -n +2 | wc -l | tr -d ' ') system libraries"
