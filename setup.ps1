# One-time setup for playing Oxygen Not Included on Moono (Windows).
#
# Finds the game through Steam's libraries, takes the player beside this script (a release's
# player\, or out\player that build.cmd built in a copy of the repository), installs it to
# %LOCALAPPDATA%\oni-moono\player, and puts the line for the game's Steam launch options on the
# clipboard unless every Steam account here already has it (read from Steam's localconfig.vdf,
# never written). The install location stays the same, so after an update running this again is all
# that is needed. It builds nothing and downloads nothing: in a folder with no player it says
# where to get one.
#   setup.cmd [GAME_DIR], or powershell -ExecutionPolicy Bypass -File setup.ps1 [GAME_DIR]
# (-PrintGame, for build.ps1: return the game's folder, found as above, and stop.)
# A release asks whether to keep Moono up to date from GitHub releases (a GitHub install,
# docs/INSTALL-MODES.md): yes runs the player's --install-versioned, which installs it to
# %LOCALAPPDATA%\oni-moono\github, and the launch options start that install's entry point.
# -GitHub answers yes without asking, -NoGitHub no; without a console to ask on, no.
param([string]$Game, [switch]$PrintGame, [switch]$GitHub, [switch]$NoGitHub)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot

# Explorer's "Run with PowerShell" closes the window as soon as the script ends; started that way
# (its command sets the process's execution policy), the window stays open until Enter.
$fromExplorer = [Environment]::CommandLine -match 'Set-ExecutionPolicy -Scope Process Bypass'
function Finish($code) { if ($fromExplorer) { Read-Host 'Press Enter to close' | Out-Null }; exit $code }
function Die($message) { Write-Host "setup: $message" -ForegroundColor Red; Finish 1 }
trap { Die $_ }

# The game: the argument, or the first Steam library holding it.
function Find-Game {
    $steam = (Get-ItemProperty -Path 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
    if (-not $steam) { return $null }
    $folders = Join-Path $steam 'steamapps\libraryfolders.vdf'
    if (-not (Test-Path $folders)) { return $null }
    foreach ($line in Get-Content -Encoding UTF8 -LiteralPath $folders) {
        if ($line -match '^\s*"path"\s*"(.*)"\s*$') {
            # Path.Combine, not Join-Path: Join-Path throws for a drive that no longer exists (a
            # library on a removed or renamed drive), and the trap made that the setup's end.
            $dir = [System.IO.Path]::Combine(($Matches[1] -replace '\\\\', '\'), 'steamapps\common\OxygenNotIncluded')
            if (Test-Path -LiteralPath ([System.IO.Path]::Combine($dir, 'OxygenNotIncluded_Data'))) { return $dir }
        }
    }
    return $null
}

if ($PrintGame) {
    $built = $null
} elseif (Test-Path (Join-Path $here 'player\OniMoono.exe')) {
    $built = Join-Path $here 'player' # a release
    # Extracted over a release from before the Moono name, player\ still holds that player
    # (OniBrutal.exe and its OniBrutal.* assemblies), which this one doesn't use.
    Get-ChildItem -LiteralPath $built -File -Filter 'OniBrutal.*' | Where-Object Name -like 'OniBrutal.*' | Remove-Item -Force
} elseif (Test-Path (Join-Path $here 'out\player\OniMoono.exe')) {
    $built = Join-Path $here 'out\player' # a copy of the repository, built by build.cmd
} elseif (-not (Test-Path (Join-Path $here 'global.json'))) {
    # Opened from inside the zip, Explorer runs this script alone from a temporary folder.
    Die 'extract the whole zip first (right-click it -> Extract All), then run setup.cmd from the extracted folder'
} else {
    # Moono's source code (a copy of the repository, or GitHub's "Source code" zip), not yet built.
    Die ("this folder has no player, only Moono's source code. Download oni-moono-...-windows-x64.zip from`n" +
         "  https://github.com/tigin-backwards/oni-moono/releases/latest (not `"Source code`"), extract it`n" +
         '  and run its setup.cmd; or run build.cmd here to build the player from source.')
}

if (-not $PrintGame) { Write-Host 'Moono: Oxygen Not Included on its own engine (unofficial). Setup.' }
if (-not $Game) { $Game = Find-Game }
$name = if ($PrintGame) { 'build.cmd' } else { 'setup.cmd' }
if (-not $Game) { Die "Oxygen Not Included wasn't found in any Steam library; install it, or pass its directory: $name 'C:\path\to\OxygenNotIncluded'" }
if (-not (Test-Path (Join-Path $Game 'OxygenNotIncluded_Data\Managed'))) { Die "$Game isn't an Oxygen Not Included install (no OxygenNotIncluded_Data\Managed)" }
if ($PrintGame) { return $Game }
Write-Host "Game: $Game"

if (Get-Process -Name OniMoono, OniBrutal -ErrorAction SilentlyContinue) { Die 'the game is running on Moono; quit it first' }
# A release (not a build of the repository) can update itself from GitHub releases.
$useGitHub = $false
if ($built -eq (Join-Path $here 'player') -and -not $NoGitHub) {
    if ($GitHub) { $useGitHub = $true }
    elseif (-not [Console]::IsInputRedirected) {
        $answer = Read-Host 'Keep Moono up to date from GitHub releases? [y/N]'
        $useGitHub = $answer -match '^\s*(y|yes)\s*$'
    }
}
if ($useGitHub) {
    # The release's player installs itself as a GitHub install; its last line names the entry point.
    $out = & (Join-Path $built 'OniMoono.exe') --install-versioned 2>&1 | ForEach-Object { "$_" }
    $out | Where-Object { $_ -notmatch '^entry: ' } | ForEach-Object { Write-Host $_ }
    $entry = ($out | Where-Object { $_ -match '^entry: ' } | Select-Object -Last 1)
    if ($LASTEXITCODE -ne 0 -or -not $entry) { Die 'Moono could not be installed for updates from GitHub (see above)' }
    $exe = $entry.Substring('entry: '.Length)
} else {
    # Installed to one place, so the launch options never change.
    $player = Join-Path $env:LOCALAPPDATA 'oni-moono\player'
    if (Test-Path $player) { Remove-Item -Recurse -Force $player }
    New-Item -ItemType Directory -Force (Split-Path $player) | Out-Null
    Copy-Item -Recurse $built $player
    $exe = Join-Path $player 'OniMoono.exe'
}
$launch = "`"$exe`" -- %command%"

# What each Steam account on this machine has as the game's launch options, read (never written)
# from its localconfig.vdf: Steam keeps them under Software\Valve\Steam\apps\457140, and the
# account's name under friends\PersonaName.
function Read-LaunchOptions($file) {
    $text = Get-Content -Raw -Encoding UTF8 -LiteralPath $file
    $tokens = [regex]::Matches($text, '"((?:[^"\\]|\\.)*)"|[{}]')
    $path = New-Object System.Collections.Generic.List[string]
    $key = $null; $persona = $null; $options = $null
    foreach ($t in $tokens) {
        if ($t.Value -eq '{') { $path.Add($key); $key = $null; continue }
        if ($t.Value -eq '}') { if ($path.Count) { $path.RemoveAt($path.Count - 1) }; $key = $null; continue }
        $value = $t.Groups[1].Value -replace '\\(.)', '$1'
        if ($null -eq $key) { $key = $value; continue }
        $where = ($path -join '/').ToLowerInvariant()
        if ($where -eq 'userlocalconfigstore/friends' -and $key -eq 'PersonaName') { $persona = $value }
        if ($where -eq 'userlocalconfigstore/software/valve/steam/apps/457140' -and $key -eq 'LaunchOptions') { $options = $value }
        $key = $null
    }
    [pscustomobject]@{ Persona = $persona; Options = $options }
}

$accounts = @()
$steam = (Get-ItemProperty -Path 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
if ($steam) {
    foreach ($config in Get-ChildItem -Path (Join-Path $steam 'userdata\*\config\localconfig.vdf') -ErrorAction SilentlyContinue) {
        try { $accounts += Read-LaunchOptions $config.FullName } catch { }
    }
}
# Set: the options start this player for the game (other options of the user's may be there too).
function Is-Set($options) { $options -and $options.Contains("`"$exe`"") -and $options.Contains('%command%') }
# Old: the options start the player from before the Moono name (oni-brutal's OniBrutal.exe).
function Is-Old($options) { $options -and $options -match '\\OniBrutal\.exe"' -and $options.Contains('%command%') }
# Options from before the Moono Tweaks screen: they still work, and win over the screen.
function Says-Set($a) {
    Write-Host "Steam already starts Oxygen Not Included on Moono for $($a.Persona)." -ForegroundColor Green
    if ($a.Options -match '--game-tweak|--splash|--frame-stats') {
        Write-Host "  Its launch options choose the tweaks, so the game's Moono Tweaks screen can't change those."
        Write-Host "  To choose them in the game instead, set the launch options to: $launch"
    }
}
$unset = @($accounts | Where-Object { -not (Is-Set $_.Options) })

Write-Host ''
if ($accounts.Count -gt 0 -and $unset.Count -eq 0) {
    foreach ($a in $accounts) { Says-Set $a }
    Write-Host ''
    Write-Host 'Done. Nothing else to do: press Play in Steam. The optional tweaks are on the main menu: Moono Tweaks.'
    Write-Host 'To play the original game again, clear the launch options (right-click Oxygen Not Included -> Properties).'
    Finish 0
}
foreach ($a in $accounts) {
    if (Is-Set $a.Options) { Says-Set $a }
    elseif (Is-Old $a.Options) { Write-Host "$($a.Persona): the launch options point at the old oni-brutal install; paste the new line." -ForegroundColor Yellow }
    elseif ($a.Options) { Write-Host "$($a.Persona): the launch options are set to something else: $($a.Options)" -ForegroundColor Yellow }
    else { Write-Host "$($a.Persona): no launch options yet." -ForegroundColor Yellow }
}
# On the clipboard: copied from the console, a long line picks up its wrapping as spaces.
Set-Clipboard -Value $launch
if ($accounts.Count -gt 0) { Write-Host '' }
Write-Host 'Done. The launch options are on your clipboard. In Steam: right-click Oxygen Not Included ->'
Write-Host 'Properties -> Launch Options, and paste them with Ctrl+V. They are:'
Write-Host ''
Write-Host "    $launch" -ForegroundColor Green
Write-Host ''
Write-Host 'Then press Play as usual. The optional tweaks are on the main menu: Moono Tweaks.'
Write-Host 'To play the original game again, clear the launch options.'
Finish 0
