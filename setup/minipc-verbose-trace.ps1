# The two scheduled tasks that keep the TV launcher's Windows trace (the verbose
# log's Trace part), and the folder they save it in, on the mini PC
# (NUCBOX_M6ULTRA).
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
#   TvLauncherTraceSave   verbose-trace.ps1 -Save: saves it to
#                         C:\ProgramData\TvLauncher\traces and starts it again
# Both run C:\Program Files\TvLauncher\trace\verbose-trace.ps1 (deployed with the
# launcher, writable by administrators only), with no trigger of their own, as
# 'Mini pc' whether signed in or not and without a stored password (S4U), so no
# window ever opens on the TV. The profile of 'Mini pc' is fixed in the tasks
# here; the trace script only reads the launcher's request from it.
#
# The tasks write only to C:\ProgramData\TvLauncher\traces (wpr's temporary files
# to its tmp folder), which this script makes and gives to administrators: owner
# Administrators, not inheriting, SYSTEM and Administrators full control, and
# 'Mini pc' only listing it and its folders and reading and deleting its files
# (the launcher reads the answer and deletes old traces). 'Mini pc' can create
# nothing there. The folder above it, C:\ProgramData\TvLauncher, is only checked:
# if anyone but SYSTEM, Administrators or TrustedInstaller owns it or may delete,
# write in or change the permissions of it, this script stops and changes nothing
# (launcher.json lives there; its permissions are the owner's call). When it is
# missing, it is made like the traces folder, without the delete right.
#
# What that protects against: files the launcher writes cannot steer the elevated
# script. It does run with the user's environment block (a task inherits it), so
# it reads no environment variable and sets the module path, TEMP and TMP itself.
# And since 'Mini pc' is an administrator, UAC is not a security boundary here.
#
# -WhatIf  prints what would be created, changed, replaced or removed, and
#          changes nothing.
# -Undo    removes the two tasks; the traces folder and the traces in it stay.
# Re-running is safe: a task or folder that is already as described is left
# alone, and one that differs is set again. Each is read back from Windows after
# it is made.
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
$Traces = 'C:\ProgramData\TvLauncher\traces'
$PowerShell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
$Wpr = Join-Path ([Environment]::SystemDirectory) 'wpr.exe'
$Tasks = [ordered]@{ 'TvLauncherTraceStart' = '-Start'; 'TvLauncherTraceSave' = '-Save' }
$SystemSid = 'S-1-5-18'
$AdminsSid = 'S-1-5-32-544'

function Test-Administrator {
    ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-FamilySid {
    (New-Object Security.Principal.NTAccount($FamilyUser)).Translate([Security.Principal.SecurityIdentifier]).Value
}

# The profile folder of the family account, whoever runs this script.
function Get-FamilyProfile([string]$Sid) {
    $found = Get-CimInstance Win32_UserProfile -Filter "SID='$Sid'"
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
    Write-Host ("The folder {0} and the traces in it are left in place; delete it by hand if they are not wanted." -f $Traces)
    if ($WhatIf) { Write-Host 'Nothing was changed. This was a dry run (-WhatIf).'; exit 0 }
    Write-Host 'DONE'
    exit 0
}

# ---- apply ----

$familySid = Get-FamilySid
$profilePath = Get-FamilyProfile $familySid
if (-not (Test-Path -LiteralPath $TraceScript)) {
    Write-Host ("Warning: {0} is not there (yet); deploy the launcher. The tasks are still created for that path." -f $TraceScript)
}
if (-not (Test-Path -LiteralPath $Wpr)) {
    Write-Host ("Warning: {0} is not there; the tasks will answer that wpr failed." -f $Wpr)
}

# ---- the traces folder ----

function New-Sid([string]$Value) { New-Object Security.Principal.SecurityIdentifier($Value) }

# Owner Administrators, not inheriting, SYSTEM and Administrators full control; 'Mini pc' lists the folder and its
# subfolders (no making files or folders in them) and reads its files, and deletes them too with -FilesDeletable.
function New-AdminsAcl([switch]$FilesDeletable) {
    $acl = New-Object Security.AccessControl.DirectorySecurity
    $acl.SetOwner((New-Sid $AdminsSid))
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($s in $SystemSid, $AdminsSid) {
        $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule((New-Sid $s), 'FullControl', 'ContainerInherit, ObjectInherit', 'None', 'Allow')))
    }
    $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule((New-Sid $familySid), 'ReadAndExecute', 'ContainerInherit', 'None', 'Allow')))
    $fileRights = if ($FilesDeletable) { 'Read, Delete' } else { 'Read' }
    $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule((New-Sid $familySid), $fileRights, 'ObjectInherit', 'InheritOnly', 'Allow')))
    $acl
}

function New-TracesAcl { New-AdminsAcl -FilesDeletable }

# Owner, protection and every rule by SID, as one text to compare.
function Get-AclSummary($Acl) {
    $rules = @($Acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) | ForEach-Object {
        '{0} {1} {2} ({3}; {4}){5}' -f $_.IdentityReference.Value, $_.AccessControlType, $_.FileSystemRights, $_.InheritanceFlags,
            $_.PropagationFlags, $(if ($_.IsInherited) { ' inherited' } else { '' })
    } | Sort-Object)
    'owner {0}, protected {1}: {2}' -f $Acl.GetOwner([Security.Principal.SecurityIdentifier]).Value, $Acl.AreAccessRulesProtected, ($rules -join ', ')
}

function Get-SidName([string]$Sid) {
    try { '{0} ({1})' -f (New-Sid $Sid).Translate([Security.Principal.NTAccount]).Value, $Sid } catch { $Sid }
}

# ---- the folder above it ----

# Whoever may delete, rename or write in C:\ProgramData\TvLauncher could swap the traces folder for a link while a
# task runs. That folder is only checked (the launcher's config, launcher.json, lives there, so its permissions are the
# owner's call), or made when it is missing.
$Parent = Split-Path $Traces -Parent
$TrustedInstallerSid = 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464'
$CreatorOwnerSid = 'S-1-3-0'
# Delete, delete subfolders and files, change permissions, take ownership, create files, create folders, and the
# generic all and generic write rights that hold them.
$RiskyRights = 0x10000 -bor 0x40 -bor 0x40000 -bor 0x80000 -bor 0x2 -bor 0x4 -bor 0x10000000 -bor 0x40000000

# What lets someone other than SYSTEM, Administrators and TrustedInstaller change the folder; nothing when none can.
function Get-ParentProblems($Acl) {
    $owner = $Acl.GetOwner([Security.Principal.SecurityIdentifier]).Value
    if ($owner -notin $AdminsSid, $SystemSid) { 'owned by {0}' -f (Get-SidName $owner) }
    foreach ($rule in $Acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
        $sid = $rule.IdentityReference.Value
        if ("$($rule.AccessControlType)" -ne 'Allow' -or $sid -in $SystemSid, $AdminsSid, $TrustedInstallerSid) { continue }
        # A rule only for what is inside gives nothing on the folder itself. CREATOR OWNER rules give rights only on
        # what someone creates in it, and anyone who could create there is already refused below.
        if ($rule.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly) { continue }
        if ($sid -eq $CreatorOwnerSid) { continue }
        $risky = [int]$rule.FileSystemRights -band $RiskyRights
        if ($risky) { '{0} may {1}' -f (Get-SidName $sid), ([Security.AccessControl.FileSystemRights]$risky) }
    }
}

$changes = 0
$parentItem = Get-Item -LiteralPath $Parent -Force -ErrorAction SilentlyContinue
if ($parentItem) {
    $problems = @()
    if ($parentItem.Attributes -band [IO.FileAttributes]::ReparsePoint) { $problems += 'it is a link (a junction or a symbolic link)' }
    else { $problems += @(Get-ParentProblems (Get-Acl -LiteralPath $Parent)) }
    if ($problems) {
        Write-Host ("{0} can be changed by others than administrators, so the traces folder in it could be swapped for a link while a task writes:" -f $Parent)
        foreach ($p in $problems) { Write-Host ("  {0}" -f $p) }
        Write-Host 'The launcher''s config (launcher.json) is in that folder too, so changing its permissions is the owner''s call.'
        Write-Host 'Nothing was changed.'
        exit 1
    }
    Write-Host ("The folder {0} can be changed by administrators only; good." -f $Parent)
} else {
    $changes++
    $verb = if ($WhatIf) { 'Would' } else { 'Going to' }
    Write-Host ("{0} create the folder {1}:" -f $verb, $Parent)
    Write-Host '  owner Administrators, not inheriting; SYSTEM and Administrators full control;'
    Write-Host ("  '{0}' lists it and its folders and reads its files, nothing more" -f $FamilyUser)
    if (-not $WhatIf) {
        $parentAcl = New-AdminsAcl
        New-Item -ItemType Directory -Path $Parent -Force | Out-Null
        Set-Acl -LiteralPath $Parent -AclObject $parentAcl
        $stored = Get-AclSummary (Get-Acl -LiteralPath $Parent)
        if ($stored -ne (Get-AclSummary $parentAcl)) { throw ("The folder {0} was made but Windows stores other permissions: {1}" -f $Parent, $stored) }
        Write-Host ("  stored: {0}" -f $stored)
    }
}

# ---- the traces folder and its tmp folder ----

$wanted = New-TracesAcl
$wantedText = Get-AclSummary $wanted
$folder = Get-Item -LiteralPath $Traces -Force -ErrorAction SilentlyContinue
if ($folder -and ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    Write-Host ("{0} is a link (a junction or a symbolic link). Remove it and run this again. Nothing was changed." -f $Traces)
    exit 1
}
$folderRight = $folder -and (Get-AclSummary (Get-Acl -LiteralPath $Traces)) -eq $wantedText
# A folder made by someone else may hold links to other files, which new permissions would reach through.
if ($folder -and -not $folderRight -and @(Get-ChildItem -LiteralPath $Traces -Force).Count -gt 0) {
    Write-Host ("{0} exists with other permissions and is not empty. Look at what is in it, remove the folder and run this again. Nothing was changed." -f $Traces)
    exit 1
}
if ($folderRight) {
    Write-Host ("The folder {0} is already set up; unchanged." -f $Traces)
} else {
    $changes++
    $verb = if ($WhatIf) { 'Would' } else { 'Going to' }
    Write-Host ("{0} {1} the folder {2}:" -f $verb, $(if ($folder) { 'set the permissions of' } else { 'create' }), $Traces)
    Write-Host '  owner Administrators, not inheriting; SYSTEM and Administrators full control;'
    Write-Host ("  '{0}' lists it and its folders and reads and deletes its files, nothing more" -f $FamilyUser)
    if (-not $WhatIf) {
        if (-not $folder) { New-Item -ItemType Directory -Path $Traces -Force | Out-Null }
        Set-Acl -LiteralPath $Traces -AclObject $wanted
        # Read it back from Windows: trust the stored permissions, not the success of the call.
        $stored = Get-AclSummary (Get-Acl -LiteralPath $Traces)
        if ($stored -ne $wantedText) { throw ("The folder {0} was set up but Windows stores other permissions: {1}" -f $Traces, $stored) }
        Write-Host ("  stored: {0}" -f $stored)
    }
}

# wpr's temporary files, so they never go to the user's TEMP. It takes the traces folder's permissions.
$Tmp = Join-Path $Traces 'tmp'
$tmpItem = Get-Item -LiteralPath $Tmp -Force -ErrorAction SilentlyContinue
if ($tmpItem -and ($tmpItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    Write-Host ("{0} is a link (a junction or a symbolic link). Remove it and run this again." -f $Tmp)
    exit 1
}
if ($tmpItem) {
    Write-Host ("The folder {0} is already there; unchanged." -f $Tmp)
} else {
    $changes++
    if ($WhatIf) {
        Write-Host ("Would create the folder {0} for wpr's temporary files, with the traces folder's permissions." -f $Tmp)
    } else {
        Write-Host ("Creating the folder {0} for wpr's temporary files, with the traces folder's permissions." -f $Tmp)
        New-Item -ItemType Directory -Path $Tmp -Force | Out-Null
    }
}

# ---- the tasks ----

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
    Write-Host ("Nothing was changed. This was a dry run (-WhatIf): {0} item(s) would change." -f $changes)
    exit 0
}
Write-Host ("{0} item(s) changed." -f $changes)
Write-Host 'DONE'
exit 0
