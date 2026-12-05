# Stops Windows' own screens, tips and notifications from appearing over the TV
# launcher on the mini PC (NUCBOX_M6ULTRA), for the family account 'Mini pc'.
#
# Run ON THE MINI PC in an elevated Windows PowerShell (or over ssh, which is an
# admin session) while 'Mini pc' is signed in. Always look at the dry run first:
#   powershell -ExecutionPolicy Bypass -File .\harden-windows.ps1 -WhatIf
#   powershell -ExecutionPolicy Bypass -File .\harden-windows.ps1
# Undo with revert-harden-windows.ps1 (same folder).
#
# What it sets (each value is printed with its current and new value first):
#   1. No "Let's finish setting up your device" screen.
#   2. No Windows welcome experience, tips or suggestions.
#   3. No suggestions in Start.
#   4. No tips on the lock screen. Windows Spotlight itself stays on: the
#      launcher's home screen shows its photos.
#   5. No toast notifications (the Settings switch and the user policy). Windows
#      has no documented registry value for Do Not Disturb, so that is not set.
#   6. Policy "Turn off Microsoft consumer experiences", only on an edition it
#      applies to (Enterprise, Education). On any other edition it is not set.
#   7. Policy "No auto-restart with logged on users" for Windows Update.
#
# Before the first value is written, every key about to be touched is exported
# with reg.exe into a dated folder under $BackupDir, and the previous state of
# each value goes into $BackupDir\state.json, which the revert script reads. The
# first record of a value is never overwritten, so the revert always goes back
# to the state before the first run.
# Re-running is safe: values already right are left alone, and a value someone
# changed back is set again. After writing, every value is read back and the
# script exits non-zero if one differs.
#
# -RegistryRoot is for the test only (test-harden-windows.ps1): a scratch key
# whose HKLM and USER subkeys stand in for the real hives.

param(
    [switch]$WhatIf,
    [string]$BackupDir = 'C:\ProgramData\TvLauncher\harden-windows',
    [string]$RegistryRoot = ''
)

$ErrorActionPreference = 'Stop'
$ExpectedComputer = 'NUCBOX_M6ULTRA'
$TvUser = 'Mini pc'

function Test-Administrator {
    ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}
function Get-Edition {
    (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').EditionID
}
function Export-Key([string]$key, [string]$file) {
    & reg.exe export $key $file /y | Out-Null
    ($LASTEXITCODE -eq 0) -and (Test-Path -LiteralPath $file)
}

if (-not (Test-Administrator)) {
    Write-Host 'Run this in an elevated (Admin) PowerShell window.'
    exit 1
}
if ($env:COMPUTERNAME -ne $ExpectedComputer) {
    Write-Host ("This script is for the mini PC ({0}); this is {1}. Nothing was changed." -f $ExpectedComputer, $env:COMPUTERNAME)
    exit 1
}

if ($RegistryRoot) {
    $MachineRoot = "$RegistryRoot\HKLM"
    $UserRoot = "$RegistryRoot\USER"
} else {
    $MachineRoot = 'HKLM:'
    $acct = Get-CimInstance -ClassName Win32_UserAccount -Filter "Name='$TvUser' AND LocalAccount=True"
    if (-not $acct) {
        Write-Host ("There is no local account named '{0}' on this PC. Nothing was changed." -f $TvUser)
        exit 1
    }
    $UserRoot = "Registry::HKEY_USERS\$(@($acct)[0].SID)"
}
if (-not (Test-Path -LiteralPath $UserRoot)) {
    Write-Host ("The settings hive for '{0}' is not loaded, because that account is not signed in. Sign in as '{0}' and run this again. Nothing was changed." -f $TvUser)
    exit 1
}
$Edition = Get-Edition

# ---- what to set ----

$CV  = 'Software\Microsoft\Windows\CurrentVersion'
$CDM = "$CV\ContentDeliveryManager"
$Settings = @(
    @{ Title = "No ""Let's finish setting up your device"" screen (Settings > System > Notifications > Additional settings)"
       Values = @( @{ Scope = 'User'; SubKey = "$CV\UserProfileEngagement"; Name = 'ScoobeSystemSettingEnabled'; Value = 0 } ) }
    @{ Title = 'No Windows welcome experience, tips or suggestions'
       Values = @(
           @{ Scope = 'User'; SubKey = $CDM; Name = 'SubscribedContent-310093Enabled'; Value = 0 }
           @{ Scope = 'User'; SubKey = $CDM; Name = 'SubscribedContent-338389Enabled'; Value = 0 }
           @{ Scope = 'User'; SubKey = $CDM; Name = 'SubscribedContent-353698Enabled'; Value = 0 }
           @{ Scope = 'User'; SubKey = $CDM; Name = 'SoftLandingEnabled';              Value = 0 }
       ) }
    @{ Title = 'No suggestions in Start'
       Values = @(
           @{ Scope = 'User'; SubKey = $CDM; Name = 'SubscribedContent-338388Enabled'; Value = 0 }
           @{ Scope = 'User'; SubKey = $CDM; Name = 'SystemPaneSuggestionsEnabled';    Value = 0 }
           @{ Scope = 'User'; SubKey = "$CV\Explorer\Advanced"; Name = 'Start_IrisRecommendations'; Value = 0 }
       ) }
    @{ Title = "No tips on the lock screen (Windows Spotlight itself stays on: the launcher shows its photos)"
       Values = @( @{ Scope = 'User'; SubKey = $CDM; Name = 'RotatingLockScreenOverlayEnabled'; Value = 0 } ) }
    @{ Title = "No toast notifications for '$TvUser' (the Settings switch, and the policy ""Turn off toast notifications"")"
       Values = @(
           @{ Scope = 'User'; SubKey = "$CV\PushNotifications"; Name = 'ToastEnabled'; Value = 0 }
           @{ Scope = 'User'; SubKey = 'Software\Policies\Microsoft\Windows\CurrentVersion\PushNotifications'; Name = 'NoToastApplicationNotification'; Value = 1 }
       ) }
    @{ Title = 'Policy "Turn off Microsoft consumer experiences"'
       Editions = '^(Enterprise|Education|IoTEnterprise)'
       NotApplicable = "Not set: the policy's own text says it only applies to Enterprise and Education editions, and this PC is {0}."
       Values = @( @{ Scope = 'Machine'; SubKey = 'SOFTWARE\Policies\Microsoft\Windows\CloudContent'; Name = 'DisableWindowsConsumerFeatures'; Value = 1 } ) }
    @{ Title = 'Policy "No auto-restart with logged on users for scheduled automatic updates installations"'
       Note = 'Its own text says it applies only when Automatic Updates is set to scheduled installs (the "Configure Automatic Updates" policy), which this script does not set.'
       Values = @( @{ Scope = 'Machine'; SubKey = 'SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU'; Name = 'NoAutoRebootWithLoggedOnUsers'; Value = 1 } ) }
)

# ---- helpers ----

function Show-Key([string]$key) {
    (($key -replace '^HKLM:\\', 'HKLM\') -replace '^HKCU:\\', 'HKCU\') -replace '^Registry::HKEY_USERS\\', 'HKU\'
}
function Read-Value([string]$key, [string]$name) {
    if (-not (Test-Path -LiteralPath $key)) { return @{ Exists = $false } }
    $item = Get-Item -LiteralPath $key
    if ($item.GetValueNames() -notcontains $name) { return @{ Exists = $false } }
    @{ Exists = $true; Value = $item.GetValue($name); Kind = $item.GetValueKind($name).ToString() }
}
function Show-Val($v) { if ($v.Exists) { "$($v.Value)" } else { '(not set)' } }
function Get-MissingKeys([string]$key) {
    $missing = @()
    $k = $key
    while (-not (Test-Path -LiteralPath $k)) {
        $missing += $k
        $i = $k.LastIndexOf('\')
        if ($i -lt 0) { break }
        $k = $k.Substring(0, $i)
    }
    $missing
}

# ---- look ----

Write-Host ("Windows edition: {0}. Account: {1} ({2})." -f $Edition, $TvUser, (Show-Key $UserRoot))
$Plan = @()        # one per value this run handles: Key, Name, Want, Current, Change
$failures = 0
$n = 0
foreach ($s in $Settings) {
    $n++
    Write-Host ''
    Write-Host ("Setting {0} of {1}: {2}" -f $n, $Settings.Count, $s.Title)
    if ($s.Editions -and $Edition -notmatch $s.Editions) {
        Write-Host ('  ' + ($s.NotApplicable -f $Edition))
        continue
    }
    if ($s.Note) { Write-Host "  Note: $($s.Note)" }
    foreach ($v in $s.Values) {
        $key = $(if ($v.Scope -eq 'User') { $UserRoot } else { $MachineRoot }) + '\' + $v.SubKey
        $label = '{0} {1}' -f (Show-Key $key), $v.Name
        $cur = Read-Value $key $v.Name
        if ($cur.Exists -and $cur.Kind -ne 'DWord') {
            $failures++
            Write-Host ("  {0}: FAILED, it has an unexpected registry type ({1}); not touching it." -f $label, $cur.Kind)
            continue
        }
        $change = -not ($cur.Exists -and $cur.Value -eq $v.Value)
        if ($change) { Write-Host ("  {0}: currently {1}, will be set to {2}" -f $label, (Show-Val $cur), $v.Value) }
        else { Write-Host ("  {0}: already {1}, no change" -f $label, $v.Value) }
        $Plan += @{ Key = $key; Name = $v.Name; Want = $v.Value; Current = $cur; Change = $change }
    }
}
$todo = @($Plan | Where-Object { $_.Change })

Write-Host ''
if ($WhatIf) {
    Write-Host ("Nothing was written. This was a dry run (-WhatIf): {0} value(s) would change, and no backup was made." -f $todo.Count)
    exit [int]($failures -gt 0)
}
if (-not $todo.Count) {
    if ($failures) { Write-Host ("{0} value(s) FAILED, see above. Nothing else needed changing." -f $failures); exit 1 }
    Write-Host ("Nothing to change: all {0} values are already set." -f $Plan.Count)
    exit 0
}

# ---- back up, before the first write ----

$StateFile = Join-Path $BackupDir 'state.json'
$Entries = @()       # the state of each value before this script first changed it
$CreatedKeys = @()   # keys this script created
if (Test-Path -LiteralPath $StateFile) {
    try {
        $j = Get-Content -LiteralPath $StateFile -Raw | ConvertFrom-Json
        foreach ($e in @($j.Entries | Where-Object { $_ })) {
            $Entries += [ordered]@{ Path = [string]$e.Path; Name = [string]$e.Name; Existed = [bool]$e.Existed; Value = $e.Value; Kind = [string]$e.Kind }
        }
        $CreatedKeys = @($j.CreatedKeys | Where-Object { $_ } | ForEach-Object { [string]$_ })
    } catch {
        Write-Host ("The record of previous values {0} cannot be read ({1}). Nothing was changed." -f $StateFile, $_.Exception.Message)
        exit 1
    }
}

$exportDir = Join-Path $BackupDir ('export-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $exportDir -Force | Out-Null
$absent = @()
$i = 0
foreach ($key in @($todo | ForEach-Object { $_.Key } | Select-Object -Unique)) {
    $i++
    if (-not (Test-Path -LiteralPath $key)) { $absent += (Show-Key $key); continue }
    $file = Join-Path $exportDir ('{0:00}-{1}.reg' -f $i, ((Show-Key $key) -replace '[\\:]', '_'))
    if (-not (Export-Key (Show-Key $key) $file)) {
        Write-Host ("The key {0} could not be exported to {1}. Nothing was changed." -f (Show-Key $key), $file)
        exit 1
    }
}
Set-Content -LiteralPath (Join-Path $exportDir 'absent-keys.txt') -Value $absent -Encoding UTF8
Write-Host ("Exported the keys about to change to {0} ({1} key(s) did not exist and are listed in absent-keys.txt)." -f $exportDir, $absent.Count)

foreach ($p in $todo) {
    if (-not ($Entries | Where-Object { $_.Path -ieq $p.Key -and $_.Name -ieq $p.Name })) {
        $Entries += [ordered]@{
            Path    = $p.Key
            Name    = $p.Name
            Existed = [bool]$p.Current.Exists
            Value   = $(if ($p.Current.Exists) { $p.Current.Value } else { $null })
            Kind    = 'DWord'
        }
    }
    foreach ($m in @(Get-MissingKeys $p.Key)) { if ($CreatedKeys -inotcontains $m) { $CreatedKeys += $m } }
}
$doc = [ordered]@{
    Version     = 1
    Computer    = $env:COMPUTERNAME
    Saved       = (Get-Date -Format s)
    Entries     = @($Entries)
    CreatedKeys = @($CreatedKeys)
}
ConvertTo-Json -InputObject $doc -Depth 4 | Set-Content -LiteralPath $StateFile -Encoding UTF8

# ---- write, then read everything back ----

$changes = 0
foreach ($p in $todo) {
    try {
        if (-not (Test-Path -LiteralPath $p.Key)) { New-Item -Path $p.Key -Force | Out-Null }
        New-ItemProperty -LiteralPath $p.Key -Name $p.Name -PropertyType DWord -Value $p.Want -Force | Out-Null
        $changes++
    } catch {
        $failures++
        Write-Host ("{0} {1}: FAILED to write, {2}" -f (Show-Key $p.Key), $p.Name, $_.Exception.Message)
    }
}
foreach ($p in $Plan) {
    $now = Read-Value $p.Key $p.Name
    if (-not ($now.Exists -and $now.Kind -eq 'DWord' -and $now.Value -eq $p.Want)) {
        $failures++
        Write-Host ("{0} {1}: FAILED the read-back, it is {2}, not {3}" -f (Show-Key $p.Key), $p.Name, (Show-Val $now), $p.Want)
    }
}

Write-Host ("Applied {0} change(s); {1} value(s) read back as set. The previous values are recorded in {2}; undo with revert-harden-windows.ps1." -f $changes, ($Plan.Count - $failures), $StateFile)
Write-Host ("Sign '{0}' out and in again (or restart the PC) so Windows reads the new values." -f $TvUser)
if ($failures) {
    Write-Host ("{0} value(s) FAILED, see above." -f $failures)
    exit 1
}
exit 0
