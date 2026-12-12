using System.Diagnostics;
using System.Globalization;
using System.Net;
using DriveBench.Core;
using DriveBench.Transport;

if (args is ["--slot-probe"])
{
    await using var owner = new HostConnection();
    var probe = new OutputSlot();
    probe.Replace(owner);
    for (int i = 0; i < 32; i++) { _ = probe.Ready; _ = probe.CanArm; }
    long before = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < 32; i++) { _ = probe.Ready; _ = probe.CanArm; }
    long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
    Console.WriteLine($"slot_queries=64 thread_allocated_B={bytes}");
    return;
}
if (args.Length != 3) throw new ArgumentException("Expected Host path, evidence path and private marker path.");
long entry = Stopwatch.GetTimestamp();
string host = Path.GetFullPath(args[0]);
string output = Path.GetFullPath(args[1]);
string markers = Path.GetFullPath(args[2]);
Directory.CreateDirectory(output);
Directory.CreateDirectory(markers);
Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable,
    Environment.GetEnvironmentVariable("DRIVEBENCH_REPLAY_COMPACT") == "off" ? null : output);
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(7));
await using var bridge = new HostConnection();
var slot = new OutputSlot();
await using var receiver = new RemoteReceiver(slot);
bridge.Interrupted += reason => receiver.OutputHostInterrupted(bridge, reason, bridge.WatchdogTiming ?? bridge.Identity);
bridge.SourceLeaseExpired += expiry => receiver.OutputSourceExpired(expiry, bridge);
long hostStartRequest = Stopwatch.GetTimestamp();
long[] milestones = new long[3];
void Startup(HostStartupPoint point) => milestones[(int)point] = Stopwatch.GetTimestamp();
if (host.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
    await bridge.StartAsync(Environment.ProcessPath!, false, deadline.Token, host, Startup);
else
    await bridge.StartAsync(host, false, deadline.Token, startupObserver: Startup);
receiver.InstallOutput(bridge);
await bridge.WaitForStartupNeutralAsync(() => receiver.View.Armed, deadline.Token);
long neutral = Stopwatch.GetTimestamp();
receiver.Start(IPAddress.Loopback, 0, 0);
var invitation = receiver.OpenPairing(IPAddress.Parse("10.0.2.2")) ?? throw new IOException("No test invitation.");
File.WriteAllText(Path.Combine(markers, "invite.tmp"), invitation.Text);
File.Move(Path.Combine(markers, "invite.tmp"), Path.Combine(markers, "invite"));

using var receiverProcess = Process.GetCurrentProcess();
using var hostProcess = Process.GetProcessById(bridge.ProcessId ?? throw new IOException("No Host process."));
if (Environment.GetEnvironmentVariable("DRIVEBENCH_HOST_POLICY_CAPTURE") == "1")
    File.WriteAllLines(Path.Combine(output, "processes.csv"),
        ["role,pid", $"receiver,{receiverProcess.Id}", $"host,{hostProcess.Id}"]);
static Dictionary<int, double> CpuByThread(Process process)
{
    var result = new Dictionary<int, double>();
    if (!OperatingSystem.IsWindows()) return result;
    foreach (ProcessThread thread in process.Threads)
    {
        using (thread)
        {
            try { result.Add(thread.Id, thread.TotalProcessorTime.TotalMilliseconds); }
            catch (System.ComponentModel.Win32Exception) { /* Thread retired during the snapshot. */ }
        }
    }
    return result;
}
async Task Marker(string name)
{
    string file = Path.Combine(markers, name);
    while (!File.Exists(file)) await Task.Delay(30, deadline.Token);
}
await Marker("start");
receiverProcess.Refresh(); hostProcess.Refresh();
var receiverStart = receiverProcess.TotalProcessorTime;
var hostStart = hostProcess.TotalProcessorTime;
var receiverThreads = CpuByThread(receiverProcess);
var hostThreads = CpuByThread(hostProcess);
long alloc = GC.GetTotalAllocatedBytes(false), t0 = MonoClock.Us;
long qpcStart = Stopwatch.GetTimestamp();
var gcs = Enumerable.Range(0, 3).Select(GC.CollectionCount).ToArray();
await Marker("stop");
long qpcStop = Stopwatch.GetTimestamp();
File.WriteAllText(Path.Combine(output, "startup.csv"),
    "frequency,entry,host_start_request,host_created,ipc_connected,controller_reported,owner_neutral" + Environment.NewLine +
    FormattableString.Invariant($"{Stopwatch.Frequency},{entry},{hostStartRequest},{milestones[0]},{milestones[1]},{milestones[2]},{neutral}"));
File.WriteAllText(Path.Combine(output, "window.txt"), FormattableString.Invariant($"{Stopwatch.Frequency},{qpcStart},{qpcStop}"));
receiverProcess.Refresh(); hostProcess.Refresh();
var view = receiver.View;
var threads = new List<string> { "process,tid,cpu_ms" };
foreach (var (process, name, start) in new[] { (receiverProcess, "receiver", receiverThreads), (hostProcess, "host", hostThreads) })
    foreach (var (tid, cpu) in CpuByThread(process))
        if (start.TryGetValue(tid, out double previous))
            threads.Add(FormattableString.Invariant($"{name},{tid},{cpu - previous:F3}"));
File.WriteAllLines(Path.Combine(output, "thread-cpu.csv"), threads);
File.WriteAllText(Path.Combine(output, "server.txt"), string.Create(CultureInfo.InvariantCulture,
    $"measurement_us={MonoClock.Us-t0} receiver_cpu_ms={(receiverProcess.TotalProcessorTime-receiverStart).TotalMilliseconds:F2} host_cpu_ms={(hostProcess.TotalProcessorTime-hostStart).TotalMilliseconds:F2} receiver_allocated_B={GC.GetTotalAllocatedBytes(false)-alloc} receiver_gc={string.Join('/',Enumerable.Range(0,3).Select(i=>GC.CollectionCount(i)-gcs[i]))} host_working_set_B={hostProcess.WorkingSet64} host_peak_working_set_B={hostProcess.PeakWorkingSet64} connected={view.Connected} armed={view.Armed} accepted_seq={view.AcceptedSequence} applied_seq={view.AppliedSequence}"));
File.WriteAllText(Path.Combine(output, "ingress.txt"), receiver.ReceiveTimingReport);
if (!view.Connected || view.AcceptedSequence == 0 || view.AppliedSequence == 0)
    throw new IOException("Replay did not reach end-to-end authenticated output.");
await receiver.CloseFromPcAsync();
receiver.SaveCompactTiming();
