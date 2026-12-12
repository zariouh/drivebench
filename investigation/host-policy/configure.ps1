function Set-ReplayHostPolicy([string]$Path, [string]$Policy) {
    $config = Get-Content -Raw "$Path" | ConvertFrom-Json -AsHashtable
    switch ($Policy) {
        'A' { return } # Keep the exact original file.
        'B' { $config.runtimeOptions.configProperties['System.Runtime.TieredCompilation.QuickJitForLoops'] = $false }
        'C' { $config.runtimeOptions.configProperties['System.Runtime.TieredCompilation'] = $false }
        default { throw "Unexpected policy $Policy" }
    }
    $config | ConvertTo-Json -Depth 10 | Set-Content -Encoding utf8 "$Path"
}

function Clear-ReplayRuntimeOverrides {
    # Keep the hostconfig as the only experimental runtime setting. This affects this job's environment only.
    Get-ChildItem Env: | Where-Object { $_.Name -match '^(DOTNET|COMPlus)_(Tiered|TC_|OSR_|ReadyToRun|ZapDisable|Jit)' } |
        ForEach-Object { Remove-Item "Env:$($_.Name)" }
}
