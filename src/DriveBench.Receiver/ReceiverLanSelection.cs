namespace DriveBench.Receiver;

internal enum LanAdapterKind { Manual, Ethernet, Wifi, Hotspot }
internal enum LanNetworkCategory { Public, Private, Domain }
internal sealed record LanNetwork(string Id, LanNetworkCategory Category);
internal sealed record LanBinding(int Index, int PrefixLength, LanAdapterKind Kind, LanNetwork? Network);
internal sealed record LanPreferences(string? ManualAdapterId = null, string? ManualNetworkId = null,
    string? FollowWifiAdapterId = null, RememberedConnection? Ordinary = null);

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
        LanPreferences preferences, bool requireAuthorization)
    {
        var pool = candidates.Where(a => a.Lan != null &&
            (!requireAuthorization || Authorized(a, saved, preferences))).ToArray();
        if (preferences.ManualAdapterId != null)
        {
            var manual = pool.Where(a => SameId(a.Id, preferences.ManualAdapterId)).ToArray();
            return manual.Length == 1 ? manual[0] : null;
        }

        var hotspots = pool.Where(a => a.Lan?.Kind == LanAdapterKind.Hotspot).ToArray();
        if (hotspots.Length != 0) return hotspots.Length == 1 ? hotspots[0] : null;

        // Manual-only virtual or unclassified adapters stay in the picker. They cannot win
        // ordinary selection or make an otherwise unambiguous physical adapter ambiguous.
        var ordinary = pool.Where(a => a.Lan?.Kind is LanAdapterKind.Wifi or LanAdapterKind.Ethernet).ToArray();
        var affinity = preferences.Ordinary?.AdapterId ?? saved?.AdapterId;
        var preferred = ordinary.Where(a => SameId(a.Id, affinity)).ToArray();
        return preferred.Length != 0 ? preferred.Length == 1 ? preferred[0] : null :
            ordinary.Length == 1 ? ordinary[0] : null;
    }
}
