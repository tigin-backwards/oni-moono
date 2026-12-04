#!/usr/bin/env bash
# check-steam.sh [GAME_DIR...]: the Steamworks version gate (docs/SANDBOX.md, "Steam";
# docs/GAME-UPDATES.md). Each frozen game build's Steamworks.NET bindings and Valve's library
# (steam_api64.dll, libsteam_api.so, libsteam_api.dylib) against its system's record the
# sandbox's Steam stand-ins and table were made for (OniMoono --check-steam;
# src/OniMoono.Host/Sandbox/Steam/SteamRecord.cs), and, with the Steamworks.NET checkout at hand
# (cache/steamworks.net), the generated stand-ins against tools/SteamBroker/gen.py's output.
# Exit 1 on any difference.
# Without GAME_DIRs, every oni-win-*, oni-linux-* and oni-mac-* build in $ONI_TWEAK_BUILDS
# (default /mnt/e/oni-builds) that holds its Steam library.
set -euo pipefail
source "$(dirname "$0")/env.sh"
host="$root/out/bin/OniMoono.Host/${ONI_CONFIG:-debug}/OniMoono"
[ -x "$host" ] || { echo "check-steam: no $host (dotnet build first)"; exit 1; }
dirs=("$@")
if [ ${#dirs[@]} -eq 0 ]; then
    builds="${ONI_TWEAK_BUILDS:-/mnt/e/oni-builds}"
    for d in "$builds"/oni-win-*; do
        [ -f "$d/OxygenNotIncluded_Data/Plugins/x86_64/steam_api64.dll" ] && dirs+=("$d")
    done
    for d in "$builds"/oni-linux-*; do
        compgen -G "$d/OxygenNotIncluded_Data/Plugins/*/libsteam_api.so" > /dev/null && dirs+=("$d")
    done
    for d in "$builds"/oni-mac-*; do
        [ -f "$d/OxygenNotIncluded.app/Contents/PlugIns/steam_api.bundle/Contents/MacOS/libsteam_api.dylib" ] \
            && [ -f "$d/OxygenNotIncluded.app/Contents/Resources/Data/Managed/com.rlabrecque.steamworks.net.dll" ] && dirs+=("$d")
    done
fi
failed=()
if [ ${#dirs[@]} -eq 0 ]; then
    echo "check-steam: no frozen game builds in ${ONI_TWEAK_BUILDS:-/mnt/e/oni-builds} (set ONI_TWEAK_BUILDS); the records unchecked"
fi
for d in "${dirs[@]}"; do
    "$host" --game "$d" --check-steam check || failed+=("$(basename "$d")")
done
if python3 -I "$root/tools/SteamBroker/gen.py" --check 2>&1 | grep -q 'no cache/steamworks.net'; then
    echo "check-steam: no cache/steamworks.net; the generated stand-in unchecked"
elif ! python3 -I "$root/tools/SteamBroker/gen.py" --check; then
    failed+=(gen.py)
fi
[ ${#failed[@]} -eq 0 ] || { echo "check-steam failed: ${failed[*]}"; exit 1; }
echo "check-steam: ${#dirs[@]} builds match their system's record"
