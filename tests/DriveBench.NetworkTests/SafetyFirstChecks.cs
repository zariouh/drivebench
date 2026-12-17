using System.IO.MemoryMappedFiles;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Channels;
using DriveBench.Core;
using DriveBench.Host;
using DriveBench.Transport;

internal static partial class SafetyFirstChecks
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
            case "pipe": await PipeExpiry(limit.Token); break;
            case "order": await Ordering(); break;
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
        internal object Session => _session;
        internal ArmedSession(IOutputOwner output, bool arm = true)
        {
            Receiver = new RemoteReceiver(output);
            Worker = new ReceiveWorker(_socket, (_,_,_) => { }, _ => { });
            Input = (Admission)Active.FieldType.GetField("Input")!.GetValue(_session)!;
            Active.FieldType.GetField("Id")!.SetValue(_session, 7UL);
            Active.SetValue(Receiver, _session);
            Ingress.SetValue(Receiver, Worker);
            if (!arm) return;
            Check(Input.Clock.Observe(Now, Now, Now, Now) &&
                Input.Accept(new(2,7,1,Now,Now,1,0,0,0,0,0),7,Now,out _) &&
                Input.Arm(false,Now,true), "fixture neutral proof");
        }

        internal void Watch()
        {
            lock (typeof(RemoteReceiver).GetField("_gate", Private)!.GetValue(Receiver)!)
                typeof(RemoteReceiver).GetMethod("WatchInput", Private)!.Invoke(Receiver, [_session, MonoClock.Us]);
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
        public void Ack(InputFrame f, long? at = null) => _statuses.Writer.TryWrite(new(at ?? Stopwatch.GetTimestamp(),0,f.Epoch,default,LeaseState.Idle,false,true));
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

    private static async Task Barrier(CancellationToken token, bool clockLoss = false)
    {
        using var pipe = new Pipe();
        await using var host = new HostConnection();
        var slot = new OutputSlot();
        slot.Replace(host);
        using var loop = new OutputLoop(false);
        // Keep the simulated Host reporting real completions while the formatter
        // is blocked. A single synthetic startup ack lets cold JIT or delayed
        // continuations trip the genuine 150 ms watchdog before the second epoch.
        using var map = MemoryMappedFile.CreateNew(null, HostStatusMailbox.Size);
        using var writer = new HostStatusMailbox(map, ownsMap:false);
        var attached = host.AttachAsync(pipe,token,statusMailbox:new HostStatusMailbox(map, ownsMap:false));
        var initial = await pipe.NeutralAfter(0,token);
        Check(loop.Accept(initial), "Host startup neutral");
        var output = loop.RunAsync(report => Check(report.IsNeutral, "nonneutral backend"),
            _ => true, false, new LatencyTrace("test"), "test", token, completedStatus:writer);
        try
        {
            await attached;
            await host.WaitForStartupNeutralAsync(() => false,token);
            await BlockFormatter(pipe,host,slot,loop,initial,token,clockLoss);
        }
        finally
        {
            loop.Disconnect();
            await output;
        }
    }

    private static async Task BlockFormatter(Pipe pipe, HostConnection host, OutputSlot slot,
        OutputLoop loop, InputFrame initial, CancellationToken token, bool clockLoss)
    {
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
        void Withdraw()
        {
            if (!clockLoss) fixture.Receiver.DisconnectPhone();
            else lock (typeof(RemoteReceiver).GetField("_gate", BindingFlags.NonPublic | BindingFlags.Instance)!
                .GetValue(fixture.Receiver)!) fixture.Expire(10_000_001);
        }
        var disconnect = Task.Run(() => FormatDuring(Withdraw, () =>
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
            await host.WaitForStartupNeutralAsync(() => false,token);
            Check(!disconnect.IsCompleted && loop.Status.Epoch == neutral.Epoch &&
                loop.Status.Report.IsNeutral && loop.Status.ReadbackMatches, "missing simulated neutral submission");
            finish.Set();
            await Task.WhenAll(disconnect, competing).WaitAsync(token);
            Check(fixture.Input.Reason.StartsWith(clockLoss ? "Input clock confidence lost" : "Disconnected on the PC"), "competing failure");
            var latest = await pipe.NeutralAfter(neutral.Epoch,token);
            Check(loop.Accept(latest), "Host rejected second barrier");
            await host.WaitForStartupNeutralAsync(()=>false, token);
            host.BeforeIpcWriteForTest = null;
            host.Publish(new(200,0,2),MonoClock.Us+190000,3);
            InputFrame next;
            do { next = await pipe._frames.Reader.ReadAsync(token); } while (!next.Armed);
            Check(next.Report.Steering == 200, "pending commands survived new epoch");
        }
        finally { resume.Set(); finish.Set(); }
    }

    // Exercise both discovery outcomes with the actual portable Host and a dry-run controller.
    internal static async Task Packaged(string executable)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        var slot = new OutputSlot();
        long PipeReports(HostConnection owner) => (long)typeof(HostConnection)
            .GetField("_pipeStatusReceived", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner)!;
        await using (var owner = new HostConnection())
        {
            await owner.StartAsync(executable, false, token);
            await owner.WaitForStartupNeutralAsync(() => false, token);
            slot.Replace(owner);
            await owner.WaitForStartupNeutralAsync(() => false, token);
            Check(owner.CanArm && owner.Identity.Contains("shared-report"), "named status startup");
            await using var f = new ArmedSession(slot);
            f.Input.RecoveryEnabled = true;
            slot.Publish(new(10,0,1), f.Input.DeadlineUs, 1, 7);
            while (owner.AppliedNetworkSequence != 1) await Task.Delay(2, token);
            while (!owner.HasSourceExpiry || !owner.CanArm) await Task.Delay(2, token);
            Check(owner.Status.Report.IsNeutral && PipeReports(owner)==0, "shared-only expiry acknowledgement");
            f.Watch();
            f.Watch();
            Check(f.Input.Recovering && !owner.HasSourceExpiry && f.Input.SuspensionCount==1 &&
                f.Receiver.ReceiveFaultNumber == 1, "source evidence");
            long at = f.Input.ChallengeUs + 3000;
            var fresh = new InputPacket(3,7,2,at,at,f.Input.Epoch,22,0,1,0,0);
            Check(!f.Input.Accept(fresh,7,at,out _,false) &&
                f.Input.Accept(fresh with { Sequence=3 },7,at,out _,slot.CanArm), "neutral gated recovery");
            slot.Publish(new(22,0,1),f.Input.DeadlineUs,3,7);
            while (owner.AppliedNetworkSequence != 3) await Task.Delay(2, token);
            f.Watch();
            Check(f.Input.Armed && f.Input.RecoveryCount==1 && PipeReports(owner)==0, "duplicate or fallback");
            slot.Replace(null);
            Console.WriteLine("PASS named-map initial neutral, applied movement, expiry, shared-only neutral, one recovery");
        }

        // An independent launch without creating the named map forces the production pipe fallback.
        string name = "DriveBench-" + Guid.NewGuid().ToString("N");
        var start = new ProcessStartInfo(executable) { UseShellExecute=false };
        start.ArgumentList.Add(name);
        start.ArgumentList.Add("dry-run");
        start.ArgumentList.Add("game-buttons-v3");
        using var process = Process.Start(start)!;
        await using (var next = new HostConnection())
        {
            var pipe = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.InOut,
                System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(10000,token);
            await next.AttachAsync(pipe,token,name);
            await next.WaitForStartupNeutralAsync(() => false, token);
            slot.Replace(next);
            await next.WaitForStartupNeutralAsync(() => false, token);
            Check(next.CanArm && !next.HasSourceExpiry && next.AppliedNetworkSequence==0 &&
                PipeReports(next)>0 && next.Status.Report.IsNeutral, "replacement isolation");
            long first = next.Status.CompletedTicks;
            while (next.Status.CompletedTicks <= first) await Task.Delay(2,token);
            slot.Replace(null);
        }
        await process.WaitForExitAsync(token);
        Check(process.ExitCode==0, "fallback shutdown");
        Console.WriteLine("PASS replacement neutral, real reverse pipe progress and pipe interruption shutdown");
    }

    private static async Task Expiry(CancellationToken token)
    {
        using var map = MemoryMappedFile.CreateNew(null, HostStatusMailbox.Size);
        using var writer = new HostStatusMailbox(map, ownsMap:false);
        using var pipe = new Pipe();
        await using var host = new HostConnection();
        var slot = new OutputSlot();
        slot.Replace(host);
        // No pipe status at all. Supervise must read the production mailbox.
        var attached = host.AttachAsync(pipe, token, statusMailbox:new HostStatusMailbox(map, ownsMap:false));
        var initial = await pipe.NeutralAfter(0, token);
        writer.Publish(new(Stopwatch.GetTimestamp(),0,initial.Epoch,default,LeaseState.Idle,false,true));
        await attached;
        await using var f = new ArmedSession(slot);
        f.Input.RecoveryEnabled = true;
        slot.Publish(new(10,0,1),f.Input.DeadlineUs,1,7);
        InputFrame movement;
        do { movement = await pipe._frames.Reader.ReadAsync(token); } while (!movement.Armed);
        // The Host can lose its lease before the latest Receiver deadline.
        var loss = new HostStatus(Stopwatch.GetTimestamp(),movement.Sequence,initial.Epoch,default,LeaseState.Expired,false,true);
        writer.Publish(loss);
        var neutral = await pipe.NeutralAfter(initial.Epoch,token);
        Check(!host.CanArm && host.HasSourceExpiry, "unacknowledged barrier");
        writer.Publish(new(Stopwatch.GetTimestamp(),movement.Sequence,neutral.Epoch,default,LeaseState.Idle,false,true));
        await host.WaitForStartupNeutralAsync(()=>false,token);
        host.ObserveStatus(loss, Stopwatch.GetTimestamp());
        Check(host.CanArm && host.HasSourceExpiry, "mailbox acknowledgement consumed evidence");
        f.Watch();
        f.Watch();
        Check(f.Input.Recovering && f.Input.SuspensionCount == 1 && !host.HasSourceExpiry &&
            host.CanArm && f.Receiver.ReceiveFaultNumber == 1, "mailbox expiry must retire exactly once");
        long at = f.Input.ChallengeUs + 3000;
        var fresh = new InputPacket(3,7,2,at,at,f.Input.Epoch,22,0,1,0,0);
        Check(!f.Input.Accept(fresh,7,at,out _,false), "recovered before neutral");
        Check(f.Input.Accept(fresh with { Sequence=3 },7,at,out _,slot.CanArm) &&
            f.Input.RecoveryCount == 1, "fresh recovery failed");
        f.Watch();
        Check(f.Input.Armed, "duplicate interrupted recovery");
        Console.WriteLine("PASS shared mailbox alone, expiry, neutral, challenge and recovery");
    }

    private static async Task PipeExpiry(CancellationToken token)
    {
        using var pipe = new Pipe();
        await using var host = new HostConnection();
        // Prepare the session before the first pipe completion starts the live watchdog.
        await using var f = new ArmedSession(host);
        var initial = await pipe.Attach(host,token);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Advance the source to its expiry at a controlled writer boundary.
        long end = f.Now - 1;
        host.AfterIpcWriteForTest = frame =>
        {
            if (!frame.Armed) return;
            typeof(HostConnection).GetField("_deadlineUs", BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(host,end);
        };
        host.Publish(new(10,0,1),f.Input.DeadlineUs,1,7);
        InputFrame sent;
        do { sent = await pipe._frames.Reader.ReadAsync(token); } while (!sent.Armed);
        var neutral = await pipe.NeutralAfter(initial.Epoch,token);
        typeof(Admission).GetProperty("DeadlineUs")!.SetValue(f.Input,end);
        Check(host.HasSourceExpiry && !host.CanArm, "pump expiry before acknowledgement");
        var blocked = Task.Run(() => FormatDuring(f.Watch, () =>
        {
            entered.TrySetResult();
            release.Wait(token);
        }));
        try
        {
            await entered.Task.WaitAsync(token);
            Check(!f.Input.Armed && !host.HasSourceExpiry && f.Input.Reason == "PC source lease expired",
                "expiry processing required an acknowledgement");
            long start = Stopwatch.GetTimestamp(), ms = Stopwatch.Frequency/1000;
            pipe.Ack(neutral, start);
            await host.WaitForStartupNeutralAsync(()=>false,token);
            host.Disarm();
            var later = await pipe.NeutralAfter(neutral.Epoch,token);
            pipe.Ack(neutral, start);
            // Anchor virtual +140 at a real completion. A pipe cannot report future QPC.
            start = Stopwatch.GetTimestamp() - 140*ms;
            pipe.Ack(later, start+140*ms);
            await host.WaitForStartupNeutralAsync(()=>false,token);
            Check(host.Status.CompletedTicks == start+140*ms && !blocked.IsCompleted &&
                !host.CheckWatchdog(start+151*ms,start,start) && host.Ready, "false watchdog retirement");
            Check(!host.CheckWatchdog(start+290*ms,start,start) &&
                host.CheckWatchdog(start+291*ms,start,start) && !host.Ready, "genuine stall threshold");
        }
        finally { release.Set(); await blocked.WaitAsync(token); }
        Console.WriteLine("PASS blocked Receiver, neutral and pipe progress at +140, watchdog +151/+290/+291");
    }

    private static async Task Ordering()
    {
        foreach (string order in new[]{"session","deadline","movement","disarm","replace","receiver-first","host-first"})
        {
            await using var host = new HostConnection();
            var slot = new OutputSlot();
            slot.Replace(host);
            await using var f = new ArmedSession(slot);
            long now = Stopwatch.GetTimestamp();
            void Status(uint epoch, LeaseState state) => host.ObserveStatus(new(++now,0,epoch,default,state,false,true),now);
            Status(2, LeaseState.Idle);
            long deadline = f.Input.DeadlineUs;
            slot.Publish(new(1,0,1),order=="deadline"?deadline-1:deadline,1,order=="session"?8UL:7UL);
            if (order=="receiver-first") f.Expire(200001);
            Status(2,LeaseState.Expired);
            Status(3,LeaseState.Idle);
            bool interruption = order is "receiver-first" or "host-first";
            if (order=="movement") slot.Publish(new(2,0,2),deadline,2,7);
            if (order=="disarm") host.Disarm();
            if (order=="replace") slot.Replace(new FakeOutput());
            f.Watch();
            if (order=="host-first") f.Expire(200001);
            Check(!host.HasSourceExpiry && f.Input.Armed != interruption &&
                f.Receiver.ReceiveFaultNumber == (interruption ? 1 : 0),order);
        }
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
        Check(receiver.View.Armed && output.DeadlineUs != 0, "obsolete output revoked successor");
        await receiver.CloseFromPcAsync();
        Check(output.DeadlineUs==0 && !receiver.View.Connected,"intentional shutdown");
    }
}
