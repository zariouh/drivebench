using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Win32;
using DriveBench.Transport;

namespace DriveBench.Receiver;

internal sealed record ReceiverAdapter(string Id, IPAddress Address, string Name, UsbReceiverBinding? Usb, int InterfaceIndex = 0, bool Automatic = false)
{
    public override string ToString() => Usb == null ? $"{Name} — {Address}" :
        $"{Name} — {(Address.IsIPv6LinkLocal ? "IPv6 link-local" : "IPv4")} ({Address})";

    internal static (ReceiverAdapter[] Candidates, bool UsbPresent) Enumerate(bool usbOnly)
    {
        var (lan, usb, present) = EnumerateAvailable();
        return usbOnly ? (usb, present) : (lan, false);
    }

    internal static (ReceiverAdapter[] Lan, ReceiverAdapter[] Usb, bool UsbPresent) EnumerateAvailable()
    {
        var lan = new List<ReceiverAdapter>();
        var usb = new List<ReceiverAdapter>();
        bool present = false;
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            string? device = DeviceInstance(adapter.Id);
            bool wired = IsUsb(device);
            present |= wired;
            if (adapter.OperationalStatus != OperationalStatus.Up) continue;
            (wired ? usb : lan).AddRange(Addresses(adapter, wired, device));
        }
        return (lan.ToArray(), usb.ToArray(), present);
    }

    internal static ReceiverAdapter? SelectAutomatic(ReceiverAdapter[] candidates, RememberedConnection? saved, bool usb)
    {
        if (saved != null)
        {
            var remembered = SelectRemembered(candidates, saved);
            if (remembered != null || !usb) return remembered;
            var sameDevice = candidates.Where(candidate => SameId(candidate.Id, saved.AdapterId)).Take(2).ToArray();
            // The original tether adapter can lose one family while retaining the other.
            return sameDevice.Length == 1 ? sameDevice[0] : null;
        }
        var eligible = candidates.Where(adapter => adapter.Automatic &&
            (usb || ReceiverNetworkIdentity.AllowsAutomaticListener(adapter.Id))).ToArray();
        if (usb && eligible.Length > 1 && eligible.All(adapter => SameId(adapter.Id, eligible[0].Id)))
        {
            var linkLocal = eligible.Where(adapter => adapter.Address.IsIPv6LinkLocal).ToArray();
            if (linkLocal.Length == 1) return linkLocal[0];
        }
        return eligible.Length == 1 ? eligible[0] : null;
    }

    internal static bool SameBinding(ReceiverAdapter? first, ReceiverAdapter? second) =>
        first == null || second == null ? first == second :
        SameId(first.Id, second.Id) && first.Address.Equals(second.Address) &&
        first.InterfaceIndex == second.InterfaceIndex && first.Usb?.PrefixLength == second.Usb?.PrefixLength;

    internal static bool IsCurrent(ReceiverAdapter binding)
    {
        // This is revalidation of a selected binding, not a fresh adapter picker.
        // Keep the candidate rules and read current properties for the matching ID.
        bool usb = binding.Usb != null;
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.Id != binding.Id || adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel ||
                IsUsb(DeviceInstance(adapter.Id)) != usb)
                continue;
            if (Addresses(adapter, usb, null).Any(candidate => SameBinding(candidate, binding))) return true;
        }
        return false;
    }

    internal static ReceiverAdapter? SelectRemembered(ReceiverAdapter[] candidates, RememberedConnection saved)
    {
        var matches = candidates.Where(a => SameId(a.Id, saved.AdapterId)
            && a.Address.IsIPv6LinkLocal == saved.IPv6).Take(2).ToArray();
        if (matches.Length != 1) return null;
        var adapter = matches[0];
        bool verified = saved.Usb || saved.NetworkId is not null && saved.NetworkId == ReadNetworkId(adapter.Id) &&
            (!saved.Automatic || ReceiverNetworkIdentity.AllowsAutomaticListener(adapter.Id));
        return verified ? adapter : null;
    }

    private static bool SameId(string first, string second) =>
        first.Equals(second, StringComparison.OrdinalIgnoreCase) ||
        Guid.TryParse(first, out var firstId) && Guid.TryParse(second, out var secondId) && firstId == secondId;

    // A network identifier distinguishes networks reached through the same Wi-Fi or Ethernet adapter.
    internal static string? ReadNetworkId(string adapterId) => ReceiverNetworkIdentity.Read(adapterId);

    private static IEnumerable<ReceiverAdapter> Addresses(NetworkInterface adapter, bool usbOnly, string? device)
    {
        var properties = adapter.GetIPProperties();
        int index = properties.GetIPv4Properties()?.Index ?? 0;
        bool automatic = usbOnly ? IsUsbTether(adapter) : IsPhysicalLan(adapter, device);
        foreach (var entry in properties.UnicastAddresses)
        {
            if (usbOnly && entry.Address.IsIPv6LinkLocal && properties.GetIPv6Properties()?.Index is > 0)
            {
                int scope = properties.GetIPv6Properties()!.Index;
                var scoped = new IPAddress(entry.Address.GetAddressBytes(), scope);
                yield return new ReceiverAdapter(adapter.Id, scoped, adapter.Name,
                    new UsbReceiverBinding(adapter.Id, adapter.Name, scope, scoped, entry.PrefixLength), scope, automatic);
                continue;
            }
            if (entry.Address.AddressFamily != AddressFamily.InterNetwork || !Private(entry.Address)) continue;
            if (usbOnly && (index <= 0 || entry.PrefixLength is < 1 or > 30)) continue;
            var binding = usbOnly
                ? new UsbReceiverBinding(adapter.Id, adapter.Name, index, entry.Address, entry.PrefixLength) : null;
            yield return new ReceiverAdapter(adapter.Id, entry.Address, adapter.Name, binding, index, automatic);
        }
    }

    private static bool IsUsb(string? device) => device?.StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsUsbTether(NetworkInterface adapter) =>
        adapter.Description.Contains("RNDIS", StringComparison.OrdinalIgnoreCase) ||
        adapter.Description.Contains("Remote NDIS", StringComparison.OrdinalIgnoreCase) ||
        adapter.Description.Contains("NCM", StringComparison.OrdinalIgnoreCase) ||
        adapter.Description.Contains("Android", StringComparison.OrdinalIgnoreCase) ||
        adapter.Description.Contains("tether", StringComparison.OrdinalIgnoreCase);

    private static bool IsPhysicalLan(NetworkInterface adapter, string? device) =>
        adapter.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 ||
        (adapter.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or
            NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT) &&
        (device?.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) == true ||
         device?.StartsWith(@"ACPI\", StringComparison.OrdinalIgnoreCase) == true);

    private static string? DeviceInstance(string id)
    {
        if (!Guid.TryParse(id, out var guid)) return null;
        const string networkClass = @"SYSTEM\CurrentControlSet\Control\Network\{4D36E972-E325-11CE-BFC1-08002BE10318}";
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"{networkClass}\{guid:B}\Connection");
            return key?.GetValue("PnpInstanceID") as string;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException)
        { return null; }
    }

    private static bool Private(IPAddress address)
    {
        byte[] b = address.GetAddressBytes();
        return b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168;
    }
}
