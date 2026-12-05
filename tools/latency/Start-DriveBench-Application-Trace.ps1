param([switch] $DescribeOnly)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$launcher = Join-Path $root 'DriveBench.exe'
$appHost = Join-Path $root 'app/DriveBench.Host.dll'
$source = (Get-Content -LiteralPath (Join-Path $root 'docs/SOURCE_COMMIT.txt') -Raw).Trim()
$hostVersion = (Get-Item -LiteralPath $appHost).VersionInfo.ProductVersion
if (!(Test-Path -LiteralPath $launcher) -or $source -notmatch '^[0-9a-f]{40}$' -or
    $hostVersion -notlike "*-optimized-loop+$source") {
    throw 'Extract the entire Phase 5 archive to a fresh folder.'
}

$ipc = $env:DRIVEBENCH_IPC_MODE
$feedback = $env:DRIVEBENCH_FEEDBACK_MODE
$hostTier = $env:DRIVEBENCH_HOST_TIERING
$receiverTier = $env:DRIVEBENCH_RECEIVER_TIERING
if ($ipc -ne 'both' -or $feedback -notin @('async', 'dedicated') -or
    $hostTier -notin @('default', 'off') -or $receiverTier -notin @('default', 'off')) {
    throw 'Choose a profile from Run-DriveBench-Application-Trace.cmd.'
}
$prefix = "DriveBench-phase5-$ipc-$feedback-h$hostTier-r$receiverTier-$($source.Substring(0,8))"
$description = @(
    "source=$source", "host-build=$hostVersion", "ipc=$ipc", "feedback=$feedback",
    "host-tiering=$hostTier", "receiver-tiering=$receiverTier"
)
$description
if ($DescribeOnly) { return }

$desktop = [Environment]::GetFolderPath('DesktopDirectory')
$suffix = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,6)
$env:DRIVEBENCH_LATENCY_TRACE_DIR = Join-Path $desktop "$prefix-$suffix"
New-Item -ItemType Directory -Path $env:DRIVEBENCH_LATENCY_TRACE_DIR | Out-Null
$description | Set-Content -Encoding UTF8 (Join-Path $env:DRIVEBENCH_LATENCY_TRACE_DIR 'execution-profile.txt')
Write-Host ('Save this folder after closing Receiver: ' + $env:DRIVEBENCH_LATENCY_TRACE_DIR)
Start-Process -FilePath $launcher -WorkingDirectory $root
