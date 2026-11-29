# Keeps a Windows Performance Recorder trace in memory for the TV launcher's
# verbose log, and saves it to disk when the launcher asks.
#
# Run only by the two scheduled tasks setup\minipc-verbose-trace.ps1 makes, with
# highest privileges (WPR needs them; the launcher has none):
#   TvLauncherTraceStart  -Start  at each launcher start while Verbose.Trace is on
#   TvLauncherTraceSave   -Save   when the launcher saw a black spell, a quiet key
#                                 or a mark
# -UserProfile is fixed in the tasks by the setup script; the folder used is
# <UserProfile>\AppData\Local\TvLauncher\verbose\traces, never one read from a file.
#
# -Start  cancels a recording left from before and starts the GPU,
#         DesktopComposition and Video profiles in memory, so only about the last
#         minute is kept.
# -Save   reads the reason the launcher wrote to request.txt and accepts only
#         black, quiet-key or mark; stops the recording into
#         trace-<yyyyMMdd-HHmmss>-<reason>.etl; then starts it again.
# Each run answers in last-result.txt with one line: "recording",
# "saved <file>" (with "; recording again failed: <why>" if the new start failed),
# or "failed: <why>".
#
# The folder belongs to the launcher, which is not elevated, so this script only
# compares what it reads with the three reasons (it never runs or evaluates it),
# and does nothing if the folder or a parent of it up to TvLauncher is a link.

param(
    [switch]$Start,
    [switch]$Save,
    [Parameter(Mandatory)][string]$UserProfile
)

$ErrorActionPreference = 'Stop'
$Reasons = @('black', 'quiet-key', 'mark')
$Wpr = Join-Path $env:SystemRoot 'System32\wpr.exe'
$Data = Join-Path $UserProfile 'AppData\Local\TvLauncher'
$Verbose = Join-Path $Data 'verbose'
$Traces = Join-Path $Verbose 'traces'
$Request = Join-Path $Traces 'request.txt'

function Invoke-Wpr {
    # wpr writes its errors to stderr, which with Stop would end the script.
    $ErrorActionPreference = 'Continue'
    $text = & $Wpr @args 2>&1 | Out-String
    [pscustomobject]@{ Code = $LASTEXITCODE; Text = $text.Trim() }
}

function Test-Linked {
    foreach ($dir in $Data, $Verbose, $Traces) {
        $item = Get-Item -LiteralPath $dir -Force -ErrorAction SilentlyContinue
        if (-not $item -or -not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { return $true }
    }
    $false
}

function Write-Result([string]$Line) {
    $temp = Join-Path $Traces 'last-result.tmp'
    [IO.File]::WriteAllText($temp, $Line)
    Move-Item -LiteralPath $temp -Destination (Join-Path $Traces 'last-result.txt') -Force
}

# Null when recording, else why not.
function Start-Recording {
    # Nothing to cancel is the usual case and not an error.
    Invoke-Wpr -cancel | Out-Null
    $r = Invoke-Wpr -start GPU -start DesktopComposition -start Video -recordingmode Memory
    if ($r.Code -ne 0) { return ("wpr -start exit {0}" -f $r.Code) }
    $null
}

if ($Start.IsPresent -eq $Save.IsPresent) {
    Write-Host 'Give -Start or -Save.'
    exit 2
}
# The launcher makes the folder before it starts a task; without it (or through a link) there is nowhere to answer.
if (Test-Linked) {
    Write-Host ("Not answering: {0} is missing or is a link." -f $Traces)
    exit 1
}

try {
    if ($Start) {
        $why = Start-Recording
        if ($why) { Write-Result "failed: $why"; exit 1 }
        Write-Result 'recording'
        exit 0
    }

    $reason = $null
    if (Test-Path -LiteralPath $Request -PathType Leaf) {
        $item = Get-Item -LiteralPath $Request -Force
        if ($item.Length -le 16 -and -not ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            $reason = [IO.File]::ReadAllText($Request)
        }
        Remove-Item -LiteralPath $Request -Force
    }
    if ($Reasons -cnotcontains $reason) {
        Write-Result 'failed: the request named no known reason'
        exit 1
    }

    $file = 'trace-{0}-{1}.etl' -f (Get-Date -Format 'yyyyMMdd-HHmmss'), $reason
    $stopped = Invoke-Wpr -stop (Join-Path $Traces $file)
    # Recording starts again whatever the stop did, so a failed save does not end the recording for good.
    $why = Start-Recording
    if ($stopped.Code -ne 0) {
        $line = "failed: wpr -stop exit {0}" -f $stopped.Code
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
