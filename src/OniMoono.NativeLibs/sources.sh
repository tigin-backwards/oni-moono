# The sources of the native libraries that scripts/build-native-libs.sh builds for the Windows
# player and scripts/build-native-libs-linux.sh for the Linux player (sourced): each a GitHub
# archive at a pinned commit and its SHA-256. The commits are the ones BRUTAL's 2026.10.3 packages
# name for the libraries they ship (their LICENSES notices) but for VMA's, and Vulkan-Headers the
# release BRUTAL's Vulkan bindings are generated from.
# shellcheck shell=bash disable=SC2034  # read by the script that sources it
# NAME REPOSITORY COMMIT SHA256 (of https://codeload.github.com/REPOSITORY/tar.gz/COMMIT)
native_sources=(
    # Vulkan Memory Allocator 3.4.0, MIT (BRUTAL's notice names an older commit, e722e57; its Linux
    # file is this one's, by its functions, its structs and its calls)
    "vma GPUOpen-LibrariesAndSDKs/VulkanMemoryAllocator 3aa921224c154a0d2c43912bc88e1c42ce1f7607 5935dc47d8659bb681f1b7218f903ec171d10c39509752fd64eb2c9daf601ced"
    # Vulkan-Headers v1.4.335, Apache-2.0 OR MIT (VMA's include of vulkan.h)
    "vulkan-headers KhronosGroup/Vulkan-Headers 2fa203425eb4af9dfc6b03f97ef72b0b5bcb8350 66e0dc7932203def85d94bf65a4fa3a3b29e61366713404f0465cdeb02e6ffd3"
    # shaderc v2026.2-dev, Apache-2.0; its DEPS pin the three below
    "shaderc google/shaderc 422c78aa4809afae803fdda9220c30e8c24daccf ab05dddace80402361cd415c63a73fb5b4d2c58bd43b2fa1c0b531ea1f6d7c7d"
    # glslang, BSD-3-Clause and others (its LICENSE.txt)
    "glslang KhronosGroup/glslang dcf1aaa6fd7dc2081f17aa0a4f1590a76473d961 ad2f6f0c30dd36d893900c10703f2c39be30372c3778183afd27b7d8d6aea708"
    # SPIRV-Tools v2026.2-dev, Apache-2.0
    "spirv-tools KhronosGroup/SPIRV-Tools a52828d672ab1622c308d0a6fc99630b79561609 a357b2fce9907e357c36f1ebf6f4e79ba3f4ad5afe7f22cb2b6e04416f659d0f"
    # SPIRV-Headers, MIT
    "spirv-headers KhronosGroup/SPIRV-Headers 869266ad9e6050197d87cf0a22aab59abf7ad008 1aee8219bc4edfd9533a610ddc7144602ca785b680674af008fd20d922fcb0f4"
)
# The Moono launcher's SDL 3 and SDL3_ttf (sdl.cmd), the versions BRUTAL's 2026.10.3 SDL packages
# ship: theirs import VCRUNTIME140_1.dll (HarfBuzz's C++), which #126 rules out.
sdl_sources=(
    # SDL release-3.4.12, Zlib
    "sdl libsdl-org/SDL f87239e71e42da91ca317a12eefb82cfbf3393eb 363ab3eb2225d700bf0b67bc16349f9949125c747ac50da3ba805c2d3a61b2a0"
    # SDL_ttf release-3.2.2, Zlib
    "sdl-ttf libsdl-org/SDL_ttf a1ce3670aec736ecbf0936c43f2f0cc53aa61e5b 5024f953a5ce207e87ae73e09644ec3e5357d9907952209035b88bdaeac7edeb"
    # FreeType 2.13.2, FTL: SDL_ttf 3.2.2's external/freetype (libsdl-org's VER-2-13-2-SDL)
    "freetype libsdl-org/freetype 9973564cfa63763a3e4ac67c09147899539b1e07 026a05a49d114a1235d2926f4c03a9330e4b1a6efe7c217ec9607904c32907d4"
    # HarfBuzz 8.5.0, MIT: SDL_ttf 3.2.2's external/harfbuzz (libsdl-org's 8.5.0-SDL)
    "harfbuzz libsdl-org/harfbuzz 564bf9818a18709776856533829c0c04950773d6 a448dd6c22d8e1e1cf39438c662251c1f97f810b8780eed4a6d6ada948c99ddc"
)
# The player's window, image and font libraries, the versions BRUTAL's packages ship.
player_sources=(
    # GLFW 3.5.1, zlib: RocketWerkz's fork (branch rocketwerkz), whose macOS full screen we use
    "glfw RocketWerkz/glfw d02a9def75dc5e03411d7f7fc5e0fbad506d2938 db3aff89cd743d6c7ea68f62f6e6845f711f6c183d9649243ac43de7a1763caf"
    # stb_image 2.30 and stb_image_write 1.16, MIT or public domain
    "stb nothings/stb f58f558c120e9b32c217290b80bad1a0729fbb2c be1a5dad9ac38f42ef8abf00bd7db776101661b77603f832fcc0bae843d82846"
    # FreeType 2.14.3 (VER-2-14-3-55), FTL
    "freetype2 freetype/freetype 7e0e56f84fd53cf38378d33c8fc8f92d12ab9ac6 655264de96587119c8709a8ece079470af352908efc4119d23e25bb2405032a7"
    # libpng 1.8.0.git (v1.6.58-132), PNG Reference Library License 2 (FreeType's color bitmaps)
    "libpng pnggroup/libpng 92c853c34e41570504baa48b8a8169e53b188324 bb981e0fb2c725c4591e147fe43fe7c6a06d6dd9c98bda187d54dff1efd2143f"
    # zlib 1.3.2.1, zlib (libpng's, and FreeType's compressed fonts)
    "zlib madler/zlib e3dc0a85b7032e98380dec011bc8f2c2ee0d8fca 33356dac6140d584347fe46bcf7083bd949dec49ac4b52417ae334ec70e3dbc3"
)
# AccessKit's C bindings, the Moono launcher's screen-reader support (scripts/build-accesskit.sh,
# docs/LAUNCHER.md "Screen readers"), built for each platform with the Rust toolchain below; its
# Cargo.lock pins the crates and their checksums (cargo build --locked).
accesskit_sources=(
    # accesskit-c 0.24.0, MIT OR Apache-2.0
    "accesskit-c AccessKit/accesskit-c ce2ce6f463609c61b96f4b35bb7d85b609c15f1c 412cb3f0ced03f54abb361422d6cfd221785e7c78137ed4d1d1201e4cda51ad4"
)
accesskit_rust=1.94.0
