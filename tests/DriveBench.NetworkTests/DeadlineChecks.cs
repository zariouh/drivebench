using System.Buffers.Binary;
using System.Diagnostics;
using DriveBench.Core;
using DriveBench.Transport;
using DriveBench.Host;

static class DeadlineChecks
{
    static void Require(bool ok) { if (!ok) throw new Exception("DB-03 deadline or ownership mismatch"); }
    public static async Task Writer()
    {
        var key = new byte[32];
        var packet = new InputPacket(67, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, true) { RateHint = 165 };
        var encoded = packet.Encode(key);
        Require(InputPacket.TryDecode(encoded, key, out var decoded) && decoded == packet);
        var touch = (packet with { RateHint = 240 }).Encode(key);
        Require(InputPacket.TryDecode(touch, key, out var highTouch) && highTouch.RateHint == 240);
        var fast = (packet with { RateHint = InputFrame.Rate500 }).Encode(key);
        Require(BinaryPrimitives.ReadUInt32LittleEndian(fast.AsSpan(44)) == 500);
        Require(InputPacket.TryDecode(fast, key, out var high) && high.RateHint == InputFrame.Rate500);
        encoded[44] = 200;
        Require(!InputPacket.TryDecode(encoded, key, out _));
        foreach (var invalid in new[] { packet with { Flags = 2 }, packet with { RateHint = 201 }, packet with { RateHint = 241 },
            packet with { ButtonProtocol = false, Flags = 3 } })
            Require(!InputPacket.TryDecode(invalid.Encode(key), key, out _));
        foreach (int ms in new[] { 39, 40, 41, 49, 50, 51, 55 }) Boundary(ms, ms - 3);
        Boundary(55, 1);
        foreach (string what in new[] { "merge", "cancel", "disarm" }) await Pump(what);
    }
    static void Boundary(int ms, int admit)
    {
        const long origin = 1_000_000;
        long T(int x) => origin + x * 1000;
        long At(int x) => MonoClock.Ticks(T(x));
        long Relative(long x) => (x - At(0)) * 1000000 / Stopwatch.Frequency;
        var a = new DigitalAdmission();
        var menu = new RemoteGameButton();
        var clock = new ClockModel();
        Require(clock.Observe(T(admit), T(admit), T(admit), T(admit)));
        var bytes = new byte[DigitalPacket.Size];
        var key = new byte[32];
        DigitalFrame? Admit(int when, ulong seq)
        {
            new InputPacket(67, 1, seq, T(when), T(when), 1, 42, 0, 24000, 0, 0, true).Encode(key).AsSpan(0, 72).CopyTo(bytes);
            bytes[4] = 5; bytes[73] = 1; bytes[140] = 1; bytes.AsSpan(80, 28).Fill(255);
            foreach (int pos in new[] { 84, 106 }) BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(pos), (ushort)((when - admit) * 1000));
            Wire.Sign(bytes, key, 164);
            Require(InputPacket.TryDecode(bytes, key, out var p));
            return a.Observe(p, bytes, clock, T(when), true, true, menu);
        }
        var update = Admit(admit, 2)!;
        Require(update.Begins == 256 && update.Pulses == 32772);
        var pending = new PendingDigital();
        var host = new GameButtonPulse(Stopwatch.Frequency);
        var frame = new DigitalFrame();
        ushort Submit(DigitalFrame u, int selected, int now, ulong seq)
        {
            pending.Merge(u);
            var buffer = new byte[DigitalFrame.Size];
            bool combined = pending.Fits(At(selected));
            Require(combined == (selected != 0 || admit == 1));
            InputFrame envelope = combined
                ? new(seq, At(selected), At(180), 1, true, new(10, 0, 2))
                : new(seq, At(now), At(now + 100), 1, false, default);
            if (combined) envelope = envelope with { RateHint = 165 };
            pending.Encode(buffer, envelope);
            var header = frame.Decode(buffer);
            Require(!pending.Pending && header == envelope && host.Apply(frame, At(now), true, false));
            return host.Commit(At(now), false);
        }
        ushort mask = Submit(update, 0, ms, 2);
        Require(mask == (admit == 1 ? 0 : 0x8104));
        Require(frame.Until[2] == At(admit + 39) && frame.Until[13] == At(admit + 39) &&
            frame.HoldUntil == At(admit + 49));
        Console.Write($"admit={admit} resume={ms} originalUs={Relative(update.Until[2])},{Relative(update.HoldUntil)} encodedUs={Relative(frame.Until[2])},{Relative(frame.Until[13])},{Relative(frame.HoldUntil)} mask={mask:x4}");
        if (admit == ms - 3)
        {
            var renewal = Admit(admit + 8, 3)!;
            Require(renewal.Begins == 0 && renewal.Pulses == 0 && renewal.Held == 256);
            var next = Submit(renewal, admit + 8, admit + 8, 3);
            Require(next == mask);
            Console.Write($" renewal={next:x4}");
        }
        Console.WriteLine();
    }
    class Pipe : MemoryStream
    {
        public HostConnection Host = null!;
        public readonly List<byte[]> Writes = new();
        public readonly TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Revoked;
        public override async ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken t = default) { await Task.Delay(Timeout.Infinite, t); return 0; }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> b, CancellationToken t = default)
        {
            var h = b.Length == DigitalFrame.Size ? new DigitalFrame().Decode(b.Span) : InputFrame.Decode(b.Span);
            if (h.Armed || b.Length == DigitalFrame.Size) { Writes.Add(b.ToArray()); if (Writes.Count == 3) Done.TrySetResult(); }
            else
            {
                long now = Stopwatch.GetTimestamp();
                Host.ObserveStatus(new(now, 0, h.Epoch, default, LeaseState.Idle, false, true), now);
                if (Revoked) Done.TrySetResult();
            }
            return default;
        }
    }
    static async Task Pump(string what)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var host = new HostConnection();
        using var pipe = new Pipe { Host = host };
        var slot = new OutputSlot(); slot.Replace(host);
        await host.AttachAsync(pipe, timeout.Token);
        InputFrame first = default;
        long admitted = 0;
        host.BeforeIpcWriteForTest = f =>
        {
            if (!f.Armed) return;
            host.BeforeIpcWriteForTest = null;
            first = f;
            admitted = Stopwatch.GetTimestamp();
            Require(admitted > first.SentTicks);
            var d = new DigitalFrame { Held = 256, Begins = 256, Pulses = 4, HoldUntil = admitted + Stopwatch.Frequency / 20 };
            d.Until[2] = admitted + Stopwatch.Frequency / 25;
            slot.PublishDigital(d, new(22, 0, 2), MonoClock.Us + 180000, 22, 7, 0);
            if (what == "cancel") slot.PublishDigital(new() { Cancel = 256 }, default, 0, 0, 0, 0);
            if (what == "disarm") { pipe.Revoked = true; slot.Disarm(); }
            else slot.Publish(new(23, 0, 2), MonoClock.Us + 180000, 23);
        };
        byte rate = what == "cancel" ? (byte)200 : (byte)240;
        slot.PublishAtRate(rate, null, new(11, 0, 2), MonoClock.Us + 180000, 11, 7, 0);
        await pipe.Done.Task.WaitAsync(timeout.Token);
        if (what == "disarm") { Require(pipe.Writes.Count == 0); Console.WriteLine("disarm neutral only"); return; }
        var decoded = new DigitalFrame();
        var a = InputFrame.Decode(pipe.Writes[0]);
        var digital = decoded.Decode(pipe.Writes[1]);
        var b = InputFrame.Decode(pipe.Writes[2]);
        Require(a.RateHint == rate && digital.RateHint == 0 && b.RateHint == 0 && a == first && a.Report.Steering == 11 && b.Report.Steering == 23 &&
            !digital.Armed && digital.Report.IsNeutral && digital.Epoch == a.Epoch &&
            digital.Sequence == a.Sequence + 1 && b.Sequence == digital.Sequence + 1 &&
            decoded.Until[2] == admitted + Stopwatch.Frequency / 25 &&
            decoded.Begins == (what == "cancel" ? 0 : 256) &&
            decoded.HoldUntil == (what == "cancel" ? 0 : admitted + Stopwatch.Frequency / 20));
        var completed = Stopwatch.GetTimestamp();
        host.ObserveStatus(new(completed, b.Sequence, b.Epoch, b.Report, LeaseState.Armed, true, true), completed);
        Require(host.AppliedNetworkSequence == 23);
    }
}
