#!/bin/sh
# Builds OniMoono, the macOS player's executable (host_linux.c, sched_mac.c, crash_mac.c, crash_core_mac.c, crash_common.c,
# crash_report.c, crash_window.c, crash_upload.c, crash_window_linux.c, crash_a11y_mac.c, fonts_mac.c; Info-mac.plist
# linked in), with clang, in the current folder, which holds the sources, the crash window's fonts
# (fonts/*.ttf, copied flat), its picture (crash-moo.png) and Moo.ico
# (scripts/build-native-host-mac.sh stages them).
# arm64 (or x86_64), C only. Ad-hoc signed, as the linker signs arm64 code, with the SDK
# version recorded as 13.1 (below).
# The player's minimum is macOS 15.0 (MOONO_MACOS_MIN: BRUTAL's dylibs are built for it, and .NET
# 10 supports 15 and later; docs/research/macos-metal.md §28). This executable is built for macOS
# 11.0, the first with arm64, and checks the running version itself (host_linux.c,
# macos_too_old), so that an older Mac gets a message instead of dyld's refusal or a crash.
# -Werror=unguarded-availability-new keeps it from calling anything newer than 11.0 unchecked.
# Info-mac.plist goes into its __TEXT,__info_plist section: the bundle identifier and the game
# category that Launch Services and Game Mode read (docs/research/macos-metal.md §16.10).
#   build-mac.sh
# CC: the C compiler (clang). ARCH: arm64 (default) or x86_64. SDL_CHECK=1: sdl_min.h checked
# against SDL's own headers too (SDL_INCLUDE: their folder). MOONO_TEST_HOOKS=0
# (scripts/release.sh): a release build, without the test hooks (MOONO_NO_TEST_HOOKS:
# moono_crash_test, not exported, and the ONI_MOONO_TEST_ switches).
# SC2086: $cc and $flags are word lists on purpose.
# shellcheck disable=SC2086
set -eu
cc="${CC:-clang}"
arch="${ARCH:-arm64}"
min="15.0"
flags="-std=gnu11 -O2 -g0 -arch $arch -mmacosx-version-min=11.0 -DMOONO_MACOS_MIN=$min -Werror=unguarded-availability-new -fstack-protector-strong -D_FORTIFY_SOURCE=2 -fvisibility=hidden -Wall -Wextra -Werror -Wno-missing-field-initializers -Wno-format-truncation -Wno-deprecated-declarations"
exports=exports_mac.list
if [ "${MOONO_TEST_HOOKS:-}" = 0 ]; then
    flags="$flags -DMOONO_NO_TEST_HOOKS"
    grep -v _moono_crash_test exports_mac.list > exports_release.list
    exports=exports_release.list
fi
if [ "${SDL_CHECK:-}" = 1 ]; then $cc $flags -I"${SDL_INCLUDE:?}" -fsyntax-only sdl_min_check.c; fi
$cc $flags -o OniMoono host_linux.c crash_mac.c crash_common.c crash_report.c crash_core_mac.c crash_window.c crash_upload.c crash_window_linux.c crash_a11y_mac.c fonts_mac.c sched_mac.c \
    -Wl,-exported_symbols_list,$exports -Wl,-sectcreate,__TEXT,__info_plist,Info-mac.plist -framework CoreFoundation -framework Security -lobjc -lm
# The SDK version recorded in the executable is Klei's player's (UnityPlayer.dylib: 13.1), not
# the one it was built with: AppKit gives a program linked against an older SDK the window style
# from before macOS 26, as it gives the original (a 28-point title bar, not 32; macos-metal.md
# §19.9). UIDesignRequiresCompatibility in the Info.plist did not change it, bundled or not.
# Re-signed ad hoc, as the linker signed it.
vtool -set-build-version macos 11.0 13.1 -replace -output OniMoono.sdk OniMoono
mv OniMoono.sdk OniMoono
codesign -f -s - OniMoono
