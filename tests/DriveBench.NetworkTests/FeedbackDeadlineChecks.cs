using DriveBench.Core;
using DriveBench.Transport;

internal static class FeedbackDeadlineChecks
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    internal static void Run()
    {
        var trace = new CompactLatencyTrace();
        trace.Add(new(LatencyTrace.Stage.FeedbackDeadlineWait, 1, 1, null, 10, 100, 90, Flags: 2));
        trace.Add(new(LatencyTrace.Stage.FeedbackDeadlineWait, 1, 2, null, 10, 100, 125, Flags: 3));
        trace.Add(new(LatencyTrace.Stage.FeedbackDeadlineWait, 1, 3, null, 10, 100, 200, Flags: 4));
        trace.Add(new(LatencyTrace.Stage.FeedbackDeadlineWait, 1, 4, null, 10, 100, 900, Flags: 5));
        using var csv = new StringWriter();
        trace.Write(csv);
        var rows = csv.ToString().Split(Environment.NewLine);
        Check(rows.Any(row => row.StartsWith("metric,FeedbackDeadlineWait,0,25,")) &&
            rows.Any(row => row.StartsWith("metric,FeedbackDeadlineWait,1,100,")) &&
            rows.Contains("category,FeedbackDeadlineWait,5,1"), "wait categories or overshoot accounting");

        using var work = new SemaphoreSlim(0, 1);
        using var stop = new CancellationTokenSource();
        long clock = 100;
        using var fallback = new FeedbackDeadlineWait(work, stop.Token, () => clock, allowNative: false);
        Check(!fallback.HighResolution, "explicit ordinary fallback");
        Check(fallback.Wait(100) == FeedbackDeadlineWait.Wake.Due, "already due must not block");
        work.Release();
        Check(fallback.Wait(10_000) == FeedbackDeadlineWait.Wake.Work && work.CurrentCount == 0, "early work not consumed");
        Check(fallback.Wait(101) == FeedbackDeadlineWait.Wake.Timeout, "ordinary deadline timeout");

        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134))
        {
            using var precise = new FeedbackDeadlineWait(work, stop.Token, () => MonoClock.Us);
            Check(precise.HighResolution, $"native timer unavailable: {precise.InitializationError}");
            Check(precise.Wait(MonoClock.Us + 20_000) == FeedbackDeadlineWait.Wake.Timer, "native timer did not wake");
            using var early = new FeedbackDeadlineWait(work, stop.Token, () => clock, arm: (_, _) =>
            {
                work.Release();
                return true;
            });
            Check(early.Wait(10_000) == FeedbackDeadlineWait.Wake.Work && work.CurrentCount == 0,
                "pending ordinary deadline blocked a new-work wake");
            early.Dispose();
            Check(!early.HighResolution, "native timer remained active after disposal");
            using var waiting = new ManualResetEventSlim();
            using var failed = new FeedbackDeadlineWait(work, stop.Token, () => clock, arm: (_, relative) =>
            {
                Check(relative == -10, "incorrect relative deadline in 100 ns units");
                return false;
            });
            Check(failed.Wait(101) == FeedbackDeadlineWait.Wake.Timeout && !failed.HighResolution && failed.Failure != 0,
                "arm failure did not retire timer and use fallback");
            using var cancelWait = new FeedbackDeadlineWait(work, stop.Token, () => MonoClock.Us, arm: (_, _) =>
            {
                waiting.Set();
                return true; // Keep the timer unarmed to prove cancellation is independent of timer delivery.
            });
            var task = Task.Run(() => cancelWait.Wait(MonoClock.Us + 1_000_000));
            try { Check(waiting.Wait(TimeSpan.FromSeconds(3)), "native wait did not reach arm"); }
            finally { stop.Cancel(); }
            Check(task.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult() == FeedbackDeadlineWait.Wake.Cancelled,
                "native wait did not observe cancellation");
            Console.WriteLine("PASS native one-shot expiration, failed arm fallback, cancellation and cleanup");
        }
        stop.Cancel();
        Check(fallback.Wait(10_000) == FeedbackDeadlineWait.Wake.Cancelled, "fallback cancellation");
        Console.WriteLine("PASS feedback monotonic deadline, ordinary fallback and early work");
    }
}
