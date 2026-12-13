using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace DriveBench.Receiver;

public static class ReceiverNetworkIdentity
{
    private static readonly Guid ManagerClass = new("DCB00C01-570F-4A9B-8D69-199FDBA5723B");
    private static object OpenManager() => Activator.CreateInstance(Type.GetTypeFromCLSID(ManagerClass)!)!;

    internal static string? Read(string adapterId) =>
        Guid.TryParse(adapterId, out var id) ? ReadConnected().GetValueOrDefault(id)?.Id : null;

    internal static Dictionary<Guid, LanNetwork?> ReadConnected()
    {
        INetworkListManager? manager = null;
        IEnumNetworkConnections? connections = null;
        var networks = new Dictionary<Guid, LanNetwork?>();
        try
        {
            manager = (INetworkListManager)OpenManager();
            connections = manager.GetNetworkConnections();
            int result;
            while ((result = connections.Next(1, out var connection, out var fetched)) == 0 && fetched == 1)
            {
                INetwork? network = null;
                try
                {
                    if (!connection.IsConnected()) continue;
                    Guid adapter = connection.GetAdapterId();
                    network = connection.GetNetwork();
                    Guid id = network.GetNetworkId();
                    var category = network.GetCategory();
                    LanNetwork? current = id == Guid.Empty || !Enum.IsDefined(category)
                        ? null : new(id.ToString("D"), category);
                    networks[adapter] = networks.TryGetValue(adapter, out var prior) && prior != current ? null : current;
                }
                finally { Release(network); Release(connection); }
            }
            if (result < 0) networks.Clear();
        }
        catch (Exception ex) when (Unavailable(ex)) { networks.Clear(); }
        finally { Release(connections); Release(manager); }
        return networks;
    }

    internal static IDisposable? Observe(Action changed, Action<bool>? internetChanged = null)
    {
        object? manager = null;
        IConnectionPoint? point = null;
        try
        {
            manager = OpenManager();
            var iid = typeof(INetworkEvents).GUID;
            ((IConnectionPointContainer)manager).FindConnectionPoint(ref iid, out point);
            point!.Advise(new NetworkEvents(changed, internetChanged), out int cookie);
            return new Subscription(manager, point, cookie);
        }
        catch (Exception ex) when (Unavailable(ex))
        {
            Release(point);
            Release(manager);
            return null;
        }
    }

    private static bool Unavailable(Exception ex) =>
        ex is COMException or InvalidCastException or ArgumentException or UnauthorizedAccessException or InvalidOperationException;

    private sealed class Subscription(object manager, IConnectionPoint point, int cookie) : IDisposable
    {
        public void Dispose()
        {
            try { point.Unadvise(cookie); }
            catch (COMException) { /* The source may already be shutting down. */ }
            finally { Release(point); Release(manager); }
        }
    }

    [ComVisible(true), Guid("DCB00004-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface INetworkEvents
    {
        void NetworkAdded(Guid networkId);
        void NetworkDeleted(Guid networkId);
        void NetworkConnectivityChanged(Guid networkId, int connectivity);
        void NetworkPropertyChanged(Guid networkId, int property);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class NetworkEvents(Action changed, Action<bool>? internetChanged) : INetworkEvents
    {
        private const int Internet = 0x40 | 0x400; // NLM_CONNECTIVITY_IPV4/6_INTERNET
        private readonly Dictionary<Guid, int> _last = new();
        public void NetworkAdded(Guid networkId) => changed();
        public void NetworkDeleted(Guid networkId)
        {
            lock (_last) _last.Remove(networkId);
            changed();
        }
        public void NetworkConnectivityChanged(Guid networkId, int connectivity)
        {
            int previous;
            bool known;
            lock (_last)
            {
                known = _last.TryGetValue(networkId, out previous);
                if (!known && _last.Count == 32) _last.Clear();
                _last[networkId] = connectivity;
            }
            if (!known || (previous & Internet) != (connectivity & Internet))
                internetChanged?.Invoke((connectivity & Internet) != 0);
            if (!known || !InternetOnly(previous, connectivity)) changed();
        }
        public void NetworkPropertyChanged(Guid networkId, int property) => changed();
    }

    internal static bool InternetOnly(int previous, int current) =>
        ((previous ^ current) & ~(0x40 | 0x400)) == 0;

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
        IEnumNetworkConnections GetNetworkConnections();
        void GetTimeCreatedAndConnected(out uint createdLow, out uint createdHigh, out uint connectedLow, out uint connectedHigh);
        [return: MarshalAs(UnmanagedType.VariantBool)] bool IsConnectedToInternet();
        [return: MarshalAs(UnmanagedType.VariantBool)] bool IsConnected();
        int GetConnectivity();
        LanNetworkCategory GetCategory();
    }
}
