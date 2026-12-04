#:property PublishAot=false
#:property RestorePackagesWithLockFile=false
#:package Microsoft.Diagnostics.NETCore.Client@0.2.750501
#:package Microsoft.Diagnostics.Tracing.TraceEvent@3.2.8
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.EventPipe;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

if (args.Length is not (2 or 3) || !int.TryParse(args[0], out int pid)) return 2;
bool resumeAtStartup = args.Length == 3 && args[2] == "resume";
var client = new DiagnosticsClient(pid);
string folder = args[1];
using var session = client.StartEventPipeSession(
    [new EventPipeProvider("Microsoft-Windows-DotNETRuntime", EventLevel.Verbose, (long)(ClrTraceEventParser.Keywords.Jit | ClrTraceEventParser.Keywords.Loader |
        ClrTraceEventParser.Keywords.GC | ClrTraceEventParser.Keywords.Compilation))],
    requestRundown: true, circularBufferMB: 16);
using var source = new EventPipeEventSource(session.EventStream);
using var writer = new StreamWriter(Path.Combine(folder, "runtime-events.csv"));
writer.WriteLine("qpc_us,thread,event,tier,method,pid");
void Write(TraceEvent e, string kind, string tier = "", string method = "")
{
    // Same-machine raw QPC aligns with the Host CSV without relying on UTC.
#pragma warning disable CS0618
    long us = (long)(e.TimeStampQPC * (1_000_000d / Stopwatch.Frequency));
#pragma warning restore CS0618
    writer.WriteLine(FormattableString.Invariant($"{us},{e.ThreadID},{kind},{tier},{method},{e.ProcessID}"));
}
static bool Interesting(string type) => type.StartsWith("DriveBench.", StringComparison.Ordinal) ||
    type.Contains("WaitHandle", StringComparison.Ordinal) ||
    type.StartsWith("System.Net.Sockets.", StringComparison.Ordinal) ||
    type.StartsWith("System.Security.Cryptography.", StringComparison.Ordinal);
source.Clr.MethodJittingStarted += e =>
{
    if (Interesting(e.MethodNamespace)) Write(e, "jit-start", method: $"{e.MethodNamespace}.{e.MethodName}");
};
source.Clr.MethodLoadVerbose += e =>
{
    if (Interesting(e.MethodNamespace)) Write(e, "jit-load", e.OptimizationTier.ToString(), $"{e.MethodNamespace}.{e.MethodName}");
};
source.Clr.TieredCompilationSettings += e => Write(e, "tiered-settings", e.Flags.ToString().Replace(", ", "|"));
var rundown = new ClrRundownTraceEventParser(source);
rundown.TieredCompilationRundownSettingsDCStart += e => Write(e, "tiered-rundown", e.Flags.ToString().Replace(", ", "|"));
source.Clr.GCSuspendEEStart += e => Write(e, "suspend-start", e.Reason.ToString());
source.Clr.GCSuspendEEStop += e => Write(e, "suspend-complete");
source.Clr.GCRestartEEStop += e => Write(e, "restart-complete");
if (args.Length == 3)
{
    source.Clr.GCStart += e => Write(e, "gc-start", e.Depth.ToString(CultureInfo.InvariantCulture));
    source.Clr.GCAllocationTick += e => Write(e, "allocation-tick", e.AllocationAmount64.ToString(CultureInfo.InvariantCulture));
}
if (resumeAtStartup) client.ResumeRuntime();
File.WriteAllText(Path.Combine(folder, "runtime-ready"), "");

using var stop = new CancellationTokenSource();
Task finish = Task.Run(async () =>
{
    while (!File.Exists(Path.Combine(folder, "runtime-stop")))
        await Task.Delay(100, stop.Token);
    try { session.Stop(); } catch (ServerNotAvailableException) { }
});
try
{
    source.Process();
    File.WriteAllText(Path.Combine(folder, "runtime-coverage.txt"), $"events_lost={source.EventsLost}");
}
finally
{
    writer.Flush();
    stop.Cancel();
    try { await finish; } catch (OperationCanceledException) { }
}
Console.WriteLine($"EventPipe completed for PID {pid}");
return 0;
