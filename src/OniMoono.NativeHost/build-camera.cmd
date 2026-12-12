@echo off
setlocal
rem Run in the output directory from a Visual Studio x64 developer prompt.
for %%I in ("%~dp0.") do set "src=%%~fI"
"%WindowsSdkDir%bin\%WindowsSDKVersion%x64\fxc.exe" /nologo /O3 /T vs_5_0 /E vertex /Fh async-camera-vs.h /Vn cameraVS "%src%\async-camera.hlsl"
if errorlevel 1 exit /b 1
"%WindowsSdkDir%bin\%WindowsSDKVersion%x64\fxc.exe" /nologo /O3 /T ps_5_0 /E pixel /Fh async-camera-ps.h /Vn cameraPS "%src%\async-camera.hlsl"
if errorlevel 1 exit /b 1
"%WindowsSdkDir%bin\%WindowsSDKVersion%x64\fxc.exe" /nologo /O3 /T ps_5_0 /E updateColony /Fh async-camera-atlas.h /Vn atlasPS "%src%\async-camera.hlsl"
if errorlevel 1 exit /b 1
"%WindowsSdkDir%bin\%WindowsSDKVersion%x64\fxc.exe" /nologo /O3 /T ps_5_0 /E calibrate /Fh async-camera-calibrate.h /Vn calibratePS "%src%\async-camera.hlsl"
if errorlevel 1 exit /b 1
"%WindowsSdkDir%bin\%WindowsSDKVersion%x64\fxc.exe" /nologo /O3 /T ps_5_0 /E separate /Fh async-camera-separate.h /Vn separatePS "%src%\async-camera.hlsl"
if errorlevel 1 exit /b 1
"%WindowsSdkDir%bin\%WindowsSDKVersion%x64\fxc.exe" /nologo /O3 /T ps_5_0 /E separateHistory /Fh async-camera-history.h /Vn historyPS "%src%\async-camera.hlsl"
if errorlevel 1 exit /b 1
"%WindowsSdkDir%bin\%WindowsSDKVersion%x64\fxc.exe" /nologo /O3 /T ps_5_0 /E separateGuard /Fh async-camera-guard.h /Vn guardPS "%src%\async-camera.hlsl"
if errorlevel 1 exit /b 1
"%WindowsSdkDir%bin\%WindowsSDKVersion%x64\fxc.exe" /nologo /O3 /T ps_5_0 /E storeCache /Fh async-camera-cache.h /Vn cachePS "%src%\async-camera.hlsl"
if errorlevel 1 exit /b 1
cl /nologo /Brepro /std:c++17 /EHsc /O2 /MT /guard:cf %HOOKS% /I . /LD "%src%\async-camera.cpp" user32.lib avrt.lib /link /Brepro /GUARD:CF /DYNAMICBASE /NXCOMPAT /HIGHENTROPYVA /out:OniMoonoAsyncCamera.dll
exit /b %errorlevel%
