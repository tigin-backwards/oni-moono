@echo off
rem Builds marker.c into mscordaccore.dll and nativeprobe.c into moono_native_probe.dll
rem (scripts/sandbox-check-windows.sh escape) with the Visual Studio C++ build tools vswhere finds,
rem in the current folder.
for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VCVARS64=%%i\VC\Auxiliary\Build\vcvars64.bat"
call "%VCVARS64%" >nul || exit /b 1
cl /nologo /O2 /MT /LD marker.c /Fe:mscordaccore.dll /link advapi32.lib || exit /b 1
cl /nologo /O2 /MT /LD nativeprobe.c /Fe:moono_native_probe.dll || exit /b 1
