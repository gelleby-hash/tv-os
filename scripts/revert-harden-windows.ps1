# Puts back every registry value harden-windows.ps1 changed on the mini PC
# (NUCBOX_M6ULTRA), from the record it made before its first write.
#
# Run ON THE MINI PC in an elevated Windows PowerShell (or over ssh, which is an
# admin session) while 'Mini pc' is signed in. Always look at the dry run first:
#   powershell -ExecutionPolicy Bypass -File .\revert-harden-windows.ps1 -WhatIf
#   powershell -ExecutionPolicy Bypass -File .\revert-harden-windows.ps1
#
# A value that existed gets its old value back; a value that did not exist is
# removed; a key the hardening created is removed only if it is empty. After
# that every value is read back, and the script exits non-zero if one differs.
# On success the record ($BackupDir\state.json) is removed; the reg.exe exports
# in $BackupDir\export-* are kept.

param(
    [switch]$WhatIf,
    [string]$BackupDir = 'C:\ProgramData\TvLauncher\harden-windows'
)

$ErrorActionPreference = 'Stop'
$ExpectedComputer = 'NUCBOX_M6ULTRA'
$TvUser = 'Mini pc'

function Test-Administrator {
    ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-Administrator)) {
    Write-Host 'Run this in an elevated (Admin) PowerShell window.'
    exit 1
}
if ($env:COMPUTERNAME -ne $ExpectedComputer) {
    Write-Host ("This script is for the mini PC ({0}); this is {1}. Nothing was changed." -f $ExpectedComputer, $env:COMPUTERNAME)
    exit 1
}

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
function Test-Back($entry, $cur) {
    if ($entry.Existed) { $cur.Exists -and $cur.Kind -eq $entry.Kind -and "$($cur.Value)" -eq "$($entry.Value)" }
    else { -not $cur.Exists }
}
# The user's hive is there only while that account is signed in.
function Assert-HiveLoaded([string]$key) {
    if ($key -match '^(Registry::HKEY_USERS\\[^\\]+)' -and -not (Test-Path -LiteralPath $Matches[1])) {
        throw ("the settings hive for '{0}' is not loaded, because that account is not signed in. Sign in as '{0}' and run this again." -f $TvUser)
    }
}

$StateFile = Join-Path $BackupDir 'state.json'
if (-not (Test-Path -LiteralPath $StateFile)) {
    Write-Host ("Nothing to revert: no record of changes at {0}." -f $StateFile)
    exit 0
}
try {
    $j = Get-Content -LiteralPath $StateFile -Raw | ConvertFrom-Json
    $Entries = @($j.Entries | Where-Object { $_ })
    $CreatedKeys = @($j.CreatedKeys | Where-Object { $_ } | ForEach-Object { [string]$_ })
} catch {
    Write-Host ("The record of previous values {0} cannot be read ({1}). Nothing was changed." -f $StateFile, $_.Exception.Message)
    exit 1
}

Write-Host ("Reverting the changes recorded in {0}." -f $StateFile)
$failures = 0
$restored = 0
for ($i = $Entries.Count - 1; $i -ge 0; $i--) {
    $e = $Entries[$i]
    $label = '{0} {1}' -f (Show-Key $e.Path), $e.Name
    try {
        Assert-HiveLoaded $e.Path
        $cur = Read-Value $e.Path $e.Name
        if (Test-Back $e $cur) {
            Write-Host ("  {0}: already back to {1}" -f $label, $(if ($e.Existed) { $e.Value } else { '(not set)' }))
        } elseif ($e.Existed) {
            Write-Host ("  {0}: currently {1}, will be set back to {2}" -f $label, (Show-Val $cur), $e.Value)
            if (-not $WhatIf) {
                if (-not (Test-Path -LiteralPath $e.Path)) { New-Item -Path $e.Path -Force | Out-Null }
                New-ItemProperty -LiteralPath $e.Path -Name $e.Name -PropertyType $e.Kind -Value $e.Value -Force | Out-Null
                $restored++
            }
        } else {
            Write-Host ("  {0}: currently {1}, will be removed (it did not exist before)" -f $label, (Show-Val $cur))
            if (-not $WhatIf) { Remove-ItemProperty -LiteralPath $e.Path -Name $e.Name; $restored++ }
        }
    } catch {
        $failures++
        Write-Host ("  {0}: FAILED, {1}" -f $label, $_.Exception.Message)
    }
}
if ($WhatIf) {
    Write-Host 'Nothing was written. This was a dry run (-WhatIf); the record is unchanged.'
    exit [int]($failures -gt 0)
}

foreach ($k in @($CreatedKeys | Sort-Object { $_.Length } -Descending)) {
    try {
        Assert-HiveLoaded $k
        if (-not (Test-Path -LiteralPath $k)) { continue }
        $item = Get-Item -LiteralPath $k
        if ($item.SubKeyCount -eq 0 -and $item.ValueCount -eq 0) {
            Write-Host ("  key {0}: created by the hardening and empty, removed" -f (Show-Key $k))
            Remove-Item -LiteralPath $k
        } else {
            Write-Host ("  key {0}: left in place, it has other contents" -f (Show-Key $k))
        }
    } catch {
        $failures++
        Write-Host ("  key {0}: FAILED, {1}" -f (Show-Key $k), $_.Exception.Message)
    }
}

# Read everything back.
foreach ($e in $Entries) {
    try {
        Assert-HiveLoaded $e.Path
        $cur = Read-Value $e.Path $e.Name
        if (-not (Test-Back $e $cur)) {
            $failures++
            Write-Host ("  {0} {1}: FAILED the read-back, it is {2}" -f (Show-Key $e.Path), $e.Name, (Show-Val $cur))
        }
    } catch { }   # already counted above
}

if ($failures) {
    Write-Host ("{0} item(s) FAILED; the record {1} is kept. Fix the cause and run this again." -f $failures, $StateFile)
    exit 1
}
Remove-Item -LiteralPath $StateFile -Force
Write-Host ("Reverted: {0} value(s) put back, all read back as before. The record was removed; the exports in {1} are kept." -f $restored, $BackupDir)
Write-Host ("Sign '{0}' out and in again (or restart the PC) so Windows reads the values." -f $TvUser)
exit 0
