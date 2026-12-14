param([string] $Candidate)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class SetupWindow {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(IntPtr className, string title);
}
'@

$zip = Join-Path $env:RUNNER_TEMP 'published-phase11.zip'
$folder = Join-Path $env:RUNNER_TEMP 'Published Phase 11 Receiver'
if ($Candidate) { $zip = (Resolve-Path -LiteralPath $Candidate).Path }
else {
    $url = 'https://github.com/zariouh/drivebench/releases/download/windows-phase11-receiver-v0.3.55/DriveBench-Windows-Receiver-0.3.55-Host-0.3.35-Receiver-ReadyToRun-x64.zip'
    & curl.exe --fail --silent --show-error --location --retry 2 -o $zip $url
    if ($LASTEXITCODE -ne 0) { throw 'Published Windows asset download failed' }
    $checksum = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($checksum -ne '763e6386e31c1811afdeafd8639939b5730ef96d0ec65d6cff83f943ebcf6a88') { throw 'Phase 11 ZIP SHA-256 mismatch' }
}
Expand-Archive -Path $zip -DestinationPath $folder
& (Join-Path $folder 'DriveBench.exe') | Out-Null

function Wait-For([scriptblock]$Check, [string]$Description, [int]$Seconds = 20) {
    $until = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        $result = & $Check
        if ($result) { return $result }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $until)
    throw "Did not find $Description"
}

$receiver = $null
try {
    $receiver = Wait-For {
        Get-Process 'DriveBench.Receiver' -ErrorAction SilentlyContinue |
            Where-Object { $_.MainWindowHandle -ne 0 -and $_.Path.StartsWith($folder, [StringComparison]::OrdinalIgnoreCase) } |
            Select-Object -First 1
    } 'the window from the ordinary portable launcher'
    $window = [Windows.Automation.AutomationElement]::FromHandle($receiver.MainWindowHandle)

    function Element([string]$Value, [bool]$ByName = $false, [bool]$Enabled = $false) {
        $property = if ($ByName) { [Windows.Automation.AutomationElement]::NameProperty }
            else { [Windows.Automation.AutomationElement]::AutomationIdProperty }
        $condition = New-Object Windows.Automation.PropertyCondition($property, $Value)
        $elements = $window.FindAll([Windows.Automation.TreeScope]::Descendants, $condition)
        foreach ($element in $elements) {
            if (!$element.Current.IsOffscreen -and (!$Enabled -or $element.Current.IsEnabled)) { return $element }
        }
    }

    function Invoke-Element($Element) {
        $Element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    }
    function Select-Element($Element) {
        $Element.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    }

    $usb = Wait-For { Element 'UsbChoice' $false $true } 'the visible Direct USB radio button'
    $null = Wait-For { Element 'LocalChoice' } 'the visible Wi-Fi / LAN radio button'
    Select-Element $usb
    $null = Wait-For { Element 'USB CONNECTION' $true } 'the selected USB setup'
    Select-Element (Wait-For { Element 'LocalChoice' $false $true } 'the LAN selector')
    $null = Wait-For { Element 'LOCAL CONNECTION' $true } 'the selected LAN setup'
    Write-Host '::notice::Normal packaged launcher and visible Windows transport selection passed.'

    $pair = Wait-For {
        $startButton = Element 'StartButton' $false $true
        $pairButton = Element 'ExplicitPairButton' $false $true
        $choose = Element 'ChooseAdapterButton' $false $true
        $missing = (Element 'No network connection found' $true) -or (Element 'Waiting for a local network' $true)
        if (Element 'NewQrButton' $false $true) { return @{ Ready = $true } }
        if ($pairButton) { return @{ Pair = $pairButton } }
        if ($startButton) { return @{ Start = $startButton } }
        if ($choose) { return @{ Choose = $choose } }
        if ($missing) { return @{ Missing = $true } }
    } 'LAN adapter discovery'
    if ($pair.Missing) {
        Write-Host '::warning::This Windows runner exposes no eligible LAN adapter for ordinary setup. QR generation could not be exercised.'
    } else {
        if ($pair.Choose) {
            Invoke-Element $pair.Choose
            $dialog = Wait-For {
                $handle = [SetupWindow]::FindWindow([IntPtr]::Zero, 'Choose a connection')
                if ($handle -ne [IntPtr]::Zero) {
                    $element = [Windows.Automation.AutomationElement]::FromHandle($handle)
                    if ($element.Current.ProcessId -eq $receiver.Id) { return $element }
                }
            } 'the native adapter picker'
            $button = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button)
            $adapter = $dialog.FindAll([Windows.Automation.TreeScope]::Descendants, $button) |
                Where-Object { $_.Current.IsEnabled -and $_.Current.Name -match ', (10\.|172\.|192\.168\.)' } |
                Select-Object -First 1
            if (!$adapter) { throw 'Adapter picker did not expose an eligible LAN choice' }
            Invoke-Element $adapter
        }
        if ($pair.Ready) { Invoke-Element (Wait-For { Element 'NewQrButton' $false $true } 'automatic listener') }
        elseif ($pair.Start) { Invoke-Element $pair.Start }
        else {
            $setup = Wait-For {
                if (Element 'NewQrButton' $false $true) { return @{ Pair = (Element 'NewQrButton' $false $true) } }
                $pairButton = Element 'ExplicitPairButton' $false $true
                if ($pairButton) { return @{ Pair = $pairButton } }
                $startButton = Element 'StartButton' $false $true
                if ($startButton) { return @{ Start = $startButton } }
            } 'Pair a phone or Start Receiver'
            if ($setup.Start) { Invoke-Element $setup.Start } else { Invoke-Element $setup.Pair }
        }
        if ($pair.Start -or $setup.Start) {
            Invoke-Element (Wait-For { Element 'NewQrButton' $false $true } 'Pair a phone on the prepared listener')
        }
        $null = Wait-For { Element 'Pairing QR code' $true } 'the Windows pairing QR'
        for ($attempt = 0; $attempt -lt 2; $attempt++) {
            Invoke-Element (Wait-For { Element 'Cancel pairing' $true $true } 'Cancel pairing')
            if ($attempt -eq 0) {
                Invoke-Element (Wait-For { Element 'NewQrButton' $false $true } 'Pair a phone after cancellation')
                $null = Wait-For { Element 'Pairing QR code' $true } 'a fresh pairing QR'
            }
        }
        Write-Host '::notice::Normal packaged Windows LAN QR generation, cancellation and regeneration passed.'
    }

    if (!$receiver.CloseMainWindow() -or !$receiver.WaitForExit(20000)) { throw 'Receiver did not shut down cleanly' }
    Write-Host "Packaged Receiver shut down cleanly."
} catch {
    if ($window) {
        foreach ($id in 'AdapterName','TransportLabel','SetupHint','RefreshAdapters','ChooseAdapterButton','StartButton','ExplicitPairButton','NewQrButton','Status') {
            try {
                $field = Element $id
                if ($field) {
                    $label = if ($id -in 'AdapterName') { 'present' } else { $field.Current.Name }
                    Write-Host "::notice title=Packaged setup state::$id $label enabled=$($field.Current.IsEnabled)"
                }
            } catch { }
        }
    }
    throw
} finally {
    if ($receiver -and !$receiver.HasExited) { Stop-Process -Id $receiver.Id -ErrorAction SilentlyContinue }
}
