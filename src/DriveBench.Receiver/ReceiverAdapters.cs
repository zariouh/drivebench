using System.Net;
using System.Runtime.InteropServices;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Win32;
using DriveBench.Transport;

namespace DriveBench.Receiver;

internal sealed record ReceiverAdapter(string Id, IPAddress Address, string Name, UsbReceiverBinding? Usb)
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

    // NLM distinguishes two networks reached through the same Wi-Fi/Ethernet adapter.
    // Failure to confirm the fingerprint requires an explicit choice on the next launch.
    internal static string? ReadNetworkId(string adapterId)
    {
        object? manager = null;
        object? connections = null;
        try
        {
            manager = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"))!);
            connections = ((dynamic)manager!).GetNetworkConnections();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object item in (System.Collections.IEnumerable)connections)
            {
                object? network = null;
                try
                {
                    var connection = (dynamic)item;
                    if ((Guid)connection.GetAdapterId() != Guid.Parse(adapterId)) continue;
                    network = connection.GetNetwork();
                    ids.Add(((Guid)((dynamic)network).GetNetworkId()).ToString("D"));
                }
                finally { Release(network); Release(item); }
            }
            return ids.Count == 1 ? ids.Single() : null;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or FormatException or
            Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or UnauthorizedAccessException)
        { return null; }
        finally { Release(connections); Release(manager); }

        static void Release(object? value)
        {
            if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
        }
    }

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
