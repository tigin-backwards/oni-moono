#!/usr/bin/env bash
# Builds the stand-ins for libstb, libshaderc_shared and libvma that write each call down
# (tools/LibraryCallTrace/trace.cpp) into DIR, for scripts/bindings-baseline.py. Linux; the
# compiler is the Steam Runtime container's, as for scripts/build-native-host-linux.sh, or $CXX.
#   scripts/build-library-call-trace.sh DIR
set -euo pipefail
source "$(dirname "$0")/env.sh"
dest="$1"
image="$(sed -n 's/^image="\(.*\)"$/\1/p' "$root/scripts/build-native-host-linux.sh")"
source "$root/tools/CHeaderCheckGen/headers.sh"
stage="$(mktemp -d)"
trap 'rm -rf "$stage"' EXIT
unpack_headers "$stage"
cp "$root/tools/LibraryCallTrace/trace.cpp" "$stage/"
if [ -n "${CXX:-}" ]; then compile=("$CXX")
else compile=(docker run --rm --network none --user "$(id -u):$(id -g)" -v "$stage:/build" -w /build "$image" g++); fi
for library in STB:stb SHADERC:shaderc_shared VMA:vma; do
    name="${library#*:}"
    (cd "$stage" && "${compile[@]}" -std=c++17 -O1 -Wall -shared -fPIC -fvisibility=hidden -static-libstdc++ "${header_paths[@]}" "-D${library%%:*}" "-DLIBRARY=\"$name\"" \
        -o "lib$name.so" trace.cpp -ldl -pthread)
done
mkdir -p "$dest"
cp "$stage/"lib*.so "$dest/"
