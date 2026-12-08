using System.Collections.Concurrent;
using System.Diagnostics;
using DriveBench.Core;
using DriveBench.Host;

internal static class OutputLoopChecks
{
    private sealed class Fixture : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly OutputLoop _loop;
        private readonly Task _writer;
        private ulong _sequence;
        public ConcurrentQueue<(PadReport Report, long At)> Reports { get; } = new();
        public HostStatus Status => _loop.Status;

        public Fixture(bool precise, Action<PadReport>? beforeSubmit = null, Func<PadReport, bool>? readback = null)
        {
            _loop = new(precise);
            _writer = Task.Run(() => _loop.RunAsync(report =>
            {
                beforeSubmit?.Invoke(report);
                Reports.Enqueue((report, Stopwatch.GetTimestamp()));
            }, readback ?? (_ => true), false, new LatencyTrace("host"), "DriveBench-test", _stop.Token));
        }

        public (bool Accepted, long Deadline) Send(short steer, bool armed = true, uint epoch = 1,
            int leaseMs = 190, byte brake = 0, byte throttle = 0)
        {
            long now = Stopwatch.GetTimestamp();
            long deadline = now + Stopwatch.Frequency * leaseMs / 1000;
            return (_loop.Accept(new(++_sequence, now, deadline, epoch, armed, new(steer, brake, throttle))), deadline);
        }

        public async Task WaitFor(Func<bool> condition, string reason)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { while (!condition()) await Task.Delay(1, timeout.Token); }
            catch (OperationCanceledException) { throw new InvalidOperationException(reason); }
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            try { await _writer.WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (OperationCanceledException) { }
            finally { _loop.Dispose(); _stop.Dispose(); }
        }
    }

    private static void Check(bool pass, string reason)
    {
        if (!pass) throw new InvalidOperationException(reason);
    }

    public static async Task RunPrecise()
    {
        await MovementWaitChecks.Run();
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134))
        {
            using var fallback = new OutputLoop(preciseMovementWait: true);
            Check(!fallback.PreciseMovementWait, "unsupported OS uses the original managed wait");
            Console.WriteLine("PASS unsupported OS fallback; native wait test requires Windows 10 version 1803 or later");
            return;
        }
        using var timer = MovementWakeTimer.TryCreate();
        Check(timer != null, "Windows high-resolution movement timer creation failed");
        long now = Stopwatch.GetTimestamp();
        timer!.Arm(now + Stopwatch.Frequency / 200, now);
        Check(timer.Handle.WaitOne(TimeSpan.FromSeconds(2)), "Windows timer must deliver its registered wake");
        Console.WriteLine("PASS native one-shot timer delivers a wake");
        await Run(precise: true);
    }

    public static async Task Run(bool precise = false)
    {
        await using (var host = new Fixture(precise))
        {
            Check(host.Send(0, false).Accepted, "initial neutral");
            await host.WaitFor(() => host.Status is { Epoch: 1, State: LeaseState.Idle }, "initial idle status");
            long before = host.Status.CompletedTicks;
            int idleProbes = host.Reports.Count;
            await Task.Delay(125);
            Check(host.Status.CompletedTicks > before, "idle backend probes must maintain real completion");
            Check(host.Reports.Count - idleProbes <= 5, "idle must not resubmit at the movement floor");
            for (short i = 1; i <= 12; i++)
            {
                byte brake = i % 2 == 0 ? (byte)128 : (byte)0;
                byte throttle = i % 2 == 0 ? (byte)0 : (byte)255;
                Check(host.Send(i, brake: brake, throttle: throttle).Accepted, "normal movement admitted");
                await host.WaitFor(() => host.Status.Report == new PadReport(i, brake, throttle),
                    "steering and alternating pedals reach output");
                await Task.Delay(16);
            }
            var sent = host.Send(42, leaseMs: 65);
            Check(sent.Accepted, "short absolute lease");
            await host.WaitFor(() => host.Status.Report.Steering == 42, "active source applied before silence");
            await host.WaitFor(() => host.Status.State == LeaseState.Expired, "timer expires without a frame");
            Check(host.Status.Report.IsNeutral && host.Status.CompletedTicks >= sent.Deadline &&
                host.Status.CompletedTicks - sent.Deadline < Stopwatch.Frequency / 10, "neutral output after original deadline");
            Check(!host.Send(43).Accepted, "same epoch cannot rearm");
            Check(host.Send(0, false, 2).Accepted, "fresh neutral epoch required");
            await host.WaitFor(() => host.Status is { Epoch: 2, State: LeaseState.Idle }, "fresh neutral acknowledged");
        }
        Console.WriteLine("PASS normal 60 Hz traffic, bounded idle probes, forced expiration, and neutral epoch recovery");

        foreach (bool disarm in new[] { false, true })
        {
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            await using var host = new Fixture(precise, report =>
            {
                if (report.Steering != 100) return;
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(2))) throw new TimeoutException("test backend still blocked");
            });
            host.Send(0, false);
            await host.WaitFor(() => host.Status.Epoch == 1, "initial epoch");
            host.Send(100);
            try
            {
                await host.WaitFor(() => entered.IsSet, "first movement reached backend");
                for (short i = 101; i < 140; i++) Check(host.Send(i).Accepted, "movement burst admitted");
                uint epoch = disarm ? 2u : 1u;
                Check(host.Send(0, !disarm, epoch).Accepted, "neutral barrier admitted");
                for (short i = 200; i <= 240; i++) Check(host.Send(i, true, epoch).Accepted, "later burst admitted");
                Check(host.Status.Report.IsNeutral, "in-flight backend must not advance completion");
            }
            finally { release.Set(); }

            await host.WaitFor(() => host.Status.Report.Steering == 240, "latest burst output arrives");
            var output = host.Reports.ToArray().SkipWhile(item => item.Report.Steering != 100).Take(3).ToArray();
            Check(output.Select(item => item.Report.Steering).SequenceEqual(new short[] { 100, 0, 240 }),
                "movement coalesces while neutral barrier is submitted before the latest movement");
            // Backend callbacks are sampled after commit. Keep the 1 ms sampling tolerance;
            // MovementWaitChecks verifies the exact submission floor with a controlled clock.
            Check(output[2].At - output[1].At >= Stopwatch.Frequency * 5 / 1000, "movement respects the 6 ms burst cap");
            Console.WriteLine(disarm
                ? "PASS blocked backend, burst coalescing, Stop/new-epoch barrier and movement cap"
                : "PASS rapid movement, same-epoch neutral edge and movement cap");
        }

        using (var entered = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        await using (var host = new Fixture(precise, readback: report =>
        {
            if (report.Steering != 11) return true;
            entered.Set();
            return release.Wait(TimeSpan.FromSeconds(2));
        }))
        {
            host.Send(0, false);
            await host.WaitFor(() => host.Status.Epoch == 1, "initial epoch before blocked readback");
            long completed = host.Status.CompletedTicks;
            host.Send(11, leaseMs: 70);
            try
            {
                await host.WaitFor(() => entered.IsSet, "readback reached");
                await Task.Delay(160);
                Check(host.Status.CompletedTicks == completed, "a blocked readback cannot fake progress");
            }
            finally { release.Set(); }
            await host.WaitFor(() => host.Status.State == LeaseState.Expired, "expiration on recovery from backend stall");
            Check(host.Status.Report.IsNeutral, "neutral follows blocked backend");
        }
        Console.WriteLine("PASS stalled readback cannot advance watchdog, and expiry releases output on return");
    }
}
