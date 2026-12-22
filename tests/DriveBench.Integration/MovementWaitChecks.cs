using System.Diagnostics;
using DriveBench.Core;
using DriveBench.Host;

internal static class MovementWaitChecks
{
    internal static async Task Run()
    {
        foreach (byte hint in new byte[] { 0, 240, InputFrame.Rate500 })
            await Exercise(hint, null);
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134))
        {
            await Exercise(0, MovementWakeTimer.TryCreate() ?? throw new Exception("Missing deadline timer"));
        }
    }

    // Hold logical time fixed across submissions. Even a one-tick spacing floor
    // would cause an unexpected wait. Only the absolute lease can delay expiry.
    private static async Task Exercise(byte hint, MovementWakeTimer? timer)
    {
        long now = Stopwatch.Frequency;
        long expiry = now + Stopwatch.Frequency / 100;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        using var loop = new OutputLoop(createTimer: () => (timer, timer == null ? 5 : null))
        {
            TestClock = () => now,
            TestTimerArmError = 5
        };
        var reports = new List<short>();
        void Send(ulong sequence, short steering)
        {
            if (!loop.Accept(new(sequence, now, expiry, 1, sequence != 1,
                new(steering, 0, 0)) { RateHint = sequence == 1 ? (byte)0 : hint }))
                throw new Exception("Rejected input");
        }
        loop.TestBoundary = (phase, value) =>
        {
            if (phase == OutputLoop.Boundary.WaitPrepared &&
                (reports.Count != 3 || value != expiry))
                throw new Exception("Unexpected spacing or incorrect source deadline");
            if (phase == OutputLoop.Boundary.WaitEntering) now = expiry;
        };
        Send(1, 0);
        await loop.RunAsync(report =>
        {
            reports.Add(report.Steering);
            if (reports.Count == 1) Send(2, 11);
            else if (reports.Count == 2) { Send(3, 12); Send(4, 13); }
            else if (reports.Count == 4) stop.Cancel();
        }, _ => true, false, stop.Token);
        if (!reports.SequenceEqual(new short[] { 0, 11, 13, 0 }) ||
            loop.Status.State != LeaseState.Expired || loop.PreciseMovementWait)
            throw new Exception("Immediate replacement, expiry or timer fallback failed");
        Console.WriteLine($"PASS immediate replacement and deadline fallback for hint {hint}");
    }
}
