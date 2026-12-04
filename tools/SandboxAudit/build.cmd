@echo off
rem Builds SandboxAudit.dll (audit.cpp) in the current folder with the Visual Studio C++ build tools:
rem %VCVARS64% when set, else the newest install vswhere finds. Test infrastructure only.
setlocal
if not defined VCVARS64 (
    for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VCVARS64=%%i\VC\Auxiliary\Build\vcvars64.bat"
)
if not exist "%VCVARS64%" (
    echo build.cmd: no Visual Studio C++ build tools found ^(set VCVARS64 to vcvars64.bat^) 1>&2
    exit /b 3
)
call "%VCVARS64%" >nul || exit /b 1
cl /nologo /O1 /W3 /EHsc /MT /LD /DUNICODE /D_UNICODE audit.cpp /Fe:SandboxAudit.dll /link /NOLOGO || exit /b 1
