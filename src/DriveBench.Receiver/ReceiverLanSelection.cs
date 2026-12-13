using System.Buffers.Binary;
using System.Net;

namespace DriveBench.Receiver;

internal enum LanAdapterKind { Manual, Ethernet, Wifi, Hotspot }
internal enum LanNetworkCategory { Public, Private, Domain }
internal sealed record LanNetwork(string Id, LanNetworkCategory Category);
internal sealed record LanBinding(int Index, int PrefixLength, LanAdapterKind Kind, LanNetwork? Network, bool? SkipAsSource = null);
internal sealed record LanPreferences(string? ManualAdapterId = null, string? ManualNetworkId = null,
    string? FollowWifiAdapterId = null, RememberedConnection? Ordinary = null, string? ManualAddress = null, RememberedConnection? Hotspot = null);

internal static class ReceiverLanSelection
{
    internal static bool SameId(string? first, string? second) =>
        first != null && second != null && (first.Equals(second, StringComparison.OrdinalIgnoreCase) ||
        Guid.TryParse(first, out var a) && Guid.TryParse(second, out var b) && a == b);

    internal static bool SameEndpoint(ReceiverAdapter a, ReceiverAdapter b) =>
        SameId(a.Id, b.Id) && a.Address.Equals(b.Address) && a.Lan?.Index == b.Lan?.Index &&
        a.Lan?.PrefixLength == b.Lan?.PrefixLength;

    internal static bool SameNetwork(ReceiverAdapter a, ReceiverAdapter b) =>
        SameEndpoint(a, b) && a.Lan?.Network == b.Lan?.Network &&
        (a.Lan?.Kind == LanAdapterKind.Hotspot) == (b.Lan?.Kind == LanAdapterKind.Hotspot);

    // Internet/default-route state is intentionally absent. A failed profile read
    // fences new admissions without declaring the bound local interface lost.
    internal static string? BindingLoss(ReceiverAdapter bound, ReceiverAdapter? current, bool localSnapshotUnavailable,
        bool categoryAuthorized)
    {
        if (current == null) return localSnapshotUnavailable ? null : "local-address-or-interface-lost";
        if (!SameEndpoint(bound, current)) return "local-address-or-interface-changed";
        if (bound.Lan?.Network is { } previous && current.Lan?.Network is { } next)
        {
            if (previous.Id != next.Id) return "local-network-identity-changed";
            if (previous.Category != next.Category && !categoryAuthorized) return "local-network-authorization-changed";
        }
        return null;
    }

    internal static bool AdmissionUncertain(ReceiverAdapter bound, ReceiverAdapter? current, bool localSnapshotUnavailable)
    {
        if (localSnapshotUnavailable || current == null) return true;
        // The verified ICS downstream role independently authorizes a Mobile Hotspot.
        // A positive change between two known NLM identities still retires its binding.
        if (bound.Lan?.Kind == LanAdapterKind.Hotspot) return current.Lan?.Kind != LanAdapterKind.Hotspot;
        return (bound.Lan?.Network == null) != (current.Lan?.Network == null);
    }

    internal static bool Authorized(ReceiverAdapter adapter, RememberedConnection? saved, LanPreferences preferences)
    {
        if (adapter.Lan is not { } binding) return false;
        if (preferences.ManualAdapterId != null)
            return SameId(adapter.Id, preferences.ManualAdapterId) &&
                (binding.Kind == LanAdapterKind.Hotspot ||
                 binding.Network is { } manual && manual.Id == preferences.ManualNetworkId);
        if (binding.Kind == LanAdapterKind.Hotspot) return true;
        if (binding.Kind == LanAdapterKind.Manual || binding.Network is not { } network) return false;
        if (MatchesSaved(adapter, saved) || MatchesSaved(adapter, preferences.Ordinary)) return true;
        return network.Category == LanNetworkCategory.Private ||
            network.Category == LanNetworkCategory.Public && binding.Kind == LanAdapterKind.Wifi &&
            SameId(adapter.Id, preferences.FollowWifiAdapterId);
    }

    private static bool MatchesSaved(ReceiverAdapter a, RememberedConnection? saved) =>
        saved is { Usb: false, NetworkId: not null } && SameId(a.Id, saved.AdapterId) && a.Lan?.Network?.Id == saved.NetworkId;

    internal static ReceiverAdapter? Choose(ReceiverAdapter[] candidates, RememberedConnection? saved,
        LanPreferences preferences, bool requireAuthorization) =>
        Choose(candidates, saved, preferences, requireAuthorization, out _);

    internal static ReceiverAdapter? Choose(ReceiverAdapter[] candidates, RememberedConnection? saved,
        LanPreferences preferences, bool requireAuthorization, out string reason)
    {
        var pool = candidates.Where(a => a.Lan != null &&
            (!requireAuthorization || Authorized(a, saved, preferences))).ToArray();
        var affinity = preferences.Ordinary ?? (saved is { Usb: false } ? saved : null);
        bool manual = preferences.ManualAdapterId != null;
        ReceiverAdapter[] eligible;
        if (manual)
            eligible = pool.Where(a => SameId(a.Id, preferences.ManualAdapterId)).ToArray();
        else
        {
            var hotspots = pool.Where(a => a.Lan?.Kind == LanAdapterKind.Hotspot).ToArray();
            var ordinary = pool.Where(a => a.Lan?.Kind is LanAdapterKind.Wifi or LanAdapterKind.Ethernet).ToArray();
            var preferred = ordinary.Where(a => SameId(a.Id, affinity?.AdapterId)).ToArray();
            eligible = hotspots.Length != 0 ? hotspots : preferred.Length != 0 ? preferred : ordinary;
        }
        if (eligible.Length == 0)
        {
            reason = manual ? "saved override unavailable" : "no eligible interface";
            return null;
        }
        var first = eligible[0];
        if (eligible.Any(a => !SameId(a.Id, first.Id) || a.Lan!.Index != first.Lan!.Index))
        {
            reason = "multiple eligible interfaces";
            return null;
        }

        string? rememberedAddress = manual ? preferences.ManualAddress :
            first.Lan!.Kind == LanAdapterKind.Hotspot ? RememberedHotspotAddress(first, preferences.Hotspot, saved) :
            MatchesSaved(first, affinity) ? affinity?.Address : null;
        if (IPAddress.TryParse(rememberedAddress, out var ip) &&
            eligible.FirstOrDefault(a => a.Address.Equals(ip) && (manual || a.Lan!.SkipAsSource != true)) is { } remembered)
        {
            reason = manual ? "explicit address on selected interface" : "remembered address on selected interface";
            return remembered;
        }

        // Windows excludes SkipAsSource addresses from normal source selection
        // and DNS registration. They remain accessible as explicit overrides.
        var usable = manual ? eligible : eligible.Where(a => a.Lan!.SkipAsSource != true).ToArray();
        if (usable.Length == 1)
        {
            reason = eligible.Length == 1 ? "single usable address" : "single address eligible as a source";
            return usable[0];
        }
        if (usable.Length > 1 && usable.All(a => HaveSamePrefix(a, usable[0])))
        {
            reason = "equivalent addresses on one local subnet";
            return usable.OrderByDescending(a => a.Lan!.SkipAsSource == false)
                .ThenBy(a => Ipv4Key(a.Address)).First();
        }
        reason = usable.Length == 0 ? "no address eligible as a source" : "one interface has several distinct subnets";
        return null;
    }

    private static string? RememberedHotspotAddress(ReceiverAdapter adapter, RememberedConnection? hotspot,
        RememberedConnection? saved)
    {
        var matching = SameId(adapter.Id, hotspot?.AdapterId) ? hotspot : saved;
        return matching is { Usb: false } && SameId(adapter.Id, matching.AdapterId) &&
            (matching.NetworkId == null || adapter.Lan!.Network?.Id == matching.NetworkId) ? matching.Address : null;
    }

    private static bool HaveSamePrefix(ReceiverAdapter first, ReceiverAdapter second)
    {
        int prefix = first.Lan!.PrefixLength;
        return prefix == second.Lan!.PrefixLength &&
            (Ipv4Key(first.Address) >> (32 - prefix)) == (Ipv4Key(second.Address) >> (32 - prefix));
    }

    private static uint Ipv4Key(IPAddress address)
    {
        Span<byte> data = stackalloc byte[4];
        address.TryWriteBytes(data, out _);
        return BinaryPrimitives.ReadUInt32BigEndian(data);
    }
}
