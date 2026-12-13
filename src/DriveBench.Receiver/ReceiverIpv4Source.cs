using System.Net;
using System.Runtime.InteropServices;

namespace DriveBench.Receiver;

internal static class ReceiverIpv4Source
{
    internal static bool? SkipAsSource(IPAddress address, int index)
    {
        Span<byte> ipv4 = stackalloc byte[4];
        if (!address.TryWriteBytes(ipv4, out int bytes) || bytes != ipv4.Length) return null;
        var row = new UnicastRow { Family = 2, Address = BitConverter.ToUInt32(ipv4), Index = (uint)index };
        return GetUnicastIpAddressEntry(ref row) == 0 ? row.SkipAsSource != 0 : null;
    }

    // Win64 MIB_UNICASTIPADDRESS_ROW. SOCKADDR_INET takes 28 bytes and
    // NET_LUID is aligned at offset 32. BOOLEAN is a byte.
    [StructLayout(LayoutKind.Explicit, Size = 80)]
    private struct UnicastRow
    {
        [FieldOffset(0)] public ushort Family;
        [FieldOffset(4)] public uint Address;
        [FieldOffset(40)] public uint Index;
        [FieldOffset(61)] public byte SkipAsSource;
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetUnicastIpAddressEntry(ref UnicastRow row);
}
