# The official headers of the C libraries we bind (sourced, with $root set, by
# scripts/c-header-check.sh and scripts/build-library-call-trace.sh), each pinned and checked. The
# ones src/OniMoono.NativeLibs/sources.sh pins for a library we build are taken from there.
# unpack_headers DIR puts them in DIR, where header_paths are the compiler's options for them.
# shellcheck shell=bash disable=SC2034,SC2154  # read by, and root set by, the script that sources it
# shellcheck source=../../src/OniMoono.NativeLibs/sources.sh
source "$root/src/OniMoono.NativeLibs/sources.sh"
# NAME REPOSITORY COMMIT SHA256 (of https://codeload.github.com/REPOSITORY/tar.gz/COMMIT)
header_archives=(
    # FreeType 2.14.3, the version of BRUTAL's freetype library (FT_Library_Version)
    "freetype freetype/freetype 0a0221a1347e2f1e07c395263540026e9a0aa7c7 11cd478953fc1d382f20a233b8e2aed6c31b47cbf0568c4bdb3334bcc1550698"
)
# PATH REPOSITORY COMMIT FILE SHA256 (of https://raw.githubusercontent.com/REPOSITORY/COMMIT/FILE):
# single files, their repositories being large
header_files=(
    "GL/glcorearb.h KhronosGroup/OpenGL-Registry 6af574a14089ccfee87efe230ebcdd8742859813 api/GL/glcorearb.h 65fae555a8b3b5709099837001e0c14228b3e45651e2d0fa2ad22649833921e1"
    "KHR/khrplatform.h KhronosGroup/EGL-Registry aa39a34729e6d20b0b982e279c351976a5c91075 api/KHR/khrplatform.h 7b1e01aaa7ad8f6fc34b5c7bdf79ebf5189bb09e2c4d2e79fc5d350623d11e83"
    # stb_image 2.30 and stb_image_write 1.16, the commit BRUTAL's stb package names for its library
    "stb_image.h nothings/stb f58f558c120e9b32c217290b80bad1a0729fbb2c stb_image.h 594c2fe35d49488b4382dbfaec8f98366defca819d916ac95becf3e75f4200b3"
    "stb_image_write.h nothings/stb f58f558c120e9b32c217290b80bad1a0729fbb2c stb_image_write.h cbd5f0ad7a9cf4468affb36354a1d2338034f2c12473cf1a8e32053cb6914a05"
    # VMA 3.4.0. BRUTAL's notice names commit e722e57c, but its library reads the fields of
    # VmaVulkanFunctions and VmaAllocationCreateInfo that VMA had after it (BindingVulkanTests).
    "vk_mem_alloc.h GPUOpen-LibrariesAndSDKs/VulkanMemoryAllocator 3aa921224c154a0d2c43912bc88e1c42ce1f7607 include/vk_mem_alloc.h 8487b7995ad3b263eb73bc5b9a77d71aa69b6bef5d58a715c02d2663afd81f1a"
    # GLFW 3.5.1, the release BRUTAL's library is made from. It is RocketWerkz's fork, which adds
    # trackpad and scroll callbacks to glfw3.h and changes nothing that was there.
    "GLFW/glfw3.h glfw/glfw d9d6f0f1f967807ffade6598ea9a631ebaf37a56 include/GLFW/glfw3.h 95ecc16e4875bca18cff863232d5dbb623f3457b05f07efd26fe8bc8a06345b6"
    "GLFW/glfw3native.h glfw/glfw d9d6f0f1f967807ffade6598ea9a631ebaf37a56 include/GLFW/glfw3native.h d301085c2a998345c0f80127d8e67d4394f1c7b12ca9c2cf3b73b7fa15c804ae"
)
header_paths=(-isystem registry -isystem freetype/include -isystem sdl/include -isystem sdl-ttf/include -isystem shaderc/libshaderc/include
    -isystem vulkan-headers/include)

fetch_header() { # fetch_header FILE URL SHA: the file in the cache, checked
    local cache="${ONI_NATIVE_SOURCES:-$HOME/.cache/oni-moono/native-sources}"
    mkdir -p "$cache"
    if ! echo "$3  $cache/$1" | sha256sum -c --status 2> /dev/null; then
        curl -fsSL --retry 3 -o "$cache/$1.part" "$2"
        echo "$3  $cache/$1.part" | sha256sum -c --status || { rm -f "$cache/$1.part"; echo "${0##*/}: $1: checksum mismatch for $2" >&2; exit 1; }
        mv "$cache/$1.part" "$cache/$1"
    fi
    fetched="$cache/$1"
}

unpack_headers() { # unpack_headers DIR
    local entry name repo commit sha path file
    for entry in "${header_archives[@]}" "${sdl_sources[@]}" "${native_sources[@]}"; do
        read -r name repo commit sha <<< "$entry"
        # (sources.sh's FreeType is the launcher's SDL_ttf's, not the player's.)
        case "$name" in sdl | sdl-ttf | vulkan-headers | shaderc) ;; *) [[ " ${header_archives[*]} " == *" $entry "* ]] || continue ;; esac
        fetch_header "$name-$commit.tar.gz" "https://codeload.github.com/$repo/tar.gz/$commit" "$sha"
        mkdir -p "$1/$name"
        tar -xzf "$fetched" -C "$1/$name" --strip-components=1 --wildcards '*/include/*'
    done
    for entry in "${header_files[@]}"; do
        read -r path repo commit file sha <<< "$entry"
        fetch_header "$(basename "$file" .h)-$commit.h" "https://raw.githubusercontent.com/$repo/$commit/$file" "$sha"
        mkdir -p "$1/registry/$(dirname "$path")"
        cp "$fetched" "$1/registry/$path"
    done
    # Every function glfw3.h declares, for tools/LibraryCallTrace.
    grep -oE '^GLFWAPI .*\bglfw[A-Z][A-Za-z0-9]*\(' "$1/registry/GLFW/glfw3.h" | grep -oE 'glfw[A-Z][A-Za-z0-9]*' | sed 's/.*/FUNCTION(&)/' > "$1/registry/glfw-functions.inc"
}
