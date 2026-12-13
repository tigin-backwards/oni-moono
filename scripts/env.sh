# Common environment for scripts (sourced).
# shellcheck shell=bash disable=SC2034  # root, game, managed: read by the scripts that source it
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
[ -x "$HOME/.dotnet/dotnet" ] && export PATH="$HOME/.dotnet:$PATH" DOTNET_ROOT="$HOME/.dotnet"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
game="${ONI_GAME_DIR:-$HOME/projects/oni-linux-766861}"
managed="$game/OxygenNotIncluded_Data/Managed"
# wsl_interop_failed FILE: FILE, a Windows program's standard error, holds WSL's own error for a
# start its interop gave up on (`<3>WSL (PID - ) ERROR: UtilAcceptVsock:273: accept4 failed 110`:
# the Windows side not connecting back in time, now and then on a loaded machine).
wsl_interop_failed() { grep -Eqa '^<[0-9]>WSL \([0-9]+[^)]*\) ERROR: ' "$1" 2> /dev/null; }
# win_echo NAME: a Windows environment variable (TEMP, USERPROFILE) through cmd.exe, which is
# started once more when the first start fails (as wsl_interop_failed's); empty when both do.
win_echo() {
    local v
    v=$(cd /mnt/c && cmd.exe /c "echo %$1%" 2> /dev/null | tr -d '\r') || v=$(cd /mnt/c && cmd.exe /c "echo %$1%" 2> /dev/null | tr -d '\r') || true
    [ "$v" = "%$1%" ] && v=""
    printf '%s\n' "$v"
}
# windows_steam_double RUN_HOME: the steam_api64.dll (a WSL path) for a Windows run of the run
# home: ONI_STEAM_STUB when set; for a save that needs DLC (RUN_HOME/save-dlc, from
# scripts/windows-run-home.sh) the all-DLC double, out/local-tools/steamstub-dlc-win (the main
# checkout's); else out/win/steamstub's, which owns no DLC. With such a save and no all-DLC
# double, a warning: the game would load the save without its DLC (a Spaced Out one in base-game
# mode, where SimDLL fast-fails, as in the original game).
windows_steam_double() {
    local plain="$root/out/win/steamstub/steam_api64.dll" dlc
    if [ -n "${ONI_STEAM_STUB:-}" ]; then printf '%s\n' "$ONI_STEAM_STUB"; return; fi
    if [ ! -s "$1/save-dlc" ]; then printf '%s\n' "$plain"; return; fi
    dlc="$(git -C "$root" rev-parse --path-format=absolute --git-common-dir)/../out/local-tools/steamstub-dlc-win/steam_api64.dll"
    if [ -f "$dlc" ]; then printf '%s\n' "$(realpath "$dlc")"; return; fi
    echo "WARNING: the save needs DLC ($(cat "$1/save-dlc")), but there is no all-DLC Steam double at $dlc: out/win/steamstub owns none, so the game loads the save without it (Spaced Out: base-game mode, where SimDLL fast-fails). Set ONI_STEAM_STUB to one." >&2
    printf '%s\n' "$plain"
}
