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
