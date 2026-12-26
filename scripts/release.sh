#!/usr/bin/env bash
# Builds the release archives into out/release (from WSL: the Windows player's OniMoono.exe is
# built with MSVC, scripts/build-native-host.sh; the Linux player's OniMoono in Docker,
# scripts/build-native-host-linux.sh): the self-contained player for Windows and for
# Linux, each with its setup script, the README and BRUTAL's NOTICE.txt, under one top folder
# named oni-moono (extracting a newer release over an older one keeps the paths the same).
#   MOONO_RELEASE=vYYYY.MM.DD.NN scripts/release.sh [VERSION]
#                                     (VERSION defaults to scripts/release-version.sh's: the
#                                     tag without its v, or HEAD's commit date)
# MOONO_PLATFORMS="windows linux" (the default) picks the archives: GitHub Actions
# (.github/workflows/build.yml, docs/RELEASES.md) builds each on its own runner, the Windows one
# natively there; "macos" adds the osx-arm64 archive, built on a Mac (build.yml's macOS job for
# a release, .github/workflows/macos-package.yml on master pushes). MOONO_RELEASE=none builds a
# development player (it checks for no updates). MOONO_STUB_EXE=EXE ships EXE as the Windows
# player's OniMoono.exe (the previous release's stub, scripts/stub-reuse.py); by default, the one
# built here.
# MOONO_RELEASE is the tag the release will have: the player compares it with the releases on
# GitHub for the main menu's update badge (src/OniMoono.Host/UpdateCheck.cs), so a release
# build without it (or with another form) fails here. Development builds (dotnet build,
# scripts/run.sh) need none: they check for no updates.
# The build compiles against the game's assemblies, so it runs where the game is installed
# (ONI_GAME_DIR); nothing of the game goes into the archives.
# No test hooks (docs/DEVELOPMENT.md, "Test hooks"): MOONO_TEST_HOOKS=0 leaves the
# OniMoono.TestHooks assembly out of the players and builds the executables without theirs
# (MOONO_NO_TEST_HOOKS); scripts/check-release-clean.py checks each archive's folder for them.
set -euo pipefail
export MOONO_TEST_HOOKS=0
tag="${MOONO_RELEASE:-}"
if [ "$tag" != none ] && ! [[ "$tag" =~ ^v[0-9]{4}\.[0-9]{2}\.[0-9]{2}\.[0-9]{2}$ ]]; then
    echo "MOONO_RELEASE must be the tag this release will get, like v2026.11.03.01 (got '${tag}'):" >&2
    echo "the player compares it with GitHub's releases for the main menu's update badge" >&2
    exit 1
fi
source "$(dirname "$0")/env.sh"
unset ONI_NATIVE_LIBS # a release's native libraries are built from source, not taken from another
platforms="${MOONO_PLATFORMS:-windows linux}"
release_prop=(); [ "$tag" = none ] || release_prop=(-p:MoonoRelease="$tag")
# python3, or on a Windows runner python.
py=python3; python3 -c "" 2>/dev/null || py=python
version="${1:-$("$root/scripts/release-version.sh")}"
out="$root/out/release"
rm -rf "$out"; mkdir -p "$out"
# Each build starts from an empty output folder, so nothing stale (the host from before it was
# named OniMoono, OniBrutal.exe and its OniBrutal.dll) goes into an archive.
build() { rm -rf "$root/out/bin/$(basename "$1")/release_$2"; dotnet build "$1" -c Release -r "$2" --self-contained true -p:OniGameDir="$game" ${release_prop[@]+"${release_prop[@]}"} -v q -nologo "-clp:ErrorsOnly;NoSummary"; }

stage() { # stage DIR SETUP: the archive's oni-moono folder
    mkdir -p "$1/player"
    cp "$root/$2" "$root/README.md" "$root/NOTICE.txt" "$1/"
}

# manifest DIR FILE: FILE lists the SHA-256 of every file under DIR (the archive's oni-moono
# folder), with paths relative to it and /, sorted, in sha256sum's format: release.yml signs
# provenance for each file in it (docs/RELEASES.md), and it is a release asset of its own.
manifest() {
    (cd "$1" && $py -I -c "
import hashlib, os, sys
paths = sorted(os.path.relpath(os.path.join(d, f)).replace(os.sep, '/') for d, _, files in os.walk('.') for f in files)
with open(sys.argv[1], 'wb') as out:
    for p in paths:
        with open(p, 'rb') as f: out.write(('%s  %s\\n' % (hashlib.sha256(f.read()).hexdigest(), p)).encode())
" "$2")
}

# zip_folder DIR ZIP [unix]: DIR's oni-moono folder into ZIP, the paths with / and sorted. Every
# platform's archive is a zip: its central directory lets the GitHub updater fetch single files
# (src/OniMoono.Host/Install/GitHubSource.cs). With `unix`, each entry records its Unix mode
# (create_system 3, the mode in external_attr's high 16 bits), as Info-ZIP's zip does: unzip,
# bsdtar, ditto and Archive Utility restore the executable bits from it; Python's zipfile
# doesn't write it otherwise and doesn't restore it (our own extracting scripts do).
zip_folder() {
    (cd "$1" && $py -I -c "
import os, stat, sys, zipfile
unix = sys.argv[2] == 'unix'
paths = sorted(os.path.join(d, f).replace(os.sep, '/') for d, _, files in os.walk('oni-moono') for f in files)
with zipfile.ZipFile(sys.argv[1], 'w', zipfile.ZIP_DEFLATED, compresslevel=9) as z:
    for p in paths:
        info = zipfile.ZipInfo.from_file(p, p)
        info.compress_type = zipfile.ZIP_DEFLATED
        if unix:
            info.create_system = 3
            info.external_attr = (stat.S_IFREG | (0o755 if os.stat(p).st_mode & 0o111 else 0o644)) << 16
        with open(p, 'rb') as f:
            z.writestr(info, f.read(), compresslevel=9)
" "$2" "${3:-}")
}

# Windows: OniMoono.exe with the Restarter.exe the game's App.Restart starts.
if [[ " $platforms " == *" windows "* ]]; then
build "$root/src/OniMoono.Host" win-x64
build "$root/src/OniMoono.Restarter" win-x64
win="$out/windows/oni-moono"
stage "$win" setup.ps1
cp "$root/setup.cmd" "$win/"
cp -r "$root/out/bin/OniMoono.Host/release_win-x64/." "$win/player/"
rm -f "$win/player/Restarter" "$win/player/"FacadeGen*
cp "$root/out/bin/OniMoono.Restarter/release_win-x64/Restarter."{exe,dll,deps.json,runtimeconfig.json} "$win/player/"
# OniMoono.exe: our native host, in place of the SDK's apphost: the stub, which exports the GPU
# hints and stays the same between releases, and OniMoonoHost.dll beside it (ARCHITECTURE §2);
# built with MSVC on the Windows side (from WSL, or on a Windows runner).
"$root/scripts/build-native-host.sh" "$win/player/OniMoono.exe"
# MOONO_STUB_EXE=EXE: ship EXE as OniMoono.exe instead, the previous release's stub, which
# scripts/stub-reuse.py found and verified (build.yml does for a release; locally, run it with gh
# signed in). The new one is still built above, so a toolset that cannot build it still fails.
if [ -n "${MOONO_STUB_EXE:-}" ]; then
    [ -f "$MOONO_STUB_EXE" ] || { echo "MOONO_STUB_EXE: no file $MOONO_STUB_EXE" >&2; exit 1; }
    echo "OniMoono.exe: $(sha256sum "$MOONO_STUB_EXE" | cut -c1-64) ($MOONO_STUB_EXE) in place of the new build's $(sha256sum "$win/player/OniMoono.exe" | cut -c1-64)"
    cp "$MOONO_STUB_EXE" "$win/player/OniMoono.exe"
fi
check=$($py -I "$root/scripts/check-windows-host.py" --no-test-hooks "$win/player/OniMoono.exe") || { echo "$check"; exit 1; }
# The native libraries (GLFW, FreeType, SDL and the others), built from source with the static C
# runtime (#126).
"$root/scripts/build-native-libs.sh" "$win/player"
# The launcher's screen-reader support (AccessKit), built from source with the static C runtime.
"$root/scripts/build-accesskit.sh" windows "$win/player"
$py -I "$root/scripts/check-windows-natives.py" "$win/player"
for po in zh ko ru de pt ja fr es; do [ -f "$win/player/translations/$po.po" ] || { echo "$win/player/translations/$po.po missing"; exit 1; }; done
$py -I "$root/scripts/check-release-clean.py" "$win"
manifest "$win" "$out/oni-moono-$version-windows-x64.SHA256SUMS"
zip_folder "$out/windows" "$out/oni-moono-$version-windows-x64.zip"
fi

# Linux: OniMoono (ours) with the Restarter script, and the launcher.
if [[ " $platforms " == *" linux "* ]]; then
build "$root/src/OniMoono.Host" linux-x64
lin="$out/linux/oni-moono"
stage "$lin" setup.sh
# The launcher to double-click (docs/INSTALL-MODES.md, Linux launcher), and the icon of
# setup's menu entry.
cp "$root/oni-moono.desktop" "$lin/"
cp -r "$root/out/bin/OniMoono.Host/release_linux-x64/." "$lin/player/"
cp "$root/src/OniMoono.Desktop/Moo.png" "$lin/player/"
rm -f "$lin/player/"FacadeGen*
# OniMoono: our executable (the native crash records and the crash window, ARCHITECTURE §2) in
# place of the SDK's apphost; built in the Steam Runtime's SDK container (Docker), its ELF file
# checked (glibc 2.31 at most, its exports).
"$root/scripts/build-native-host-linux.sh" "$lin/player/OniMoono"
# The launcher's screen-reader support (AccessKit), built in the same container (glibc 2.31).
"$root/scripts/build-accesskit.sh" linux "$lin/player"
chmod +x "$lin/setup.sh" "$lin/oni-moono.desktop" "$lin/player/OniMoono" "$lin/player/Restarter"
# The Moono Tweaks screen's translations (translations/*.po from the build).
for po in zh ko ru de pt ja fr es; do [ -f "$lin/player/translations/$po.po" ] || { echo "$lin/player/translations/$po.po missing"; exit 1; }; done
$py -I "$root/scripts/check-release-clean.py" "$lin"
manifest "$lin" "$out/oni-moono-$version-linux-x64.SHA256SUMS"
zip_folder "$out/linux" "$out/oni-moono-$version-linux-x64.zip" unix
$py -I "$root/scripts/check-linux-archive.py" "$out/oni-moono-$version-linux-x64.zip"
fi
# macOS on Apple Silicon (docs/INSTALL-MODES.md, macOS): OniMoono is our own executable (the
# native crash records and the crash window, host_linux.c's macOS branches and crash_mac.c),
# built with clang, ad-hoc signed by the linker; so the archive is built on a Mac
# (build.yml's macOS job, .github/workflows/macos-package.yml). The zip is written by Python
# (zip_folder): no AppleDouble ._ files or extended attributes, executable bits kept.
if [[ " $platforms " == *" macos "* ]]; then
build "$root/src/OniMoono.Host" osx-arm64
mac="$out/macos/oni-moono"
stage "$mac" setup.sh
cp -r "$root/out/bin/OniMoono.Host/release_osx-arm64/." "$mac/player/"
rm -f "$mac/player/"FacadeGen*
"$root/scripts/build-native-host-mac.sh" "$mac/player/OniMoono"
"$root/scripts/build-accesskit.sh" macos "$mac/player"
chmod +x "$mac/setup.sh" "$mac/player/OniMoono" "$mac/player/Restarter" "$mac/player/OniMoono.app/Contents/MacOS/"*
for po in zh ko ru de pt ja fr es; do [ -f "$mac/player/translations/$po.po" ] || { echo "$mac/player/translations/$po.po missing"; exit 1; }; done
$py -I "$root/scripts/check-release-clean.py" "$mac"
manifest "$mac" "$out/oni-moono-$version-osx-arm64.SHA256SUMS"
zip_folder "$out/macos" "$out/oni-moono-$version-osx-arm64.zip" unix
$py -I "$root/scripts/check-macos-archive.py" "$out/oni-moono-$version-osx-arm64.zip"
fi
ls -la "$out"/oni-moono-*
