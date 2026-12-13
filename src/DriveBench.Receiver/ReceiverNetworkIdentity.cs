using System.Runtime.InteropServices;

namespace DriveBench.Receiver;

internal static class ReceiverNetworkIdentity
{
    internal static string? Read(string adapterId) => Read(adapterId, requirePrivate: false);

    internal static bool AllowsAutomaticListener(string adapterId) => Read(adapterId, requirePrivate: true) != null;

    private static string? Read(string adapterId, bool requirePrivate)
    {
        if (!Guid.TryParse(adapterId, out var adapter)) return null;
        INetworkListManager? manager = null;
        IEnumNetworkConnections? connections = null;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"));
            manager = (INetworkListManager?)Activator.CreateInstance(type!);
            connections = manager!.GetNetworkConnections();
            Guid? identity = null;
            int result;
            while ((result = connections.Next(1, out var connection, out var fetched)) == 0 && fetched == 1)
            {
                INetwork? network = null;
                try
                {
                    if (connection.GetAdapterId() != adapter) continue;
                    network = connection.GetNetwork();
                    if (requirePrivate && network.GetCategory() is not (1 or 2)) return null; // Private or domain-authenticated
                    Guid current = network.GetNetworkId();
                    if (current == Guid.Empty || identity is { } known && known != current) return null;
                    identity = current;
                }
                finally { Release(network); Release(connection); }
            }
            return result < 0 ? null : identity?.ToString("D");
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException or UnauthorizedAccessException)
        { return null; }
        finally { Release(connections); Release(manager); }
    }

    private static void Release(object? instance)
    {
        if (instance != null) Marshal.ReleaseComObject(instance);
    }

    // The declarations preserve the WinSDK netlistmgr.idl vtable order. Strongly typed GUID returns
    // let the built-in COM marshaler use the native ABI for network and adapter identities.
    [ComImport, Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkListManager
    {
        [return: MarshalAs(UnmanagedType.Interface)] object GetNetworks(int flags);
        INetwork GetNetwork(Guid network);
        IEnumNetworkConnections GetNetworkConnections();
    }

    [ComImport, Guid("DCB00006-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IEnumNetworkConnections
    {
        [return: MarshalAs(UnmanagedType.Interface)] object NewEnum();
        [PreserveSig] int Next(uint count, out INetworkConnection value, out uint fetched);
    }

    [ComImport, Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkConnection
    {
        INetwork GetNetwork();
        [return: MarshalAs(UnmanagedType.VariantBool)] bool IsConnectedToInternet();
        [return: MarshalAs(UnmanagedType.VariantBool)] bool IsConnected();
        int GetConnectivity();
        Guid GetConnectionId();
        Guid GetAdapterId();
    }

    [ComImport, Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetwork
    {
        [return: MarshalAs(UnmanagedType.BStr)] string GetName();
        void SetName([MarshalAs(UnmanagedType.BStr)] string name);
        [return: MarshalAs(UnmanagedType.BStr)] string GetDescription();
        void SetDescription([MarshalAs(UnmanagedType.BStr)] string description);
        Guid GetNetworkId();
        int GetDomainType();
        [return: MarshalAs(UnmanagedType.Interface)] object GetNetworkConnections();
        void GetTimeCreatedAndConnected(out uint createdLow, out uint createdHigh,
            out uint connectedLow, out uint connectedHigh);
        [return: MarshalAs(UnmanagedType.VariantBool)] bool IsConnectedToInternet();
        [return: MarshalAs(UnmanagedType.VariantBool)] bool IsConnected();
        int GetConnectivity();
        int GetCategory();
    }
}
