#:property PublishAot=false
#:property RestorePackagesWithLockFile=false
#:package Microsoft.Diagnostics.Tracing.TraceEvent@3.2.8
using System.Diagnostics;
using System.Globalization;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

if (args is not [var mode, var directory]) return 2;
string trace = Path.Combine(directory, "scheduler.etl");
if (!OperatingSystem.IsWindows()) return 2;

if (mode == "capture")
{
    using var session = new TraceEventSession($"DriveBench-IPC-{Environment.ProcessId}", trace)
    {
        StopOnDispose = true, CircularBufferMB = Environment.GetEnvironmentVariable("DRIVEBENCH_TRACE_LONG") == "1" ? 512 : 128
    };
    session.EnableKernelProvider(KernelTraceEventParser.Keywords.Process | KernelTraceEventParser.Keywords.Thread |
        KernelTraceEventParser.Keywords.ContextSwitch | KernelTraceEventParser.Keywords.Dispatcher |
        KernelTraceEventParser.Keywords.DeferedProcedureCalls | KernelTraceEventParser.Keywords.Interrupt);
    bool jit = Environment.GetEnvironmentVariable("DRIVEBENCH_TRACE_JIT") == "1";
    session.EnableProvider(ClrTraceEventParser.ProviderGuid,
        jit ? TraceEventLevel.Verbose : TraceEventLevel.Informational,
        (ulong)(ClrTraceEventParser.Keywords.GC | (jit ? ClrTraceEventParser.Keywords.Jit |
            ClrTraceEventParser.Keywords.Loader | ClrTraceEventParser.Keywords.Compilation : 0)));
    File.WriteAllText(Path.Combine(directory, "etw-ready"), "");
    int captureSeconds = int.TryParse(Environment.GetEnvironmentVariable("DRIVEBENCH_TRACE_CAPTURE_SECONDS"), out int requested)
        ? Math.Clamp(requested, 10, 375) : 95;
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(captureSeconds));
    while (!File.Exists(Path.Combine(directory, "etw-stop")))
        await Task.Delay(100, stop.Token);
    return 0;
}

if (mode != "extract") return 2;
HashSet<int> threads = [];
HashSet<int> pids = [];
foreach (string path in Directory.GetFiles(directory, "drivebench-latency-*.csv"))
    foreach (string line in File.ReadLines(path))
    {
        string[] columns = line.Split(',');
        if (columns[0] == "worker") threads.Add(int.Parse(columns[2], CultureInfo.InvariantCulture));
        if (columns[0] == "process") pids.Add(int.Parse(columns[1], CultureInfo.InvariantCulture));
    }
string identities = Path.Combine(directory, "processes.csv");
bool policy = File.Exists(identities);
Dictionary<int, string> processes = [];
Dictionary<int, string> roles = [];
if (policy)
{
    foreach (string line in File.ReadLines(identities).Skip(1))
    {
        var fields = line.Split(',');
        int pid = int.Parse(fields[1], CultureInfo.InvariantCulture);
        processes[pid] = fields[0];
        pids.Add(pid);
    }
    using var discovery = new ETWTraceEventSource(trace);
    discovery.Clr.MethodJittingStarted += e =>
    {
        if (!processes.TryGetValue(e.ProcessID, out var process)) return;
        var role = (process, e.MethodNamespace, e.MethodName) switch
        {
            ("host", "DriveBench.Host.HostFrameReader", "ReadDedicated") => "ipc-reader",
            ("host", "DriveBench.Host.OutputLoop", "Run") => "controller-output",
            _ => null
        };
        if (role == null) return;
        threads.Add(e.ThreadID);
        roles[e.ThreadID] = role;
    };
    discovery.Process();
    foreach (string path in Directory.GetFiles(directory, "ipc-write-*.csv"))
    {
        var header = File.ReadLines(path).First().Split(',');
        int tid = int.Parse(header[3], CultureInfo.InvariantCulture);
        threads.Add(tid);
        roles[tid] = "ipc-writer";
    }
    File.WriteAllLines(Path.Combine(directory, "critical-workers.csv"),
        new[] { "tid,role" }.Concat(roles.Select(pair => $"{pair.Key},{pair.Value}")));
}
if (threads.Count == 0 || pids.Count < 2) throw new InvalidDataException("Missing Receiver/Host worker identities.");

using var source = new ETWTraceEventSource(trace);
using var output = new StreamWriter(Path.Combine(directory, "scheduler.csv"));
output.WriteLine("tick,kind,tid,pid,cpu,detail");
long limit = 3_000_000, seen = 0;
void Record(TraceEvent e, string kind, int tid = 0, int pid = 0, int detail = 0)
{
    if (seen++ == limit) Console.Error.WriteLine("Scheduler CSV row cap reached");
    if (seen > limit) return;
#pragma warning disable CS0618 // Use raw QPC; its domain matches both application processes.
    output.WriteLine(FormattableString.Invariant($"{e.TimeStampQPC},{kind},{tid},{pid},{e.ProcessorNumber},{detail}"));
#pragma warning restore CS0618
}
source.Kernel.ThreadCSwitch += e =>
{
    if (threads.Contains(e.OldThreadID)) Record(e, "out", e.OldThreadID, e.OldProcessID, (int)e.OldThreadState);
    if (threads.Contains(e.NewThreadID)) Record(e, "in", e.NewThreadID, e.NewProcessID);
};
source.Kernel.DispatcherReadyThread += e =>
{
    if (threads.Contains(e.AwakenedThreadID)) Record(e, "ready", e.AwakenedThreadID, e.AwakenedProcessID);
};
source.Kernel.PerfInfoDPC += e => { if (e.ElapsedTimeMSec >= 0.1) Record(e, "dpc", detail: (int)(e.ElapsedTimeMSec * 1_000)); };
source.Kernel.PerfInfoISR += e => { if (e.ElapsedTimeMSec >= 0.1) Record(e, "isr", detail: (int)(e.ElapsedTimeMSec * 1_000)); };
source.Clr.GCSuspendEEStart += e => { if (pids.Contains(e.ProcessID)) Record(e, "gc-suspend-start", e.ThreadID, e.ProcessID); };
source.Clr.GCRestartEEStop += e => { if (pids.Contains(e.ProcessID)) Record(e, "gc-restart-stop", e.ThreadID, e.ProcessID); };
if (policy)
    source.Clr.GCAllocationTick += e =>
    {
        if (pids.Contains(e.ProcessID))
            Record(e, "gc-allocation-tick", e.ThreadID, e.ProcessID, (int)Math.Min(e.AllocationAmount64, int.MaxValue));
    };
source.Clr.GCStart += e => { if (pids.Contains(e.ProcessID)) Record(e, "gc-start", e.ThreadID, e.ProcessID, e.Depth); };
if (Environment.GetEnvironmentVariable("DRIVEBENCH_TRACE_JIT") == "1")
{
    using var jit = new StreamWriter(Path.Combine(directory, "worker-jit.csv"));
    jit.WriteLine("tick,tid,pid,event,method,method_id,tier");
    const int jitLimit = 100_000;
    int jitSeen = 0;
    void Jit(TraceEvent e, string kind, string name, long methodId, string tier = "")
    {
        if (!pids.Contains(e.ProcessID) || jitSeen++ >= jitLimit) return;
#pragma warning disable CS0618
        jit.WriteLine(FormattableString.Invariant($"{e.TimeStampQPC},{e.ThreadID},{e.ProcessID},{kind},{name.Replace(',', '|')},{methodId},{tier}"));
#pragma warning restore CS0618
    }
    source.Clr.MethodJittingStarted += e => Jit(e, "start", $"{e.MethodNamespace}.{e.MethodName}", e.MethodID);
    source.Clr.MethodLoadVerbose += e => Jit(e, "load", $"{e.MethodNamespace}.{e.MethodName}", e.MethodID, e.OptimizationTier.ToString());
    source.Clr.TieredCompilationSettings += e => Jit(e, "settings", "", 0, e.Flags.ToString().Replace(',', '+'));
    if (policy)
    {
        source.Clr.TieredCompilationBackgroundJitStart += e => Jit(e, "background-start", "", 0);
        source.Clr.TieredCompilationBackgroundJitStop += e => Jit(e, "background-stop", "", 0);
    }
    source.Process();
    File.WriteAllText(Path.Combine(directory, "jit-coverage.txt"),
        FormattableString.Invariant($"retained={Math.Min(jitSeen, jitLimit)} omitted={Math.Max(0, jitSeen - jitLimit)}"));
}
else source.Process();
File.WriteAllText(Path.Combine(directory, "scheduler-coverage.txt"),
    FormattableString.Invariant($"qpc_frequency={Stopwatch.Frequency} events_lost={source.EventsLost} emitted={Math.Min(limit, seen)} omitted={Math.Max(0, seen - limit)}"));
return 0;
