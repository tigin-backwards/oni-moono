# The official headers scripts/c-header-check.sh compiles against (sourced), each pinned and
# checked as src/OniMoono.NativeLibs/sources.sh's are; SDL and SDL_ttf are the ones pinned there.
# shellcheck shell=bash disable=SC2034  # read by the script that sources it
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
)
