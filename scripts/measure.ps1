# Measures startup time, memory, idle CPU and what opening and closing panes leaves behind.
# From the repo root:  .\scripts\measure.ps1                    everything but the soak, about 4 minutes
#                      .\scripts\measure.ps1 -SoakMinutes 30    also 4 panes printing for 30 minutes
#                      .\scripts\measure.ps1 -Out numbers.json  also as JSON
#
# It measures the release's own publish, with DEBUG defined on top: that build has its own
# single-instance lock and never writes the login entry or PATH, so it runs beside an installed
# Clayo. Panes run a stand-in for claude that prints and waits, so no session is started and the
# numbers are Clayo's own, not an agent's. A Clayo window opens meanwhile: leave it alone.
param([int[]]$Panes = @(1, 4, 8), [int]$Starts = 5, [int]$Cycles = 20, [int]$Switches = 40, [double]$SoakMinutes = 0, [string]$Out, [switch]$NoBuild)
$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$work = Join-Path $env:TEMP 'clayo-measure'
$app = Join-Path $work 'app'
$exe = Join-Path $app 'clayo.exe'
if (-not $NoBuild) {
    dotnet publish (Join-Path $root 'src\Clayo\CcxShell.csproj') -c Release -r win-x64 --self-contained true `
        -p:SatelliteResourceLanguages=en -p:DefineConstants=DEBUG -o $app --nologo -v q | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
}

# The stand-in: says when it started, then waits, or keeps printing while the file "print" exists.
$bin = New-Item -ItemType Directory -Force (Join-Path $work 'bin')
$folder = New-Item -ItemType Directory -Force (Join-Path $work 'project')
$started = Join-Path $work 'started'
$print = Join-Path $work 'print'
Set-Content (Join-Path $bin 'claude.cmd') -Encoding ascii @"
@echo off
echo started> "$started"
echo stand-in for claude
:wait
if exist "$print" (for /L %%i in (1,1,200) do @echo %%i the quick brown fox jumps over the lazy dog, again and again) else ping -n 2 127.0.0.1 >nul
if exist "$print" ping -n 1 127.0.0.1 >nul
goto wait
"@

# Clayo looks for claude.exe anywhere on PATH before claude.cmd, so the real one is left out.
$env:PATH = (@("$bin") + ($env:PATH -split ';' | Where-Object { $_ -and -not (Test-Path (Join-Path $_ 'claude.exe') -ErrorAction SilentlyContinue) })) -join ';'
$env:WEBVIEW2_USER_DATA_FOLDER = Join-Path $work 'webview'

function Get-Tree([int]$id) {
    $all = Get-CimInstance Win32_Process -Property ProcessId, ParentProcessId, Name, CommandLine
    $found = @($all | Where-Object ProcessId -eq $id); $next = $found
    while ($next) {
        $parents = $next.ProcessId
        $next = @($all | Where-Object { $parents -contains $_.ParentProcessId -and $found.ProcessId -notcontains $_.ProcessId })
        $found += $next
    }
    $found
}

# Private bytes: memory only this process has, which can't be counted twice or trimmed away.
# The shell and the agent in a pane are left out: they cost the same in any terminal.
function Measure-Memory([string]$label) {
    $row = [ordered]@{ what = $label; clayo = 0; gpu = 0; renderers = 0; otherWebView = 0; total = 0; handles = 0; threads = 0; processes = 0 }
    foreach ($p in Get-Tree $clayo.Id | Where-Object Name -in 'clayo.exe', 'msedgewebview2.exe') {
        $live = Get-Process -Id $p.ProcessId -ErrorAction SilentlyContinue
        if (-not $live) { continue }
        $part = if ($p.Name -eq 'clayo.exe') { 'clayo' } elseif ($p.CommandLine -match '--type=gpu') { 'gpu' } elseif ($p.CommandLine -match '--type=renderer') { 'renderers' } else { 'otherWebView' }
        $mb = $live.PrivateMemorySize64 / 1MB
        $row[$part] += $mb; $row.total += $mb; $row.processes++
        if ($part -eq 'clayo') { $row.handles = $live.HandleCount; $row.threads = $live.Threads.Count }
    }
    foreach ($k in 'clayo', 'gpu', 'renderers', 'otherWebView', 'total') { $row[$k] = [math]::Round($row[$k]) }
    [pscustomobject]$row
}

function Measure-Cpu([int]$seconds = 15) {
    function Get-Cpu { $t = @{}; foreach ($p in Get-Tree $clayo.Id | Where-Object Name -in 'clayo.exe', 'msedgewebview2.exe') { $t[$p.ProcessId] = (Get-Process -Id $p.ProcessId -ErrorAction SilentlyContinue).CPU }; $t }
    $before = Get-Cpu; $watch = [Diagnostics.Stopwatch]::StartNew()
    Start-Sleep $seconds
    $elapsed = $watch.Elapsed.TotalSeconds; $after = Get-Cpu; $used = 0
    foreach ($id in $after.Keys) { if ($before.ContainsKey($id)) { $used += $after[$id] - $before[$id] } }
    [math]::Round($used / $elapsed * 100, 1)
}

function Open-Pane {
    Remove-Item $started -ErrorAction SilentlyContinue
    $p = Start-Process $exe "`"$folder`"" -PassThru
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $script:shown = $null
    while (-not (Test-Path $started)) {
        if (-not $script:shown) { $p.Refresh(); if (-not $p.HasExited -and $p.MainWindowHandle -ne 0) { $script:shown = $watch.Elapsed.TotalSeconds } }
        if ($watch.Elapsed.TotalSeconds -gt 60) { throw 'No pane started within 60 s' }
        Start-Sleep -Milliseconds 20
    }
    $p
}

function Stop-Clayo {
    if (-not $script:clayo) { return }
    # Only what this run started: its own tree, by id.
    $ids = (Get-Tree $script:clayo.Id).ProcessId
    foreach ($id in $ids) { Stop-Process -Id $id -Force -ErrorAction SilentlyContinue }
    $script:clayo.WaitForExit(10000) | Out-Null
    $script:clayo = $null
    Start-Sleep 1
}

# A control of the test Clayo by its x:Name, to press without the mouse or the keyboard.
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$scope = [Windows.Automation.TreeScope]
function Find-Control([string]$id) {
    $ours = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ProcessIdProperty, $clayo.Id)
    $named = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    foreach ($w in [Windows.Automation.AutomationElement]::RootElement.FindAll($scope::Children, $ours)) {
        if ($found = $w.FindFirst($scope::Descendants, $named)) { return $found }
    }
    throw "No $id found"
}

$clayo = $null
$result = [ordered]@{ date = (Get-Date -Format 'yyyy-MM-dd'); commit = (git -C $root rev-parse --short HEAD); version = (Get-Item $exe).VersionInfo.FileVersion }
Remove-Item $print -ErrorAction SilentlyContinue
try {
    # Startup: from the launch to the window, and to the agent running in its pane (the shell's
    # own start and your PowerShell profile are in that). The first one is the cold one.
    $windows = @()
    $times = foreach ($i in 1..$Starts) {
        $launched = Get-Date
        $clayo = Open-Pane
        [math]::Round(((Get-Item $started).LastWriteTime - $launched).TotalSeconds, 2)
        $windows += [math]::Round($shown, 2)
        Stop-Clayo
    }
    $result.startupFirst = $times[0]
    $result.windowMedian = ($windows | Sort-Object)[[math]::Floor($windows.Count / 2)]
    $result.startupMedian = ($times | Sort-Object)[[math]::Floor($times.Count / 2)]

    $clayo = Open-Pane
    $open = 1
    $result.memory = @(foreach ($n in $Panes | Sort-Object) {
        while ($open -lt $n) { [void](Open-Pane); $open++ }
        Start-Sleep 12
        Measure-Memory "$n pane$(if ($n -gt 1) { 's' })"
    })
    $result.memory | Format-Table | Out-Host

    $result.idleCpuShown = Measure-Cpu
    $clayo.Refresh(); [void]$clayo.CloseMainWindow()   # closing only hides it
    Start-Sleep 3
    $result.idleCpuHidden = Measure-Cpu
    Stop-Clayo

    # Opening and closing: what a closed pane leaves behind. The first five warm up the caches.
    if ($Cycles -gt 0) {
        $clayo = Open-Pane; Start-Sleep 5
        $close = Find-Control 'CloseButton'
        $result.cycles = @(foreach ($i in 0..$Cycles) {
            if ($i) {
                [void](Open-Pane); Start-Sleep -Milliseconds 700
                $close.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds 700
            }
            if ($i % 5 -eq 0) { Start-Sleep 3; Measure-Memory "after $i" }
        })
        $result.cycles | Format-Table | Out-Host
        Stop-Clayo
    }

    # Switching between two open sessions: what showing a pane again leaves behind.
    if ($Switches -gt 0) {
        $clayo = Open-Pane; [void](Open-Pane); Start-Sleep 5
        $item = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem)
        $rows = @((Find-Control 'Sessions').FindAll($scope::Descendants, $item))[0..1]
        $result.switches = @(foreach ($i in 0..$Switches) {
            if ($i) { $rows[$i % 2].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep -Milliseconds 600 }
            if ($i % 10 -eq 0) { Start-Sleep 3; Measure-Memory "after $i" }
        })
        $result.switches | Format-Table | Out-Host
        Stop-Clayo
    }

    if ($SoakMinutes -gt 0) {
        $clayo = Open-Pane
        2..4 | ForEach-Object { [void](Open-Pane) }
        Set-Content $print ''
        $end = (Get-Date).AddMinutes($SoakMinutes); $watch = [Diagnostics.Stopwatch]::StartNew()
        Start-Sleep 60
        $result.soak = @(do { Measure-Memory ('{0:N0} min' -f $watch.Elapsed.TotalMinutes); Start-Sleep ([math]::Max(20, $SoakMinutes * 6)) } while ((Get-Date) -lt $end))
        Remove-Item $print; Start-Sleep 20
        $result.soak += Measure-Memory 'quiet again'
        $result.soak | Format-Table | Out-Host
    }
}
finally {
    Remove-Item $print -ErrorAction SilentlyContinue
    Stop-Clayo
}

'Clayo {0} ({1}), {2}' -f $result.version, $result.commit, $result.date
'Start to window: {0} s median' -f $result.windowMedian
'Start to agent running: {0} s first, {1} s median of {2}' -f $result.startupFirst, $result.startupMedian, $Starts
'Idle CPU with {0} panes, % of one core: {1} shown, {2} hidden' -f ($Panes | Measure-Object -Maximum).Maximum, $result.idleCpuShown, $result.idleCpuHidden
if ($Out) { $result | ConvertTo-Json -Depth 4 | Set-Content $Out -Encoding utf8 }
