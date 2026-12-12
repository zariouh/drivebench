#:property PublishAot=false
#:property RestorePackagesWithLockFile=false
#:package Microsoft.Diagnostics.Tracing.TraceEvent@3.2.8
using System.Diagnostics;
using System.Globalization;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

if (!OperatingSystem.IsWindows() || args is not [var mode, var folder]) return 2;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Directory.CreateDirectory(folder);
string trace = Path.Combine(folder, "resources.etl");
bool includeStacks = Environment.GetEnvironmentVariable("DRIVEBENCH_PHASE11_STACKS") == "1";
if (mode == "capture")
{
    using var session = new TraceEventSession($"DriveBench-Resources-{Environment.ProcessId}", trace)
    {
        StopOnDispose = true,
        CircularBufferMB = 256
    };
    session.EnableKernelProvider(KernelTraceEventParser.Keywords.Process | KernelTraceEventParser.Keywords.Thread |
        KernelTraceEventParser.Keywords.ContextSwitch | KernelTraceEventParser.Keywords.Dispatcher);
    var keywords = ClrTraceEventParser.Keywords.GC | ClrTraceEventParser.Keywords.Contention;
    if (includeStacks) keywords |= ClrTraceEventParser.Keywords.Loader | ClrTraceEventParser.Keywords.Jit | ClrTraceEventParser.Keywords.NGen;
    session.EnableProvider(ClrTraceEventParser.ProviderGuid, TraceEventLevel.Verbose, (ulong)keywords,
        new TraceEventProviderOptions { StacksEnabled = includeStacks });
    File.WriteAllText(Path.Combine(folder, "trace-ready"), "");
    using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(12));
    while (!File.Exists(Path.Combine(folder, "trace-stop")))
        await Task.Delay(100, deadline.Token);
    return 0;
}
if (mode != "summarize") return 2;

var phases = File.ReadLines(Path.Combine(folder, "windows.csv")).Skip(1).Select(line =>
{
    string[] fields = line.Split(',');
    return new Phase(fields[0], long.Parse(fields[1]), long.Parse(fields[2]), int.Parse(fields[3]), int.Parse(fields[4]));
}).ToArray();
if (phases.Length == 0) throw new InvalidDataException("No measurement windows.");
var samples = new Dictionary<(string Phase, string Role, string Type), Sample>();
var scheduler = new Dictionary<(string Phase, string Role, int Tid), Scheduling>();
var pauses = new Dictionary<int, long>();
using var source = new ETWTraceEventSource(trace);
string? Role(Phase phase, int pid) => pid <= 0 ? null : pid == phase.Receiver ? "receiver" : pid == phase.Host ? "host" : null;
IEnumerable<(Phase Phase, string Role)> At(long tick, int pid) =>
    from phase in phases
    let role = Role(phase, pid)
    where role != null && tick >= phase.Start && tick < phase.End
    select (phase, role);
Sample Metric(string phase, string role, string key)
{
    if (!samples.TryGetValue((phase, role, key), out var result)) samples.Add((phase, role, key), result = new());
    return result;
}
Scheduling Schedule(string phase, string role, int tid)
{
    if (!scheduler.TryGetValue((phase, role, tid), out var result)) scheduler.Add((phase, role, tid), result = new());
    return result;
}
#pragma warning disable CS0618 // Raw QPC aligns with the PowerShell phase markers.
long firstTick = long.MaxValue, lastTick = 0;
source.AllEvents += e =>
{
    firstTick = Math.Min(firstTick, e.TimeStampQPC);
    lastTick = Math.Max(lastTick, e.TimeStampQPC);
};
source.Clr.GCAllocationTick += e =>
{
    foreach (var (phase, role) in At(e.TimeStampQPC, e.ProcessID))
        Metric(phase.Name, role, "allocation-tick:" + e.TypeName).Add(e.AllocationAmount64);
};
source.Clr.GCStart += e =>
{
    foreach (var (phase, role) in At(e.TimeStampQPC, e.ProcessID))
        Metric(phase.Name, role, "gc-gen" + e.Depth).Add(0);
};
source.Clr.GCSuspendEEStart += e => pauses[e.ProcessID] = e.TimeStampQPC;
source.Clr.GCRestartEEStop += e =>
{
    if (!pauses.Remove(e.ProcessID, out long start)) return;
    foreach (var (phase, role) in At(e.TimeStampQPC, e.ProcessID))
        Metric(phase.Name, role, "gc-suspension-us").Add((e.TimeStampQPC - start) * 1_000_000 / Stopwatch.Frequency);
};
source.Clr.ContentionStop += e =>
{
    foreach (var (phase, role) in At(e.TimeStampQPC, e.ProcessID))
        Metric(phase.Name, role, "clr-contention-ns").Add((long)e.DurationNs);
};
var running = new Dictionary<int, (long Tick, int Tid, int Pid)>();
source.Kernel.ThreadCSwitch += e =>
{
    if (running.TryGetValue(e.ProcessorNumber, out var last) && last.Tid == e.OldThreadID)
        foreach (var phase in phases)
            if (Role(phase, last.Pid) is { } role)
            {
                long ticks = Math.Min(phase.End, e.TimeStampQPC) - Math.Max(phase.Start, last.Tick);
                if (ticks > 0) Schedule(phase.Name, role, last.Tid).Running += ticks;
            }
    running[e.ProcessorNumber] = (e.TimeStampQPC, e.NewThreadID, e.NewProcessID);
    foreach (var (phase, role) in At(e.TimeStampQPC, e.NewProcessID))
        Schedule(phase.Name, role, e.NewThreadID).Switches++;
};
source.Kernel.DispatcherReadyThread += e =>
{
    foreach (var (phase, role) in At(e.TimeStampQPC, e.AwakenedProcessID))
        Schedule(phase.Name, role, e.AwakenedThreadID).Ready++;
};
#pragma warning restore CS0618
source.Process();

using (var output = File.CreateText(Path.Combine(folder, "clr.csv")))
{
    output.WriteLine("phase,role,metric,count,total");
    foreach (var (key, sample) in samples.OrderBy(pair => pair.Key))
        output.WriteLine($"{key.Phase},{key.Role},\"{key.Type.Replace("\"", "\"\"")}\",{sample.Count},{sample.Total}");
}
using (var output = File.CreateText(Path.Combine(folder, "scheduler-summary.csv")))
{
    output.WriteLine("phase,role,tid,running_us,dispatches,ready_events");
    foreach (var (key, summary) in scheduler.OrderBy(pair => pair.Key))
        output.WriteLine($"{key.Phase},{key.Role},{key.Tid},{summary.Running * 1_000_000 / Stopwatch.Frequency},{summary.Switches},{summary.Ready}");
}
File.WriteAllText(Path.Combine(folder, "coverage.txt"), $"trace_first_qpc={firstTick} trace_end_qpc={lastTick} emitted_event_loss={source.EventsLost} frequency={Stopwatch.Frequency}");
if (includeStacks)
{
    using var indexed = TraceLog.OpenOrConvert(trace);
    using var output = File.CreateText(Path.Combine(folder, "allocation-stacks.csv"));
    output.WriteLine("phase,role,type,sampled_interval_bytes,known_frames,stack");
    using var indexedEvents = indexed.Events.GetSource();
    indexedEvents.Clr.GCAllocationTick += allocation =>
    {
#pragma warning disable CS0618
        var windows = At(allocation.TimeStampQPC, allocation.ProcessID).ToArray();
#pragma warning restore CS0618
        if (windows.Length == 0) return;
        var frames = new List<string>();
        for (var frame = allocation.CallStack(); frame != null && frames.Count < 32; frame = frame.Caller)
            if (!string.IsNullOrEmpty(frame.CodeAddress.FullMethodName))
                frames.Add(frame.CodeAddress.FullMethodName);
        static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        foreach (var (phase, role) in windows)
            output.WriteLine($"{phase.Name},{role},{Quote(allocation.TypeName)},{allocation.AllocationAmount64},{frames.Count},{Quote(string.Join(" ← ", frames))}");
    };
    indexedEvents.Process();
}
return source.EventsLost == 0 && phases.All(phase => firstTick <= phase.Start && phase.End <= lastTick) ? 0 : 1;

record Phase(string Name, long Start, long End, int Receiver, int Host);
sealed class Sample
{
    public int Count { get; private set; }
    public long Total { get; private set; }
    public void Add(long amount) { Count++; Total += amount; }
}
sealed class Scheduling
{
    public long Running, Switches, Ready;
}
