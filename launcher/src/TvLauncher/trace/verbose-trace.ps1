# Keeps a Windows Performance Recorder trace in memory for the TV launcher's
# verbose log, and saves it to disk when the launcher asks.
#
# Run only by the two scheduled tasks setup\minipc-verbose-trace.ps1 makes, with
# highest privileges (WPR needs them; the launcher has none):
#   TvLauncherTraceStart  -Start  at each launcher start while Verbose.Trace is on
#   TvLauncherTraceSave   -Save   when the launcher saw a black spell, a quiet key
#                                 or a mark, or to cancel the recording
#
# -Start  cancels a recording left from before and starts the GPU,
#         DesktopComposition and Video profiles (WPR keeps them in memory, so only
#         about the last minute is kept).
# -Save   reads the reason the launcher wrote to request.txt and accepts only
#         black, quiet-key or mark; stops the recording into
#         trace-<yyyyMMdd-HHmmss>-<reason>.etl; then starts it again. With
#         cancel instead (the launcher closing with Trace on, or starting with
#         verbose logging on and Trace off), cancels the recording and does not
#         start it again.
# Each run answers in last-result.txt with one line: "recording",
# "saved <file>" (with "; recording again failed: <why>" if the new start failed),
# "cancelled", "nothing to cancel: <what wpr said>", or "failed: <why>".
#
# Everything this script writes goes to -Output, C:\ProgramData\TvLauncherTraces,
# a folder of its own that the setup script gives to administrators (the launcher's user may only
# read and delete its files), wpr's temporary files included (its tmp folder). The
# launcher's own folder, <UserProfile>\AppData\Local\TvLauncher\verbose\traces, is
# only read: request.txt, at most 16 bytes, never a link, compared with the three
# reasons and cancel, and nothing else. -UserProfile is fixed in the tasks by the setup script.
#
# What that protects against: files the launcher writes cannot steer this script.
# It does run with the user's environment block (a task inherits it), so it reads
# no environment variable and sets the module path, TEMP and TMP itself. And since
# 'Mini pc' is an administrator, UAC is not a security boundary here anyway.

param(
    [switch]$Start,
    [switch]$Save,
    [Parameter(Mandatory)][string]$UserProfile,
    [string]$Output = 'C:\ProgramData\TvLauncherTraces'
)

# First, before any command: the user's Documents modules folder comes first on the
# path otherwise, and a module there could stand in for a command used below.
$env:PSModulePath = "$PSHOME\Modules"
$ErrorActionPreference = 'Stop'
$Reasons = @('black', 'quiet-key', 'mark')
$Wpr = [IO.Path]::Combine([Environment]::SystemDirectory, 'wpr.exe')
$Request = [IO.Path]::Combine($UserProfile, 'AppData\Local\TvLauncher\verbose\traces\request.txt')

$Temp = [IO.Path]::Combine($Output, 'tmp')

function Invoke-Wpr { Invoke-Captured $Wpr $args }

# Runs a program and keeps its exit code and what it printed, stdout and stderr, as plain lines.
function Invoke-Captured([string]$Exe, [object[]]$Arguments) {
    # A program writing to stderr would end the script with Stop.
    $ErrorActionPreference = 'Continue'
    # PowerShell 5.1 turns each stderr line into an error record, which Out-String would print with "wpr.exe :" and
    # an "At line" block before the text; as a string it is the line alone.
    $text = & $Exe @Arguments 2>&1 | ForEach-Object { "$_" } | Out-String
    [pscustomobject]@{ Code = $LASTEXITCODE; Text = $text.Trim() }
}

# "wpr exit <code>: <first line wpr printed>".
function Get-WprFailure($Result) {
    $first = @($Result.Text -split "`r?`n" | Where-Object { $_.Trim() }) | Select-Object -First 1
    if ($first) { "wpr exit {0}: {1}" -f $Result.Code, $first.Trim() } else { "wpr exit {0}" -f $Result.Code }
}

function Write-Result([string]$Line) {
    $temp = [IO.Path]::Combine($Output, 'last-result.tmp')
    $result = [IO.Path]::Combine($Output, 'last-result.txt')
    [IO.File]::WriteAllText($temp, $Line)
    if ([IO.File]::Exists($result)) { [IO.File]::Delete($result) }
    [IO.File]::Move($temp, $result)
}

# Null when recording, else why not.
function Start-Recording {
    # Nothing to cancel is the usual case and not an error.
    Invoke-Wpr -cancel | Out-Null
    $r = Invoke-Wpr -start GPU -start DesktopComposition -start Video -recordtempto $Temp
    if ($r.Code -ne 0) { return (Get-WprFailure $r) }
    $null
}

# True for a file that is a link of any kind: a reparse point, or one of several hard links.
function Test-Linked($Item) {
    ($Item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or "$($Item.LinkType)" -eq 'HardLink'
}

# The reason the launcher asked for, or null when the request is missing, too long or a link.
function Read-Reason {
    if (-not [IO.File]::Exists($Request)) { return $null }
    $item = Get-Item -LiteralPath $Request -Force
    if ($item.Length -gt 16 -or (Test-Linked $item)) { return $null }
    $stream = New-Object IO.FileStream($Request, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        # Checked again while it is open, so it cannot be swapped between the check and the read.
        $item = Get-Item -LiteralPath $Request -Force
        if ($stream.Length -gt 16 -or (Test-Linked $item)) { return $null }
        $bytes = New-Object byte[] 16
        $read = $stream.Read($bytes, 0, 16)
        [Text.Encoding]::ASCII.GetString($bytes, 0, $read)
    } finally {
        $stream.Dispose()
    }
}

if ($Start.IsPresent -eq $Save.IsPresent) {
    Write-Host 'Give -Start or -Save.'
    exit 2
}
# The setup script makes the folder; without it, or if it is a link, there is nowhere to answer.
$folder = Get-Item -LiteralPath $Output -Force -ErrorAction SilentlyContinue
if (-not $folder -or -not $folder.PSIsContainer -or ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    Write-Host ("Not answering: {0} is missing or is a link." -f $Output)
    exit 1
}
try {
    # wpr's temporary files go to the administrators' folder too, never to the user's TEMP. The setup script makes
    # it; if it is gone it is made again with the folder's own permissions, as the setup script would.
    if (-not [IO.Directory]::Exists($Temp)) { [IO.Directory]::CreateDirectory($Temp, [IO.Directory]::GetAccessControl($Output)) | Out-Null }
    if ([IO.File]::GetAttributes($Temp) -band [IO.FileAttributes]::ReparsePoint) {
        Write-Result ("failed: {0} is a link" -f $Temp)
        exit 1
    }
    $env:TEMP = $Temp
    $env:TMP = $Temp

    if ($Start) {
        $why = Start-Recording
        if ($why) { Write-Result "failed: $why"; exit 1 }
        Write-Result 'recording'
        exit 0
    }

    $reason = Read-Reason
    if ($reason -ceq 'cancel') {
        # wpr also fails when nothing records, so a failure is said but is not an error.
        $cancelled = Invoke-Wpr -cancel
        if ($cancelled.Code -eq 0) { Write-Result 'cancelled' } else { Write-Result ('nothing to cancel: ' + (Get-WprFailure $cancelled)) }
        exit 0
    }
    if ($Reasons -cnotcontains $reason) {
        Write-Result 'failed: the request named no known reason'
        exit 1
    }

    $file = 'trace-{0}-{1}.etl' -f [DateTime]::Now.ToString('yyyyMMdd-HHmmss'), $reason
    # No symbol files: making them can take longer than the launcher waits.
    $stopped = Invoke-Wpr -stop ([IO.Path]::Combine($Output, $file)) -skipPdbGen
    # Recording starts again whatever the stop did, so a failed save does not end the recording for good.
    $why = Start-Recording
    if ($stopped.Code -ne 0) {
        $line = 'failed: ' + (Get-WprFailure $stopped)
        if ($why) { $line += "; recording again failed: $why" }
        Write-Result $line
        exit 1
    }
    if ($why) { Write-Result "saved $file; recording again failed: $why"; exit 1 }
    Write-Result "saved $file"
    exit 0
} catch {
    try { Write-Result ("failed: {0}" -f $_.Exception.Message) } catch { }
    exit 1
}
