$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
Push-Location $projectRoot
try {
    dotnet publish src/DriveBench.Receiver -c Release -r win-x64 --self-contained true -o artifacts/receiver
    if ($LASTEXITCODE -ne 0) { throw 'Receiver publish failed' }
    dotnet publish src/DriveBench.Host -c Release -r win-x64 --self-contained true -o artifacts/host
    if ($LASTEXITCODE -ne 0) { throw 'Host publish failed' }
    dotnet publish src/DriveBench.Capture -c Release -r win-x64 --self-contained true -o artifacts/capture
    if ($LASTEXITCODE -ne 0) { throw 'Network capture publish failed' }
    $stage = Join-Path $projectRoot 'artifacts/drivebench-wifi-windows-x64'
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
    New-Item $stage -ItemType Directory | Out-Null
    Copy-Item artifacts/receiver/* $stage -Recurse
    foreach ($component in 'host', 'capture') {
        $root = (Resolve-Path "artifacts/$component").Path
        Get-ChildItem $root -File -Recurse | ForEach-Object {
            $relative = [IO.Path]::GetRelativePath($root, $_.FullName)
            $destination = Join-Path $stage $relative
            if (!(Test-Path $destination)) {
                New-Item (Split-Path $destination -Parent) -ItemType Directory -Force | Out-Null
                Copy-Item $_.FullName $destination
            } elseif ((Get-FileHash $_.FullName).Hash -ne (Get-FileHash $destination).Hash) {
                # Keep the WPF implementation instead of the console runtime facade.
                if ($relative -ne 'WindowsBase.dll') { throw "Unexpected shared runtime mismatch: $relative" }
            }
        }
    }
    # A previous interrupted publish can leave temporary dot-prefixed runtime copies.
    Get-ChildItem $stage -Force -File -Recurse | Where-Object { $_.Name -like '.*' } | Remove-Item
    Copy-Item HOLD_0310.md,HOLD_0310_BUILD_VERIFICATION.md,RECOVERY_039.md,RECOVERY_039_BUILD_VERIFICATION.md,WIFI-GETTING-STARTED.md,WIFI_PROTOCOL.md,NETWORK_BUILD_VERIFICATION.md,RECEIVER_036.md,RECEIVER_036_BUILD_VERIFICATION.md,WIFI_LOCK_REVIEW_2026-11-01.md,LICENSE,VIGEMCLIENT-LICENSE.txt,QRCODER-LICENSE.txt,LICENSE.dotnet.txt,THIRD-PARTY-NOTICES.dotnet.txt,THIRD-PARTY-NOTICES.md $stage
    Copy-Item tools/latency/README.md (Join-Path $stage 'LATENCY-CAPTURE.md')
    Copy-Item tools/latency/report.py,tools/latency/Record-DriveBench.cmd,tools/admission/DriveBenchAdmission.wprp,ADMISSION-DIAGNOSTICS.md $stage
    $stagePath = (Resolve-Path $stage).Path
    Get-ChildItem $stage -File -Recurse | Get-FileHash -Algorithm SHA256 | ForEach-Object {
        "$($_.Hash.ToLower())  $([IO.Path]::GetRelativePath($stagePath, $_.Path))"
    } | Set-Content (Join-Path $stage 'SHA256SUMS.txt')
} finally { Pop-Location }
