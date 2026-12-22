using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.IO.Pipes;
using System.Runtime.Versioning;
using DriveBench.Core;
using DriveBench.Host;
using DriveBench.Transport;

[SupportedOSPlatform("windows")]
internal static class DedicatedIpcChecks
{
    internal static async Task RunIsolated()
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(DedicatedIpcChecks).Assembly.Location);
        start.ArgumentList.Add("--ipc-phase2-child");
        using var child = Process.Start(start) ?? throw new IOException("Cannot start dedicated IPC test");
        try
        {
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(40));
            Check(child.ExitCode == 0, $"IPC {IpcExecution.Mode} failed with {child.ExitCode}");
        }
        finally { if (!child.HasExited) child.Kill(entireProcessTree: true); }
    }

    internal static void Run()
    {
        using var pipes = new PipePair();
        using var stop = new CancellationTokenSource();
        using var output = new OutputLoop();
        using var map = MemoryMappedFile.CreateNew(null, HostStatusMailbox.Size);
        using var status = new HostStatusMailbox(map, ownsMap: false);
        var bridge = new HostConnection();
        int target = 0;
        using var targetSeen = new ManualResetEventSlim();
        string instance = pipes.Name;
        var worker = output.RunAsync(_ => { }, report =>
        {
            if (report.Steering > 0)
            {
                if (report.Steering == Volatile.Read(ref target)) targetSeen.Set();
            }
            return true;
        }, false, stop.Token, completedStatus: status);

        void Read()
        {
            try { HostFrameReader.ReadDedicated(pipes.Server, output, true, stop.Token); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        }

        async Task ReadAsync()
        {
            try { await HostFrameReader.ReadAsync(pipes.Server, output, true, stop.Token); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        }

        Task reader = IpcExecution.DedicatedReader
            ? Task.Factory.StartNew(Read, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
            : Task.Run(ReadAsync);
        try
        {
            bridge.AttachAsync(pipes.Client, stop.Token, instance, new HostStatusMailbox(map, ownsMap: false))
                .WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
            WaitFor(() => bridge.CanArm, "new neutral epoch");
            Volatile.Write(ref target, 500);
            targetSeen.Reset();
            bool progressedWhileStarved, wroteWhileStarved;
            using var pipeWrite = new ManualResetEventSlim();
            bridge.AfterIpcWriteForTest = frame => { if (frame.Report.Steering == 500) pipeWrite.Set(); };
            using (new PoolHold())
            {
                Publish(500);
                progressedWhileStarved = targetSeen.Wait(60);
                wroteWhileStarved = pipeWrite.IsSet || progressedWhileStarved;
            }
            Check(targetSeen.Wait(1000) && pipeWrite.Wait(1000), "movement failed to reach the controller after pool release");
            bridge.AfterIpcWriteForTest = null;
            Check(!IpcExecution.DedicatedWriter || wroteWhileStarved, "dedicated writer depended on the blocked managed worker");
            Check(progressedWhileStarved, "dedicated reader and writer depended on the blocked managed worker");
            Console.WriteLine($"IPC {IpcExecution.Mode} pool-hold-write={wroteWhileStarved} pool-hold-output={progressedWhileStarved}");

            // Drive the same production pump through a burst and require timely new-epoch
            // neutral plus expiry with no stale reactivation.
            for (short i = 600; i < 700; i++) Publish(i);
            WaitFor(() => output.Status.Report.Steering == 699, "latest movement after a burst");
            long priorEpoch = bridge.Status.Epoch;
            bridge.Disarm();
            WaitFor(() => bridge.CanArm && bridge.Status.Epoch > priorEpoch && output.Status.Report.IsNeutral, "neutral after Disarm");
            bridge.PulseGameButton(MonoClock.Us + 80_000);
            WaitFor(() => output.Status.Report.Start, "Start/Menu press");
            WaitFor(() => !output.Status.Report.Start, "Start/Menu release");
            long deadline = MonoClock.Us + 90_000;
            bridge.Publish(new(700, 0, 17), deadline, 700);
            WaitFor(() => output.Status.Report.Steering == 700, "fresh absolute lease");
            WaitFor(() => bridge.CanArm && output.Status.Report.IsNeutral && MonoClock.Us >= deadline, "source expiry");
            Console.WriteLine($"PASS IPC {IpcExecution.Mode} coalesces movement, enforces epoch neutral and expiry, and delivers Start/Menu");
        }
        finally
        {
            bridge.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
            stop.Cancel();
            try { Task.WhenAll(worker, reader).WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
        }

        CheckIndependentReader(true);
        CheckBlockedIo(write: false);
        CheckBlockedIo(write: true);

        void Publish(short steering)
        {
            bridge.Publish(new(steering, 0, 44), MonoClock.Us + InputTiming.SourceHoldUs, (ulong)steering);
        }
    }

    private static void CheckIndependentReader(bool dedicated)
    {
        using var pipes = new PipePair();
        using var stop = new CancellationTokenSource();
        using var output = new OutputLoop();
        using var sent = new NativePipeIo(pipes.Client, stop.Token);
        using var applied = new ManualResetEventSlim();
        long atOutput = 0;
        var worker = output.RunAsync(report =>
        {
            if (report.Steering != 81) return;
            Interlocked.CompareExchange(ref atOutput, Stopwatch.GetTimestamp(), 0);
            applied.Set();
        },
            _ => true, false, stop.Token);
        var reader = dedicated
            ? Task.Factory.StartNew(() => HostFrameReader.ReadDedicated(pipes.Server, output, true, stop.Token),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
            : Task.Run(() => HostFrameReader.ReadAsync(pipes.Server, output, true, stop.Token));
        try
        {
            long now = Stopwatch.GetTimestamp();
            sent.Write(new InputFrame(1, now, now + Stopwatch.Frequency / 5, 1, false, default).Encode());
            WaitFor(() => output.Status.Epoch == 1, "reader neutral handshake");
            bool immediate;
            long issued;
            using (new PoolHold())
            {
                issued = Stopwatch.GetTimestamp();
                sent.Write(new InputFrame(2, issued, issued + Stopwatch.Frequency / 5, 1, true, new(81, 0, 17)).Encode());
                immediate = applied.Wait(60);
            }
            Check(applied.Wait(1000), "reader did not apply frame after releasing the pool");
            Check(!dedicated || immediate, "dedicated Host reader depended on a managed pool worker");
            Console.WriteLine($"IPC {(dedicated ? "reader" : "async")} isolated-reader-pool-hold-output={immediate} publish-to-output-ms={Stopwatch.GetElapsedTime(issued, Interlocked.Read(ref atOutput)).TotalMilliseconds:F3}");
        }
        finally
        {
            stop.Cancel();
            try { Task.WhenAll(worker, reader).WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
        }
    }

    private static void CheckBlockedIo(bool write)
    {
        using var pipes = new PipePair();
        using var cancel = new CancellationTokenSource();
        using var entered = new ManualResetEventSlim();
        var blocking = Task.Factory.StartNew(() =>
        {
            using var native = new NativePipeIo(write ? pipes.Client : pipes.Server, cancel.Token);
            entered.Set();
            if (write) native.Write(new byte[1_048_576]);
            else native.ReadExactly(new byte[InputFrame.Size]);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Check(entered.Wait(1000), "native operation did not start");
        Check(!blocking.Wait(40), "test did not hold native I/O pending");
        cancel.Cancel();
        try
        {
            blocking.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            throw new InvalidOperationException("blocked native I/O completed without cancellation");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        Console.WriteLine($"PASS native {(write ? "backpressured write" : "pending read")} cancels and drains");
    }

    private static void WaitFor(Func<bool> ready, string phase)
    {
        var timeout = Stopwatch.StartNew();
        while (!ready() && timeout.Elapsed < TimeSpan.FromSeconds(3)) Thread.Sleep(1);
        Check(ready(), phase);
    }

    private static void Check(bool pass, string message)
    {
        if (!pass) throw new InvalidOperationException(message);
    }

    private sealed class PipePair : IDisposable
    {
        internal string Name { get; } = "DriveBench-" + Guid.NewGuid().ToString("N");
        internal NamedPipeServerStream Server { get; }
        internal NamedPipeClientStream Client { get; }

        internal PipePair()
        {
            const PipeOptions flags = PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous;
            Server = new(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, flags, 4096, 4096);
            Client = new(".", Name, PipeDirection.InOut, flags);
            var accept = Server.WaitForConnectionAsync();
            Client.Connect(3000);
            accept.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
        }

        public void Dispose() { Client.Dispose(); Server.Dispose(); }
    }

    private sealed class PoolHold : IDisposable
    {
        private readonly int _max, _maxIo, _min, _minIo;
        private readonly ManualResetEventSlim _release = new();
        private readonly ManualResetEventSlim _done = new();

        internal PoolHold()
        {
            ThreadPool.GetMaxThreads(out _max, out _maxIo);
            ThreadPool.GetMinThreads(out _min, out _minIo);
            Check(ThreadPool.SetMinThreads(1, _minIo) && ThreadPool.SetMaxThreads(1, _maxIo), "cannot isolate worker pool");
            using var entered = new ManualResetEventSlim();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                entered.Set();
                _release.Wait();
                _done.Set();
            });
            Check(entered.Wait(3000), "worker pool hold did not start");
        }

        public void Dispose()
        {
            _release.Set();
            Check(_done.Wait(3000), "worker pool hold did not exit");
            ThreadPool.SetMaxThreads(_max, _maxIo);
            ThreadPool.SetMinThreads(_min, _minIo);
            _release.Dispose();
            _done.Dispose();
        }
    }
}
