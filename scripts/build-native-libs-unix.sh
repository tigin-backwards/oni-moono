#!/usr/bin/env bash
# Builds the Linux or macOS player's native libraries (GLFW, stb, FreeType, the Vulkan Memory
# Allocator, shaderc, SPIRV-Tools and the launcher's SDL 3 and SDL3_ttf) from the sources pinned in
# src/OniMoono.NativeLibs/sources.sh, and copies them to DEST. They are kept in
# ~/.cache/oni-moono/native-libs/PLATFORM-KEY (KEY: a hash of the pins and the build files), which
# every checkout shares, so the next build copies them. The programs' builds run this
# (src/OniMoono.NativeLibs/NativeLibs.props).
#   scripts/build-native-libs-unix.sh linux|macos DEST
# linux: in the Steam Runtime's sniper SDK container (Docker, the image pinned by its digest, as
#   scripts/build-native-host-linux.sh): glibc 2.31, so they load on every system the game runs on.
# macos: on a Mac, with Xcode's command line tools and a pinned CMake, fetched when it isn't kept;
#   for ARCH (arm64, the default, or x86_64), macOS 15.0 and later, ad hoc signed.
# NATIVE_LIBS_JOBS=N: parallel jobs (default: one for each processor).
# ONI_NATIVE_LIBS=FOLDER: takes the files from FOLDER (a release's player folder) instead, for a
# machine without those tools.
set -euo pipefail
source "$(dirname "$0")/env.sh"
platform="$1" dest="$2"
dir="$root/src/OniMoono.NativeLibs"
case "$platform" in
    linux) files=(libglfw.so libstb.so libfreetype.so libvma.so libshaderc_shared.so libSPIRV-Tools-shared.so libSDL3.so.0 libSDL3_ttf.so.0)
        inputs=(sources.sh vma.cpp stb.c build-linux.sh); tag=linux ;;
    macos) files=(libglfw.dylib libstb.dylib libfreetype.dylib libvma.dylib libshaderc_shared.dylib libSPIRV-Tools-shared.dylib libSDL3.0.dylib libSDL3_ttf.0.dylib)
        inputs=(sources.sh vma.cpp stb.c freetype.exports build-mac.sh); tag="macos-${ARCH:-arm64}" ;;
    *) echo "build-native-libs-unix: linux or macos, not '$platform'" >&2; exit 2 ;;
esac
# (shasum where coreutils' sha256sum is missing: a Mac's.)
sha256() { if command -v sha256sum > /dev/null; then sha256sum; else shasum -a 256; fi | cut -d' ' -f1; }
# Each file that differs is replaced whole, for a program that has the old one open.
deliver() { # deliver FOLDER
    local f
    mkdir -p "$dest"
    for f in "${files[@]}"; do
        [ -f "$1/$f" ] || { echo "build-native-libs-unix: no $f in $1" >&2; exit 1; }
    done
    for f in "${files[@]}"; do
        cmp -s "$1/$f" "$dest/$f" && continue
        cp "$1/$f" "$dest/$f.$$"
        mv -f "$dest/$f.$$" "$dest/$f"
    done
}
if [ -n "${ONI_NATIVE_LIBS:-}" ]; then
    deliver "$ONI_NATIVE_LIBS"
    exit 0
fi
# shellcheck source=../src/OniMoono.NativeLibs/sources.sh
source "$dir/sources.sh"
image="$(sed -n 's/^image="\(.*\)"$/\1/p' "$root/scripts/build-native-host-linux.sh")"
key="$( (cd "$dir"; cat "${inputs[@]}"; [ "$platform" = macos ] || echo "$image") | sha256 | cut -c1-16)"
cache="$HOME/.cache/oni-moono/native-libs"
built="$cache/$tag-$key"
mkdir -p "$cache"
if ! [ -d "$built" ]; then
    if [ "$platform" = linux ] && ! command -v docker > /dev/null; then
        echo "build-native-libs-unix: the first build needs Docker; without it, set ONI_NATIVE_LIBS to the player folder of a Linux release" >&2
        exit 3
    elif [ "$platform" = macos ] && { [ "$(uname -s)" != Darwin ] || ! xcrun --find clang > /dev/null 2>&1; }; then
        echo "build-native-libs-unix: needs a Mac with Xcode's command line tools; without them, set ONI_NATIVE_LIBS to the player folder of a macOS release" >&2
        exit 3
    fi
    # One build at a time: the solution's projects ask for the files side by side. (Python's flock on
    # the shell's file: macOS has no flock command. Its python3 comes with the command line tools.)
    exec 9> "$cache/$tag.lock"
    if command -v flock > /dev/null; then flock 9; else python3 -I -c 'import fcntl; fcntl.flock(9, fcntl.LOCK_EX)'; fi
fi
if ! [ -d "$built" ]; then
    sources="${ONI_NATIVE_SOURCES:-$HOME/.cache/oni-moono/native-sources}"
    mkdir -p "$sources"
    stage="$(mktemp -d)"
    trap 'rm -rf "$stage"' EXIT
    fetch() { # fetch FILE URL SHA256: $sources/FILE, checked
        local part
        ! [ -f "$sources/$1" ] || [ "$(sha256 < "$sources/$1")" != "$3" ] || return 0
        part="$(mktemp "$sources/$1.XXXXXX")" # its own: the Windows build shares the folder
        curl -fsSL --retry 3 -o "$part" "$2"
        [ "$(sha256 < "$part")" = "$3" ] || { rm -f "$part"; echo "build-native-libs-unix: checksum mismatch for $2" >&2; exit 1; }
        mv -f "$part" "$sources/$1"
    }
    for entry in "${native_sources[@]}" "${player_sources[@]}" "${sdl_sources[@]}"; do
        read -r name repo commit sha <<< "$entry"
        fetch "$name-$commit.tar.gz" "https://codeload.github.com/$repo/tar.gz/$commit" "$sha"
        case "$name" in
            glslang|spirv-tools|spirv-headers) to="$stage/shaderc/third_party/$name" ;;
            freetype|harfbuzz) to="$stage/sdl-ttf/external/$name" ;;
            *) to="$stage/$name" ;;
        esac
        mkdir -p "$to"
        tar -xzf "$sources/$name-$commit.tar.gz" -C "$to" --strip-components=1
    done
    (cd "$dir" && cp "${inputs[@]}" "$stage/")
    if [ "$platform" = linux ]; then
        docker run --rm --network none --user "$(id -u):$(id -g)" -v "$stage:/build" -w /build -e HOME=/tmp -e JOBS="${NATIVE_LIBS_JOBS:-}" "$image" sh ./build-linux.sh
    else
        read -r version sha <<< "$mac_cmake"
        fetch "cmake-$version-macos-universal.tar.gz" "https://github.com/Kitware/CMake/releases/download/v$version/cmake-$version-macos-universal.tar.gz" "$sha"
        tar -xzf "$sources/cmake-$version-macos-universal.tar.gz" -C "$stage"
        (cd "$stage" && CMAKE="$stage/cmake-$version-macos-universal/CMake.app/Contents/bin/cmake" JOBS="${NATIVE_LIBS_JOBS:-}" ARCH="${ARCH:-arm64}" sh ./build-mac.sh)
    fi
    rm -rf "$built.part"
    mkdir -p "$built.part"
    cp "$stage/out/"* "$built.part/"
    mv "$built.part" "$built"
fi
deliver "$built"
