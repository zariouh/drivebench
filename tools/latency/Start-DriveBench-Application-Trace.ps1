$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$launcher = Join-Path $root 'DriveBench.exe'
if (!(Test-Path -LiteralPath $launcher)) { throw 'Extract the complete DriveBench ZIP first.' }

$desktop = [Environment]::GetFolderPath('DesktopDirectory')
$suffix = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,6)
$env:DRIVEBENCH_LATENCY_TRACE_DIR = Join-Path $desktop "DriveBench-latency-$suffix"
New-Item -ItemType Directory -Path $env:DRIVEBENCH_LATENCY_TRACE_DIR | Out-Null
Start-Process -FilePath $launcher -WorkingDirectory $root
