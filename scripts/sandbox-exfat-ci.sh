#!/usr/bin/env bash
# Moono's sandbox with its folders on drives without Windows permissions (docs/SANDBOX.md,
# "Drives without permissions"), on a GitHub Actions Windows runner (sandbox-exfat.yml), in Git
# Bash. The runner is an administrator, so diskpart makes and attaches two virtual disks, exFAT
# (X:) and FAT32 (Y:); a local run would need one, so this runs in CI only.
#   game     a Steam library on X: with the game in it, the run home on the runner's NTFS drive
#   docs     the run home (its Documents) on X:, the game on NTFS
#   fat32    the run home on Y:
# Each start asks for strict and must end before anything is granted: the question (not shown,
# ONI_HOST_NO_DIALOG=1, answered No) names the folder and the file system, exit 2, the log says
# why; then --sandbox-revoke leaves nothing. First the drives' own facts: the volume flags, and
# a grant icacls reports as made that the drive doesn't keep.
#   scripts/sandbox-exfat-ci.sh PLAYER GAME
# PLAYER: the Windows host's build folder (OniMoono.exe); GAME: the stripped game, on NTFS.
# SC2015: `TEST && pass || fail` is an if/else here, as pass always succeeds.
# shellcheck disable=SC2015
set -euo pipefail
player="$(cd "$1" && pwd)"; game="$(cd "$2" && pwd)"
out="$RUNNER_TEMP/sandbox-exfat"
mkdir -p "$out"
ok=0; bad=0
pass() { echo "ok   $1"; ok=$((ok + 1)); }
fail() { echo "FAIL $1"; bad=$((bad + 1)); }
expect() { if grep -Fq -- "$3" "$2"; then pass "$1"; else fail "$1: no line with: $3"; fi; }
# Windows paths stay as written (Git Bash turns /x/... into X:\... itself).
export MSYS2_ARG_CONV_EXCL='*'
export ONI_HOST_NO_DIALOG=1 ONI_MOONO_SANDBOX_NO_STEAM=1 ONI_MOONO_CRASH_UPLOAD=off

# vdisk LETTER FS: a 4 GB virtual disk formatted FS, attached as LETTER:.
vdisk() {
    local file
    file="$(cygpath -w "$RUNNER_TEMP")\\$2.vhdx"
    printf 'create vdisk file="%s" maximum=4096 type=expandable\nselect vdisk file="%s"\nattach vdisk\ncreate partition primary\nformat fs=%s quick label=%s\nassign letter=%s\n' \
        "$file" "$file" "$2" "${2^^}" "$1" > "$out/diskpart-$2.txt"
    diskpart /s "$(cygpath -w "$out/diskpart-$2.txt")" > "$out/diskpart-$2.out" 2>&1 || { cat "$out/diskpart-$2.out"; exit 1; }
    echo "$file" >> "$out/vdisks"
}
detach() {
    while read -r file; do
        printf 'select vdisk file="%s"\ndetach vdisk\n' "$file" > "$out/detach.txt"
        diskpart /s "$(cygpath -w "$out/detach.txt")" > /dev/null 2>&1 || true
    done < "$out/vdisks"
}
vdisk X exfat
vdisk Y fat32
trap detach EXIT

for v in C X Y; do
    flags=$(powershell -NoProfile -Command "fsutil fsinfo volumeinfo ${v}: | Select-String 'File System Name|Persistent ACLs'" | tr -d '\r' | sed '/^$/d' | tr '\n' ' ')
    echo "$v: $flags"
done
fsutil_x=$(powershell -NoProfile -Command "fsutil fsinfo volumeinfo X:" | tr -d '\r')
echo "$fsutil_x" | grep -q 'exFAT' && ! echo "$fsutil_x" | grep -q 'Persistent ACLs' && pass "X: is exFAT, without persistent ACLs" || fail "X: $fsutil_x"
mkdir -p /x/probe
icacls_x=$(icacls 'X:\probe' /grant '*S-1-15-2-2:(OI)(CI)(RX)' 2>&1 | tr -d '\r' || true)
echo "icacls on X: $icacls_x"
sddl_x=$(powershell -NoProfile -Command "(Get-Acl -LiteralPath 'X:\\probe').Sddl" 2>&1 | tr -d '\r' || true)
echo "X:\\probe's access list after it: $sddl_x"
case "$sddl_x" in *S-1-15-2-2*) fail "exFAT kept icacls' grant: $sddl_x" ;; *) pass "exFAT keeps no grant (icacls says it made one)" ;; esac

# The Steam library on X:, with the game and the Workshop's folder.
library='X:\SteamLibrary'
mkdir -p /x/SteamLibrary/steamapps/common /x/SteamLibrary/steamapps/workshop/content/457140
cp -r "$game" /x/SteamLibrary/steamapps/common/OxygenNotIncluded
game_win="$(cygpath -w "$game")"
ntfs_home="$(cygpath -w "$RUNNER_TEMP")\\home"

# start NAME RUN_HOME GAME_DIR FOLDER FS: one sandboxed start that must fail on FOLDER (on FS).
start() {
    local name=$1 home=$2 dir=$3 folder=$4 fs=$5 status
    set +e
    "$player/OniMoono.exe" --sandbox strict --game "$dir" --run-home "$home" --game-tweak none --splash none --log-paths full \
        -screen-fullscreen 0 --no-focus > "$out/$name.out" 2>&1
    status=$?
    set -e
    echo "== $name: exit $status"; cat "$out/$name.out"
    [ $status -eq 2 ] && pass "$name: the game didn't start (exit 2)" || fail "$name: exit $status"
    expect "$name: the question, answered No" "$out/$name.out" "sandbox: the question, not shown (ONI_HOST_NO_DIALOG=1), answered No: Moono couldn't start the game in its sandbox: "
    expect "$name: its reason names the folder and the drive" "$out/$name.out" "$folder is on a drive with the $fs file system, which doesn't support Windows permissions, so the sandbox can't be used with it."
    local log="$home\\AppData\\LocalLow\\Klei\\Oxygen Not Included\\Player.log"
    cp "$(cygpath -u "$log")" "$out/$name-Player.log" 2>/dev/null || true
    expect "$name: the log says why" "$out/$name-Player.log" "sandbox: could not be set up: $folder is on a drive with the $fs file system, which keeps no Windows permissions (no FILE_PERSISTENT_ACLS)"
    if grep -q 'sandbox: grant ' "$out/$name-Player.log" "$out/$name.out"; then fail "$name: something was granted"; else pass "$name: nothing granted"; fi
    "$player/OniMoono.exe" --run-home "$home" --sandbox-revoke > "$out/$name-revoke.out" 2>&1 || true
    cat "$out/$name-revoke.out"
    expect "$name: --sandbox-revoke leaves nothing" "$out/$name-revoke.out" "nothing of the sandbox's is left"
    expect "$name: --sandbox-revoke deleted the profile" "$out/$name-revoke.out" "deleted"
}

start game "$ntfs_home-game" "$library\\steamapps\\common\\OxygenNotIncluded" "$library\\steamapps\\common\\OxygenNotIncluded" exFAT
start docs 'X:\home' "$game_win" 'X:\home\Documents\Klei\OxygenNotIncluded' exFAT
start fat32 'Y:\home' "$game_win" 'Y:\home\Documents\Klei\OxygenNotIncluded' FAT32

echo "sandbox-exfat-ci: $ok passed, $bad failed"
[ $bad -eq 0 ]
