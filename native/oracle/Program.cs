using DriveBench.Transport;
using System.Diagnostics;
using System.Buffers.Binary;

if (args is ["--listener",var binary,var controller]) { TrustCheck.Run(engine:binary,host:controller,live:true); return; }
if (args is ["--rust-probe",var rx,var nativeHost]) { TrustCheck.Run(engine:rx,host:nativeHost,rustHost:true); return; }
if (args is ["--probe",var engine,var host]) { TrustCheck.Run(engine:engine,host:host); return; }
if (args is ["--broker"]) { TrustCheck.Run(true); return; }
if (args is ["--trust"]) { TrustCheck.Run(); return; }
if (args is ["--admission"]) { AdmissionCheck.Run(); return; }
if (args is ["--host"]) { await HostCheck.Run(); return; }
// Generate deterministic test data only. Never load session keys.
byte[] key = new byte[32];
var frames = new List<byte[]>();
foreach (int size in new[]{88,96,180})
{
    var packet = new InputPacket((ushort)(size == 88 ? 1 : 65),7,1,1000000,999000,1,-1234,12345,45678,0,0,size != 88);
    var b = packet.Encode(key);
    if (size == 180)
    {
        Array.Resize(ref b,180);
        b[4]=5;
        Array.Clear(b,72,92);
        b[73]=16;
        b[148]=1;
        b.AsSpan(80,28).Fill(255);
    }
    void Add(byte[] x)
    {
        Wire.Sign(x,key,size-16);
        frames.Add(x);
    }
    Add(b);
    for(int i=0;i<size-16;i++)
        for(int bit=0;bit<8;bit++){
            var m=(byte[])b.Clone();
            m[i]^=(byte)(1<<bit);
            Add(m);
        }
    for(int i=0;i<size;i++){
        var m=(byte[])b.Clone();
        m[i]^=1;
        frames.Add(m);
    }
    foreach(uint rate in new uint[]{165,200,240,500,1000}){
        var m=(byte[])b.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(m.AsSpan(44),rate);
        Add(m);
    }
}
using var writer = new BinaryWriter(File.Create(args.Single()));
foreach(var b in frames){
    bool valid=InputPacket.TryDecode(b,key,out var p);
    writer.Write((byte)b.Length);
    writer.Write(b);
    writer.Write(valid);
    writer.Write(p.Report.Steering);
    writer.Write(p.Report.Brake);
    writer.Write(p.Report.Throttle);
}
int accepted=0;
var clock=Stopwatch.StartNew();
long start=GC.GetAllocatedBytesForCurrentThread();
for(int i=0;i<8;i++)foreach(var b in frames)
    if(InputPacket.TryDecode(b,key,out _)) accepted++;
long bytes=GC.GetAllocatedBytesForCurrentThread()-start;
clock.Stop();
Console.WriteLine($"{frames.Count*8} decodes, {accepted} accepted, {clock.Elapsed.TotalMilliseconds} ms, {bytes} managed bytes");
