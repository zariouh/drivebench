param([Parameter(Mandatory)][string] $Zip)

$ErrorActionPreference = 'Stop'
$scratch = Join-Path ([IO.Path]::GetTempPath()) ("DriveBench-test-" + [guid]::NewGuid())
$folder = Join-Path $scratch ("Game tools " + [char]0x00E9 + [char]0x6E2C)
$receiver = $null
try {
    New-Item -ItemType Directory -Path $scratch | Out-Null
    $timer = [Diagnostics.Stopwatch]::StartNew()
    [IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path -LiteralPath $Zip).Path, $folder)
    $entries = @(Get-ChildItem -LiteralPath $folder -Force | Sort-Object Name | ForEach-Object Name)
    if (($entries -join '|') -ne 'app|docs|DriveBench.exe|licenses|README.txt|tools') {
        throw "Unexpected portable root: $($entries -join ', ')"
    }

    $manifest = [IO.Path]::GetFullPath((Join-Path $folder 'docs/SHA256SUMS.txt'))
    $expected = @{}
    foreach ($line in Get-Content -LiteralPath $manifest) {
        $hash, $name = $line -split '  ', 2
        if ($hash -notmatch '^[0-9a-f]{64}$' -or !$name -or $expected.ContainsKey($name) -or
            $name -match '(^/|[\\:]|(^|/)\.\.(/|$))') { throw "Invalid package inventory: $line" }
        $expected.Add($name, $hash)
    }
    $files = @(Get-ChildItem -LiteralPath $folder -File -Recurse)
    if ($files.Length -ne $expected.Count + 1) { throw 'Unexpected files in the ZIP.' }
    foreach ($file in $files) {
        if ($file.FullName -eq $manifest) { continue }
        $name = [IO.Path]::GetRelativePath($folder, $file.FullName).Replace('\', '/')
        if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne $expected[$name]) {
            throw "Unexpected file or incorrect checksum: $name"
        }
    }
    if (@($files | Where-Object Name -eq 'coreclr.dll').Count -ne 1) {
        throw 'The package must contain one shared runtime.'
    }

    $launcher = Join-Path $folder 'DriveBench.exe'
    $expectedReceiver = [IO.Path]::GetFullPath((Join-Path $folder 'app/DriveBench.Receiver.exe'))
    $expectedRuntime = [IO.Path]::GetFullPath((Join-Path $folder 'app/coreclr.dll'))
    $startedAt = Get-Date
    $phase4 = $env:DRIVEBENCH_PHASE4_TEST -eq '1'
    if ($phase4) {
        $env:DRIVEBENCH_LATENCY_TRACE_DIR = Join-Path $scratch 'receiver-startup'
        $env:DRIVEBENCH_IPC_MODE = 'both'
        $env:DRIVEBENCH_HOST_TIERING = 'default'
        $env:DRIVEBENCH_FEEDBACK_MODE = 'dedicated'
        $env:DOTNET_TieredCompilation = '0'
    }
    $timer.Restart()
    $starter = Start-Process -FilePath $launcher -WorkingDirectory $scratch -PassThru
    if (!$starter.WaitForExit(15000) -or $starter.ExitCode -ne 0) {
        throw 'The portable launcher failed or remained running.'
    }
    do {
        $receiver = Get-Process -Name 'DriveBench.Receiver' -ErrorAction SilentlyContinue |
            Where-Object Path -eq $expectedReceiver | Select-Object -First 1
        if ($receiver -and $receiver.MainWindowHandle -ne 0) { break }
        Start-Sleep -Milliseconds 100
    } while ($timer.Elapsed.TotalSeconds -lt 15)
    if (!$receiver -or $receiver.MainWindowHandle -eq 0) { throw 'Receiver window did not open.' }
    if (!($receiver.Modules | Where-Object FileName -eq $expectedRuntime)) {
        throw 'Receiver did not load CoreCLR beside the packaged application.'
    }
    Write-Output "::notice::Portable Receiver window appeared after $($timer.ElapsedMilliseconds) ms on this runner."
    if ($phase4) {
        $startup = Get-Content -LiteralPath (Join-Path $env:DRIVEBENCH_LATENCY_TRACE_DIR 'receiver-startup.txt') -Raw
        if ($startup -notlike "process=receiver,runtime=.NET *,tiering-env=0,host-tiering=default,feedback=dedicated,ipc=both,source=$env:GITHUB_SHA*") {
            throw "Packaged Receiver startup profile mismatch: $startup"
        }
        Write-Output "::notice title=Packaged Receiver startup::$($startup.Trim())"
        Remove-Item Env:DRIVEBENCH_LATENCY_TRACE_DIR,Env:DRIVEBENCH_IPC_MODE,Env:DRIVEBENCH_HOST_TIERING,Env:DRIVEBENCH_FEEDBACK_MODE,Env:DOTNET_TieredCompilation
    }
    # Retain the OS process handle before closing a process discovered by Get-Process.
    # Windows can otherwise retire it before the exit code is retrieved.
    $null = $receiver.Handle
    if (!$receiver.CloseMainWindow()) { throw 'Could not send close to the packaged Receiver window.' }
    if (!$receiver.WaitForExit(15000)) { throw 'The packaged Receiver did not exit within 15 seconds.' }
    if ($receiver.ExitCode -ne 0) {
        $crash = Get-WinEvent -FilterHashtable @{
            LogName = 'Application'
            ProviderName = '.NET Runtime'
            Id = 1026
            StartTime = $startedAt
        } -ErrorAction SilentlyContinue | Where-Object Message -Match 'DriveBench[.]Receiver[.]exe' |
            Select-Object -First 1 -ExpandProperty Message
        throw "The packaged Receiver exited with code $($receiver.ExitCode). $crash"
    }

    $modes = if ($env:DRIVEBENCH_PHASE2_TEST -eq '1') { 'async', 'reader', 'writer', 'both' } else { 'async' }
    foreach ($mode in $modes) {
        $env:DRIVEBENCH_IPC_MODE = $mode
        dotnet run --project tests/DriveBench.NetworkTests -c Release -- --portable-host ([IO.Path]::GetFullPath((Join-Path $folder 'app/DriveBench.Host.exe')))
        if ($LASTEXITCODE -ne 0) { throw "Packaged Host smoke check failed for IPC $mode." }
    }
    Remove-Item Env:DRIVEBENCH_IPC_MODE -ErrorAction SilentlyContinue
    if ($env:DRIVEBENCH_PHASE4_TEST -eq '1') {
        $env:DRIVEBENCH_IPC_MODE = 'both'
        $env:DRIVEBENCH_HOST_TIERING = 'default'
        $env:DRIVEBENCH_RECEIVER_TIERING = 'default'
        $env:DRIVEBENCH_FEEDBACK_MODE = 'dedicated'
        & (Join-Path $folder 'tools/Start-DriveBench-Application-Trace.ps1') -DescribeOnly
        foreach ($profile in 'T0', 'TH', 'TR', 'TB') {
            $results = Join-Path $scratch $profile
            dotnet run --project tests/DriveBench.NetworkTests -c Release -- --phase4-trial (Join-Path $folder 'app/DriveBench.Host.exe') $results 4 $profile dedicated '-' 0
            if ($LASTEXITCODE -ne 0) { throw "Packaged feedback smoke check failed for $profile." }
            $hostTier = if ($profile -in 'TH', 'TB') { '0' } else { 'default' }
            $receiverTier = if ($profile -in 'TR', 'TB') { '0' } else { 'default' }
            foreach ($component in 'host', 'receiver') {
                $expectedTier = if ($component -eq 'host') { $hostTier } else { $receiverTier }
                $identity = Get-ChildItem $results -Filter "drivebench-latency-$component-*.csv" |
                    Get-Content | Where-Object { $_ -like 'execution_profile,*' }
                if ($identity -notlike "*,tiering-env=$expectedTier,*,feedback=dedicated,ipc=both,*") {
                    throw "Unexpected packaged $component metadata for $profile. Observed $identity"
                }
            }
        }
        Remove-Item Env:DRIVEBENCH_IPC_MODE,Env:DRIVEBENCH_HOST_TIERING,Env:DRIVEBENCH_RECEIVER_TIERING,Env:DRIVEBENCH_FEEDBACK_MODE
    }
    Write-Output "::notice::Portable ZIP verified with $($files.Length) files and two root files."
} finally {
    if ($receiver -and !$receiver.HasExited) { Stop-Process -Id $receiver.Id -Force }
    if (Test-Path -LiteralPath $scratch) { Remove-Item -LiteralPath $scratch -Recurse -Force }
}
