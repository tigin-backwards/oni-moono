#!/bin/sh
# Builds the macOS player's native libraries in the current folder, which holds the unpacked
# sources (sources.sh) as scripts/build-native-libs-unix.sh puts them, with Xcode's clang and the
# CMake named by CMAKE. The stripped, ad hoc signed libraries go to out/, under the names the
# player asks for. They link the system's libraries and frameworks alone.
# ARCH=x86_64 builds them for Intel (verification only, docs/research/macos-metal.md §28).
set -eu
jobs="${JOBS:-$(sysctl -n hw.ncpu)}"
here="$(pwd)"
arch="${ARCH:-arm64}"
# The player's minimum (src/OniMoono.NativeHost/build-mac.sh).
export MACOSX_DEPLOYMENT_TARGET=15.0
# (SOURCE_DATE_EPOCH: the date in SPIRV-Tools' version text, so the same sources give the same files.)
export SOURCE_DATE_EPOCH=0 CFLAGS="-ffile-prefix-map=$here=." CXXFLAGS="-ffile-prefix-map=$here=." OBJCFLAGS="-ffile-prefix-map=$here=."
mkdir -p out prefix
# Not Homebrew's packages: a library of theirs isn't on the player's Mac.
configure() { src=$1; build=$2; shift 2; "$CMAKE" -G "Unix Makefiles" -S "$src" -B "$build" -DCMAKE_BUILD_TYPE=Release -DCMAKE_OSX_ARCHITECTURES="$arch" -DCMAKE_POSITION_INDEPENDENT_CODE=ON -DCMAKE_INSTALL_PREFIX="$here/prefix" -DCMAKE_INSTALL_LIBDIR=lib -DCMAKE_BUILD_WITH_INSTALL_RPATH=ON -DCMAKE_INSTALL_RPATH=@loader_path -DCMAKE_INSTALL_NAME_DIR=@rpath -DCMAKE_PREFIX_PATH="$here/prefix" "-DCMAKE_IGNORE_PREFIX_PATH=/opt/homebrew;/usr/local;/opt/local" "$@" > "$build.log" 2>&1 || { tail -40 "$build.log"; exit 1; }; }
make_() { build=$1; shift; "$CMAKE" --build "$build" -j "$jobs" "$@" > "$build.log" 2>&1 || { grep -A5 'error:' "$build.log" | head -40; tail -10 "$build.log"; exit 1; }; }

# stb and VMA: a file each.
clang -arch "$arch" "$CFLAGS" -O3 -DNDEBUG -dynamiclib -Istb stb.c -o out/libstb.dylib
clang++ -arch "$arch" "$CXXFLAGS" -std=c++17 -O3 -DNDEBUG -dynamiclib -fvisibility=hidden -fvisibility-inlines-hidden -w -Ivma/include -Ivulkan-headers/include vma.cpp -o out/libvma.dylib

configure glfw b-glfw -DBUILD_SHARED_LIBS=ON -DGLFW_BUILD_EXAMPLES=OFF -DGLFW_BUILD_TESTS=OFF -DGLFW_BUILD_DOCS=OFF -DGLFW_INSTALL=OFF
make_ b-glfw
cp -L b-glfw/src/libglfw.3.dylib out/libglfw.dylib

# FreeType, with zlib and libpng inside it (its exports alone, freetype.exports). Not Apple's HVF
# fonts, which it takes when the SDK has them: every SDK is to give the same library.
configure zlib b-zlib -DZLIB_BUILD_SHARED=OFF -DZLIB_BUILD_STATIC=ON -DZLIB_BUILD_TESTING=OFF
make_ b-zlib --target install
configure libpng b-png -DPNG_SHARED=OFF -DPNG_STATIC=ON -DPNG_FRAMEWORK=OFF -DPNG_TESTS=OFF -DPNG_TOOLS=OFF -DZLIB_ROOT="$here/prefix" -DCMAKE_FIND_LIBRARY_SUFFIXES=.a
make_ b-png --target install
sed 's/^/_/' freetype.exports > freetype.list
configure freetype2 b-ft -DBUILD_SHARED_LIBS=ON -DFT_REQUIRE_ZLIB=TRUE -DFT_REQUIRE_PNG=TRUE -DFT_DISABLE_HARFBUZZ=TRUE -DFT_DISABLE_BZIP2=TRUE -DFT_DISABLE_BROTLI=TRUE -DFT_DISABLE_HVF=TRUE \
    -DZLIB_ROOT="$here/prefix" -DCMAKE_FIND_LIBRARY_SUFFIXES=.a -DCMAKE_SHARED_LINKER_FLAGS="-Wl,-exported_symbols_list,$here/freetype.list"
make_ b-ft
cp -L b-ft/libfreetype.6.dylib out/libfreetype.dylib

# shaderc (glslang and SPIRV-Tools inside) and SPIRV-Tools' C API on its own, as build.cmd.
configure shaderc b-shaderc -DSHADERC_SKIP_TESTS=ON -DSHADERC_SKIP_EXAMPLES=ON -DSHADERC_SKIP_EXECUTABLES=ON -DSHADERC_SKIP_COPYRIGHT_CHECK=ON -DSHADERC_ENABLE_WERROR_COMPILE=OFF \
    -DSPIRV_SKIP_TESTS=ON -DSPIRV_SKIP_EXECUTABLES=ON -DSPIRV_WERROR=OFF -DENABLE_GLSLANG_BINARIES=OFF -DGLSLANG_TESTS=OFF
make_ b-shaderc --target shaderc_shared SPIRV-Tools-shared
cp -L b-shaderc/libshaderc/libshaderc_shared.dylib out/libshaderc_shared.dylib
cp -L b-shaderc/third_party/spirv-tools/source/libSPIRV-Tools-shared.dylib out/libSPIRV-Tools-shared.dylib

# The launcher's SDL 3 and SDL3_ttf (FreeType and HarfBuzz inside), as sdl.cmd.
configure sdl b-sdl -DSDL_SHARED=ON -DSDL_STATIC=OFF -DSDL_TEST_LIBRARY=OFF -DSDL_TESTS=OFF -DSDL_EXAMPLES=OFF -DSDL_HIDAPI_LIBUSB=OFF
make_ b-sdl --target install
configure sdl-ttf b-ttf -DBUILD_SHARED_LIBS=ON -DSDLTTF_VENDORED=ON -DSDLTTF_HARFBUZZ=ON -DSDLTTF_PLUTOSVG=OFF -DSDLTTF_SAMPLES=OFF -DSDLTTF_INSTALL=OFF -DCMAKE_POLICY_VERSION_MINIMUM=3.5 \
    "-DCMAKE_SHARED_LINKER_FLAGS=-Wl,-exported_symbol,_TTF_*"
make_ b-ttf
cp -L b-sdl/libSDL3.0.dylib out/libSDL3.0.dylib
cp -L b-ttf/libSDL3_ttf.0.dylib out/libSDL3_ttf.0.dylib

for lib in out/*.dylib; do
    install_name_tool -id "@rpath/$(basename "$lib")" "$lib" 2> /dev/null
    strip -x "$lib" 2> /dev/null
    codesign -f -s - "$lib" 2> /dev/null
    codesign --verify --strict "$lib"
    other=$(otool -L "$lib" | tail -n +2 | awk '{print $1}' | grep -vE '^/usr/lib/|^/System/Library/|^@rpath/libSDL3(_ttf)?\.0\.dylib$' | grep -vF "@rpath/$(basename "$lib")" || true)
    [ -z "$other" ] || { echo "build-mac.sh: $lib links $other" >&2; exit 1; }
done
