#:property PublishAot=false
#:property RestorePackagesWithLockFile=false
#:package Microsoft.Diagnostics.Tracing.TraceEvent@3.2.8

using System.Diagnostics;
using System.Text.Json;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;
using Microsoft.Diagnostics.Tracing.Session;

if (!OperatingSystem.IsWindows() || args is not [var command, var folder]) return 2;
string trace = Path.Combine(folder, "gc.etl");
if (command == "capture")
{
    using var session = new TraceEventSession($"DriveBench-GC-{Environment.ProcessId}", trace)
    {
        StopOnDispose = true,
        CircularBufferMB = 512,
    };
    session.EnableKernelProvider(KernelTraceEventParser.Keywords.Process | KernelTraceEventParser.Keywords.Thread |
        KernelTraceEventParser.Keywords.ContextSwitch | KernelTraceEventParser.Keywords.Dispatcher);
    session.EnableProvider(ClrTraceEventParser.ProviderGuid, TraceEventLevel.Verbose,
        (ulong)(ClrTraceEventParser.Keywords.GC | ClrTraceEventParser.Keywords.Loader |
                ClrTraceEventParser.Keywords.Jit | ClrTraceEventParser.Keywords.NGen),
        new TraceEventProviderOptions { StacksEnabled = true });
    File.WriteAllText(Path.Combine(folder, "trace-ready"), "");
    using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(18));
    while (!File.Exists(Path.Combine(folder, "trace-stop"))) await Task.Delay(100, limit.Token);
    return 0;
}

if (command != "extract") return 2;
var roles = File.ReadLines(Path.Combine(folder, "processes.csv")).Skip(1)
    .Select(line => line.Split(',')).ToDictionary(row => int.Parse(row[1]), row => row[0]);
var threads = Directory.GetFiles(folder, "drivebench-latency-*.csv")
    .SelectMany(File.ReadLines).Where(line => line.StartsWith("worker,")).Select(line => line.Split(','))
    .ToDictionary(row => int.Parse(row[2]), row => row[1]);
using var source = new ETWTraceEventSource(trace);
using var events = File.CreateText(Path.Combine(folder, "gc-events.jsonl"));
var suspensions = new List<(long Start, long Stop)>();
var pending = new Dictionary<int, long>();
long first = long.MaxValue, last = 0;
#pragma warning disable CS0618 // All host and receiver measurements use Windows QPC.
void Write(TraceEvent e, string kind, object? extra = null)
{
    if (!roles.TryGetValue(e.ProcessID, out string? role)) return;
    var fields = e.PayloadNames.ToDictionary(name => name, name => e.PayloadByName(name)?.ToString());
    events.WriteLine(JsonSerializer.Serialize(new { tick = e.TimeStampQPC, role, pid = e.ProcessID, tid = e.ThreadID, kind, fields, extra }));
}
source.AllEvents += e => { first = Math.Min(first, e.TimeStampQPC); last = Math.Max(last, e.TimeStampQPC); };
source.Clr.GCStart += e => Write(e, "start");
source.Clr.GCStop += e => Write(e, "stop");
source.Clr.GCHeapStats += e => Write(e, "heap-stats");
source.Clr.GCGlobalHeapHistory += e => Write(e, "global-history");
source.Clr.GCPerHeapHistory += e =>
{
    if (!roles.ContainsKey(e.ProcessID)) return;
    var generations = new List<object>();
    for (int g = 0; g < e.Count; g++)
    {
        var data = e.GenData((Gens)g);
        generations.Add(new { g, data.SizeBefore, data.SizeAfter, data.ObjSpaceBefore, data.ObjSizeAfter, data.In, data.Out, data.Fragmentation });
    }
    Write(e, "per-heap-history", generations);
};
source.Clr.GCSuspendEEStart += e =>
{
    if (roles.ContainsKey(e.ProcessID)) pending[e.ProcessID] = e.TimeStampQPC;
    Write(e, "suspend-start");
};
source.Clr.GCSuspendEEStop += e => Write(e, "suspend-complete");
source.Clr.GCRestartEEStart += e => Write(e, "restart-start");
source.Clr.GCRestartEEStop += e =>
{
    if (pending.Remove(e.ProcessID, out long start)) suspensions.Add((start, e.TimeStampQPC));
    Write(e, "restart-complete");
};
source.Process();

using (var second = new ETWTraceEventSource(trace))
using (var scheduler = File.CreateText(Path.Combine(folder, "near-gc-scheduler.csv")))
{
    scheduler.WriteLine("tick,kind,tid,worker,detail");
    long halo = Stopwatch.Frequency / 20;
    bool Near(long tick) => suspensions.Any(s => tick >= s.Start - halo && tick <= s.Stop + halo);
    second.Kernel.ThreadCSwitch += e =>
    {
        if (Near(e.TimeStampQPC))
        {
            if (threads.TryGetValue(e.OldThreadID, out string? old)) scheduler.WriteLine($"{e.TimeStampQPC},out,{e.OldThreadID},{old},{e.OldThreadState}");
            if (threads.TryGetValue(e.NewThreadID, out string? next)) scheduler.WriteLine($"{e.TimeStampQPC},in,{e.NewThreadID},{next},");
        }
    };
    second.Kernel.DispatcherReadyThread += e =>
    {
        if (threads.TryGetValue(e.AwakenedThreadID, out string? worker) && Near(e.TimeStampQPC))
            scheduler.WriteLine($"{e.TimeStampQPC},ready,{e.AwakenedThreadID},{worker},");
    };
    second.Process();
}
File.WriteAllText(Path.Combine(folder, "coverage.json"), JsonSerializer.Serialize(new { first, last, lost = source.EventsLost, frequency = Stopwatch.Frequency }));

using var log = TraceLog.OpenOrConvert(trace);
using var indexed = log.Events.GetSource();
indexed.Clr.GCAllocationTick += e =>
{
    if (!roles.ContainsKey(e.ProcessID)) return;
    var frames = new List<string>();
    for (var call = e.CallStack(); call != null && frames.Count < 20; call = call.Caller)
    {
        string name = call.CodeAddress.FullMethodName;
        if (!string.IsNullOrEmpty(name)) frames.Add(name);
    }
    events.WriteLine(JsonSerializer.Serialize(new { tick = e.TimeStampQPC, role = roles[e.ProcessID], kind = "allocation-tick", e.TypeName, e.AllocationAmount64, frames }));
};
indexed.Process();
#pragma warning restore CS0618
return source.EventsLost == 0 ? 0 : 1;
