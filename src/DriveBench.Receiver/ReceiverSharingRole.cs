using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;

namespace DriveBench.Receiver;

/// <summary>Read-only ICS connection roles and native interface topology.</summary>
internal sealed record ReceiverSharingRole(Guid? Downstream, IReadOnlySet<Guid> Upstream, string Report, bool Complete = false)
{
    internal static ReceiverSharingRole Read()
    {
        object? manager = null, connections = null;
        var downstream = new HashSet<Guid>();
        var upstream = new HashSet<Guid>();
        try
        {
            var type = Type.GetTypeFromProgID("HNetCfg.HNetShare");
            if (type == null) return new(null, upstream, "ICS automation unavailable");
            manager = Activator.CreateInstance(type)!;
            connections = Property(manager, "EnumEveryConnection");
            if (connections is not IEnumerable entries) return new(null, upstream, "ICS enumeration unavailable");

            foreach (object connection in entries)
            {
                object? configuration = null, properties = null;
                try
                {
                    configuration = Property(manager, "INetSharingConfigurationForINetConnection", connection);
                    if (Property(configuration, "SharingEnabled") is not true) continue;
                    properties = Property(manager, "NetConnectionProps", connection);
                    if (!Guid.TryParse(Property(properties, "Guid") as string, out var id) || id == Guid.Empty) continue;
                    switch (Convert.ToInt32(Property(configuration, "SharingConnectionType")))
                    {
                        case 0: upstream.Add(id); break;
                        case 1: downstream.Add(id); break;
                    }
                }
                catch (Exception error) when (Unavailable(error))
                {
                    // Unreadable entries mean the set of private roles is incomplete.
                    return new(null, upstream, $"ICS role read incomplete ({Code(error):X8})");
                }
                finally { Release(properties); Release(configuration); Release(connection); }
            }
            Guid? selected = downstream.Count == 1 && !upstream.Contains(downstream.First()) ? downstream.First() : null;
            return new(selected, upstream, $"ICS reports {downstream.Count} private and {upstream.Count} public sharing interfaces", true);
        }
        catch (Exception error) when (Unavailable(error)) { return new(null, upstream, $"ICS unavailable ({Code(error):X8})"); }
        finally { Release(connections); Release(manager); }
    }

    private static object Property(object value, string name, params object[] args) =>
        value.GetType().InvokeMember(name, BindingFlags.GetProperty, null, value, args)!;
    private static int Code(Exception error) => (error.InnerException ?? error).HResult;
    private static bool Unavailable(Exception error) => error is COMException or TargetInvocationException or
        UnauthorizedAccessException or InvalidCastException or InvalidOperationException or MissingMemberException or ArgumentException;
    private static void Release(object? value)
    { if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }

    internal static bool IsHotspot(Guid? downstream, IReadOnlySet<Guid> upstream, Guid id,
        NativeLanInterface link, IReadOnlySet<int> wirelessHardware, (int Upper, int Lower)[] stack)
    {
        if (downstream != id || upstream.Contains(id) || link.Hardware || link.Index <= 0 || link.Tunnel)
            return false;
        // A native Wi-Fi miniport or a stack path to a physical WLAN radio qualifies.
        // A private ICS Ethernet interface alone does not identify Mobile Hotspot.
        if (link.NativeWifi) return true;
        var pending = new Queue<int>();
        var seen = new HashSet<int>();
        pending.Enqueue(link.Index);
        while (pending.TryDequeue(out int index))
        {
            if (!seen.Add(index)) continue;
            if (wirelessHardware.Contains(index)) return true;
            foreach (var edge in stack)
                if (edge.Upper == index && edge.Lower > 0) pending.Enqueue(edge.Lower);
        }
        return false;
    }
}

internal readonly record struct NativeLanInterface(int Index, bool Hardware, bool NativeWifi, bool Tunnel, bool MediaDisconnected = false)
{
    internal static NativeLanInterface Read(int index, Guid expected)
    {
        if (index <= 0) return default;
        var row = new InterfaceRow { Index = (uint)index };
        if (GetIfEntry2(ref row) != 0 || row.Guid != expected) return default;
        return new(index, (row.Flags & 1) != 0, row.Type == 71 || row.PhysicalMedium is 1 or 9,
            row.TunnelType != 0 || row.Type == 131, row.MediaConnectState == 2);
    }

    internal static (int Upper, int Lower)[] ReadStack()
    {
        if (GetIfStackTable(out var table) != 0) return [];
        try
        {
            int count = Marshal.ReadInt32(table);
            if (count is < 0 or > 16_384) return [];
            var result = new (int, int)[count];
            for (int i = 0; i < count; i++)
                result[i] = (Marshal.ReadInt32(table, 4 + 8 * i), Marshal.ReadInt32(table, 8 + 8 * i));
            return result;
        }
        finally { FreeMibTable(table); }
    }

    // MIB_IF_ROW2 from netioapi.h, including its trailing 64-bit interface counters.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct InterfaceRow
    {
        public ulong Luid;
        public uint Index;
        public Guid Guid;
        public fixed char Alias[257];
        public fixed char Description[257];
        public uint PhysicalAddressLength;
        public fixed byte PhysicalAddress[32];
        public fixed byte PermanentPhysicalAddress[32];
        public uint Mtu, Type, TunnelType, MediaType, PhysicalMedium, AccessType, DirectionType;
        public byte Flags;
        public uint OperStatus, AdminStatus, MediaConnectState;
        public Guid NetworkGuid;
        public uint ConnectionType;
        public fixed ulong SpeedsAndCounters[21];
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)] private static extern uint GetIfEntry2(ref InterfaceRow row);
    [DllImport("iphlpapi.dll", ExactSpelling = true)] private static extern uint GetIfStackTable(out IntPtr table);
    [DllImport("iphlpapi.dll", ExactSpelling = true)] private static extern void FreeMibTable(IntPtr table);
}
