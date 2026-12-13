# Microsoft's Dolby Digital Plus decoder (DolbyDecMFT.dll) on the mini PC
# (NUCBOX_M6ULTRA), so films with Dolby Digital Plus (EAC3) sound are not silent
# in program apps such as Plex HTPC.
#
# A clean install of Windows 11 24H2 or later has no Dolby Digital Plus decoder:
# only Dolby's IEC-61937 converter, which packs the sound for a receiver and
# cannot play it. A PC upgraded from an earlier Windows keeps Windows' own copy
# in System32. This script copies such a copy, taken from a PC you own, into
# System32 here and registers it with Media Foundation as it is registered there.
# The DLL is never part of this repository: Microsoft and Dolby license it, and
# it is not ours to hand out. Whether your copy may be used on this PC is your call.
#
# Run ON THE MINI PC in an elevated Windows PowerShell (or over ssh tvbox, which
# is an admin session). Look at the dry run first:
#   powershell -ExecutionPolicy Bypass -File .\minipc-dolby-decoder.ps1 -Source <path>\DolbyDecMFT.dll -WhatIf
#   powershell -ExecutionPolicy Bypass -File .\minipc-dolby-decoder.ps1 -Source <path>\DolbyDecMFT.dll
#   powershell -ExecutionPolicy Bypass -File .\minipc-dolby-decoder.ps1 -Undo
#
# What it adds, each only if absent:
#   C:\Windows\System32\DolbyDecMFT.dll
#   HKLM\SOFTWARE\Classes\CLSID\{0C0EA61D-74FB-449B-8CA4-1DDF1BA9AA47} with InprocServer32
#   HKLM\SOFTWARE\Classes\MediaFoundation\Transforms\0C0EA61D-74FB-449B-8CA4-1DDF1BA9AA47
#   ...\Transforms\Categories\9ea73fb4-ef7a-4559-8d5d-719d8f0426c7 (audio decoders)\0C0EA61D-...
# Media Foundation's Preferred list is not touched: Windows protects that key,
# and the decoder is listed first for EAC3 and AC3 without it.
#
# Before changing anything it checks: the PC, admin rights, that no Dolby Digital
# Plus decoder is there already (if one is, it says so and changes nothing), that
# -Source is a DolbyDecMFT.dll with a valid Microsoft signature, and that none of
# the four items exists. Any failed check stops it with nothing changed. After
# the change it reads everything back and asks Media Foundation again.
#
# -WhatIf  says what would be added or removed, and changes nothing.
# -Undo    removes the four items, only when the DLL is not Windows' own (owned
#          by TrustedInstaller, left alone) and the class points at it.
# Outside Windows servicing: Windows Update does not update the copy, and a
# feature update may remove it. The launcher logs at each start whether a decoder
# is there ("audio: ..."); if it is gone, run this script again.
#
# Tested with test-minipc-dolby-decoder.ps1.

param(
    [string]$Source,
    [switch]$Undo,
    [switch]$WhatIf,
    # For test-minipc-dolby-decoder.ps1 only: a folder standing in for System32 and a registry key under HKCU standing
    # in for HKLM\SOFTWARE\Classes.
    [Parameter(DontShow)][string]$TestRoot
)

$ErrorActionPreference = 'Stop'
$Machine = 'NUCBOX_M6ULTRA'
$DllName = 'DolbyDecMFT.dll'
$Name = 'Microsoft Dolby Digital Plus Decoder MFT'
$Guid = '0C0EA61D-74FB-449B-8CA4-1DDF1BA9AA47'
$InHex = '6175647300001000800000AA00389B712C806DE046DBCF11B4D100805F6CBBEA6175647300001000800000AA00389B710020000000001000800000AA00389B716175647300001000800000AA00389B71AF87FBA7022DFB42A4D405CD93843BDD'
$OutHex = '6175647300001000800000AA00389B710300000000001000800000AA00389B716175647300001000800000AA00389B710100000000001000800000AA00389B71'

if ($TestRoot) {
    $SystemDir = Join-Path $TestRoot 'System32'
    $Classes = 'HKCU:\Software\TvOsDolbyDecoderTest\Classes'
} else {
    $SystemDir = [Environment]::SystemDirectory
    $Classes = 'HKLM:\SOFTWARE\Classes'
}
$Target = Join-Path $SystemDir $DllName
$ClsKey = "$Classes\CLSID\{$Guid}"
$MftKey = "$Classes\MediaFoundation\Transforms\$Guid"
$CatKey = "$Classes\MediaFoundation\Transforms\Categories\9ea73fb4-ef7a-4559-8d5d-719d8f0426c7\$Guid"

function Get-MachineName { $env:COMPUTERNAME }

function Test-Elevated {
    ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-FileOwnerName([string]$Path) { (Get-Acl -LiteralPath $Path).Owner }

# How many audio decoders Media Foundation lists that take EAC3 in and give float or integer PCM out (the launcher
# asks the same at its start).
function Get-DolbyDecoderCount {
    if (-not ('TvOsDolbyDecoderCount' -as [type])) {
        Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class TvOsDolbyDecoderCount {
  [StructLayout(LayoutKind.Sequential)] struct Reg { public Guid Major; public Guid Sub; }
  [DllImport("mfplat.dll")] static extern int MFStartup(int version, int flags);
  [DllImport("mfplat.dll")] static extern int MFShutdown();
  [DllImport("mfplat.dll")] static extern int MFTEnumEx(Guid cat, int flags, ref Reg input, ref Reg output, out IntPtr acts, out int n);
  static int CountTo(Guid sub) {
    Guid audio = new Guid("73647561-0000-0010-8000-00AA00389B71");
    Reg i = new Reg(); i.Major = audio; i.Sub = new Guid("a7fb87af-2d02-42fb-a4d4-05cd93843bdd");
    Reg o = new Reg(); o.Major = audio; o.Sub = sub;
    IntPtr acts; int n;
    Marshal.ThrowExceptionForHR(MFTEnumEx(new Guid("9ea73fb4-ef7a-4559-8d5d-719d8f0426c7"), 0x3F, ref i, ref o, out acts, out n));
    for (int k = 0; k < n; k++) Marshal.Release(Marshal.ReadIntPtr(acts, k * IntPtr.Size));
    Marshal.FreeCoTaskMem(acts);
    return n;
  }
  public static int Count() {
    Marshal.ThrowExceptionForHR(MFStartup(0x00020070, 1));
    try { int n = CountTo(new Guid("00000003-0000-0010-8000-00AA00389B71")); return n > 0 ? n : CountTo(new Guid("00000001-0000-0010-8000-00AA00389B71")); }
    finally { MFShutdown(); }
  }
}
'@
    }
    [TvOsDolbyDecoderCount]::Count()
}

# Why the file at $Path is not a usable DolbyDecMFT.dll, or $null when it is.
function Test-SourceDll([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return "$Path is not a file" }
    $original = (Get-Item -LiteralPath $Path).VersionInfo.OriginalFilename
    # Windows' own DolbyDecMFT.dll names itself DolbyAtmosDecMFT.dll (10.0.26100.10068, read 2026-12-13).
    if ($original -notin @('DolbyAtmosDecMFT.dll', $DllName)) { return "$Path is not $DllName (its version information names '$original')" }
    $sig = Get-AuthenticodeSignature -LiteralPath $Path
    if ($sig.Status -ne 'Valid') { return "$Path has no valid signature ($($sig.Status))" }
    if ($sig.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') { return "$Path is not signed by Microsoft ($($sig.SignerCertificate.Subject))" }
    return $null
}

function ConvertFrom-Hex([string]$Hex) { [byte[]]($Hex -split '(..)' | Where-Object { $_ } | ForEach-Object { [Convert]::ToByte($_, 16) }) }

function Test-SameBytes($A, [byte[]]$B) { ($A -is [byte[]]) -and ($A.Length -eq $B.Length) -and -not (Compare-Object $A $B -SyncWindow 0) }

function Stop-Unchanged([string]$Why) {
    Write-Output $Why
    Write-Output 'Nothing was changed.'
    exit 1
}

if ((Get-MachineName) -ne $Machine) { Stop-Unchanged "This script is for the mini PC ($Machine); this is $(Get-MachineName)." }
if (-not $WhatIf -and -not (Test-Elevated)) { Stop-Unchanged 'Run it in an elevated PowerShell (or over ssh tvbox).' }

if ($Undo) {
    if (-not (Test-Path -LiteralPath $Target)) { Write-Output "$Target is not there; nothing to remove."; exit 0 }
    $owner = Get-FileOwnerName $Target
    if ($owner -match 'TrustedInstaller') { Write-Output "$Target is Windows' own (owner $owner); left alone, nothing removed."; exit 0 }
    $points = (Get-ItemProperty -LiteralPath "$ClsKey\InprocServer32" -ErrorAction SilentlyContinue).'(default)'
    if ($points -ne $Target) { Stop-Unchanged "The class $ClsKey does not point at $Target (it points at '$points'); not this script's install." }
    $items = @($Target, $ClsKey, $MftKey, $CatKey) | Where-Object { Test-Path -LiteralPath $_ }
    if ($WhatIf) {
        $items | ForEach-Object { Write-Output "Would remove $_" }
        Write-Output "Nothing was changed. $($items.Count) item(s) would be removed."
        exit 0
    }
    foreach ($item in $items) {
        if ($item -eq $Target) { Remove-Item -LiteralPath $item } else { Remove-Item -LiteralPath $item -Recurse }
        Write-Output "Removed $item"
    }
    $left = @($Target, $ClsKey, $MftKey, $CatKey) | Where-Object { Test-Path -LiteralPath $_ }
    if ($left) { Write-Output "Still there: $($left -join ', ')"; exit 1 }
    Write-Output "$($items.Count) item(s) removed. DONE"
    exit 0
}

$count = Get-DolbyDecoderCount
if ($count -gt 0) { Write-Output "A Dolby Digital Plus decoder is already there ($count); nothing to do."; exit 0 }
Write-Output 'No Dolby Digital Plus decoder is there.'

if (-not $Source) { Stop-Unchanged "Give -Source, the path of a $DllName copied from a PC that has Windows' own." }
$problem = Test-SourceDll $Source
if ($problem) { Stop-Unchanged $problem }
$present = @($Target, $ClsKey, $MftKey, $CatKey) | Where-Object { Test-Path -LiteralPath $_ }
if ($present) { Stop-Unchanged "Already there, so not touched: $($present -join ', ')" }

$plan = @(
    "copy $Source to $Target",
    "add $ClsKey ('$Name'), InprocServer32 $Target, ThreadingModel Both",
    "add $MftKey ('$Name', InputTypes, OutputTypes)",
    "add $CatKey"
)
if ($WhatIf) {
    $plan | ForEach-Object { Write-Output "Would $_" }
    Write-Output "Nothing was changed. $($plan.Count) item(s) would be added."
    exit 0
}

Copy-Item -LiteralPath $Source -Destination $Target
New-Item -Path $ClsKey -Force | Out-Null
Set-ItemProperty -LiteralPath $ClsKey -Name '(default)' -Value $Name
New-Item -Path "$ClsKey\InprocServer32" -Force | Out-Null
Set-ItemProperty -LiteralPath "$ClsKey\InprocServer32" -Name '(default)' -Value $Target
New-ItemProperty -LiteralPath "$ClsKey\InprocServer32" -Name 'ThreadingModel' -Value 'Both' -PropertyType String | Out-Null
New-Item -Path $MftKey -Force | Out-Null
Set-ItemProperty -LiteralPath $MftKey -Name '(default)' -Value $Name
New-ItemProperty -LiteralPath $MftKey -Name 'InputTypes' -Value (ConvertFrom-Hex $InHex) -PropertyType Binary | Out-Null
New-ItemProperty -LiteralPath $MftKey -Name 'OutputTypes' -Value (ConvertFrom-Hex $OutHex) -PropertyType Binary | Out-Null
New-Item -Path $CatKey -Force | Out-Null
Set-ItemProperty -LiteralPath $CatKey -Name '(default)' -Value ''
$plan | ForEach-Object { Write-Output "Did $_" }

$bad = @()
if ((Get-FileHash -LiteralPath $Target).Hash -ne (Get-FileHash -LiteralPath $Source).Hash) { $bad += 'the copied file' }
$inproc = Get-ItemProperty -LiteralPath "$ClsKey\InprocServer32"
if ($inproc.'(default)' -ne $Target -or $inproc.ThreadingModel -ne 'Both') { $bad += 'InprocServer32' }
$mft = Get-ItemProperty -LiteralPath $MftKey
if ($mft.'(default)' -ne $Name) { $bad += 'the decoder name' }
if (-not (Test-SameBytes $mft.InputTypes (ConvertFrom-Hex $InHex))) { $bad += 'InputTypes' }
if (-not (Test-SameBytes $mft.OutputTypes (ConvertFrom-Hex $OutHex))) { $bad += 'OutputTypes' }
if (-not (Test-Path -LiteralPath $CatKey)) { $bad += 'the category key' }
if ($bad) { Write-Output "Read back FAILED: $($bad -join ', '). Undo with -Undo."; exit 1 }
$after = Get-DolbyDecoderCount
if ($after -lt 1) { Write-Output "Read back fine, but Media Foundation lists no Dolby Digital Plus decoder. Undo with -Undo."; exit 1 }
Write-Output "Read back fine; Media Foundation lists $after Dolby Digital Plus decoder(s). DONE"
exit 0
