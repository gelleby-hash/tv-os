# Tests minipc-dolby-decoder.ps1 on any PC, without admin rights and without
# changing the machine: each scenario runs the script in its own PowerShell with
# -TestRoot, so System32 is a folder under TEMP and HKLM\SOFTWARE\Classes is a
# key under HKCU, and with fakes for the PC's name, admin rights, the DLL check,
# the file's owner and Media Foundation's answer (aliases outrank functions).
# The fake Media Foundation lists a decoder once the test key holds the
# decoder's entry, or when a scenario says one is there already.
# Two scenarios check the real DLL check, against this PC's own DolbyDecMFT.dll
# (skipped where it has none) and a copy of kernel32.dll.
#
#   powershell -ExecutionPolicy Bypass -File .\test-minipc-dolby-decoder.ps1
#
# Exits non-zero if any scenario does not behave as expected.

$Script = Join-Path $PSScriptRoot 'minipc-dolby-decoder.ps1'
$TestKey = 'HKCU:\Software\TvOsDolbyDecoderTest'
$Guid = '0C0EA61D-74FB-449B-8CA4-1DDF1BA9AA47'
$RealDll = Join-Path ([Environment]::SystemDirectory) 'DolbyDecMFT.dll'

$Scenarios = [ordered]@{
    # Machine, Present (a decoder there already), SourceOk (fake DLL check passes), Owner (of the installed file),
    # Args, Setup (state before), Exit, Must, MustNot, Then (what must be true after: Installed or Clean)
    'wrong-machine'    = @{ Machine = 'DESKTOP'; Args = @('-Source', 'SRC'); Exit = 1
                            Must = @('for the mini PC (NUCBOX_M6ULTRA)', 'Nothing was changed'); Then = 'Clean' }
    'not-admin'        = @{ Admin = $false; Args = @('-Source', 'SRC'); Exit = 1
                            Must = @('elevated', 'Nothing was changed'); Then = 'Clean' }
    'already-present'  = @{ Present = $true; Args = @('-Source', 'SRC'); Exit = 0
                            Must = @('already there (1); nothing to do'); MustNot = @('Did '); Then = 'Clean' }
    'no-source'        = @{ Args = @(); Exit = 1
                            Must = @('Give -Source', 'Nothing was changed'); Then = 'Clean' }
    'bad-source'       = @{ SourceOk = $false; Args = @('-Source', 'SRC'); Exit = 1
                            Must = @('not signed by Microsoft (fake)', 'Nothing was changed'); Then = 'Clean' }
    'whatif'           = @{ Args = @('-Source', 'SRC', '-WhatIf'); Exit = 0
                            Must = @('Would copy', 'Would add', 'Nothing was changed. 4 item(s) would be added.'); MustNot = @('Did '); Then = 'Clean' }
    'installs'         = @{ Args = @('-Source', 'SRC'); Exit = 0
                            Must = @('Did copy', 'Read back fine; Media Foundation lists 1 Dolby Digital Plus decoder(s). DONE'); Then = 'Installed' }
    'file-there-already' = @{ Setup = 'FileOnly'; Args = @('-Source', 'SRC'); Exit = 1
                            Must = @('Already there, so not touched', 'Nothing was changed'); MustNot = @('Did '); Then = 'FileOnly' }
    'rerun-after-install' = @{ Setup = 'Installed'; Args = @('-Source', 'SRC'); Exit = 0
                            Must = @('already there (1); nothing to do'); Then = 'Installed' }
    'undo-whatif'      = @{ Setup = 'Installed'; Args = @('-Undo', '-WhatIf'); Exit = 0
                            Must = @('Would remove', '4 item(s) would be removed'); MustNot = @('Removed '); Then = 'Installed' }
    'undo'             = @{ Setup = 'Installed'; Args = @('-Undo'); Exit = 0
                            Must = @('4 item(s) removed. DONE'); Then = 'Clean' }
    'undo-windows-own' = @{ Setup = 'Installed'; Owner = 'NT SERVICE\TrustedInstaller'; Args = @('-Undo'); Exit = 0
                            Must = @("Windows' own", 'nothing removed'); MustNot = @('Removed '); Then = 'Installed' }
    'undo-nothing'     = @{ Args = @('-Undo'); Exit = 0; Must = @('nothing to remove'); Then = 'Clean' }
    'real-check-dll'   = @{ Real = 'Dolby'; Args = @('-Source', 'SRC', '-WhatIf'); Exit = 0
                            Must = @('Nothing was changed. 4 item(s) would be added.'); Then = 'Clean' }
    'real-check-other' = @{ Real = 'Other'; Args = @('-Source', 'SRC', '-WhatIf'); Exit = 1
                            Must = @("is not DolbyDecMFT.dll (its version information names 'kernel32')", 'Nothing was changed'); Then = 'Clean' }
}

function Test-Installed([string]$Root) {
    (Test-Path (Join-Path $Root 'System32\DolbyDecMFT.dll')) -and
    ((Get-ItemProperty "$TestKey\Classes\CLSID\{$Guid}\InprocServer32" -ErrorAction SilentlyContinue).'(default)' -eq (Join-Path $Root 'System32\DolbyDecMFT.dll')) -and
    ((Get-ItemProperty "$TestKey\Classes\MediaFoundation\Transforms\$Guid" -ErrorAction SilentlyContinue).InputTypes.Length -eq 96) -and
    (Test-Path "$TestKey\Classes\MediaFoundation\Transforms\Categories\9ea73fb4-ef7a-4559-8d5d-719d8f0426c7\$Guid")
}

$failed = 0
foreach ($name in $Scenarios.Keys) {
    $s = $Scenarios[$name]
    if ($s.Real -eq 'Dolby' -and -not (Test-Path $RealDll)) { Write-Output "SKIP $name (this PC has no $RealDll)"; continue }
    $root = Join-Path ([IO.Path]::GetTempPath()) "tvos-dolby-test-$name"
    Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item $TestKey -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force (Join-Path $root 'System32') | Out-Null
    $src = Join-Path $root 'source\DolbyDecMFT.dll'
    New-Item -ItemType Directory -Force (Split-Path $src) | Out-Null
    switch ($s.Real) {
        'Dolby' { Copy-Item $RealDll $src }
        'Other' { Copy-Item (Join-Path ([Environment]::SystemDirectory) 'kernel32.dll') $src }
        default { Set-Content -LiteralPath $src -Value 'stand-in for the DLL' -Encoding ASCII }
    }

    if ($s.Setup -in 'Installed', 'FileOnly') {
        # Install first with the script itself (all fakes passing), so the state is what the script makes.
        $setupCmd = @"
function Fake-Machine { 'NUCBOX_M6ULTRA' }; Set-Alias Get-MachineName Fake-Machine
function Fake-Admin { `$true }; Set-Alias Test-Elevated Fake-Admin
function Fake-Source { `$null }; Set-Alias Test-SourceDll Fake-Source
function Fake-Count { if (Test-Path '$TestKey\Classes\MediaFoundation\Transforms\$Guid') { 1 } else { 0 } }; Set-Alias Get-DolbyDecoderCount Fake-Count
& '$Script' -TestRoot '$root' -Source '$src' | Out-Null
"@
        if ($s.Setup -eq 'FileOnly') { Copy-Item $src (Join-Path $root 'System32\DolbyDecMFT.dll') }
        else { powershell -NoProfile -ExecutionPolicy Bypass -Command $setupCmd | Out-Null }
    }

    $machine = if ($s.Machine) { $s.Machine } else { 'NUCBOX_M6ULTRA' }
    $admin = if ($s.ContainsKey('Admin')) { "`$$($s.Admin)" } else { '$true' }
    $present = if ($s.Present) { '1' } else { "if (Test-Path '$TestKey\Classes\MediaFoundation\Transforms\$Guid') { 1 } else { 0 }" }
    $sourceFake = if ($s.Real) { '' } elseif ($s.ContainsKey('SourceOk') -and -not $s.SourceOk) { "function Fake-Source { 'SRC is not signed by Microsoft (fake)' }; Set-Alias Test-SourceDll Fake-Source" } else { 'function Fake-Source { $null }; Set-Alias Test-SourceDll Fake-Source' }
    $owner = if ($s.Owner) { $s.Owner } else { 'BUILTIN\Administrators' }
    $argText = ($s.Args | ForEach-Object { if ($_ -eq 'SRC') { "'$src'" } else { $_ } }) -join ' '
    $cmd = @"
function Fake-Machine { '$machine' }; Set-Alias Get-MachineName Fake-Machine
function Fake-Admin { $admin }; Set-Alias Test-Elevated Fake-Admin
function Fake-Count { $present }; Set-Alias Get-DolbyDecoderCount Fake-Count
function Fake-Owner { '$owner' }; Set-Alias Get-FileOwnerName Fake-Owner
$sourceFake
& '$Script' -TestRoot '$root' $argText
exit `$LASTEXITCODE
"@
    $out = (powershell -NoProfile -ExecutionPolicy Bypass -Command $cmd 2>&1 | Out-String)
    $code = $LASTEXITCODE

    $problems = @()
    if ($code -ne $s.Exit) { $problems += "exit $code, expected $($s.Exit)" }
    foreach ($m in @($s.Must)) { if ($m -and -not $out.Contains($m)) { $problems += "missing: $m" } }
    foreach ($m in @($s.MustNot)) { if ($m -and $out.Contains($m)) { $problems += "unexpected: $m" } }
    $fileThere = Test-Path (Join-Path $root 'System32\DolbyDecMFT.dll')
    $keysThere = Test-Path "$TestKey\Classes"
    switch ($s.Then) {
        'Installed' { if (-not (Test-Installed $root)) { $problems += 'expected the decoder installed' } }
        'Clean'     { if ($fileThere -or ((Test-Path "$TestKey\Classes\CLSID\{$Guid}") -or (Test-Path "$TestKey\Classes\MediaFoundation\Transforms\$Guid"))) { $problems += 'expected nothing installed' } }
        'FileOnly'  { if (-not $fileThere -or (Test-Path "$TestKey\Classes\CLSID\{$Guid}")) { $problems += 'expected only the file, untouched' } }
    }
    if ($problems) { $failed++; Write-Output "FAIL $name : $($problems -join '; ')"; Write-Output $out } else { Write-Output "pass $name" }

    Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item $TestKey -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failed) { Write-Output "$failed scenario(s) FAILED"; exit 1 }
Write-Output "all $($Scenarios.Count) scenarios passed"
exit 0
