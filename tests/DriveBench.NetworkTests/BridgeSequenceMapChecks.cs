using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using DriveBench.Core;
using DriveBench.Host;
using DriveBench.Transport;

internal static class BridgeSequenceMapChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static async Task RealHost(string? assembly = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        var slot = new OutputSlot();
        for (int run = 0; run < 2; run++)
        {
            await using var bridge = new HostConnection();
            await using var loopback = assembly == null ? await OutputPeer.Start(bridge, token) : null;
            if (assembly != null)
                await bridge.StartAsync(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
                    real: false, token, Path.GetFullPath(assembly));
            string path = assembly == null ? "production OutputLoop over TCP" : "named-pipe Host dry run";
            slot.Replace(bridge);
            await Until(() => slot.CanArm, token);
            for (ulong input = 1; input <= 160; input++)
            {
                slot.Publish(new PadReport(500, 0, 80), MonoClock.Us + 175_000, input);
                await Until(() => slot.AppliedNetworkSequence >= input, token);
                if (input % 32 == 0 || input is 127 or 129)
                {
                    var map = (Dictionary<ulong, ulong>)typeof(HostConnection).GetField("_mapping", Private)!.GetValue(bridge)!;
                    var gate = typeof(HostConnection).GetField("_gate", Private)!.GetValue(bridge)!;
                    lock (gate)
                        if (map.Count != Math.Min(128, (int)input) ||
                            !map.ContainsValue(input) || (input == 129 && map.ContainsValue(1)))
                            throw new InvalidOperationException("Real Host bridge retention or first eviction mismatch.");
                }
            }
            Check(slot.AppliedNetworkSequence == 160 && !slot.Status.RealDriver && slot.Status.Report.Throttle == 80,
                $"{path} {run + 1}: 160 completed reports, including frames 127–150");
            slot.Disarm();
            await Until(() => slot.CanArm, token);
            Check(slot.Status.Report.IsNeutral && slot.AppliedNetworkSequence == 0 && bridge.WatchdogTiming == null,
                $"{path} {run + 1}: Stop reaches neutral and clears applied sequence");
            slot.Replace(null);
        }
    }

    private sealed class OutputPeer : IAsyncDisposable
    {
        private readonly TcpClient _sender, _host;
        private readonly OutputLoop _loop = new();
        private readonly CancellationTokenSource _stop;
        private readonly Task[] _tasks;

        private OutputPeer(TcpClient sender, TcpClient host, CancellationToken token)
        {
            _sender = sender;
            _host = host;
            _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            _tasks = [_loop.RunAsync(_ => { }, _ => true, false, _stop.Token),
                Read(), Write()];
        }

        internal static async Task<OutputPeer> Start(HostConnection bridge, CancellationToken token)
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var sender = new TcpClient { NoDelay = true };
            try
            {
                await sender.ConnectAsync((IPEndPoint)listener.LocalEndpoint, token);
                var host = await listener.AcceptTcpClientAsync(token);
                host.NoDelay = true;
                var peer = new OutputPeer(sender, host, token);
                try { await bridge.AttachAsync(sender.GetStream(), token); return peer; }
                catch { await peer.DisposeAsync(); throw; }
            }
            catch { sender.Dispose(); throw; }
        }

        private async Task Read()
        {
            var stream = _host.GetStream();
            var bytes = new byte[InputFrame.Size];
            while (!_stop.IsCancellationRequested)
            {
                await stream.ReadExactlyAsync(bytes, _stop.Token);
                if (!_loop.Accept(InputFrame.Decode(bytes)))
                    throw new InvalidOperationException("Unexpected rejection in the production output loop.");
            }
        }

        private async Task Write()
        {
            var stream = _host.GetStream();
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(40));
            while (await timer.WaitForNextTickAsync(_stop.Token))
                if (_loop.Status is { CompletedTicks: > 0 } status)
                    await stream.WriteAsync(status.Encode(), _stop.Token);
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _host.Dispose();
            _sender.Dispose();
            try { await Task.WhenAll(_tasks); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
            finally { _loop.Dispose(); _stop.Dispose(); }
        }
    }

    internal static async Task Run()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        await using var host = await Peer.Start(token);
        var model = new Dictionary<ulong, ulong>();
        var retained = new List<InputFrame>();
        using var readersStop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var readers = Task.Run(async () =>
        {
            while (!readersStop.IsCancellationRequested)
            {
                _ = host.Bridge.AppliedNetworkSequence;
                _ = host.Bridge.Status;
                await Task.Delay(1, readersStop.Token);
            }
        }, readersStop.Token);
        try
        {
            for (ulong network = 1; network <= 4096; network++)
            {
                var frame = await host.Frame(network);
                retained.Add(frame);
                model[frame.Sequence] = network;
                if (model.Count > 128) model.Remove(model.Keys.Min());
                host.EqualMap(model);
                if (network == 1 || network % 31 == 0) await host.Status(0, frame.Epoch, LeaseState.Armed);
                if (network == 129)
                {
                    await host.Status(retained[0].Sequence, frame.Epoch, LeaseState.Armed);
                    Check(host.Bridge.AppliedNetworkSequence == 0, "first evicted acknowledgement ignored");
                    await host.Status(retained[1].Sequence, frame.Epoch, LeaseState.Armed);
                    Check(host.Bridge.AppliedNetworkSequence == 2, "retained boundary acknowledgement resolves");
                    long old = host.Bridge.Status.CompletedTicks;
                    host.Bridge.ObserveStatus(new(old, frame.Sequence, frame.Epoch, default, LeaseState.Armed, false, true), old);
                    Check(host.Bridge.AppliedNetworkSequence == 2, "duplicate completion ignored");
                    await host.Status(frame.Sequence, frame.Epoch, LeaseState.Armed);
                    await host.Status(retained[1].Sequence, frame.Epoch, LeaseState.Armed);
                    await host.Status(retained[1].Sequence, frame.Epoch, LeaseState.Armed);
                    Check(host.Bridge.AppliedNetworkSequence == 129, "out-of-order and duplicate acknowledgements never regress applied");
                }
            }
        }
        finally
        {
            readersStop.Cancel();
            try { await readers; } catch (OperationCanceledException) when (readersStop.IsCancellationRequested) { }
        }
        Check(model.Count == 128 && host.Capacity < 1024,
            "first insertion through 4096 frames matches old model, bounded capacity and concurrent status reads");

        // Stop begins while the eviction-selected frame is blocked at its actual async write.
        await host.Stop();
        for (ulong network = 1; network <= 128; network++)
        {
            var frame = await host.Frame(network);
            if (network % 16 == 0) await host.Status(0, frame.Epoch, LeaseState.Armed);
        }
        var held = host.Stream.Hold();
        host.Publish(129);
        await held.Entered.Task.WaitAsync(token);
        Check(host.MapCount == 128, "first eviction completes before asynchronous write");
        host.Bridge.Disarm();
        Check(host.MapCount == 0 && host.Bridge.AppliedNetworkSequence == 0, "Stop clears mappings while write pending");
        held.Release.TrySetResult();
        var obsolete = await host.Read();
        var neutral = await host.ReadUntil(f => !f.Armed);
        await host.Status(obsolete.Sequence, neutral.Epoch, LeaseState.Idle);
        Check(neutral.Epoch > obsolete.Epoch && neutral.Report.IsNeutral && host.Bridge.AppliedNetworkSequence == 0,
            "cleared old-epoch frame cannot acknowledge new epoch after Stop");
        var postStop = await host.Frame(1);
        await host.Status(postStop.Sequence, postStop.Epoch, LeaseState.Armed);
        Check(host.Bridge.AppliedNetworkSequence == 1, "fresh rearm starts new mapping and applied state");

        // A single Host lease is strictly increasing. Exhaustion must fault
        // the writer before zero can enter either the stream or the mapping.
        await using (var exhausted = await Peer.Start(token))
        {
            exhausted.SetSequence(ulong.MaxValue - 129);
            model.Clear();
            for (ulong network = 1; network <= 129; network++)
            {
                var f = await exhausted.Frame(network);
                model.Add(f.Sequence, network);
                if (model.Count > 128) model.Remove(model.Keys.Min());
                exhausted.EqualMap(model);
                if (network % 16 == 0) await exhausted.Status(0, f.Epoch, LeaseState.Armed);
            }
            Check(model.ContainsKey(ulong.MaxValue), "last legal frame retained");
            var blocked = exhausted.Stream.Hold();
            exhausted.Publish(130);
            try
            {
                await Until(() => !exhausted.Bridge.Ready || blocked.Entered.Task.IsCompleted, token);
                Check(!blocked.Entered.Task.IsCompleted && !exhausted.Bridge.CanArm &&
                    exhausted.Bridge.AppliedNetworkSequence == 0, "exhaustion faults without wrapped write");
            }
            finally { blocked.Release.TrySetResult(); }
        }
        var lease = new InputLease(1000);
        Check(lease.Accept(new(ulong.MaxValue, 1, 101, 1, false, default), 1) &&
            !lease.Accept(new(0, 1, 101, 1, true, default), 1),
            "real Host lease does not accept rolled frame zero");

        await host.Stop();
        for (ulong network = 1; network <= 128; network++)
        {
            var f = await host.Frame(network);
            if (network % 16 == 0) await host.Status(0, f.Epoch, LeaseState.Armed);
        }
        var closing = host.Stream.Hold();
        host.Publish(129);
        await closing.Entered.Task.WaitAsync(token);
        host.ClosePeer();
        await Until(() => !host.Bridge.Ready, token);
        closing.Release.TrySetResult();
        Check(!host.Bridge.CanArm, "bridge faults safely on disconnect at first eviction write");

        var slot = new OutputSlot();
        slot.Replace(host.Bridge);
        await using var replacement = await Peer.Start(token);
        slot.Replace(replacement.Bridge);
        var newNeutral = await replacement.ReadUntil(f => !f.Armed);
        slot.Publish(new(1, 0, 1), MonoClock.Us + 175_000, 79);
        Check(replacement.MapCount == 0 && !slot.CanArm && slot.AppliedNetworkSequence == 0,
            "replacement cannot keep old mapping or publish before its neutral acknowledgement");
        await replacement.Status(0, newNeutral.Epoch, LeaseState.Idle);
        for (int i = 0; i < 4; i++)
        {
            var frame = await replacement.Frame(79);
            await replacement.Status(frame.Sequence, frame.Epoch, LeaseState.Armed);
            Check(slot.AppliedNetworkSequence == 79, "replacement and repeated Start resolve fresh acknowledgement");
            await replacement.Stop();
        }
        slot.Replace(null);
        Check(!slot.Ready && slot.AppliedNetworkSequence == 0, "detached status cannot expose previous applied value");
    }

    private static void Check(bool valid, string name)
    {
        if (!valid) throw new InvalidOperationException("FAIL: " + name);
        Console.WriteLine("PASS " + name);
    }

    private static async Task Until(Func<bool> predicate, CancellationToken token)
    {
        while (!predicate()) await Task.Delay(1, token);
    }

    private sealed class Peer(TcpClient client, GateStream stream, HostConnection bridge, CancellationToken token) : IAsyncDisposable
    {
        internal HostConnection Bridge => bridge;
        internal GateStream Stream => stream;
        private object Gate => typeof(HostConnection).GetField("_gate", Private)!.GetValue(bridge)!;
        private Dictionary<ulong, ulong> Map => (Dictionary<ulong, ulong>)typeof(HostConnection).GetField("_mapping", Private)!.GetValue(bridge)!;
        internal int MapCount { get { lock (Gate) return Map.Count; } }
        internal int Capacity { get { lock (Gate) return Map.EnsureCapacity(0); } }

        internal static async Task<Peer> Start(CancellationToken token)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var connection = new TcpClient { NoDelay = true };
            await connection.ConnectAsync((IPEndPoint)listener.LocalEndpoint, token);
            var client = await listener.AcceptTcpClientAsync(token);
            listener.Stop();
            client.NoDelay = true;
            var stream = new GateStream(connection.GetStream());
            var bridge = new HostConnection();
            var peer = new Peer(client, stream, bridge, token);
            var attached = bridge.AttachAsync(stream, token);
            var initial = await peer.ReadUntil(f => !f.Armed);
            await peer.Status(0, initial.Epoch, LeaseState.Idle);
            await attached;
            return peer;
        }

        internal void EqualMap(Dictionary<ulong, ulong> reference)
        {
            lock (Gate)
                if (Map.Count != reference.Count || reference.Any(x => !Map.TryGetValue(x.Key, out ulong v) || v != x.Value))
                    throw new InvalidOperationException("Map differs from original numeric-Min reference.");
        }
        internal void SetSequence(ulong value)
        {
            lock (Gate) typeof(HostConnection).GetField("_sequence", Private)!.SetValue(bridge, value);
        }
        internal void Publish(ulong network) => bridge.Publish(new(123, 0, 91), MonoClock.Us + 175_000, network);
        internal async Task<InputFrame> Frame(ulong network) { Publish(network); return await ReadUntil(f => f.Armed); }
        internal async Task<InputFrame> Read()
        {
            byte[] b = new byte[InputFrame.Size];
            await client.GetStream().ReadExactlyAsync(b, token);
            return InputFrame.Decode(b);
        }
        internal async Task<InputFrame> ReadUntil(Func<InputFrame, bool> wanted)
        {
            while (true)
            {
                var f = await Read();
                if (wanted(f)) return f;
            }
        }
        internal async Task Status(ulong frame, uint epoch, LeaseState state)
        {
            long completed = Stopwatch.GetTimestamp();
            await client.GetStream().WriteAsync(new HostStatus(completed, frame, epoch, default, state, false, true).Encode(), token);
            await Until(() => bridge.Status.CompletedTicks == completed, token);
        }
        internal async Task Stop()
        {
            uint before = bridge.Status.Epoch;
            bridge.Disarm();
            var neutral = await ReadUntil(f => f.Epoch > before && !f.Armed);
            await Status(0, neutral.Epoch, LeaseState.Idle);
        }
        internal void ClosePeer() => client.Dispose();
        public async ValueTask DisposeAsync() { client.Dispose(); await bridge.DisposeAsync(); }
    }

    private sealed class GateStream(Stream inner) : Stream
    {
        internal sealed record HoldPoint(TaskCompletionSource Entered, TaskCompletionSource Release);
        private HoldPoint? _pending;
        internal HoldPoint Hold()
        {
            var point = new HoldPoint(new(TaskCreationOptions.RunContinuationsAsynchronously),
                new(TaskCreationOptions.RunContinuationsAsynchronously));
            if (Interlocked.CompareExchange(ref _pending, point, null) != null)
                throw new InvalidOperationException("Write already held.");
            return point;
        }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> b, CancellationToken token = default)
        {
            if (InputFrame.Decode(b.Span).Armed && Interlocked.Exchange(ref _pending, null) is { } point)
            {
                point.Entered.TrySetResult();
                await point.Release.Task.WaitAsync(token);
            }
            await inner.WriteAsync(b, token);
        }
        public override ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken token = default) => inner.ReadAsync(b, token);
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] b, int o, int n) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int n) => throw new NotSupportedException();
        public override long Seek(long o, SeekOrigin from) => throw new NotSupportedException();
        public override void SetLength(long n) => throw new NotSupportedException();
    }
}
