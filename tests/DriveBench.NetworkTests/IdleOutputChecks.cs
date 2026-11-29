using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using DriveBench.Core;
using DriveBench.Host;

internal static class IdleOutputChecks
{
    public static async Task Run()
    {
        // A new process isolates the worker limit and gives each run a cold output startup.
        for (int attempt = 0; attempt < 12; attempt++)
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(IdleOutputChecks).Assembly.Location);
            start.ArgumentList.Add("--idle-output-child");
            start.ArgumentList.Add(attempt % 2 == 0 ? "managed" : "precise");
            using var child = Process.Start(start) ?? throw new IOException("Could not start idle-output child");
            try
            {
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                Check(child.ExitCode == 0, $"idle-output child {attempt + 1} failed");
            }
            finally { if (!child.HasExited) child.Kill(entireProcessTree: true); }
        }
        Console.WriteLine("PASS 12 cold output starts with the worker pool blocked and no phone session");
    }

    public static void ColdStart(string mode)
    {
        bool expectLegacyStall = mode == "legacy-control";
        using var workerEntered = new ManualResetEventSlim();
        using var releaseWorker = new ManualResetEventSlim();
        using var workerFinished = new ManualResetEventSlim();
        using var stop = new CancellationTokenSource();
        using var output = new OutputLoop(preciseMovementWait: mode == "precise");
        var traceMap = MemoryMappedFile.CreateNew(null, HostProgressTrace.Size);
        using var progress = new HostProgressTrace(traceMap, traceMap.CreateViewAccessor());
        int submissions = 0, outputThread = 0, allowMovement = 0;
        bool poolWriter = false;
        Task? run = null;
        try
        {
            ThreadPool.GetMaxThreads(out _, out int maxIo);
            ThreadPool.GetMinThreads(out _, out int minIo);
            Check(ThreadPool.SetMinThreads(1, minIo) && ThreadPool.SetMaxThreads(1, maxIo),
                "could not isolate one worker");
            ThreadPool.QueueUserWorkItem(_ =>
            {
                workerEntered.Set();
                releaseWorker.Wait();
                workerFinished.Set();
            });
            Check(workerEntered.Wait(3_000), "worker did not enter scheduling fault");

            ulong sequence = 0;
            long frameRead = 0;
            void ReadNeutral()
            {
                // The receiver pumps the same neutral epoch while no phone is connected.
                frameRead = Stopwatch.GetTimestamp();
                Check(output.Accept(new(++sequence, frameRead, frameRead + Stopwatch.Frequency / 10,
                    2, false, default)), "same-epoch idle frame was rejected");
            }
            ReadNeutral();
            run = output.RunAsync(report =>
            {
                Check(report.IsNeutral || Volatile.Read(ref allowMovement) != 0,
                    "idle output submitted non-neutral controls");
                int id = Environment.CurrentManagedThreadId;
                if (outputThread == 0)
                {
                    outputThread = id;
                    poolWriter = Thread.CurrentThread.IsThreadPoolThread;
                    Check(Thread.CurrentThread.Priority == (OperatingSystem.IsWindows()
                        ? ThreadPriority.AboveNormal : ThreadPriority.Normal), "unexpected worker priority");
                }
                Check(outputThread == id, "output work changed threads under the blocked pool");
                Interlocked.Increment(ref submissions);
            }, _ => true, false, new LatencyTrace("host"), "DriveBench-idle-output-check", stop.Token, progress);

            var startup = Stopwatch.StartNew();
            while (output.Status.CompletedTicks == 0 && startup.ElapsedMilliseconds < 3_000)
            {
                Check(!run.IsCompleted, "output stopped before completing its initial probe");
                Thread.Sleep(1);
            }
            Check(output.Status is { CompletedTicks: > 0, Epoch: 2, State: LeaseState.Idle },
                "idle startup did not complete its neutral epoch");
            long firstCompletion = output.Status.CompletedTicks;
            double maxAgeMs = 0;
            var stalledPool = Stopwatch.StartNew();
            while (stalledPool.ElapsedMilliseconds < 220)
            {
                Thread.Sleep(16);
                ReadNeutral();
                maxAgeMs = Math.Max(maxAgeMs, Stopwatch.GetElapsedTime(output.Status.CompletedTicks).TotalMilliseconds);
            }
            double frameAgeMs = Stopwatch.GetElapsedTime(frameRead).TotalMilliseconds;
            double completionAgeMs = Stopwatch.GetElapsedTime(output.Status.CompletedTicks).TotalMilliseconds;
            if (expectLegacyStall)
                Check(submissions == 1 && output.Status.CompletedTicks == firstCompletion && completionAgeMs > 150,
                    "legacy worker starvation did not reproduce stale output");
            else
                Check(submissions >= 4 && maxAgeMs < 150 && !poolWriter,
                    "healthy idle output depended on the blocked worker pool");
            Check(sequence >= 6 && frameAgeMs < 40, "recent neutral input was not observed");
            Console.WriteLine($"PASS {mode}: native-precise={output.PreciseMovementWait}, reports={submissions}, " +
                $"neutral-frames={sequence}, completion-age={completionAgeMs:F1}ms, max-sampled-age={maxAgeMs:F1}ms, " +
                $"frame-age={frameAgeMs:F1}ms");

            // No async continuation may be needed for the candidate to honor cancellation.
            if (!expectLegacyStall)
            {
                string timing = progress.Describe(Stopwatch.GetTimestamp());
                Check(timing.Contains("host-wait-reason=IdleProbe") &&
                    timing.Contains("host-last-wake=Timeout") &&
                    !timing.Contains("host-iteration-gap-ms=missing"), "idle timing markers missing");
                Volatile.Write(ref allowMovement, 1);
                long now = Stopwatch.GetTimestamp();
                long deadline = now + Stopwatch.Frequency / 8;
                Check(output.Accept(new(++sequence, now, deadline, 2, true, new(100, 0, 1))),
                    "could not submit fresh movement during worker starvation");
                WaitUntil(() => output.Status.Report.Throttle == 1, "movement wake");
                WaitUntil(() => output.Status is { State: LeaseState.Expired, Report.IsNeutral: true }, "source expiry");
                now = Stopwatch.GetTimestamp();
                Check(!output.Accept(new(++sequence, now, now + Stopwatch.Frequency / 10, 2, true, new(100, 0, 1))),
                    "expired epoch rearmed itself");
                Check(output.Accept(new(++sequence, now, now + Stopwatch.Frequency / 10, 3, false, default)),
                    "new neutral epoch rejected");
                WaitUntil(() => output.Status is { State: LeaseState.Idle, Epoch: 3, Report.IsNeutral: true },
                    "new neutral epoch");
                stop.Cancel();
                try { Check(run.Wait(500), "writer did not stop while the pool was blocked"); }
                catch (AggregateException ex) when (ex.InnerException is OperationCanceledException) { }
            }
        }
        finally
        {
            stop.Cancel();
            releaseWorker.Set();
            if (workerEntered.IsSet) Check(workerFinished.Wait(3_000), "worker was not released");
            if (run != null)
                try { Check(run.Wait(3_000), "writer failed to exit"); }
                catch (AggregateException ex) when (ex.InnerException is OperationCanceledException) { }
        }
    }

    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    private static void WaitUntil(Func<bool> condition, string reason)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition())
        {
            Check(elapsed.ElapsedMilliseconds < 500, reason);
            Thread.Sleep(1);
        }
    }
}
