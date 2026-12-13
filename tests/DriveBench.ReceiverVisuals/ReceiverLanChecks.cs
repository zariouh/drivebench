using System.Net;
using DriveBench.Receiver;

internal static class ReceiverLanChecks
{
    internal static void Run()
    {
        var wifi = Adapter("wifi", "192.168.10.2", 7, LanAdapterKind.Wifi, new("original", LanNetworkCategory.Public));
        var moved = wifi with { Lan = wifi.Lan! with { Network = new("different", LanNetworkCategory.Public) } };
        var dhcp = wifi with { Address = IPAddress.Parse("192.168.10.4") };
        var ethernet = Adapter("ethernet", "192.168.20.2", 8, LanAdapterKind.Ethernet, new("local", LanNetworkCategory.Private));
        var hotspot = Adapter("hotspot", "192.168.248.1", 9, LanAdapterKind.Hotspot, null);
        var manual = Adapter("virtual", "192.168.30.2", 10, LanAdapterKind.Manual, null);
        var remembered = new RememberedConnection(false, wifi.Id, "original", false);
        var ordinary = new LanPreferences(Ordinary: remembered);
        Check(ReceiverLanSelection.Choose([wifi, ethernet], remembered, new(), true) == wifi, "migrated remembered Public Wi-Fi");
        Check(ReceiverLanSelection.Choose([dhcp], remembered, new(), true) == dhcp, "DHCP on same network");
        Check(ReceiverLanSelection.Choose([moved], remembered, ordinary, true) == null, "new Public profile requires permission");
        Check(ReceiverLanSelection.Choose([moved], remembered, ordinary, false) == moved, "Public network needs no manual adapter choice");
        var permitted = ordinary with { FollowWifiAdapterId = wifi.Id };
        Check(ReceiverLanSelection.Choose([moved, ethernet], remembered, permitted, true) == moved, "one-time permission follows Public networks on same Wi-Fi adapter");
        Check(!ReceiverLanSelection.Authorized(moved with { Id = "other" }, remembered, permitted), "permission cannot move to a different adapter");
        Check(ReceiverLanSelection.SameEndpoint(wifi, moved) && !ReceiverLanSelection.SameNetwork(wifi, moved), "network change at the same local address");
        Check(ReceiverLanSelection.Choose([hotspot, wifi, ethernet], remembered, permitted, true) == hotspot, "verified hotspot wins over its upstreams");
        Check(ReceiverLanSelection.Choose([hotspot, wifi], remembered,
            permitted with { ManualAdapterId = wifi.Id, ManualNetworkId = "original" }, true) == wifi, "manual selection overrides hotspot");
        Check(ReceiverLanSelection.Choose([wifi, ethernet], null, new(), false) == null, "ambiguous unrelated networks");
        Check(ReceiverLanSelection.Choose([manual, ethernet], null, new(), false) == ethernet, "virtual adapter cannot win automatic selection");
        Check(ReceiverLanSelection.Choose([wifi, dhcp], remembered, ordinary, true) == null, "ambiguous addresses on one adapter");
        Check(ReceiverLanSelection.Choose([wifi with { Lan = wifi.Lan! with { Network = null } }], remembered, permitted, true) == null,
            "missing network identity cannot qualify a new ordinary listener");

        var privateId = Guid.NewGuid();
        var publicId = Guid.NewGuid();
        var physicalWifi = new HashSet<int> { 7 };
        var upstream = new HashSet<Guid> { publicId };
        Check(ReceiverSharingRole.IsHotspot(privateId, upstream, privateId, new(9, false, true, false), physicalWifi, []),
            "native virtual Wi-Fi with verified private sharing role");
        Check(ReceiverSharingRole.IsHotspot(privateId, upstream, privateId, new(9, false, false, false), physicalWifi, [(9, 7)]),
            "Wi-Fi topology corroborates the private sharing GUID");
        Check(!ReceiverSharingRole.IsHotspot(privateId, upstream, publicId, new(8, false, true, false), physicalWifi, []),
            "public uplink is never the hotspot");
        Check(!ReceiverSharingRole.IsHotspot(privateId, upstream, privateId, new(9, false, false, false), physicalWifi, []),
            "a virtual private address alone is insufficient");
        Check(!ReceiverSharingRole.IsHotspot(null, upstream, privateId, new(9, false, true, false), physicalWifi, []),
            "a Wi-Fi virtual interface alone is insufficient");
        Check(!ReceiverSharingRole.IsHotspot(privateId, upstream, privateId, new(9, true, true, false), physicalWifi, []),
            "ordinary physical shared adapter is not Mobile Hotspot");

        var snapshot = ReceiverAdapter.ScanLan();
        using var events = ReceiverNetworkIdentity.Observe(() => { });
        Check(events != null, "Windows NLM event subscription could not be established");
        Console.WriteLine($"PASS LAN selection, authorization, native snapshot and NLM event subscription. {snapshot.SharingReport}");
    }

    private static ReceiverAdapter Adapter(string id, string address, int index, LanAdapterKind kind, LanNetwork? network) =>
        new(id, IPAddress.Parse(address), id, null, new(index, 24, kind, network));

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }
}
