# Read-only. Run in Windows PowerShell 5.1 while the phone is joined to Mobile Hotspot.
$ErrorActionPreference = 'Stop'
$sharingRoles = @{}
$sharingState = 'available'
try {
    $sharing = New-Object -ComObject HNetCfg.HNetShare
    foreach ($connection in $sharing.EnumEveryConnection) {
        $properties = $sharing.NetConnectionProps($connection)
        $configuration = $sharing.INetSharingConfigurationForINetConnection($connection)
        if ($configuration.SharingEnabled) {
            $sharingRoles[([guid]$properties.Guid).ToString()] =
                if ($configuration.SharingConnectionType -eq 1) { 'private' } else { 'public' }
        }
    }
} catch {
    $sharingRoles.Clear()
    $sharingState = "could not verify: $($_.Exception.GetType().Name)"
}
$rows = @(
    foreach ($adapter in Get-NetAdapter -IncludeHidden | Where-Object Status -eq Up | Select-Object -First 32) {
        $role = $sharingRoles[([guid]$adapter.InterfaceGuid).ToString()]
        if (!$role) { $role = 'unreported' }
        foreach ($local in Get-NetIPAddress -InterfaceIndex $adapter.ifIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue | Select-Object -First 12) {
            [pscustomobject]@{
                InterfaceIndex = $adapter.ifIndex
                Hardware = [bool]$adapter.HardwareInterface
                Medium = [string]$adapter.NdisPhysicalMedium
                SharingRole = $role
                IPv4 = $local.IPAddress
                Prefix = $local.PrefixLength
                Origin = [string]$local.PrefixOrigin
                AddressState = [string]$local.AddressState
                SkipAsSource = $local.SkipAsSource
                TetherPeersInPrefix = 0
            }
        }
    }
)
function Network-Number([string] $Address, [int] $Prefix) {
    [byte[]]$octets = ([Net.IPAddress]::Parse($Address)).GetAddressBytes()
    [array]::Reverse($octets)
    [BitConverter]::ToUInt32($octets, 0) -shr (32 - $Prefix)
}
$activeProfiles = 0
$peerEvidence = 'available'
$seen = [Collections.Generic.HashSet[string]]::new()
try {
    $networkType = [Windows.Networking.Connectivity.NetworkInformation, Windows.Networking.Connectivity, ContentType=WindowsRuntime]
    $managerType = [Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager, Windows.Networking.NetworkOperators, ContentType=WindowsRuntime]
    foreach ($profile in $networkType::GetConnectionProfiles() | Select-Object -First 16) {
        try { $manager = $managerType::CreateFromConnectionProfile($profile) }
        catch { continue }
        if ($manager.TetheringOperationalState -ne 'On') { continue }
        $activeProfiles++
        foreach ($client in $manager.GetTetheringClients() | Select-Object -First 32) {
            foreach ($endpoint in $client.HostNames | Where-Object Type -eq Ipv4) {
                if (!$seen.Add($endpoint.CanonicalName)) { continue }
                foreach ($row in $rows | Where-Object { $_.SharingRole -eq 'private' -and $_.Prefix -ge 1 }) {
                    if ((Network-Number $row.IPv4 $row.Prefix) -eq (Network-Number $endpoint.CanonicalName $row.Prefix)) {
                        $row.TetherPeersInPrefix++
                    }
                }
            }
        }
    }
} catch {
    $peerEvidence = "could not verify: $($_.Exception.GetType().Name)"
    foreach ($row in $rows) { $row.TetherPeersInPrefix = 0 }
}
[pscustomobject]@{
    SharingRead = $sharingState
    TetheringRead = $peerEvidence
    ActiveTetheringProfiles = $activeProfiles
    IPv4Addresses = $rows
} | ConvertTo-Json -Depth 4
