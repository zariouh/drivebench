using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Channels;
using DriveBench.Core;
using DriveBench.Host;
using DriveBench.Transport;

internal static class SafetyFirstChecks
{
    private static void Check(bool value, string description)
    {
        if (!value) throw new InvalidOperationException(description);
    }

    internal static async Task Run(string check)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        switch (check)
        {
            case "faults": await Faults(); break;
            case "barrier": await Barrier(limit.Token); break;
            case "expiry": await Expiry(limit.Token); break;
            case "worker": await WorkerFailure(limit.Token); break;
            case "session": await SessionExit(); break;
            default: throw new ArgumentException(check);
        }
        Console.WriteLine("PASS DB-06 " + check);
    }

    // Reproduce the original Report() failure with the idle worker's -1 sentinel.
    private sealed class FormatBarrier(Action enter) : CultureInfo("en-US")
    {
        public override NumberFormatInfo NumberFormat
        {
            get { enter(); return base.NumberFormat; }
            set => base.NumberFormat = value;
        }
    }

    private static void FormatDuring(Action action, Action format)
    {
        var original = CultureInfo.CurrentCulture;
        try { CultureInfo.CurrentCulture = new FormatBarrier(format); action(); }
        finally { CultureInfo.CurrentCulture = original; }
    }

    // Synthetic active session, with no ticking service or socket reader racing the controlled clock.
    private sealed class ArmedSession : IAsyncDisposable
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly FieldInfo Active = typeof(RemoteReceiver).GetField("_active", Private)!;
        private static readonly FieldInfo Ingress = typeof(RemoteReceiver).GetField("_ingress", Private)!;
        private readonly object _session = Activator.CreateInstance(Active.FieldType, CancellationToken.None, IPAddress.Loopback)!;
        private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        internal readonly RemoteReceiver Receiver;
        internal readonly Admission Input;
        internal readonly ReceiveWorker Worker;
        internal readonly long Now = MonoClock.Us;
        internal ArmedSession(IOutputOwner output)
        {
            Receiver = new RemoteReceiver(output);
            Worker = new ReceiveWorker(_socket, (_,_,_) => { }, _ => { });
            Input = (Admission)Active.FieldType.GetField("Input")!.GetValue(_session)!;
            Active.FieldType.GetField("Id")!.SetValue(_session, 7UL);
            Active.SetValue(Receiver, _session);
            Ingress.SetValue(Receiver, Worker);
            Check(Input.Clock.Observe(Now, Now, Now, Now) &&
                Input.Accept(new(2,7,1,Now,Now,1,0,0,0,0,0),7,Now,out _) &&
                Input.Arm(false,Now,true), "fixture neutral proof");
        }

        internal void Expire(long age) =>
            typeof(RemoteReceiver).GetMethod("ExpireInput", Private)!.Invoke(Receiver, [_session, Now + age]);
        internal void ReceiveFailure() =>
            typeof(RemoteReceiver).GetMethod("ReceiveFailed", Private)!.Invoke(Receiver, [new IOException()]);

        public async ValueTask DisposeAsync()
        {
            Active.SetValue(Receiver, null);
            Ingress.SetValue(Receiver, null);
            foreach (string field in new[]{"Stop","Changed"})
                ((IDisposable)Active.FieldType.GetField(field)!.GetValue(_session)!).Dispose();
            ((IDisposable)typeof(ReceiveWorker).GetField("_available", Private)!.GetValue(Worker)!).Dispose();
            _socket.Dispose();
            await Receiver.DisposeAsync();
        }
    }

    private static async Task Faults()
    {
        foreach (string path in new[]{"disconnect","expiry","control","clock","recovery","worker"})
        {
            var output = new FakeOutput();
            await using var fixture = new ArmedSession(output);
            var receiver = fixture.Receiver;
            var input = fixture.Input;
            input.RecoveryEnabled = path == "recovery";
            output.Publish(new(30,0,2),fixture.Now + 180000,2);
            bool injected = false;
            void Stop()
            {
                switch (path)
                {
                    case "clock": fixture.Expire(10_000_001); break;
                    case "expiry": case "recovery": fixture.Expire(200_001); break;
                    case "worker": fixture.ReceiveFailure(); break;
                    default: receiver.DisconnectPhone(); break;
                }
            }
            if (path == "control") Stop();
            else FormatDuring(Stop, () =>
            {
                Check(!input.Armed && output.DeadlineUs == 0, "formatter ran before disarm");
                injected = true;
                throw new FormatException("injected");
            });
            Check(!input.Armed && output.DeadlineUs == 0 && injected == (path != "control"), path);
            Check(input.Recovering == input.RecoveryEnabled && input.Faulted != input.Recovering, "fault classification");
            Check(receiver.ReceiveFaultNumber == 1, "lost incident");
            if (path == "control")
                Check(receiver.ReceiveTimingReport.Contains("reason=Disconnected on the PC; session=7 net-epoch=2 armed=True") &&
                    input.Reason.StartsWith("Disconnected on the PC; UDP none, valid none, drop None"), "pre-transition identity or TLS explanation");
            if (path == "worker") Check(input.Reason.Contains("worker stopped (IOException)"), "worker detail");
            if (path == "clock") Check(input.Reason.Contains("clock confidence lost"), "clock reason");
            if (input.Faulted)
            {
                string original = input.Reason;
                receiver.StopInput("later failure", true, terminal:true);
                Check(input.Reason == original && input.Epoch == 3, "late fault replaced first reason");
            }
        }
    }

    private sealed class Pipe : MemoryStream
    {
        private readonly Channel<HostStatus> _statuses = Channel.CreateUnbounded<HostStatus>();
        internal readonly Channel<InputFrame> _frames = Channel.CreateUnbounded<InputFrame>();
        public void Ack(InputFrame f) => _statuses.Writer.TryWrite(new(Stopwatch.GetTimestamp(),0,f.Epoch,default,LeaseState.Idle,false,true));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            var status = await _statuses.Reader.ReadAsync(token);
            status.Encode().CopyTo(buffer);
            return HostStatus.Size;
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            _frames.Writer.TryWrite(InputFrame.Decode(buffer.Span));
            return default;
        }
        public async Task<InputFrame> NeutralAfter(uint epoch, CancellationToken token)
        {
            InputFrame f;
            do
            {
                f = await _frames.Reader.ReadAsync(token);
                Check(!f.Armed && f.Report.IsNeutral, "obsolete movement escaped");
            } while (f.Epoch <= epoch);
            return f;
        }
        public async Task<InputFrame> Attach(HostConnection host, CancellationToken token)
        {
            var attached = host.AttachAsync(this,token);
            var neutral = await NeutralAfter(0,token);
            Ack(neutral);
            await attached;
            return neutral;
        }
    }

    private static async Task Barrier(CancellationToken token)
    {
        using var pipe = new Pipe();
        await using var host = new HostConnection();
        var slot = new OutputSlot();
        slot.Replace(host);
        using var loop = new OutputLoop(false);
        var initial = await pipe.Attach(host, token);
        Check(loop.Accept(initial), "Host startup neutral");
        await using var fixture = new ArmedSession(slot);
        using var resume = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var formatting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.BeforeIpcWriteForTest = frame =>
        {
            if (!frame.Armed) return;
            prepared.TrySetResult();
            resume.Wait(token);
        };
        long now = MonoClock.Us;
        var digital = new DigitalFrame { Held=256, Begins=256, Pulses=4, HoldUntil=MonoClock.Ticks(now+50000) };
        digital.Until[2] = MonoClock.Ticks(now+40000);
        slot.PublishDigital(digital, new(100,0,20), now+190000, 2, 7, now);
        await prepared.Task.WaitAsync(token);
        var disconnect = Task.Run(() => FormatDuring(() => fixture.Receiver.DisconnectPhone(), () =>
        {
            formatting.TrySetResult();
            finish.Wait(token);
        }));
        try
        {
            await formatting.Task.WaitAsync(token);
            Check(!fixture.Input.Armed && !host.CanArm, "authority still live while formatting");
            var competing = Task.Run(() => fixture.Receiver.StopInput("secondary", true, terminal:true));
            resume.Set();
            var neutral = await pipe.NeutralAfter(initial.Epoch, token);
            Check(neutral.Epoch == initial.Epoch+1 && !disconnect.IsCompleted, "writer waited for formatting");
            Check(loop.Accept(neutral), "Host rejected barrier");
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            bool submitted = false;
            try
            {
                await loop.RunAsync(report =>
                {
                    Check(report.IsNeutral, "nonneutral backend");
                    submitted = true;
                    stop.Cancel();
                }, _ => true, false, new LatencyTrace("test"), "test", stop.Token);
            }
            catch (OperationCanceledException) when (submitted) { }
            Check(submitted && loop.Status.Epoch == neutral.Epoch, "missing simulated neutral submission");
            finish.Set();
            await Task.WhenAll(disconnect, competing).WaitAsync(token);
            Check(fixture.Input.Reason.StartsWith("Disconnected on the PC"), "competing failure");
            var latest = await pipe.NeutralAfter(neutral.Epoch,token);
            pipe.Ack(latest);
            await host.WaitForStartupNeutralAsync(()=>false, token);
            host.BeforeIpcWriteForTest = null;
            host.Publish(new(200,0,2),MonoClock.Us+190000,3);
            InputFrame next;
            do { next = await pipe._frames.Reader.ReadAsync(token); } while (!next.Armed);
            Check(next.Report.Steering == 200, "pending commands survived new epoch");
        }
        finally { resume.Set(); finish.Set(); }
    }

    private static async Task Expiry(CancellationToken token)
    {
        using var pipe = new Pipe();
        await using var host = new HostConnection();
        var initial = await pipe.Attach(host,token);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.SourceLeaseExpired += deadline =>
        {
            entered.TrySetResult(deadline);
            release.Wait(token);
            throw new IOException("observer only");
        };
        host.SourceLeaseExpired += _ => delivered.TrySetResult();
        // Force expiry while the private movement frame is prepared.
        var forced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.BeforeIpcWriteForTest = frame =>
        {
            if (!frame.Armed) return;
            typeof(HostConnection).GetField("_deadlineUs", BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(host, 1L);
            forced.TrySetResult();
        };
        host.Publish(new(10,0,1),MonoClock.Us+180000,1);
        await forced.Task.WaitAsync(token);
        try
        {
            InputFrame sent;
            do { sent = await pipe._frames.Reader.ReadAsync(token); } while (!sent.Armed);
            var neutral = await pipe.NeutralAfter(initial.Epoch,token);
            Check(!entered.Task.IsCompleted, "expiry notified before neutral");
            pipe.Ack(neutral);
            Check(await entered.Task.WaitAsync(token) == 1, "lost deadline");
            host.Disarm();
            var next = await pipe.NeutralAfter(neutral.Epoch,token);
            release.Set();
            await delivered.Task.WaitAsync(token);
            pipe.Ack(next);
            await host.WaitForStartupNeutralAsync(()=>false,token);
            Check(host.CanArm, "observer failure disabled IPC");
        }
        finally { release.Set(); }
    }

    private static async Task WorkerFailure(CancellationToken token)
    {
        var output = new FakeOutput();
        await using var fixture = new ArmedSession(output);
        output.Publish(new(17,0,8), fixture.Now + 180000, 2);
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var failure = typeof(RemoteReceiver).GetMethod("ReceiveFailed", BindingFlags.NonPublic | BindingFlags.Instance)!
            .CreateDelegate<Action<Exception>>(fixture.Receiver);
        var worker = new ReceiveWorker(socket, (_, _, _) => throw new InvalidDataException(), failure);
        worker.Start();
        try
        {
            using var sender = new UdpClient(AddressFamily.InterNetwork);
            sender.Send(new byte[InputPacket.Size], (IPEndPoint)socket.LocalEndPoint!);
            await worker.Completion.WaitAsync(token);
            Check(!fixture.Input.Armed && fixture.Input.Faulted && output.DeadlineUs == 0 &&
                fixture.Input.Reason.Contains("worker stopped (InvalidDataException)") &&
                !worker.ReaderAlive && !worker.ConsumerAlive, "consumer failure retirement");
        }
        finally { worker.Stop(); }
    }

    private static async Task SessionExit()
    {
        var output = new FakeOutput();
        await using var receiver = new RemoteReceiver(output);
        receiver.Start(IPAddress.Loopback,0,0);
        string token = receiver.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
        await using (var phone = await TestPhone.Connect(receiver,token,false))
        {
            token = phone.Credential;
            await phone.Wait(()=>phone.Ready && receiver.View.Sync && phone.NeutralFeedback,"connected");
            phone.Arm();
            await phone.Wait(()=>phone.Armed && output.DeadlineUs!=0,"armed");
            bool rejected = false;
            try { await using var competing = await TestPhone.Connect(receiver, Wire.Token(), true); }
            catch (IOException) { rejected = true; }
            Check(rejected && receiver.View.Armed && output.DeadlineUs != 0, "invalid peer displaced owner");
            phone.Stop();
            await phone.Wait(()=>!receiver.View.Armed && output.DeadlineUs==0,"TLS stop");
        }
        await TestPhone.WaitForReceiverControlWorkers(receiver);
        Check(!receiver.View.Connected && output.DeadlineUs == 0, "transport cleanup");
        await using var reconnect = await TestPhone.Connect(receiver,token,true);
        await reconnect.Wait(()=>reconnect.Ready && receiver.View.Sync && reconnect.NeutralFeedback,"reconnected");
        reconnect.Arm();
        await reconnect.Wait(()=>reconnect.Armed && output.DeadlineUs!=0,"armed again");
        receiver.OutputHostInterrupted(new FakeOutput(), "old Host", "retired");
        receiver.OutputSourceExpired(long.MaxValue, new FakeOutput());
        Check(receiver.View.Armed && output.DeadlineUs != 0, "obsolete output revoked successor");
        await receiver.CloseFromPcAsync();
        Check(output.DeadlineUs==0 && !receiver.View.Connected,"intentional shutdown");
    }
}
