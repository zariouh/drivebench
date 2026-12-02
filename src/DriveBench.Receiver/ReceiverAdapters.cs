using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Win32;
using DriveBench.Transport;

namespace DriveBench.Receiver;

internal sealed record ReceiverAdapter(IPAddress Address, string Name, UsbReceiverBinding? Usb)
{
    public override string ToString() => Usb == null ? $"{Name} — {Address}" :
        $"{Name} — {(Address.IsIPv6LinkLocal ? "IPv6 link-local" : "IPv4")} ({Address})";

    internal static ReceiverAdapter[] Enumerate(bool usbOnly) =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .OrderByDescending(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
            .SelectMany(n => Addresses(n, usbOnly)).OrderByDescending(n => n.Address.IsIPv6LinkLocal).ToArray();

    private static IEnumerable<ReceiverAdapter> Addresses(NetworkInterface adapter, bool usbOnly)
    {
        if (usbOnly && !IsUsb(adapter.Id)) yield break;
        var properties = adapter.GetIPProperties();
        int index = usbOnly ? properties.GetIPv4Properties()?.Index ?? 0 : 0;
        foreach (var entry in properties.UnicastAddresses)
        {
            if (usbOnly && entry.Address.IsIPv6LinkLocal && properties.GetIPv6Properties()?.Index is > 0)
            {
                int scope = properties.GetIPv6Properties()!.Index;
                var scoped = new IPAddress(entry.Address.GetAddressBytes(), scope);
                yield return new ReceiverAdapter(scoped, adapter.Name,
                    new UsbReceiverBinding(adapter.Id, adapter.Name, scope, scoped, entry.PrefixLength));
                continue;
            }
            if (entry.Address.AddressFamily != AddressFamily.InterNetwork || !Private(entry.Address)) continue;
            if (usbOnly && (index <= 0 || entry.PrefixLength is < 1 or > 30)) continue;
            var binding = usbOnly
                ? new UsbReceiverBinding(adapter.Id, adapter.Name, index, entry.Address, entry.PrefixLength) : null;
            yield return new ReceiverAdapter(entry.Address, adapter.Name, binding);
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
