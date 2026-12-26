#!/usr/bin/env bash
# scripts/c-header-check.sh for Windows, from WSL: tools/CHeaderCheckGen runs on Windows, where C's
# long is 32 bits, on a Windows player's assemblies, and MSVC compiles what it writes with the
# pinned headers and Windows' own (nothing is run). Any difference fails the compile.
# Not in check.sh: it needs .NET 10 and the Visual Studio C++ build tools on Windows.
#   scripts/c-header-check-windows.sh [PLAYER_DIR]   (default: out/win/host, scripts/build-windows.sh)
set -euo pipefail
source "$(dirname "$0")/env.sh"
player="$(realpath "${1:-$root/out/win/host}")"
[ -f "$player/OniMoono.Desktop.dll" ] || { echo "c-header-check-windows: no Windows player in $player" >&2; exit 1; }
source "$root/tools/CHeaderCheckGen/headers.sh"
dotnet build "$root/tools/CHeaderCheckGen" -c Release -v q --nologo > /dev/null
stage="$(wslpath "$(cd /mnt/c && win_echo TEMP)")/moono-header-check-$$"
mkdir "$stage"
trap 'rm -rf "$stage"' EXIT
unpack_headers "$stage"
cp -r "$root/out/bin/CHeaderCheckGen/release" "$stage/gen"
cp "$root/tools/CHeaderCheckGen/check.cmd" "$stage/"
printf '%s\n' "${header_paths[@]}" | sed 's/^-isystem$/\/I/' | paste -sd' ' > "$stage/include.rsp"
cd "$stage"
if ! log=$(cmd.exe /c check.cmd "$(wslpath -w "$player")" 2>&1 | tr -d '\r'); then
    grep -E 'error' <<< "$log" | head -40 || head -40 <<< "$log"
    echo "c-header-check-windows: our bindings differ from the official headers" >&2
    exit 1
fi
tail -n 2 <<< "$log"
