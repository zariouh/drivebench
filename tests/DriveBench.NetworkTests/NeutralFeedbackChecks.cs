using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using DriveBench.Transport;

internal static class NeutralFeedbackChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static InputPacket Probe(ulong sequence, long sent, uint epoch = 1, ushort flags = 2, ushort throttle = 0) =>
        new(flags, 1, sequence, sent, sent, epoch, 0, 0, throttle, 0, 0);

    private static void Policy()
    {
        const long start = 1_000_000;
        var cadence = new FeedbackCadence();
        // Relative arrival times of 864–869. The rejected 867 occupied the standard slot before
        // 868 and 869 were admitted in that same burst. A proof had already aged on the way in.
        Check(cadence.Offer(Probe(864, start - 12_000), true, true, start, out _), "first proof offer");
        cadence.MarkPausedEcho(864);
        Check(!cadence.Offer(Probe(865, start + 20_000), true, true, start + 24_973, out _), "sub-25ms offer");
        Check(cadence.Offer(Probe(866, start + 29_000), true, true, start + 33_630, out long due) && due == start + 25_000,
            "would lose the intermediate proof under the old cadence");
        cadence.MarkPausedEcho(866);
        Check(cadence.Offer(Probe(867, start + 30_000), false, true, start + 90_181, out _), "slow rejection status missing");
        Check(cadence.LatestUnsentNeutral(1).Sequence == 0, "rejected packet became proof");
        Check(cadence.Offer(Probe(868, start + 72_000), true, true, start + 90_234, out _), "rejection stole the neutral slot");
        Check(!cadence.Offer(Probe(869, start + 88_000), true, true, start + 90_243, out _), "burst is unpaced");
        Check(cadence.LatestUnsentNeutral(1) == new FeedbackCadence.NeutralEcho(869, 1, start + 88_000, start + 90_243),
            "delayed writer did not get the newest admitted neutral and its original timestamp");
        Check(cadence.LatestUnsentNeutral(2).Sequence == 0, "old epoch proof remained publishable");
        cadence.MarkPausedEcho(869);
        Check(cadence.LatestUnsentNeutral(1).Sequence == 0, "already signed proof selected again");

        var rejected = new FeedbackCadence();
        foreach (var p in new[] { Probe(1, start, flags: 3), Probe(2, start, flags: 18),
                     Probe(3, start, flags: 34), Probe(4, start, throttle: 1000) })
        {
            rejected.Offer(p, true, true, start + (long)p.Sequence, out _);
            Check(rejected.LatestUnsentNeutral(1).Sequence == 0, "nonproof input was cached");
        }
        rejected.Offer(Probe(5, start), false, true, start + 20, out _);
        Check(rejected.LatestUnsentNeutral(1).Sequence == 0, "rejected neutral entered cache");
        var driving = new FeedbackCadence();
        Check(driving.Offer(Probe(1, start, flags: 3), true, false, start, out _), "initial driving status");
        Check(!driving.Offer(Probe(2, start + 49_999, flags: 3), true, false, start + 49_999, out _), "driving accelerated");
        Check(driving.Offer(Probe(3, start + 50_000, flags: 3), true, false, start + 50_000, out _), "driving due boundary");
        Check(driving.LatestUnsentNeutral(1).Sequence == 0, "driving or recovery input cached as proof");
        Console.WriteLine("PASS captured burst pattern, independent neutral/status cadence, newest eligible echo, original timestamp, epoch and duplicate guards");
    }

    internal static async Task Run(IPAddress? target = null)
    {
        target ??= IPAddress.Loopback;
        Policy();
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int hold = 0;
        var observations = new ConcurrentQueue<TestPhone.FeedbackObservation>();
        var output = new FakeOutput();
        await using var receiver = new RemoteReceiver(output, token =>
        {
            if (Interlocked.Exchange(ref hold, 0) == 0) return Task.CompletedTask;
            blocked.TrySetResult();
            return release.Task.WaitAsync(token);
        });
        receiver.Start(target, 0, 0);
        await using var phone = await TestPhone.Connect(receiver,
            receiver.OpenPairing(target)!.Value.Text.Split("token=")[1], false, target: target);
        phone.SendPeriodUs = 16_667;
        phone.FeedbackObserved = observations.Enqueue;
        await phone.Wait(() => phone.Ready && receiver.View.Sync && observations.Count >= 4, "initial paused feedback");
        Volatile.Write(ref hold, 1);
        await blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var before = observations.Last().Feedback;
        var input = receiver.View.ReceivedSequence;
        await phone.Wait(() => receiver.View.ReceivedSequence >= input + 4, "newer neutral admissions during writer delay");
        var newest = receiver.View.ReceivedSequence;
        release.TrySetResult();
        await phone.Wait(() => observations.Any(x => x.Feedback > before), "first report after delay");
        var recovered = observations.First(x => x.Feedback > before);
        Check(recovered.Input >= newest && (recovered.Flags & 33) == 0, "queued proof hid a fresher authenticated neutral sample");
        Check(recovered.OriginalUs <= recovered.ReceiptUs, "echo timestamp was changed");
        Check(!receiver.View.Armed && !phone.Armed && output.AppliedNetworkSequence == 0, "paused proof armed output");
        phone.Arm();
        await phone.Wait(() => receiver.View.Armed && phone.Armed, "explicit ARM after proof");
        phone.Stop();
        await phone.Wait(() => !receiver.View.Armed && !phone.Armed, "STOP after proof");
        Console.WriteLine("PASS authenticated 60 Hz loopback held feedback writer, selected latest neutral on unblock, and required explicit Resume/Stop");
    }

    internal static async Task MeasureRate()
    {
        await using var receiver = new RemoteReceiver(new FakeOutput());
        receiver.Start(IPAddress.Loopback, 0, 0);
        await using var phone = await TestPhone.Connect(receiver,
            receiver.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1], false);
        phone.SendPeriodUs = 16_667;
        await phone.Wait(() => phone.Ready && phone.NeutralFeedback && receiver.View.Sync, "rate ready");
        using var process = Process.GetCurrentProcess();
        int replies = 0;
        phone.FeedbackObserved = _ => Interlocked.Increment(ref replies);
        foreach (bool arm in new[] { false, true })
        {
            if (arm) { phone.Arm(); await phone.Wait(() => receiver.View.Armed && phone.Armed, "rate armed"); }
            await Task.Delay(1200);
            var cpu = process.TotalProcessorTime;
            var bytes = GC.GetTotalAllocatedBytes();
            var clock = Stopwatch.StartNew();
            var inputs = receiver.View.ReceivedSequence;
            var feedback = Volatile.Read(ref replies);
            await Task.Delay(4000);
            var elapsed = clock.Elapsed.TotalSeconds;
            Console.WriteLine($"{(arm ? "armed" : "paused")} input/s={(receiver.View.ReceivedSequence - inputs) / elapsed:F2} " +
                $"feedback/s={(Volatile.Read(ref replies) - feedback) / elapsed:F2} " +
                $"process-cpu-ms/s={(process.TotalProcessorTime - cpu).TotalMilliseconds / elapsed:F2} " +
                $"process-allocated-B/s={(GC.GetTotalAllocatedBytes() - bytes) / elapsed:F0}");
        }
    }
}
