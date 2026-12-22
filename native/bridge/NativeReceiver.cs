using DriveBench.Core;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace DriveBench.Transport;

// WPF owns the existing output slot. Only this dedicated reader publishes to
// it. No dispatcher callbacks or UI operations run on the movement worker.
public sealed class NativeReceiver : IAsyncDisposable
{
    private readonly TrustedDeviceStore store;
    private readonly TrustedDeviceStore.NativeLease lease;
    private readonly OutputSlot output;
    private readonly object gate=new();
    private readonly CancellationTokenSource lifetime=new();
    private readonly TaskCompletionSource bound=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly byte[] data=new byte[200], response=new byte[25];
    private readonly DigitalFrame digital=new();
    private readonly string engine, hash;
    private readonly bool? native;
    private HostStatus? completed;
    private bool restart;
    internal int HostPid {get;private set;}
    public void RestartNative(){lock(gate)if(view.Connected)restart=true;}
    public HostStatus? Preview {get{lock(gate){
        if(completed is not {} sample || Stopwatch.GetElapsedTime(sample.CompletedTicks)>=TimeSpan.FromMilliseconds(150))return null;
        return sample;
    }}}
    public OutputReadback Readback=>Preview is {} s ? s.RealDriver ? OutputReadback.Matches : OutputReadback.DryRun : OutputReadback.Unavailable;
    public OutputAvailability Availability=>Preview is {} s ? new(true,s.State==LeaseState.Idle&&s.Report.IsNeutral,"") : new(false,false,"Waiting for native controller");
    private Process? process;
    private Task pump=Task.CompletedTask, discovery=Task.CompletedTask, monitor=Task.CompletedTask;
    private Task? retirement;
    private TaskCompletionSource? terminal;
    private bool closingOnPc;
    private volatile bool exited;
    public bool Exited => exited;

    private string? invitation;
    private long expiry;
    private ulong revision, session, last;
    private bool ending, stopping, reset, lost, suspended;
    private IPEndPoint? endpoint;
    private ReceiverView view=new("Waiting for phone",false,false,false,0,0,0,0);
    public NativeReceiver(TrustedDeviceStore store,OutputSlot output,string engine,string hash,bool? native=null)
    {
        this.native=native; this.store=store;
        this.output=output;
        this.engine=Path.GetFullPath(engine);
        this.hash=hash;
        // Prepare the digital decoder and publisher on the preparation worker.
        // No synthetic command is ever sent to the output slot.
        digital.Revision=1;
        digital.Encode(data.AsSpan(24),new InputFrame(1,1,2,1,true,default));
        digital.Decode(data.AsSpan(24));
        digital.Reset();
        System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(
            typeof(OutputSlot).GetMethod(nameof(OutputSlot.PublishAtRate))!.MethodHandle);
        lease=store.AcquireNativeLease();
        lease.RevokeInvitation=()=>{lock(gate) Cancel();};
    }
    public string Fingerprint=>lease.Pin;
    public IPEndPoint? ListeningEndpoint {get {lock(gate)return endpoint;}}
    public int ControlPort=>ListeningEndpoint?.Port??0;
    public bool UsbLost {get {lock(gate)return lost;}}
    public bool LanAdmissionSuspended {get {lock(gate)return suspended;}}
    public string ConnectionEvents {get;private set;}="";
    public ReceiverView View=>ReadView(out _);
    public ReceiverView ReadView(out OutputAvailability availability)
    {
        lock(gate){
            availability=native.HasValue?Availability:output.Availability;
            return view with {PairingExpiresUs=expiry,ControlsInterrupted=ending||reset};
        }
    }
    public void RecordOutputLifecycle(string message)=>ConnectionEvents=message;
    public bool SetLanAdmissionSuspended(bool value)
    {
        lock(gate){
            if(stopping||suspended==value)return false;
            suspended=value;
            if(value)Cancel();
            return true;
        }
    }
    public (string Text,long ExpiresUs)? OpenPairing(IPAddress address)
    {
        lock(gate){
            if(stopping||endpoint==null||!endpoint.Address.Equals(address)||suspended||view.Connected)return null;
            output.Disarm();
            invitation=Wire.Token();
            expiry=Math.Max(expiry+1,MonoClock.Us+60_000_000);
            var host=address.IsIPv6LinkLocal?new IPAddress(address.GetAddressBytes()):address;
            view=view with {PairingAttemptFailed=false};
            return ($"drivebench://pair?v=1&host={host}&port={endpoint.Port}&pin={Fingerprint}&token={invitation}{(usb==null?"":"&link=usb")}",expiry);
        }
    }
    private void Cancel(){invitation=null;expiry=0;}
    public bool CancelPairing(long until)
    {
        lock(gate){if(expiry!=until||invitation==null)return false;Cancel();return true;}
    }
    private UsbReceiverBinding? usb;
    private IPAddress address=IPAddress.None;
    public async Task StartAsync(IPAddress address,int controlPort=49174,int inputPort=49173,UsbReceiverBinding? usb=null,int? lanPrefixLength=null)
    {
        this.address=address;
        this.usb=usb;
        if(usb!=null&&(!usb.Address.Equals(address)||!usb.IsAvailable()))throw new IOException("Selected USB interface unavailable.");
        if(usb==null && !IPAddress.IsLoopback(address) && lanPrefixLength==null)throw new IOException("Missing local network prefix.");
        using var binary=File.Open(engine,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(!string.Equals(Convert.ToHexString(SHA256.HashData(binary)),hash,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Native receiver does not match this build.");
        var start=new ProcessStartInfo(engine){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true};
        foreach(var arg in new[]{"--listen",new IPEndPoint(address,controlPort).ToString(),(usb?.PrefixLength??lanPrefixLength??24).ToString(),
            (usb?.Index??0).ToString(),inputPort.ToString(),Environment.ProcessId.ToString()})start.ArgumentList.Add(arg);
        if(native is bool real)start.ArgumentList.Add(real?"native":"native-dry");
        var child=process=Process.Start(start)??throw new IOException("Cannot start native listener.");
        pump=Task.Factory.StartNew(()=>{
            try { TrustedDeviceStore.ServeNative(lease,child.StandardOutput.BaseStream,child.StandardInput.BaseStream,receiver:this); }
            catch(Exception ex){bound.TrySetException(ex);ConnectionEvents="Native channel stopped: "+ex.GetType().Name;}
            finally{
                lock(gate){exited=!stopping&&endpoint!=null;endpoint=null;End();Cancel();stopping=true;}
                bound.TrySetException(new IOException("Native receiver exited."));
                lifetime.Cancel();
                Kill();
            }
        },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
        await bound.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        if(usb!=null){
            discovery=Task.Run(()=>UsbEndpointDiscovery.Listen(usb,ControlPort,(id,nonce,ep)=>{
                lock(store.Gate)return lifetime.IsCancellationRequested?null:store.SignUsbEndpoint(id,nonce,Fingerprint,ep);
            },ex=>ConnectionEvents=ex.SocketErrorCode.ToString(),lifetime.Token));
            monitor=Task.Run(async()=>{
                try {
                    using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(500));
                    while(await timer.WaitForNextTickAsync(lifetime.Token)){
                        if(!usb.IsAvailable())break;
                    }
                }catch(OperationCanceledException){return;}
                catch(System.Net.NetworkInformation.NetworkInformationException){}
                lock(gate){lost=true;stopping=true;Withdraw();}
                Kill();
            });
        }
    }
    internal bool Notification(JsonElement msg)
    {
        lock(gate){
            switch(msg.GetProperty("op").GetString()){
                case "bound":
                    endpoint=new IPEndPoint(address,msg.GetProperty("port").GetInt32());
                    bound.TrySetResult(); return true;
                case "ended": End();return true;
                default:return false;
            }
        }
    }
    internal bool Authorize(JsonElement msg)
    {
        lock(store.Gate)lock(gate){
            if(stopping||suspended||lost||view.Connected)return false;
            bool resume=msg.GetProperty("op").GetString()=="verify";
            if(!resume && (invitation==null||MonoClock.Us>=expiry||!Wire.EqualToken(invitation,msg.GetProperty("token").GetString())))return false;
            try {if(!lease.Request(msg))return false;}
            catch(InvalidDataException){return false;}
            Cancel();
            terminal=new(TaskCreationOptions.RunContinuationsAsynchronously);
            lease.Connected=true;
            ending=reset=false;
            session=revision=last=0;
            output.Disarm();
            view=new("Preparing controls",true,false,false,1,0,0,0){PhoneName=msg.GetProperty("name").GetString(),Resuming=resume};
            return true;
        }
    }
    private void End()
    {
        if(view.Connected)output.Disarm();
        terminal?.TrySetResult();
        completed=null;restart=false;lease.Connected=false;
        view=new("Waiting for phone",false,false,false,0,0,0,0){PreviousPhoneEnded=view.Connected||view.PreviousPhoneEnded,
            DisconnectedOnPc=ending,PairingAttemptFailed=invitation!=null};
        ending=reset=false;
    }
    private static ulong U64(ReadOnlySpan<byte>b)=>BinaryPrimitives.ReadUInt64LittleEndian(b);
    private static long Us(long ticks)=>(long)((Int128)ticks*1_000_000/Stopwatch.Frequency);
    internal void Binary(int tag,Stream from,Stream to)
    {
        if(native.HasValue){
            if(tag!=0xff03)throw new InvalidDataException();
            from.ReadExactly(data.AsSpan(0,90));
            lock(gate){
                HostPid=BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(86));
                completed=data[30]==0?null:HostStatus.Decode(data.AsSpan(30,40));
                if(completed is {} s && (s.RealDriver!=native.Value || !s.ReadbackMatches))throw new InvalidDataException();
                if(completed is {RealDriver:true} verified){
                    short Axis(int offset)=>BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset));
                    var observed=new ObservedController((ushort)Axis(70),data[72],data[73],Axis(74),Axis(76),Axis(78),Axis(80),
                        BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(82)));
                    if(!observed.Matches(verified.Report))throw new InvalidDataException();
                    completed=verified with {Verification=new(VerificationKind.Match,Observed:observed)};
                }
                response[0]=(byte)(((ending||stopping)?8:0)|(restart?16:0)|(closingOnPc?32:0));
                restart=false;
                bool armed=data[0]==1&&!ending&&!stopping;
                view=view with {Armed=armed,Sync=data[1]!=0,Epoch=BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(2)),
                    ReceivedSequence=U64(data.AsSpan(6)),AppliedSequence=U64(data.AsSpan(22)),Recovering=data[0]==2,
                    UncertaintyMs=BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(14))/1000,
                    Message=armed?"Driving":"Preparing controls",WaitingForNeutralProof=!armed};
            }
            to.Write(response);to.Flush();return;
        }
        if(tag==0xff01){
            from.ReadExactly(data.AsSpan(0,30));
            lock(gate){
                var a=output.Availability;
                var s=output.Status;
                ulong fence=U64(data.AsSpan(22));
                if(reset&&fence!=0&&revision>=fence&&a.CanArm)reset=false;
                bool ready=a.Ready&&!reset&&!ending&&!stopping;
                response[0]=(byte)((ready?1:0)|(ready&&a.CanArm?2:0)|(s.RealDriver?4:0)|((ending||stopping)?8:0)|(reset?16:0)|(closingOnPc?32:0));
                BinaryPrimitives.WriteInt64LittleEndian(response.AsSpan(1),Us(s.CompletedTicks));
                BinaryPrimitives.WriteUInt64LittleEndian(response.AsSpan(9),output.AppliedNetworkSequence);
                BinaryPrimitives.WriteUInt64LittleEndian(response.AsSpan(17),revision);
                bool armed=data[0]==1&&ready;
                view=view with {Armed=armed,Sync=data[1]!=0,Epoch=BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(2)),
                    ReceivedSequence=U64(data.AsSpan(6)),AppliedSequence=output.AppliedNetworkSequence,Recovering=data[0]==2,
                    UncertaintyMs=BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(14))/1000,
                    Message=armed?"Driving":ready?"Preparing controls":a.Reason,WaitingForNeutralProof=ready&&!armed};
            }
            to.Write(response);to.Flush();return;
        }
        if(tag!=0xff02)throw new InvalidDataException();
        from.ReadExactly(data.AsSpan(0,64));
        ulong owner=U64(data),net=U64(data.AsSpan(8)),rev=U64(data.AsSpan(16));
        bool extended=data[28]==5;
        if(extended)from.ReadExactly(data.AsSpan(64,136));
        var frame=extended?digital.Decode(data.AsSpan(24,176)):InputFrame.Decode(data.AsSpan(24,40));
        lock(gate){
            if(!view.Connected||ending||stopping)return;
            if(owner==0||session!=0&&owner!=session||frame.Sequence<=last||frame.Armed!=(net!=0))throw new InvalidDataException();
            session=owner;last=frame.Sequence;
            if(!frame.Armed&&!extended){
                output.Disarm();revision=rev;
                return;
            }
            if(reset||revision!=rev)return;
            long now=Stopwatch.GetTimestamp();
            if(frame.SentTicks>now||frame.DeadlineTicks<=frame.SentTicks||
                frame.DeadlineTicks-frame.SentTicks>Stopwatch.Frequency/5)
                throw new InvalidDataException("Invalid native deadline");
            if (frame.DeadlineTicks<=now) {
                if(extended) { digital.Reset();digital.Cancel=XboxButtons.All;output.PublishDigital(digital,default,0,0,session); }
                return;
            }
            output.PublishAtRate(frame.RateHint,extended?digital:null,frame.Report,Us(frame.DeadlineTicks),net,session);
            view=view with {AcceptedSequence=net};
        }
    }
    private void Withdraw(){ending=true;output.Disarm();}
    public void DisconnectPhone(){lock(gate)if(view.Connected)Withdraw();}
    public void BeginCloseFromPc(){lock(gate){closingOnPc=true;stopping=true;Cancel();Withdraw();}}
    public void OutputHostInterrupted(IOutputOwner owner,string reason,string detail)
    {
        lock(gate){if(output.Owns(owner)){reset=true;output.Disarm();ConnectionEvents=reason+" "+detail;}}
    }
    public bool TryPrepareOutputRecovery(Action detach,bool allowArmed=false)
    {
        lock(gate){
            if(!allowArmed&&!reset&&(view.Armed||view.Recovering))return false;
            reset=view.Connected;
            detach();return true;
        }
    }
    public void InstallOutput(IOutputOwner owner){lock(gate){if(stopping)throw new OperationCanceledException();output.Replace(owner);}}
    internal int ChildId=>process?.Id??throw new InvalidOperationException();
    private void Kill(){try{if(process is {HasExited:false} child)child.Kill();}catch(InvalidOperationException){}}
    public bool TryRetireBinding(bool onlyIdle,out Task task){
        lock(gate){
            if(onlyIdle&&(view.Connected||invitation!=null&&expiry>MonoClock.Us)){task=Task.CompletedTask;return false;}
            stopping=true;Cancel();Withdraw();
            retirement??=Task.Run(Retire);
            task=retirement.WaitAsync(TimeSpan.FromSeconds(2));return true;
        }
    }
    private async Task Retire(){
        if(terminal!=null){
            try {await terminal.Task.WaitAsync(TimeSpan.FromMilliseconds(350)).ConfigureAwait(false);}
            catch(TimeoutException){}
        }
        lifetime.Cancel();Kill();
        if(process!=null)await process.WaitForExitAsync().ConfigureAwait(false);
        await Task.WhenAll(pump,monitor,discovery).ConfigureAwait(false);
        process?.Dispose();lease.Dispose();lifetime.Dispose();
    }
    public ValueTask CloseFromPcAsync(){BeginCloseFromPc();return DisposeAsync();}
    public ValueTask DisposeAsync(){TryRetireBinding(false,out var task);return new(task);}
}
