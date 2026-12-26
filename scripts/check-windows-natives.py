#!/usr/bin/env python3
"""Checks the Windows player folder's native libraries from their PE files alone, so it runs
anywhere: no DLL or EXE imports MSVCP140.dll (or its _1, _2, _atomic_wait and _codecvt_ids
parts) or VCRUNTIME140_1.dll, whose versions vary with the Visual C++ Redistributable a
machine has (#126: vma.dll's std::mutex faulted under an MSVCP140.dll older than 14.40); vma.dll,
shaderc_shared.dll, SPIRV-Tools-shared.dll, glfw3.dll, stb.dll and freetype.dll
(scripts/build-native-libs.sh) export exactly their C API (src/OniMoono.NativeLibs/*.exports), and
the launcher's SDL is there; OniMoonoWer.dll, Windows Error Reporting's
helper (src/OniMoono.NativeHost/wer_helper.c), is there with its three callbacks, importing
KERNEL32.dll alone; OniMoonoAsyncCamera.dll, the async camera's display thread
(src/OniMoono.NativeHost/async-camera.cpp), is there with its twenty-two exports (two more, the raw input test source's, with the test hooks).

    scripts/check-windows-natives.py out/win/host

Exits 1 on a failed check. Managed assemblies (PE32 or no x64 code) are skipped.
"""

import importlib.util
import os
import sys

root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
spec = importlib.util.spec_from_file_location("check_windows_host", os.path.join(root, "scripts", "check-windows-host.py"))
host = importlib.util.module_from_spec(spec)
spec.loader.exec_module(host)

FORBIDDEN = ("msvcp140", "vcruntime140_1.dll")
GONE = ("png18.dll", "zlib.dll")  # inside freetype.dll
EXPORTS = ("vma.dll", "shaderc_shared.dll", "SPIRV-Tools-shared.dll", "glfw3.dll", "stb.dll", "freetype.dll")
PRESENT = ("SDL3.dll", "SDL3_ttf.dll")
WER_HELPER = "onimoonower.dll"
WER_EXPORTS = {
    "OutOfProcessExceptionEventCallback",
    "OutOfProcessExceptionEventSignatureCallback",
    "OutOfProcessExceptionEventDebuggerLaunchCallback",
}


def main():
    if len(sys.argv) != 2:
        print(__doc__.strip(), file=sys.stderr)
        return 2
    folder = sys.argv[1]
    failures = []
    names = sorted(os.listdir(folder))
    lower = {n.lower(): n for n in names}
    for name in names:
        if not name.lower().endswith((".dll", ".exe")):
            continue
        try:
            pe = host.Pe(os.path.join(folder, name))
        except ValueError:
            continue  # a managed assembly (PE32), or not a PE file
        bad = [i for i in pe.imports() if i.startswith(FORBIDDEN)]
        if bad:
            failures.append(f"{name} imports {', '.join(bad)}")
    failures += [f"{n} missing" for n in PRESENT if n.lower() not in lower]
    failures += [f"{lower[n]}: a package's library" for n in GONE if n in lower]
    for name in EXPORTS:
        if name.lower() not in lower:
            failures.append(f"{name} missing")
            continue
        expected_path = os.path.join(root, "src", "OniMoono.NativeLibs", name[: -len(".dll")] + ".exports")
        with open(expected_path) as f:
            expected = {line.strip() for line in f if line.strip()}
        exports = set(host.Pe(os.path.join(folder, lower[name.lower()])).exports())
        if exports != expected:
            missing, extra = sorted(expected - exports), sorted(exports - expected)
            failures.append(f"{name} exports differ: missing {missing or 'none'}, extra {extra or 'none'}")
    camera = "onimoonoasynccamera.dll"
    if camera not in lower:
        failures.append("OniMoonoAsyncCamera.dll missing")
    else:
        expected = {
            "camera_start",
            "camera_warning",
            "camera_create_background",
            "camera_bind_background",
            "camera_release_background",
            "camera_handover",
            "camera_steer",
            "camera_stop",
            "camera_read",
            "camera_grip",
            "camera_drawn_for",
            "camera_stats",
            "camera_motion",
            "camera_input_start",
            "camera_input_layout",
            "camera_input_why",
            "camera_input_attach",
            "camera_input_bindings",
            "camera_input_poll",
            "camera_input_took",
            "camera_input_took_grab",
            "camera_input_taken",
            "camera_input_report",
            "camera_input_registrations",
        }
        # The raw input test source and the test pointer, in builds with the test hooks only.
        test_hooks = {"camera_input_test_play", "camera_input_test_window", "camera_test_pointer"}
        exports = set(host.Pe(os.path.join(folder, lower[camera])).exports()) - test_hooks
        if exports != expected:
            failures.append(f"{lower[camera]} exports differ: {sorted(exports ^ expected)}")
    if WER_HELPER not in lower:
        failures.append("OniMoonoWer.dll missing")
    else:
        pe = host.Pe(os.path.join(folder, lower[WER_HELPER]))
        if set(pe.exports()) != WER_EXPORTS:
            failures.append(f"{lower[WER_HELPER]} exports {sorted(pe.exports())}, not the three callbacks")
        if [i.lower() for i in pe.imports()] != ["kernel32.dll"]:
            failures.append(f"{lower[WER_HELPER]} imports {', '.join(pe.imports())}, not KERNEL32.dll alone")
    for f in failures:
        print(f"check-windows-natives: {f}")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
