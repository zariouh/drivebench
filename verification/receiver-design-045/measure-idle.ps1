param([Parameter(Mandatory)][string] $Candidate)

$ErrorActionPreference = 'Stop'
$root = Join-Path $env:RUNNER_TEMP 'Receiver warmed idle comparison'
$null = New-Item -ItemType Directory -Force $root
$baseline = Join-Path $root 'baseline.zip'
$release = 'https://github.com/zariouh/drivebench/releases/download/windows-receiver-redesign-v0.3.44/DriveBench-Windows-Receiver-0.3.44-Host-0.3.33-x64.zip'
Invoke-WebRequest $release -OutFile $baseline
if ((Get-FileHash -LiteralPath $baseline).Hash -ne '5a3a8a757d74415b44b2c4698cf2ad26fde8c39340ff84ba4ebf3ae479051d38') { throw 'Baseline checksum differs.' }
Expand-Archive -LiteralPath $baseline -DestinationPath "$root/baseline"
Expand-Archive -LiteralPath $Candidate -DestinationPath "$root/redesign"
if ((Get-Content -Raw "$root/redesign/docs/SOURCE_COMMIT.txt").Trim() -ne '4fad4817243dc828d8ff802c61969dcdd51745bb') { throw 'Unexpected redesign revision.' }

function Measure-Run([string] $Name, [string] $Label) {
    $executable = Join-Path $root "$Name/app/DriveBench.Receiver.exe"
    $launcher = Join-Path $root "$Name/DriveBench.exe"
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $null = Start-Process -FilePath $launcher -PassThru
    do {
        Start-Sleep -Milliseconds 60
        $receiver = Get-Process -Name DriveBench.Receiver -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $executable -and $_.MainWindowHandle -ne 0 } | Select-Object -First 1
    } while (!$receiver -and $clock.Elapsed.TotalSeconds -lt 20)
    if (!$receiver) { throw "Receiver window did not open for $Label." }
    $startupMs = $clock.ElapsedMilliseconds
    try {
        Start-Sleep -Seconds 12
        $receiver.Refresh()
        $cpu = $receiver.TotalProcessorTime.TotalMilliseconds
        $beforeHandles = $receiver.HandleCount
        $beforeThreads = $receiver.Threads.Count
        $clock.Restart()
        Start-Sleep -Seconds 25
        $receiver.Refresh()
        $ms = $clock.ElapsedMilliseconds
        $afterCpu = [math]::Round($receiver.TotalProcessorTime.TotalMilliseconds - $cpu, 2)
        [pscustomobject]@{
            Trial = $Label; LaunchToWindowMs = $startupMs; MeasuredMs = $ms; CpuMs = $afterCpu
            OneCorePercent = [math]::Round($afterCpu * 100 / $ms, 3); WorkingSetBytes = $receiver.WorkingSet64
            HandlesBefore = $beforeHandles; HandlesAfter = $receiver.HandleCount
            ThreadsBefore = $beforeThreads; ThreadsAfter = $receiver.Threads.Count
        }
    } finally {
        if (!$receiver.CloseMainWindow() -or !$receiver.WaitForExit(12000)) { throw "Receiver did not retire for $Label." }
        $receiver.Dispose()
    }
}

$results = @(
    Measure-Run baseline 'baseline-first'
    Measure-Run redesign 'redesign-first'
    Measure-Run redesign 'redesign-second'
    Measure-Run baseline 'baseline-second'
)
$results | Export-Csv -NoTypeInformation receiver-idle.csv
foreach ($row in $results) {
    $values = ($row | ConvertTo-Json -Compress).Replace('%','%25')
    Write-Output "::notice title=Warmed Receiver idle::$values"
}
