#!/bin/sh
# Builds the Linux player's native libraries in the current folder, which holds the unpacked
# sources (sources.sh) as scripts/build-native-libs-linux.sh puts them, inside the Steam Runtime's
# sniper SDK container. The stripped libraries go to out/, under the names the player asks for.
# Systems' own libraries (X11, Wayland, audio) are looked up when they are used, not linked.
set -eu
jobs="${JOBS:-$(nproc)}"
here="$(pwd)"
# (SOURCE_DATE_EPOCH: the date in SPIRV-Tools' version text, so the same sources give the same files.)
export SOURCE_DATE_EPOCH=0 CFLAGS="-ffile-prefix-map=$here=." CXXFLAGS="-ffile-prefix-map=$here=." LDFLAGS="-Wl,--build-id=sha1"
mkdir -p out prefix
# shellcheck disable=SC2016  # $ORIGIN is the loader's
configure() { src=$1; build=$2; shift 2; cmake -G Ninja -S "$src" -B "$build" -DCMAKE_BUILD_TYPE=Release -DCMAKE_POSITION_INDEPENDENT_CODE=ON -DCMAKE_INSTALL_PREFIX="$here/prefix" -DCMAKE_INSTALL_LIBDIR=lib -DCMAKE_BUILD_WITH_INSTALL_RPATH=ON '-DCMAKE_INSTALL_RPATH=$ORIGIN' -DCMAKE_PREFIX_PATH="$here/prefix" "$@" > "$build.log" 2>&1 || { tail -40 "$build.log"; exit 1; }; }
make_() { build=$1; shift; ninja -C "$build" -j "$jobs" "$@" > "$build.log" 2>&1 || { tail -40 "$build.log"; exit 1; }; }

# stb and VMA: a file each.
cc "$CFLAGS" -O3 -DNDEBUG -fPIC -shared -Istb stb.c -o out/libstb.so -Wl,-soname,libstb.so -lm
c++ "$CXXFLAGS" -std=c++17 -O3 -DNDEBUG -fPIC -shared -fvisibility=hidden -fvisibility-inlines-hidden -w -Ivma/include -Ivulkan-headers/include vma.cpp -o out/libvma.so -Wl,-soname,libvma.so -pthread

# GLFW, for X11 and Wayland.
configure glfw b-glfw -DBUILD_SHARED_LIBS=ON -DGLFW_BUILD_X11=ON -DGLFW_BUILD_WAYLAND=ON -DGLFW_BUILD_EXAMPLES=OFF -DGLFW_BUILD_TESTS=OFF -DGLFW_BUILD_DOCS=OFF -DGLFW_INSTALL=OFF
make_ b-glfw
cp -L b-glfw/src/libglfw.so out/libglfw.so

# FreeType, with zlib and libpng inside it (their symbols hidden).
configure zlib b-zlib -DZLIB_BUILD_SHARED=OFF -DZLIB_BUILD_STATIC=ON -DZLIB_BUILD_TESTING=OFF
make_ b-zlib install
configure libpng b-png -DPNG_SHARED=OFF -DPNG_STATIC=ON -DPNG_TESTS=OFF -DPNG_TOOLS=OFF
make_ b-png install
configure freetype2 b-ft -DBUILD_SHARED_LIBS=ON -DFT_REQUIRE_ZLIB=TRUE -DFT_REQUIRE_PNG=TRUE -DFT_DISABLE_HARFBUZZ=TRUE -DFT_DISABLE_BZIP2=TRUE -DFT_DISABLE_BROTLI=TRUE \
    -DCMAKE_FIND_LIBRARY_SUFFIXES=.a -DCMAKE_SHARED_LINKER_FLAGS="-Wl,--exclude-libs,ALL"
make_ b-ft
cp -L b-ft/libfreetype.so out/libfreetype.so

# shaderc (glslang and SPIRV-Tools inside) and SPIRV-Tools' C API on its own, as build.cmd.
configure shaderc b-shaderc -DSHADERC_SKIP_TESTS=ON -DSHADERC_SKIP_EXAMPLES=ON -DSHADERC_SKIP_EXECUTABLES=ON -DSHADERC_SKIP_COPYRIGHT_CHECK=ON -DSHADERC_ENABLE_WERROR_COMPILE=OFF \
    -DSPIRV_SKIP_TESTS=ON -DSPIRV_SKIP_EXECUTABLES=ON -DSPIRV_WERROR=OFF -DENABLE_GLSLANG_BINARIES=OFF -DGLSLANG_TESTS=OFF
make_ b-shaderc shaderc_shared SPIRV-Tools-shared
cp -L b-shaderc/libshaderc/libshaderc_shared.so out/libshaderc_shared.so
cp -L b-shaderc/third_party/spirv-tools/source/libSPIRV-Tools-shared.so out/libSPIRV-Tools-shared.so

# The launcher's SDL 3 and SDL3_ttf (FreeType and HarfBuzz inside), as sdl.cmd. Off: what BRUTAL's
# SDL lacks (it was built without those development packages); tools/NativeLibCompare compares
# the libraries and D-Bus services each file names.
configure sdl b-sdl -DSDL_SHARED=ON -DSDL_STATIC=OFF -DSDL_TEST_LIBRARY=OFF -DSDL_TESTS=OFF -DSDL_EXAMPLES=OFF -DSDL_JACK=OFF -DSDL_KMSDRM=OFF -DSDL_LIBUDEV=OFF -DSDL_WAYLAND_LIBDECOR=OFF -DSDL_X11_XSCRNSAVER=OFF -DSDL_IBUS=OFF -DSDL_HIDAPI_LIBUSB=OFF
make_ b-sdl install
configure sdl-ttf b-ttf -DBUILD_SHARED_LIBS=ON -DSDLTTF_VENDORED=ON -DSDLTTF_HARFBUZZ=ON -DSDLTTF_PLUTOSVG=OFF -DSDLTTF_SAMPLES=OFF -DSDLTTF_INSTALL=OFF -DCMAKE_POLICY_VERSION_MINIMUM=3.5
make_ b-ttf
cp -L b-sdl/libSDL3.so.0 out/libSDL3.so.0
cp -L b-ttf/libSDL3_ttf.so.0 out/libSDL3_ttf.so.0
strip --strip-unneeded out/*
