@echo off
rem Builds the Windows player's glfw3.dll, stb.dll and freetype.dll (zlib and libpng linked in)
rem with MSVC and the static C runtime, in the current folder, which holds stb.c and the unpacked
rem sources (sources.sh's player_sources): glfw\, stb\, freetype2\, libpng\ and zlib\
rem (scripts/build-native-libs.sh puts them there). The DLLs go to out\.
rem   player.cmd [JOBS]
rem As sdl.cmd: the Visual Studio C++ build tools with their CMake and Ninja (%VCVARS64%, else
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
    echo player.cmd: no Visual Studio C++ build tools found ^(set VCVARS64 to vcvars64.bat^) 1>&2
    exit /b 3
)
set "VCVARS_VER="
if defined MOONO_MSVC set "VCVARS_VER=-vcvars_ver=%MOONO_MSVC%"
call "%VCVARS64%" %VCVARS_VER% >nul || exit /b 1
if defined MOONO_MSVC if not "%VCToolsVersion%"=="%MOONO_MSVC%" (
    echo player.cmd: MSVC %MOONO_MSVC% is pinned, but vcvars gave "%VCToolsVersion%" 1>&2
    exit /b 4
)
if not exist out mkdir out
rem /Brepro: no timestamps, so a build of the same sources is the same.
cl /nologo /Brepro /O2 /MT /W3 /GS /guard:cf /DNDEBUG /Istb /LD stb.c /Feout\stb.dll /link /Brepro /GUARD:CF /DYNAMICBASE /NXCOMPAT /HIGHENTROPYVA || exit /b 1
set "common=-G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded -DCMAKE_POLICY_DEFAULT_CMP0091=NEW"
set "common=%common% -DCMAKE_INSTALL_PREFIX="%CD:\=/%/prefix" -DCMAKE_SHARED_LINKER_FLAGS=/Brepro"
cmake %common% -S glfw -B b-glfw -DBUILD_SHARED_LIBS=ON -DUSE_MSVC_RUNTIME_LIBRARY_DLL=OFF -DGLFW_BUILD_EXAMPLES=OFF -DGLFW_BUILD_TESTS=OFF -DGLFW_BUILD_DOCS=OFF -DGLFW_INSTALL=OFF || exit /b 1
ninja -C b-glfw %j% || exit /b 1
cmake %common% -S zlib -B b-zlib -DZLIB_BUILD_SHARED=OFF -DZLIB_BUILD_STATIC=ON -DZLIB_BUILD_TESTING=OFF || exit /b 1
ninja -C b-zlib %j% install || exit /b 1
set "zlib=-DZLIB_INCLUDE_DIR="%CD:\=/%/prefix/include" -DZLIB_LIBRARY="%CD:\=/%/prefix/lib/libzs.lib""
cmake %common% %zlib% -S libpng -B b-png -DPNG_SHARED=OFF -DPNG_STATIC=ON -DPNG_TESTS=OFF -DPNG_TOOLS=OFF || exit /b 1
ninja -C b-png %j% install || exit /b 1
cmake %common% %zlib% -S freetype2 -B b-ft -DPNG_PNG_INCLUDE_DIR="%CD:\=/%/prefix/include" -DPNG_LIBRARY="%CD:\=/%/prefix/lib/libpng18_static.lib" ^
    -DBUILD_SHARED_LIBS=ON -DFT_REQUIRE_ZLIB=TRUE -DFT_REQUIRE_PNG=TRUE -DFT_DISABLE_HARFBUZZ=TRUE -DFT_DISABLE_BZIP2=TRUE -DFT_DISABLE_BROTLI=TRUE || exit /b 1
ninja -C b-ft %j% || exit /b 1
copy /y b-glfw\src\glfw3.dll out\ >nul || exit /b 1
copy /y b-ft\freetype.dll out\ >nul || exit /b 1
