param(
    [Parameter(Mandatory)][string] $Zip,
    [string] $Collector,
    [switch] $FunctionalOnly,
    [Parameter(Mandatory)][string] $Evidence
)

$ErrorActionPreference = 'Stop'
$scratch = Join-Path ([IO.Path]::GetTempPath()) ("DriveBench-test-" + [guid]::NewGuid())
$folder = Join-Path $scratch ("Game tools " + [char]0x00E9 + [char]0x6E2C)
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

    $app = Join-Path $folder 'app'
    $launcher = Join-Path $folder 'DriveBench.exe'
    $expectedReceiver = Join-Path $app 'DriveBench.Receiver.exe'
    $expectedRuntime = Join-Path $app 'coreclr.dll'
    $receiverConfig = (Get-Content -Raw "$app/DriveBench.Receiver.runtimeconfig.json" | ConvertFrom-Json).runtimeOptions
    $hostConfig = (Get-Content -Raw "$app/DriveBench.Host.runtimeconfig.json" | ConvertFrom-Json).runtimeOptions
    if ($receiverConfig.configProperties.'System.Runtime.TieredCompilation' -ne $false -or
        $hostConfig.configProperties.'System.Runtime.TieredCompilation' -ne $true -or
        $hostConfig.configProperties.'System.Runtime.TieredCompilation.QuickJitForLoops' -ne $false) {
        throw 'Receiver and Host runtimeconfig policies differ from the integrated specification.'
    }
    # Native FileVersion uses the build number. Compare the runtime binary from the published Phase 5 ZIP.
    if ((Get-FileHash $expectedRuntime).Hash -ne '1bc65b8d45474b19adf3ca85ce881087aff599ffc72b2c1a323e878227757b65') {
        throw 'The portable runtime differs from the Phase 5 runtime.'
    }

    New-Item -ItemType Directory -Force -Path $Evidence | Out-Null
    $experimental = @('DRIVEBENCH_IPC_MODE', 'DRIVEBENCH_FEEDBACK_MODE', 'DRIVEBENCH_HOST_TIERING',
        'DRIVEBENCH_RECEIVER_TIERING', 'DRIVEBENCH_TIERING_PROFILE', 'DRIVEBENCH_PRECISE_OUTPUT_WAIT',
        'DRIVEBENCH_LATENCY_TRACE_DIR', 'DOTNET_TieredCompilation', 'COMPlus_TieredCompilation',
        'DOTNET_DefaultDiagnosticPortSuspend')
    $stale = @{ DRIVEBENCH_IPC_MODE = 'async'; DRIVEBENCH_FEEDBACK_MODE = 'async'; DRIVEBENCH_HOST_TIERING = 'off'
        DRIVEBENCH_RECEIVER_TIERING = 'default'; DRIVEBENCH_TIERING_PROFILE = 'T0'; DRIVEBENCH_PRECISE_OUTPUT_WAIT = '0' }

    function Verify-Receiver([string] $Name, [string] $Executable, [hashtable] $Overrides, [bool] $Tiered, [bool] $Record,
        [bool] $Observe = $true) {
        $capture = Join-Path $Evidence $Name
        New-Item -ItemType Directory -Path $capture | Out-Null
        $timing = Join-Path $capture 'compact'
        $start = [Diagnostics.ProcessStartInfo]::new($Executable)
        $start.UseShellExecute = $false
        $start.WorkingDirectory = $scratch # Deliberately outside the extracted package.
        foreach ($variable in $experimental) { $null = $start.Environment.Remove($variable) }
        foreach ($entry in $Overrides.GetEnumerator()) { $start.Environment[$entry.Key] = $entry.Value }
        if ($Record) { $start.Environment['DRIVEBENCH_LATENCY_TRACE_DIR'] = $timing }
        # Engineering observer only. Compilation policy is left to the binary and these explicit test overrides.
        if ($Observe) { $start.Environment['DOTNET_DefaultDiagnosticPortSuspend'] = '1' }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $opened = [Diagnostics.Process]::Start($start)
        $receiver = $null
        $observer = $null
        try {
            if ($Executable -eq $launcher) {
                if (!$opened.WaitForExit(15000) -or $opened.ExitCode -ne 0) { throw 'The root launcher failed.' }
                do {
                    $receiver = Get-Process -Name DriveBench.Receiver -ErrorAction SilentlyContinue |
                        Where-Object Path -eq $expectedReceiver | Select-Object -First 1
                    if (!$receiver) { Start-Sleep -Milliseconds 100 }
                } while (!$receiver -and $timer.Elapsed.TotalSeconds -lt 20)
            } else { $receiver = $opened }
            if (!$receiver) { throw "No Receiver for $Name." }

            if ($Observe) {
                $attach = [Diagnostics.ProcessStartInfo]::new((Get-Command dotnet).Source)
                $attach.UseShellExecute = $false
                foreach ($arg in $Collector, "$($receiver.Id)", $capture, 'resume') { $attach.ArgumentList.Add($arg) }
                $null = $attach.Environment.Remove('DOTNET_DefaultDiagnosticPortSuspend')
                $observer = [Diagnostics.Process]::Start($attach)
            }
            do {
                if ($receiver.HasExited -or ($observer -and $observer.HasExited)) { throw "Receiver or EventPipe exited early for $Name." }
                Start-Sleep -Milliseconds 100
                $receiver.Refresh()
            } while ($receiver.MainWindowHandle -eq 0 -and $timer.Elapsed.TotalSeconds -lt 30)
            if ($receiver.MainWindowHandle -eq 0 -or !($receiver.Modules | Where-Object FileName -eq $expectedRuntime)) {
                throw "The packaged Receiver window/runtime did not start for $Name."
            }
            if ($Record) {
                $profile = Get-Content -LiteralPath (Join-Path $timing 'receiver-startup.txt') -Raw
                if ($profile -notlike '*tiering-config=false*host-tiering=default,feedback=dedicated,ipc=both,diagnostics=minimal,recording=on,*') {
                    throw "Unexpected profile for ${Name}: $profile"
                }
                if ($Executable -eq $launcher -and $profile -notlike '*tiering-env=default,tiering-env-legacy=default,*') {
                    throw "The root launcher passed through a stale tiering setting: $profile"
                }
            } elseif (Test-Path -LiteralPath $timing) { throw "Unexpected recording for $Name." }

            if ($Observe) {
                New-Item -ItemType File (Join-Path $capture 'runtime-stop') | Out-Null
                if (!$observer.WaitForExit(15000) -or $observer.ExitCode -ne 0) { throw "EventPipe failed for $Name." }
                if ((Get-Content -LiteralPath (Join-Path $capture 'runtime-coverage.txt') -Raw).Trim() -ne 'events_lost=0') {
                    throw "Incomplete CLR trace for $Name."
                }
                $events = Import-Csv (Join-Path $capture 'runtime-events.csv')
                # Tiering applies to this entire process. The Receiver assembly can
                # run precompiled while Transport and Core still require the JIT.
                $jit = @($events | Where-Object { $_.event -eq 'jit-load' -and $_.method -match '^DriveBench\.(Receiver|Transport|Core)\.' })
                $tieredJit = @($jit | Where-Object tier -Match 'QuickJit|Tier0|Tier1')
                if ($jit.Count -eq 0 -or (($tieredJit.Count -gt 0) -ne $Tiered)) {
                    throw "Unexpected CLR compilation tier for ${Name}: $($jit.tier -join ', ')"
                }
                Write-Output "::notice title=Portable Receiver ${Name}::bundled CLR, app JIT tiers $($jit.tier | Sort-Object -Unique), recording=$Record"
            } else {
                Write-Output "::notice title=Portable Receiver ${Name}::normal launch and bundled CLR verified"
            }
            $null = $receiver.Handle
            if (!$receiver.CloseMainWindow() -or !$receiver.WaitForExit(15000) -or $receiver.ExitCode -ne 0) {
                throw "The packaged Receiver failed orderly shutdown for $Name."
            }
        } finally {
            if ($observer -and !$observer.HasExited) { $observer.Kill() }
            if ($receiver -and !$receiver.HasExited) { $receiver.Kill($true) }
            if (!$opened.HasExited) { $opened.Kill($true) }
        }
    }

    Verify-Receiver root-normal $launcher @{} $false $false $false
    Verify-Receiver direct-normal $expectedReceiver @{} $false $false $false
    if (!$FunctionalOnly) {
        if (!$Collector) { throw 'A CLR collector is required for the CLR verification suite.' }
        Verify-Receiver root-clean $launcher @{} $false $false
        Verify-Receiver root-stale $launcher ($stale + @{ DOTNET_TieredCompilation = '1'; COMPlus_TieredCompilation = '1' }) $false $true
        Verify-Receiver direct-clean $expectedReceiver @{} $false $false
        Verify-Receiver direct-priority $expectedReceiver ($stale + @{ DOTNET_TieredCompilation = '0'; COMPlus_TieredCompilation = '1' }) $false $true
        Verify-Receiver direct-external $expectedReceiver ($stale + @{ COMPlus_TieredCompilation = '1' }) $true $true
    }

    # The dry-run backend exercises the actual Host and native pipe on runners without ViGEmBus.
    foreach ($entry in $stale.GetEnumerator()) { [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value) }
    $env:DOTNET_TieredCompilation = '0'
    $env:COMPlus_TieredCompilation = '0'
    $env:DOTNET_TC_QuickJitForLoops = '1'
    $env:COMPlus_TC_QuickJitForLoops = '1'
    $env:DRIVEBENCH_REQUIRE_COMPACT_PACKAGE = '1'
    $outputLog = Join-Path $Evidence 'host-check.log'
    dotnet run --project tests/DriveBench.NetworkTests -c Release -- --portable-host (Join-Path $app 'DriveBench.Host.exe') 2>&1 | Tee-Object -FilePath $outputLog
    if ($LASTEXITCODE -ne 0) { throw 'Packaged Host failed with inherited experimental settings.' }
    Get-Content $outputLog | Where-Object { $_ -like 'PASS packaged Host high-resolution timer*' } | ForEach-Object { Write-Output "::notice::$_" }
    Write-Output "::notice::Portable ZIP verified with $($files.Length) files and two root files."
} finally {
    if (Test-Path -LiteralPath $scratch) { Remove-Item -LiteralPath $scratch -Recurse -Force }
}
