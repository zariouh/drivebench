using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Net;
using System.Net.Sockets;
using DriveBench.Core;
using DriveBench.Host;
using DriveBench.Transport;

internal static partial class StatusDeliveryChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    public static async Task Run(bool checkpointEnabled = true)
    {
        await CheckCoherentCopies();
        await CheckNativeMailbox();
        await using (var legacy = await Fixture.Connect(false, useMailbox: false))
        {
            legacy.Reverse.Block();
            await legacy.Wait(() => legacy.Reverse.WriteEntered, "legacy status write blocked");
            await legacy.Wait(() => !legacy.Bridge.Ready, "legacy watchdog trip");
            double backendAgeMs = (Stopwatch.GetTimestamp() - legacy.Output.Status.CompletedTicks) *
                (1000d / Stopwatch.Frequency);
            Check(backendAgeMs < 150, "reproduction requires recent completed backend work");
            Console.WriteLine($"PASS reproduced pipe-only watchdog trip with completed backend age {backendAgeMs:F1} ms; {legacy.Bridge.WatchdogTiming}");
        }
        foreach (bool precise in new[] { false, true })
        {
            await using (var host = await Fixture.Connect(precise, blockedStatus: true, checkpointEnabled: checkpointEnabled))
            {
                await host.Wait(() => host.Reverse.WriteEntered, "first reverse write blocked");
                await Task.Delay(450);
                Check(host.Bridge.CanArm && host.Bridge.Ready && host.Output.Status.CompletedTicks > 0,
                    "healthy idle output failed because its status write was blocked");
                Check(host.Bridge.Identity.Contains("completion-source=shared-report"), "mailbox not observed");
                await SendTraffic(host);
                host.Reverse.Release();
                host.Bridge.Disarm();
                await host.Wait(() => host.Bridge.CanArm && host.Output.Status.Report.IsNeutral, "Stop neutral ack");
            }
            await using (var host = await Fixture.Connect(precise, pauseStatus: true, checkpointEnabled: checkpointEnabled))
            {
                await Task.Delay(450);
                Check(host.Bridge.CanArm, "unscheduled status publisher prevented startup");
                host.Bridge.Publish(new(12000, 0, 255), MonoClock.Us + 170_000, 1);
                await host.Wait(() => host.Output.Status.Report.Throttle == 255, "held input before IPC block");
                host.Forward.Block();
                host.Bridge.Publish(new(-12000, 255, 0), MonoClock.Us + 170_000, 2);
                await host.Wait(() => host.Forward.WriteEntered, "input pipe write blocked");
                await host.Wait(() => host.Output.Status.State == LeaseState.Expired, "original source expires in host");
                Check(host.Output.Status.Report.IsNeutral && host.Bridge.Ready && !host.Bridge.CanArm,
                    "live backend masked expired source or granted a missing neutral epoch");
                host.Forward.Release();
                await host.Wait(() => host.Bridge.CanArm, "fresh neutral epoch after IPC unblocked");
                Check(host.Output.Status.Report.IsNeutral, "old blocked movement replayed after expiry");
                host.Bridge.Publish(new(1000, 0, 80), MonoClock.Us + 170_000, 3);
                await host.Wait(() => host.Output.Status.Report.Throttle == 80, "new input after acknowledged neutral");
            }
            foreach (bool readback in new[] { false, true })
            {
                await using var host = await Fixture.Connect(precise, checkpointEnabled: checkpointEnabled);
                host.StallReadback = readback;
                host.StallOutput = true;
                host.Bridge.Publish(new(2000, 0, 200), MonoClock.Us + 170_000, 1);
                try
                {
                    await host.Wait(() => host.Stalled.IsSet, "backend entered stall");
                    await host.Wait(() => host.Interrupted, "real backend stall trips watchdog");
                    Check(host.Bridge.WatchdogTiming?.Contains("completion-source=shared-report") == true,
                        "watchdog did not use actual completed output");
                    Check(!checkpointEnabled || host.Bridge.WatchdogTiming?.Contains(
                        $"worker-phase={(readback ? HostWorkerPhase.ReadbackEnter : HostWorkerPhase.BackendSubmitEnter)} ") == true,
                        $"watchdog did not capture the blocked worker boundary: {host.Bridge.WatchdogTiming}");
                }
                finally { host.ReleaseStall.Set(); }
            }
            await using (var idle = await Fixture.Connect(precise, checkpointEnabled: checkpointEnabled))
            {
                idle.StallIdle = true;
                idle.StallOutput = true;
                try
                {
                    await idle.Wait(() => idle.Stalled.IsSet, "idle probe entered stalled backend");
                    long framesAtStall = Interlocked.Read(ref idle.FramesAtStall);
                    // Send a meaningful neutral transition rather than relying on duplicate idle traffic.
                    idle.Bridge.Disarm();
                    await idle.Wait(() => Interlocked.Read(ref idle.FramesRead) > framesAtStall,
                        "idle input reader did not progress while backend was blocked");
                    await idle.Wait(() => idle.Interrupted, "stalled idle backend trips watchdog");
                    Check(framesAtStall > 0 && Interlocked.Read(ref idle.FramesRead) > framesAtStall,
                        "idle input reader did not progress while backend was blocked");
                    Check(idle.Bridge.WatchdogTiming?.Contains("completion-source=shared-report") == true,
                        "idle stall did not use completed-output watchdog");
                    Check(!checkpointEnabled || idle.Bridge.WatchdogTiming?.Contains("worker-phase=BackendSubmitEnter ") == true,
                        $"watchdog did not capture the stalled idle submission: {idle.Bridge.WatchdogTiming}");
                    Console.WriteLine($"PASS no-phone idle probe stalled despite a fresh neutral transition: {idle.Bridge.WatchdogTiming}");
                }
                finally { idle.ReleaseStall.Set(); }
            }
            await ReconnectWithSharedStatus(precise, checkpointEnabled);
            Console.WriteLine($"PASS checkpoint-enabled={checkpointEnabled}, requested-precise={precise}: idle startup, blocked status, paused writer, 60Hz input, blocked input expiry, Stop, and submit/readback stalls");
        }
    }

    private static async Task ReconnectWithSharedStatus(bool precise, bool checkpointEnabled)
    {
        await using var host = await Fixture.Connect(precise, blockedStatus: true, checkpointEnabled: checkpointEnabled);
        await using var receiver = new RemoteReceiver(host.Bridge);
        host.Bridge.Interrupted += reason => receiver.OutputHostInterrupted(host.Bridge, reason, host.Bridge.Identity);
        receiver.Start(IPAddress.Loopback, 0, 0);
        string token = receiver.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
        for (int cycle = 0; cycle < 10; cycle++)
        {
            await using var phone = await TestPhone.Connect(receiver, token, resume: cycle != 0);
            token = phone.Credential;
            phone.SendPeriodUs = 16_667;
            await phone.Wait(() => phone.Ready && receiver.View.Sync && phone.NeutralFeedback, "mailbox reconnect ready");
            Check(!receiver.View.Armed && host.Output.Status.Report.IsNeutral, "reconnect armed without Resume");
            phone.Arm();
            await phone.Wait(() => receiver.View.Armed && phone.Armed, "manual Resume on mailbox connection");
            phone.Throttle = 65535;
            await phone.Wait(() => host.Output.Status.Report.Throttle == 255, "fresh controls reach mailbox host");
            phone.Stop();
            await phone.Wait(() => !receiver.View.Armed && host.Output.Status.Report.IsNeutral, "Stop releases mailbox host");
            await phone.Close();
            await phone.Wait(() => !receiver.View.Connected && host.Bridge.CanArm, "new neutral epoch before next reconnect");
            await TestPhone.WaitForReceiverControlWorkers(receiver);
        }
        Console.WriteLine($"PASS ten authenticated reconnects with blocked reverse status and requested-precise={precise}");
    }

    private static async Task SendTraffic(Fixture host)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromTicks(166_667));
        for (ulong sequence = 1; sequence <= 60; sequence++)
        {
            await timer.WaitForNextTickAsync();
            byte brake = sequence % 2 == 0 ? (byte)128 : (byte)0;
            byte throttle = sequence % 2 == 0 ? (byte)0 : (byte)220;
            host.Bridge.Publish(new((short)sequence, brake, throttle), MonoClock.Us + 180_000, sequence);
        }
        await host.Wait(() => host.Bridge.AppliedNetworkSequence == 60, "latest 60Hz input applied");
        Check(host.Output.Status.Report == new PadReport(60, 128, 0), "pedal or steering state changed");
    }

    private static async Task CheckCoherentCopies()
    {
        using var map = MemoryMappedFile.CreateNew(null, HostStatusMailbox.Size);
        using var writer = new HostStatusMailbox(map, ownsMap: false);
        using var reader = new HostStatusMailbox(map, ownsMap: false);
        Check(!reader.TryRead(out _), "empty mailbox was treated as completion");
        var first = new HostStatus(12345678, 42, 7, new(123, 0, 99), LeaseState.Armed, true, false);
        writer.Publish(first);
        Check(reader.TryRead(out var actual) && actual == first, "initial completed report did not roundtrip");
        byte[] reused = Enumerable.Repeat((byte)255, HostStatus.Size).ToArray();
        first.Encode(reused);
        Check(HostStatus.Decode(reused) == first && reused[7] == 0 && reused[32..].All(x => x == 0),
            "status encoding changed reserved bytes");
        Check(reused.SequenceEqual(Convert.FromHexString(
            "44425331010100004e61bc00000000002a00000000000000070000007b0000630000000000000000")),
            "status encoding differs from the pre-existing 40-byte format");
        for (int i = 0; i < 20; i++) { writer.Publish(first); reader.TryRead(out _); }
        long allocatedAt = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) { writer.Publish(first); reader.TryRead(out _); }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedAt;
        Check(allocated == 0, "completed-status copies allocate after warm-up");
        var copying = Task.Run(() =>
        {
            for (int i = 1; i <= 50_000; i++)
                writer.Publish(new HostStatus(i, (ulong)i, (uint)i, new((short)(i % 30000), 0, (byte)(i % 256)),
                    LeaseState.Armed, true, false)
                {
                    Verification = new(VerificationKind.Mismatch, i % 4,
                        Observed: new(0x0010, 0, (byte)(i % 256), 0, 0, 0, 0, (uint)i))
                });
        });
        int read = 0;
        while (!copying.IsCompleted)
        {
            if (reader.TryRead(out var status) && status.CompletedTicks != first.CompletedTicks)
            {
                Check(status.CompletedTicks == (long)status.AppliedSequence && status.Epoch == status.AppliedSequence &&
                    status.Report.Steering == status.CompletedTicks % 30000 && status.Report.Throttle == status.CompletedTicks % 256 &&
                    status.Verification.Kind == VerificationKind.Mismatch &&
                    status.Verification.PlayerIndex == status.CompletedTicks % 4 &&
                    status.Verification.Observed is { Buttons: 0x0010 } observed &&
                    observed.PacketNumber == status.AppliedSequence,
                    "torn completed report");
                read++;
            }
        }
        await copying;
        Check(reader.TryRead(out var last) && last.AppliedSequence == 50_000, "latest report lost");
        using var view = map.CreateViewAccessor();
        view.Write(0, 1); // A writer stopped partway through a copy.
        Check(!reader.TryRead(out _), "incomplete revision accepted");
        Console.WriteLine($"PASS 50,000 coherent completed-status publications, {read} concurrent reads, incomplete-copy rejection, and zero allocations across 1,000 warmed copies");
    }

    private static async Task CheckNativeMailbox()
    {
        if (!OperatingSystem.IsWindows())
        {
            Check(HostStatusMailbox.TryOpen("DriveBench-unsupported", true) == null, "platform fallback failed");
            Console.WriteLine("PASS unsupported-platform fallback; native cross-process check requires Windows");
            return;
        }
        string name = "DriveBench-" + Guid.NewGuid().ToString("N");
        using var reader = HostStatusMailbox.TryOpen(name, true)
            ?? throw new IOException("Could not create native status mailbox");
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(StatusDeliveryChecks).Assembly.Location);
        start.ArgumentList.Add("--status-mailbox-child");
        start.ArgumentList.Add(name);
        using var process = Process.Start(start) ?? throw new IOException("Could not start mailbox child");
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Check(process.ExitCode == 0 && reader.TryRead(out var value) &&
                value.Epoch == 7 && value.AppliedSequence == 42 &&
                value.Verification is { Kind: VerificationKind.ReadUnavailable, PlayerIndex: 2, Error: 1167, Observed: null },
                "cross-process completed report or verification missing");
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        Console.WriteLine("PASS native Windows completed-report mailbox across real processes");
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly MemoryMappedFile _map = MemoryMappedFile.CreateNew(null, HostStatusMailbox.Size);
        private readonly HostStatusMailbox _writer;
        private readonly MemoryMappedFile? _checkpointMap;
        private readonly HostWorkerCheckpoint? _checkpointWriter;
        private readonly TcpClient _client, _server;
        private readonly Task[] _tasks;
        public readonly HostConnection Bridge = new();
        public readonly OutputLoop Output;
        public readonly BlockingStream Forward, Reverse;
        public readonly ManualResetEventSlim Stalled = new(), ReleaseStall = new();
        public volatile bool StallOutput, StallReadback, StallIdle;
        public volatile bool Interrupted;
        public long FramesRead, FramesAtStall;
        public Action<InputFrame>? OnFrame;
        public Action<PadReport>? OnReadback;

        private Fixture(TcpClient client, TcpClient server, bool precise, bool blockedStatus, bool pauseStatus, bool checkpointEnabled)
        {
            _client = client; _server = server;
            Bridge.Interrupted += _ => Interrupted = true;
            _writer = new(_map, ownsMap: false);
            if (checkpointEnabled)
            {
                _checkpointMap = MemoryMappedFile.CreateNew(null, HostWorkerCheckpoint.Size);
                _checkpointWriter = new(_checkpointMap, writer: true);
            }
            Output = new(precise);
            Forward = new(client.GetStream());
            Reverse = new(server.GetStream());
            if (blockedStatus) Reverse.Block();
            _tasks = [Task.Run(Read), Task.Run(() => Status(pauseStatus)),
                Task.Run(() => Output.RunAsync(report =>
                {
                    if (StallOutput && !StallReadback && (StallIdle || !report.IsNeutral)) Stall();
                }, report =>
                {
                    if (StallOutput && StallReadback && !report.IsNeutral) Stall();
                    OnReadback?.Invoke(report);
                    return true;
                }, false, new LatencyTrace("host"), "DriveBench-status-check", _stop.Token,
                    completedStatus: _writer, checkpoint: _checkpointWriter))];
        }

        public static async Task<Fixture> Connect(bool precise, bool blockedStatus = false, bool pauseStatus = false,
            bool useMailbox = true, bool checkpointEnabled = true)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var client = new TcpClient { NoDelay = true };
            try
            {
                await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                var server = await listener.AcceptTcpClientAsync();
                server.NoDelay = true;
                var fixture = new Fixture(client, server, precise, blockedStatus, pauseStatus, checkpointEnabled);
                try
                {
                    await fixture.Bridge.AttachAsync(fixture.Forward, fixture._stop.Token, "DriveBench-status-check",
                        useMailbox ? new HostStatusMailbox(fixture._map, ownsMap: false) : null,
                        workerCheckpoint: fixture._checkpointMap is { } map ? new HostWorkerCheckpoint(map, writer: false) : null);
                    await fixture.Wait(() => fixture.Bridge.CanArm, "neutral startup");
                    return fixture;
                }
                catch { await fixture.DisposeAsync(); throw; }
            }
            catch { client.Dispose(); throw; }
            finally { listener.Stop(); }
        }

        private void Stall()
        {
            Interlocked.Exchange(ref FramesAtStall, Interlocked.Read(ref FramesRead));
            Stalled.Set();
            if (!ReleaseStall.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException("backend test not released");
        }

        private async Task Read()
        {
            var bytes = new byte[DigitalFrame.Size];
            var buttons = new DigitalFrame();
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    await Reverse.ReadExactlyAsync(bytes.AsMemory(0, InputFrame.Size), _stop.Token);
                    bool extended = DigitalFrame.Extended(bytes.AsSpan(0, InputFrame.Size), true);
                    if (extended) await Reverse.ReadExactlyAsync(bytes.AsMemory(InputFrame.Size), _stop.Token);
                    var frame = extended ? buttons.Decode(bytes) : InputFrame.Decode(bytes.AsSpan(0, InputFrame.Size));
                    if (extended) Output.AcceptExtended(frame, buttons, 0);
                    else Output.Accept(frame);
                    Interlocked.Increment(ref FramesRead);
                    OnFrame?.Invoke(frame);
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        }

        private async Task Status(bool pause)
        {
            if (pause) return;
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(40));
            try
            {
                while (await timer.WaitForNextTickAsync(_stop.Token))
                {
                    var status = Output.Status;
                    if (status.CompletedTicks != 0) await Reverse.WriteAsync(status.Encode(), _stop.Token);
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        }

        public async Task Wait(Func<bool> condition, string reason)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (!condition())
                try { await Task.Delay(1, timeout.Token); }
                catch (OperationCanceledException) { throw new TimeoutException(reason); }
        }

        public async ValueTask DisposeAsync()
        {
            ReleaseStall.Set();
            await Bridge.DisposeAsync();
            _stop.Cancel(); _client.Dispose(); _server.Dispose();
            try { await Task.WhenAll(_tasks); } catch (OperationCanceledException) { }
            Output.Dispose(); _writer.Dispose(); _map.Dispose(); _stop.Dispose();
            _checkpointWriter?.Dispose(); _checkpointMap?.Dispose();
            Stalled.Dispose(); ReleaseStall.Dispose();
        }
    }

    private sealed class BlockingStream(Stream inner) : Stream
    {
        private TaskCompletionSource? _blocked;
        public volatile bool WriteEntered;
        public void Block() { WriteEntered = false; _blocked = new(TaskCreationOptions.RunContinuationsAsynchronously); }
        public void Release() => Interlocked.Exchange(ref _blocked, null)?.TrySetResult();
        public override bool CanRead => inner.CanRead;
        public override bool CanWrite => inner.CanWrite;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) => inner.ReadAsync(buffer, token);
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            if (_blocked is { } blocked) { WriteEntered = true; await blocked.Task.WaitAsync(token); }
            await inner.WriteAsync(buffer, token);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}
