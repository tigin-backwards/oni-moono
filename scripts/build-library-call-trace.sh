#!/usr/bin/env bash
# Builds the stand-ins for libstb, libshaderc_shared, libvma and libglfw that write each call down
# (tools/LibraryCallTrace/trace.cpp), and its Vulkan layer, into DIR, for
# scripts/bindings-baseline.py. Linux; the compiler is the Steam Runtime container's, as for scripts/build-native-host-linux.sh, or $CXX.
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
for library in STB:stb SHADERC:shaderc_shared VMA:vma GLFW:glfw VULKAN_DATA:vulkan-data; do
    name="${library#*:}"
    (cd "$stage" && "${compile[@]}" -std=c++17 -O1 -Wall -shared -fPIC -fvisibility=hidden -static-libstdc++ "${header_paths[@]}" "-D${library%%:*}" "-DLIBRARY=\"$name\"" \
        -o "lib$name.so" trace.cpp -ldl -pthread)
done
mkdir -p "$dest"
cp "$stage/"lib*.so "$dest/"
cat > "$dest/vulkan-data.json" << 'JSON'
{"file_format_version": "1.2.0", "layer": {"name": "VK_LAYER_ONIMOONO_vulkan_data", "type": "INSTANCE",
 "library_path": "./libvulkan-data.so", "api_version": "1.3.0", "implementation_version": "1",
 "description": "Writes down shader modules and pushed descriptors"}}
JSON
