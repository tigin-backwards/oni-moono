#!/usr/bin/env bash
# Builds the Windows player's native libraries from the sources pinned in
# src/OniMoono.NativeLibs/sources.sh, with MSVC and the static C runtime, and puts them in DEST:
# - vma.dll, shaderc_shared.dll and SPIRV-Tools-shared.dll (build.cmd; shaderc_shared.dll has
#   SPIRV-Tools linked in without its C API exported, and the Vulkan device edits a shipped SPIR-V
#   program with SPIRV-Tools-shared.dll's, HumanAtlasSpirv);
# - the Moono launcher's SDL3.dll and SDL3_ttf.dll (sdl.cmd);
# - glfw3.dll, stb.dll and freetype.dll (player.cmd).
# The static runtime, because a DLL that imports MSVCP140.dll or VCRUNTIME140_1.dll takes the
# version the machine has: one built with MSVC 14.40 or later faults under an older one (#126).
#   scripts/build-native-libs.sh DEST
# From WSL or from Git Bash on Windows (a GitHub Actions Windows runner), as
# scripts/build-native-host.sh: the sources (each archive checked against its SHA-256, kept in
# ONI_NATIVE_SOURCES, default ~/.cache/oni-moono/native-sources) are unpacked in %TEMP% and built
# there with the Visual Studio C++ build tools. Each .cmd's DLLs are kept in
# out/native-libs/NAME-KEY (KEY: a hash of the pins and the build files), so the next build copies
# them.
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
sources="${ONI_NATIVE_SOURCES:-$HOME/.cache/oni-moono/native-sources}"
[ -z "$native" ] || sources="$(cygpath -u "$sources")" # tar takes C: for a host
stage=
trap '[ -z "$stage" ] || rm -rf "$stage"' EXIT
# unpack ENTRY: one of sources.sh's archives, fetched when it isn't kept, checked, into the stage.
unpack() {
    local name repo commit sha archive part to link links=()
    read -r name repo commit sha <<< "$1"
    archive="$sources/$name-$commit.tar.gz"
    mkdir -p "$sources"
    if ! [ -f "$archive" ] || ! echo "$sha  $archive" | sha256sum -c --quiet - 2>/dev/null; then
        part="$(mktemp "$archive.XXXXXX")" # its own: the Linux build shares the folder
        curl -fsSL --retry 3 -o "$part" "https://codeload.github.com/$repo/tar.gz/$commit"
        echo "$sha  $part" | sha256sum -c --quiet - || { rm -f "$part"; echo "build-native-libs: $name: checksum mismatch for $repo@$commit" >&2; exit 1; }
        mv -f "$part" "$archive"
    fi
    case "$name" in
        glslang|spirv-tools|spirv-headers) to="$stage/shaderc/third_party/$name" ;;
        freetype|harfbuzz) to="$stage/sdl-ttf/external/$name" ;;
        *) to="$stage/$name" ;;
    esac
    mkdir -p "$to"
    # Without the archive's symlinks (SDL_ttf's Xcode framework, harfbuzz's README): Git Bash's tar
    # on the Windows runner can't make one whose target comes later in the archive, and the MSVC
    # builds read none of them.
    while read -r link; do links+=(--exclude="$link"); done < <(tar -tvzf "$archive" | awk '$1 ~ /^l/ {print $6}')
    tar -xzf "$archive" -C "$to" --strip-components=1 ${links[@]+"${links[@]}"}
}
# build NAME "FILES" "DLLS" ENTRY...: NAME.cmd's DLLS from the entries' sources and FILES of
# src/OniMoono.NativeLibs, into DEST.
build() {
    local name="$1" files="$2" dlls="$3" key built windows_temp file dll entry whole=1
    shift 3
    key="$( (cd "$dir"; cat sources.sh "$name.cmd"; for file in $files; do cat "$file"; done; cat "$root/scripts/build-native-libs.sh"; echo "msvc=$MOONO_MSVC") | sha256sum | cut -c1-16)"
    built="$root/out/native-libs/$name-$key"
    for dll in $dlls; do [ -f "$built/$dll" ] || whole=; done
    if [ -z "$whole" ]; then
        [ -n "$native" ] || command -v cmd.exe >/dev/null || { echo "build-native-libs: needs Windows (WSL's cmd.exe, or Git Bash) and its Visual Studio C++ build tools" >&2; exit 3; }
        if [ -n "$native" ]; then windows_temp="$(cygpath -u "$TEMP")"
        else windows_temp="$(wslpath "$(cd /mnt/c && cmd.exe /c 'echo %TEMP%' 2>/dev/null | tr -d '\r')")"; fi
        stage="$windows_temp/moono-nl-$$-$name"
        rm -rf "$stage"; mkdir -p "$stage"
        for entry in "$@"; do unpack "$entry"; done
        for file in "$name.cmd" $files; do cp "$dir/$file" "$stage/"; done
        # (MSYS2_ARG_CONV_EXCL: Git Bash passes /c to cmd.exe as it is.)
        (cd "$stage" && WSLENV="${WSLENV:+$WSLENV:}MOONO_MSVC" MSYS2_ARG_CONV_EXCL='*' cmd.exe /c "$name.cmd" "${NATIVE_LIBS_JOBS:-0}" 2>&1 | tr -d '\r') || true
        for dll in $dlls; do
            [ -f "$stage/out/$dll" ] || { echo "build-native-libs: $name.cmd failed ($dll missing)" >&2; exit 1; }
        done
        rm -rf "$built" "$built.part"; mkdir -p "$built.part"
        for dll in $dlls; do cp "$stage/out/$dll" "$built.part/"; done
        mv "$built.part" "$built"
        rm -rf "$stage"; stage=
    fi
    mkdir -p "$dest"
    for dll in $dlls; do cp "$built/$dll" "$dest/"; done
}
build build "vma.cpp" "vma.dll shaderc_shared.dll SPIRV-Tools-shared.dll" "${native_sources[@]}"
build sdl "" "SDL3.dll SDL3_ttf.dll" "${sdl_sources[@]}"
build player "stb.c" "glfw3.dll stb.dll freetype.dll" "${player_sources[@]}"
