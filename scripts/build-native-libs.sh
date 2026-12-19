#!/usr/bin/env bash
# Builds the Windows player's vma.dll, shaderc_shared.dll and SPIRV-Tools-shared.dll from source
# with the static C runtime (src/OniMoono.NativeLibs), and puts them in DEST over the ones
# BRUTAL's packages ship, which import MSVCP140.dll: built with MSVC 14.41, their std::mutex
# faults under an MSVCP140.dll older than 14.40 (#126). (shaderc_shared.dll has SPIRV-Tools
# linked in without its C API exported; the Vulkan device edits a shipped SPIR-V program with
# SPIRV-Tools-shared.dll's, HumanAtlasSpirv.) The same for the Moono launcher's
# SDL3.dll and SDL3_ttf.dll (sdl.cmd; BRUTAL's SDL3_ttf.dll imports VCRUNTIME140_1.dll), built
# and kept on their own (their own KEY), when DEST has them.
#   scripts/build-native-libs.sh DEST
# From WSL or from Git Bash on Windows (a GitHub Actions Windows runner), as
# scripts/build-native-host.sh: the sources (src/OniMoono.NativeLibs/sources.sh, each archive
# checked against its SHA-256, kept in ONI_NATIVE_SOURCES, default
# ~/.cache/oni-moono/native-sources) are unpacked in %TEMP% and built there by build.cmd with
# the Visual Studio C++ build tools. The DLLs are kept in out/native-libs/KEY (KEY: a hash of
# the sources' pins and the build files), so the next build copies them.
# NATIVE_LIBS_JOBS=N: Ninja's parallel jobs (default: Ninja's).
set -euo pipefail
source "$(dirname "$0")/env.sh"
dest="$1"
dir="$root/src/OniMoono.NativeLibs"
# shellcheck source=../src/OniMoono.NativeLibs/sources.sh
source "$dir/sources.sh"
case "$(uname -s)" in MINGW*|MSYS*) native=1 ;; *) native= ;; esac
# MOONO_MSVC_PIN=1 (GitHub Actions' Windows jobs): the MSVC toolset stub.lock pins, or a failed
# build (build.cmd); otherwise the newest one.
py=python3; python3 -c "" 2>/dev/null || py=python
export MOONO_MSVC=""
if [ "${MOONO_MSVC_PIN:-0}" = 1 ]; then
    MOONO_MSVC="$($py -I "$root/scripts/stub-lock.py" --msvc)"
    [ -n "$MOONO_MSVC" ] || { echo "build-native-libs: MOONO_MSVC_PIN=1, but stub.lock pins no MSVC toolset" >&2; exit 1; }
fi
# fetch NAME REPO COMMIT SHA: the archive in the sources cache, checked.
sources="${ONI_NATIVE_SOURCES:-$HOME/.cache/oni-moono/native-sources}"
fetch() {
    local archive="$sources/$1-$3.tar.gz"
    mkdir -p "$sources"
    if ! [ -f "$archive" ] || ! echo "$4  $archive" | sha256sum -c --quiet - 2>/dev/null; then
        curl -fsSL --retry 3 -o "$archive.part" "https://codeload.github.com/$2/tar.gz/$3"
        echo "$4  $archive.part" | sha256sum -c --quiet - || { rm -f "$archive.part"; echo "build-native-libs: $1: checksum mismatch for $2@$3" >&2; exit 1; }
        mv "$archive.part" "$archive"
    fi
    echo "$archive"
}
# stage: a new folder in Windows' %TEMP%.
stage_dir() {
    if [ -n "$native" ]; then echo "$(cygpath -u "$TEMP")/moono-nl-$$-$1"
    else echo "$(wslpath "$(cd /mnt/c && cmd.exe /c 'echo %TEMP%' 2>/dev/null | tr -d '\r')")/moono-nl-$$-$1"; fi
}
if [ -f "$dest/SDL3_ttf.dll" ]; then
    sdl_key="$( (cat "$dir/sources.sh" "$dir/sdl.cmd" "$0"; echo "msvc=$MOONO_MSVC") | sha256sum | cut -c1-16)"
    sdl_built="$root/out/native-libs/sdl-$sdl_key"
    if ! [ -f "$sdl_built/SDL3.dll" ] || ! [ -f "$sdl_built/SDL3_ttf.dll" ]; then
        [ -n "$native" ] || command -v cmd.exe >/dev/null || { echo "build-native-libs: needs Windows (WSL's cmd.exe, or Git Bash) and its Visual Studio C++ build tools" >&2; exit 3; }
        sdl_stage="$(stage_dir sdl)"
        rm -rf "$sdl_stage"; mkdir -p "$sdl_stage"
        trap 'rm -rf "$sdl_stage"' EXIT
        for entry in "${sdl_sources[@]}"; do
            read -r name repo commit sha <<< "$entry"
            archive="$(fetch "$name" "$repo" "$commit" "$sha")"
            case "$name" in
                freetype|harfbuzz) to="$sdl_stage/sdl-ttf/external/$name" ;;
                *) to="$sdl_stage/$name" ;;
            esac
            mkdir -p "$to"
            # Without the archive's symlinks (SDL_ttf's Xcode framework, harfbuzz's README): Git
            # Bash's tar on the Windows runner can't make one whose target comes later in the
            # archive, and the MSVC build reads none of them.
            links=()
            while read -r link; do links+=(--exclude="$link"); done < <(tar -tvzf "$archive" | awk '$1 ~ /^l/ {print $6}')
            tar -xzf "$archive" -C "$to" --strip-components=1 "${links[@]}"
        done
        cp "$dir/sdl.cmd" "$sdl_stage/"
        (cd "$sdl_stage" && WSLENV="${WSLENV:+$WSLENV:}MOONO_MSVC" MSYS2_ARG_CONV_EXCL='*' cmd.exe /c sdl.cmd "${NATIVE_LIBS_JOBS:-0}" 2>&1 | tr -d '\r' | tail -40) || true
        for lib in SDL3.dll SDL3_ttf.dll; do
            [ -f "$sdl_stage/out/$lib" ] || { echo "build-native-libs: the SDL build failed ($lib missing)" >&2; exit 1; }
        done
        mkdir -p "$sdl_built.part"
        cp "$sdl_stage/out/SDL3.dll" "$sdl_stage/out/SDL3_ttf.dll" "$sdl_built.part/"
        rm -rf "$sdl_built"; mv "$sdl_built.part" "$sdl_built"
        rm -rf "$sdl_stage"
        trap - EXIT
    fi
    cp "$sdl_built/SDL3.dll" "$sdl_built/SDL3_ttf.dll" "$dest/"
fi
key="$( (cat "$dir/sources.sh" "$dir/vma.cpp" "$dir/build.cmd" "$0"; echo "msvc=$MOONO_MSVC") | sha256sum | cut -c1-16)"
built="$root/out/native-libs/$key"
libs=(vma.dll shaderc_shared.dll SPIRV-Tools-shared.dll)
if ! [ -f "$built/vma.dll" ] || ! [ -f "$built/shaderc_shared.dll" ] || ! [ -f "$built/SPIRV-Tools-shared.dll" ]; then
    [ -n "$native" ] || command -v cmd.exe >/dev/null || { echo "build-native-libs: needs Windows (WSL's cmd.exe, or Git Bash) and its Visual Studio C++ build tools" >&2; exit 3; }
    sources="${ONI_NATIVE_SOURCES:-$HOME/.cache/oni-moono/native-sources}"
    mkdir -p "$sources"
    if [ -n "$native" ]; then
        stage="$(cygpath -u "$TEMP")/moono-nl-$$"
    else
        win_temp="$(cd /mnt/c && cmd.exe /c 'echo %TEMP%' 2>/dev/null | tr -d '\r')"
        stage="$(wslpath "$win_temp")/moono-nl-$$"
    fi
    rm -rf "$stage"; mkdir -p "$stage"
    trap 'rm -rf "$stage"' EXIT
    for entry in "${native_sources[@]}"; do
        read -r name repo commit sha <<< "$entry"
        archive="$sources/$name-$commit.tar.gz"
        if ! [ -f "$archive" ] || ! echo "$sha  $archive" | sha256sum -c --quiet - 2>/dev/null; then
            curl -fsSL --retry 3 -o "$archive.part" "https://codeload.github.com/$repo/tar.gz/$commit"
            echo "$sha  $archive.part" | sha256sum -c --quiet - || { rm -f "$archive.part"; echo "build-native-libs: $name: checksum mismatch for $repo@$commit" >&2; exit 1; }
            mv "$archive.part" "$archive"
        fi
        case "$name" in
            glslang|spirv-tools|spirv-headers) to="$stage/shaderc/third_party/$name" ;;
            *) to="$stage/$name" ;;
        esac
        mkdir -p "$to"
        tar -xzf "$archive" -C "$to" --strip-components=1
    done
    cp "$dir/vma.cpp" "$dir/build.cmd" "$stage/"
    # (MSYS2_ARG_CONV_EXCL: Git Bash passes /c to cmd.exe as it is.)
    (cd "$stage" && WSLENV="${WSLENV:+$WSLENV:}MOONO_MSVC" MSYS2_ARG_CONV_EXCL='*' cmd.exe /c build.cmd "${NATIVE_LIBS_JOBS:-0}" 2>&1 | tr -d '\r') || true
    for lib in "${libs[@]}"; do
        [ -f "$stage/out/$lib" ] || { echo "build-native-libs: the build failed ($lib missing)" >&2; exit 1; }
    done
    mkdir -p "$built.part"
    for lib in "${libs[@]}"; do cp "$stage/out/$lib" "$built.part/"; done
    rm -rf "$built"; mv "$built.part" "$built"
fi
for lib in "${libs[@]}"; do cp "$built/$lib" "$dest/"; done
