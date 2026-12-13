using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace DriveBench.Transport;

internal readonly record struct WifiInterface(Guid Id,int Index,bool Connected);
internal readonly record struct WifiStackEdge(int Upper,int Lower);
internal readonly record struct WifiBool(uint Error,bool Value);
internal interface IWifiApi : IDisposable
{
    WifiInterface[] Interfaces();
    WifiStackEdge[] Stack();
    WifiBool Query(Guid id,uint opcode);
    uint Set(Guid id,uint opcode,bool value);
    string Observe(Guid id);
    string Events { get; }
}
internal static class WifiInterfaceSelection
{
    public static WifiInterface? Choose(Guid selected,int index,WifiInterface[] wlan,WifiStackEdge[] edges)
    {
        var direct=wlan.Where(w=>w.Id==selected).ToArray();
        if(direct.Length!=0) return direct.Length==1 && direct[0].Connected ? direct[0] : null;
        // A hotspot's physical radio must be demonstrated by the native interface stack.
        // Do not guess from a name, address prefix, or the first/only wireless adapter.
        var seen=new HashSet<int>();var pending=new Queue<int>();pending.Enqueue(index);
        while(pending.TryDequeue(out int current) && seen.Count<16_384)
        {
            if(current<=0 || !seen.Add(current)) continue;
            foreach(var e in edges) if(e.Upper==current && e.Lower>0) pending.Enqueue(e.Lower);
        }
        var candidates=wlan.Where(w=>w.Connected && w.Index>0 && seen.Contains(w.Index)).Distinct().ToArray();
        return candidates.Length==1 ? candidates[0] : null;
    }
}

/// <summary>Own one native client's votes; release them without copying another client's global state.</summary>
internal sealed class WifiLatencyRequest : IDisposable
{
    private readonly IWifiApi _api;private readonly Guid _id;
    private bool _stream,_scan,_closed;
    public string State { get;private set; }="not requested";
    public WifiLatencyRequest(IWifiApi api,Guid id)
    {
        _api=api;_id=id;
        try
        {
            string observer=api.Observe(id);var before=api.Query(id,3);
            uint error=before.Error==0 ? api.Set(id,3,true) : before.Error;
            _stream=error==0;
            State=$"media-streaming request error={error}; prior={Value(before)}; effective={(_stream?Value(api.Query(id,3)):"not set")}; {observer}";
            if(!_stream)
            {
                var scanBefore=api.Query(id,2);uint scanError=scanBefore.Error==0 ? api.Set(id,2,false) : scanBefore.Error;
                _scan=scanError==0;
                State+=$"; background-scan fallback error={scanError}; prior={Value(scanBefore)}; effective={(_scan?Value(api.Query(id,2)):"not set")}";
            }
            State+="; driver/radio effect unverified";
        }
        catch { Dispose();throw; }
    }
    private static string Value(WifiBool x)=>x.Error==0 ? x.Value.ToString() : $"unavailable({x.Error})";
    public void Dispose()
    {
        if(_closed) return;_closed=true;uint stream=0,scan=0;
        try { if(_stream) stream=_api.Set(_id,3,false); }
        finally { try { if(_scan) scan=_api.Set(_id,2,true); } finally { _api.Dispose(); } }
        State+=$"; own request release attempted (stream error={stream}, scan error={scan})";
    }
}

/// <summary>Native configuration and passive observations stay off UI and packet ingestion workers.</summary>
public sealed class WifiLatencyController : IAsyncDisposable
{
    private readonly object _gate=new();private readonly AutoResetEvent _changed=new(false);
    private readonly Func<IWifiApi> _open;private readonly Func<(Guid Id,int Index)> _selected;
    private readonly bool _supported;private readonly Task _worker;
    private bool _connected,_stopping;
    private string _state="PC Wi-Fi latency: waiting for a phone session",_lastEvents="";
    private IWifiApi? _observing;
    public Task Completion => _worker;
    public string Report=>Volatile.Read(ref _state)+"\n"+(Volatile.Read(ref _observing)?.Events ?? _lastEvents);
    public WifiLatencyController(IPAddress address):this(()=>new WindowsWifiApi(),()=>Resolve(address),OperatingSystem.IsWindows()) { }
    public WifiLatencyController(Guid adapterId, int index):this(()=>new WindowsWifiApi(),()=>(adapterId,index),OperatingSystem.IsWindows()) { }
    internal WifiLatencyController(Func<IWifiApi> open,Func<(Guid,int)> selected,bool supported=true)
    { _open=open;_selected=selected;_supported=supported;_worker=Task.Factory.StartNew(Run,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default); }
    private static (Guid,int) Resolve(IPAddress address)
    {
        var selected=NetworkInterface.GetAllNetworkInterfaces().SingleOrDefault(n=>n.GetIPProperties().UnicastAddresses.Any(a=>a.Address.Equals(address)));
        if(selected==null || !Guid.TryParse(selected.Id,out var id)) throw new IOException("Selected IP interface could not be resolved");
        return(id,selected.GetIPProperties().GetIPv4Properties()?.Index ?? 0);
    }
    public void SetConnected(bool value)
    { lock(_gate) { if(_stopping || _connected==value) return;_connected=value;_changed.Set(); } }
    private void Run()
    {
        WifiLatencyRequest? request=null;IWifiApi? api=null;
        void Release()
        {
            if(api==null && request==null) return;
            if(api!=null) _lastEvents=api.Events;
            try { if(request!=null) request.Dispose();else api?.Dispose(); }
            finally { Volatile.Write(ref _state,"PC Wi-Fi latency: released; "+(request?.State ?? "no native request"));request=null;api=null;Volatile.Write(ref _observing,null); }
        }
        try
        {
            while(true)
            {
                _changed.WaitOne();bool connected,stopping;
                lock(_gate) { stopping=_stopping;connected=_connected && !stopping; }
                if(!connected) Release();
                else if(api==null)
                {
                    if(!_supported) { Volatile.Write(ref _state,"PC Wi-Fi latency: unsupported platform");continue; }
                    try
                    {
                        var selected=_selected();api=_open();var wlan=api.Interfaces();
                        var target=WifiInterfaceSelection.Choose(selected.Id,selected.Index,wlan,wlan.Any(w=>w.Id==selected.Id)?[]:api.Stack());
                        if(target==null) { Release();Volatile.Write(ref _state,"PC Wi-Fi latency: unavailable; no unique connected WLAN mapping for selected IP (hotspot-only roles may not support this API)"); }
                        else { request=new WifiLatencyRequest(api,target.Value.Id);Volatile.Write(ref _observing,api);Volatile.Write(ref _state,"PC Wi-Fi latency: "+request.State); }
                    }
                    catch(Exception ex) when(ex is IOException or NetworkInformationException or InvalidOperationException or ExternalException or DllNotFoundException or EntryPointNotFoundException)
                    { Release();Volatile.Write(ref _state,"PC Wi-Fi latency unavailable: "+ex.Message); }
                }
                if(stopping) break;
            }
        }
        finally { if(api!=null) Release();lock(_gate) _changed.Dispose(); }
    }
    public async ValueTask DisposeAsync()
    {
        lock(_gate) { if(!_stopping) { _stopping=true;_changed.Set(); } }
        try { await _worker.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch(TimeoutException) { Volatile.Write(ref _state,"PC Wi-Fi latency: cleanup pending; native call has not returned within five seconds"); }
    }
}

internal sealed class WindowsWifiApi : IWifiApi
{
    private IntPtr _handle;private NotificationCallback? _callback;
    private readonly ConcurrentQueue<string> _events=new();
    public string Events=>string.Join("\n",_events);
    public WindowsWifiApi() { uint error=WlanOpenHandle(2,IntPtr.Zero,out _,out _handle);if(error!=0) throw new IOException($"WlanOpenHandle error={error}"); }
    private static int Index(NetworkInterface n) { try { return n.GetIPProperties().GetIPv4Properties()?.Index ?? 0; } catch(NetworkInformationException) { return 0; } }
    public WifiInterface[] Interfaces()
    {
        uint error=WlanEnumInterfaces(_handle,IntPtr.Zero,out var memory);if(error!=0) throw new IOException($"WlanEnumInterfaces error={error}");
        try
        {
            int count=Marshal.ReadInt32(memory);if(count<0 || count>1024) throw new IOException("Invalid WLAN interface count");
            int offset=Marshal.OffsetOf<InterfaceList>(nameof(InterfaceList.First)).ToInt32(),size=Marshal.SizeOf<InterfaceInfo>();
            var indices=NetworkInterface.GetAllNetworkInterfaces().Where(n=>Guid.TryParse(n.Id,out _)).ToDictionary(n=>Guid.Parse(n.Id),Index);
            return Enumerable.Range(0,count).Select(i=>Marshal.PtrToStructure<InterfaceInfo>(memory+offset+i*size)).Select(i=>new WifiInterface(i.Id,indices.GetValueOrDefault(i.Id),i.State==1)).ToArray();
        }
        finally { WlanFreeMemory(memory); }
    }
    public WifiStackEdge[] Stack()
    {
        uint error=GetIfStackTable(out var memory);if(error==1168) return [];if(error!=0) throw new IOException($"GetIfStackTable error={error}");
        try
        {
            int count=Marshal.ReadInt32(memory);if(count<0 || count>16_384) throw new IOException("Invalid interface stack count");
            int offset=Marshal.OffsetOf<StackTable>(nameof(StackTable.First)).ToInt32(),size=Marshal.SizeOf<StackRow>();
            return Enumerable.Range(0,count).Select(i=>Marshal.PtrToStructure<StackRow>(memory+offset+i*size)).Select(i=>new WifiStackEdge((int)i.Upper,(int)i.Lower)).ToArray();
        }
        finally { FreeMibTable(memory); }
    }
    public WifiBool Query(Guid id,uint opcode)
    {
        uint error=WlanQueryInterface(_handle,ref id,opcode,IntPtr.Zero,out uint size,out var memory,out _);
        try { return new(error!=0?error:size!=4 || memory==IntPtr.Zero?13u:0u,error==0 && size==4 && memory!=IntPtr.Zero && Marshal.ReadInt32(memory)!=0); }
        finally { if(memory!=IntPtr.Zero) WlanFreeMemory(memory); }
    }
    public uint Set(Guid id,uint opcode,bool value) { int flag=value?1:0;return WlanSetInterface(_handle,ref id,opcode,4,ref flag,IntPtr.Zero); }
    public string Observe(Guid id)
    {
        _callback=(ref Notification data,IntPtr context)=>
        {
            if(data.Id!=id || data.Source!=8) return;
            // For connection events read only the reason DWORD from
            // WLAN_CONNECTION_NOTIFICATION_DATA. Omit SSIDs and profile data.
            string name=data.Code switch
            {
                7 => "scan completed", 8 => "scan failed", 9 => "association started",
                10 => "association complete", 11 => "association attempt failed",
                20 => "disassociating", 21 => "disassociated", _ => $"ACM event {data.Code}"
            };
            const int reasonOffset = 560; // WinSDK wlanapi.h, after DOT11_SSID, BSS type and BOOL
            string reason = data.Code is 10 or 11 or 21 && data.Data != IntPtr.Zero && data.Size >= reasonOffset + 4
                ? $" reason=0x{Marshal.ReadInt32(data.Data, reasonOffset):X8}" : "";
            _events.Enqueue($"{DateTimeOffset.UtcNow:O} pc-us={MonoClock.Us} WLAN {name}{reason}");while(_events.Count>32) _events.TryDequeue(out _);
        };
        uint error=WlanRegisterNotification(_handle,8,true,_callback,IntPtr.Zero,IntPtr.Zero,out _);
        return $"passive ACM observation error={error}; completion events do not measure scan start/radio airtime";
    }
    public void Dispose()
    {
        if(_handle==IntPtr.Zero) return;
        // Never close from the native notification callback.
        WlanRegisterNotification(_handle,0,true,null,IntPtr.Zero,IntPtr.Zero,out _);
        WlanCloseHandle(_handle,IntPtr.Zero);_handle=IntPtr.Zero;GC.KeepAlive(_callback);_callback=null;
    }
    internal static bool LayoutValid=>Marshal.SizeOf<InterfaceInfo>()==532 && Marshal.OffsetOf<InterfaceList>(nameof(InterfaceList.First)).ToInt32()==8 && Marshal.SizeOf<StackRow>()==8 && Marshal.OffsetOf<StackTable>(nameof(StackTable.First)).ToInt32()==4 && Marshal.OffsetOf<Notification>(nameof(Notification.Data)).ToInt32()==(IntPtr.Size==8?32:28);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] private struct InterfaceInfo { public Guid Id;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Description;public uint State; }
    [StructLayout(LayoutKind.Sequential)] private struct InterfaceList { public uint Count,Index;public InterfaceInfo First; }
    [StructLayout(LayoutKind.Sequential)] private struct StackRow { public uint Upper,Lower; }
    [StructLayout(LayoutKind.Sequential)] private struct StackTable { public uint Count;public StackRow First; }
    [StructLayout(LayoutKind.Sequential)] private struct Notification { public uint Source,Code;public Guid Id;public uint Size;public IntPtr Data; }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void NotificationCallback(ref Notification data,IntPtr context);
    [DllImport("wlanapi.dll")] private static extern uint WlanOpenHandle(uint version,IntPtr reserved,out uint negotiated,out IntPtr handle);
    [DllImport("wlanapi.dll")] private static extern uint WlanCloseHandle(IntPtr handle,IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern uint WlanEnumInterfaces(IntPtr handle,IntPtr reserved,out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr memory);
    [DllImport("wlanapi.dll")] private static extern uint WlanQueryInterface(IntPtr handle,ref Guid id,uint opcode,IntPtr reserved,out uint size,out IntPtr data,out uint type);
    [DllImport("wlanapi.dll")] private static extern uint WlanSetInterface(IntPtr handle,ref Guid id,uint opcode,uint size,ref int value,IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern uint WlanRegisterNotification(IntPtr handle,uint source,[MarshalAs(UnmanagedType.Bool)] bool ignore,NotificationCallback? callback,IntPtr context,IntPtr reserved,out uint previous);
    [DllImport("iphlpapi.dll")] private static extern uint GetIfStackTable(out IntPtr table);
    [DllImport("iphlpapi.dll")] private static extern void FreeMibTable(IntPtr memory);
}
