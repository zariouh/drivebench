using System.Diagnostics;
using System.IO.Pipes;
using DriveBench.Core;

if (args is ["--movement-wait"]) { await MovementWaitChecks.Run(); return; }
if (args is ["--digital-spacing"]) { await DigitalSpacingChecks.Run(); return; }
if (args is ["--output-boundaries"]) { await OutputBoundaryChecks.Run(); return; }
if (args is ["--output-loop"]) { await OutputLoopChecks.Run(); return; }
if (args is ["--precise-output-loop"]) { await OutputLoopChecks.RunPrecise(); return; }
if (args is ["--movement-wait-benchmark"]) { await MovementWaitChecks.Benchmark(); return; }

if (args.Length != 1) throw new ArgumentException("Pass the built DriveBench.Host.dll path");
string name = "DriveBench-" + Guid.NewGuid().ToString("N");
var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet") { UseShellExecute = false };
start.ArgumentList.Add(Path.GetFullPath(args[0])); start.ArgumentList.Add(name); start.ArgumentList.Add("dry-run");
using var host = Process.Start(start) ?? throw new Exception("Host launch failed");
try
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    await pipe.ConnectAsync(5_000, timeout.Token);
    ulong sequence = 0; uint epoch = 1; long lastSent = 0;
    async Task Send(bool armed, PadReport report)
    {
        lastSent = Stopwatch.GetTimestamp();
        await pipe.WriteAsync(new InputFrame(++sequence, lastSent, lastSent + Stopwatch.Frequency / 10, epoch, armed, report).Encode(), timeout.Token);
    }
    async Task<HostStatus> Until(Func<HostStatus,bool> predicate)
    {
        byte[] b = new byte[HostStatus.Size];
        while (true) { await pipe.ReadExactlyAsync(b, timeout.Token); var s = HostStatus.Decode(b); if(predicate(s)) return s; }
    }
    await Send(false, default);
    await Until(s => s.Epoch == 1);
    await Send(true, new(32767, 255, 255));
    var applied = await Until(s => s.Report == new PadReport(32767, 255, 255));
    if(applied.RealDriver || applied.AppliedSequence == 0) throw new Exception("Dry-run status invalid");
    var expired = await Until(s => s.State == LeaseState.Expired);
    double elapsedMs = (expired.CompletedTicks-lastSent)*1000.0/Stopwatch.Frequency;
    if (!expired.Report.IsNeutral || elapsedMs > 160) throw new Exception($"Expiry failed: {elapsedMs:F1} ms");
    Console.WriteLine($"PASS independent host expires actual IPC input: {elapsedMs:F1} ms (160 ms integration-test tolerance)");
    await Send(true, new(0,0,255));
    await Until(s => s.State == LeaseState.Expired && s.Report.IsNeutral);
    Console.WriteLine("PASS fresh same-epoch data cannot rearm expired host");
    epoch=2; await Send(false, default); await Until(s=>s.State==LeaseState.Idle&&s.Epoch==2);
    await Send(true,new(-32767,0,128)); await Until(s=>s.Report==new PadReport(-32767,0,128));
    Console.WriteLine("PASS new neutral epoch permits deliberate recovery");
    pipe.Dispose();
    await host.WaitForExitAsync(timeout.Token);
    if(host.ExitCode!=0) throw new Exception("Host did not exit cleanly");
    Console.WriteLine("PASS pipe EOF causes clean host shutdown");
}
finally { if(!host.HasExited)host.Kill(entireProcessTree:true); }
