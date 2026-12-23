using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DriveBench.Transport;

static class ReceiverCheck
{
    internal static async Task Run(TrustedDeviceStore store,string exe,string host)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var ct=timeout.Token;
        var slot=new OutputSlot();
        await using var original=new HostConnection();
        bool direct=host=="direct";
        if(!direct)await original.StartAsync(Path.GetFullPath(host),false,ct);
        if(!direct)slot.Replace(original);
        string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(exe)));
        await using var replacement=new HostConnection();
        await using var rx=new NativeReceiver(store,slot,exe,hash,direct?false:null);
        DriveBench.Core.HostStatus Status()=>direct?rx.Preview??default:slot.Status;
        await rx.StartAsync(IPAddress.Loopback,0,0);
        if (direct && (rx.Availability.Phase != NativePhase.WaitingForPhone || rx.HostPid != 0))
            throw new Exception("Idle listener claimed controller ownership");
        if(direct && !rx.BeginRecording(Path.GetTempPath())) throw new Exception("Capture did not arm");
        string id=Wire.Token(),secret=Wire.Token();
        string invite=rx.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
        using var anchor=store.LoadCertificate();
        using var clientKey=anchor.GetECDsaPublicKey();
        async Task Until(Func<bool> check){
            while(!check())await Task.Delay(2,ct);
        }
        for(int run=0;run<2;run++){
            using var client=new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback,rx.ControlPort,ct);
            using var tls=new SslStream(client.GetStream(),false,(_,cert,_,_)=>{
                if(cert==null)return false;
                using var leaf=X509CertificateLoader.LoadCertificate(cert.GetRawCertData());
                using var pk=leaf.GetECDsaPublicKey();
                return pk!.ExportSubjectPublicKeyInfo().SequenceEqual(clientKey!.ExportSubjectPublicKeyInfo());
            });
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost="localhost"},ct);
            Task Send(object x)=>ControlFraming.WriteAsync(tls,x,ct);
            Task<JsonElement> Read()=>ControlFraming.ReadAsync(tls,ct);
            await Send(new{v=1,auth=2,link="wifi",name="Phone",automaticControls=1,gameButton=2,digitalButtons=1,recovery=4,resume=run>0,token=invite,device=id,enrollDevice=id,enrollCredential=secret});
            if(run>0){
                var challenge=await Read();
                await Send(new{type="proof",proof=TrustedDeviceStore.Proof(secret,id,challenge.GetProperty("nonce").GetString()!,rx.Fingerprint)});
            }
            var welcome=await Read();
            var key=welcome.GetProperty("inputKey").GetBytesFromBase64();
            ulong session=welcome.GetProperty("session").GetUInt64();
            using var udp=new UdpClient();
            udp.Connect(IPAddress.Loopback,welcome.GetProperty("inputPort").GetInt32());
            ulong seq=0;
            async Task Packet(uint epoch,short steer,bool armed){
                long now=MonoClock.Us;
                var p=new InputPacket((ushort)(armed?67:66),session,++seq,now,now,epoch,steer,0,0,0,0,true){RateHint=(byte)(armed?255:0)};
                await udp.SendAsync(p.Encode(key),ct);
            }
            async Task V5(byte contact,short steer){
                long now=MonoClock.Us;
                var p=new InputPacket(67,session,++seq,now,now,2,steer,0,65535,0,0,true){RateHint=255};
                var b=new byte[180];
                Array.Copy(p.Encode(key),b,72);
                b[4]=5;b[73]=(byte)((contact&1)*16);b[148]=contact;
                Array.Fill<byte>(b,255,80,28);
                Wire.Sign(b,key,164);
                await udp.SendAsync(b,ct);
            }
            async Task<JsonElement> Tick(uint epoch=0,int request=0){
                var t=await Read();
                long phone2=MonoClock.Us;
                if(epoch!=0){
                    await Packet(epoch,0,false);
                    // A movement echo from before replacement may still be queued.
                    // Wait for the specific neutral proof before sending arm.
                    while (true) {
                        var feedback = (await udp.ReceiveAsync(ct)).Buffer;
                        if (feedback.Length != 80 || BitConverter.ToUInt64(feedback,8)!=session)
                            throw new InvalidDataException("Invalid feedback session");
                        var signed = (byte[])feedback.Clone();
                        Wire.Sign(signed,welcome.GetProperty("statusKey").GetBytesFromBase64(),64);
                        if (!signed.SequenceEqual(feedback)) throw new InvalidDataException("Invalid feedback signature");
                        if (BitConverter.ToUInt64(feedback,24)==seq) break;
                    }
                }
                await Send(new{phone2,phone3=MonoClock.Us,request,command=epoch==0?"none":"arm",epoch,gyro=false});
                return await Read();
            }
            JsonElement ack;
            do {ack=await Tick();}while(!ack.GetProperty("sync").GetBoolean()||!ack.GetProperty("ready").GetBoolean());
            ack=await Tick(1,1);
            if(!ack.GetProperty("armed").GetBoolean())throw new Exception(ack.ToString());
            await Packet(2,1234,true);
            await Until(()=>Status().Report.Steering==1234);
            if(run==0){
                do{await V5(1,1235);await Task.Delay(5,ct);}while(Status().Report.ButtonMask!=4096);
                if(Status().Report.Throttle!=255||Status().Report.Steering!=1235)throw new Exception("axis interference");
                await V5(2,1236);
                await Until(()=>Status().Report.ButtonMask==0&&Status().Report.Steering==1236);
                await Until(()=>rx.View.Armed);
                if(rx.TryPrepareOutputRecovery(()=>throw new Exception("early detach")))throw new Exception();
                rx.DisconnectPhone();
                do {ack=await Tick();}while(!ack.GetProperty("terminal").GetBoolean());
                await Until(()=>!rx.View.Connected&&(direct||slot.CanArm));
                if(direct){
                    var zip=await rx.Export.WaitAsync(ct) ?? throw new Exception("Missing DB11 archive");
                    using(var z=System.IO.Compression.ZipFile.OpenRead(zip)){
                        foreach(var role in new[]{"receiver","host"}){
                            using var csv=new StreamReader(z.Entries.Single(e=>e.Name.Contains("-"+role+"-")).Open());
                            var data=csv.ReadToEnd();
                            foreach (var stage in role=="receiver" ? new[]{"Phone","Receiver","ClockExchange","Bridge","DigitalUpdate"} : new[]{"HostRead","HostSubmit","HostCompleted"})
                                if(!data.Contains("db11,"+stage+","))throw new Exception("Missing "+stage);
                            if (!data.Contains("db11-tail-coverage,0,0")) throw new Exception("Unexpected tail");
                            if (OperatingSystem.IsWindows() && !data.Contains("db11-cpu,")) throw new Exception("Missing CPU observation");
                            if (role=="host") {
                                if (!data.Contains("db11-native-coalesced,")) throw new Exception("Missing status coverage");
                                string[]? pending=null;
                                foreach(var line in data.Split('\n')) {
                                    if(line.StartsWith("db11,HostSubmit,")) pending=line.Split(',');
                                    if(!line.StartsWith("db11,HostCompleted,")) continue;
                                    var completed=line.Split(',');
                                    if(pending==null || pending.Length!=13 || completed.Length!=13 ||
                                        !pending.Skip(2).Take(4).SequenceEqual(completed.Skip(2).Take(4)))
                                        throw new Exception("DB-11 session, sequence, pipe or submit start mismatch");
                                    pending=null;
                                }
                                if(pending!=null)throw new Exception("Unpaired submission");
                            } else {
                                foreach(var stage in new[]{"accepted","authenticated","capture-ready","first-udp","first-output","first-armed","first-fresh"})
                                    if(!data.Contains("db11-connection,"+stage+","))throw new Exception("Missing "+stage);
                            }
                            if(data.Contains(Convert.ToBase64String(key)) || data.Contains(secret))throw new Exception("Unexpected credential");
                        }
                    }
                    if(Environment.GetEnvironmentVariable("DRIVEBENCH_KEEP_FIXTURE")=="1")Console.WriteLine(zip);
                    else File.Delete(zip);
                    Console.WriteLine("DB11 dry capture exported");
                }
            }else{
                if(direct){
                    await Until(()=>rx.View.Armed && rx.HostPid>0);
                    for (int attempt = 1; attempt <= 3; ++attempt)
                    {
                        using var previous=System.Diagnostics.Process.GetProcessById(rx.HostPid);
                        previous.Kill();
                        await previous.WaitForExitAsync(ct);
                        var phase = attempt == 3 ? NativePhase.Exhausted : NativePhase.Restoring;
                        await Until(()=>rx.Availability.Phase==phase);
                        if (rx.View.Armed || !rx.View.Connected || rx.Preview!=null || rx.HostPid!=0)
                            throw new Exception("Retired authority remained visible");
                        if (phase==NativePhase.Exhausted)
                        {
                            ack=await Tick();
                            if (ack.GetProperty("ready").GetBoolean() || ack.GetProperty("armed").GetBoolean())
                                throw new Exception("Exhaustion restored authority");
                            rx.RestartNative();
                        }
                        while (!rx.Availability.CanArm)
                        {
                            ack=await Tick();
                            if (ack.GetProperty("armed").GetBoolean()) throw new Exception("Rearmed without proof");
                            if (ack.GetProperty("epoch").GetUInt32()!=3) throw new Exception("Unexpected PC control state while paused");
                        }
                        if (rx.HostPid<=0 || !previous.HasExited || !Status().Report.IsNeutral)
                            throw new Exception("Missing new neutral controller");
                    }
                    Console.WriteLine("Two automatic replacements, exhaustion and explicit retry retained TLS and withdrew output");
                }else{
                if(!rx.TryPrepareOutputRecovery(()=>slot.Replace(null),true))throw new Exception();
                await original.DisposeAsync();
                await replacement.StartAsync(Path.GetFullPath(host),false,ct);
                rx.InstallOutput(replacement);
                }
                await Packet(2,321,true);
                do {ack=await Tick();}while(!ack.GetProperty("ready").GetBoolean());
                if(ack.GetProperty("armed").GetBoolean()||!Status().Report.IsNeutral)throw new Exception("old authority");
                var epoch=ack.GetProperty("epoch").GetUInt32();
                if(epoch<=2)throw new Exception("epoch not advanced");
                ack=await Tick(epoch,2);
                if(!ack.GetProperty("armed").GetBoolean())throw new Exception("rearm");
                await Packet(epoch+1,2000,true);
                await Until(()=>Status().Report.Steering==2000);
                using var child=System.Diagnostics.Process.GetProcessById(rx.ChildId);
                child.Kill();
                await child.WaitForExitAsync(ct);
                await Until(()=>rx.ListeningEndpoint==null && !rx.View.Connected && (direct||slot.CanArm));
            }
        }
        await Until(()=>!rx.View.Connected&&(direct||slot.CanArm));
        Console.WriteLine("native listener enrollment/reconnect, applied movement, replacement, fresh rearm, V5 handbrake, disconnect and child crash OK");
    }
}
