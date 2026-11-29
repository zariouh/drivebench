using System.Diagnostics;
using System.Net;
using DriveBench.Core;
using DriveBench.Transport;

internal static partial class StatusDeliveryChecks
{
    public static async Task MeasureIdleIpc(int seconds)
    {
        await using var fixture = await Fixture.Connect(false, pauseStatus: true);
        await using var receiver = new RemoteReceiver(fixture.Bridge);
        fixture.Bridge.SourceLeaseExpired += deadline => receiver.OutputSourceExpired(deadline, fixture.Bridge);
        fixture.Bridge.Interrupted += reason => receiver.OutputHostInterrupted(fixture.Bridge, reason, fixture.Bridge.Identity);
        receiver.Start(IPAddress.Loopback, 0, 0);
        string token = receiver.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
        await fixture.Wait(() => fixture.Bridge.CanArm, "initial current-epoch neutral");
        using var process = Process.GetCurrentProcess();
        var samples = new long[8192];
        var arrivals = new long[8192];
        var applications = new long[8192];
        long frames = 0, redundant = 0, readbacks = 0, latestFrame = 0, linked = 0;
        fixture.OnFrame = frame =>
        {
            if (!frame.Armed && fixture.Bridge.CanArm && fixture.Bridge.Status.Epoch == frame.Epoch)
                Interlocked.Increment(ref redundant);
            Interlocked.Increment(ref frames);
            if (frame.Armed) Interlocked.Exchange(ref latestFrame, frame.SentTicks);
        };
        fixture.OnReadback = report =>
        {
            long at = Stopwatch.GetTimestamp();
            long index = Interlocked.Increment(ref readbacks) - 1;
            if (index < samples.Length) samples[index] = at;
            long sent = Interlocked.Exchange(ref latestFrame, 0);
            if (sent == 0) return;
            index = Interlocked.Increment(ref linked) - 1;
            if (index < arrivals.Length) { arrivals[index] = sent; applications[index] = at; }
        };

        async Task Sample(string name, Func<int, Task>? change = null)
        {
            long f = Interlocked.Read(ref frames), r = Interlocked.Read(ref redundant);
            int c = (int)Interlocked.Read(ref readbacks), l = (int)Interlocked.Read(ref linked);
            var cpu = process.TotalProcessorTime;
            long allocated = GC.GetTotalAllocatedBytes(precise: true);
            long start = Stopwatch.GetTimestamp();
            if (change == null) await Task.Delay(TimeSpan.FromSeconds(seconds));
            else
            {
                using var ticker = new PeriodicTimer(TimeSpan.FromMilliseconds(80));
                for (int i = 0; i < seconds * 12; i++) { await ticker.WaitForNextTickAsync(); await change(i); }
            }
            var duration = Stopwatch.GetElapsedTime(start).TotalSeconds;
            int end = (int)Interlocked.Read(ref readbacks), endLinked = (int)Interlocked.Read(ref linked);
            Check(!fixture.Interrupted, "workload Host watchdog tripped");
            var frameCount = Interlocked.Read(ref frames) - f;
            var acked = Interlocked.Read(ref redundant) - r;
            var encodedBytes = GC.GetAllocatedBytesForCurrentThread();
            GC.KeepAlive(new InputFrame(1, 1, 2, 1, false, default).Encode());
            encodedBytes = GC.GetAllocatedBytesForCurrentThread() - encodedBytes;
            Console.WriteLine(FormattableString.Invariant(
                $"{name} seconds={duration:F2} host-reads={frameCount} reads/s={frameCount / duration:F2} acked/s={acked / duration:F2} encode-alloc-bytes/s={frameCount * encodedBytes / duration:F0} process-cpu-ms/s={(process.TotalProcessorTime - cpu).TotalMilliseconds / duration:F2} process-alloc-bytes/s={(GC.GetTotalAllocatedBytes(true) - allocated) / duration:F0}"));
            PrintDistribution("probe-ms", Enumerable.Range(c + 1, Math.Max(0, end - c - 1)).Select(i =>
                Stopwatch.GetElapsedTime(samples[i-1], samples[i]).TotalMilliseconds));
            PrintDistribution("last-frame-to-readback-ms", Enumerable.Range(l, endLinked - l)
                .Where(i => applications[i] >= arrivals[i] && arrivals[i] > 0)
                .Select(i => Stopwatch.GetElapsedTime(arrivals[i], applications[i]).TotalMilliseconds));
        }

        await Sample("idle");
        await using var phone = await TestPhone.Connect(receiver, token, false);
        phone.SendPeriodUs = 16_667;
        await phone.Wait(() => phone.Ready && phone.NeutralFeedback && receiver.View.Sync, "paused phone ready");
        await Sample("paired-paused");
        phone.Arm();
        await phone.Wait(() => phone.Armed && receiver.View.Armed, "armed neutral");
        await Sample("armed-neutral");
        await Sample("armed-movement", i =>
        {
            phone.Throttle = (ushort)((i & 1) == 0 ? 12000 : 48000);
            return Task.CompletedTask;
        });
        var acknowledgments = new double[6];
        var firstMovement = new double[6];
        for (int i = 0; i < acknowledgments.Length; i++)
        {
            long start = Stopwatch.GetTimestamp();
            uint oldEpoch = fixture.Bridge.Status.Epoch;
            phone.Stop();
            await fixture.Wait(() => !receiver.View.Armed && fixture.Bridge.CanArm &&
                fixture.Bridge.Status.Epoch != oldEpoch && fixture.Bridge.Status.Report.IsNeutral, "Stop neutral ack");
            acknowledgments[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            phone.Throttle = 45000;
            start = Stopwatch.GetTimestamp();
            phone.Arm();
            await fixture.Wait(() => receiver.View.Armed && fixture.Output.Status.Report.Throttle == 175, "first movement after Resume");
            firstMovement[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        string credential = phone.Credential;
        await phone.Close();
        await phone.Wait(() => !receiver.View.Connected, "prior session closed");
        await using var reconnected = await TestPhone.Connect(receiver, credential, true);
        await reconnected.Wait(() => reconnected.Ready && receiver.View.Sync && reconnected.NeutralFeedback, "reconnect ready");
        Check(!receiver.View.Armed && fixture.Bridge.Status.Report.IsNeutral && !fixture.Interrupted, "reconnect safety");
        PrintDistribution("TLS-Stop-to-neutral-ack-ms", acknowledgments);
        PrintDistribution("TLS-Resume-to-first-movement-ms", firstMovement);
        Console.WriteLine(receiver.ReceiveTimingReport.Split('\n')[3]);
    }

    private static void PrintDistribution(string label, IEnumerable<double> sample)
    {
        var values = sample.Order().ToArray();
        if (values.Length == 0) return;
        double Quantile(double p) => values[(int)Math.Ceiling(values.Length * p) - 1];
        Console.WriteLine(FormattableString.Invariant($"{label} n={values.Length} p50={Quantile(.5):F3} p95={Quantile(.95):F3} p99={Quantile(.99):F3} max={values[^1]:F3}"));
    }
}
