@echo off
rem Builds OniMoono.exe (stub.c, stub.rc: the stub, the same in every release), OniMoonoHost.dll
rem (host.c, sandbox_blocks.c, crash.c, crash_common.c, crash_window.c, crash_upload.c, crash_dialog.cpp,
rem host.rc: the native host the stub loads) and OniMoonoWer.dll (wer_helper.c) with MSVC, in the current folder, which
rem holds the sources (*.c, *.cpp, *.h, and DirectX-Headers' D3D12TokenizedProgramFormat.hpp for dxbc_check.cpp), the .rc files, the manifests, Moo.ico, the crash window's fonts
rem (fonts\*.ttf, copied flat) and picture (crash-moo.png), and from the .NET SDK's
rem Microsoft.NETCore.App.Host.win-x64 pack nethost.h, hostfxr.h and libnethost.lib
rem (scripts/build-windows.sh and build.ps1 copy them there), and com_check.cpp with com_check.cmd
rem (scripts/build-native-host.sh).
rem The Visual Studio C++ build tools: %VCVARS64% when set, else the newest install vswhere finds.
setlocal
if not defined VCVARS64 (
    for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VCVARS64=%%i\VC\Auxiliary\Build\vcvars64.bat"
)
if not exist "%VCVARS64%" (
    echo build.cmd: no Visual Studio C++ build tools found ^(set VCVARS64 to vcvars64.bat^) 1>&2
    exit /b 3
)
rem MOONO_MSVC (scripts/build-native-host.sh and build-native-libs.sh with MOONO_MSVC_PIN=1: the
rem toolset stub.lock pins) selects that exact MSVC toolset; without it the build fails.
set "VCVARS_VER="
if defined MOONO_MSVC set "VCVARS_VER=-vcvars_ver=%MOONO_MSVC%"
call "%VCVARS64%" %VCVARS_VER% >nul
set "VCVARS_ERR=%ERRORLEVEL%"
if not defined MOONO_MSVC goto :msvc_any
if "%VCToolsVersion%"=="%MOONO_MSVC%" goto :msvc_ok
echo build.cmd: MSVC %MOONO_MSVC% is pinned ^(stub.lock^), but this machine's Visual Studio does not have it ^(vcvars gave "%VCToolsVersion%"^): install that toolset, or change the pin on purpose; this Visual Studio has: 1>&2
for %%v in ("%VCVARS64%") do dir /b "%%~dpv..\..\Tools\MSVC" 1>&2
exit /b 4
:msvc_any
if not "%VCVARS_ERR%"=="0" exit /b 1
:msvc_ok
rem MOONO_TEST_HOOKS=0 (scripts/release.sh, build.ps1): a release build, without the test hooks
rem (MOONO_NO_TEST_HOOKS: moono_crash_test and the ONI_TEST_ switches).
set "HOOKS="
if "%MOONO_TEST_HOOKS%"=="0" set "HOOKS=/DMOONO_NO_TEST_HOOKS"
rem com_check.cpp (scripts/com-check.sh): the COM and DLL declarations against the SDK headers,
rem when scripts/build-native-host.sh staged it (build.ps1 does not).
if exist com_check.cpp ( call com_check.cmd || exit /b 1 )
rem OniMoono.exe, the stub (build-stub.cmd, its sources recorded in stub.lock).
call build-stub.cmd || exit /b 1
rem OniMoonoHost.dll. /MT: the static C runtime, so it needs no Visual C++ redistributable.
rem /guard:cf, as the SDK's apphost has (DllCharacteristics GUARD_CF). /Brepro: no timestamps in
rem the objects and the DLL (its PE timestamp is a hash of its contents). /utf-8: the crash window's
rem Chinese strings.
cl /nologo /Brepro /O2 /W4 /WX /MT /GS /GR- /guard:cf /utf-8 /DUNICODE /D_UNICODE %HOOKS% /c host.c sandbox_blocks.c crash.c crash_common.c crash_window.c crash_upload.c crash_dialog.cpp || exit /b 1
rem The DXBC reader's token-format values against DirectX-Headers and the SDK (dxbc_check.cpp,
rem scripts/gen-dxbc-check.py): compiled, never linked; a difference fails the build.
cl /nologo /W4 /WX /EHsc /c /Fodxbc_check.obj dxbc_check.cpp || exit /b 1
rc /nologo /fo host.res host.rc || exit /b 1
link /nologo /Brepro /DLL /OUT:OniMoonoHost.dll /MANIFEST:NO /GUARD:CF /DYNAMICBASE /NXCOMPAT /HIGHENTROPYVA ^
    host.obj sandbox_blocks.obj crash.obj crash_common.obj crash_window.obj crash_upload.obj crash_dialog.obj host.res libnethost.lib shell32.lib ole32.lib advapi32.lib user32.lib gdi32.lib || exit /b 1
rem The compiler that built them, for the stub's recorded hash (scripts/stub-lock.py).
>toolset.txt echo %VCToolsVersion%
rem The Windows SDK libraries the stub links (its static UCRT among them) and rc.exe: a servicing
rem update of the same SDK version changes them, and so the stub's bytes (scripts/build-native-host.sh
rem hashes them into the record's key).
>libs.txt echo %UniversalCRTSdkDir%Lib\%UCRTVersion%\ucrt\x64\libucrt.lib
>>libs.txt echo %WindowsSdkDir%Lib\%WindowsSDKLibVersion%um\x64\kernel32.lib
>>libs.txt echo %WindowsSdkDir%Lib\%WindowsSDKLibVersion%um\x64\user32.lib
for /f "delims=" %%r in ('where rc') do (
    >>libs.txt echo %%r
    goto :rc_listed
)
:rc_listed
rem OniMoonoWer.dll (wer_helper.c): Windows Error Reporting's helper, which WerFault.exe loads
rem when the game crashes past its own handlers; the static C runtime too, and nothing but kernel32.
cl /nologo /Brepro /O2 /W4 /WX /MT /GS /guard:cf /DUNICODE /D_UNICODE /c wer_helper.c || exit /b 1
link /nologo /Brepro /DLL /OUT:OniMoonoWer.dll /GUARD:CF /DYNAMICBASE /NXCOMPAT /HIGHENTROPYVA wer_helper.obj || exit /b 1
call "%~dp0build-camera.cmd"
exit /b %errorlevel%
