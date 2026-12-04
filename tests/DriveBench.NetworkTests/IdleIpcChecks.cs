using System.Diagnostics;
using System.Threading.Channels;
using DriveBench.Core;
using DriveBench.Transport;

internal static class IdleIpcChecks
{
    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    public static async Task Run()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stream = new TestPipe();
        await using var host = new HostConnection();
        var attach = host.AttachAsync(stream, timeout.Token);
        var first = await stream.Next(timeout.Token);
        var retried = await stream.Next(timeout.Token);
        Check(!first.Armed && retried.Epoch == first.Epoch && retried.Sequence > first.Sequence && !host.Ready,
            "startup must send and retry neutral before readiness");
        long good = Ack(host, first.Epoch, default, LeaseState.Idle);
        await attach;
        await AssertQuiet(stream, host, first.Epoch, timeout.Token);
        Check(host.CanArm, "completed neutral did not preserve readiness");

        host.Disarm();
        var stop = await stream.NextEpoch(first.Epoch, timeout.Token);
        Check(!stop.Armed && stop.Report.IsNeutral, "Stop did not send an immediate new neutral epoch");
        Ack(host, first.Epoch, default, LeaseState.Idle);
        var retry = await stream.NextEpoch(first.Epoch, timeout.Token);
        Check(retry.Epoch == stop.Epoch && !host.CanArm, "retired epoch suppressed neutral retry");
        host.ObserveStatus(new(good, 0, stop.Epoch, default, LeaseState.Idle, false, true), Stopwatch.GetTimestamp());
        Ack(host, stop.Epoch, new(1, 0, 0), LeaseState.Idle);
        await stream.NextEpoch(first.Epoch, timeout.Token);
        Ack(host, stop.Epoch, default, LeaseState.Idle);
        await AssertQuiet(stream, host, stop.Epoch, timeout.Token);
        Ack(host, first.Epoch, default, LeaseState.Idle);
        var resumedRetry = await stream.Next(timeout.Token);
        Check(resumedRetry.Epoch == stop.Epoch && !resumedRetry.Armed,
            "losing current neutral acknowledgment did not wake the parked sender");
        Ack(host, stop.Epoch, default, LeaseState.Idle);
        await AssertQuiet(stream, host, stop.Epoch, timeout.Token);

        long deadline = MonoClock.Us + InputTiming.SourceHoldUs;
        var report = new PadReport(1500, 0, 17);
        host.Publish(report, deadline, 1);
        var movement = await stream.Next(timeout.Token);
        Check(movement.Armed && movement.Report == report && movement.Epoch == stop.Epoch && movement.DeadlineTicks <= MonoClock.Ticks(deadline),
            "fresh input after idle did not keep its original lease");
        stream.HoldNextWrite();
        host.Publish(new(-1500, 9, 0), deadline, 2);
        var pending = await stream.Next(timeout.Token);
        Check(stream.WriteHeld && pending.Armed && pending.Report.Brake == 9, "partial write injection did not engage");
        var heldBytes = stream.HeldBuffer.ToArray();
        host.Disarm();
        Ack(host, stop.Epoch, default, LeaseState.Idle);
        Check(stream.HeldBuffer.Span.SequenceEqual(heldBytes), "pending pipe write buffer was mutated");
        Check(!host.CanArm && !stream.Frames.Reader.TryRead(out _), "parallel write or early neutral acknowledgment");
        stream.ReleaseWrite();
        var afterStop = await stream.NextEpoch(stop.Epoch, timeout.Token);
        Check(!afterStop.Armed && afterStop.Report.IsNeutral, "stale movement followed an in-flight write after Stop");
        Ack(host, afterStop.Epoch, default, LeaseState.Idle);
        await AssertQuiet(stream, host, afterStop.Epoch, timeout.Token);

        await CheckUnsubmittedRevocation(host, stream, afterStop.Epoch, timeout.Token);

        // Leave the pump parked and the reverse reader pending, exactly as at steady-state idle.
        var interrupted = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Interrupted += reason => interrupted.TrySetResult(reason);
        stream.PeerClosed();
        string reason = await interrupted.Task.WaitAsync(timeout.Token);
        Check(reason.Contains("disconnected") && !host.Ready, "quiet sender masked a peer disconnect");
        using var replacementPipe = new TestPipe();
        await using var replacement = new HostConnection();
        var replacementAttach = replacement.AttachAsync(replacementPipe, timeout.Token);
        var replacementNeutral = await replacementPipe.Next(timeout.Token);
        Ack(host, replacementNeutral.Epoch, default, LeaseState.Idle); // Retired instance, colliding epoch.
        await replacementPipe.Next(timeout.Token);
        Check(!host.Ready && !replacement.Ready, "retired acknowledgment resurrected Host or leaked to replacement");
        Ack(replacement, replacementNeutral.Epoch, default, LeaseState.Idle);
        await replacementAttach;
        await AssertQuiet(replacementPipe, replacement, replacementNeutral.Epoch, timeout.Token);
        replacementPipe.HoldNextWrite();
        replacement.Disarm();
        var finalNeutral = await replacementPipe.NextEpoch(replacementNeutral.Epoch, timeout.Token);
        Check(!finalNeutral.Armed && replacementPipe.WriteHeld, "shutdown write injection did not engage");
        await replacement.DisposeAsync().AsTask().WaitAsync(timeout.Token);
        Check(replacementPipe.WriteCancelled && !replacement.Ready, "shutdown did not cancel the held write");
        Console.WriteLine("PASS current neutral, retries, delayed/duplicate/stale acknowledgments, fresh wake, partial pending write, Stop, parked EOF, replacement and shutdown");
    }

    private static async Task CheckUnsubmittedRevocation(HostConnection host, TestPipe stream,
        uint epoch, CancellationToken token)
    {
        using var release = new ManualResetEventSlim();
        var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.BeforeIpcWriteForTest = frame =>
        {
            if (!frame.Armed) return;
            prepared.TrySetResult();
            release.Wait(token);
        };
        try
        {
            host.Publish(new PadReport(33, 0, 40), MonoClock.Us + InputTiming.SourceHoldUs, 77);
            await prepared.Task.WaitAsync(token);
            host.Disarm();
        }
        finally { release.Set(); }
        InputFrame next = await stream.Next(token);
        host.BeforeIpcWriteForTest = null;
        Check(!next.Armed && next.Epoch > epoch && next.Report.IsNeutral,
            "revoked movement escaped to IPC before the new neutral epoch");
        Ack(host, next.Epoch, default, LeaseState.Idle);
        await AssertQuiet(stream, host, next.Epoch, token);
        Console.WriteLine("PASS pre-write revocation discards the private movement frame before pipe I/O");
    }

    public static async Task FailureOrdering()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stream = new TestPipe();
        await using var host = new HostConnection();
        var attaching = host.AttachAsync(stream, timeout.Token);
        var neutral = await stream.Next(timeout.Token);
        long completed = Ack(host, neutral.Epoch, default, LeaseState.Idle);
        await attaching;
        stream.HoldNextWrite();
        host.Publish(new PadReport(1, 0, 0), MonoClock.Us + InputTiming.SourceHoldUs, 1);
        InputFrame frame;
        do { frame = await stream.Next(timeout.Token); } while (!frame.Armed);
        using var releaseDiagnostics = new ManualResetEventSlim();
        var collecting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.TestPreserveFailure = () =>
        {
            collecting.TrySetResult();
            releaseDiagnostics.Wait(timeout.Token);
            throw new IOException("Injected diagnostic failure after retirement");
        };
        int interruptions = 0;
        host.Interrupted += _ => Interlocked.Increment(ref interruptions);
        try
        {
            long now = completed + Stopwatch.Frequency / 5;
            Check(host.CheckWatchdog(now, completed, completed), "watchdog did not retire stale output");
            await collecting.Task.WaitAsync(timeout.Token);
            Check(!host.Ready && interruptions == 1 && stream.Closed, "diagnostics ran before revocation and pipe closure");
            host.ObserveStatus(new(now + 1, frame.Sequence, neutral.Epoch, frame.Report, LeaseState.Armed, false, true), now + 1);
            Check(!host.CheckWatchdog(now + 2, completed, now) && !host.Ready && interruptions == 1,
                "late progress or pipe failure duplicated or reversed retirement");
            await host.DisposeAsync().AsTask().WaitAsync(timeout.Token);
            Check(stream.WriteCancelled, "blocked IPC did not cancel while diagnostics were held");
        }
        finally { releaseDiagnostics.Set(); }
        Console.WriteLine("PASS watchdog revokes the owner and closes blocked IPC before diagnostic work; throwing diagnostics cannot hold retirement");
    }

    private static long Ack(HostConnection host, uint epoch, PadReport report, LeaseState state)
    {
        long now = Stopwatch.GetTimestamp();
        host.ObserveStatus(new(now, 0, epoch, report, state, false, true), now);
        return now;
    }

    private static async Task AssertQuiet(TestPipe stream, HostConnection host, uint epoch, CancellationToken token)
    {
        // Let a retry already being written finish, then exercise several former retry periods.
        await Task.Delay(24, token);
        while (stream.Frames.Reader.TryRead(out var queued))
            Check(!queued.Armed && queued.Epoch == epoch, "unexpected in-flight frame");
        for (int i = 0; i < 3; i++)
        {
            Ack(host, epoch, default, LeaseState.Idle);
            await Task.Delay(23, token);
        }
        Check(!stream.Frames.Reader.TryRead(out _), "acknowledged idle kept sending neutral traffic");
    }

    private sealed class TestPipe : MemoryStream
    {
        public readonly Channel<InputFrame> Frames = Channel.CreateUnbounded<InputFrame>();
        private readonly TaskCompletionSource _eof = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource? _hold;
        public bool WriteCancelled { get; private set; }
        public bool Closed { get; private set; }
        protected override void Dispose(bool disposing)
        {
            Closed = true;
            base.Dispose(disposing);
        }
        public ReadOnlyMemory<byte> HeldBuffer { get; private set; }
        public bool WriteHeld => Volatile.Read(ref _hold) != null;
        public void HoldNextWrite() => Volatile.Write(ref _hold, new(TaskCreationOptions.RunContinuationsAsynchronously));
        public void ReleaseWrite() => Interlocked.Exchange(ref _hold, null)?.TrySetResult();
        public void PeerClosed() => _eof.TrySetResult();
        public ValueTask<InputFrame> Next(CancellationToken token) => Frames.Reader.ReadAsync(token);
        public async Task<InputFrame> NextEpoch(uint previous, CancellationToken token)
        {
            InputFrame frame;
            do { frame = await Next(token); } while (frame.Epoch == previous);
            return frame;
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            await _eof.Task.WaitAsync(token);
            return 0;
        }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            var hold = Volatile.Read(ref _hold);
            if (hold != null) HeldBuffer = buffer;
            Frames.Writer.TryWrite(InputFrame.Decode(buffer.Span));
            if (hold == null) return;
            try { await hold.Task.WaitAsync(token); }
            catch (OperationCanceledException) { WriteCancelled = true; throw; }
        }
    }
}
