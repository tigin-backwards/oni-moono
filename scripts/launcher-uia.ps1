# The Moono launcher read and driven through UI Automation, as Narrator and NVDA do on Windows
# (docs/LAUNCHER.md, "Screen readers"; scripts/check-launcher-windows.sh runs it): the window
# found by its process (the one whose command line names RunHome, never by name), its elements'
# control types, names and states, and actions through the Invoke, Toggle, SelectionItem,
# ExpandCollapse, Value and Text patterns. No key is sent, the pointer is never moved and nothing
# takes the focus from the user (no SetFocus, which would bring the window to the front; the
# launcher's window was opened with --no-focus). Prints "ok   CHECK" or "FAIL CHECK" for each
# check; exits 1 on a failure. (The keyboard focus is not checked: UIA reports it only while the
# window has the system's focus, which a test run never takes; scripts/launcher-atspi.py checks
# it on Linux.)
#   powershell -File launcher-uia.ps1 -RunHome DIR -Settings DIR -Policy FILE [-Dump FILE]
param(
    [Parameter(Mandatory = $true)][string]$RunHome,
    [Parameter(Mandatory = $true)][string]$Settings,
    [Parameter(Mandatory = $true)][string]$Policy,
    [string]$Dump = ''
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$AE = [System.Windows.Automation.AutomationElement]
$CT = [System.Windows.Automation.ControlType]
$script:failed = 0

function Check([string]$name, [bool]$ok, [string]$detail = '') {
    # (Write-Host: a function's output would join its return value.)
    if ($ok) { Write-Host "ok   $name" } else { Write-Host ("FAIL $name" + $(if ($detail) { " ($detail)" } else { '' })); $script:failed++ }
    return $ok
}

function Wait([scriptblock]$cond, [int]$seconds = 10) {
    $end = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $end) {
        try { if (& $cond) { return $true } } catch { }
        Start-Sleep -Milliseconds 300
    }
    return $false
}

# The launcher's window: a top-level element of a process started with this run home.
function FindWindow {
    $end = (Get-Date).AddSeconds(60)
    $pattern = '*' + $RunHome + '*'
    while ((Get-Date) -lt $end) {
        $procs = Get-CimInstance Win32_Process -Filter "Name = 'OniMoono.exe'" | Where-Object { $_.CommandLine -like $pattern }
        foreach ($p in $procs) {
            $cond = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, [int]$p.ProcessId)
            $w = $AE::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
            if ($w -and $w.Current.Name -eq 'Moono') { return $w }
        }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

function Find($type, [string]$name = $null, [int]$seconds = 10, [scriptblock]$where = $null) {
    $end = (Get-Date).AddSeconds($seconds)
    while ($true) {
        $conds = @(New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $type))
        if ($name) { $conds += New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name) }
        $cond = if ($conds.Count -gt 1) { New-Object System.Windows.Automation.AndCondition($conds) } else { $conds[0] }
        try {
            foreach ($e in $script:window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)) {
                if (-not $where -or (& $where $e)) { return $e }
            }
        } catch { }
        if ((Get-Date) -ge $end) { return $null }
        Start-Sleep -Milliseconds 300
    }
}

function Pattern($e, $pattern) {
    $p = $null
    if ($e -and $e.TryGetCurrentPattern($pattern, [ref]$p)) { return $p }
    return $null
}

function DumpTree([string]$path) {
    if (-not $Dump) { return }
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $lines = New-Object System.Collections.Generic.List[string]
    function Walk($e, [int]$depth) {
        $c = $e.Current
        $lines.Add(('  ' * $depth) + $c.ControlType.ProgrammaticName.Replace('ControlType.', '') + ' "' + $c.Name + '"' +
            $(if ($c.HasKeyboardFocus) { ' focused' } else { '' }) + $(if (-not $c.IsEnabled) { ' disabled' } else { '' }) +
            ' [' + $c.BoundingRectangle.ToString() + ']')
        $child = $walker.GetFirstChild($e)
        while ($child) { Walk $child ($depth + 1); $child = $walker.GetNextSibling($child) }
    }
    Walk $script:window 0
    [System.IO.File]::WriteAllLines($path, $lines)
}

# (Not a literal: Windows PowerShell reads a script without a BOM as the ANSI code page.)
$load = 'Load' + [char]0x2026
$IP = [System.Windows.Automation.InvokePattern]::Pattern
$TP = [System.Windows.Automation.TogglePattern]::Pattern
$SP = [System.Windows.Automation.SelectionItemPattern]::Pattern
$EP = [System.Windows.Automation.ExpandCollapsePattern]::Pattern
$VP = [System.Windows.Automation.ValuePattern]::Pattern
$XP = [System.Windows.Automation.TextPattern]::Pattern

function SelectItem($e) { $p = Pattern $e $SP; if ($p) { $p.Select(); return $true }; return $false }
function InvokeItem($e) { $p = Pattern $e $IP; if ($p) { $p.Invoke(); return $true }; return $false }

$script:window = FindWindow
if (-not (Check 'the launcher window through UI Automation' ($null -ne $script:window))) { exit 1 }
$r = $script:window.Current.BoundingRectangle
"   window: $($script:window.Current.ControlType.ProgrammaticName) at $r"
DumpTree "$Dump-play.txt"

# The Play page.
$play = Find $CT::Button 'Play'
Check 'the Play button: a button named Play, with Invoke' ($null -ne (Pattern $play $IP)) | Out-Null
if ($play) {
    $b = $play.Current.BoundingRectangle
    Check "the Play button's box is inside the window (physical pixels)" ($b.Width -gt 0 -and $r.Contains($b)) "$b in $r" | Out-Null
}
Check 'Load... is a button' ($null -ne (Find $CT::Button $load)) | Out-Null
$tab = Find $CT::TabItem 'Play'
Check 'the pages are tab items, Play selected' ($tab -and (Pattern $tab $SP).Current.IsSelected) | Out-Null
Check 'the heading reads' ($null -ne (Find $CT::Text 'Oxygen Not Included')) | Out-Null

# The Mods page: its rows list items, their check boxes toggled through the API.
Check 'the Mods tab selects through SelectionItem' (SelectItem (Find $CT::TabItem 'Mods')) | Out-Null
$row = Find $CT::ListItem 'My Local Mod' 15
if (Check 'a mod is a list item named by its title' ($null -ne $row)) {
    $box = $row.FindFirst([System.Windows.Automation.TreeScope]::Children,
        (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::CheckBox)))
    $toggle = Pattern $box $TP
    if (Check 'its check box is inside it, with Toggle' ($null -ne $toggle)) {
        $before = (Get-Content -Raw (Join-Path $Settings 'mods\mods.json'))
        $state = $toggle.Current.ToggleState
        $toggle.Toggle()
        Check 'Toggle acts (mods.json)' (Wait { (Get-Content -Raw (Join-Path $Settings 'mods\mods.json')) -ne $before }) | Out-Null
        Check 'the check box reads its new state' (Wait { $toggle.Current.ToggleState -ne $state }) | Out-Null
    }
    Check 'the row selects through SelectionItem' ((SelectItem $row) -and (Wait { (Pattern $row $SP).Current.IsSelected })) | Out-Null
}
DumpTree "$Dump-mods.txt"

# The Sandbox page: the site field's value, caret and selection, then Add.
SelectItem (Find $CT::TabItem 'Sandbox') | Out-Null
$site = Find $CT::Edit 'example.com or https://example.com/files/' 15
if (Check 'the Sandbox site field is an edit' ($null -ne $site)) {
    $value = Pattern $site $VP
    $value.SetValue('uia.example.net')
    Check 'the field takes a value (Value pattern)' (Wait { $value.Current.Value -eq 'uia.example.net' }) | Out-Null
    $text = Pattern $site $XP
    if (Check 'the field has the Text pattern' ($null -ne $text)) {
        Check 'its text reads' ($text.DocumentRange.GetText(-1) -eq 'uia.example.net') $text.DocumentRange.GetText(-1) | Out-Null
        $range = $text.DocumentRange.Clone()
        $range.MoveEndpointByUnit([System.Windows.Automation.Text.TextPatternRangeEndpoint]::Start, [System.Windows.Automation.Text.TextUnit]::Character, 4) | Out-Null
        $range.MoveEndpointByRange([System.Windows.Automation.Text.TextPatternRangeEndpoint]::End, $range, [System.Windows.Automation.Text.TextPatternRangeEndpoint]::Start)
        $range.MoveEndpointByUnit([System.Windows.Automation.Text.TextPatternRangeEndpoint]::End, [System.Windows.Automation.Text.TextUnit]::Character, 7) | Out-Null
        $range.Select()
        Check 'a selection set through the API reads back' (Wait { $text.GetSelection()[0].GetText(-1) -eq 'example' }) | Out-Null
        $rects = $range.GetBoundingRectangles()
        Check 'the selected text has a box' ($rects.Count -ge 1 -and $rects[0].Width -gt 0) | Out-Null
    }
    Check 'Add invokes' (InvokeItem (Find $CT::Button 'Add')) | Out-Null
    Check 'the website is allowed (policy.json)' (Wait { (Test-Path $Policy) -and (Get-Content -Raw $Policy).Contains('uia.example.net') }) $Policy | Out-Null
    Check 'the sandbox levels are radio buttons' ($null -ne (Find $CT::RadioButton 'Strict')) | Out-Null
}
DumpTree "$Dump-sandbox.txt"

# A tweaks section: a switch toggled.
$sim = Find $CT::TabItem $null 10 { param($e) $e.Current.Name.StartsWith('Simulation') }
if (Check 'a tweaks section is a tab item' (SelectItem $sim)) {
    $cond = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition($AE::IsTogglePatternAvailableProperty, $true)),
        (New-Object System.Windows.Automation.PropertyCondition($AE::IsEnabledProperty, $true)))
    $sw = $null
    if (Wait { $script:sw = $script:window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond); $null -ne $script:sw } 15) { $sw = $script:sw }
    DumpTree "$Dump-tweaks.txt"
    if (-not $sw) {
        # (run-windows.sh's --game-tweak none sets every tweak by a launch option: each switch
        # then reads disabled, as it shows.)
        $off = $script:window.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
            (New-Object System.Windows.Automation.PropertyCondition($AE::IsTogglePatternAvailableProperty, $true)))
        Check 'the tweaks set by a launch option are switches with Toggle, disabled' ($off -and -not $off.Current.IsEnabled) | Out-Null
    }
    $toggle = Pattern $sw $TP
    if ($toggle) {
        Write-Host ('   switch: ' + $sw.Current.ControlType.ProgrammaticName + ' "' + $sw.Current.Name + '"')
        $state = $toggle.Current.ToggleState
        $toggle.Toggle()
        Check 'Toggle flips it' (Wait { $toggle.Current.ToggleState -ne $state }) | Out-Null
    }
}

# The Load picker: a dialog over the page (the page left out), its colonies a tree whose items
# expand, a save invoked.
SelectItem (Find $CT::TabItem 'Play') | Out-Null
Check 'Load... invokes' (InvokeItem (Find $CT::Button $load 15)) | Out-Null
Check 'the Load picker is a dialog' ($null -ne (Find $CT::Tree $null 10)) | Out-Null
Check 'the page under the dialog is left out' ($null -eq (Find $CT::Button 'Play' 1)) | Out-Null
Check 'its search field is there' ($null -ne (Find $CT::Edit 'Search colonies')) | Out-Null
$alpha = Find $CT::TreeItem 'Alpha Base'
$ec = Pattern $alpha $EP
if (Check 'a colony is a tree item with ExpandCollapse' ($null -ne $ec)) {
    Check 'it is collapsed' ($ec.Current.ExpandCollapseState -eq 'Collapsed') ($ec.Current.ExpandCollapseState) | Out-Null
    $ec.Expand()
    Check 'Expand opens it' (Wait { $ec.Current.ExpandCollapseState -eq 'Expanded' }) | Out-Null
    DumpTree "$Dump-load.txt"
    $save = Find $CT::TreeItem $null 10 { param($e) $e.Current.Name.StartsWith('Autosave') }
    Check "a save is a tree item, invoked (loads it)" ((InvokeItem $save) -or (SelectItem $save)) | Out-Null
}
exit $(if ($script:failed) { 1 } else { 0 })
