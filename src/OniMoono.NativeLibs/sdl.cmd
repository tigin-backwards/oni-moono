@echo off
rem Builds the Moono launcher's SDL3.dll and SDL3_ttf.dll (FreeType and HarfBuzz linked in) with
rem MSVC and the static C runtime, in the current folder, which holds the unpacked sources
rem (sources.sh's sdl_sources): sdl\, and sdl-ttf\ with freetype and harfbuzz in its external\
rem (scripts/build-native-libs.sh puts them there). The DLLs go to out\.
rem   sdl.cmd [JOBS]
rem As build.cmd: the Visual Studio C++ build tools with their CMake and Ninja (%VCVARS64%, else
rem vswhere's newest), MOONO_MSVC for a pinned toolset.
setlocal
set "jobs=%~1"
if "%jobs%"=="" set "jobs=0"
set "j="
if not "%jobs%"=="0" set "j=-j %jobs%"
if not defined VCVARS64 (
    for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VCVARS64=%%i\VC\Auxiliary\Build\vcvars64.bat"
)
if not exist "%VCVARS64%" (
    echo sdl.cmd: no Visual Studio C++ build tools found ^(set VCVARS64 to vcvars64.bat^) 1>&2
    exit /b 3
)
set "VCVARS_VER="
if defined MOONO_MSVC set "VCVARS_VER=-vcvars_ver=%MOONO_MSVC%"
call "%VCVARS64%" %VCVARS_VER% >nul || exit /b 1
if defined MOONO_MSVC if not "%VCToolsVersion%"=="%MOONO_MSVC%" (
    echo sdl.cmd: MSVC %MOONO_MSVC% is pinned, but vcvars gave "%VCToolsVersion%" 1>&2
    exit /b 4
)
if not exist out mkdir out
rem CMP0091 NEW everywhere (FreeType's and HarfBuzz's CMake files ask for older policies), so
rem CMAKE_MSVC_RUNTIME_LIBRARY reaches them: the static runtime, no VCRUNTIME140_1.dll.
set "common=-G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded -DCMAKE_POLICY_DEFAULT_CMP0091=NEW -DCMAKE_POLICY_VERSION_MINIMUM=3.5"
cmake %common% -S sdl -B bs -DCMAKE_INSTALL_PREFIX="%CD%\prefix" -DSDL_SHARED=ON -DSDL_STATIC=OFF -DSDL_TEST_LIBRARY=OFF -DSDL_TESTS=OFF -DSDL_EXAMPLES=OFF || exit /b 1
ninja -C bs %j% install || exit /b 1
cmake %common% -S sdl-ttf -B bt -DCMAKE_PREFIX_PATH="%CD%\prefix" -DBUILD_SHARED_LIBS=ON -DSDLTTF_VENDORED=ON -DSDLTTF_HARFBUZZ=ON ^
    -DSDLTTF_PLUTOSVG=OFF -DSDLTTF_SAMPLES=OFF -DSDLTTF_INSTALL=OFF || exit /b 1
ninja -C bt %j% || exit /b 1
copy /y bs\SDL3.dll out\ >nul || exit /b 1
copy /y bt\SDL3_ttf.dll out\ >nul || exit /b 1
