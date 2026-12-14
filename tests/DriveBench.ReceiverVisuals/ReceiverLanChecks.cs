using System.Net;
using DriveBench.Receiver;

internal static class ReceiverLanChecks
{
    internal static void Run()
    {
        var v4 = IPAddress.Parse("192.168.42.2");
        var v6 = IPAddress.Parse("fe80::2%8");
        var cable = new ReceiverAdapter("usb", v4, "Cable", new("usb", "Cable", 8, v4, 24));
        var scoped = new ReceiverAdapter("usb", v6, "Cable", new("usb", "Cable", 8, v6, 64));
        Check(ReceiverAdapter.SelectUsb([], null) == null && ReceiverAdapter.SelectUsb([cable], null) == cable &&
            ReceiverAdapter.SelectUsb([cable, scoped], null) == scoped, "tethering arrives with one or two address families");
        Check(ReceiverAdapter.SelectUsb([scoped, cable], new(true, "usb", null, false)) == cable &&
            ReceiverAdapter.SelectUsb([cable], new(true, "different", null, false)) == null &&
            ReceiverAdapter.SelectUsb([cable, scoped with { Id = "another" }], null) == null,
            "remember USB family and require confirmation for different or competing interfaces");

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
        Check(ReceiverLanSelection.Choose([wifi, dhcp], remembered, ordinary, true) == wifi, "same-subnet addresses select deterministically on one adapter");
        Check(ReceiverLanSelection.Choose([wifi with { Lan = wifi.Lan! with { Network = null } }], remembered, permitted, true) == null,
            "missing network identity cannot qualify a new ordinary listener");

        var uplink = Adapter("wifi", "10.243.146.201", 7, LanAdapterKind.Wifi, wifi.Lan!.Network);
        var shared = Adapter("shared", "192.168.137.1", 9, LanAdapterKind.Hotspot, null) with { Name = "Connexion au réseau local* 2" };
        var alternate = shared with { Address = IPAddress.Parse("192.168.5.1") };
        Check(ReceiverLanSelection.Choose([uplink, alternate, shared], null, new(), false, out var unresolved) == null &&
            unresolved == "one interface has several distinct subnets", "same hotspot index, two distinct subnets, no source evidence");
        Check(ReceiverLanSelection.Choose([shared, alternate with { Lan = alternate.Lan! with { SkipAsSource = true } }, uplink],
            null, new(), true) == shared, "native source exclusion resolves the reported shape");
        Check(ReceiverLanSelection.Choose([shared with { Lan = shared.Lan! with { SkipAsSource = true } }, alternate, uplink],
            null, new(), true) == alternate, "the address spelling does not decide the hotspot subnet");
        Check(ReceiverLanSelection.Choose([shared, alternate with { Id = "other", Lan = alternate.Lan! with { Index = 19 } }],
            null, new(), true) == null, "interfaces sharing a name must remain separate");
        Check(ReceiverLanSelection.Choose([shared, alternate], new(false, shared.Id, null, false, "192.168.5.1"),
            new(), true) == alternate, "the prior endpoint on the independently verified hotspot remains usable");
        Check(ReceiverLanSelection.Choose([shared, alternate, uplink], null,
            new(ManualAdapterId: shared.Id, ManualAddress: shared.Address.ToString()), true) == shared,
            "manual override persists the exact address");
        var loopbackIndex = System.Net.NetworkInformation.NetworkInterface.LoopbackInterfaceIndex;
        Check(ReceiverIpv4Source.SkipAsSource(IPAddress.Loopback, loopbackIndex) != null, "native IP Helper unicast row is readable");

        var noIdentity = wifi with { Lan = wifi.Lan! with { Network = null } };
        Check(ReceiverLanSelection.BindingLoss(wifi, noIdentity, false, false) == null &&
            ReceiverLanSelection.AdmissionUncertain(wifi, noIdentity, false), "profile uncertainty fences admission but preserves the session");
        Check(ReceiverLanSelection.BindingLoss(wifi, null, true, false) == null &&
            ReceiverLanSelection.AdmissionUncertain(wifi, null, true), "failed local query is not proof of removal");
        Check(ReceiverLanSelection.BindingLoss(wifi, null, false, false) != null, "confirmed local endpoint loss retires the binding");
        Check(ReceiverLanSelection.BindingLoss(wifi, moved, false, true) == "local-network-identity-changed", "same-IP network transition retires the binding");
        Check(ReceiverLanSelection.BindingLoss(wifi, dhcp, false, true) != null, "DHCP address change retires the binding");
        var roleUnknown = hotspot with { Lan = hotspot.Lan! with { Kind = LanAdapterKind.Manual } };
        var hotspotProfile = hotspot with { Lan = hotspot.Lan! with { Network = new("hotspot", LanNetworkCategory.Public) } };
        Check(ReceiverLanSelection.BindingLoss(hotspot, roleUnknown, false, false) == null &&
            ReceiverLanSelection.AdmissionUncertain(hotspot, roleUnknown, false),
            "sharing metadata change alone fences admission without retiring the hotspot");
        Check(!ReceiverLanSelection.AdmissionUncertain(hotspot, hotspotProfile, false) &&
            !ReceiverLanSelection.AdmissionUncertain(hotspotProfile, hotspot, false),
            "independently verified hotspot keeps admitting peers without an NLM snapshot");
        Check(ReceiverNetworkIdentity.InternetOnly(0x20, 0x60) &&
            ReceiverNetworkIdentity.InternetOnly(0x600, 0x200) &&
            !ReceiverNetworkIdentity.InternetOnly(0x20, 0), "Internet flags are separate from local connectivity");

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
