#!/usr/bin/env bash
# Builds the offline Steam test double (see gen.py) into out/steamstub/libsteam_api.so, or on a Mac
# libsteam_api.dylib (universal, arm64 and x86_64, with the Xcode command-line tools' clang). gen.py's options name the
# folder: --dlc out/steamstub-dlc/, --dlc-except APP_ID out/steamstub-dlc-except-APP_ID/, and
# --ugc (with ugc.s, against libc; Linux only) adds -ugc.
#   tools/SteamStub/build.sh [--dlc | --dlc-except APP_ID] [--ugc]
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
out="$root/out/steamstub"; ugc=0; args=("$@")
while [ $# -gt 0 ]; do
    case "$1" in
        --dlc) out+="-dlc" ;;
        --dlc-except) out+="-dlc-except-${2:?an app id}"; shift ;;
        --ugc) ugc=1 ;;
        *) echo "usage: $0 [--dlc | --dlc-except APP_ID] [--ugc]" >&2; exit 2 ;;
    esac
    shift
done
[ $ugc = 1 ] && out+="-ugc"
mkdir -p "$out"
if [ "$(uname -s)" = Darwin ]; then
    [ $ugc = 0 ] || { echo "$0: --ugc is Linux only" >&2; exit 2; }
    methods="$root/src/ThirdParty/Steamworks.NET/Runtime/autogen/NativeMethods.cs"
    python3 -I "$root/tools/SteamStub/gen.py" "$methods" "$out/steam_api_stub.s" ${args[@]+"${args[@]}"} --macos
    python3 -I "$root/tools/SteamStub/gen.py" "$methods" "$out/steam_api_stub_x86_64.s" ${args[@]+"${args[@]}"} --macos-x86_64
    clang -arch arm64 -dynamiclib -install_name @rpath/libsteam_api.dylib -o "$out/libsteam_api.arm64.dylib" "$out/steam_api_stub.s"
    clang -arch x86_64 -dynamiclib -install_name @rpath/libsteam_api.dylib -o "$out/libsteam_api.x86_64.dylib" "$out/steam_api_stub_x86_64.s"
    lipo -create -output "$out/libsteam_api.dylib" "$out/libsteam_api.arm64.dylib" "$out/libsteam_api.x86_64.dylib"
    echo "$out/libsteam_api.dylib"
    exit 0
fi
python3 -I "$root/tools/SteamStub/gen.py" "$root/src/ThirdParty/Steamworks.NET/Runtime/autogen/NativeMethods.cs" "$out/steam_api_stub.s" ${args[@]+"${args[@]}"}
as --64 -o "$out/steam_api_stub.o" "$out/steam_api_stub.s"
if [ $ugc = 1 ]; then
    as --64 -o "$out/ugc.o" "$root/tools/SteamStub/ugc.s"
    ld -shared -soname libsteam_api.so -o "$out/libsteam_api.so" "$out/steam_api_stub.o" "$out/ugc.o" /lib/x86_64-linux-gnu/libc.so.6
else
    ld -shared -soname libsteam_api.so -o "$out/libsteam_api.so" "$out/steam_api_stub.o"
fi
echo "$out/libsteam_api.so"
