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
        }, _ => true, false, stop.Token,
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

}
