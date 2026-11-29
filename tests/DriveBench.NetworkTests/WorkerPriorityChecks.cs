using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using DriveBench.Core;
using DriveBench.Host;

internal static class WorkerPriorityChecks
{
    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private static void Observe(Func<bool> condition, string name)
    {
        long start = Stopwatch.GetTimestamp();
        while (!condition())
        {
            Check(Stopwatch.GetElapsedTime(start).TotalSeconds < 3, name);
            Thread.Sleep(1);
        }
    }

    public static void Run()
    {
        var callerPriority = Thread.CurrentThread.Priority;
        using var process = Process.GetCurrentProcess();
        var processPriority = process.PriorityClass;
        using var stop = new CancellationTokenSource();
        using var started = new ManualResetEventSlim();
        using var resumeFirstSubmit = new ManualResetEventSlim();
        using var output = new OutputLoop();
        using var phaseMap = MemoryMappedFile.CreateNew(null, HostWorkerCheckpoint.Size);
        using var writer = new HostWorkerCheckpoint(phaseMap, writer: true);
        using var reader = new HostWorkerCheckpoint(phaseMap, writer: false);
        using var statusMap = MemoryMappedFile.CreateNew(null, HostStatusMailbox.Size);
        using var published = new HostStatusMailbox(statusMap, ownsMap: false);
        using var statusReader = new HostStatusMailbox(statusMap, ownsMap: false);
        var expected = OperatingSystem.IsWindows() ? ThreadPriority.AboveNormal : ThreadPriority.Normal;
        int submissions = 0;
        string? startup = null;
        Task worker = output.RunAsync(_ =>
        {
            Check(!Thread.CurrentThread.IsThreadPoolThread && Thread.CurrentThread.Priority == expected, "wrong output worker or priority");
            if (++submissions != 1) return;
            started.Set();
            Check(resumeFirstSubmit.Wait(3_000), "startup callback remained blocked");
        }, _ => true, false, new LatencyTrace("worker-priority-check"), "worker-priority-check", stop.Token,
            completedStatus: published, checkpoint: writer, logWorkerStartup: detail => startup = detail);
        bool Status(Func<HostStatus, bool> match) => statusReader.TryRead(out var state) && match(state);
        ulong sequence = 0;
        bool Frame(uint epoch, bool armed, byte throttle = 0, int leaseMs = 150)
        {
            long now = Stopwatch.GetTimestamp();
            return output.Accept(new(++sequence, now, now + Stopwatch.Frequency * leaseMs / 1000,
                epoch, armed, new(0, 0, throttle)));
        }
        try
        {
            Check(started.Wait(3_000), "Host did not start");
            if (OperatingSystem.IsWindows())
            {
                Check(reader.Read(out var phase) == HostWorkerCheckpoint.ReadResult.Stable && phase.ThreadId != 0,
                    "native worker thread identity unavailable");
                Check(startup?.Contains($"worker-tid={phase.ThreadId} ", StringComparison.Ordinal) == true &&
                    startup.Contains("worker-priority-requested=AboveNormal worker-priority-observed=AboveNormal worker-priority-result=applied",
                        StringComparison.Ordinal), $"priority was not verified on the actual worker: {startup}");
            }
            else Check(startup == null, "Windows worker startup diagnostic ran on a non-Windows platform");
            for (int i = 0; i < 8; i++) Check(Frame(2, false), "pending/repeated neutral epoch frame rejected");
            resumeFirstSubmit.Set();
            Observe(() => Status(s => s is { Epoch: 2, State: LeaseState.Idle, Report.IsNeutral: true }), "initial neutral publication");
            Observe(() => reader.Read(out var snapshot) == HostWorkerCheckpoint.ReadResult.Stable
                && snapshot.Phase == HostWorkerPhase.WaitEnter, "idle wait entry");
            Check(Frame(2, true, 80), "fresh input after idle");
            Observe(() => Status(s => s.Report.Throttle == 80), "event wake from idle");
            Observe(() => Status(s => s.State == LeaseState.Expired && s.Report.IsNeutral), "lease expiry did not submit neutral");
            Check(!Frame(2, true, 99), "expired epoch accepted movement");
            Check(Frame(3, false), "fresh neutral epoch rejected");
            Observe(() => Status(s => s is { Epoch: 3, State: LeaseState.Idle, Report.IsNeutral: true }), "new neutral epoch");
            Check(Frame(3, true, 90), "new movement after neutral");
            Observe(() => Status(s => s.Report.Throttle == 90), "new movement missing");
            Check(Frame(4, false), "Stop epoch rejected");
            Observe(() => Status(s => s is { Epoch: 4, State: LeaseState.Idle, Report.IsNeutral: true }), "Stop neutral");
            Observe(() => reader.Read(out var snapshot) == HostWorkerCheckpoint.ReadResult.Stable
                && snapshot.Phase == HostWorkerPhase.WaitEnter, "wait entry before cancellation");
            Check(Thread.CurrentThread.Priority == callerPriority && process.PriorityClass == processPriority, "priority leaked to caller or process");
        }
        finally
        {
            stop.Cancel();
            resumeFirstSubmit.Set();
            try { worker.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
        }
        Check(reader.Read(out var done) == HostWorkerCheckpoint.ReadResult.Stable
            && done.Phase == HostWorkerPhase.WorkerStopped, "cancellation did not exit worker");
        Console.WriteLine($"PASS worker-priority={expected}: startup, pending signals, idle wake, expiry, epoch, Stop, cancellation");
    }

    public static void Measure(int intervals)
    {
        using var stop = new CancellationTokenSource();
        using var output = new OutputLoop();
        using var phaseMap = MemoryMappedFile.CreateNew(null, HostWorkerCheckpoint.Size);
        using var checkpoint = new HostWorkerCheckpoint(phaseMap, writer: true);
        using var map = MemoryMappedFile.CreateNew(null, HostStatusMailbox.Size);
        using var published = new HostStatusMailbox(map, ownsMap: false);
        var intervalsMs = new double[intervals];
        long previous = 0, startCpu = 0, allocations = 0, lastCpu = 0, lastAllocation = 0;
        int probes = 0;
        const int warmup = 10;
        ThreadCpuNs();
        Task run = output.RunAsync(_ =>
        {
            if (probes == warmup)
            {
                startCpu = ThreadCpuNs();
                allocations = GC.GetAllocatedBytesForCurrentThread();
            }
            if (probes++ != warmup + intervals) return;
            lastAllocation = GC.GetAllocatedBytesForCurrentThread();
            lastCpu = ThreadCpuNs();
            stop.Cancel();
        }, _ =>
        {
            long now = Stopwatch.GetTimestamp();
            if (probes > warmup + 1) intervalsMs[probes - warmup - 2] =
                Stopwatch.GetElapsedTime(previous, now).TotalMilliseconds;
            previous = now;
            return true;
        }, false, new LatencyTrace("worker-priority-bench"), "worker-priority-bench", stop.Token,
            completedStatus: published, checkpoint: checkpoint);
        run.WaitAsync(TimeSpan.FromSeconds(40)).GetAwaiter().GetResult();
        Array.Sort(intervalsMs);
        double Percentile(double percentile) => intervalsMs[(int)Math.Ceiling(intervals * percentile) - 1];
        int beyond150 = intervalsMs.Count(x => x > 150);
        Console.WriteLine(FormattableString.Invariant(
            $"windows={OperatingSystem.IsWindows()} n={intervals} median={Percentile(.5):F3} p95={Percentile(.95):F3} p99={Percentile(.99):F3} max={intervalsMs[^1]:F3} worker-cpu-ms={(lastCpu - startCpu) / 1e6:F3} bytes={lastAllocation - allocations} probes-per-second={1000 / intervalsMs.Average():F3} intervals-over-150={beyond150}"));
        MeasureInputWake(200);
    }

    private static void MeasureInputWake(int samples)
    {
        using var output = new OutputLoop();
        using var map = MemoryMappedFile.CreateNew(null, HostWorkerCheckpoint.Size);
        using var writer = new HostWorkerCheckpoint(map, writer: true);
        using var reader = new HostWorkerCheckpoint(map, writer: false);
        using var stop = new CancellationTokenSource();
        using var firstSubmit = new AutoResetEvent(false);
        var latencies = new double[samples];
        long submitted = 0;
        var worker = output.RunAsync(report =>
        {
            if (report.IsNeutral) return;
            long tick = Stopwatch.GetTimestamp();
            if (Interlocked.CompareExchange(ref submitted, tick, 0) == 0) firstSubmit.Set();
        }, _ => true, false, new LatencyTrace("priority-wake"), "priority-wake", stop.Token, checkpoint: writer);
        try
        {
            ulong sequence = 0;
            for (int i = 0; i < samples; i++)
            {
                uint epoch = (uint)(i + 2);
                long now = Stopwatch.GetTimestamp();
                Check(output.Accept(new(++sequence, now, now + Stopwatch.Frequency / 5, epoch, false, default)), "wake benchmark neutral");
                Observe(() => output.Status is { State: LeaseState.Idle, Report.IsNeutral: true } s && s.Epoch == epoch &&
                    reader.Read(out var phase) == HostWorkerCheckpoint.ReadResult.Stable && phase.Phase == HostWorkerPhase.WaitEnter,
                    "wake benchmark idle wait");
                Interlocked.Exchange(ref submitted, 0);
                long sent = Stopwatch.GetTimestamp();
                Check(output.Accept(new(++sequence, sent, sent + Stopwatch.Frequency / 5, epoch, true, new(0, 0, 80))), "wake benchmark armed input");
                Check(firstSubmit.WaitOne(1_000), "wake benchmark first movement");
                latencies[i] = Stopwatch.GetElapsedTime(sent, Interlocked.Read(ref submitted)).TotalMilliseconds;
            }
        }
        finally
        {
            stop.Cancel();
            try { worker.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
        }
        Array.Sort(latencies);
        double Percentile(double p) => latencies[(int)Math.Ceiling(samples * p) - 1];
        Console.WriteLine(FormattableString.Invariant(
            $"idle-to-active from before Accept to synthetic submit n={samples} median={Percentile(.5):F3} p95={Percentile(.95):F3} p99={Percentile(.99):F3} max={latencies[^1]:F3}"));
    }

    private static long ThreadCpuNs() =>
        OperatingSystem.IsLinux() && ClockGetTime(3, out var time) == 0
            ? time.Seconds * 1_000_000_000 + time.Nanoseconds : 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct Timespec { public long Seconds, Nanoseconds; }

    [DllImport("libc", EntryPoint = "clock_gettime")]
    private static extern int ClockGetTime(int clock, out Timespec time);
}
