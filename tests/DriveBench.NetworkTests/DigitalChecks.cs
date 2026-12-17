using DriveBench.Core;
using DriveBench.Transport;
using DriveBench.Host;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Reflection;

internal static class DigitalChecks
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    internal static async Task Run()
    {
        WireAndAdmission();
        Commands();
        await Readers();
        await Writer();
        await NegotiatedSession();
        Console.WriteLine("PASS digital admission, IPC, deadlines, cancellation and status");
    }

    private static void WireAndAdmission()
    {
        byte[] key = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        byte[] bytes = Convert.FromHexString("445243310501430007000000000000000900000000000000a0bb0d0000000000a0bb0d0000000000020000000000000000000000000000000000000000000000e8030000000000000001e80303000000ffffffffe803ffffffffffffffffffffffffffffffffffffffffffff0000000000000000000000000000000000000000000000000000000000000000010000000000000000000000000000000000000000000000284730d5de07e234fd77dd7db51cd92b");
        Check(InputPacket.TryDecode(bytes, key, out var p) && p.ButtonProtocol && p.Sequence == 9, "Android vector");
        var state = new DigitalAdmission();
        var clock = new ClockModel();
        var menu = new RemoteGameButton();
        Check(clock.Observe(880000, 880000, 880000, 880000), "clock");
        DigitalFrame? Observe(ulong sequence, long now, uint epoch = 2) =>
            state.Observe(p with { Sequence = sequence, SentUs = now, Epoch = epoch }, bytes, clock, now, true, true, menu);
        var first = Observe(9, 900000)!;
        Check(first is { Begins: 256, Held: 256, Pulses: 4 }, "simultaneous tap and hold");
        long deadline = first.HoldUntil;
        Check(Observe(9, 900000) == null && Observe(8, 900000) == null, "replay and reorder");
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(84), 9000);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(74), 9000);
        var repeat = Observe(10, 908000)!;
        Check(repeat.Pulses == 0 && repeat.Begins == 0 && repeat.HoldUntil <= deadline, "cached publication");
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(84), ushort.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(74), 49999);
        Check(Observe(11, 948999) is { Held: 0 }, "hold freshness");
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(74), 1000);
        Check(Observe(12, 951000) == null, "fresh packet cannot revive expired contact");
        bytes[140] = 3;
        Check(Observe(13, 953000) is { Begins: 256 }, "new deliberate contact");
        Check(state.Observe(p with { Sequence = 14, SentUs = 954000 }, new byte[96], clock, 954000, true, true, menu)
            is { Cancel: XboxButtons.All }, "V4 retirement");
        Check(Observe(13, 954000) == null && Observe(15, 955000) == null, "no V5 resurrection");
        bytes[76]++;
        Check(Observe(16, 956000) is { Held: 0 }, "old contact after profile return");
        bytes[140] = 5;
        Check(Observe(17, 957000) is { Held: 256 }, "fresh V5 press");
        Check(Observe(18, 958000, 3) == null, "epoch requires new global generation");
        bytes[76]++;
        Check(Observe(19, 959000, 3) is { Held: 0 }, "no replay on recovery");
        Check(DigitalAdmission.Newer(0, uint.MaxValue) && !DigitalAdmission.Newer(uint.MaxValue, 0) &&
            !DigitalAdmission.Newer(0x80000000, 0), "serial arithmetic");
        Check(!InputPacket.TryDecode(bytes, key, out _), "modified payload");
        bytes[72] = 3;
        Wire.Sign(bytes, key, 164);
        Check(!InputPacket.TryDecode(bytes, key, out _), "opposing D-pad inputs");
        bytes[72] = 0;
        bytes[73] = 4;
        Wire.Sign(bytes, key, 164);
        Check(!InputPacket.TryDecode(bytes, key, out _) && !InputPacket.TryDecode(bytes[..179], key, out _), "reserved or truncated");
    }

    private static void Commands()
    {
        var pending = new PendingDigital();
        var a = new DigitalFrame { Pulses = 1, Held = 256, Begins = 256, HoldUntil = 150 };
        a.Until[0] = 106;
        pending.Merge(a);
        a.Reset();
        a.Pulses = 4;
        a.Until[2] = 130;
        a.Held = 256;
        a.HoldUntil = 150;
        pending.Merge(a);
        var bytes = new byte[DigitalFrame.Size];
        var movement = new InputFrame(1, 100, 280, 1, true, new(20, 3, 0));
        pending.Encode(bytes, movement);
        var command = new DigitalFrame();
        Check(command.Decode(bytes) == movement && command.Pulses == 5 && command.Begins == 256, "combined transfer");
        var host = new GameButtonPulse(1000);
        Check(host.Apply(command, 101, true, false) && !host.Apply(command, 102, true, false), "revision replay");
        Check(host.Current(103, out long due) == 261 && due == 106, "independent first deadlines");
        Check(host.Commit(106, false) == 260, "expired selected pulse omitted");
        Check(host.Current(107, out _) == 260, "remaining pulse");
        command.Reset();
        command.Revision++;
        command.Cancel = 256;
        host.Apply(command, 110, true, false);
        Check(host.Commit(110, false) == 4, "independent cancellation");
        command.Revision++;
        command.Cancel = 0;
        command.Held = 256;
        command.HoldUntil = 160;
        host.Apply(command, 111, true, false);
        Check(host.Commit(111, false) == 4, "cancelled level cannot return");
        command.Revision++;
        command.Begins = 256;
        host.Apply(command, 112, true, false);
        Check(host.Commit(112, false) == 260, "new edge after cancellation");
        command.Revision++;
        command.Begins = 0;
        command.HoldUntil = 210;
        host.Apply(command, 160, true, false);
        Check(host.Commit(160, false) == 4 && host.Commit(178, false) == 0, "independent expiry and cached renewal");
        command.Revision++;
        command.Begins = 256;
        host.Apply(command, 180, true, false);
        Check(host.Commit(181, false) == 256, "fresh hold");
        command.Revision++;
        command.Cancel = 256;
        host.Apply(command, 182, true, false);
        Check(host.Commit(182, false) == 0 && host.Commit(183, false) == 256, "release separates coalesced re-press");
        for (int i = 0; i < XboxButtons.Count; i++)
        {
            var report = PadReport.Neutral.WithButtons(XboxButtons.Bit(i));
            var status = new HostStatus(5, 6, 7, report, LeaseState.Armed, true, true);
            Check(!report.IsNeutral && HostStatus.Decode(status.Encode()) == status, "button status " + i);
        }
        var only = new InputFrame(3, 110, 150, 1, false, default);
        command.Encode(bytes, only);
        Check(!command.Decode(bytes).Armed && bytes[6] == 4, "digital envelope");
        bytes[62] = 1;
        try { command.Decode(bytes); throw new Exception("unheld begin accepted"); }
        catch (InvalidDataException) { }
    }

    private sealed class Fragmented(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            base.ReadAsync(buffer[..Math.Min(3, buffer.Length)], token);
    }

    private static async Task Readers()
    {
        var ext = new byte[DigitalFrame.Size];
        long now = Stopwatch.GetTimestamp();
        var header = new InputFrame(1, now, now + Stopwatch.Frequency / 10, 1, false, default);
        new DigitalFrame { Revision = 1, Cancel = XboxButtons.All }.Encode(ext, header with { Sequence = 2 });
        byte[] bad = header.Encode();
        bad[4] = 99;
        byte[] stream = [..header.Encode(), ..ext, ..header.Encode(), ..bad];
        using var loop = new OutputLoop(false);
        var latency = new LatencyTrace("buttons");
        async Task Reject(byte[] data, bool negotiated, Type error)
        {
            using var source = new Fragmented(data);
            try { await HostFrameReader.ReadAsync(source, loop, latency, "buttons", true, default, digitalSupported: negotiated); }
            catch (Exception e) when (e.GetType() == error)
            {
                Check(source.Position == (negotiated ? data.Length : InputFrame.Size), "reader boundary");
                return;
            }
            throw new Exception("invalid stream accepted");
        }
        await Reject(stream, true, typeof(InvalidDataException));
        await Reject(ext[..^1], true, typeof(EndOfStreamException));
        await Reject(ext, false, typeof(InvalidDataException));
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static async Task Native()
    {
        var ext = new byte[DigitalFrame.Size];
        long now = Stopwatch.GetTimestamp();
        var header = new InputFrame(1, now, now + Stopwatch.Frequency / 10, 1, false, default);
        new DigitalFrame { Revision = 1, Cancel = XboxButtons.All }.Encode(ext, header with { Sequence = 2 });
        byte[] bad = header.Encode();
        bad[4] = 99;
        await NativeReject([..header.Encode(), ..ext, ..header.Encode(), ..bad], true, "Invalid local frame");
        await NativeReject(ext[..40], false, "Unexpected digital frame");
        ext[63] = 1;
        await NativeReject(ext, true, "Invalid digital state");
        Console.WriteLine("PASS dedicated Windows frame boundaries, capabilities and malformed frame rejection");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task NativeReject(byte[] stream, bool negotiated, string expected)
    {
        using var loop = new OutputLoop(false);
        var latency = new LatencyTrace("buttons");
        string name = "DriveBench-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var connected = server.WaitForConnectionAsync(stop.Token);
        await client.ConnectAsync(stop.Token);
        await connected;
        Task reader = Task.Factory.StartNew(() => HostFrameReader.ReadDedicated(server, loop, latency, name,
            true, stop.Token, digitalSupported: negotiated), stop.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        foreach (var part in stream.Chunk(7)) await client.WriteAsync(part, stop.Token);
        try { await reader; }
        catch (InvalidDataException e) when (e.Message == expected) { return; }
        throw new Exception("dedicated reader missed terminal invalid frame");
    }

    internal static async Task CheckIpc()
    {
        using var loop = new OutputLoop(false);
        var wake = (AutoResetEvent)typeof(OutputLoop).GetField("_changed",
            BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(loop)!;
        long now = Stopwatch.GetTimestamp();
        long end = now + Stopwatch.Frequency / 10;
        Check(loop.Accept(new(1, now, end, 1, false, default)) && wake.WaitOne(0), "neutral wake");
        var edge = new DigitalFrame { Revision = 1, Held = 256, Begins = 256, HoldUntil = now + Stopwatch.Frequency / 20 };
        Check(loop.AcceptExtended(new(2, now, end, 1, true, new(1,0,0)), edge, now)
            && wake.WaitOne(0), "combined wake");
        Check(loop.AcceptExtended(new(3, now, end, 1, false, default),
            new() { Revision = 2, Cancel = 256 }, now) && wake.WaitOne(0), "independent release wake");
        await Readers();
        await Writer();
        Console.WriteLine("PASS combined and independent wakes, fragmented IPC and writer cancellation");
    }

    internal static void LeaseIsolation()
    {
        using var loop = new OutputLoop(false);
        var lease = (InputLease)typeof(OutputLoop).GetField("_lease", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(loop)!;
        long now = Stopwatch.GetTimestamp();
        long end = now + Stopwatch.Frequency / 6;
        Check(loop.Accept(new(1, now, end, 1, false, default)), "neutral");
        Check(loop.Accept(new(2, now, end, 1, true, new(42, 0, 22))), "movement");
        var digital = new DigitalFrame { Revision = 1, Held = 256, Begins = 256, HoldUntil = now + Stopwatch.Frequency / 20 };
        var frame = new InputFrame(3, now, now + Stopwatch.Frequency / 10, 1, false, default);
        Check(loop.AcceptExtended(frame, digital, now), "digital-only hold");
        Check(!loop.AcceptExtended(frame, digital, now), "duplicate digital frame");
        Check(lease.State == LeaseState.Armed && lease.DeadlineTicks == end && lease.CurrentSequence == 2 &&
            lease.LastAppliedSequence == 0 && lease.Sample(now).Steering == 42, "digital input altered movement");
        Check(lease.Sample(end).IsNeutral && lease.State == LeaseState.Expired, "original movement expiry");
        Console.WriteLine("PASS digital-only input preserves Host lease, sequence, movement and deadline");
    }

    private sealed class CapturePipe : MemoryStream
    {
        public readonly TaskCompletionSource<byte[]> Written = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public HostConnection Owner = null!;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            await Task.Delay(Timeout.Infinite, token);
            return 0;
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            if (buffer.Length == DigitalFrame.Size) Written.TrySetResult(buffer.ToArray());
            else
            {
                var header = InputFrame.Decode(buffer.Span);
                long now = Stopwatch.GetTimestamp();
                Owner.ObserveStatus(new(now, 0, header.Epoch, default, LeaseState.Idle, false, true), now);
            }
            return default;
        }
    }

    private static async Task Writer()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        await using var host = new HostConnection();
        using var pipe = new CapturePipe { Owner = host };
        var slot = new OutputSlot();
        slot.Replace(host);
        await host.AttachAsync(pipe, stop.Token);
        var update = new DigitalFrame { Held = 256, Begins = 256, Pulses = 4 };
        long now = Stopwatch.GetTimestamp();
        update.HoldUntil = now + Stopwatch.Frequency / 20;
        update.Until[2] = now + Stopwatch.Frequency / 25;
        host.BeforeIpcWriteForTest = selected =>
        {
            if (!selected.Armed) return;
            host.BeforeIpcWriteForTest = null;
            update.Reset();
            update.Cancel = 256;
            slot.PublishDigital(update, default, 0, 0, 0, 0);
        };
        slot.PublishDigital(update, new(101, 0, 33), MonoClock.Us + 190000, 12, 7, 0);
        var message = await pipe.Written.Task.WaitAsync(stop.Token);
        var decoded = new DigitalFrame();
        var frame = decoded.Decode(message);
        Check(frame.Armed && frame.Report.Steering == 101 && decoded.Pulses == 4 &&
            decoded.Cancel == 256 && decoded.Held == 0 && decoded.Begins == 0, "pre-write cancellation and preserved pulse");
    }

    internal static async Task NegotiatedSession()
    {
        var output = new FakeOutput { SupportsDigital = true };
        await using var receiver = new RemoteReceiver(output);
        receiver.Start(IPAddress.Loopback, 0, 0);
        string token = receiver.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
        await using var phone = await TestPhone.Connect(receiver, token, false, buttonVersion: 2, digital: true);
        Check(phone.Digital && phone.Buttons, "dual negotiation");
        await phone.Wait(() => phone.Ready && receiver.View.Sync && phone.NeutralFeedback, "V4 neutral");
        phone.Arm();
        await phone.Wait(() => phone.Armed, "V4 arm");
        phone.UseDigital = true;
        await phone.Wait(() => output.DigitalHeld == 256, "V5 held after V4");
        phone.UseDigital = false;
        await phone.Wait(() => output.DigitalHeld == 0, "V4 retires V5");
        Check(receiver.View.Armed, "digital retirement preserves movement");
        await phone.Close();
    }
}
