using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace DriveBench.Transport;

/// <summary>OS DNS-SD advertising only; independent of controller progress and authentication.</summary>
public sealed class ReceiverDiscovery
{
    public const string ServiceType = "_drivebench._tcp";
    private const uint Pending = 9506;
    internal sealed record Advertisement(string Instance, string Host, ushort Port, string[] Keys, string[] Values);
    internal static Advertisement Describe(string pin, string name, int port, string dnsHostName)
    {
        if (pin.Length != 64 || !pin.All(Uri.IsHexDigit) || port is < 1024 or > 65535)
            throw new ArgumentException("Invalid discovery endpoint");
        pin = pin.ToLowerInvariant();
        string friendly = new(name.Where(c => !char.IsControl(c) &&
            char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).Take(48).ToArray());
        if (string.IsNullOrWhiteSpace(friendly)) friendly = "DriveBench PC";
        // Use the Windows host's mDNS name. Registering a service at a synthetic
        // target did not make Windows answer address queries for that target.
        string hostLabel = dnsHostName.Split('.', 2)[0];
        if (Uri.CheckHostName(hostLabel) != UriHostNameType.Dns)
            throw new ArgumentException("Invalid discovery host name", nameof(dnsHostName));
        return new($"DriveBench-{pin[..32]}.{ServiceType}.local", $"{hostLabel}.local", (ushort)port,
            ["id", "pv", "auth", "name"], [pin, "1", "2", friendly]);
    }
    private readonly IPAddress _address;
    private readonly int? _interfaceIndex;
    private readonly string? _adapterId;
    private bool _removalFailed;
    private readonly TaskCompletionSource _stop = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly object _shutdownGate = new();
    private Task<bool>? _drain;
    private readonly SemaphoreSlim _networkChanged = new(0, 1);
    private volatile TaskCompletionSource<uint> _completion = NewCompletion();
    private static TaskCompletionSource<uint> NewCompletion() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string _status = "Local discovery starting…";
    public string Status => Volatile.Read(ref _status);
    private readonly Task _lifetime;
    private static readonly Complete Callback = Completed;

    public ReceiverDiscovery(IPAddress address, int port, string pin, string friendlyName, int? interfaceIndex = null,
        string? adapterId = null)
    {
        _address = address;
        _interfaceIndex = interfaceIndex;
        _adapterId = adapterId;
        _lifetime = OperatingSystem.IsWindows() ? Task.Run(() => Run(pin, friendlyName, port)) : Run(pin, friendlyName, port);
    }
    public async Task StopAsync() => await StopAndConfirmAsync().ConfigureAwait(false);

    public async Task<bool> StopAndConfirmAsync()
    {
        Task<bool> drain = Retirement;
        try
        {
            return await drain.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The OS still owns pending request memory. The rooted instance survives until its callback.
            return false;
        }
    }
    public Task<bool> Retirement
    {
        get { lock (_shutdownGate) return _drain ??= DrainAsync(); }
    }

    private async Task<bool> DrainAsync()
    {
        _stop.TrySetResult();
        _shutdown.Cancel();
        try
        {
            await _lifetime.ConfigureAwait(false);
            return !_removalFailed;
        }
        finally { _networkChanged.Dispose(); _shutdown.Dispose(); }
    }
    private void AddressChanged(object? sender, EventArgs e)
    {
        try { if (_networkChanged.CurrentCount == 0) _networkChanged.Release(); }
        catch (SemaphoreFullException) { }
        catch (ObjectDisposedException) { /* A queued notification can outlive subscription removal. */ }
    }
    private bool? AddressPresent()
    {
        bool uncertain = false;
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (_adapterId != null && !string.Equals(adapter.Id, _adapterId, StringComparison.OrdinalIgnoreCase)) continue;
                var status = adapter.OperationalStatus;
                if (status == OperationalStatus.Unknown) uncertain = true;
                if (status != OperationalStatus.Up) continue;
                try { if (OwnsAddress(adapter)) return true; }
                catch (NetworkInformationException) { uncertain = true; }
            }
        }
        catch (NetworkInformationException) { uncertain = true; }
        return uncertain ? null : false;
    }

    private bool OwnsAddress(NetworkInterface adapter)
    {
        var properties = adapter.GetIPProperties();
        return (_interfaceIndex == null || properties.GetIPv4Properties()?.Index == _interfaceIndex) &&
            properties.UnicastAddresses.Any(a => a.Address.Equals(_address));
    }
    private async Task AddressLost(CancellationToken token)
    {
        try { while (AddressPresent() != false) await _networkChanged.WaitAsync(token); }
        catch (OperationCanceledException) { }
    }
    private async Task Run(string pin, string friendlyName, int port)
    {
        if (!OperatingSystem.IsWindows()) { _status = "Local discovery needs Windows; QR/manual connection remains available"; return; }
        IntPtr instance = IntPtr.Zero, request = IntPtr.Zero;
        GCHandle root = default;
        try
        {
            var advertisement = Describe(pin, friendlyName, port, Dns.GetHostName());
            uint index = (uint)(_interfaceIndex ?? NetworkInterface.GetAllNetworkInterfaces().First(OwnsAddress)
                .GetIPProperties().GetIPv4Properties()?.Index ?? throw new IOException("Network interface unavailable"));
            uint ip = BitConverter.ToUInt32(_address.GetAddressBytes());
            instance = DnsServiceConstructInstance(advertisement.Instance, advertisement.Host, ref ip, IntPtr.Zero,
                advertisement.Port, 0, 0, (uint)advertisement.Keys.Length, advertisement.Keys, advertisement.Values);
            if (instance == IntPtr.Zero) throw new IOException("DNS-SD instance unavailable");
            root = GCHandle.Alloc(this);
            var registration = new Request { Version = 1, InterfaceIndex = index, Instance = instance,
                Completion = Marshal.GetFunctionPointerForDelegate(Callback), Context = GCHandle.ToIntPtr(root) };
            request = Marshal.AllocHGlobal(Marshal.SizeOf<Request>());
            Marshal.StructureToPtr(registration, request, false);
            Task<uint> Begin(bool remove)
            {
                _completion = NewCompletion();
                uint result = remove ? DnsServiceDeRegister(request, IntPtr.Zero) : DnsServiceRegister(request, IntPtr.Zero);
                if (result != Pending) _completion.TrySetResult(result);
                return _completion.Task;
            }
            NetworkChange.NetworkAddressChanged += AddressChanged;
            while (!_stop.Task.IsCompleted)
            {
                while (AddressPresent() != true)
                {
                    Volatile.Write(ref _status, "Waiting for the selected local address");
                    await _networkChanged.WaitAsync(_shutdown.Token);
                }
                if (_stop.Task.IsCompleted) break;
                bool registered = false;
                using var watch = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                uint status;
                try
                {
                    status = await RegistrationLifetime(() => Begin(false), AddressLost(watch.Token), () => Begin(true), () =>
                    {
                        registered = true;
                        Volatile.Write(ref _status, "Discoverable on the selected local network · identity verified only on connection");
                    });
                }
                finally { watch.Cancel(); }
                if (status != 0)
                {
                    _removalFailed = registered;
                    _status = registered ? $"Discovery removal failed ({status}); records may remain cached until expiry"
                        : $"Local discovery unavailable ({status}); QR/manual connection remains available";
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or IOException or
            NetworkInformationException or SocketException or ArgumentException or InvalidOperationException or
            System.Security.SecurityException or OperationCanceledException)
        { if (!_stop.Task.IsCompleted) _status = "Local discovery unavailable; QR/manual connection remains available"; }
        finally
        {
            NetworkChange.NetworkAddressChanged -= AddressChanged;
            if (request != IntPtr.Zero) Marshal.FreeHGlobal(request);
            if (instance != IntPtr.Zero) DnsServiceFreeInstance(instance);
            if (root.IsAllocated) root.Free();
        }
    }
    internal static async Task<uint> RegistrationLifetime(Func<Task<uint>> register, Task stop,
        Func<Task<uint>> remove, Action ready)
    {
        uint status = await register();
        if (status != 0) return status;
        ready(); await stop; return await remove();
    }
    private static void Completed(uint status, IntPtr context, IntPtr instance)
    {
        var owner = (ReceiverDiscovery)GCHandle.FromIntPtr(context).Target!;
        if (instance != IntPtr.Zero) DnsServiceFreeInstance(instance);
        owner._completion.TrySetResult(status);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Request
    {
        public uint Version, InterfaceIndex;
        public IntPtr Instance, Completion, Context, Credentials;
        public int UnicastEnabled;
    }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void Complete(uint status, IntPtr context, IntPtr instance);
    [DllImport("dnsapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr DnsServiceConstructInstance(string service, string host, ref uint ipv4, IntPtr ipv6,
        ushort port, ushort priority, ushort weight, uint count,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] keys,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] values);
    [DllImport("dnsapi.dll", ExactSpelling = true)] private static extern uint DnsServiceRegister(IntPtr request, IntPtr cancel);
    [DllImport("dnsapi.dll", ExactSpelling = true)] private static extern uint DnsServiceDeRegister(IntPtr request, IntPtr cancel);
    [DllImport("dnsapi.dll", ExactSpelling = true)] private static extern void DnsServiceFreeInstance(IntPtr instance);
}
