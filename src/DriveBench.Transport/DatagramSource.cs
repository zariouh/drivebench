using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace DriveBench.Transport;

// A value snapshot of the peer, independent of the reader's mutable SocketAddress.
internal readonly record struct DatagramSource(AddressFamily Family, ulong AddressLow, ulong AddressHigh, uint Scope, ushort Port)
{
    internal static DatagramSource ForAddress(IPAddress address)
    {
        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out _);
        return address.AddressFamily == AddressFamily.InterNetwork
            ? new(AddressFamily.InterNetwork, BinaryPrimitives.ReadUInt32LittleEndian(bytes), 0, 0, 0)
            : new(AddressFamily.InterNetworkV6, BinaryPrimitives.ReadUInt64LittleEndian(bytes),
                BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..]), (uint)address.ScopeId, 0);
    }

    internal static bool TryRead(SocketAddress address, out DatagramSource source)
    {
        // sockaddr_in / sockaddr_in6 layout used by Windows and .NET's Unix socket PAL.
        // Compare the identity fields only, ignoring padding and IPv6 flow information.
        var bytes = address.Buffer.Span[..address.Size];
        switch (address.Family)
        {
            case AddressFamily.InterNetwork when bytes.Length >= 16:
                source = new(AddressFamily.InterNetwork, BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]),
                    0, 0, BinaryPrimitives.ReadUInt16BigEndian(bytes[2..]));
                return true;
            case AddressFamily.InterNetworkV6 when bytes.Length >= 28:
                source = new(AddressFamily.InterNetworkV6, BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..]),
                    BinaryPrimitives.ReadUInt64LittleEndian(bytes[16..]), BitConverter.ToUInt32(bytes[24..]),
                    BinaryPrimitives.ReadUInt16BigEndian(bytes[2..]));
                return true;
            default:
                source = default;
                return false;
        }
    }
}
