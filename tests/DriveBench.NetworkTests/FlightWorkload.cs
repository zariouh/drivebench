using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Net;
using DriveBench.Core;
using DriveBench.Host;
using DriveBench.Transport;

internal static class FlightWorkload
{
    private static string Distribution(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        double At(double percentile) => sorted[(int)Math.Ceiling(percentile * sorted.Length) - 1];
        return sorted.Length == 0 ? "no samples" :
            $"n={sorted.Length} p50/p95/p99/max={At(.5):F3}/{At(.95):F3}/{At(.99):F3}/{At(1):F3} ms";
    }
    private readonly record struct Measurement(TimeSpan Cpu, long Allocated, long Rss, long Live,
        int Threads, int Gen0, int Gen1, int Gen2);

    private static Measurement Meter()
    {
        using var process = Process.GetCurrentProcess();
        return new(process.TotalProcessorTime, GC.GetTotalAllocatedBytes(true), process.WorkingSet64,
            GC.GetTotalMemory(false), process.Threads.Count, GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
    }

    private static string Difference(Measurement start, Measurement end, TimeSpan elapsed) =>
        $"duration={elapsed.TotalSeconds:F3} s CPU={(end.Cpu-start.Cpu).TotalMilliseconds/elapsed.TotalMilliseconds*100:F2}% of a core " +
        $"allocated={(end.Allocated-start.Allocated)/elapsed.TotalSeconds/1024:F1} KiB/s " +
        $"rss={end.Rss/1048576.0:F1} MiB managed-live={end.Live/1048576.0:F1} MiB " +
        $"threads={start.Threads}->{end.Threads} GC={end.Gen0-start.Gen0}/{end.Gen1-start.Gen1}/{end.Gen2-start.Gen2}";
    public static async Task Run(string mode)
    {
        if (mode != (FlightRecording.Enabled ? "A" : "B"))
            throw new ArgumentException("Workload mode must match the compiled recorder option.");
        string journalPath = Path.Combine(Path.GetTempPath(), "DriveBench-AB-" + Guid.NewGuid().ToString("N"));
        await using (var host = await LoopbackOutputHost.Connect("DriveBench-workload"))
        await using (var receiver = new RemoteReceiver(host.Bridge))
        {
            await using var journal = FlightRecording.Enabled
                ? new FlightJournal(FlightRecorder.Receiver, journalPath, () => host.Bridge.FlightSnapshot()) : null;
            receiver.Start(IPAddress.Loopback, 0, 0);
            await using var phone = await TestPhone.Connect(receiver,
                receiver.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1], false);
            phone.SendPeriodUs = 16_667;
            await phone.Wait(() => receiver.View.Sync && phone.NeutralFeedback && phone.Ready, "workload handshake");
            phone.Arm();
            await phone.Wait(() => receiver.View.Armed && phone.Armed, "workload arm");
            phone.Throttle = 32767;
            await Task.Delay(500);
            var feedback = new System.Collections.Concurrent.ConcurrentQueue<TestPhone.FeedbackObservation>();
            phone.FeedbackObserved = feedback.Enqueue;
            ulong initial = receiver.View.ReceivedSequence;
            var meter = Meter();
            var timer = Stopwatch.StartNew();
            await Task.Delay(8_000);
            phone.FeedbackObserved = null;
            timer.Stop();
            var end = Meter();
            var observations = feedback.ToArray();
            var samples = observations.Select(observation => observation.ReceiptUs).ToArray();
            Console.WriteLine($"{mode} TLS/UDP 60Hz: packets={receiver.View.ReceivedSequence - initial} " +
                Difference(meter, end, timer.Elapsed));
            Console.WriteLine(receiver.ReceiveTimingReport.Split('\n')[2]);
            bool checkpoint = File.Exists(Path.Combine(journalPath, "current.zip"));
            if (checkpoint != FlightRecording.Enabled) throw new Exception("Unexpected checkpoint state");
            Console.WriteLine($"checkpoint while running={checkpoint}; armed={receiver.View.Armed}");
            Console.WriteLine($"feedback receipt spacing {Distribution(samples.Zip(samples.Skip(1),(a,b)=>(b-a)/1000d))}");
            Console.WriteLine($"feedback production to encoding {Distribution(observations.Select(
                observation => (observation.ReceiverEncodedUs - observation.ReceiverProducedUs) / 1000d))}");
        }

        if (Directory.Exists(journalPath)) Directory.Delete(journalPath, recursive: true);

        using var map = FlightRecording.Enabled ? MemoryMappedFile.CreateNew(null, HostProgressTrace.Size) : null;
        using var progress = map == null ? null : new HostProgressTrace(map, map.CreateViewAccessor());
        using var output = new OutputLoop();
        using var stop = new CancellationTokenSource();
        var submits = new long[481];
        var accepted = new long[submits.Length];
        var completions = new long[submits.Length * 3];
        int completed = 0;
        long neutralAt = Stopwatch.GetTimestamp();
        output.Accept(new(1, neutralAt, neutralAt + Stopwatch.Frequency/10, 1, false, default));
        var writer = output.RunAsync(report =>
        {
            if (report.Steering > 0)
            {
                if (report.Brake != 0 || report.Throttle != 100) throw new Exception("Movement report changed");
                Interlocked.CompareExchange(ref submits[report.Steering], Stopwatch.GetTimestamp(), 0);
            }
        }, _ =>
        {
            if (completed < completions.Length) completions[completed++] = Stopwatch.GetTimestamp();
            return true;
        }, false, new LatencyTrace("host"), "DriveBench-workload-host", stop.Token, progress);
        using var pacer = new PeriodicTimer(TimeSpan.FromTicks(166_667));
        await Task.Delay(300);
        var start = Meter();
        var elapsed = Stopwatch.StartNew();
        for (int i = 1; i < accepted.Length; i++)
        {
            await pacer.WaitForNextTickAsync();
            accepted[i] = Stopwatch.GetTimestamp();
            output.Accept(new((ulong)i+1, accepted[i], accepted[i]+InputTiming.SourceHoldTicks(Stopwatch.Frequency),
                1, true, new((short)i,0,100)));
        }
        await Task.Delay(30);
        elapsed.Stop();
        long measuredThrough = Stopwatch.GetTimestamp();
        var finish = Meter();
        await Task.Delay((int)(InputTiming.SourceHoldUs / 1_000) + 50);
        if (output.Status.State != LeaseState.Expired || !output.Status.Report.IsNeutral)
            throw new Exception("Source lease did not expire to neutral.");
        stop.Cancel();
        try { await writer; } catch (OperationCanceledException) { }
        Console.WriteLine($"{mode} real output writer (fake backend): " + Difference(start, finish, elapsed.Elapsed));
        double ms = 1000d / Stopwatch.Frequency;
        Console.WriteLine($"accepted to submit {Distribution(submits.Select((x,i)=>(x,i)).Where(s=>s.x!=0).Select(s=>(s.x-accepted[s.i])*ms))}");
        var measuredCompletions = completions.Take(completed).Where(tick => tick >= accepted[1] && tick <= measuredThrough).ToArray();
        Console.WriteLine($"readback callback spacing {Distribution(measuredCompletions.Zip(measuredCompletions.Skip(1),(a,b)=>(b-a)*ms))}");
    }
}
