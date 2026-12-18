param([string] $Destination = 'artifacts/portable', [switch] $StartupCandidates, [switch] $SkipReadyToRun, [switch] $ReceiverReadyToRunOnly)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
Push-Location $projectRoot
$publishRoot = Join-Path ([IO.Path]::GetTempPath()) ("DriveBench-publish-" + [guid]::NewGuid())
try {
    $releaseRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
    New-Item -ItemType Directory -Path $releaseRoot -Force | Out-Null
    if (Get-ChildItem -LiteralPath $releaseRoot -Force | Select-Object -First 1) {
        throw 'The portable package destination must be empty.'
    }
    New-Item -ItemType Directory -Path $publishRoot | Out-Null

    foreach ($component in 'Receiver', 'Host', 'Capture') {
        dotnet publish "src/DriveBench.$component" -c Release -r win-x64 --self-contained true -o (Join-Path $publishRoot $component) `
            -p:RuntimeFrameworkVersion=10.0.14 -p:DriveBenchExecutionLab=false -p:DriveBenchSoakWindows=false `
            -p:DriveBenchMinimalDiagnostics=true -p:DriveBenchFlightRecorder=false -p:DriveBenchHostFlightRecorder=false
        if ($LASTEXITCODE -ne 0) { throw "$component publish failed." }
    }
    $stage = Join-Path $publishRoot 'stage'
    foreach ($relative in 'app', 'tools', 'docs', 'licenses') {
        New-Item -ItemType Directory -Path (Join-Path $stage $relative) -Force | Out-Null
    }
    $app = Join-Path $stage 'app'
    foreach ($component in 'Receiver', 'Host', 'Capture') {
        $root = Join-Path $publishRoot $component
        Get-ChildItem -LiteralPath $root -File -Recurse | ForEach-Object {
            $relative = [IO.Path]::GetRelativePath($root, $_.FullName)
            $target = Join-Path $app $relative
            if (!(Test-Path -LiteralPath $target)) {
                New-Item -ItemType Directory -Path (Split-Path $target -Parent) -Force | Out-Null
                Copy-Item -LiteralPath $_.FullName -Destination $target
            } elseif ((Get-FileHash -LiteralPath $_.FullName).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {
                # Keep the WPF implementation from Receiver in place of the console facade.
                if ($relative -ne 'WindowsBase.dll') { throw "Unexpected shared dependency mismatch: $relative" }
            }
        }
    }

    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    $vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if ($LASTEXITCODE -ne 0 -or !$vs) { throw 'The MSVC x64 build tools are required to build the portable launcher.' }
    $shell = Join-Path $vs 'Common7/Tools/Launch-VsDevShell.ps1'
    & $shell -Arch amd64 -HostArch amd64 -SkipAutomaticLocation | Out-Null
    $compilerLog = & cl.exe /nologo /std:c17 /W4 /WX /MT /O2 /utf-8 "/Fo$publishRoot/launcher.obj" "/Fe$stage/DriveBench.exe" tools/windows/Launcher.c /link /SUBSYSTEM:WINDOWS /Brepro user32.lib 2>&1
    if ($LASTEXITCODE -ne 0) { throw ("Portable launcher build failed. " + ($compilerLog -join ' ')) }
    $compilerLog | Write-Output

    Copy-Item tools/windows/README.txt $stage
    Copy-Item WIFI-GETTING-STARTED.md,WIFI_PROTOCOL.md,docs/WINDOWS-ARCHITECTURE.md (Join-Path $stage 'docs')
    Copy-Item tools/latency/Run-DriveBench-Application-Trace.cmd,tools/latency/Start-DriveBench-Application-Trace.ps1,tools/latency/report.py (Join-Path $stage 'tools')
    Copy-Item LICENSE,VIGEMCLIENT-LICENSE.txt,QRCODER-LICENSE.txt,LICENSE.dotnet.txt,THIRD-PARTY-NOTICES.dotnet.txt,THIRD-PARTY-NOTICES.md (Join-Path $stage 'licenses')
    Copy-Item src/DriveBench.Receiver/Assets/Fonts/OFL.txt,src/DriveBench.Receiver/Assets/Lucide-LICENSE.txt (Join-Path $stage 'licenses')

    $revision = git rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $revision -notmatch '^[a-f0-9]{40}$') { throw 'Source revision unavailable.' }
    if ($env:GITHUB_SHA -and $revision -ne $env:GITHUB_SHA) { throw 'Source revision differs from the workflow commit.' }
    $versions = @{}
    foreach ($component in 'Receiver', 'Host', 'Capture', 'Core', 'Transport') {
        $name = "DriveBench.$component"
        [xml]$project = Get-Content "src/$name/$name.csproj"
        $declared = ($project.Project.PropertyGroup.Version | Where-Object { $_ }) -split '-'
        $dll = Join-Path $app "$name.dll"
        $actual = [Reflection.AssemblyName]::GetAssemblyName($dll).Version
        $product = [Diagnostics.FileVersionInfo]::GetVersionInfo($dll).ProductVersion
        if ($actual.ToString() -ne "$($declared[0]).0" -or $product -notlike "*+$revision" -or
            ($component -in 'Receiver', 'Host', 'Capture' -and !(Test-Path -LiteralPath (Join-Path $app "$name.exe")))) {
            throw "The packaged $component does not match the declared version and source revision."
        }
        $versions[$component] = $actual.ToString(3)
    }
    $revision | Set-Content -Encoding ascii (Join-Path $stage 'docs/SOURCE_COMMIT.txt')
    function Write-PortableZip([string] $Name) {
        $manifest = Join-Path $stage 'docs/SHA256SUMS.txt'
        Get-ChildItem -LiteralPath $stage -File -Recurse | Where-Object FullName -ne $manifest | Sort-Object FullName | ForEach-Object {
            $path = [IO.Path]::GetRelativePath($stage, $_.FullName).Replace('\', '/')
            "$((Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant())  $path"
        } | Set-Content -Encoding utf8NoBOM $manifest

        $zip = [IO.Compression.ZipFile]::Open((Join-Path $releaseRoot $Name), [IO.Compression.ZipArchiveMode]::Create)
        try {
            Get-ChildItem -LiteralPath $stage -File -Recurse | Sort-Object FullName | ForEach-Object {
                $path = [IO.Path]::GetRelativePath($stage, $_.FullName).Replace('\', '/')
                $entry = $zip.CreateEntry($path, [IO.Compression.CompressionLevel]::Optimal)
                $entry.LastWriteTime = [DateTimeOffset]'2000-01-01T00:00:00Z'
                $source = [IO.File]::OpenRead($_.FullName)
                try {
                    $destinationStream = $entry.Open()
                    try { $source.CopyTo($destinationStream) }
                    finally { $destinationStream.Dispose() }
                } finally { $source.Dispose() }
            }
        } finally { $zip.Dispose() }
    }

    $stem = "DriveBench-Windows-Receiver-$($versions.Receiver)-Host-$($versions.Host)"
    if ($StartupCandidates -or $ReceiverReadyToRunOnly) {
        if ($ReceiverReadyToRunOnly -and $SkipReadyToRun) { throw 'Conflicting ReadyToRun options' }
        if (!$ReceiverReadyToRunOnly) { Write-PortableZip "$stem-Conventional-x64.zip" }
        if ($SkipReadyToRun) {
            $revision | Set-Content -Encoding ascii (Join-Path $releaseRoot 'WINDOWS_SOURCE_COMMIT.txt')
            return
        }
        $experiment = Join-Path $publishRoot 'ReadyToRun'
        dotnet publish src/DriveBench.Receiver -c Release -r win-x64 --self-contained true -o $experiment `
            -p:RuntimeFrameworkVersion=10.0.14 -p:DriveBenchExecutionLab=false -p:DriveBenchSoakWindows=false `
            -p:DriveBenchMinimalDiagnostics=true -p:DriveBenchFlightRecorder=false -p:DriveBenchHostFlightRecorder=false `
            -p:DriveBenchReceiverReadyToRun=true -p:PublishReadyToRun=true -p:PublishReadyToRunComposite=false
        if ($LASTEXITCODE -ne 0) { throw 'Receiver-only ReadyToRun publish failed.' }
        # Verify the SDK's actual output before composing the experimental ZIP.
        $normalReceiver = Join-Path $publishRoot 'Receiver'
        Get-ChildItem -LiteralPath $experiment -File -Recurse -Filter '*.dll' | ForEach-Object {
            $relative = [IO.Path]::GetRelativePath($experiment, $_.FullName)
            if ($relative -ne 'DriveBench.Receiver.dll' -and
                (Get-FileHash -LiteralPath $_.FullName).Hash -ne (Get-FileHash -LiteralPath (Join-Path $normalReceiver $relative)).Hash) {
                throw "ReadyToRun publish changed a shared DLL: $relative"
            }
        }
        $image = Join-Path $experiment 'DriveBench.Receiver.dll'
        if ([Reflection.AssemblyName]::GetAssemblyName($image).Version.ToString(3) -ne $versions.Receiver -or
            [Diagnostics.FileVersionInfo]::GetVersionInfo($image).ProductVersion -notlike "*+$revision") {
            throw 'ReadyToRun Receiver version or source mismatch.'
        }
        Copy-Item -LiteralPath $image -Destination $app -Force
        if ($ReceiverReadyToRunOnly) { Write-PortableZip "$stem-Receiver-ReadyToRun-x64.zip" }
        else { Write-PortableZip "$stem-Receiver-ReadyToRun-Experiment-x64.zip" }
    } else {
        Write-PortableZip "$stem-x64.zip"
    }
    $revision | Set-Content -Encoding ascii (Join-Path $releaseRoot 'WINDOWS_SOURCE_COMMIT.txt')
} finally {
    if (Test-Path -LiteralPath $publishRoot) { Remove-Item -LiteralPath $publishRoot -Recurse -Force }
    Pop-Location
}
