using DriveBench.Core;
using DriveBench.Transport;

internal static class HostStartupReadinessChecks
{
    internal static async Task Run()
    {
        var budget = TimeSpan.FromSeconds(2);
        await using var host = new HostConnection();
        var reported = host.WaitForStartupReadinessAsync(budget, default);
        Check(!reported.IsCompleted, "no readiness before an observed completion");
        host.ObserveStatus(new HostStatus(1, 0, 1, default, LeaseState.Idle, false, true), 1);
        await reported;
        await host.WaitForStartupReadinessAsync(TimeSpan.Zero, default);

        host.Disarm();
        var neutral = host.WaitForStartupNeutralAsync(() => false, default);
        host.ObserveStatus(new HostStatus(2, 0, 1, default, LeaseState.Idle, false, true), 2);
        Check(!host.CanArm, "a report from the retired epoch cannot satisfy the neutral barrier");
        host.ObserveStatus(new HostStatus(3, 0, 2, new PadReport(43, 0, 0), LeaseState.Idle, false, true), 3);
        Check(!host.CanArm, "an idle nonneutral report cannot satisfy the barrier");
        host.ObserveStatus(new HostStatus(4, 0, 2, default, LeaseState.Idle, false, true), 4);
        await neutral;
        Check(host.CanArm, "the wait finished on the current neutral observation");

        host.Disarm();
        await host.WaitForStartupNeutralAsync(() => true, default);
        using var cancel = new CancellationTokenSource();
        var cancelled = host.WaitForStartupNeutralAsync(() => false, cancel.Token);
        cancel.Cancel();
        await Throws<OperationCanceledException>(cancelled);
        await Throws<TimeoutException>(host.WaitForStartupReadinessAsync(TimeSpan.Zero, default, () => false));

        var closed = host.WaitForStartupNeutralAsync(() => false, default);
        await host.DisposeAsync();
        await Throws<IOException>(closed);
        Console.WriteLine("PASS Host startup status, current neutral epoch, Arm race, cancellation, deadline and disposal");
    }

    private static async Task Throws<T>(Task task) where T : Exception
    {
        try { await task; }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }
}
