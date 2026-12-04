using System.Diagnostics;
using System.IO.Pipes;
using DriveBench.Core;
using DriveBench.Host;
using DriveBench.Transport;

internal static class IpcSchedulingChecks
{
    private static void Check(bool pass, string message)
    {
        if (!pass) throw new InvalidOperationException(message);
    }

    internal static async Task RunIsolated()
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(IpcSchedulingChecks).Assembly.Location);
        start.ArgumentList.Add("--ipc-starvation-child");
        using var child = Process.Start(start) ?? throw new IOException("Cannot start IPC contention test");
        try
        {
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Check(child.ExitCode == 0, $"IPC contention test exited with {child.ExitCode}");
        }
        finally { if (!child.HasExited) child.Kill(entireProcessTree: true); }
    }

    // The test coordinator and device writer do not use the pool.
    internal static void Run()
    {
        ThreadPool.GetMinThreads(out int min, out int minIo);
        ThreadPool.GetMaxThreads(out int max, out int maxIo);
        Check(ThreadPool.SetMinThreads(1, minIo) && ThreadPool.SetMaxThreads(1, maxIo),
            "unable to isolate the managed worker pool");
        try
        {
            CheckReader();
            CheckWriter();
            CheckEncoding();
        }
        finally
        {
            ThreadPool.SetMaxThreads(max, maxIo);
            ThreadPool.SetMinThreads(min, minIo);
        }
    }

    private sealed class PoolHold : IDisposable
    {
        private readonly ManualResetEventSlim _entered = new();
        private readonly ManualResetEventSlim _release = new();
        private readonly ManualResetEventSlim _done = new();

        internal PoolHold()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                _entered.Set();
                _release.Wait();
                _done.Set();
            });
            Check(_entered.Wait(3000), "pool hold did not start");
        }

        public void Dispose()
        {
            _release.Set();
            Check(_done.Wait(3000), "pool hold failed to exit");
            _entered.Dispose();
            _release.Dispose();
            _done.Dispose();
        }
    }

    private static void CheckReader()
    {
        var name = "DriveBench-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, inBufferSize: 4096, outBufferSize: 0);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
        var connected = server.WaitForConnectionAsync();
        client.Connect(3000);
        connected.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
        using var stop = new CancellationTokenSource();
        using var loop = new OutputLoop();
        using var applied = new ManualResetEventSlim();
        var reader = HostFrameReader.ReadAsync(server, loop, new LatencyTrace("ipc-test"), name, true, stop.Token);
        var writer = loop.RunAsync(report =>
        {
            if (report.Steering == 73) applied.Set();
        }, _ => true, false, new LatencyTrace("ipc-test"), name, stop.Token);
        try
        {
            using (new PoolHold())
            {
                var write = Task.Factory.StartNew(() =>
                {
                    Send(1, armed: false);
                    Send(2, armed: true);
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                Check(write.Wait(1000), "pipe writes did not complete independently of the managed worker");
                Check(!applied.Wait(35), "async Host reader progressed while its managed worker was held");
            }
            Check(applied.Wait(1000), "reader did not deliver the fresh frame after the worker was released");
            Console.WriteLine("PASS native pipe bytes written with the managed pool held; Host ingress resumes when the worker is released");
        }
        finally
        {
            stop.Cancel();
            try { Task.WhenAll(reader, writer).WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
        }

        void Send(ulong sequence, bool armed)
        {
            long now = Stopwatch.GetTimestamp();
            client.Write(new InputFrame(sequence, now, now + Stopwatch.Frequency / 5, 1, armed,
                armed ? new PadReport(73, 0, 0) : default).Encode());
        }
    }

    private static void CheckWriter()
    {
        using var stream = new WriterStream();
        var bridge = new HostConnection();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var attach = bridge.AttachAsync(stream, timeout.Token);
            Check(stream.Neutral.Wait(1000), "Receiver did not publish startup neutral");
            long now = Stopwatch.GetTimestamp();
            bridge.ObserveStatus(new(now, 0, stream.Epoch, default, LeaseState.Idle, false, true), now);
            attach.GetAwaiter().GetResult();
            using (new PoolHold())
            {
                bridge.Publish(new(73, 0, 0), MonoClock.Us + InputTiming.SourceHoldUs, 1);
                Check(!stream.Movement.Wait(35), "async Receiver pump progressed while its managed worker was held");
            }
            Check(stream.Movement.Wait(1000), "Receiver pump did not send fresh movement after the worker was released");
            Console.WriteLine("PASS Receiver admission can precede pipe-write initiation while the managed worker is held");
        }
        finally { bridge.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    private sealed class WriterStream : MemoryStream
    {
        internal ManualResetEventSlim Neutral { get; } = new();
        internal ManualResetEventSlim Movement { get; } = new();
        internal uint Epoch { get; private set; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var frame = InputFrame.Decode(buffer.Span);
            if (frame.Armed) Movement.Set();
            else { Epoch = frame.Epoch; Neutral.Set(); }
            return ValueTask.CompletedTask;
        }
    }

    private static void CheckEncoding()
    {
        var frame = new InputFrame(42, 100, 200, 12, true, new(907, 6, 255));
        byte[] reusable = Enumerable.Repeat(byte.MaxValue, InputFrame.Size).ToArray();
        frame.Encode(reusable);
        Check(frame.Encode().AsSpan().SequenceEqual(reusable) && InputFrame.Decode(reusable) == frame,
            "reused encoding changed the wire format or failed to clear reserved bytes");
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10_000; i++) { frame.Encode(reusable); GC.KeepAlive(reusable); }
        long reusedBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10_000; i++) GC.KeepAlive(frame.Encode());
        long oldBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(reusedBytes == 0, "reused frame encoding allocated managed memory");
        Console.WriteLine($"PASS 10,000 frame encodes: allocating={oldBytes} bytes, reusable={reusedBytes} bytes");
    }
}
