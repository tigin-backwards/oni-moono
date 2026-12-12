#!/usr/bin/env bash
# Builds the Windows player's executable, src/OniMoono.NativeHost (ARCHITECTURE §2), from WSL or
# from Git Bash on Windows (a GitHub Actions Windows runner): stages its sources, the icon and the
# .NET SDK's nethost in %TEMP% and runs its build.cmd there with the Visual Studio C++ build tools
# (VCVARS64, or what vswhere finds), then copies the exe (the stub, stub.c) to DEST, over the SDK's
# apphost, and the native host it loads (OniMoonoHost.dll) and OniMoonoWer.dll beside it. The
# stub's hash is checked against src/OniMoono.NativeHost/stub.lock (scripts/stub-lock.py).
#   scripts/build-native-host.sh DEST/OniMoono.exe
# MOONO_TEST_HOOKS=0 (scripts/release.sh): a release build, without the test hooks (build.cmd).
# MOONO_MSVC_PIN=1 (GitHub Actions' Windows jobs): build with the MSVC toolset stub.lock pins
# ("msvc VERSION"), and fail when Visual Studio lacks it (build.cmd); otherwise the newest one.
set -euo pipefail
source "$(dirname "$0")/env.sh"
py=python3; python3 -c "" 2>/dev/null || py=python
export MOONO_MSVC=""
if [ "${MOONO_MSVC_PIN:-0}" = 1 ]; then
    MOONO_MSVC="$($py -I "$root/scripts/stub-lock.py" --msvc)"
    [ -n "$MOONO_MSVC" ] || { echo "build-native-host: MOONO_MSVC_PIN=1, but stub.lock pins no MSVC toolset" >&2; exit 1; }
fi
dest="$1"
case "$(uname -s)" in MINGW*|MSYS*) native=1 ;; *) native= ;; esac
[ -n "$native" ] || command -v cmd.exe >/dev/null || { echo "build-native-host: needs Windows (WSL's cmd.exe, or Git Bash) and its Visual Studio C++ build tools" >&2; exit 3; }
# nethost from the SDK's Microsoft.NETCore.App.Host.win-x64 pack (restored by any win-x64 build).
version="$(dotnet msbuild "$root/src/OniMoono.Restarter" -getProperty:BundledNETCoreAppPackageVersion)"
pack=""
dotnet_root="${DOTNET_ROOT:-$HOME/.dotnet}"; nuget="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
[ -z "$native" ] || { dotnet_root="$(cygpath -u "$dotnet_root")"; nuget="$(cygpath -u "$nuget")"; }
for dir in "$nuget/microsoft.netcore.app.host.win-x64/$version" \
           "$dotnet_root/packs/Microsoft.NETCore.App.Host.win-x64/$version"; do
    [ -f "$dir/runtimes/win-x64/native/libnethost.lib" ] && { pack="$dir/runtimes/win-x64/native"; break; }
done
[ -n "$pack" ] || { echo "build-native-host: no Microsoft.NETCore.App.Host.win-x64 $version pack (build the host for win-x64 first)" >&2; exit 1; }
if [ -n "$native" ]; then
    stage="$(cygpath -u "$TEMP")/oni-moono-nativehost-$$"
else
    win_temp="$(cd /mnt/c && cmd.exe /c 'echo %TEMP%' 2>/dev/null | tr -d '\r')"
    stage="$(wslpath "$win_temp")/oni-moono-nativehost-$$"
fi
rm -rf "$stage"; mkdir -p "$stage"
trap 'rm -rf "$stage"' EXIT
cp "$root/src/OniMoono.NativeHost/"{stub.c,stub.rc,build-stub.cmd,host.c,sandbox_blocks.c,sandbox_blocks.h,crash.c,crash.h,crash_wer.h,wer_helper.c,crash_common.c,crash_common.h,crash_window.c,crash_window.h,crash_upload.c,crash_upload.h,crash_dialog.cpp,crash_dialog.h,dxbc_check.cpp,build-camera.cmd,async-camera.cpp,async-camera.hlsl,async_camera_metrics.h,async_camera_law.h,async_camera_input.h,host.rc,OniMoono.exe.manifest,crash_dialog.manifest,build.cmd} \
   "$root/src/ThirdParty/DirectX-Headers/D3D12TokenizedProgramFormat.hpp" \
   "$root/src/OniMoono.NativeHost/fonts/"*.ttf "$root/src/OniMoono.NativeHost/crash-moo.png" "$root/src/OniMoono.Host/Moo.ico" \
   "$pack/"{nethost.h,hostfxr.h,libnethost.lib} "$stage/"
# The check of the player's COM and DLL declarations against the SDK headers (scripts/com-check.sh),
# which build.cmd compiles first: a difference fails the build.
"$root/scripts/com-check.sh" --emit "$stage/com_check.cpp"
cp "$root/src/OniMoono.NativeHost/com_check.cmd" "$stage/"
# (MSYS2_ARG_CONV_EXCL: Git Bash passes /c to cmd.exe as it is.)
export MOONO_TEST_HOOKS="${MOONO_TEST_HOOKS:-}"
(cd "$stage" && WSLENV="${WSLENV:+$WSLENV:}MOONO_TEST_HOOKS:MOONO_MSVC" MSYS2_ARG_CONV_EXCL='*' cmd.exe /c build.cmd 2>&1 | tr -d '\r') || true
[ -f "$stage/OniMoono.exe" ] && [ -f "$stage/OniMoonoHost.dll" ] && [ -f "$stage/OniMoonoWer.dll" ] && [ -f "$stage/OniMoonoAsyncCamera.dll" ] || { echo "build-native-host: the build failed" >&2; exit 1; }
# The stub against its record: the same sources and compiler must give the same bytes.
# (A release build in Actions puts the line in the job's summary: the hash to record for its MSVC.)
# Its key: MSVC's version and a hash of the Windows SDK files it links (build.cmd's libs.txt: the
# static UCRT, kernel32.lib, user32.lib, rc.exe), which change with SDK servicing updates under
# the same version number: "14.44.35207+sdk.0123456789ab".
sdk_hashes=""
while IFS= read -r lib; do
    lib="${lib%$'\r'}"; lib="${lib% }"
    [ -n "$lib" ] || continue
    if [ -n "$native" ]; then path="$(cygpath -u "$lib")"; else path="$(wslpath -u "$lib")"; fi
    [ -f "$path" ] || { echo "build-native-host: $lib (build.cmd's libs.txt) is missing" >&2; exit 1; }
    h="$(sha256sum "$path" | cut -c1-64)"
    echo "build-native-host: stub input $h $lib" >&2
    sdk_hashes+="$h $(basename "$path")"$'\n'
done < "$stage/libs.txt"
toolset="$(tr -d '\r ' < "$stage/toolset.txt")+sdk.$(printf '%s' "$sdk_hashes" | sha256sum | cut -c1-12)"
lock=$($py -I "$root/scripts/stub-lock.py" --built "$stage/OniMoono.exe" --toolset "$toolset") || { echo "$lock" >&2; exit 1; }
echo "$lock" >&2
[ -z "${GITHUB_STEP_SUMMARY:-}" ] || echo "$lock" >> "$GITHUB_STEP_SUMMARY"
cp "$stage/OniMoono.exe" "$dest"
# The native host the stub loads, from the same folder.
cp "$stage/OniMoonoHost.dll" "$(dirname "$dest")/"
# Windows Error Reporting's helper (wer_helper.c) beside it: the game registers it from there.
cp "$stage/OniMoonoWer.dll" "$(dirname "$dest")/"
cp "$stage/OniMoonoAsyncCamera.dll" "$(dirname "$dest")/"
