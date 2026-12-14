#!/usr/bin/env bash
# Typing into text fields on Windows: how long a key takes to show, and what each key costs the
# game's thread, the same way in ours and in the original (ORIGINAL=1). The save SAVE (a fixture
# name; use a late-game colony) runs at speed 3, full screen 2560x1440 on monitor 2 without the
# focus, muted, no dialog, with PerfProbe's typing.txt scenario (tools/PerfProbe/Typing.cs): the
# build menu's search field and a Duplicant's name field, each typed into at a 15 and a 30 fps
# cap, without a cap (vsync) and in frames held to 66 ms (a colony that runs at 15 fps). At each
# field's cue the window is sent, by posted messages (no focus, no pointer move), 36 keys:
# "battery", 7 Backspaces, "gas pump", 8 Backspaces, "toilet", 60 to 200 ms apart. Ours runs in
# the sandbox, the keys posted to the launcher's window. Then the summary (--summary DIR):
# for each field and frame rate, the time from each key's post to the frame whose end showed it
# (median, p95), the frames' mean time, the frames with a key in them against the others, and the
# frames in which the search refreshed its results.
#   SAVE=NAME [ORIGINAL=1] [HOST=DIR] scripts/typing-latency.sh
#   scripts/typing-latency.sh --summary DIR   (an earlier run's folder)
set -euo pipefail
summary() {
    python3 -I - "$@" <<'PY'
import re, statistics, sys, os
def pct(v, q):
    v = sorted(v)
    return v[min(len(v) - 1, int(q * len(v)))] if v else float('nan')
for d in sys.argv[1:]:
    keys = []
    for l in open(os.path.join(d, 'keys.log'), errors='replace'):
        m = re.match(r'([0-9.]+) (ready|key) (\S+)', l.strip())
        if m: keys.append((float(m.group(1)), m.group(2), m.group(3)))
    frames = {}
    for l in open(os.path.join(d, 'Player.log'), errors='replace'):
        m = re.search(r'PERF typing (\S+) f(\d+) u ([0-9.]+) e ([0-9.]+) len (\d+) edits (\d+) search ([0-9.]+) plan ([0-9.]+) input ([0-9.]+) canvas ([0-9.]+)', l)
        if m:
            frames.setdefault(m.group(1), []).append(dict(f=int(m.group(2)), u=float(m.group(3)), e=float(m.group(4)), edits=int(m.group(6)),
                search=float(m.group(7)), plan=float(m.group(8)), input=float(m.group(9)), canvas=float(m.group(10))))
    # The keys of each phase: those after its cue.
    phases, cur = {}, None
    for t, kind, what in keys:
        if kind == 'ready': cur = what; phases[cur] = []
        elif cur: phases[cur].append((t, what))
    # The original's Stopwatch (Mono's) counts from another origin than QPC: the offset is where
    # each key falls between the start of the frame before the one that showed it and that
    # frame's start, over all keys (an interval of a few ms; its middle is taken).
    lo, hi = -1e18, 1e18
    for label, fr in frames.items():
        ks = phases.get(label, [])
        for i, (t, _) in enumerate(ks):
            j = next((j for j, x in enumerate(fr) if x['edits'] >= i + 1), None)
            if j is None: continue
            lo = max(lo, t - fr[j]['u'])
            if j > 0: hi = min(hi, t - fr[j - 1]['u'])
    offset = (lo + hi) / 2 if abs(lo) > 1000 else 0.0
    if offset:
        for fr in frames.values():
            for x in fr: x['u'] += offset; x['e'] += offset
    print(f"{d}:" + (f" (clock offset {offset:.4f} s, within {1000 * (hi - lo):.1f} ms)" if offset else ""))
    print(f"  {'phase':16} keys shown  latency to frame start p50/p95  to frame end p50/p95 (max)  frame mean  key frames / others  merged  search refreshes (ms)  plan max  canvas key/other")
    for label, fr in frames.items():
        ks = phases.get(label, [])
        if not fr: continue
        start, end = [], []
        merged = 0
        shown = 0
        for i, (t, what) in enumerate(ks):
            # The first frame whose edits count reaches this key's.
            hit = next((x for x in fr if x['edits'] >= i + 1), None)
            if hit is None: continue
            shown += 1
            start.append(1000 * (hit['u'] - t)); end.append(1000 * (hit['e'] - t))
        prev = 0
        keyframes = set()
        for x in fr:
            if x['edits'] - prev > 1: merged += x['edits'] - prev - 1
            if x['edits'] != prev: keyframes.add(x['f'])
            prev = x['edits']
        dts = [1000 * (b['u'] - a['u']) for a, b in zip(fr, fr[1:])]
        kdt = [1000 * (b['u'] - a['u']) for a, b in zip(fr, fr[1:]) if a['f'] in keyframes]
        odt = [1000 * (b['u'] - a['u']) for a, b in zip(fr, fr[1:]) if a['f'] not in keyframes]
        searches = [x['search'] for x in fr if x['search'] > 0]
        kc = [x['canvas'] for x in fr if x['f'] in keyframes]; oc = [x['canvas'] for x in fr if x['f'] not in keyframes]
        print(f"  {label:16} {len(ks):3} {shown:3}   {pct(start, .5):6.1f} / {pct(start, .95):6.1f} ms        {pct(end, .5):6.1f} / {pct(end, .95):6.1f} ({max(end, default=0):5.1f}) ms"
              f"   {statistics.mean(dts):5.1f} ms   {statistics.mean(kdt) if kdt else 0:5.1f} / {statistics.mean(odt) if odt else 0:5.1f} ms   {merged:3}"
              f"   {len(searches):2} ({', '.join(f'{s:.1f}' for s in searches[:8])})   {max(x['plan'] for x in fr):5.1f}   {statistics.mean(kc) if kc else 0:4.2f}/{statistics.mean(oc) if oc else 0:4.2f}")
        # The frames around each search refresh: its frame and the next (the buttons refresh in the next ScreenUpdate).
        rows = []
        for i, x in enumerate(fr[:-2]):
            if x['search'] > 0:
                rows.append(f"f{x['f']} {1000 * (fr[i + 1]['u'] - x['u']):.1f}+{1000 * (fr[i + 2]['u'] - fr[i + 1]['u']):.1f} ms (plan {fr[i + 1]['plan']:.1f}, canvas {x['canvas']:.1f}+{fr[i + 1]['canvas']:.1f})")
        if rows: print(f"    refresh frames: {'; '.join(rows[:6])}")
PY
}
if [ "${1:-}" = --summary ]; then shift; summary "$@"; exit; fi
root="$(cd "$(dirname "$0")/.." && pwd)"
source "$root/scripts/env.sh"
source "$root/scripts/runq-submit.sh"
runq_self_submit --kind win-perf --label "typing-latency${ORIGINAL:+ original}" --env SAVE --env ORIGINAL --env HOST -- "$root/scripts/typing-latency.sh" "$@"
host="${HOST:-$root/out/win/host}"
[ "${ORIGINAL:-0}" = 1 ] || [ -f "$host/OniMoono.exe" ] || { echo "no $host (scripts/build-windows.sh)"; exit 1; }
cd /mnt/c
win_temp="$(win_echo TEMP)"
out="${RUNQ_OUT:-$root/out/typing-latency}"; mkdir -p "$out"
fixture="${SAVE:-early-base}"
save="$root/tests/e2e/fixtures/$fixture.sav"
[ -f "$save" ] || save="$(git -C "$root" rev-parse --path-format=absolute --git-common-dir)/../tests/e2e/fixtures/$fixture.sav"
[ -f "$save" ] || { echo "no fixture $fixture"; exit 1; }
home_win="${ONI_RUN_HOME:-$win_temp\\oni-typing-latency\\home}"
home="$(wslpath "$home_win")"
mkdir -p "$(dirname "$home")"; rm -rf "$home"
probe="$root/out/bin/PerfProbe/release"
[ -f "$probe/PerfProbe.dll" ] || { echo "no $probe (dotnet build tools/PerfProbe -c Release)"; exit 1; }
bash "$root/scripts/windows-run-home.sh" "$home" "$save" "$probe:-2037174645"
kp="$(find "$home" -name kplayerprefs.yaml | head -1)"
sed -i -e "s/ResolutionWidth: 1024/ResolutionWidth: 2560/" -e "s/ResolutionHeight: 768/ResolutionHeight: 1440/" -e "s/FullScreen: 0/FullScreen: 1/" "$kp"
mods="$(dirname "$kp")/mods/Local/PerfProbe"
touch "$mods/awake.txt"
{
    for when in "15 0 15" "30 0 30" "0 0 vsync" "0 66 busy15"; do
        # shellcheck disable=SC2086  # split the condition into its three words
        set -- $when
        printf 'cap %s\nbusy %s\nfield build Base\ntype build-%s 10\nfield rename\ntype rename-%s 10\n' "$1" "$2" "$3" "$3"
    done
    printf 'busy 0\nquit\n'
} > "$mods/typing.txt"
if [ "${ORIGINAL:-0}" = 1 ]; then
    log="$home/Player.log"
else
    log="$home/AppData/LocalLow/Klei/Oxygen Not Included/Player.log"
fi
cat > "$out/keys.ps1" <<'PS'
param([string]$RunHome, [string]$Log, [string]$Original)
Add-Type @"
using System; using System.Runtime.InteropServices; using System.Text;
public static class W {
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
}
"@
$f = [Diagnostics.Stopwatch]::Frequency
function Now { "{0:0.00000}" -f ([Diagnostics.Stopwatch]::GetTimestamp() / $f) }
# The game's visible window among this run home's processes (ours: the sandbox's launcher, titled
# Oxygen...; the original: its player).
function FindWindow {
  $script:target = [IntPtr]::Zero
  $pids = @(Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -like "*$RunHome*" -and ($_.Name -eq 'OniMoono.exe' -or $_.Name -like 'BrutalNotIncluded*') } | ForEach-Object { [uint32]$_.ProcessId })
  [W]::EnumWindows({ param($h, $l)
    $p = 0; [void][W]::GetWindowThreadProcessId($h, [ref]$p)
    if ($pids -contains $p -and [W]::IsWindowVisible($h)) { $sb = New-Object Text.StringBuilder 256; [void][W]::GetWindowTextW($h, $sb, 256); $t = $sb.ToString(); if ($Original -or $t -like "Oxygen*") { $script:target = $h } }
    return $true }, [IntPtr]::Zero) | Out-Null
}
$scan = @{ 'a'=0x1E; 'b'=0x30; 'c'=0x2E; 'd'=0x20; 'e'=0x12; 'f'=0x21; 'g'=0x22; 'h'=0x23; 'i'=0x17; 'j'=0x24; 'k'=0x25; 'l'=0x26; 'm'=0x32; 'n'=0x31; 'o'=0x18; 'p'=0x19; 'q'=0x10; 'r'=0x13; 's'=0x1F; 't'=0x14; 'u'=0x16; 'v'=0x2F; 'w'=0x11; 'x'=0x2D; 'y'=0x15; 'z'=0x2C; ' '=0x39 }
$rng = New-Object Random 7
function Key([int]$vk, [int]$sc, [string]$name) {
  [void][W]::PostMessageW($script:target, 0x100, [IntPtr]$vk, [IntPtr](1 -bor ($sc -shl 16))); "$(Now) key $name"
  Start-Sleep -Milliseconds 30
  [void][W]::PostMessageW($script:target, 0x101, [IntPtr]$vk, [IntPtr]([int64]1 -bor ($sc -shl 16) -bor (1 -shl 30) -bor ([int64]1 -shl 31)))
  # 60 to 200 ms from key to key, timed by a spin past the sleep (Start-Sleep's ticks are 15.6 ms).
  $sw = [Diagnostics.Stopwatch]::StartNew(); $gap = 30 + $rng.Next(30, 171)
  Start-Sleep -Milliseconds ([Math]::Max(0, $gap - 50)); while ($sw.Elapsed.TotalMilliseconds -lt $gap - 30) { }
}
function Word([string]$w) { foreach ($c in $w.ToCharArray()) { $s = [string]$c; Key ([int][char]$s.ToUpper()) $scan[$s] ($(if ($s -eq ' ') { 'space' } else { $s })) } }
function Back([int]$n) { for ($i = 0; $i -lt $n; $i++) { Key 0x08 0x0E 'backspace' } }
$deadline = (Get-Date).AddSeconds(900)
$pos = 0; $done = 0
while ((Get-Date) -lt $deadline) {
  Start-Sleep -Milliseconds 50
  if (-not (Test-Path -LiteralPath $Log)) { continue }
  $fs = [IO.File]::Open($Log, 'Open', 'Read', 'ReadWrite,Delete')
  [void]$fs.Seek($pos, 'Begin'); $sr = New-Object IO.StreamReader($fs); $text = $sr.ReadToEnd(); $pos = $fs.Position; $fs.Close()
  if ($text -match 'PERF typing done') { "$(Now) done"; break }
  foreach ($m in [regex]::Matches($text, 'PERF typing ready (\S+)')) {
    $label = $m.Groups[1].Value
    FindWindow
    if ($script:target -eq [IntPtr]::Zero) { "$(Now) no window for $label"; continue }
    "$(Now) ready $label"
    Start-Sleep -Milliseconds 300
    Word 'battery'; Start-Sleep -Milliseconds 500; Back 7; Start-Sleep -Milliseconds 400
    Word 'gas pump'; Start-Sleep -Milliseconds 500; Back 8; Start-Sleep -Milliseconds 400
    Word 'toilet'
    "$(Now) typed $label"
  }
}
PS
set +e
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$(wslpath -w "$out")\\keys.ps1" -RunHome "$home_win" -Log "$(wslpath -w "$log")" -Original "${ORIGINAL:-}" > "$out/keys.txt" 2>&1 &
keys=$!
if [ "${ORIGINAL:-0}" = 1 ]; then
    export ONI_STEAM_STUB="${ONI_STEAM_STUB:-$(windows_steam_double "$home")}"
    ORIG_DIR="${ORIG_DIR:-E:\\oni-builds\\BrutalNotIncluded-766861}" ORIG_SECONDS=840 ONI_RUN_HOME="$home_win" \
        bash "$root/scripts/original-windows.sh" -screen-width 2560 -screen-height 1440 -screen-fullscreen 1 > "$out/game.out" 2>&1
    echo "exit $?"
else
    stage_win="${ONI_WIN_STAGE:-$win_temp\\oni-typing-latency}"
    stage="$(wslpath "$stage_win")"
    mkdir -p "$stage"; rm -rf "$stage/host" "$stage/steamstub"
    cp -rL "$host" "$stage/host"; mkdir -p "$stage/steamstub"
    cp "$(windows_steam_double "$home")" "$stage/steamstub/steam_api64.dll"
    rm -f "$stage/camera-trace.txt"
    export ONI_HOST_NO_DIALOG=1 ONI_MOONO_CRASH_UPLOAD=off ONI_MOONO_SANDBOX_NO_OPEN=1 ONI_TEST_CAMERA_TRACE="$stage_win\\camera-trace.txt"
    export WSLENV="${WSLENV:+$WSLENV:}ONI_HOST_NO_DIALOG:ONI_MOONO_CRASH_UPLOAD:ONI_MOONO_SANDBOX_NO_OPEN:ONI_TEST_CAMERA_TRACE"
    game="${ONI_WIN_GAME_DIR:-C:\\Program Files (x86)\\Steam\\steamapps\\common\\OxygenNotIncluded}"
    timeout 840 "$stage/host/OniMoono.exe" --sandbox standard --game "$game" --run-home "$home_win" --audio-wav "$home_win" --splash none --log-paths full \
        --native-override "steam_api64=$stage_win\\steamstub\\steam_api64.dll" -screen-fullscreen 1 -monitor 2 --no-focus > "$out/game.out" 2>&1
    echo "exit $?"
    [ -f "$stage/camera-trace.txt" ] && cp "$stage/camera-trace.txt" "$out/"
fi
wait "$keys"
set -e
tr -d '\r' < "$out/keys.txt" > "$out/keys.log"; rm -f "$out/keys.txt"
cp "$log" "$out/Player.log"
summary "$out"
