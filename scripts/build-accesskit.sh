#!/usr/bin/env bash
# Builds AccessKit's C bindings (accesskit-c, src/OniMoono.NativeLibs/sources.sh), the Moono
# launcher's screen-reader support (src/OniMoono.Host/Launcher/AccessKit.cs, docs/LAUNCHER.md
# "Screen readers"), from source with sources.sh's Rust toolchain, and copies the library into
# DEST (a folder): libaccesskit.so, accesskit.dll or libaccesskit.dylib.
#   scripts/build-accesskit.sh linux|windows|macos DEST
# linux: in the Steam Runtime's sniper SDK container (Docker, the image
#   build-native-host-linux.sh pins), offline, so it needs glibc 2.31 at most; without Docker, with
#   this machine's cc (a warning: it may need a newer glibc).
# windows: with the Visual Studio C++ build tools and the static C runtime (#126: no
#   VCRUNTIME140.dll), from WSL (cmd.exe, staged in %TEMP%) or from Git Bash on Windows.
# macos: on a Mac, for ARCH (arm64, the default, or x86_64), macOS 15.0 and later, ad-hoc signed.
# The archive is checked against its SHA-256 (kept in ONI_NATIVE_SOURCES, default
# ~/.cache/oni-moono/native-sources); the crates come from Cargo.lock, checked by cargo. The
# library is kept in out/native-libs/accesskit-PLATFORM-KEY (KEY: a hash of the pins and this
# script), so the next build copies it, and in out/native/accesskit/PLATFORM for the host's builds. The toolchain is installed with rustup when it is missing.
set -euo pipefail
source "$(dirname "$0")/env.sh"
platform="$1" dest="$2"
dir="$root/src/OniMoono.NativeLibs"
# shellcheck source=../src/OniMoono.NativeLibs/sources.sh
source "$dir/sources.sh"
read -r name repo commit sha <<< "${accesskit_sources[0]}"
rust="$accesskit_rust"
arch="${ARCH:-arm64}"
# (shasum where coreutils' sha256sum is missing: a Mac's.)
sha256() { if command -v sha256sum > /dev/null; then sha256sum; else shasum -a 256; fi; }
case "$platform" in
    linux) lib=libaccesskit.so; tag=linux ;;
    windows) lib=accesskit.dll; tag=windows ;;
    macos) lib=libaccesskit.dylib; tag="macos-$arch" ;;
    *) echo "build-accesskit: linux, windows or macos, not '$platform'" >&2; exit 2 ;;
esac
key="$( (cat "$dir/sources.sh" "$0") | sha256 | cut -c1-16)"
built="$root/out/native-libs/accesskit-$tag-$key"
# DEST, and out/native/accesskit/PLATFORM, where the host's build takes it from (OniMoono.Host.csproj).
deliver() {
    mkdir -p "$dest" "$root/out/native/accesskit/$tag"
    cp "$built/$lib" "$dest/"
    cp "$built/$lib" "$root/out/native/accesskit/$tag/"
}
if [ -f "$built/$lib" ]; then
    deliver
    exit 0
fi
sources="${ONI_NATIVE_SOURCES:-$HOME/.cache/oni-moono/native-sources}"
archive="$sources/$name-$commit.tar.gz"
mkdir -p "$sources"
if ! [ -f "$archive" ] || [ "$(sha256 < "$archive" | cut -d' ' -f1)" != "$sha" ]; then
    curl -fsSL --retry 3 -o "$archive.part" "https://codeload.github.com/$repo/tar.gz/$commit"
    [ "$(sha256 < "$archive.part" | cut -d' ' -f1)" = "$sha" ] || { rm -f "$archive.part"; echo "build-accesskit: checksum mismatch for $repo@$commit" >&2; exit 1; }
    mv "$archive.part" "$archive"
fi
# A smaller library without debug information (accesskit-c's release profile keeps it), panics
# abort as its profile says.
export CARGO_PROFILE_RELEASE_DEBUG=false CARGO_PROFILE_RELEASE_STRIP=symbols
toolchain() { # toolchain RUSTUP: the pinned toolchain, installed when missing
    "$1" run "$rust" rustc -V > /dev/null 2>&1 || "$1" toolchain install "$rust" --profile minimal --no-self-update
}
case "$platform" in
linux)
    stage="$(mktemp -d)"
    trap 'rm -rf "$stage"' EXIT
    tar -xzf "$archive" -C "$stage" --strip-components=1
    toolchain rustup
    # The crates fetched here, then the build offline in the container.
    cargo "+$rust" fetch --locked --manifest-path "$stage/Cargo.toml" > /dev/null
    image="$(sed -n 's/^image="\(.*\)"$/\1/p' "$root/scripts/build-native-host-linux.sh")"
    build=(cargo rustc --release --locked --offline --lib --crate-type cdylib)
    if command -v docker > /dev/null; then
        cargo_home="${CARGO_HOME:-$HOME/.cargo}"
        rust_dir="$(dirname "$(dirname "$(rustup "+$rust" which rustc)")")"
        mkdir -p "$stage/.cargo/registry"
        docker run --rm --network none --user "$(id -u):$(id -g)" -v "$stage:/build" -v "$cargo_home/registry:/build/.cargo/registry" \
            -v "$rust_dir:/rust:ro" -w /build -e CARGO_HOME=/build/.cargo -e PATH=/rust/bin:/usr/bin:/bin \
            -e CARGO_PROFILE_RELEASE_DEBUG -e CARGO_PROFILE_RELEASE_STRIP \
            -e RUSTFLAGS="--remap-path-prefix=/build/.cargo/registry/src=/cargo --remap-path-prefix=/build=/accesskit-c" \
            "$image" "${build[@]}"
    else
        echo "build-accesskit: no Docker: built with this machine's cc, so it may need a newer glibc than the game's" >&2
        (cd "$stage" && cargo "+$rust" "${build[@]:1}")
    fi
    out="$stage/target/release/$lib"
    # glibc 2.31 at most (the sniper runtime's), as the player's own executable (weak symbols
    # aside: pidfd_spawnp and its kin, which Rust's std looks up and does without).
    if command -v objdump > /dev/null && command -v docker > /dev/null; then
        newest="$(objdump -T "$out" | awk '$2 != "w" && /GLIBC_/ {sub(/.*GLIBC_/, ""); sub(/\).*/, ""); print}' | sort -uV | tail -1)"
        [ "$(printf '%s\n2.31\n' "$newest" | sort -V | tail -1)" = 2.31 ] || { echo "build-accesskit: $lib needs glibc $newest" >&2; exit 1; }
    fi
    ;;
windows)
    case "$(uname -s)" in MINGW*|MSYS*) native=1 ;; *) native= ;; esac
    [ -n "$native" ] || command -v cmd.exe > /dev/null || { echo "build-accesskit: needs Windows (WSL's cmd.exe, or Git Bash) and its Visual Studio C++ build tools" >&2; exit 3; }
    if [ -n "$native" ]; then stage="$(cygpath -u "$TEMP")/moono-ak-$$"
    else stage="$(wslpath "$(win_echo TEMP)")/moono-ak-$$"; fi
    rm -rf "$stage"; mkdir -p "$stage"
    trap 'rm -rf "$stage"' EXIT
    tar -xzf "$archive" -C "$stage" --strip-components=1
    # (MSYS2_ARG_CONV_EXCL: Git Bash passes /c to cmd.exe as it is.)
    run() { (cd "$stage" && WSLENV="${WSLENV:+$WSLENV:}RUSTFLAGS:CARGO_PROFILE_RELEASE_DEBUG:CARGO_PROFILE_RELEASE_STRIP" MSYS2_ARG_CONV_EXCL='*' cmd.exe /c "$1" 2>&1 | tr -d '\r'); }
    run "rustup run $rust rustc -V" > /dev/null 2>&1 || run "rustup toolchain install $rust --profile minimal --no-self-update" | tail -2
    cargo_home="$(run "if defined CARGO_HOME (echo %CARGO_HOME%) else (echo %USERPROFILE%\\.cargo)" | tail -1)"
    stage_win="$(cd "$stage" && pwd -W 2> /dev/null)" || stage_win="$(wslpath -w "$stage")"
    export RUSTFLAGS="-C target-feature=+crt-static --remap-path-prefix=$stage_win=C:/accesskit-c --remap-path-prefix=$cargo_home\\registry\\src=C:/cargo"
    run "cargo +$rust rustc --release --locked --lib --crate-type cdylib" | tail -3
    out="$stage/target/release/$lib"
    ;;
macos)
    [ "$(uname -s)" = Darwin ] || { echo "build-accesskit: macos needs a Mac" >&2; exit 3; }
    case "$arch" in arm64) target=aarch64-apple-darwin ;; x86_64) target=x86_64-apple-darwin ;; *) echo "build-accesskit: ARCH arm64 or x86_64" >&2; exit 2 ;; esac
    stage="$(mktemp -d)"
    trap 'rm -rf "$stage"' EXIT
    tar -xzf "$archive" -C "$stage" --strip-components=1
    toolchain rustup
    rustup target add --toolchain "$rust" "$target" > /dev/null
    (cd "$stage" && MACOSX_DEPLOYMENT_TARGET=15.0 RUSTFLAGS="--remap-path-prefix=$stage=/accesskit-c --remap-path-prefix=${CARGO_HOME:-$HOME/.cargo}/registry/src=/cargo" \
        cargo "+$rust" rustc --release --locked --lib --crate-type cdylib --target "$target")
    out="$stage/target/$target/release/$lib"
    # Apple Silicon runs only signed code: the linker's ad-hoc signature, made again after strip.
    codesign --verify "$out" 2> /dev/null || codesign -f -s - "$out"
    codesign --verify --strict "$out"
    ;;
esac
[ -f "$out" ] || { echo "build-accesskit: the build failed ($lib missing)" >&2; exit 1; }
mkdir -p "$built.part"
cp "$out" "$built.part/"
rm -rf "$built"; mv "$built.part" "$built"
deliver
echo "ok   $dest/$lib: $tag, $(( $(wc -c < "$built/$lib") / 1000 )) KB"
