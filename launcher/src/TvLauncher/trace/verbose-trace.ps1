# Keeps a Windows Performance Recorder trace in memory for the TV launcher's
# verbose log, and saves it to disk when the launcher asks.
#
# Run only by the two scheduled tasks setup\minipc-verbose-trace.ps1 makes, with
# highest privileges (WPR needs them; the launcher has none):
#   TvLauncherTraceStart  -Start  at each launcher start while Verbose.Trace is on
#   TvLauncherTraceSave   -Save   when the launcher saw a black spell, a quiet key
#                                 or a mark
#
# -Start  cancels a recording left from before and starts the GPU,
#         DesktopComposition and Video profiles (WPR keeps them in memory, so only
#         about the last minute is kept).
# -Save   reads the reason the launcher wrote to request.txt and accepts only
#         black, quiet-key or mark; stops the recording into
#         trace-<yyyyMMdd-HHmmss>-<reason>.etl; then starts it again.
# Each run answers in last-result.txt with one line: "recording",
# "saved <file>" (with "; recording again failed: <why>" if the new start failed),
# or "failed: <why>".
#
# Everything this script writes goes to -Output, C:\ProgramData\TvLauncher\traces,
# a folder the setup script gives to administrators (the launcher's user may only
# read and delete its files). The launcher's own folder,
# <UserProfile>\AppData\Local\TvLauncher\verbose\traces, is only read: request.txt,
# at most 16 bytes, never a link, compared with the three reasons and nothing else.
# -UserProfile is fixed in the tasks by the setup script. Nothing here reads the
# user's environment, and modules load from Windows' own folder only, so nothing
# the user can change runs in this elevated script.

param(
    [switch]$Start,
    [switch]$Save,
    [Parameter(Mandatory)][string]$UserProfile,
    [string]$Output = 'C:\ProgramData\TvLauncher\traces'
)

# First, before any command: the user's Documents modules folder comes first on the
# path otherwise, and a module there could stand in for a command used below.
$env:PSModulePath = "$PSHOME\Modules"
$ErrorActionPreference = 'Stop'
$Reasons = @('black', 'quiet-key', 'mark')
$Wpr = [IO.Path]::Combine([Environment]::SystemDirectory, 'wpr.exe')
$Request = [IO.Path]::Combine($UserProfile, 'AppData\Local\TvLauncher\verbose\traces\request.txt')

function Invoke-Wpr {
    # wpr writes its errors to stderr, which with Stop would end the script.
    $ErrorActionPreference = 'Continue'
    $text = & $Wpr @args 2>&1 | Out-String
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
    $r = Invoke-Wpr -start GPU -start DesktopComposition -start Video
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
    if ($Start) {
        $why = Start-Recording
        if ($why) { Write-Result "failed: $why"; exit 1 }
        Write-Result 'recording'
        exit 0
    }

    $reason = Read-Reason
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
