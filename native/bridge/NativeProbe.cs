using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;

namespace DriveBench.Transport;

// Test-host startup only. Operate on a disposable installation, never the
// user's registry. No external listener, UI changes, or hardware attachment.
public sealed partial class TrustedDeviceStore
{
    public static Task ProbeNativeAsync(string executable, string host, CancellationToken cancellation) =>
        ProbeNativeAsync(executable,host,cancellation,OpenUserStore);

    internal static async Task ProbeNativeAsync(string executable, string host, CancellationToken cancellation, Func<string,TrustedDeviceStore> create, bool rustHost=false)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        lifetime.CancelAfter(TimeSpan.FromSeconds(10));
        var token = lifetime.Token;
        string dir = Directory.CreateTempSubdirectory("DriveBench-native-").FullName;
        try
        {
            using var store = create(dir);
            using var lease = store.AcquireNativeLease();
            var start = new ProcessStartInfo(Path.GetFullPath(executable))
            {
                ArgumentList = { Path.GetFullPath(host) },
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
            };
            if (rustHost) start.ArgumentList.Add("--rust-dry");
            using var child = Process.Start(start) ?? throw new IOException("Native process unavailable");
            var ready = new TaskCompletionSource<(int Port,string Invitation,byte[] Leaf)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var service = Task.Run(() =>
            {
                try { ServeNative(lease,child.StandardOutput.BaseStream,child.StandardInput.BaseStream,
                    (port,invitation,leaf) => ready.TrySetResult((port,invitation,leaf))); }
                finally { ready.TrySetException(new EndOfStreamException()); }
            });
            try
            {
                var info = await ready.Task.WaitAsync(token).ConfigureAwait(false);
                using (var client = new TcpClient())
                {
                    await client.ConnectAsync(IPAddress.Loopback,info.Port,token).ConfigureAwait(false);
                    using var tls = new SslStream(client.GetStream(),false,
                        (_,cert,_,_) => cert!=null && cert.GetRawCertData().AsSpan().SequenceEqual(info.Leaf));
                    await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {TargetHost="localhost"},token).ConfigureAwait(false);
                    await ControlFraming.WriteAsync(tls,new {v=1,auth=2,automaticControls=1,gameButton=2,digitalButtons=1,recovery=4,
                        link="wifi",resume=false,token=info.Invitation,enrollDevice=Wire.Token(),enrollCredential=Wire.Token()},token).ConfigureAwait(false);
                    var welcome = await ControlFraming.ReadAsync(tls,token).ConfigureAwait(false);
                    if(welcome.GetProperty("type").GetString()!="welcome") throw new InvalidDataException();
                    var tick = await ControlFraming.ReadAsync(tls,token).ConfigureAwait(false);
                    long now=tick.GetProperty("pc1").GetInt64();
                    await ControlFraming.WriteAsync(tls,new {phone2=now,phone3=now,request=0,command="none"},token).ConfigureAwait(false);
                    var ack=await ControlFraming.ReadAsync(tls,token).ConfigureAwait(false);
                    if (!ack.GetProperty("ready").GetBoolean() || ack.GetProperty("real").GetBoolean() ||
                        ack.GetProperty("armed").GetBoolean()) throw new InvalidDataException();
                }
                await child.WaitForExitAsync(token).ConfigureAwait(false);
                if(child.ExitCode!=0) throw new IOException("Native dry-run failed");
            }
            finally
            {
                if (!child.HasExited) child.Kill(entireProcessTree:true);
                await child.WaitForExitAsync().ConfigureAwait(false);
                await service.ConfigureAwait(false);
            }
        }
        finally {Directory.Delete(dir, true);}
    }
}
