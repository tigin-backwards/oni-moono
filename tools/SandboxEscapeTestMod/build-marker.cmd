@echo off
rem Builds marker.c into mscordaccore.dll (scripts/sandbox-check-windows.sh escape) with the Visual
rem Studio C++ build tools vswhere finds, in the current folder.
for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VCVARS64=%%i\VC\Auxiliary\Build\vcvars64.bat"
call "%VCVARS64%" >nul || exit /b 1
cl /nologo /O2 /MT /LD marker.c /Fe:mscordaccore.dll /link advapi32.lib || exit /b 1
