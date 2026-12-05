# sampler.ps1: samples, every Interval seconds, the game this run started (found by its run home in
# its command line, never by name), dwm, every process's private bytes and handles, system commit
# and the kernel pools, as one JSON line each (E2E_SAMPLE_MEMORY, scripts/moono compare --sample
# memory). Read-only: it never touches a process. Ends PostSeconds after the game has gone, or
# after MaxSeconds.
param([string]$Out, [string]$Match, [int]$Interval = 10, [int]$MaxSeconds = 900, [int]$PostSeconds = 30)
Add-Type -Namespace S -Name U -MemberDefinition '[DllImport("user32.dll")] public static extern uint GetGuiResources(IntPtr p, uint flags);'
$hosts = @('OniMoono.exe')
function Test-Game($p) {
    if ($hosts -contains $p.Name) { return $true }
    $exe = $p.ExecutablePath
    if (-not $exe -or -not $exe.EndsWith('.exe', [StringComparison]::OrdinalIgnoreCase)) { return $false }
    Test-Path -LiteralPath (Join-Path (Split-Path -Parent $exe) ([IO.Path]::GetFileNameWithoutExtension($exe) + '_Data\globalgamemanagers'))
}
$start = Get-Date
$gamePid = $null; $gameStart = $null; $goneAt = $null
$counters = @('\Memory\Committed Bytes', '\Memory\Commit Limit', '\Memory\Pool Paged Bytes', '\Memory\Pool Nonpaged Bytes',
    '\Memory\Available Bytes', '\Process(*)\Private Bytes', '\Process(*)\Handle Count', '\Process(*)\ID Process',
    '\GPU Process Memory(*)\Dedicated Usage', '\GPU Process Memory(*)\Shared Usage', '\GPU Adapter Memory(*)\Dedicated Usage', '\GPU Adapter Memory(*)\Shared Usage')
while ($true) {
    $t0 = Get-Date
    $elapsed = ($t0 - $start).TotalSeconds
    if ($elapsed -gt $MaxSeconds) { break }
    if (-not $gamePid -and -not $goneAt) {
        $c = @(Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -and $_.CommandLine.Contains($Match) -and (Test-Game $_) }) | Select-Object -First 1
        if ($c) { $gamePid = [int]$c.ProcessId; $gameStart = $t0; $gameName = $c.Name }
    }
    $g = $null
    if ($gamePid) {
        $p = Get-Process -Id $gamePid -ErrorAction SilentlyContinue
        if ($p) {
            $gdi = -1; $user = -1
            try { $gdi = [S.U]::GetGuiResources($p.Handle, 0); $user = [S.U]::GetGuiResources($p.Handle, 1) } catch {}
            $g = [ordered]@{ pid = $gamePid; name = $gameName; private = $p.PrivateMemorySize64; ws = $p.WorkingSet64; peakws = $p.PeakWorkingSet64;
                handles = $p.HandleCount; threads = $p.Threads.Count; gdi = $gdi; user = $user; prio = "$($p.PriorityClass)"; up = [int]($t0 - $gameStart).TotalSeconds }
        } else { $gamePid = $null; $goneAt = $t0 }
    }
    $cs = (Get-Counter -Counter $counters -ErrorAction SilentlyContinue).CounterSamples
    $sys = [ordered]@{}; $procs = @{}; $ids = @{}; $gpu = @{}; $adapter = @{}
    foreach ($s in $cs) {
        $path = $s.Path; $v = [double]$s.CookedValue
        if ($path -match '\\memory\\(.+)$') { $sys[$matches[1]] = $v }
        elseif ($path -match '\\process\((.+)\)\\(private bytes|handle count|id process)$') {
            $inst = $matches[1]; $k = $matches[2]
            if (-not $procs.ContainsKey($inst)) { $procs[$inst] = @{} }
            $procs[$inst][$k] = $v
        }
        elseif ($path -match '\\gpu process memory\(pid_(\d+)_.*\)\\(dedicated|shared) usage$') {
            $k = "$($matches[1])"; if (-not $gpu.ContainsKey($k)) { $gpu[$k] = @{ d = 0.0; s = 0.0 } }
            if ($matches[2] -eq 'dedicated') { $gpu[$k].d += $v } else { $gpu[$k].s += $v }
        }
        elseif ($path -match '\\gpu adapter memory\((.+)\)\\(dedicated|shared) usage$') { $adapter["$($matches[1])|$($matches[2])"] = $v }
    }
    # Every process by pid: name, private bytes, handles; GPU memory beside it.
    $byPid = [ordered]@{}
    foreach ($inst in $procs.Keys) {
        $e = $procs[$inst]; if (-not $e.ContainsKey('id process')) { continue }
        $id = [int]$e['id process']; if ($id -eq 0 -and $inst -ne 'idle') { continue }
        $name = $inst -replace '#\d+$', ''
        $row = @($name, [long]$e['private bytes'], [long]$e['handle count'])
        $k = "$id"; if ($gpu.ContainsKey($k)) { $row += [long]$gpu[$k].d; $row += [long]$gpu[$k].s }
        $byPid[$k] = $row
    }
    $rec = [ordered]@{ t = $t0.ToString('o'); el = [int]$elapsed; game = $g; sys = $sys; adapter = $adapter; procs = $byPid; ms = [int]((Get-Date) - $t0).TotalMilliseconds }
    ($rec | ConvertTo-Json -Compress -Depth 5) | Add-Content -LiteralPath $Out -Encoding UTF8
    if ($goneAt -and ((Get-Date) - $goneAt).TotalSeconds -ge $PostSeconds) { break }
    $sleep = $Interval - ((Get-Date) - $t0).TotalSeconds
    if ($sleep -gt 0) { Start-Sleep -Milliseconds ([int]($sleep * 1000)) }
}
"sampler done: $([int]((Get-Date) - $start).TotalSeconds) s"
