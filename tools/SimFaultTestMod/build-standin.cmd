@echo off
rem Builds standin.c into SimDLL_RS.sim (SimFaultTestMod's `standin` mode) with the Visual Studio
rem C++ build tools vswhere finds, in the current folder, its imports through the API sets.
for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VCVARS64=%%i\VC\Auxiliary\Build\vcvars64.bat"
call "%VCVARS64%" >nul || exit /b 1
cl /nologo /O2 /MT /LD standin.c /Fe:SimDLL_RS.sim /link /NODEFAULTLIB:kernel32.lib mincore.lib || exit /b 1
