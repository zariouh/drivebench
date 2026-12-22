using DriveBench.Core;
using DriveBench.Transport;
using System.Diagnostics;
using System.Buffers.Binary;
using System.Text.Json;

sealed class AdapterCheck : IOutputOwner
{
    public bool Ready=>true;
    public bool CanArm=>true;
    public HostStatus Status=>default;
    public ulong AppliedNetworkSequence=>0;
    public int Delivered;
    public void Disarm(){}
    public void Publish(PadReport report,long deadline,ulong seq)=>throw new InvalidOperationException();
    public void PublishAtRate(byte rate,DigitalFrame? update,PadReport report,long deadline,ulong sequence,ulong session){
        if(session!=1||sequence==0||update?.Held!=4096||report.Steering!=1234||rate!=255)throw new InvalidDataException();
        Delivered++;
    }
    public static async Task Check(TrustedDeviceStore store)
    {
        var slot=new OutputSlot();
        var sink=new AdapterCheck();
        slot.Replace(sink);
        await using var rx=new NativeReceiver(store,slot,"unused","unused");
        var pair=store.Enroll("Fixture");
        var nonce=Wire.Token();
        if(!rx.Authorize(JsonSerializer.SerializeToElement(new{op="verify",device=pair.Id,name="Fixture",pin=rx.Fingerprint,nonce,
            proof=TrustedDeviceStore.Proof(pair.Secret,pair.Id,nonce,rx.Fingerprint)})))throw new Exception();
        byte[] b=new byte[200]; b[0]=1;
        var d=new DigitalFrame{Held=4096,Revision=1};
        using var stream=new MemoryStream(b);
        void Feed(ulong i){
            long now=Stopwatch.GetTimestamp();
            d.HoldUntil=now+Stopwatch.Frequency/25;
            BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(8),i);
            d.Encode(b.AsSpan(24),new InputFrame(i,now,now+Stopwatch.Frequency/10,1,true,new PadReport(1234,0,0)){RateHint=255});
            stream.Position=0;
            rx.Binary(0xff02,stream,Stream.Null);
        }
        Feed(1);
        long start=GC.GetAllocatedBytesForCurrentThread();
        for(ulong i=2;i<=1001;i++)Feed(i);
        long bytes=GC.GetAllocatedBytesForCurrentThread()-start;
        Console.WriteLine($"managed adapter 1000 V5 frames, {bytes} allocated bytes");
        if(bytes!=0||sink.Delivered!=1001)throw new Exception("Managed adapter regression");
    }
}
