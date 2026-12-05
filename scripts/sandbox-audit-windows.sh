#!/usr/bin/env bash
# The sandbox's preference and integration audit (docs/SANDBOX.md, "Preferences and
# integrations"): the game started twice with the audit DLL (tools/SandboxAudit,
# TestSandboxAudit), outside the sandbox and in it at standard, each resuming the fixture save and
# playing, with the same test settings for the staged executable's path (never the user's own
# entries): a GPU preference for the high-performance GPU and a compatibility layer (no fullscreen
# optimizations, DPI unaware); and two stand-in sections a program outside made (one with its
# default access list, one open to every AppContainer: WD, AC, S-1-15-2-2). Every setting is taken back at the end.
# Writes off.txt and sandbox.txt (trace, modules, probe lines) and a summary to the job folder.
# Not part of the product. Needs out/win/host (scripts/build-windows.sh).
#   scripts/sandbox-audit-windows.sh [off|sandbox]
set -euo pipefail
source "$(dirname "$0")/env.sh"
source "$root/scripts/runq-submit.sh"
runq_self_submit --kind windows --label "sandbox-audit-windows.sh" -- "$root/scripts/sandbox-audit-windows.sh" "$@"
[ -f "$root/out/win/host/OniMoono.exe" ] || { echo "no out/win/host (scripts/build-windows.sh)"; exit 1; }
cd /mnt/c
win_temp="$(win_echo TEMP)"
[ -n "$win_temp" ] || { echo "no %TEMP% from cmd.exe"; exit 1; }
stage_win="$win_temp\\oni-sandbox-audit"
stage="$(wslpath "$stage_win")"
mkdir -p "$stage"
rm -rf "$stage/host" "$stage/steamstub" "$stage/homes"
cp -rL "$root/out/win/host" "$root/out/win/steamstub" "$stage/"
bash "$root/tools/SandboxAudit/build.sh" "$stage/host"
exe_win="$stage_win\\host\\OniMoono.exe"
game="${ONI_WIN_GAME_DIR:-C:\\Program Files (x86)\\Steam\\steamapps\\common\\OxygenNotIncluded}"
save="$root/tests/e2e/fixtures/early-base.sav"
[ -f "$save" ] || save="$(git -C "$root" rev-parse --path-format=absolute --git-common-dir)/../tests/e2e/fixtures/early-base.sav"
out="${RUNQ_OUT:-$stage}"
export ONI_HOST_NO_DIALOG=1 ONI_MOONO_SANDBOX_NO_STEAM=1 ONI_MOONO_CRASH_UPLOAD=off ONI_MOONO_SANDBOX_NO_OPEN=1
export WSLENV="${WSLENV:+$WSLENV:}ONI_HOST_NO_DIALOG:ONI_MOONO_SANDBOX_NO_STEAM:ONI_MOONO_CRASH_UPLOAD:ONI_MOONO_SANDBOX_NO_OPEN:ONI_TEST_SANDBOX_AUDIT:ONI_TEST_SANDBOX_AUDIT_OFF:ONI_TEST_SANDBOX_AUDIT_STEPS:ONI_TEST_SANDBOX_AUDIT_NOHOOK"
winps() { powershell.exe -NoProfile -NonInteractive -Command "$1" 2>&1 | tr -d '\r'; }

gpu='HKCU:\Software\Microsoft\DirectX\UserGpuPreferences'
layers='HKCU:\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers'
restore() {
    winps "Remove-ItemProperty -LiteralPath '$gpu' -Name '$exe_win' -ErrorAction SilentlyContinue; Remove-ItemProperty -LiteralPath '$layers' -Name '$exe_win' -ErrorAction SilentlyContinue" > /dev/null
    [ -f "$stage/standin.pid" ] && winps "Stop-Process -Id $(tr -d '\r\n' < "$stage/standin.pid") -ErrorAction SilentlyContinue" > /dev/null
    rm -f "$stage/standin.pid"
    ONI_HOST_NO_DIALOG=1 "$stage/host/OniMoono.exe" --run-home "$stage_win\\homes\\sandbox" --sandbox-revoke > "$out/revoke.out" 2>&1 || true
    winps "[Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree('Software\\OniMoonoTests\\$stage_win\\homes\\sandbox', \$false); [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree('Software\\OniMoonoTests\\$stage_win\\homes\\off', \$false)" > /dev/null
    snapshot > "$out/keys-after.txt"
    if diff "$out/keys-before.txt" "$out/keys-after.txt" > "$out/keys.diff"; then echo "restored: the keys' values are as before"; else echo "NOT RESTORED: $(cat "$out/keys.diff")"; fi
    echo "restored: $(winps "@((Get-ItemProperty -LiteralPath '$gpu').'$exe_win', (Get-ItemProperty -LiteralPath '$layers').'$exe_win') -join '|'")(empty = both test values gone)"
}
trap restore EXIT
# The keys' own values before (the check after restore compares).
snapshot() { winps "foreach (\$k in @('$gpu', '$layers')) { if (Test-Path -LiteralPath \$k) { \$i = Get-Item -LiteralPath \$k; foreach (\$n in \$i.Property) { \$k + ' | ' + \$n + ' = ' + \$i.GetValue(\$n) } } }" | sort; }
snapshot > "$out/keys-before.txt"
winps "if (-not (Test-Path -LiteralPath '$gpu')) { New-Item -Path '$gpu' | Out-Null }; New-ItemProperty -LiteralPath '$gpu' -Name '$exe_win' -Value 'GpuPreference=2;' -PropertyType String -Force | Out-Null
if (-not (Test-Path -LiteralPath '$layers')) { New-Item -Path '$layers' | Out-Null }; New-ItemProperty -LiteralPath '$layers' -Name '$exe_win' -Value '~ DISABLEDXMAXIMIZEDWINDOWEDMODE DPIUNAWARE' -PropertyType String -Force | Out-Null"
# The stand-ins: Windows PowerShell (the .NET Framework's MemoryMappedFile takes an access list).
cat > "$stage/standin.ps1" <<'PS'
$a = [System.IO.MemoryMappedFiles.MemoryMappedFile]::CreateNew('OniMoonoAuditStandin', 4096)
$s = New-Object System.IO.MemoryMappedFiles.MemoryMappedFileSecurity
$s.SetSecurityDescriptorSddlForm('D:(A;;GA;;;WD)(A;;GA;;;AC)(A;;GA;;;S-1-15-2-2)')
$b = [System.IO.MemoryMappedFiles.MemoryMappedFile]::CreateNew('OniMoonoAuditStandinOpen', 4096, 'ReadWrite', 'None', $s, 'None')
Set-Content -LiteralPath $args[0] -Value $PID
Start-Sleep -Seconds 1200
PS
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File "$stage_win\\standin.ps1" "$stage_win\\standin.pid" > "$out/standin.out" 2>&1 &
for _ in $(seq 30); do [ -s "$stage/standin.pid" ] && break; sleep 1; done

run() {
    local name=$1 level=$2 home_win="$stage_win\\homes\\$1" home="$stage/homes/$1"
    bash "$root/scripts/windows-run-home.sh" "$home" "$save"
    rm -f "$home/audit.txt"
    set +e
    ONI_TEST_SANDBOX_AUDIT="$stage_win\\host\\SandboxAudit.dll|$home_win\\audit.txt|25" ONI_TEST_SANDBOX_AUDIT_OFF=$([ "$level" = off ] && echo 1 || echo 0) \
    timeout 420 "$stage/host/OniMoono.exe" --sandbox "$level" --game "$game" --run-home "$home_win" --audio-wav "$home_win" --game-tweak none --splash none --log-paths full \
        --native-override "steam_api64=$stage_win\\steamstub\\steam_api64.dll" -screen-fullscreen 0 -monitor 2 --no-focus --frames 3600 > "$out/$name.out" 2>&1
    echo "== $name: exit $?"
    set -e
    cp "$home/audit.txt" "$out/$name.txt" 2>/dev/null || echo "== $name: no audit output"
    cp "$home/AppData/LocalLow/Klei/Oxygen Not Included/Player.log" "$out/$name-Player.log" 2>/dev/null || true
}
[ "${1:-}" = sandbox ] || run off off
[ "${1:-}" = off ] || run sandbox standard
for f in off sandbox; do
    echo "== $f: $(grep -c '^ *[0-9.]* trace ' "$out/$f.txt" 2>/dev/null) trace lines, $(grep -c ' module ' "$out/$f.txt" 2>/dev/null) modules"
    grep ' probe ' "$out/$f.txt" 2>/dev/null | sed 's/^ *[0-9.]* //' > "$out/$f-probe.txt" || true
done
diff "$out/off-probe.txt" "$out/sandbox-probe.txt" > "$out/probe.diff" || true
cat "$out/probe.diff"
