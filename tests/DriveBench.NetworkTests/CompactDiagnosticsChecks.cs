using System.Diagnostics;
using System.Globalization;
using System.Net;
using DriveBench.Core;
using DriveBench.Transport;

internal static class CompactDiagnosticsChecks
{
    private static void Check(bool passed, string label)
    {
        if (!passed) throw new InvalidOperationException("FAIL " + label);
        Console.WriteLine("PASS " + label);
    }

    private static LatencyTrace.Sample Input(ulong sequence, long at, long wait, bool rejected = true) =>
        new(LatencyTrace.Stage.Receiver, 1, sequence, null, at, at + wait, at + wait,
            at + wait + 30, at + wait + 35, Flags: 4 | (rejected ? 12 << 8 : 1));

    public static async Task Run()
    {
        Check(LatencyTrace.MinimalBuild && !FlightRecording.Enabled && !FlightRecording.HostEnabled, "compact build switches");
        int called = 0;
        FlightRecording.Record(FlightKind.CONTROL, ++called, incident: true);
        Check(called == 0, "disabled recorder omits argument construction");
        string directory = Path.Combine(Path.GetTempPath(), "DriveBench-compact-" + Guid.NewGuid());
        var trace = new LatencyTrace("check", directory, minimal: true);
        for (ulong i = 1; i <= 200; i++) trace.Add(Input(i, (long)i * 50_000, 30_000));
        trace.Add(Input(200, 10_000_100, 0));
        trace.Add(Input(202, 10_000_200, 0));
        trace.Add(Input(201, 10_000_300, 0));
        trace.Add(new(LatencyTrace.Stage.HostCompleted, 0, 4, "test-pipe", 37_000, 37_100, 37_150, Flags: 1));
        trace.Add(new(LatencyTrace.Stage.HostCompleted, 0, 4, "test-pipe", 57_000, 57_100, 57_150, Flags: 1));
        trace.Add(new(LatencyTrace.Stage.HostCompleted, 0, 6, "test-pipe", 110_000, 110_100, 110_150, 109_950, 5, Flags: 1));
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (ulong i = 0; i < 2000; i++)
            trace.Add(new(LatencyTrace.Stage.FeedbackCoalesced, 1, i, null, 0));
        long delta = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Check(delta == 0, "coalescing count allocates no managed bytes");
        Check(!trace.PeriodicWriterActive && !Directory.Exists(directory), "compact trace starts without a timer or active file");
        try
        {
            trace.SaveCompact("USB test");
            var csv = File.ReadAllLines(Directory.GetFiles(directory).Single());
            Check(csv.Any(l => l.StartsWith("coverage,Receiver,203,203,203,75,0,1,1,1,", StringComparison.Ordinal)),
                "coverage, ring overwrite and sequence classes");
            Check(csv.Contains("category,ReceiverArmed,12,203"), "armed packet-age counts");
            Check(csv.Any(l => l.StartsWith("coverage,FeedbackCoalesced,2000,0,0,", StringComparison.Ordinal)),
                "routine coalescing increments only a counter");
            Check(csv.Count(l => l.StartsWith("outlier,Receiver,", StringComparison.Ordinal)) == 128, "bounded exception tail");
            Check(csv.Contains("outlier,HostCompleted,0,6,test-pipe,110000,110100,110150,109950,5,53000,73000,1"),
                "completed repeats and new updates are separated");
            trace.SaveCompact();
            Check(Directory.GetFiles(directory).Length == 1, "explicit export is idempotent");

            string realDirectory = Path.Combine(directory, "session");
            Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable, realDirectory);
            await using var host = await LoopbackOutputHost.Connect("DriveBench-compact-test");
            await using var receiver = new RemoteReceiver(host.Bridge);
            receiver.Start(IPAddress.Loopback, 0, 0);
            string token = receiver.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
            await using (var phone = await TestPhone.Connect(receiver, token, false, automatic: true))
            {
                phone.AutoActivate = true;
                await phone.Wait(() => receiver.View.Armed && phone.Armed, "automatic trace session activation");
                phone.Throttle = ushort.MaxValue;
                await phone.Wait(() => host.Report.Throttle == 255, "drive through traced real Receiver bridge");
                Check(!Directory.Exists(realDirectory), "live authenticated movement produces no compact file writes");
            }
            await receiver.CloseFromPcAsync();
            receiver.SaveCompactTiming();
            var session = File.ReadAllLines(Directory.GetFiles(realDirectory).Single());
            Check(session.Any(l => l.StartsWith("coverage,Receiver,", StringComparison.Ordinal)) &&
                session.Any(l => l.StartsWith("metric,Bridge,0,", StringComparison.Ordinal)) &&
                session.Any(l => l.StartsWith("coverage,FeedbackSent,", StringComparison.Ordinal)),
                "real Receiver exports ingress, bridge and feedback on shutdown");
        }
        finally
        {
            Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable, null);
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    public static async Task Measure(bool minimal)
    {
        string root = Path.Combine(Path.GetTempPath(), "DriveBench-diagnostic-cost-" + Guid.NewGuid());
        var watch = Stopwatch.StartNew();
        using var process = Process.GetCurrentProcess();
        long startAllocation = GC.GetTotalAllocatedBytes(true);
        var cpu = process.TotalProcessorTime;
        int gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2);
        var receiver = new LatencyTrace("receiver", root, minimal);
        var host = new LatencyTrace("host", root, minimal);
        FlightRecorder? recorder = minimal ? null : new("receiver", "synthetic", 32768);
        var journal = recorder == null ? null : new FlightJournal(recorder, root, () => null);
        using var timer = new PeriodicTimer(TimeSpan.FromTicks(166_667));
        for (ulong seq = 1; seq <= 1980; seq++)
        {
            await timer.WaitForNextTickAsync();
            long at = LatencyTrace.NowUs;
            receiver.Add(Input(seq, at, 100, rejected: false));
            receiver.Add(new(LatencyTrace.Stage.Bridge, 1, seq, "bench", (long)seq, at + 200, at + 300, at + 135));
            host.Add(new(LatencyTrace.Stage.HostRead, 0, seq, "bench", at + 400, at + 190));
            host.Add(new(minimal ? LatencyTrace.Stage.HostCompleted : LatencyTrace.Stage.HostSubmit,
                0, seq, "bench", at + 500, at + 700, at + 750, Flags: 1));
            if (recorder != null)
            {
                for (int i = 0; i < 4; i++)
                    recorder.Add(FlightKind.INPUT_ADMISSION, at, 1, input: seq);
                if (seq % 80 == 0) recorder.Add(FlightKind.FEEDBACK_COALESCE, at, 1, incident: true);
            }
            else if (seq % 80 == 0) receiver.Add(new(LatencyTrace.Stage.FeedbackCoalesced, 1, seq, null, 0));
        }
        process.Refresh();
        long allocated = GC.GetTotalAllocatedBytes(true) - startAllocation;
        var files = Directory.Exists(root) ? new DirectoryInfo(root).GetFiles().Where(file => file.Extension != ".tmp").ToArray() : [];
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"synthetic minimal={minimal} time={watch.Elapsed.TotalSeconds:F2}s CPU={(process.TotalProcessorTime - cpu).TotalMilliseconds:F0}ms alloc={allocated} B RSS={process.WorkingSet64} B gc={GC.CollectionCount(0)-gc0}/{GC.CollectionCount(1)-gc1}/{GC.CollectionCount(2)-gc2} steady-files={files.Length} retained-bytes={files.Sum(f => f.Length)}"));
        if (journal != null) await journal.DisposeAsync();
        receiver.SaveCompact();
        host.SaveCompact();
        Console.WriteLine("Results folder: " + root);
    }
}
