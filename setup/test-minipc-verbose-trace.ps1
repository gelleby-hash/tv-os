# Tests minipc-verbose-trace.ps1 and the trace script it sets up
# (launcher\src\TvLauncher\trace\verbose-trace.ps1) on any PC, without admin
# rights and without changing the machine: the Task Scheduler and wpr are
# replaced by fakes. Aliases outrank functions and cmdlets in PowerShell, so the
# fakes win even over the scripts' own functions. The trace script's scenarios
# work in a folder under TEMP standing in for the user profile.
#
#   powershell -ExecutionPolicy Bypass -File .\test-minipc-verbose-trace.ps1
#
# Exits non-zero if any scenario does not behave as expected.

param([string]$Scenario)

$Setup = Join-Path $PSScriptRoot 'minipc-verbose-trace.ps1'
$TraceScript = Join-Path $PSScriptRoot '..\launcher\src\TvLauncher\trace\verbose-trace.ps1'
$Run = 'C:\Program Files\TvLauncher\trace\verbose-trace.ps1'
$PowerShellExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$StartArgs = "-NoProfile -ExecutionPolicy Bypass -File `"$Run`" -Start -UserProfile `"C:\Users\Mini pc`""
$SaveArgs = "-NoProfile -ExecutionPolicy Bypass -File `"$Run`" -Save -UserProfile `"C:\Users\Mini pc`""

$Scenarios = [ordered]@{
    # name              = expected exit code, text that must appear, text that must not appear,
    #                     how many times a text must appear (Count), a pattern that must match (Order)
    'wrong-machine'     = @{ Exit = 1
                             Must = @('for the mini PC (NUCBOX_M6ULTRA)', 'Nothing was changed')
                             MustNot = @('[fake] Register', '[fake] Unregister') }
    'not-admin'         = @{ Exit = 1
                             Must = @('elevated')
                             MustNot = @('[fake] Register', '[fake] Unregister') }
    'whatif'            = @{ Exit = 0
                             Must = @("Would create the task 'TvLauncherTraceStart'", "Would create the task 'TvLauncherTraceSave'",
                                      "runs $PowerShellExe $StartArgs", "runs $PowerShellExe $SaveArgs",
                                      'highest privileges', 'Nothing was changed', '2 task(s) would change')
                             MustNot = @('[fake] Register', '[fake] Unregister', 'DONE') }
    'creates'           = @{ Exit = 0
                             Must = @("[fake] Register-ScheduledTask TvLauncherTraceStart: $PowerShellExe $StartArgs; Mini pc, S4U, Highest; 0 triggers",
                                      "[fake] Register-ScheduledTask TvLauncherTraceSave: $PowerShellExe $SaveArgs; Mini pc, S4U, Highest; 0 triggers",
                                      'stored:', '2 task(s) changed', 'DONE')
                             MustNot = @('[fake] Unregister', 'Warning')
                             Count = @{ '[fake] Register-ScheduledTask' = 2 }
                             Order = '(?s)TvLauncherTraceStart.*TvLauncherTraceSave' }
    'second-run'        = @{ Exit = 0
                             Must = @("The task 'TvLauncherTraceStart' is already set up; unchanged.",
                                      "The task 'TvLauncherTraceSave' is already set up; unchanged.", '0 task(s) changed', 'DONE')
                             MustNot = @('[fake] Register', '[fake] Unregister') }
    'replaces-one'      = @{ Exit = 0
                             Must = @("Going to replace the task 'TvLauncherTraceSave' (runs ", "already set up; unchanged", '1 task(s) changed', 'DONE')
                             MustNot = @('[fake] Unregister')
                             Count = @{ '[fake] Register-ScheduledTask TvLauncherTraceSave' = 1; '[fake] Register-ScheduledTask' = 1 } }
    'undo'              = @{ Exit = 0
                             Must = @("Removing the task 'TvLauncherTraceStart'", "Removing the task 'TvLauncherTraceSave'", 'DONE')
                             MustNot = @('[fake] Register')
                             Count = @{ '[fake] Unregister-ScheduledTask' = 2 } }
    'undo-nothing'      = @{ Exit = 0
                             Must = @("There is no task named 'TvLauncherTraceStart'", "There is no task named 'TvLauncherTraceSave'", 'DONE')
                             MustNot = @('[fake] Unregister', '[fake] Register') }
    'undo-whatif'       = @{ Exit = 0
                             Must = @("Would remove the task 'TvLauncherTraceStart'", "Would remove the task 'TvLauncherTraceSave'", 'Nothing was changed')
                             MustNot = @('[fake] Unregister', '[fake] Register', 'DONE') }
    # The trace script itself, as the tasks run it.
    'trace-start'       = @{ Exit = 0
                             Must = @('[fake] wpr -cancel', '[fake] wpr -start GPU -start DesktopComposition -start Video -recordingmode Memory', 'result: recording')
                             MustNot = @('[fake] wpr -stop')
                             Order = '(?s)wpr -cancel.*wpr -start' }
    'trace-save'        = @{ Exit = 0
                             Must = @('[fake] wpr -stop ', '-quiet-key.etl', 'result: saved trace-', 'request: gone')
                             Order = '(?s)\[fake\] wpr -stop .*\\verbose\\traces\\trace-\d{8}-\d{6}-quiet-key\.etl.*\[fake\] wpr -cancel.*\[fake\] wpr -start.*result: saved trace-\d{8}-\d{6}-quiet-key\.etl' }
    'trace-bad-reason'  = @{ Exit = 1
                             Must = @('result: failed: the request named no known reason', 'request: gone')
                             MustNot = @('[fake] wpr') }
    'trace-no-request'  = @{ Exit = 1
                             Must = @('result: failed: the request named no known reason')
                             MustNot = @('[fake] wpr') }
    'trace-stop-fails'  = @{ Exit = 1
                             Must = @('[fake] wpr -start', 'result: failed: wpr -stop exit 1')
                             MustNot = @('result: saved') }
    'trace-start-fails' = @{ Exit = 1
                             Must = @('result: saved trace-', '-mark.etl; recording again failed: wpr -start exit 5') }
    'trace-linked'      = @{ Exit = 1
                             Must = @('Not answering', 'is missing or is a link', 'result: none')
                             MustNot = @('[fake] wpr') }
}

if (-not $Scenario) {
    # Runner: each scenario in its own process, because the scripts call exit.
    $failed = 0
    foreach ($name in $Scenarios.Keys) {
        $exp = $Scenarios[$name]
        $out = & powershell -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -Scenario $name 2>&1 | Out-String
        $code = $LASTEXITCODE
        $problems = @()
        if ($code -ne $exp.Exit) { $problems += "exit $code, expected $($exp.Exit)" }
        foreach ($t in $exp.Must)    { if (-not $out.Contains($t)) { $problems += "missing '$t'" } }
        foreach ($t in $exp.MustNot) { if ($out.Contains($t))      { $problems += "unexpected '$t'" } }
        if ($exp.Count) {
            foreach ($t in $exp.Count.Keys) {
                $n = ([regex]::Matches($out, [regex]::Escape($t))).Count
                if ($n -ne $exp.Count[$t]) { $problems += "'$t' appeared $n time(s), expected $($exp.Count[$t])" }
            }
        }
        if ($exp.Order -and $out -notmatch $exp.Order) { $problems += "wrong order: expected /$($exp.Order)/" }
        if ($problems) {
            $failed++
            Write-Host ("FAIL {0}: {1}" -f $name, ($problems -join '; '))
            Write-Host ($out -replace '(?m)^', '     | ')
        } else {
            Write-Host ("pass {0}" -f $name)
        }
    }
    Write-Host ("{0} of {1} scenarios passed" -f ($Scenarios.Count - $failed), $Scenarios.Count)
    exit [int]($failed -gt 0)
}

# ---- one trace script scenario: a stand-in profile, a fake wpr, then the real script ----

if ($Scenario -like 'trace-*') {
    $root = Join-Path $env:TEMP ("tvos-trace-test-" + [guid]::NewGuid().ToString('N'))
    $profileDir = Join-Path $root 'Mini pc'
    $verbose = Join-Path $profileDir 'AppData\Local\TvLauncher\verbose'
    $traces = Join-Path $verbose 'traces'
    $elsewhere = Join-Path $root 'elsewhere'
    New-Item -ItemType Directory -Force -Path $verbose, $elsewhere | Out-Null
    if ($Scenario -eq 'trace-linked') {
        # The launcher's folder made a junction to another folder: the script must not write through it.
        cmd /c mklink /J "$traces" "$elsewhere" | Out-Null
        if ($LASTEXITCODE -ne 0) { Write-Host 'could not make the test junction'; exit 99 }
    } else {
        New-Item -ItemType Directory -Force -Path $traces | Out-Null
    }
    $request = Join-Path $traces 'request.txt'
    switch ($Scenario) {
        'trace-save'        { [IO.File]::WriteAllText($request, 'quiet-key') }
        'trace-bad-reason'  { [IO.File]::WriteAllText($request, 'mark; calc') }
        'trace-stop-fails'  { [IO.File]::WriteAllText($request, 'black') }
        'trace-start-fails' { [IO.File]::WriteAllText($request, 'mark') }
    }

    $global:T = @{
        StopCode  = $(if ($Scenario -eq 'trace-stop-fails') { 1 } else { 0 })
        StartCode = $(if ($Scenario -eq 'trace-start-fails') { 5 } else { 0 })
    }
    function Fake-Wpr {
        Write-Host ("[fake] wpr {0}" -f ($args -join ' '))
        $code = switch ($args[0]) { '-stop' { $T.StopCode } '-start' { $T.StartCode } default { 0 } }
        [pscustomobject]@{ Code = $code; Text = '' }
    }
    Set-Alias Invoke-Wpr Fake-Wpr

    $mode = if ($Scenario -eq 'trace-start') { @{ Start = $true } } else { @{ Save = $true } }
    & $TraceScript @mode -UserProfile $profileDir
    $code = $LASTEXITCODE

    $result = Join-Path $traces 'last-result.txt'
    if (Test-Path -LiteralPath $result) { Write-Host ("result: {0}" -f [IO.File]::ReadAllText($result)) } else { Write-Host 'result: none' }
    if (-not (Test-Path -LiteralPath $request)) { Write-Host 'request: gone' }
    if (Get-ChildItem -LiteralPath $elsewhere -Force) { Write-Host 'WROTE THROUGH THE JUNCTION' ; $code = 98 }

    if ($Scenario -eq 'trace-linked') { cmd /c rmdir "$traces" | Out-Null }
    Remove-Item -LiteralPath $root -Recurse -Force
    exit $code
}

# ---- one setup scenario: fakes, then run the real script in this scope ----

$env:COMPUTERNAME = if ($Scenario -eq 'wrong-machine') { 'SOME-OTHER-PC' } else { 'NUCBOX_M6ULTRA' }

function New-FakeTask([string]$Arguments) {
    [pscustomobject]@{
        Actions   = @([pscustomobject]@{ Execute = $PowerShellExe; Arguments = $Arguments })
        Principal = [pscustomobject]@{ UserId = 'NUCBOX_M6ULTRA\Mini pc'; RunLevel = 'Highest'; LogonType = 'S4U' }
        Triggers  = @()
    }
}

$global:T = @{
    Admin = $Scenario -ne 'not-admin'
    Tasks = @{}
}
if ($Scenario -in 'undo', 'undo-whatif', 'replaces-one') {
    $T.Tasks['TvLauncherTraceStart'] = New-FakeTask $StartArgs
    # replaces-one: an older Save task that ran another script.
    $T.Tasks['TvLauncherTraceSave'] = New-FakeTask $(if ($Scenario -eq 'replaces-one') { '-File "C:\old\trace.ps1" -Save' } else { $SaveArgs })
}

function Fake-Admin { $T.Admin }
function Fake-Profile { 'C:\Users\Mini pc' }
function Fake-TestPath { $true }
function Fake-GetTask {
    [CmdletBinding()] param($TaskName, $TaskPath)
    $T.Tasks[$TaskName]
}
function Fake-Register {
    [CmdletBinding()] param($TaskName, $TaskPath, $Action, $Principal, $Settings, $Description, [switch]$Force)
    Write-Host ("[fake] Register-ScheduledTask {0}: {1} {2}; {3}, {4}, {5}; 0 triggers" -f $TaskName, $Action.Execute, $Action.Arguments,
        $Principal.UserId, $Principal.LogonType, $Principal.RunLevel)
    $T.Tasks[$TaskName] = [pscustomobject]@{
        Actions   = @([pscustomobject]@{ Execute = $Action.Execute; Arguments = $Action.Arguments })
        Principal = [pscustomobject]@{ UserId = "NUCBOX_M6ULTRA\$($Principal.UserId)"; RunLevel = $Principal.RunLevel; LogonType = $Principal.LogonType }
        Triggers  = @()
    }
}
function Fake-Unregister {
    param($TaskName, $TaskPath, [switch]$Confirm)
    Write-Host ("[fake] Unregister-ScheduledTask {0}" -f $TaskName)
    $T.Tasks.Remove($TaskName)
}
function Fake-NewAction { param($Execute, $Argument) [pscustomobject]@{ Execute = $Execute; Arguments = $Argument } }
function Fake-NewPrincipal { param($UserId, $LogonType, $RunLevel) [pscustomobject]@{ UserId = $UserId; LogonType = $LogonType; RunLevel = $RunLevel } }
function Fake-NewSettings {
    [CmdletBinding()] param([switch]$AllowStartIfOnBatteries, [switch]$DontStopIfGoingOnBatteries, $ExecutionTimeLimit, $MultipleInstances)
    [pscustomobject]@{ ExecutionTimeLimit = $ExecutionTimeLimit; MultipleInstances = $MultipleInstances }
}

Set-Alias Test-Administrator          Fake-Admin
Set-Alias Get-FamilyProfile           Fake-Profile
Set-Alias Test-Path                   Fake-TestPath
Set-Alias Get-ScheduledTask           Fake-GetTask
Set-Alias Register-ScheduledTask      Fake-Register
Set-Alias Unregister-ScheduledTask    Fake-Unregister
Set-Alias New-ScheduledTaskAction     Fake-NewAction
Set-Alias New-ScheduledTaskPrincipal  Fake-NewPrincipal
Set-Alias New-ScheduledTaskSettingsSet Fake-NewSettings

$params = switch ($Scenario) {
    'whatif'       { @{ WhatIf = $true } }
    'undo'         { @{ Undo = $true } }
    'undo-nothing' { @{ Undo = $true } }
    'undo-whatif'  { @{ Undo = $true; WhatIf = $true } }
    default        { @{} }
}

# second-run: a first run makes the tasks (its output hidden), and only the second run is checked.
if ($Scenario -eq 'second-run') {
    & $Setup *> $null
    if ($LASTEXITCODE -ne 0) { Write-Host "the first run failed with exit $LASTEXITCODE"; exit 97 }
}

# Called as its own script (not dot-sourced) so its exit codes behave as they do
# when run with -File; the aliases are still visible in its scope.
& $Setup @params
exit $LASTEXITCODE
