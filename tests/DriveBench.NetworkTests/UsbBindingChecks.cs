using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using DriveBench.Transport;

internal static class UsbBindingChecks
{
    internal static void Run()
    {
        int checkedCount = 0;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            var properties = nic.GetIPProperties();
            foreach (var entry in properties.UnicastAddresses)
            {
                var address = entry.Address;
                if (!address.IsIPv6LinkLocal && address.AddressFamily != AddressFamily.InterNetwork) continue;
                int index = (address.IsIPv6LinkLocal ? properties.GetIPv6Properties()?.Index :
                    properties.GetIPv4Properties()?.Index) ?? 0;
                if (index <= 0) continue;
                var binding = new UsbReceiverBinding(nic.Id, nic.Name, index, address, entry.PrefixLength);
                if (!binding.IsAvailable() || OperatingSystem.IsWindows() && !binding.MatchesWindowsBinding() ||
                    (binding with { AdapterId = Guid.Empty.ToString() }).IsAvailable() ||
                    (binding with { Index = index + 1 }).IsAvailable() ||
                    (binding with { PrefixLength = -1 }).IsAvailable())
                    throw new Exception("USB binding identity or prefix mismatch");
                if (address.IsIPv6LinkLocal && (binding with {
                    Address = new IPAddress(address.GetAddressBytes(), index + 1) }).IsAvailable())
                    throw new Exception("Wrong IPv6 scope accepted");
                checkedCount++;
            }
        }
        if (checkedCount == 0) throw new Exception("No usable address");
        Console.WriteLine($"PASS {checkedCount} bindings, native={OperatingSystem.IsWindows()}");
    }
}
