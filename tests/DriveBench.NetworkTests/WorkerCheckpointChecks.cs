using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using DriveBench.Core;
using DriveBench.Host;
using DriveBench.Transport;
using static DriveBench.Core.HostWorkerCheckpoint;

internal static class WorkerCheckpointChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    public static async Task Run()
    {
        await CheckConcurrentCopies();
        await CheckDeadWriter();
        await CheckAllStallBoundaries();
        await CheckOutputExit();
        CheckFunctionalMailboxOutcomes();
    }

    private static async Task CheckConcurrentCopies()
    {
        using var samplesObserved = new ManualResetEventSlim();
        using var map = MemoryMappedFile.CreateNew(null, Size);
        using var writer = new HostWorkerCheckpoint(map, writer: true);
        using var reader = new HostWorkerCheckpoint(map, writer: false);
        Check(reader.Read(out _) == ReadResult.Missing, "empty checkpoint should be missing");
        const int count = 500_000;
        var producer = Task.Factory.StartNew(() =>
        {
            writer.Start();
            for (int i = 1; i <= count; i++)
            {
                writer.Mark(i % 2 == 0 ? HostWorkerPhase.ReadbackEnter : HostWorkerPhase.WaitReturn);
                if (i == 100 && !samplesObserved.Wait(2_000)) throw new TimeoutException("checkpoint reader did not start");
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        long lastSequence = 0, lastTicks = 0;
        int stable = 0, busy = 0;
        do
        {
            var result = reader.Read(out var phase);
            if (result == ReadResult.Busy) busy++;
            if (result == ReadResult.Missing || result == ReadResult.Busy) continue;
            Check(result == ReadResult.Stable, "invalid concurrent copy");
            Check(phase.Sequence >= lastSequence && phase.Ticks >= lastTicks && phase.LastPublishedTicks == 0 &&
                phase.ProcessId == Environment.ProcessId, "torn checkpoint payload");
            Check(phase.Phase == (phase.Sequence == 1 ? HostWorkerPhase.Started :
                phase.Sequence % 2 == 0 ? HostWorkerPhase.WaitReturn : HostWorkerPhase.ReadbackEnter),
                "phase and revision disagree");
            lastSequence = phase.Sequence;
            lastTicks = phase.Ticks;
            if (++stable == 2) samplesObserved.Set();
        } while (!producer.IsCompleted);
        await producer;
        Check(reader.Read(out var latest) == ReadResult.Stable && latest.Sequence == count + 1,
            "final committed checkpoint unavailable");
        Check(stable > 1, "test did not observe concurrent commits");
        Console.WriteLine($"PASS {count:N0} updates, {stable:N0} stable concurrent reads, {busy:N0} busy reads");
    }

    private static async Task CheckDeadWriter()
    {
        bool windows = OperatingSystem.IsWindows();
        string target = windows ? "DriveBench-" + Guid.NewGuid().ToString("N") : Path.GetTempFileName();
        try
        {
            using var owner = windows ? null : MemoryMappedFile.CreateFromFile(target, FileMode.Open, null, Size);
            using var reader = windows ? TryOpen(target, supervisor: true) ??
                throw new IOException("Could not create named checkpoint map") : new HostWorkerCheckpoint(owner!, writer: false);
            using var replacementMap = MemoryMappedFile.CreateNew(null, Size);
            using var replacement = new HostWorkerCheckpoint(replacementMap, writer: false);
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(WorkerCheckpointChecks).Assembly.Location);
            start.ArgumentList.Add("--worker-checkpoint-child");
            start.ArgumentList.Add(target);
            using var child = Process.Start(start) ?? throw new IOException("Checkpoint child did not start");
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (reader.Read(out _) != ReadResult.Busy && !child.HasExited) await Task.Delay(5, timeout.Token);
                Check(!child.HasExited && reader.Read(out _) == ReadResult.Busy, "child did not reach incomplete copy");
                child.Kill();
                await child.WaitForExitAsync(timeout.Token);
                Check(reader.Read(out _) == ReadResult.Busy,
                    "a terminated child left a checkpoint that looked committed");
                Check(replacement.Read(out _) == ReadResult.Missing, "replacement inherited the dead process slot");
                using var replacementWriter = new HostWorkerCheckpoint(replacementMap, writer: true);
                replacementWriter.Start();
                Check(replacement.Read(out var state) == ReadResult.Stable && state.Sequence == 1 &&
                    state.ProcessId == Environment.ProcessId && reader.Read(out _) == ReadResult.Busy,
                    "replacement and old instance affected each other");
            }
            finally { if (!child.HasExited) child.Kill(entireProcessTree: true); }
        }
        finally { if (!windows) File.Delete(target); }
        Console.WriteLine("PASS forcibly killed process left Busy; replacement slot is independent");
    }

    public static void HalfWrittenChild(string target)
    {
        using var map = OperatingSystem.IsWindows()
            ? MemoryMappedFile.OpenExisting("Local\\" + target + "-worker-phase-v1", MemoryMappedFileRights.ReadWrite)
            : MemoryMappedFile.CreateFromFile(target, FileMode.Open, null, Size);
        using var writer = new HostWorkerCheckpoint(map, writer: true);
        using var raw = map.CreateViewAccessor();
        writer.Start();
        raw.Write(0, 3L);
        raw.Write(8, Stopwatch.GetTimestamp());
        Thread.Sleep(TimeSpan.FromSeconds(10));
    }

    private static async Task CheckAllStallBoundaries()
    {
        // Advance the production Receiver clock input deterministically. Checkpoint writes
        // can continue during expired functional progress and must never renew permission.
        foreach (var phase in Enum.GetValues<HostWorkerPhase>())
        {
            using var map = MemoryMappedFile.CreateNew(null, Size);
            using var writer = new HostWorkerCheckpoint(map, writer: true);
            await using var bridge = new HostConnection();
            var reader = new HostWorkerCheckpoint(map, writer: false);
            using var stop = new CancellationTokenSource();
            using var stream = new QuietOutputStream();
            long initial = Stopwatch.GetTimestamp();
            bridge.ObserveStatus(new(initial, 0, 1, default, LeaseState.Idle, false, true), initial);
            await bridge.AttachAsync(stream, stop.Token, workerCheckpoint: reader);
            long start = Stopwatch.GetTimestamp();
            bridge.ObserveStatus(new(start, 0, 1, default, LeaseState.Idle, false, true), start);
            writer.Start();
            writer.Mark(phase, phase == HostWorkerPhase.CompletionPublishReturn ? start : 0);
            long boundary = start + (long)(Stopwatch.Frequency * .150);
            int faults = 0;
            bridge.Interrupted += _ => faults++;
            Check(!bridge.CheckWatchdog(boundary, start, start), "baseline 150 ms boundary changed");
            Check(bridge.CheckWatchdog(boundary + 1, start, start) &&
                bridge.WatchdogTiming?.Contains($"worker-phase={phase} ") == true &&
                bridge.WatchdogTiming.Contains("worker-seq=2 ") && bridge.WatchdogTiming.Contains("final-mailbox=Unavailable") &&
                !bridge.Ready && faults == 1, $"watchdog did not preserve the {phase} snapshot: {bridge.WatchdogTiming}");
            Check(!bridge.CheckWatchdog(boundary + 2, start, start), "one stall produced multiple faults");
        }
        Console.WriteLine("PASS all 18 simulated stalled boundaries preserve the existing watchdog and final snapshot");
    }

    private static async Task CheckOutputExit()
    {
        foreach (string failure in new[] { "none", "submit", "readback" })
        {
            bool abort = failure != "none";
            using var map = MemoryMappedFile.CreateNew(null, Size);
            using var writer = new HostWorkerCheckpoint(map, writer: true);
            using var reader = new HostWorkerCheckpoint(map, writer: false);
            using var stop = new CancellationTokenSource();
            using var output = new OutputLoop();
            using var probe = new ManualResetEventSlim();
            var run = output.RunAsync(_ =>
            {
                if (failure == "submit") throw new InvalidOperationException("injected backend error");
                probe.Set();
            }, _ => failure == "readback" ? throw new InvalidOperationException("injected backend error") : false,
                false, stop.Token,
                checkpoint: writer);
            if (!abort)
            {
                Check(probe.Wait(3_000), "simulated worker did not begin");
                stop.Cancel();
            }
            try { await run.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (InvalidOperationException ex) when (abort && ex.Message == "injected backend error") { }
            catch (OperationCanceledException) when (!abort) { }
            if (abort) Check(output.Status.CompletedTicks == 0, "exception fabricated a completion");
            var expected = abort ? HostWorkerPhase.WorkerFaulted : HostWorkerPhase.WorkerStopped;
            Check(reader.Read(out var phase) == ReadResult.Stable && phase.Phase == expected,
                "worker terminal path left a misleading pre-call phase");
        }
        Console.WriteLine("PASS production output-loop cancellation and backend exception terminal phases");
    }

    private static void CheckFunctionalMailboxOutcomes()
    {
        using var map = MemoryMappedFile.CreateNew(null, HostStatusMailbox.Size);
        using var mailbox = new HostStatusMailbox(map, ownsMap: false);
        using var raw = map.CreateViewAccessor();
        Check(!mailbox.TryRead(out _, out var empty) && empty == HostStatusMailbox.ReadOutcome.Unavailable, "empty mailbox outcome");
        raw.Write(0, 1);
        Check(!mailbox.TryRead(out _, out var busy) && busy == HostStatusMailbox.ReadOutcome.Busy, "odd revision outcome");
        raw.Write(0, 2);
        Check(!mailbox.TryRead(out _, out var invalid) && invalid == HostStatusMailbox.ReadOutcome.Invalid, "invalid committed data outcome");
        mailbox.Publish(new(1, 0, 1, default, LeaseState.Idle, false, false));
        Check(mailbox.TryRead(out _, out var stable) && stable == HostStatusMailbox.ReadOutcome.Stable, "stable mailbox outcome");
        Console.WriteLine("PASS functional mailbox read outcome classification");
    }

    private sealed class QuietOutputStream : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }
}
