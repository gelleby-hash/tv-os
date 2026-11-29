# The two scheduled tasks that keep the TV launcher's Windows trace (the verbose
# log's Trace part), on the mini PC (NUCBOX_M6ULTRA).
#
# Run ON THE MINI PC in an elevated Windows PowerShell (or over ssh tvbox, which
# is an admin session), after the launcher is deployed. Look at the dry run first:
#   powershell -ExecutionPolicy Bypass -File .\minipc-verbose-trace.ps1 -WhatIf
#   powershell -ExecutionPolicy Bypass -File .\minipc-verbose-trace.ps1
#   powershell -ExecutionPolicy Bypass -File .\minipc-verbose-trace.ps1 -Undo
#
# Windows Performance Recorder needs administrator rights and the launcher runs
# without them, so the recording is done by two tasks for 'Mini pc' that run
# with highest privileges, and the launcher only starts them (schtasks /run,
# which a user may do for a task of their own):
#   TvLauncherTraceStart  verbose-trace.ps1 -Start: a recording kept in memory,
#                         started by the launcher at its start while Trace is on
#   TvLauncherTraceSave   verbose-trace.ps1 -Save: saves it to the launcher's
#                         verbose\traces folder and starts it again
# Both run C:\Program Files\TvLauncher\trace\verbose-trace.ps1 (deployed with the
# launcher, writable by administrators only), with no trigger of their own, as
# 'Mini pc' whether signed in or not and without a stored password (S4U), so no
# window ever opens on the TV. The traces folder is fixed here from the profile
# of 'Mini pc'; the script never takes a folder from the launcher.
#
# -WhatIf  prints what would be created, replaced or removed, and changes nothing.
# -Undo    removes the two tasks (nothing else is touched).
# Re-running is safe: a task that is already as described is left alone, and one
# that differs is replaced. Each task is read back from Windows after it is made.
#
# Tested against a simulated Task Scheduler with test-minipc-verbose-trace.ps1.

param(
    [switch]$Undo,
    [switch]$WhatIf
)

$ErrorActionPreference = 'Stop'
$ExpectedComputer = 'NUCBOX_M6ULTRA'
$FamilyUser = 'Mini pc'
$TraceScript = 'C:\Program Files\TvLauncher\trace\verbose-trace.ps1'
$PowerShell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$Wpr = Join-Path $env:SystemRoot 'System32\wpr.exe'
$Tasks = [ordered]@{ 'TvLauncherTraceStart' = '-Start'; 'TvLauncherTraceSave' = '-Save' }

function Test-Administrator {
    ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# The profile folder of the family account, whoever runs this script.
function Get-FamilyProfile {
    $sid = (New-Object Security.Principal.NTAccount($FamilyUser)).Translate([Security.Principal.SecurityIdentifier]).Value
    $found = Get-CimInstance Win32_UserProfile -Filter "SID='$sid'"
    if (-not $found) { throw "'$FamilyUser' has no profile on this PC yet; sign in as '$FamilyUser' once, then run this again." }
    $found.LocalPath
}

if (-not (Test-Administrator)) {
    Write-Host 'Run this in an elevated (Admin) PowerShell window.'
    exit 1
}
if ($env:COMPUTERNAME -ne $ExpectedComputer) {
    Write-Host ("This script is for the mini PC ({0}); this is {1}. Nothing was changed." -f $ExpectedComputer, $env:COMPUTERNAME)
    exit 1
}

# ---- undo ----

if ($Undo) {
    foreach ($name in $Tasks.Keys) {
        if (-not (Get-ScheduledTask -TaskName $name -TaskPath '\' -ErrorAction SilentlyContinue)) {
            Write-Host ("There is no task named '{0}'; nothing to remove." -f $name)
        } elseif ($WhatIf) {
            Write-Host ("Would remove the task '{0}'." -f $name)
        } else {
            Write-Host ("Removing the task '{0}'." -f $name)
            Unregister-ScheduledTask -TaskName $name -TaskPath '\' -Confirm:$false
            if (Get-ScheduledTask -TaskName $name -TaskPath '\' -ErrorAction SilentlyContinue) { throw "The task '$name' is still there after removing it." }
        }
    }
    if ($WhatIf) { Write-Host 'Nothing was changed. This was a dry run (-WhatIf).'; exit 0 }
    Write-Host 'DONE'
    exit 0
}

# ---- apply ----

$profilePath = Get-FamilyProfile
if (-not (Test-Path -LiteralPath $TraceScript)) {
    Write-Host ("Warning: {0} is not there (yet); deploy the launcher. The tasks are still created for that path." -f $TraceScript)
}
if (-not (Test-Path -LiteralPath $Wpr)) {
    Write-Host ("Warning: {0} is not there; the tasks will answer that wpr failed." -f $Wpr)
}

function Get-Arguments([string]$Switch) {
    '-NoProfile -ExecutionPolicy Bypass -File "{0}" {1} -UserProfile "{2}"' -f $TraceScript, $Switch, $profilePath
}

# What differs between a task in Windows and the one described here; nothing when it is right.
function Get-Differences($Task, [string]$Arguments) {
    $actions = @($Task.Actions)
    if ($actions.Count -ne 1) { "{0} actions" -f $actions.Count }
    elseif ($actions[0].Execute -ne $PowerShell -or $actions[0].Arguments -ne $Arguments) {
        "runs {0} {1}" -f $actions[0].Execute, $actions[0].Arguments
    }
    if ((("$($Task.Principal.UserId)") -split '\\')[-1] -ne $FamilyUser) { "runs as {0}" -f $Task.Principal.UserId }
    if ("$($Task.Principal.RunLevel)" -ne 'Highest') { "run level {0}" -f $Task.Principal.RunLevel }
    if ("$($Task.Principal.LogonType)" -ne 'S4U') { "logon type {0}" -f $Task.Principal.LogonType }
    if (@($Task.Triggers | Where-Object { $_ }).Count -ne 0) { "{0} trigger(s)" -f @($Task.Triggers).Count }
}

$changes = 0
foreach ($name in $Tasks.Keys) {
    $arguments = Get-Arguments $Tasks[$name]
    $existing = Get-ScheduledTask -TaskName $name -TaskPath '\' -ErrorAction SilentlyContinue
    $differences = if ($existing) { @(Get-Differences $existing $arguments) } else { @() }
    if ($existing -and -not $differences) {
        Write-Host ("The task '{0}' is already set up; unchanged." -f $name)
        continue
    }
    $changes++
    $verb = if ($WhatIf) { 'Would' } else { 'Going to' }
    if ($existing) {
        Write-Host ("{0} replace the task '{1}' ({2}):" -f $verb, $name, ($differences -join '; '))
    } else {
        Write-Host ("{0} create the task '{1}':" -f $verb, $name)
    }
    Write-Host ("  runs {0} {1}" -f $PowerShell, $arguments)
    Write-Host ("  as '{0}', highest privileges, whether signed in or not, no stored password (S4U)" -f $FamilyUser)
    Write-Host '  no trigger (the launcher starts it); at most 5 minutes; a second start while one runs is ignored'
    if ($WhatIf) { continue }

    $action = New-ScheduledTaskAction -Execute $PowerShell -Argument $arguments
    $principal = New-ScheduledTaskPrincipal -UserId $FamilyUser -LogonType S4U -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
        -ExecutionTimeLimit (New-TimeSpan -Minutes 5) -MultipleInstances IgnoreNew
    Register-ScheduledTask -TaskName $name -TaskPath '\' -Action $action -Principal $principal -Settings $settings `
        -Description 'TV launcher verbose log: Windows trace (setup\minipc-verbose-trace.ps1)' -Force | Out-Null

    # Read it back from Windows: trust the stored task, not the success of the call.
    $stored = Get-ScheduledTask -TaskName $name -TaskPath '\' -ErrorAction SilentlyContinue
    if (-not $stored) { throw "The task '$name' does not exist after creating it." }
    $wrong = @(Get-Differences $stored $arguments)
    if ($wrong) { throw ("The task '{0}' was created but Windows stores something different: {1}." -f $name, ($wrong -join '; ')) }
    Write-Host ("  stored: '{0}' as {1}, run level {2}, logon type {3}" -f $name, $stored.Principal.UserId, $stored.Principal.RunLevel, $stored.Principal.LogonType)
}

if ($WhatIf) {
    Write-Host ("Nothing was changed. This was a dry run (-WhatIf): {0} task(s) would change." -f $changes)
    exit 0
}
Write-Host ("{0} task(s) changed." -f $changes)
Write-Host 'DONE'
exit 0
