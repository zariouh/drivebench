using System.Buffers.Binary;
using System.Net;
using System.Runtime.InteropServices;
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
        // Only a complete positive match skips the portable enumeration.
        if (OperatingSystem.IsWindows() && Environment.Is64BitProcess && MatchesWindowsBinding()) return true;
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

    internal bool MatchesWindowsBinding()
    {
        if (Index <= 0 || !Guid.TryParse(AdapterId, out var id)) return false;
        var nic = new InterfaceRow { Index = (uint)Index };
        if (GetIfEntry2(ref nic) != 0 || nic.Id != id || nic.Index != Index ||
            nic.Status != OperationalStatus.Up || nic.Luid == 0) return false;

        // Query by the returned LUID so index reuse between calls cannot join two adapters.
        var row = new AddressRow { Luid = nic.Luid, Family = (ushort)Address.AddressFamily };
        Span<byte> bytes = stackalloc byte[16];
        if (!Address.TryWriteBytes(bytes, out int count)) return false;
        if (count == 4) row.V4 = BitConverter.ToUInt32(bytes);
        else
        {
            if (!Address.IsIPv6LinkLocal || Address.ScopeId != Index) return false;
            row.V6First = BitConverter.ToUInt64(bytes);
            row.V6Last = BitConverter.ToUInt64(bytes[8..]);
            row.Scope = (uint)Index;
        }
        return GetUnicastIpAddressEntry(ref row) == 0 && row.Luid == nic.Luid &&
            row.Index == Index && row.Prefix == PrefixLength;
    }

    // Win64 netioapi.h MIB_IF_ROW2 and MIB_UNICASTIPADDRESS_ROW.
    // Reserve the entire native output including unused counters and alignment.
    [StructLayout(LayoutKind.Explicit, Size = 1360)]
    private struct InterfaceRow
    {
        [FieldOffset(0)] public ulong Luid;
        [FieldOffset(8)] public uint Index;
        [FieldOffset(12)] public Guid Id;
        [FieldOffset(1156)] public OperationalStatus Status;
    }

    [StructLayout(LayoutKind.Explicit, Size = 80)]
    private struct AddressRow
    {
        [FieldOffset(0)] public ushort Family;
        [FieldOffset(4)] public uint V4;
        [FieldOffset(8)] public ulong V6First;
        [FieldOffset(16)] public ulong V6Last;
        [FieldOffset(24)] public uint Scope;
        [FieldOffset(32)] public ulong Luid;
        [FieldOffset(40)] public uint Index;
        [FieldOffset(60)] public byte Prefix;
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetIfEntry2(ref InterfaceRow row);
    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetUnicastIpAddressEntry(ref AddressRow row);
}
