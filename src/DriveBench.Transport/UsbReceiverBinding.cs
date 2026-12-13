using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace DriveBench.Transport;

/// <summary>Wired socket binding and adapter identity for one Receiver lifetime.</summary>
public sealed record UsbReceiverBinding(string AdapterId, string AdapterName, int Index, IPAddress Address, int PrefixLength)
{
    private const SocketOptionName InterfaceList = (SocketOptionName)28; // IP_IFLIST
    private const SocketOptionName AddInterface = (SocketOptionName)29; // IP_ADD_IFLIST
    private const SocketOptionName UnicastInterface = (SocketOptionName)31; // IP_UNICAST_IF

    internal void Configure(Socket socket)
    {
        // IPv6 endpoints are link-local with an explicit scope on both sides.
        if (Address.AddressFamily == AddressFamily.InterNetworkV6) return;
        ConfigureIpv4Interface(socket, Index);
    }

    internal static void ConfigureIpv4Interface(Socket socket, int index)
    {
        // Winsock takes IP_UNICAST_IF in network byte order and IFLIST indices in host byte order.
        socket.SetSocketOption(SocketOptionLevel.IP, UnicastInterface, IPAddress.HostToNetworkOrder(index));
        if (socket.SocketType == SocketType.Dgram)
        {
            socket.SetSocketOption(SocketOptionLevel.IP, InterfaceList, 1);
            socket.SetSocketOption(SocketOptionLevel.IP, AddInterface, index);
        }
    }

    internal bool Allows(IPAddress peer)
    {
        if (Address.IsIPv6LinkLocal)
            return peer.IsIPv6LinkLocal && peer.ScopeId == Index;
        if (peer.AddressFamily != AddressFamily.InterNetwork || PrefixLength is < 1 or > 30)
            return false;
        uint mask = uint.MaxValue << (32 - PrefixLength);
        uint local = BinaryPrimitives.ReadUInt32BigEndian(Address.GetAddressBytes());
        uint remote = BinaryPrimitives.ReadUInt32BigEndian(peer.GetAddressBytes());
        return (local & mask) == (remote & mask);
    }

    internal bool IsAvailable()
    {
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.Id != AdapterId) continue;
            if (adapter.OperationalStatus != OperationalStatus.Up) return false;
            var properties = adapter.GetIPProperties();
            int? index = Address.IsIPv6LinkLocal ? properties.GetIPv6Properties()?.Index : properties.GetIPv4Properties()?.Index;
            if (index != Index) return false;
            foreach (var entry in properties.UnicastAddresses)
                if (entry.Address.Equals(Address) && entry.PrefixLength == PrefixLength) return true;
            return false;
        }
        return false;
    }
}
