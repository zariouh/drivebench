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
function Await-Control([scriptblock]$Check, [string]$Description) {
    $until = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $result = & $Check
        if ($result) { return $result }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $until)
    throw "Did not find $Description"
}
function Find-Element([string]$Value, [bool]$ByName = $false) {
    $property = if ($ByName) { [Windows.Automation.AutomationElement]::NameProperty }
                else { [Windows.Automation.AutomationElement]::AutomationIdProperty }
    $condition = New-Object Windows.Automation.PropertyCondition($property, $Value)
    $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}
function Control([string]$Value, [bool]$ByName = $false) {
    Await-Control { $item = Find-Element $Value $ByName; if ($item -and $item.Current.IsEnabled) { $item } } $Value
}
function Dialog([string]$Name) {
    Await-Control {
        $handle = [SetupWindow]::FindWindow([IntPtr]::Zero, $Name)
        if ($handle -ne [IntPtr]::Zero) { [Windows.Automation.AutomationElement]::FromHandle($handle) }
    } $Name
}
function Invoke-Element($Element) {
    $Element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Toggle-Check([string]$Name) {
    $item = Control $Name $true
    $item.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
}
try {
    $fixture = 'tests/DriveBench.ReceiverVisuals/bin/Release/net10.0-windows/DriveBench.ReceiverVisuals.exe'
    & $fixture --empty-runner-seed
    if ($LASTEXITCODE) { throw 'DPAPI runner seed failed' }
    foreach ($v in '58','59') {
        Expand-Archive -LiteralPath (Get-Item "packages/*0.3.$v*.zip").FullName -DestinationPath "$env:RUNNER_TEMP/app-$v"
    }
    $remove = $true
    foreach ($v in '59','58','59') {
        $folder = "$env:RUNNER_TEMP\app-$v"
        & "$folder\DriveBench.exe" | Out-Null
        $receiver = Await-Control {
            Get-Process 'DriveBench.Receiver' -ErrorAction SilentlyContinue |
                Where-Object { $_.MainWindowHandle -ne 0 -and $_.Path.StartsWith($folder, [StringComparison]::OrdinalIgnoreCase) } |
                Select-Object -First 1
        } 'packaged Receiver'
        $window = $main = [Windows.Automation.AutomationElement]::FromHandle($receiver.MainWindowHandle)
        if ($remove) {
            $null = Control 'Waiting for USB tethering' $true
            Write-Host '::notice::Ordinary launcher restored USB without a tethering link.'
        }
        (Control 'SavedPhonesButton').GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        if ($remove) {
            $null = Control '1 / 10' $true
            Invoke-Element (Control 'ReviewPhonesButton')
            $window = Dialog 'Manage saved phones'
            Toggle-Check 'Select all'
            $null = Control 'Review removal (20)' $true
            Toggle-Check '1. Keep this phone'
            Invoke-Element (Control 'Review removal (19)' $true)
            $window = Dialog 'Forget selected phones?'
            Invoke-Element (Control 'Accept')
            $window = $main
            $null = Control '19 saved phones removed' $true
            Write-Host '::notice::Selected 20, retained the first phone, confirmed removal through both packaged dialogs and received the 19-phone toast.'
            $remove = $false
        }
        $null = Control 'Keep this phone' $true
        $pages = Find-Element 'SavedPageNumber'
        if ($pages -and !$pages.Current.IsOffscreen) { throw 'Unexpected pagination' }
        if (!$receiver.CloseMainWindow() -or !$receiver.WaitForExit(10000)) { throw 'Receiver shutdown failed' }
        & $fixture --inspect-retained
        if ($LASTEXITCODE) { throw 'Wrong persistent record count or nickname after shutdown' }
        Write-Host "::notice::0.3.$v showed one retained phone and no pagination. DPAPI store reopened after shutdown with only the retained credential."
    }
} catch {
    Write-Host "::error::$($_.Exception.Message) at $($_.InvocationInfo.ScriptLineNumber) $($_.ScriptStackTrace -replace '[\r\n]+',' ')"
    throw
}
