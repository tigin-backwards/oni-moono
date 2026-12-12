#!/bin/sh
# Builds OniMoono, the Linux player's executable (host_linux.c, crash_linux.c, crash_common.c,
# crash_report.c, crash_window.c, crash_upload.c, crash_window_linux.c, crash_a11y_linux.c), in the current folder,
# which holds the sources, the crash window's fonts (fonts/*.ttf, copied flat), its picture
# (crash-moo.png) and Moo.ico (scripts/build-native-host-linux.sh stages them). C only: no C++ runtime to ship.
#   build-linux.sh
# CC: the C compiler (cc). SDL_CHECK=1: sdl_min.h checked against SDL's own headers too, and
# crash_upload.c's libcurl values against curl.h (the Steam Runtime SDK has them).
# MOONO_TEST_HOOKS=0 (scripts/release.sh): a release build, without the test hooks
# (MOONO_NO_TEST_HOOKS: moono_crash_test and the camera's test source, not exported, and the
# ONI_TEST_ switches).
# SC2086: $cc and $flags are word lists on purpose.
# shellcheck disable=SC2086
set -eu
cc="${CC:-cc}"
flags="-std=gnu11 -O2 -g0 -fPIE -fstack-protector-strong -D_FORTIFY_SOURCE=2 -fvisibility=hidden -Wall -Wextra -Werror -Wno-missing-field-initializers -Wno-format-truncation"
exports=exports_linux.list
if [ "${MOONO_TEST_HOOKS:-}" = 0 ]; then
    flags="$flags -DMOONO_NO_TEST_HOOKS"
    grep -v -e moono_crash_test -e moono_camera_input_test_ exports_linux.list > exports_release.list
    exports=exports_release.list
fi
if [ "${SDL_CHECK:-}" = 1 ]; then $cc $flags -fsyntax-only sdl_min_check.c; $cc $flags -fsyntax-only -DCURL_CHECK crash_upload.c; fi
# The async camera's display model and motion metrics (async_camera_test.c): a failure fails the build.
$cc $flags -pie -o async_camera_test async_camera_test.c -lm
./async_camera_test
rm -f async_camera_test
$cc $flags -pie -o OniMoono host_linux.c crash_linux.c crash_common.c crash_report.c crash_window.c crash_upload.c crash_window_linux.c crash_a11y_linux.c sandbox_linux.c async_camera_linux.c fonts_linux.S \
    -Wl,--dynamic-list=$exports -Wl,-z,relro,-z,now,-z,noexecstack -Wl,--build-id=sha1 -Wl,--as-needed \
    -static-libgcc -ldl -lpthread -lm
