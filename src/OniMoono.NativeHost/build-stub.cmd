@echo off
rem Builds OniMoono.exe, the stub (stub.c, stub.rc, OniMoono.exe.manifest, Moo.ico), in the current
rem folder; build.cmd calls it with the Visual Studio C++ build tools set up. This file is one of the
rem stub's sources (stub.lock): what changes here changes the exe for every player.
rem /MT: the static C runtime, so it needs no Visual C++ redistributable. /guard:cf, as the SDK's
rem apphost has (DllCharacteristics GUARD_CF). /Brepro: no timestamps (the PE timestamp is a hash of
rem the contents), and no /DEBUG, so no PDB path: the same sources and compiler give the same bytes.
rem /SUBSYSTEM:WINDOWS with wmain, as the apphost: its arguments as the C runtime splits them.
cl /nologo /Brepro /O2 /W4 /WX /MT /GS /guard:cf /DUNICODE /D_UNICODE /c stub.c || exit /b 1
rc /nologo /fo stub.res stub.rc || exit /b 1
link /nologo /Brepro /OUT:OniMoono.exe /SUBSYSTEM:WINDOWS /ENTRY:wmainCRTStartup /MANIFEST:NO /GUARD:CF /DYNAMICBASE /NXCOMPAT /HIGHENTROPYVA ^
    stub.obj stub.res user32.lib || exit /b 1
