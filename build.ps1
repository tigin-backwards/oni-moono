# Builds Moono's player from source (Windows), then runs setup.ps1.
#
# For a copy of the repository (a clone, or GitHub's "Source code" zip); a release has the player
# built already, and its setup.cmd is all it needs. Uses a .NET SDK of the version global.json
# pins (a later patch release works too): one already installed, or one installed for this user
# (no administrator needed). Builds the self-contained player into out\player, with Moono's own
# OniMoono.exe where the Visual Studio C++ build tools are there, then runs setup.ps1 with the
# same arguments, which installs it for Steam.
#   build.cmd [GAME_DIR], or powershell -ExecutionPolicy Bypass -File build.ps1 [GAME_DIR]
param([string]$Game)
$ErrorActionPreference = 'Stop'
# A player to play, as a release's: without the test hooks (docs/DEVELOPMENT.md, "Test hooks").
$env:MOONO_TEST_HOOKS = '0'
$here = $PSScriptRoot
$releases = 'https://github.com/tigin-backwards/oni-moono/releases/latest'

# Explorer's "Run with PowerShell" closes the window as soon as the script ends; started that way
# (its command sets the process's execution policy), the window stays open until Enter.
$fromExplorer = [Environment]::CommandLine -match 'Set-ExecutionPolicy -Scope Process Bypass'
function Finish($code) { if ($fromExplorer) { Read-Host 'Press Enter to close' | Out-Null }; exit $code }
function Die($message) { Write-Host "build: $message" -ForegroundColor Red; Finish 1 }
trap { Die $_ }

# OniMoono.exe for a player built here: our native host (src\OniMoono.NativeHost), which asks
# hybrid-graphics laptops for their discrete GPU as the original game's exe does. It needs the
# Visual Studio C++ build tools, which the .NET SDK doesn't include; without them the SDK's own
# OniMoono.exe stays, which plays the same but leaves the GPU to the driver's default (a
# release's player always has ours).
function Build-NativeHost($dotnet, $built) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $vs = if (Test-Path $vswhere) { & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath }
    if (-not $vs) {
        Write-Host 'No Visual Studio C++ build tools: OniMoono.exe is the .NET SDK''s, which does not ask a laptop with two GPUs for the faster one (a release''s does).' -ForegroundColor Yellow
        return
    }
    $version = & $dotnet msbuild (Join-Path $here 'src\OniMoono.Restarter') -getProperty:BundledNETCoreAppPackageVersion
    $packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
    $pack = @((Join-Path $packages "microsoft.netcore.app.host.win-x64\$version\runtimes\win-x64\native"),
              (Join-Path (Split-Path $dotnet) "packs\Microsoft.NETCore.App.Host.win-x64\$version\runtimes\win-x64\native")) |
        Where-Object { Test-Path (Join-Path $_ 'libnethost.lib') } | Select-Object -First 1
    if (-not $pack) { Die "the .NET SDK's nethost ($version) wasn't found" }
    $stage = Join-Path $env:TEMP "oni-moono-nativehost-$PID"
    New-Item -ItemType Directory -Force $stage | Out-Null
    try {
        # All the sources, so a header added later is copied too.
        Get-ChildItem -File (Join-Path $here 'src\OniMoono.NativeHost') |
            Where-Object { $_.Extension -in '.c', '.cpp', '.h', '.hlsl', '.rc', '.cmd', '.manifest' } | Copy-Item -Destination $stage
        Copy-Item (Join-Path $here 'src\ThirdParty\DirectX-Headers\D3D12TokenizedProgramFormat.hpp') $stage
        Copy-Item (Join-Path $here 'src\OniMoono.NativeHost\fonts\*.ttf') $stage
        Copy-Item (Join-Path $here 'src\OniMoono.Host\Moo.ico') $stage
        Copy-Item (Join-Path $here 'src\OniMoono.NativeHost\crash-moo.png') $stage
        foreach ($file in 'nethost.h', 'hostfxr.h', 'libnethost.lib') { Copy-Item (Join-Path $pack $file) $stage }
        Push-Location $stage
        $env:VCVARS64 = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'
        # (stderr joined inside cmd: Windows PowerShell stops on a native command's stderr here)
        $output = & cmd /c "build.cmd 2>&1"
        Pop-Location
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path (Join-Path $stage 'OniMoonoHost.dll'))) { $output | Write-Host; Die 'building OniMoono.exe failed' }
        # The stub and the native host it loads from its own folder.
        Copy-Item -Force (Join-Path $stage 'OniMoono.exe') $built
        Copy-Item -Force (Join-Path $stage 'OniMoonoHost.dll') $built
        Copy-Item -Force (Join-Path $stage 'OniMoonoWer.dll') $built
        Copy-Item -Force (Join-Path $stage 'OniMoonoAsyncCamera.dll') $built
    } finally {
        Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue
    }
}

# The player's native libraries (GLFW, FreeType, SDL and the others), built from source by
# scripts\build-native-libs.sh in Git's Bash, with the Visual Studio C++ build tools and Python 3;
# or taken from the folder ONI_NATIVE_LIBS names, a release's player folder.
$nativeLibs = 'vma.dll', 'shaderc_shared.dll', 'SPIRV-Tools-shared.dll', 'SDL3.dll', 'SDL3_ttf.dll', 'glfw3.dll', 'stb.dll', 'freetype.dll'
function Find-GitBash {
    $git = (Get-Command git.exe -ErrorAction SilentlyContinue).Source
    foreach ($folder in @($(if ($git) { Split-Path (Split-Path $git) }), (Join-Path $env:ProgramFiles 'Git'), (Join-Path $env:LOCALAPPDATA 'Programs\Git'))) {
        if ($folder -and (Test-Path (Join-Path $folder 'bin\bash.exe'))) { return Join-Path $folder 'bin\bash.exe' }
    }
}
function Add-NativeLibs($bash, $built) {
    if ($env:ONI_NATIVE_LIBS) {
        foreach ($file in $nativeLibs) { Copy-Item -Force (Join-Path $env:ONI_NATIVE_LIBS $file) $built }
        return
    }
    Write-Host 'Building the native libraries (several minutes the first time)...'
    $script = (Join-Path $here 'scripts\build-native-libs.sh').Replace('\', '/')
    # (Continue: Windows PowerShell stops on a native command's stderr otherwise.)
    $ErrorActionPreference = 'Continue'
    $output = & $bash $script $built.Replace('\', '/') 2>&1
    if ($LASTEXITCODE -ne 0) { $output | Select-Object -Last 40 | Write-Host; Die "building the native libraries failed. It needs the Visual Studio C++ build tools and Python 3. Without them, extract a release ($releases) and set ONI_NATIVE_LIBS to its player folder" }
}

if (-not (Test-Path (Join-Path $here 'global.json')) -or -not (Test-Path (Join-Path $here 'src\OniMoono.Host'))) {
    Die 'this folder has no source code to build; run setup.cmd'
}
Write-Host 'Moono: Oxygen Not Included on its own engine (unofficial). Building the player from source.'
# The game, found as setup.ps1 finds it: the build reads its assemblies. (setup.ps1 says why it
# can't, and has closed its window if it had one.)
$setup = Join-Path $here 'setup.ps1'
$found = & $setup -Game $Game -PrintGame
if (-not $found) { exit 1 }
$Game = @($found)[-1]
Write-Host "Game: $Game"

# A .NET SDK of the version global.json pins (a later patch release works too): one already
# installed, or one installed for this user (no administrator needed).
$pinned = (Get-Content (Join-Path $here 'global.json') -Raw | ConvertFrom-Json).sdk.version
$band = $pinned.Substring(0, $pinned.Length - 2) # 10.0.402 -> 10.0.4
$dotnet = $null
$userDotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
foreach ($candidate in @($userDotnet, (Get-Command dotnet -ErrorAction SilentlyContinue).Source)) {
    if ($candidate -and (Test-Path $candidate) -and ((& $candidate --list-sdks) -match "^$([regex]::Escape($band))")) { $dotnet = $candidate; break }
}
if (-not $dotnet) {
    Write-Host "No .NET SDK $pinned here: installing it for this user (no administrator needed)."
    Write-Host 'Downloading Microsoft''s installer from https://dot.net/v1/dotnet-install.ps1, then the SDK (about 300 MB)'
    Write-Host 'from builds.dotnet.microsoft.com. This can take a while. If the download is slow or fails, a release'
    Write-Host "needs no SDK: $releases"
    $installer = Join-Path $env:TEMP 'dotnet-install.ps1'
    Invoke-WebRequest -UseBasicParsing 'https://dot.net/v1/dotnet-install.ps1' -OutFile $installer
    # Its own lines (what it downloads, from where) stay on screen.
    & $installer -Version $pinned -InstallDir (Split-Path $userDotnet) | Out-Host
    Remove-Item $installer
    if (-not (Test-Path $userDotnet)) { Die "installing the .NET SDK $pinned failed" }
    $dotnet = $userDotnet
}
$env:DOTNET_ROOT = Split-Path $dotnet
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

$bash = Find-GitBash
if ($env:ONI_NATIVE_LIBS) {
    foreach ($file in $nativeLibs) { if (-not (Test-Path (Join-Path $env:ONI_NATIVE_LIBS $file))) { Die "ONI_NATIVE_LIBS: no $file in $env:ONI_NATIVE_LIBS" } }
} elseif (-not $bash) {
    Die "building the native libraries needs Git for Windows (its Bash). Without it, extract a release ($releases) and set ONI_NATIVE_LIBS to its player folder"
}

Write-Host 'Building the player: NuGet packages from nuget.org, then the build (a few minutes the first time)...'
# Self-contained: it carries its own .NET runtime.
foreach ($project in 'src\OniMoono.Host', 'src\OniMoono.Restarter') {
    # The output is shown only if the build fails.
    $output = & $dotnet build (Join-Path $here $project) -c Release -r win-x64 --self-contained true "-p:OniGameDir=$Game" -v q -nologo 2>&1
    if ($LASTEXITCODE -ne 0) { $output | Write-Host; Die 'the build failed' }
}
$built = Join-Path $here 'out\player'
if (Test-Path $built) { Remove-Item -Recurse -Force $built }
Copy-Item -Recurse (Join-Path $here 'out\bin\OniMoono.Host\release_win-x64') $built
Remove-Item -Force (Join-Path $built 'Restarter'), (Join-Path $built 'FacadeGen.*') -ErrorAction SilentlyContinue
$restarter = Join-Path $here 'out\bin\OniMoono.Restarter\release_win-x64'
foreach ($file in 'Restarter.exe', 'Restarter.dll', 'Restarter.deps.json', 'Restarter.runtimeconfig.json') { Copy-Item (Join-Path $restarter $file) $built }
Build-NativeHost $dotnet $built
Add-NativeLibs $bash $built
Write-Host "Built: $built"
Write-Host ''

if ($Game) { & $setup -Game $Game } else { & $setup }
exit $LASTEXITCODE
