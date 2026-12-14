using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Win32;
using DriveBench.Transport;

namespace DriveBench.Receiver;

internal sealed record ReceiverAdapter(string Id, IPAddress Address, string Name, UsbReceiverBinding? Usb, LanBinding? Lan = null)
{
    public override string ToString() => Usb == null ? $"{Name} — {Address}" :
        $"{Name} — {(Address.IsIPv6LinkLocal ? "IPv6 link-local" : "IPv4")} ({Address})";

    internal static (ReceiverAdapter[] Candidates, bool UsbPresent) Enumerate(bool usbOnly)
    {
        var eligible = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .Where(n => IsUsb(n.Id) == usbOnly).ToArray();
        var candidates = eligible.Where(n => n.OperationalStatus == OperationalStatus.Up)
            .OrderByDescending(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
            .SelectMany(n => Addresses(n, usbOnly)).OrderByDescending(n => n.Address.IsIPv6LinkLocal).ToArray();
        return (candidates, usbOnly && eligible.Length > 0);
    }

    internal static (ReceiverAdapter[] Candidates, string SharingReport, bool SharingComplete, HashSet<string> Unavailable) ScanLan()
    {
        var nics = NetworkInterface.GetAllNetworkInterfaces();
        var links = new List<(NetworkInterface Nic, Guid Id, NativeLanInterface Native, IPInterfaceProperties Properties)>();
        var unavailable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var nic in nics)
        {
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or
                NetworkInterfaceType.Ppp || !Guid.TryParse(nic.Id, out var id)) continue;
            var status = nic.OperationalStatus;
            if (status == OperationalStatus.Unknown) unavailable.Add(nic.Id);
            if (status != OperationalStatus.Up || IsUsb(nic.Id)) continue;
            try
            {
                var properties = nic.GetIPProperties();
                // Several Up interfaces (for example, IPv6-only interfaces) have no
                // IPv4 properties, and .NET can throw instead of returning null.
                int index = properties.GetIPv4Properties()?.Index ?? 0;
                if (index <= 0) continue;
                var native = NativeLanInterface.Read(index, id);
                if (native.Index == 0) unavailable.Add(nic.Id);
                else if (!native.Tunnel && !native.MediaDisconnected) links.Add((nic, id, native, properties));
            }
            catch (NetworkInformationException) { unavailable.Add(nic.Id); }
        }
        var networks = ReceiverNetworkIdentity.ReadConnected();
        var sharing = ReceiverSharingRole.Read();
        var radios = links.Where(link => link.Native.Hardware && link.Native.NativeWifi)
            .Select(link => link.Native.Index).ToHashSet();
        var stack = sharing.Downstream != null ? NativeLanInterface.ReadStack() : [];
        var candidates = new List<ReceiverAdapter>();
        foreach (var link in links)
        {
            var kind = ReceiverSharingRole.IsHotspot(sharing.Downstream, sharing.Upstream, link.Id, link.Native, radios, stack)
                ? LanAdapterKind.Hotspot : link.Native.Hardware && link.Native.NativeWifi
                ? LanAdapterKind.Wifi : link.Native.Hardware && link.Nic.NetworkInterfaceType is
                    NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetFx or
                    NetworkInterfaceType.FastEthernetT ? LanAdapterKind.Ethernet : LanAdapterKind.Manual;
            try
            {
                foreach (var entry in link.Properties.UnicastAddresses)
                {
                    if (entry.Address.AddressFamily != AddressFamily.InterNetwork || !Private(entry.Address) ||
                        entry.PrefixLength is < 1 or > 32 || entry.DuplicateAddressDetectionState != DuplicateAddressDetectionState.Preferred)
                        continue;
                    candidates.Add(new(link.Nic.Id, entry.Address, link.Nic.Name, null,
                        new(link.Native.Index, entry.PrefixLength, kind, networks.GetValueOrDefault(link.Id))));
                }
            }
            catch (NetworkInformationException)
            {
                candidates.RemoveAll(a => a.Id == link.Nic.Id);
                unavailable.Add(link.Nic.Id);
            }
        }
        // Only inspect source flags when an interface has competing addresses.
        // A failed read supplies no evidence and leaves the address in contention.
        var unique = candidates.GroupBy(a => a.Address).Where(g => g.Count() == 1).Select(g => g.Single())
            .GroupBy(a => (a.Id, a.Lan!.Index))
            .SelectMany(group => group.Count() == 1 ? group : group.Select(a => a with
            {
                Lan = a.Lan! with { SkipAsSource = ReceiverIpv4Source.SkipAsSource(a.Address, a.Lan!.Index) }
            })).ToArray();
        var groups = unique.GroupBy(a => (a.Id, a.Lan!.Index)).Take(24)
            .Select(group => $"{group.First().Lan!.Kind}:{group.Count()} address(es), {group.Count(a => a.Lan!.SkipAsSource == true)} excluded as source");
        return (unique, $"{sharing.Report}; interfaces [{string.Join("; ", groups)}]; {unavailable.Count} unavailable snapshots", sharing.Complete, unavailable);
    }

    internal static bool IsCurrent(ReceiverAdapter binding)
    {
        // This is revalidation of a selected binding, not a fresh adapter picker.
        // Keep the candidate rules and read current properties for the matching ID.
        bool usb = binding.Usb != null;
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.Id != binding.Id || adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel ||
                IsUsb(adapter.Id) != usb)
                continue;
            if (Addresses(adapter, usb).Contains(binding)) return true;
        }
        return false;
    }

    internal static ReceiverAdapter? SelectUsb(ReceiverAdapter[] candidates, RememberedConnection? saved)
    {
        // A single tether can expose both address families. Keep a valid prior
        // choice, otherwise prefer its unique scoped endpoint over IPv4.
        if (saved is { Usb: true } && SelectRemembered(candidates, saved) is { } previous) return previous;
        if (candidates.Length == 0 || candidates.Any(a => a.Usb == null || !SameId(a.Id, candidates[0].Id))) return null;
        if (saved is { Usb: true } && !SameId(candidates[0].Id, saved.AdapterId)) return null;
        if (candidates.Length == 1) return candidates[0];
        var scoped = candidates.Where(a => a.Address.IsIPv6LinkLocal).Take(2).ToArray();
        return scoped.Length == 1 ? scoped[0] : null;
    }

    internal static ReceiverAdapter? SelectRemembered(ReceiverAdapter[] candidates, RememberedConnection saved)
    {
        var matches = candidates.Where(a => SameId(a.Id, saved.AdapterId)
            && a.Address.IsIPv6LinkLocal == saved.IPv6).Take(2).ToArray();
        if (matches.Length != 1) return null;
        var adapter = matches[0];
        return saved.Usb || saved.NetworkId is not null && saved.NetworkId == ReadNetworkId(adapter.Id) ? adapter : null;
    }

    private static bool SameId(string first, string second) =>
        first.Equals(second, StringComparison.OrdinalIgnoreCase) ||
        Guid.TryParse(first, out var firstId) && Guid.TryParse(second, out var secondId) && firstId == secondId;

    // A network identifier distinguishes networks reached through the same Wi-Fi or Ethernet adapter.
    internal static string? ReadNetworkId(string adapterId) => ReceiverNetworkIdentity.Read(adapterId);

    private static IEnumerable<ReceiverAdapter> Addresses(NetworkInterface adapter, bool usbOnly)
    {
        var properties = adapter.GetIPProperties();
        int index = usbOnly ? properties.GetIPv4Properties()?.Index ?? 0 : 0;
        foreach (var entry in properties.UnicastAddresses)
        {
            if (usbOnly && entry.Address.IsIPv6LinkLocal && properties.GetIPv6Properties()?.Index is > 0)
            {
                int scope = properties.GetIPv6Properties()!.Index;
                var scoped = new IPAddress(entry.Address.GetAddressBytes(), scope);
                yield return new ReceiverAdapter(adapter.Id, scoped, adapter.Name,
                    new UsbReceiverBinding(adapter.Id, adapter.Name, scope, scoped, entry.PrefixLength));
                continue;
            }
            if (entry.Address.AddressFamily != AddressFamily.InterNetwork || !Private(entry.Address)) continue;
            if (usbOnly && (index <= 0 || entry.PrefixLength is < 1 or > 30)) continue;
            var binding = usbOnly
                ? new UsbReceiverBinding(adapter.Id, adapter.Name, index, entry.Address, entry.PrefixLength) : null;
            yield return new ReceiverAdapter(adapter.Id, entry.Address, adapter.Name, binding);
        }
    }

    private static bool IsUsb(string id)
    {
        // Device-instance IDs identify USB-enumerated NICs even when Windows gives them a generic Ethernet alias.
        if (!Guid.TryParse(id, out var guid)) return false;
        const string networkClass = @"SYSTEM\CurrentControlSet\Control\Network\{4D36E972-E325-11CE-BFC1-08002BE10318}";
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"{networkClass}\{guid:B}\Connection");
            return key?.GetValue("PnpInstanceID") is string device &&
                device.StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException)
        { return false; }
    }

    private static bool Private(IPAddress address)
    {
        byte[] b = address.GetAddressBytes();
        return b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168;
    }
}
