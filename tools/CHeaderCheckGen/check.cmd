@echo off
rem scripts/c-header-check-windows.sh runs this in its stage: check.cmd PLAYER_DIR
rem writes c_header_check.cpp from the player's assemblies and has MSVC check it (nothing is run).
setlocal
if not defined VCVARS64 (
    for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VCVARS64=%%i\VC\Auxiliary\Build\vcvars64.bat"
)
if not exist "%VCVARS64%" (
    echo check.cmd: no Visual Studio C++ build tools found ^(set VCVARS64 to vcvars64.bat^) 1>&2
    exit /b 3
)
call "%VCVARS64%" >nul || exit /b 1
dotnet gen\CHeaderCheckGen.dll %1 c_header_check.cpp || exit /b 1
cl /nologo /std:c++17 /EHsc /Zs /DGL_GLEXT_PROTOTYPES @include.rsp c_header_check.cpp || exit /b 1
echo every declaration matches ^(MSVC %VCToolsVersion%, Windows SDK %WindowsSDKVersion:\=%^)
