#if NATIVE_EXPERIMENT
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using DriveBench.Transport;

internal static class MinimizedRecording
{
    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    // Invoked only inside the disposable, GitHub-hosted native smoke test.
    internal static async Task Check(Window window, NativeReceiver rx, TrustedDeviceStore store)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        if (!rx.Recording) throw new Exception("Capture did not start before pairing");
        var hwnd = new WindowInteropHelper(window).Handle;
        async Task SetMinimized(bool minimized)
        {
            await window.Dispatcher.InvokeAsync(() => {
                if (minimized) SystemCommands.MinimizeWindow(window);
                else SystemCommands.RestoreWindow(window);
            }, System.Windows.Threading.DispatcherPriority.Normal, ct);
            while (IsIconic(hwnd) != minimized) await Task.Delay(10, ct);
        }

        string invite = rx.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
        using var anchor = (X509Certificate2)typeof(TrustedDeviceStore).GetMethod("LoadCertificate",
            BindingFlags.NonPublic | BindingFlags.Instance, Type.EmptyTypes)!.Invoke(store, null)!;
        using var clientKey = anchor.GetECDsaPublicKey();
        string id = Wire.Token(), secret = Wire.Token();
        // Keep phone traffic independent of WPF dispatch, including during minimize/restore.
        await Task.Run(async () => {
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
            await Send(new { v=1, auth=2, link="wifi", name="Phone", automaticControls=1,
                gameButton=2, digitalButtons=1, recovery=4, resume=false, token=invite,
                device=id, enrollDevice=id, enrollCredential=secret });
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
            async Task<JsonElement> Tick(uint epoch=0,int request=0){
                await Read();
                long phone2=MonoClock.Us;
                if(epoch!=0){
                    await Packet(epoch,0,false);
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
            using var sending = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var movement = Task.Run(async () => {
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(2));
                short steering = 1;
                while (await timer.WaitForNextTickAsync(sending.Token))
                    await Packet(2, steering++, true);
            });
            try {
                for (int cycle = 1; cycle <= 3; cycle++) {
                    await SetMinimized(true);
                    ulong before = rx.View.AppliedSequence;
                    for (int i = 0; i < 8; i++) {
                        ack = await Tick();
                        if (!IsIconic(hwnd) || !rx.View.Connected || !rx.Recording ||
                            !ack.GetProperty("armed").GetBoolean())
                            throw new Exception($"Cycle {cycle}: window, connection, capture or arming interrupted");
                    }
                    ulong after = rx.View.AppliedSequence;
                    if (after <= before) throw new Exception("Output stalled while minimized");
                    await SetMinimized(false);
                    await Tick();
                    if (!rx.Recording || !rx.View.Connected) throw new Exception("Interrupted on restore");
                    Console.WriteLine($"PASS minimize {cycle}: IsIconic, connected, recording, output {before} -> {after}, restored");
                }
            } finally {
                sending.Cancel();
                try { await movement; } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            }
            rx.DisconnectPhone();
            do { ack = await Tick(); } while (!ack.GetProperty("terminal").GetBoolean());
            while (rx.Recording || rx.View.Connected || rx.RecordingStatus.StartsWith("Saving"))
                await Task.Delay(20, ct);
            using var zip = ZipFile.OpenRead(Directory.GetFiles(NativeReceiver.RecordingsFolder, "*-DB11.zip").Single());
            foreach (string role in new[] { "receiver", "host" })
                if (zip.Entries.Single(e => e.Name.Contains("-" + role + "-")).Length == 0)
                    throw new Exception("Empty " + role + " capture");
            Console.WriteLine("PASS DB11 export after intentional disconnect");
        }, ct);
    }
}
#endif
