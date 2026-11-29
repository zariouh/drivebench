using DriveBench.Transport;
using System.Collections.Concurrent;

static class WifiLatencyChecks
{
    public static int Run()
    {
        int count=0;
        void Check(bool ok,string text) { if(!ok) throw new Exception("FAIL "+text);count++;Console.WriteLine("PASS "+text); }
        Guid selected=Guid.NewGuid(),radio=Guid.NewGuid(),other=Guid.NewGuid();
        WifiInterface[] wlan=[new(radio,4,true),new(other,9,true)];
        Check(WifiInterfaceSelection.Choose(radio,4,wlan,[])?.Id==radio,"selected connected WLAN is used directly");
        Check(WifiInterfaceSelection.Choose(selected,20,wlan,[new(20,15),new(15,4)])?.Id==radio,"hotspot resolves only through an explicit lower-layer mapping");
        Check(WifiInterfaceSelection.Choose(selected,20,wlan,[])==null,"unmapped hotspot does not change an unrelated WLAN");
        Check(WifiInterfaceSelection.Choose(selected,20,wlan,[new(20,4),new(20,9)])==null,"ambiguous radio mapping is left unchanged");
        Check(WifiInterfaceSelection.Choose(radio,4,[new(radio,4,false),new(other,9,true)],[new(4,9)])==null,"disconnected WLAN is not replaced with another radio");
        Check(WifiInterfaceSelection.Choose(selected,20,wlan,[new(20,15),new(15,20)])==null,"cyclic interface mapping terminates");
        Check(WindowsWifiApi.LayoutValid,"native layouts include correct Windows pointer alignment");
        var api=new FakeApi();var request=new WifiLatencyRequest(api,radio);
        Check(api.Writes.SequenceEqual(new[]{(3u,true)}) && request.State.Contains("effective=True"),"streaming request reports queried effective state");
        request.Dispose();request.Dispose();
        Check(api.Writes.SequenceEqual(new[]{(3u,true),(3u,false)}) && api.Disposals==1,"streaming vote releases once on idempotent disposal");
        api=new FakeApi { PriorStreaming=true };request=new WifiLatencyRequest(api,radio);request.Dispose();
        Check(api.Writes.Last()==(3u,false),"another client's global streaming value is not copied to our release vote");
        api=new FakeApi { StreamingError=50 };request=new WifiLatencyRequest(api,radio);
        Check(api.Writes.SequenceEqual(new[]{(3u,true),(2u,false)}) && request.State.Contains("fallback error=0"),"unsupported streaming selects a separately reported scan fallback");
        request.Dispose();Check(api.Writes.Last()==(2u,true) && api.Disposals==1,"scan fallback releases this client's disable vote");
        api=new FakeApi { StreamingError=50,ScanError=50 };request=new WifiLatencyRequest(api,radio);request.Dispose();
        Check(api.Writes.Count==2 && request.State.Contains("effective=not set"),"unsupported controls do not invent success or cleanup writes");
        api=new FakeApi { QueryAfterError=5 };request=new WifiLatencyRequest(api,radio);request.Dispose();
        Check(api.Writes.Last()==(3u,false) && request.State.Contains("unavailable(5)"),"effective query failure still releases an accepted request");
        api=new FakeApi { ThrowAfterSet=true };
        try { _=new WifiLatencyRequest(api,radio);throw new Exception("expected failure"); } catch(IOException) { }
        Check(api.Writes.Last()==(3u,false) && api.Disposals==1,"partial acquisition failure releases its native request");
        var opened=new ConcurrentQueue<FakeApi>();
        var controller=new WifiLatencyController(()=> {var a=new FakeApi { Radio=radio };opened.Enqueue(a);return a;},()=> (radio,4));
        Check(opened.IsEmpty,"no native request is acquired before a phone connects");
        controller.SetConnected(true);Wait(()=>controller.Report.Contains("effective=True"));
        controller.SetConnected(false);Wait(()=>controller.Report.Contains("released;"));
        Check(opened.Single().Disposals==1 && opened.Single().Writes.Last()==(3u,false),"disconnect releases the session request off the input thread");
        controller.SetConnected(true);Wait(()=>opened.Count==2 && controller.Report.Contains("effective=True"));
        controller.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Check(opened.Last().Disposals==1 && opened.Last().Writes.Last()==(3u,false),"destruction releases a reconnected session request");
        var unsupported=new FakeApi { Radio=radio };
        controller=new WifiLatencyController(()=>unsupported,()=> (selected,20));controller.SetConnected(true);
        Wait(()=>controller.Report.Contains("no unique connected WLAN mapping"));controller.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Check(unsupported.Writes.Count==0 && unsupported.Disposals==1,"unmapped hotspot lifecycle never mutates the other radio");
        return count;
    }
    private static void Wait(Func<bool> condition)
    { long end=Environment.TickCount64+2000;while(!condition()) {if(Environment.TickCount64>end) throw new Exception("Wi-Fi worker did not progress");Thread.Sleep(2);} }
    private sealed class FakeApi : IWifiApi
    {
        public readonly List<(uint,bool)> Writes=[];
        public uint StreamingError,ScanError,QueryAfterError;public bool PriorStreaming,ThrowAfterSet;public Guid Radio;
        public int Disposals;
        public WifiInterface[] Interfaces()=>Radio==Guid.Empty?[]:[new(Radio,4,true)];
        public WifiStackEdge[] Stack()=>[];
        public WifiBool Query(Guid id,uint opcode)
        { if(ThrowAfterSet && Writes.Count==1) throw new IOException("query failed");return Writes.Count==0?new(0,opcode==3 && PriorStreaming):new(QueryAfterError,opcode==3); }
        public uint Set(Guid id,uint opcode,bool value) {Writes.Add((opcode,value));return opcode==3?StreamingError:ScanError;}
        public string Observe(Guid id)=>"test observation";public string Events=>"";
        public void Dispose()=>Disposals=1;
    }
}
