# Tests harden-windows.ps1 and revert-harden-windows.ps1 on any PC, without admin
# rights and without touching real Windows settings. Both scripts take a
# -RegistryRoot: a scratch key that stands in for HKLM and for the TV user's hive.
# Here it is HKCU\Software\TvOsHardenTest\<scenario>, made and removed by this test.
# The admin check and the edition are replaced by fakes (aliases outrank the
# scripts' own functions). The backup folder is real, under %TEMP%.
#
#   powershell -ExecutionPolicy Bypass -File .\test-harden-windows.ps1
#
# Exits non-zero if any scenario does not behave as expected.

param([string]$Scenario)

$ErrorActionPreference = 'Stop'
$Harden  = Join-Path $PSScriptRoot 'harden-windows.ps1'
$Revert  = Join-Path $PSScriptRoot 'revert-harden-windows.ps1'
$TestKey = 'HKCU:\Software\TvOsHardenTest'
$TempDir = Join-Path $env:TEMP 'tvos-harden-test'

$Scenarios = [ordered]@{
    # name = expected exit code, text that must appear, text that must not appear
    'fresh' = @{ Exit = 0
        Must = @('[harness] exit=0', '[harness] all-applied=yes', '[harness] others-kept=yes', '[harness] state=exists',
                 '[harness] previous-recorded=yes', '[harness] exported-keys=3', '[harness] absent-keys-listed=3',
                 '[harness] consumer-policy-written=no', 'only applies to Enterprise and Education', 'Applied 12 change')
        MustNot = @('FAILED', 'Nothing to change') }
    'whatif' = @{ Exit = 0
        Must = @('[harness] exit=0', '[harness] registry-unchanged=yes', '[harness] backup-folder=absent',
                 'will be set to', 'Nothing was written', '12 value(s) would change')
        MustNot = @('FAILED', 'Applied') }
    'rerun' = @{ Exit = 0
        Must = @('[harness] second-exit=0', '[harness] registry-unchanged-by-second-run=yes', '[harness] state-unchanged=yes',
                 '[harness] export-folders=1', 'Nothing to change')
        MustNot = @('FAILED') }
    'revert' = @{ Exit = 0
        Must = @('[harness] changed-by-apply=yes', '[harness] revert-exit=0', '[harness] registry-restored=yes',
                 '[harness] state-after-revert=absent', '[harness] exports-kept=yes', '[harness] second-revert-exit=0', 'Nothing to revert')
        MustNot = @('FAILED') }
    'revert-whatif' = @{ Exit = 0
        Must = @('[harness] revert-exit=0', '[harness] registry-unchanged=yes', '[harness] state-kept=yes', 'Nothing was written')
        MustNot = @('FAILED') }
    'enterprise' = @{ Exit = 0
        Must = @('[harness] exit=0', '[harness] consumer-policy-written=yes', 'Applied 13 change')
        MustNot = @('FAILED', 'only applies to') }
    'wrong-machine' = @{ Exit = 1
        Must = @('NUCBOX_M6ULTRA', '[harness] registry-unchanged=yes', '[harness] revert-exit=1')
        MustNot = @('Applied') }
    'not-admin' = @{ Exit = 1
        Must = @('elevated', '[harness] registry-unchanged=yes', '[harness] revert-exit=1')
        MustNot = @('Applied') }
    'hive-not-loaded' = @{ Exit = 1
        Must = @('not signed in', '[harness] registry-unchanged=yes', '[harness] backup-folder=absent')
        MustNot = @('Applied') }
    'wrong-kind' = @{ Exit = 1
        Must = @('FAILED', 'unexpected registry type', '[harness] odd-value-kept=yes', '[harness] others-applied=yes')
        MustNot = @('Nothing to change') }
    'export-fails' = @{ Exit = 1
        Must = @('could not be exported', '[harness] registry-unchanged=yes', '[harness] state=absent')
        MustNot = @('Applied') }
    # An edit made in Windows after the hardening (a value set back by hand) is put right by a re-run,
    # and the record of the original value is not replaced by the hand-made one.
    'drift' = @{ Exit = 0
        Must = @('[harness] second-exit=0', '[harness] all-applied=yes', '[harness] original-still-recorded=yes', 'Applied 1 change')
        MustNot = @('FAILED') }
}

# ---- runner ----

if (-not $Scenario) {
    $failed = 0
    $ErrorActionPreference = 'Continue'   # a child's error text must not stop the runner
    foreach ($name in $Scenarios.Keys) {
        $want = $Scenarios[$name]
        $out = (& powershell.exe -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -Scenario $name 2>&1 | Out-String)
        $code = $LASTEXITCODE
        $problems = @()
        if ($code -ne $want.Exit) { $problems += "exit code $code, expected $($want.Exit)" }
        foreach ($m in $want.Must)    { if (-not $out.Contains($m)) { $problems += "missing: $m" } }
        foreach ($m in $want.MustNot) { if ($out.Contains($m))      { $problems += "unexpected: $m" } }
        if ($problems) {
            $failed++
            Write-Host "FAIL  $name"
            $problems | ForEach-Object { Write-Host "        $_" }
            Write-Host ($out -split "`r?`n" | ForEach-Object { "        | $_" } | Out-String)
        } else {
            Write-Host "PASS  $name"
        }
    }
    if (Test-Path -LiteralPath $TestKey) { Remove-Item -LiteralPath $TestKey -Recurse -Force }
    if (Test-Path -LiteralPath $TempDir) { Remove-Item -LiteralPath $TempDir -Recurse -Force }
    Write-Host ''
    if ($failed) { Write-Host ("{0} of {1} scenarios FAILED." -f $failed, $Scenarios.Count); exit 1 }
    Write-Host ("All {0} scenarios passed." -f $Scenarios.Count)
    exit 0
}

# ---- one scenario ----

if (-not $Scenarios.Contains($Scenario)) { Write-Host "Unknown scenario: $Scenario"; exit 2 }

$Root   = "$TestKey\$Scenario"
$Backup = Join-Path $TempDir $Scenario
if (Test-Path -LiteralPath $Root)   { Remove-Item -LiteralPath $Root -Recurse -Force }
if (Test-Path -LiteralPath $Backup) { Remove-Item -LiteralPath $Backup -Recurse -Force }

$global:FakeAdmin = $true
$global:FakeEdition = 'Professional'
$global:FakeExportFails = $false
function Fake-Admin { $global:FakeAdmin }
function Fake-Edition { $global:FakeEdition }
function Fake-Export([string]$key, [string]$file) {
    if ($global:FakeExportFails) { return $false }
    & reg.exe export $key $file /y | Out-Null
    ($LASTEXITCODE -eq 0) -and (Test-Path -LiteralPath $file)
}
Set-Alias Test-Administrator Fake-Admin
Set-Alias Get-Edition Fake-Edition
Set-Alias Export-Key Fake-Export
$env:COMPUTERNAME = 'NUCBOX_M6ULTRA'

$U   = "$Root\USER"
$M   = "$Root\HKLM"
$CV  = "$U\Software\Microsoft\Windows\CurrentVersion"
$CDM = "$CV\ContentDeliveryManager"
$AU  = "$M\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU"
$CC  = "$M\SOFTWARE\Policies\Microsoft\Windows\CloudContent"

# What the brief asks for, listed here on its own so the script's table is checked against it.
$Targets = @(
    @("$CV\UserProfileEngagement", 'ScoobeSystemSettingEnabled', 0),
    @($CDM, 'SubscribedContent-310093Enabled', 0), @($CDM, 'SubscribedContent-338389Enabled', 0),
    @($CDM, 'SubscribedContent-338388Enabled', 0), @($CDM, 'SubscribedContent-353698Enabled', 0),
    @($CDM, 'SoftLandingEnabled', 0), @($CDM, 'SystemPaneSuggestionsEnabled', 0),
    @($CDM, 'RotatingLockScreenOverlayEnabled', 0),
    @("$CV\Explorer\Advanced", 'Start_IrisRecommendations', 0),
    @("$CV\PushNotifications", 'ToastEnabled', 0),
    @("$U\Software\Policies\Microsoft\Windows\CurrentVersion\PushNotifications", 'NoToastApplicationNotification', 1),
    @($AU, 'NoAutoRebootWithLoggedOnUsers', 1)
)
# Values the scripts must leave alone: Spotlight itself (the launcher's photos), and neighbours in the same keys.
$Others = @(
    @($CDM, 'RotatingLockScreenEnabled', 1), @($CDM, 'ContentDeliveryAllowed', 1),
    @("$CV\PushNotifications", 'DatabaseMigrationCompleted', 1), @("$CV\Explorer\Advanced", 'Start_SearchFiles', 2),
    @("$M\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", 'ExcludeWUDriversInQualityUpdate', 1)
)

function Set-Dword([string]$key, [string]$name, [int]$value) {
    if (-not (Test-Path -LiteralPath $key)) { New-Item -Path $key -Force | Out-Null }
    New-ItemProperty -LiteralPath $key -Name $name -PropertyType DWord -Value $value -Force | Out-Null
}
# The mini PC as read on 2026-12-05: these exist, everything else the script sets is absent.
function Seed {
    foreach ($n in 'ContentDeliveryAllowed', 'RotatingLockScreenEnabled', 'RotatingLockScreenOverlayEnabled',
                   'SoftLandingEnabled', 'SubscribedContent-338389Enabled', 'SystemPaneSuggestionsEnabled') { Set-Dword $CDM $n 1 }
    Set-Dword "$CV\PushNotifications" 'DatabaseMigrationCompleted' 1
    Set-Dword "$CV\Explorer\Advanced" 'Start_SearchFiles' 2
    New-Item -Path "$U\Software\Policies\Microsoft\Windows\CloudContent" -Force | Out-Null
    Set-Dword "$M\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate" 'ExcludeWUDriversInQualityUpdate' 1
}
function Get-Val([string]$key, [string]$name) {
    if (-not (Test-Path -LiteralPath $key)) { return $null }
    (Get-Item -LiteralPath $key).GetValue($name, $null)
}
function Snapshot {
    if (-not (Test-Path -LiteralPath $Root)) { return '(none)' }
    $lines = foreach ($k in @(Get-Item -LiteralPath $Root) + @(Get-ChildItem -LiteralPath $Root -Recurse)) {
        "KEY $($k.Name)"
        foreach ($n in $k.GetValueNames()) { "VAL $($k.Name) | $n = $($k.GetValue($n)) ($($k.GetValueKind($n)))" }
    }
    ($lines | Sort-Object) -join "`n"
}
function Test-All($list) {
    foreach ($t in $list) { if ("$(Get-Val $t[0] $t[1])" -ne "$($t[2])") { Write-Host "[harness] differs: $($t[0]) $($t[1])"; return $false } }
    $true
}
function YesNo($b) { if ($b) { 'yes' } else { 'no' } }
function Run-Harden { & $Harden -RegistryRoot $Root -BackupDir $Backup @args; $LASTEXITCODE }
function Run-Revert { & $Revert -BackupDir $Backup @args; $LASTEXITCODE }
function Out-Host-Lines($o) { $o | Where-Object { $_ -isnot [int] } | ForEach-Object { Write-Host $_ } }
function Invoke-Script([scriptblock]$run) {
    # The scripts write with Write-Host; their exit code is the last thing the block returns.
    $r = @(& $run)
    $r[-1]
}
$State = Join-Path $Backup 'state.json'

Seed
$before = Snapshot

switch ($Scenario) {
    'fresh' {
        $code = Invoke-Script { Run-Harden }
        Write-Host "[harness] exit=$code"
        Write-Host "[harness] all-applied=$(YesNo (Test-All $Targets))"
        Write-Host "[harness] others-kept=$(YesNo (Test-All $Others))"
        Write-Host "[harness] state=$(if (Test-Path -LiteralPath $State) { 'exists' } else { 'absent' })"
        $s = Get-Content -LiteralPath $State -Raw | ConvertFrom-Json
        $soft = @($s.Entries | Where-Object { $_.Name -eq 'SoftLandingEnabled' })[0]
        $scoobe = @($s.Entries | Where-Object { $_.Name -eq 'ScoobeSystemSettingEnabled' })[0]
        Write-Host "[harness] previous-recorded=$(YesNo ($soft.Existed -and $soft.Value -eq 1 -and $scoobe -and -not $scoobe.Existed -and @($s.Entries).Count -eq 12))"
        $export = @(Get-ChildItem -LiteralPath $Backup -Directory -Filter 'export-*')[0]
        Write-Host "[harness] exported-keys=$(@(Get-ChildItem -LiteralPath $export.FullName -Filter '*.reg').Count)"
        Write-Host "[harness] absent-keys-listed=$(@(Get-Content -LiteralPath (Join-Path $export.FullName 'absent-keys.txt') | Where-Object { $_ }).Count)"
        Write-Host "[harness] consumer-policy-written=$(YesNo ($null -ne (Get-Val $CC 'DisableWindowsConsumerFeatures')))"
        exit $code
    }
    'whatif' {
        $code = Invoke-Script { Run-Harden -WhatIf }
        Write-Host "[harness] exit=$code"
        Write-Host "[harness] registry-unchanged=$(YesNo ((Snapshot) -eq $before))"
        Write-Host "[harness] backup-folder=$(if (Test-Path -LiteralPath $Backup) { 'exists' } else { 'absent' })"
        exit $code
    }
    'rerun' {
        $null = Invoke-Script { Run-Harden }
        $after = Snapshot
        $stateText = Get-Content -LiteralPath $State -Raw
        $code = Invoke-Script { Run-Harden }
        Write-Host "[harness] second-exit=$code"
        Write-Host "[harness] registry-unchanged-by-second-run=$(YesNo ((Snapshot) -eq $after))"
        Write-Host "[harness] state-unchanged=$(YesNo ((Get-Content -LiteralPath $State -Raw) -eq $stateText))"
        Write-Host "[harness] export-folders=$(@(Get-ChildItem -LiteralPath $Backup -Directory -Filter 'export-*').Count)"
        exit $code
    }
    'revert' {
        $null = Invoke-Script { Run-Harden }
        Write-Host "[harness] changed-by-apply=$(YesNo ((Snapshot) -ne $before))"
        $code = Invoke-Script { Run-Revert }
        Write-Host "[harness] revert-exit=$code"
        Write-Host "[harness] registry-restored=$(YesNo ((Snapshot) -eq $before))"
        Write-Host "[harness] state-after-revert=$(if (Test-Path -LiteralPath $State) { 'exists' } else { 'absent' })"
        Write-Host "[harness] exports-kept=$(YesNo (@(Get-ChildItem -LiteralPath $Backup -Directory -Filter 'export-*').Count -eq 1))"
        $again = Invoke-Script { Run-Revert }
        Write-Host "[harness] second-revert-exit=$again"
        exit $code
    }
    'revert-whatif' {
        $null = Invoke-Script { Run-Harden }
        $after = Snapshot
        $code = Invoke-Script { Run-Revert -WhatIf }
        Write-Host "[harness] revert-exit=$code"
        Write-Host "[harness] registry-unchanged=$(YesNo ((Snapshot) -eq $after))"
        Write-Host "[harness] state-kept=$(YesNo (Test-Path -LiteralPath $State))"
        exit $code
    }
    'enterprise' {
        $global:FakeEdition = 'Enterprise'
        $code = Invoke-Script { Run-Harden }
        Write-Host "[harness] exit=$code"
        Write-Host "[harness] consumer-policy-written=$(YesNo ((Get-Val $CC 'DisableWindowsConsumerFeatures') -eq 1))"
        exit $code
    }
    'wrong-machine' {
        $env:COMPUTERNAME = 'SOME-OTHER-PC'
        $code = Invoke-Script { Run-Harden }
        Write-Host "[harness] registry-unchanged=$(YesNo ((Snapshot) -eq $before))"
        Write-Host "[harness] revert-exit=$(Invoke-Script { Run-Revert })"
        exit $code
    }
    'not-admin' {
        $global:FakeAdmin = $false
        $code = Invoke-Script { Run-Harden }
        Write-Host "[harness] registry-unchanged=$(YesNo ((Snapshot) -eq $before))"
        Write-Host "[harness] revert-exit=$(Invoke-Script { Run-Revert })"
        exit $code
    }
    'hive-not-loaded' {
        Remove-Item -LiteralPath $U -Recurse -Force
        $before = Snapshot
        $code = Invoke-Script { Run-Harden }
        Write-Host "[harness] registry-unchanged=$(YesNo ((Snapshot) -eq $before))"
        Write-Host "[harness] backup-folder=$(if (Test-Path -LiteralPath $Backup) { 'exists' } else { 'absent' })"
        exit $code
    }
    'wrong-kind' {
        New-ItemProperty -LiteralPath $CDM -Name 'SoftLandingEnabled' -PropertyType String -Value 'yes' -Force | Out-Null
        $code = Invoke-Script { Run-Harden }
        Write-Host "[harness] odd-value-kept=$(YesNo ((Get-Val $CDM 'SoftLandingEnabled') -eq 'yes'))"
        Write-Host "[harness] others-applied=$(YesNo (Test-All ($Targets | Where-Object { $_[1] -ne 'SoftLandingEnabled' })))"
        exit $code
    }
    'export-fails' {
        $global:FakeExportFails = $true
        $code = Invoke-Script { Run-Harden }
        Write-Host "[harness] registry-unchanged=$(YesNo ((Snapshot) -eq $before))"
        Write-Host "[harness] state=$(if (Test-Path -LiteralPath $State) { 'exists' } else { 'absent' })"
        exit $code
    }
    'drift' {
        $null = Invoke-Script { Run-Harden }
        Set-Dword $CDM 'SoftLandingEnabled' 1
        $code = Invoke-Script { Run-Harden }
        Write-Host "[harness] second-exit=$code"
        Write-Host "[harness] all-applied=$(YesNo (Test-All $Targets))"
        $s = Get-Content -LiteralPath $State -Raw | ConvertFrom-Json
        $soft = @($s.Entries | Where-Object { $_.Name -eq 'SoftLandingEnabled' })
        Write-Host "[harness] original-still-recorded=$(YesNo ($soft.Count -eq 1 -and $soft[0].Existed -and $soft[0].Value -eq 1))"
        exit $code
    }
}
