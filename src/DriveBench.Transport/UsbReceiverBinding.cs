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
        // Winsock takes IP_UNICAST_IF in network byte order and IFLIST indices in host byte order.
        socket.SetSocketOption(SocketOptionLevel.IP, UnicastInterface, IPAddress.HostToNetworkOrder(Index));
        if (socket.SocketType == SocketType.Dgram)
        {
            socket.SetSocketOption(SocketOptionLevel.IP, InterfaceList, 1);
            socket.SetSocketOption(SocketOptionLevel.IP, AddInterface, Index);
        }
    }

    internal bool Allows(IPAddress peer)
    {
        if (peer.AddressFamily != AddressFamily.InterNetwork || PrefixLength is < 1 or > 30)
            return false;
        uint mask = uint.MaxValue << (32 - PrefixLength);
        uint local = BinaryPrimitives.ReadUInt32BigEndian(Address.GetAddressBytes());
        uint remote = BinaryPrimitives.ReadUInt32BigEndian(peer.GetAddressBytes());
        return (local & mask) == (remote & mask);
    }

    internal bool IsAvailable()
    {
        var adapter = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(item => item.Id == AdapterId);
        if (adapter?.OperationalStatus != OperationalStatus.Up) return false;
        var properties = adapter.GetIPProperties();
        return properties.GetIPv4Properties()?.Index == Index && properties.UnicastAddresses.Any(entry =>
            entry.Address.Equals(Address) && entry.PrefixLength == PrefixLength);
    }
}
