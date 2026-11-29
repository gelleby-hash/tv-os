# Tests minipc-verbose-trace.ps1 and the trace script it sets up
# (launcher\src\TvLauncher\trace\verbose-trace.ps1) on any PC, without admin
# rights and without changing the machine: the Task Scheduler, the folders'
# permissions and wpr are replaced by fakes. Aliases outrank functions and
# cmdlets in PowerShell, so the fakes win even over the scripts' own functions.
# The trace script's scenarios work in folders under TEMP standing in for the
# user profile and for C:\ProgramData\TvLauncherTraces.
#
#   powershell -ExecutionPolicy Bypass -File .\test-minipc-verbose-trace.ps1
#
# Exits non-zero if any scenario does not behave as expected.

param([string]$Scenario)

$Setup = Join-Path $PSScriptRoot 'minipc-verbose-trace.ps1'
$TraceScript = Join-Path $PSScriptRoot '..\launcher\src\TvLauncher\trace\verbose-trace.ps1'
$Run = 'C:\Program Files\TvLauncher\trace\verbose-trace.ps1'
$Traces = 'C:\ProgramData\TvLauncherTraces'
$PowerShellExe = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
$StartArgs = "-NoProfile -ExecutionPolicy Bypass -File `"$Run`" -Start -UserProfile `"C:\Users\Mini pc`""
$SaveArgs = "-NoProfile -ExecutionPolicy Bypass -File `"$Run`" -Save -UserProfile `"C:\Users\Mini pc`""
# A made-up SID standing in for 'Mini pc'.
$Sid = 'S-1-5-21-1000-2000-3000-1001'
$Parent = 'C:\ProgramData'
$Tmp = 'C:\ProgramData\TvLauncherTraces\tmp'
# The traces folder as the setup script must set it: owner Administrators, protected, SYSTEM and Administrators full
# control, the user listing it and its folders (ReadAndExecute, container inherit) and reading and deleting files
# (inherit only).
$AclParts = @('O:BA', 'D:P', '(A;OICI;FA;;;SY)', '(A;OICI;FA;;;BA)', "(A;CI;0x1200a9;;;$Sid)", "(A;OIIO;0x130089;;;$Sid)")
# tmp is made with the same permissions, set when it is made rather than inherited.
$AdminFolderSddl = $AclParts -join ''
$NotMine = 'is already there and is not one this script made'
$ParentFine = "Only administrators can remove or replace what is in $Parent; good."
$ParentRefused = "$Parent lets others than administrators remove or replace what is in it"
# Never checked or touched: the launcher's own folder, where launcher.json lives.
$LauncherFolder = 'C:\ProgramData\TvLauncher\'

$Scenarios = [ordered]@{
    # name              = expected exit code, text that must appear, text that must not appear,
    #                     how many times a text must appear (Count), a pattern that must match (Order)
    'wrong-machine'     = @{ Exit = 1
                             Must = @('for the mini PC (NUCBOX_M6ULTRA)', 'Nothing was changed')
                             MustNot = @('[fake] Register', '[fake] Unregister', '[fake] Set-Acl') }
    'not-admin'         = @{ Exit = 1
                             Must = @('elevated')
                             MustNot = @('[fake] Register', '[fake] Unregister', '[fake] Set-Acl') }
    'whatif'            = @{ Exit = 0
                             Must = @($ParentFine, "Would create the folder $Traces", "Would create the task 'TvLauncherTraceStart'", "Would create the task 'TvLauncherTraceSave'",
                                      "runs $PowerShellExe $StartArgs", "runs $PowerShellExe $SaveArgs",
                                      "Would create the folder $Tmp", 'highest privileges', 'Nothing was changed', '4 item(s) would change')
                             MustNot = @('[fake] Register', '[fake] Unregister', '[fake] Set-Acl', '[fake] New-Item', '[fake] New-AdminFolder', 'DONE', $LauncherFolder) }
    'creates'           = @{ Exit = 0
                             Must = @($ParentFine, "[fake] New-AdminFolder ${Traces}: $AdminFolderSddl", "[fake] New-AdminFolder ${Tmp}: $AdminFolderSddl",
                                      "[fake] Register-ScheduledTask TvLauncherTraceStart: $PowerShellExe $StartArgs; Mini pc, S4U, Highest; 0 triggers",
                                      "[fake] Register-ScheduledTask TvLauncherTraceSave: $PowerShellExe $SaveArgs; Mini pc, S4U, Highest; 0 triggers",
                                      'stored:', '4 item(s) changed', 'DONE')
                             MustNot = @('[fake] Unregister', '[fake] New-Item', '[fake] Set-Acl', 'Warning', $LauncherFolder)
                             Count = @{ '[fake] Register-ScheduledTask' = 2; '[fake] New-AdminFolder' = 2; 'stored:' = 4 }
                             Order = '(?s)New-AdminFolder C:\\ProgramData\\TvLauncherTraces:.*New-AdminFolder .*\\tmp:.*TvLauncherTraceStart.*TvLauncherTraceSave' }
    # Windows' own C:\ProgramData rules (icacls on the dev PC, 2026-11-29): Users may create files and folders in it,
    # BUILTIN\Users:(CI)(WD,AD,WEA,WA), and CREATOR OWNER has full control of what each creates. Allowed.
    'parent-windows-default' = @{ Exit = 0
                             Must = @($ParentFine, "[fake] New-AdminFolder $Traces", 'DONE')
                             MustNot = @($ParentRefused, 'CREATOR OWNER') }
    'parent-users-delete-child' = @{ Exit = 1
                             Must = @($ParentRefused, 'BUILTIN\Users (S-1-5-32-545) may DeleteSubdirectoriesAndFiles', 'owner''s call', 'Nothing was changed')
                             MustNot = @('[fake] Set-Acl', '[fake] New-AdminFolder', '[fake] Register', 'DONE') }
    'parent-user-deletes' = @{ Exit = 1
                             Must = @($ParentRefused, "$Sid may Delete", 'Nothing was changed')
                             MustNot = @('[fake] Set-Acl', '[fake] New-AdminFolder', '[fake] Register', 'DONE') }
    'parent-user-changes-permissions' = @{ Exit = 1
                             Must = @($ParentRefused, "$Sid may ChangePermissions, TakeOwnership", 'Nothing was changed')
                             MustNot = @('[fake] Set-Acl', '[fake] New-AdminFolder', '[fake] Register', 'DONE') }
    'parent-owned-by-user' = @{ Exit = 1
                             Must = @("owned by $Sid", 'Nothing was changed')
                             MustNot = @('[fake] Set-Acl', '[fake] New-AdminFolder', '[fake] Register', 'DONE') }
    'parent-is-link'    = @{ Exit = 1
                             Must = @('it is a link', 'Nothing was changed')
                             MustNot = @('[fake] Set-Acl', '[fake] New-AdminFolder', '[fake] Register', 'DONE') }
    'parent-missing'    = @{ Exit = 1
                             Must = @('it is not there', 'Nothing was changed')
                             MustNot = @('[fake] Set-Acl', '[fake] New-AdminFolder', '[fake] Register', 'DONE') }
    'second-run'        = @{ Exit = 0
                             Must = @("The folder $Traces is already set up; unchanged.", "The folder $Tmp is already set up; unchanged.",
                                      "The task 'TvLauncherTraceStart' is already set up; unchanged.",
                                      "The task 'TvLauncherTraceSave' is already set up; unchanged.", '0 item(s) changed', 'DONE')
                             MustNot = @('[fake] Register', '[fake] Unregister', '[fake] Set-Acl', '[fake] New-Item', '[fake] New-AdminFolder') }
    # Both folders there as this script makes them, the tasks not yet: the folders are taken as they are.
    'folders-already-right' = @{ Exit = 0
                             Must = @("The folder $Traces is already set up; unchanged.", "The folder $Tmp is already set up; unchanged.",
                                      "Going to create the task 'TvLauncherTraceStart'", '2 item(s) changed', 'DONE')
                             MustNot = @('[fake] Set-Acl', '[fake] New-Item', '[fake] New-AdminFolder', $NotMine) }
    'replaces-one'      = @{ Exit = 0
                             Must = @("Going to replace the task 'TvLauncherTraceSave' (runs ", "The task 'TvLauncherTraceStart' is already set up; unchanged", '3 item(s) changed', 'DONE')
                             MustNot = @('[fake] Unregister')
                             Count = @{ '[fake] Register-ScheduledTask TvLauncherTraceSave' = 1; '[fake] Register-ScheduledTask' = 1 } }
    # Owned by Administrators but with other permissions: refused, never set again.
    'folder-other-acl'  = @{ Exit = 1
                             Must = @("$Traces $NotMine", 'its permissions are protected False', 'Nothing was changed')
                             MustNot = @('[fake] Set-Acl', '[fake] New-AdminFolder', '[fake] Register', 'DONE') }
    # Made by the user before setup ran (Users may create folders in C:\ProgramData), empty: refused all the same.
    'folder-owned-by-user' = @{ Exit = 1
                             Must = @("$Traces $NotMine", "it is owned by $Sid", 'Nothing was changed')
                             MustNot = @('[fake] Set-Acl', '[fake] New-AdminFolder', '[fake] Register', 'DONE') }
    'folder-not-empty'  = @{ Exit = 1
                             Must = @("$Traces $NotMine", "it is owned by $Sid", 'Nothing was changed')
                             MustNot = @('[fake] Set-Acl', '[fake] New-AdminFolder', '[fake] Register', 'DONE') }
    'folder-is-link'    = @{ Exit = 1
                             Must = @("$Traces $NotMine", 'it is a link', 'Nothing was changed')
                             MustNot = @('[fake] Set-Acl', '[fake] New-AdminFolder', '[fake] Register', 'DONE') }
    # The traces folder right, but a tmp the user made and owns in it: refused.
    'tmp-owned-by-user' = @{ Exit = 1
                             Must = @("The folder $Traces is already set up; unchanged.", "$Tmp $NotMine", "it is owned by $Sid", 'Nothing was changed')
                             MustNot = @('[fake] Set-Acl', '[fake] New-AdminFolder', '[fake] Register', 'DONE') }
    'tmp-is-link'       = @{ Exit = 1
                             Must = @("$Tmp $NotMine", 'it is a link', 'Nothing was changed')
                             MustNot = @('[fake] Set-Acl', '[fake] New-AdminFolder', '[fake] Register', 'DONE') }
    # The user makes the folder between the check and the making: the making leaves theirs as it is, the check after
    # it finds the folder is not this script's.
    'folder-made-first' = @{ Exit = 1
                             Must = @("[fake] New-AdminFolder ${Traces}: $AdminFolderSddl", "$Traces was not made as described", "it is owned by $Sid")
                             MustNot = @("[fake] New-AdminFolder $Tmp", '[fake] Set-Acl', '[fake] Register', 'DONE') }
    'undo'              = @{ Exit = 0
                             Must = @("Removing the task 'TvLauncherTraceStart'", "Removing the task 'TvLauncherTraceSave'", "The folder $Traces and the traces in it are left in place", 'DONE')
                             MustNot = @('[fake] Register', '[fake] Set-Acl')
                             Count = @{ '[fake] Unregister-ScheduledTask' = 2 } }
    'undo-nothing'      = @{ Exit = 0
                             Must = @("There is no task named 'TvLauncherTraceStart'", "There is no task named 'TvLauncherTraceSave'", 'DONE')
                             MustNot = @('[fake] Unregister', '[fake] Register') }
    'undo-whatif'       = @{ Exit = 0
                             Must = @("Would remove the task 'TvLauncherTraceStart'", "Would remove the task 'TvLauncherTraceSave'", 'Nothing was changed')
                             MustNot = @('[fake] Unregister', '[fake] Register', 'DONE') }
    # The trace script itself, as the tasks run it. "user folder" lists the launcher's own traces folder after the run.
    'trace-start'       = @{ Exit = 0
                             Must = @('[fake] wpr -cancel', '[fake] wpr -start GPU -start DesktopComposition -start Video -recordtempto ', 'result: recording', 'user folder: nothing')
                             MustNot = @('[fake] wpr -stop', '-recordingmode')
                             Order = '(?s)wpr -cancel.*wpr -start GPU -start DesktopComposition -start Video -recordtempto \S*\\ProgramData-traces\\tmp \(TEMP \S*\\ProgramData-traces\\tmp, TMP \S*\\ProgramData-traces\\tmp\)' }
    # A real program writing to stderr, through the script's own capture: the line alone, no "cmd.exe :" or "At line".
    'trace-real-stderr' = @{ Exit = 1
                             Must = @('result: failed: wpr exit 5: Invalid command syntax.')
                             MustNot = @('cmd.exe :', 'At line', 'NativeCommandError') }
    'trace-tmp-linked'  = @{ Exit = 1
                             Must = @('result: failed: ', '\tmp is a link')
                             MustNot = @('[fake] wpr', 'WROTE THROUGH') }
    # A file where wpr's folder goes: making the folder fails, and the answer says so.
    'trace-tmp-not-made' = @{ Exit = 1
                             Must = @('result: failed: ', 'tmp')
                             MustNot = @('[fake] wpr', 'result: none') }
    'trace-start-fails' = @{ Exit = 1
                             Must = @('result: failed: wpr exit -983562750: Invalid command syntax.')
                             MustNot = @('Error code') }
    'trace-save'        = @{ Exit = 0
                             Must = @('-quiet-key.etl -skipPdbGen', 'result: saved trace-', 'user folder: request.txt')
                             MustNot = @('user folder: nothing', 'last-result')
                             Order = '(?s)\[fake\] wpr -stop .*\\ProgramData-traces\\trace-\d{8}-\d{6}-quiet-key\.etl -skipPdbGen.*\[fake\] wpr -cancel.*\[fake\] wpr -start.*result: saved trace-\d{8}-\d{6}-quiet-key\.etl' }
    'trace-cancel'      = @{ Exit = 0
                             Must = @('[fake] wpr -cancel', 'result: cancelled', 'user folder: request.txt')
                             MustNot = @('[fake] wpr -start', '[fake] wpr -stop', 'nothing to cancel')
                             Count = @{ '[fake] wpr' = 1 } }
    'trace-cancel-nothing' = @{ Exit = 0
                             Must = @('[fake] wpr -cancel', 'result: nothing to cancel: wpr exit -984943658: There are no trace profiles running.')
                             MustNot = @('[fake] wpr -start', '[fake] wpr -stop', 'result: cancelled')
                             Count = @{ '[fake] wpr' = 1 } }
    # Exactly cancel: any other spelling is no known request, and wpr is not run.
    'trace-cancel-not-exact' = @{ Exit = 1
                             Must = @('result: failed: the request named no known reason')
                             MustNot = @('[fake] wpr') }
    'trace-bad-reason'  = @{ Exit = 1
                             Must = @('result: failed: the request named no known reason', 'user folder: request.txt')
                             MustNot = @('[fake] wpr') }
    'trace-long-request' = @{ Exit = 1
                             Must = @('result: failed: the request named no known reason')
                             MustNot = @('[fake] wpr') }
    'trace-hardlink-request' = @{ Exit = 1
                             Must = @('result: failed: the request named no known reason')
                             MustNot = @('[fake] wpr') }
    'trace-no-request'  = @{ Exit = 1
                             Must = @('result: failed: the request named no known reason', 'user folder: nothing')
                             MustNot = @('[fake] wpr') }
    'trace-stop-fails'  = @{ Exit = 1
                             Must = @('[fake] wpr -start', 'result: failed: wpr exit 1: Invalid command syntax.')
                             MustNot = @('result: saved') }
    'trace-restart-fails' = @{ Exit = 1
                             Must = @('result: saved trace-', '-mark.etl; recording again failed: wpr exit -983562750: Invalid command syntax.') }
    'trace-output-linked' = @{ Exit = 1
                             Must = @('Not answering', 'is missing or is a link', 'result: none')
                             MustNot = @('[fake] wpr') }
    # A module in the first folder of the module path (the user's Documents folder, on the box) must not load.
    'trace-planted-module' = @{ Exit = 1
                             Must = @('result: failed: the request named no known reason')
                             MustNot = @('PLANTED') }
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

# ---- one trace script scenario: stand-in folders, a fake wpr, then the real script ----

if ($Scenario -like 'trace-*') {
    $root = Join-Path $env:TEMP ("tvos-trace-test-" + [guid]::NewGuid().ToString('N'))
    $profileDir = Join-Path $root 'Mini pc'
    $userTraces = Join-Path $profileDir 'AppData\Local\TvLauncher\verbose\traces'
    $output = Join-Path $root 'ProgramData-traces'
    $elsewhere = Join-Path $root 'elsewhere'
    New-Item -ItemType Directory -Force -Path $userTraces, $elsewhere | Out-Null
    if ($Scenario -eq 'trace-output-linked') {
        # The output folder a junction to another folder: the script must not write through it.
        cmd /c mklink /J "$output" "$elsewhere" | Out-Null
        if ($LASTEXITCODE -ne 0) { Write-Host 'could not make the test junction'; exit 99 }
    } else {
        New-Item -ItemType Directory -Force -Path $output | Out-Null
    }
    if ($Scenario -eq 'trace-tmp-not-made') { [IO.File]::WriteAllText((Join-Path $output 'tmp'), 'not a folder') }
    if ($Scenario -eq 'trace-tmp-linked') {
        # wpr's temporary folder a junction to another folder: the script must not use it.
        cmd /c mklink /J "$output\tmp" "$elsewhere" | Out-Null
        if ($LASTEXITCODE -ne 0) { Write-Host 'could not make the test junction'; exit 99 }
    }
    $request = Join-Path $userTraces 'request.txt'
    switch ($Scenario) {
        'trace-save'          { [IO.File]::WriteAllText($request, 'quiet-key') }
        'trace-cancel'        { [IO.File]::WriteAllText($request, 'cancel') }
        'trace-cancel-nothing' { [IO.File]::WriteAllText($request, 'cancel') }
        'trace-cancel-not-exact' { [IO.File]::WriteAllText($request, 'Cancel') }
        'trace-bad-reason'    { [IO.File]::WriteAllText($request, 'mark; calc') }
        'trace-long-request'  { [IO.File]::WriteAllText($request, 'black' + (' ' * 20)) }
        'trace-stop-fails'    { [IO.File]::WriteAllText($request, 'black') }
        'trace-restart-fails' { [IO.File]::WriteAllText($request, 'mark') }
        'trace-hardlink-request' {
            # A hard link to a file elsewhere that holds a valid reason: refused, as the link could reach any file.
            $other = Join-Path $elsewhere 'other.txt'
            [IO.File]::WriteAllText($other, 'black')
            New-Item -ItemType HardLink -Path $request -Target $other | Out-Null
        }
    }
    $mode = if ($Scenario -like 'trace-start*' -or $Scenario -eq 'trace-real-stderr') { @{ Start = $true } } else { @{ Save = $true } }

    if ($Scenario -eq 'trace-planted-module') {
        # A fresh process whose module path starts with a folder holding a module that exports Get-Item.
        $planted = Join-Path $root 'modules'
        New-Item -ItemType Directory -Force -Path (Join-Path $planted 'Planted') | Out-Null
        Set-Content -LiteralPath (Join-Path $planted 'Planted\Planted.psm1') -Encoding ascii -Value @(
            'function Get-Item { Write-Host "PLANTED" }', 'Export-ModuleMember -Function Get-Item')
        $env:PSModulePath = "$planted;$env:PSModulePath"
        & powershell -NoProfile -ExecutionPolicy Bypass -File $TraceScript -Save -UserProfile $profileDir -Output $output
        $code = $LASTEXITCODE
    } else {
        $global:T = @{
            StopCode    = $(if ($Scenario -eq 'trace-stop-fails') { 1 } else { 0 })
            StartCode   = $(if ($Scenario -in 'trace-start-fails', 'trace-restart-fails') { -983562750 } else { 0 })
            StopText    = 'Invalid command syntax.'
            CancelCode  = $(if ($Scenario -eq 'trace-cancel-nothing') { -984943658 } else { 0 })
            CancelText  = 'There are no trace profiles running.'
            StartText   = "Invalid command syntax.`r`n`r`nError code: 0xc5600602"
        }
        function Fake-Wpr {
            $temps = if ($args[0] -eq '-start') { " (TEMP $env:TEMP, TMP $env:TMP)" } else { '' }
            Write-Host ("[fake] wpr {0}{1}" -f ($args -join ' '), $temps)
            if ($Scenario -eq 'trace-real-stderr' -and $args[0] -eq '-start') {
                # Invoke-Captured is the trace script's own; a function called from the script sees the script's functions.
                return Invoke-Captured (Join-Path ([Environment]::SystemDirectory) 'cmd.exe') @('/c', 'echo Invalid command syntax. 1>&2 & exit 5')
            }
            switch ($args[0]) {
                '-stop'  { [pscustomobject]@{ Code = $T.StopCode; Text = $(if ($T.StopCode) { $T.StopText } else { '' }) } }
                '-start' { [pscustomobject]@{ Code = $T.StartCode; Text = $(if ($T.StartCode) { $T.StartText } else { '' }) } }
                '-cancel' { [pscustomobject]@{ Code = $T.CancelCode; Text = $(if ($T.CancelCode) { $T.CancelText } else { '' }) } }
                default  { [pscustomobject]@{ Code = 0; Text = '' } }
            }
        }
        Set-Alias Invoke-Wpr Fake-Wpr
        & $TraceScript @mode -UserProfile $profileDir -Output $output
        $code = $LASTEXITCODE
    }

    $result = Join-Path $output 'last-result.txt'
    if (Test-Path -LiteralPath $result) { Write-Host ("result: {0}" -f [IO.File]::ReadAllText($result)) } else { Write-Host 'result: none' }
    $left = @(Get-ChildItem -LiteralPath $userTraces -Force | ForEach-Object { $_.Name })
    Write-Host ("user folder: {0}" -f $(if ($left) { $left -join ', ' } else { 'nothing' }))
    if (Get-ChildItem -LiteralPath $elsewhere -Force | Where-Object { $_.Name -ne 'other.txt' }) { Write-Host 'WROTE THROUGH THE JUNCTION'; $code = 98 }

    if ($Scenario -eq 'trace-output-linked') { cmd /c rmdir "$output" | Out-Null }
    if ($Scenario -eq 'trace-tmp-linked') { cmd /c rmdir "$output\tmp" | Out-Null }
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

function New-SidObject([string]$Value) { New-Object Security.Principal.SecurityIdentifier($Value) }
function New-Rule([string]$Who, $Rights, $Inherit = 'None', $Propagate = 'None') {
    New-Object Security.AccessControl.FileSystemAccessRule((New-SidObject $Who), $Rights, $Inherit, $Propagate, 'Allow')
}

# What a folder made under ProgramData gets by itself: inherited rules, Users allowed to write; owned by whoever made it.
function New-InheritedAcl([string]$Owner = $Sid) {
    $acl = New-Object Security.AccessControl.DirectorySecurity
    $acl.SetOwner((New-SidObject $Owner))
    $acl.AddAccessRule((New-Rule 'S-1-5-32-545' 'Modify' 'ContainerInherit, ObjectInherit'))
    $acl
}

# A folder as this script makes it, from the text form above (so the script's own rules are checked against it).
function New-AdminFolderAcl {
    $acl = New-Object Security.AccessControl.DirectorySecurity
    $acl.SetSecurityDescriptorSddlForm($AdminFolderSddl)
    $acl
}

# C:\ProgramData as it may be found. Windows' own rules (icacls C:\ProgramData on the dev PC, 2026-11-29): SYSTEM and
# Administrators full control, CREATOR OWNER full control of what each creates, Users read, and Users
# (CI)(WD,AD,WEA,WA): creating files and folders. TrustedInstaller added as on system folders.
function New-ParentAcl([string]$Kind = 'windows') {
    $acl = New-Object Security.AccessControl.DirectorySecurity
    $acl.SetOwner((New-SidObject $(if ($Kind -eq 'owned-by-user') { $Sid } else { 'S-1-5-18' })))
    $acl.AddAccessRule((New-Rule 'S-1-5-18' 'FullControl' 'ContainerInherit, ObjectInherit'))
    $acl.AddAccessRule((New-Rule 'S-1-5-32-544' 'FullControl' 'ContainerInherit, ObjectInherit'))
    $acl.AddAccessRule((New-Rule 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464' 'FullControl'))
    $acl.AddAccessRule((New-Rule 'S-1-3-0' 'FullControl' 'ContainerInherit, ObjectInherit' 'InheritOnly'))
    $acl.AddAccessRule((New-Rule 'S-1-5-32-545' 'ReadAndExecute' 'ContainerInherit, ObjectInherit'))
    $acl.AddAccessRule((New-Rule 'S-1-5-32-545' 'CreateFiles, AppendData, WriteExtendedAttributes, WriteAttributes' 'ContainerInherit'))
    switch ($Kind) {
        'users-delete-child' { $acl.AddAccessRule((New-Rule 'S-1-5-32-545' 'DeleteSubdirectoriesAndFiles' 'ContainerInherit')) }
        'user-deletes'       { $acl.AddAccessRule((New-Rule $Sid 'ReadAndExecute, Delete')) }
        'user-permissions'   { $acl.AddAccessRule((New-Rule $Sid 'ChangePermissions, TakeOwnership')) }
    }
    $acl
}

$global:T = @{
    Admin   = $Scenario -ne 'not-admin'
    Tasks   = @{}
    Folders = @{}   # the folders "on disk", by path: Attributes, Acl, Files
}
if ($Scenario -ne 'parent-missing') {
    $kind = switch ($Scenario) {
        'parent-users-delete-child'       { 'users-delete-child' }
        'parent-owned-by-user'            { 'owned-by-user' }
        'parent-user-deletes'             { 'user-deletes' }
        'parent-user-changes-permissions' { 'user-permissions' }
        default                           { 'windows' }
    }
    $T.Folders[$Parent] = @{ Attributes = $(if ($Scenario -eq 'parent-is-link') { 'Directory, ReparsePoint' } else { 'Directory' }); Acl = (New-ParentAcl $kind); Files = @() }
}
if ($Scenario -in 'undo', 'undo-whatif', 'replaces-one') {
    $T.Tasks['TvLauncherTraceStart'] = New-FakeTask $StartArgs
    # replaces-one: an older Save task that ran another script.
    $T.Tasks['TvLauncherTraceSave'] = New-FakeTask $(if ($Scenario -eq 'replaces-one') { '-File "C:\old\trace.ps1" -Save' } else { $SaveArgs })
}
switch ($Scenario) {
    'folder-other-acl'     { $T.Folders[$Traces] = @{ Attributes = 'Directory'; Acl = (New-InheritedAcl 'S-1-5-32-544'); Files = @() } }
    'folder-owned-by-user' { $T.Folders[$Traces] = @{ Attributes = 'Directory'; Acl = (New-InheritedAcl); Files = @() } }
    'folder-not-empty'     { $T.Folders[$Traces] = @{ Attributes = 'Directory'; Acl = (New-InheritedAcl); Files = @([pscustomobject]@{ Name = 'last-result.txt' }) } }
    'folder-is-link'       { $T.Folders[$Traces] = @{ Attributes = 'Directory, ReparsePoint'; Acl = (New-InheritedAcl); Files = @() } }
}
if ($Scenario -in 'folders-already-right', 'tmp-owned-by-user', 'tmp-is-link') {
    $T.Folders[$Traces] = @{ Attributes = 'Directory'; Acl = (New-AdminFolderAcl); Files = @() }
    $T.Folders[$Tmp] = switch ($Scenario) {
        'folders-already-right' { @{ Attributes = 'Directory'; Acl = (New-AdminFolderAcl); Files = @() } }
        'tmp-owned-by-user'     { @{ Attributes = 'Directory'; Acl = (New-InheritedAcl); Files = @() } }
        'tmp-is-link'           { @{ Attributes = 'Directory, ReparsePoint'; Acl = (New-AdminFolderAcl); Files = @() } }
    }
}

function Fake-Admin { $T.Admin }
function Fake-Sid { $Sid }
function Fake-Profile { 'C:\Users\Mini pc' }
function Fake-TestPath { $true }
function Fake-GetItem {
    [CmdletBinding()] param($LiteralPath, [switch]$Force)
    if ($T.Folders[$LiteralPath] -is [hashtable]) { [pscustomobject]@{ Attributes = [IO.FileAttributes]$T.Folders[$LiteralPath].Attributes; PSIsContainer = $true } }
}
function Fake-GetChildItem {
    [CmdletBinding()] param($LiteralPath, [switch]$Force)
    $T.Folders[$LiteralPath].Files
}
function Fake-NewItem {
    [CmdletBinding()] param($ItemType, $Path, [switch]$Force)
    Write-Host ("[fake] New-Item {0}" -f $Path)
    $T.Folders[$Path] = @{ Attributes = 'Directory'; Acl = (New-InheritedAcl); Files = @() }
}
function Fake-NewAdminFolder([string]$Path, $Acl) {
    Write-Host ("[fake] New-AdminFolder {0}: {1}" -f $Path, $Acl.GetSecurityDescriptorSddlForm('Owner, Access'))
    # Like Directory.CreateDirectory, a folder already there is left as it is.
    if ($T.Folders[$Path] -is [hashtable]) { return }
    # folder-made-first: the user made it a moment before.
    if ($Scenario -eq 'folder-made-first') { $T.Folders[$Path] = @{ Attributes = 'Directory'; Acl = (New-InheritedAcl); Files = @() }; return }
    $T.Folders[$Path] = @{ Attributes = 'Directory'; Acl = $Acl; Files = @() }
}
function Fake-GetAcl {
    [CmdletBinding()] param($LiteralPath)
    $T.Folders[$LiteralPath].Acl
}
function Fake-SetAcl {
    [CmdletBinding()] param($LiteralPath, $AclObject)
    Write-Host ("[fake] Set-Acl {0}: {1}" -f $LiteralPath, $AclObject.GetSecurityDescriptorSddlForm('Owner, Access'))
    $T.Folders[$LiteralPath].Acl = $AclObject
}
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
Set-Alias Get-FamilySid               Fake-Sid
Set-Alias Get-FamilyProfile           Fake-Profile
Set-Alias Test-Path                   Fake-TestPath
Set-Alias Get-Item                    Fake-GetItem
Set-Alias Get-ChildItem               Fake-GetChildItem
Set-Alias New-Item                    Fake-NewItem
Set-Alias New-AdminFolder             Fake-NewAdminFolder
Set-Alias Get-Acl                     Fake-GetAcl
Set-Alias Set-Acl                     Fake-SetAcl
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

# second-run: a first run makes the folder and the tasks (its output hidden), and only the second run is checked.
if ($Scenario -eq 'second-run') {
    & $Setup *> $null
    if ($LASTEXITCODE -ne 0) { Write-Host "the first run failed with exit $LASTEXITCODE"; exit 97 }
}

# Called as its own script (not dot-sourced) so its exit codes behave as they do
# when run with -File; the aliases are still visible in its scope.
& $Setup @params
exit $LASTEXITCODE
