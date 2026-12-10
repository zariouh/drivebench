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
        cadence.Invalidate(1, paused: true);
        static FeedbackCadence.Candidate Candidate(ulong sequence, long at, bool neutral = false, bool accepted = true,
            uint epoch = 1) => new(sequence, epoch, at - 10_000, at - 100, at, accepted, neutral);
        Check(cadence.Offer(Candidate(1, start), out bool coalesced) && !coalesced, "first status must wake");
        var first = cadence.Peek(start, out long due, out _);
        Check(first.Sequence == 1 && due == start, "initial ordinary deadline");
        cadence.Take(first);
        cadence.StartAttempt(first, start);
        cadence.Offer(Candidate(2, start + 10_000, accepted: false), out _);
        Check(!cadence.Offer(Candidate(3, start + 11_000, accepted: false), out coalesced) && coalesced,
            "latest ordinary replaced pending status");
        var rejected = cadence.Peek(start + 11_000, out due, out _);
        Check(rejected.Sequence == 3 && !rejected.Accepted && rejected.SentUs == start + 1_000 &&
            due == start + 25_000, "status policy or exact rejection echo");

        Check(cadence.Offer(Candidate(4, start + 12_000, neutral: true), out _), "new neutral must wake");
        cadence.Offer(Candidate(5, start + 13_000, accepted: false), out _);
        cadence.Offer(Candidate(6, start + 14_000, neutral: true), out _);
        var proof = cadence.Peek(start + 14_000, out due, out _);
        Check(proof.Sequence == 6 && proof.Neutral && proof.Accepted && proof.AdmittedUs == start + 13_900 &&
            due == start + 14_000, "ordinary rejection must never consume the neutral slot");
        Check(cadence.Take(proof), "older ordinary observation did not retire with proof");
        cadence.StartAttempt(proof, start + 14_000);
        cadence.Offer(Candidate(7, start + 15_000, neutral: true), out _);
        proof = cadence.Peek(start + 70_000, out due, out _);
        Check(due == start + 39_000, "neutral deadline must follow the last actual attempt");
        cadence.Take(proof);
        cadence.StartAttempt(proof, start + 70_000);
        cadence.Offer(Candidate(8, start + 71_000), out _);
        cadence.Peek(start + 71_000, out due, out _);
        Check(due == start + 95_000, "late attempt repaid a missed slot");
        cadence.Offer(Candidate(9, start + 72_000, neutral: true), out _);
        Check(cadence.Invalidate(2, paused: true) == 2 && cadence.Peek(start, out _, out _).Sequence == 0,
            "previous epoch retained pending candidates");
        cadence.Offer(Candidate(10, start + 90_000, neutral: true, epoch: 2), out _);
        Check(cadence.Peek(start + 240_000, out _, out bool expired).Sequence == 0 && expired,
            "stale proof selected");
        Console.WriteLine("PASS one 25 ms scheduler, protected neutral slot, latest coalescing, exact echo, expiry, epoch and no catch-up");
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
