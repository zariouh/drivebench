function Start-ReadinessTrace([string]$Collector, [string]$Output) {
    $env:DRIVEBENCH_TRACE_JIT = '1'
    $trace = Start-Process -PassThru dotnet.exe -ArgumentList @("`"$Collector`"",'capture',"`"$Output`"") -RedirectStandardOutput "$Output/etw.stdout" -RedirectStandardError "$Output/etw.stderr"
    $wait = [Diagnostics.Stopwatch]::StartNew()
    while (!(Test-Path "$Output/etw-ready")) {
        if ($trace.HasExited -or $wait.Elapsed.TotalSeconds -gt 12) {
            if (!$trace.HasExited) { Stop-Process -Id $trace.Id -Force }
            throw ('ETW did not start. ' + ((Get-Content "$Output/etw.stderr" -Tail 8) -join ' '))
        }
        Start-Sleep -Milliseconds 100
    }
    return $trace
}

function Stop-ReadinessTrace([Diagnostics.Process]$Trace, [string]$Collector, [string]$Output) {
    New-Item -Type File -Force "$Output/etw-stop" | Out-Null
    if (!$Trace.WaitForExit(10000)) {
        Stop-Process -Id $Trace.Id -Force
        throw 'ETW did not retire'
    }
    if ($Trace.ExitCode -ne 0) { throw 'ETW capture failed' }
    & dotnet.exe "$Collector" extract "$Output"
    if ($LASTEXITCODE) { throw 'ETW extraction failed' }
}
