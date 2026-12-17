using System.Net;
using System.Reflection;
using DriveBench.Core;
using DriveBench.Transport;

internal static partial class SafetyFirstChecks
{
    private sealed class ClockOutput : IOutputOwner
    {
        public Action? OnRead;
        public bool Ready => true;
        public bool CanArm { get { OnRead?.Invoke(); return true; } }
        public HostStatus Status => default;
        public ulong AppliedNetworkSequence { get; private set; }
        public int Withdrawals;
        public void Publish(PadReport report, long deadline, ulong sequence) => AppliedNetworkSequence = sequence;
        public void Disarm() { Withdrawals++; AppliedNetworkSequence = 0; }
    }

    // Same serialized boundaries as Serve, with controlled P4 and processing time.
    private static void Sync(ArmedSession f, long at, int rtt = 1000, long offset = 0, long delay = 0)
    {
        long phone = at - rtt / 2 - offset;
        typeof(RemoteReceiver).GetMethod("ObserveClock", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(f.Receiver, [f.Session, at - rtt, phone, phone, at]);
        f.Expire(at + delay - f.Now);
    }

    private static InputPacket Neutral(long t) => new(2, 7, 1, t, t, 1, 0, 0, 0, 0, 0);

    internal static async Task ClockContinuity()
    {
        foreach (string pattern in new[] { "++++++++", "--------", "-------+", "+-------", "+-+-+-+-" })
        {
            await using var f = new ArmedSession(new ClockOutput(), arm: false);
            long at = f.Now - 240_000;
            foreach (char sample in pattern) Sync(f, at += 30_000, sample == '+' ? 1000 : 20000);
            Check((int)f.Session.GetType().GetField("Samples")!.GetValue(f.Session)! == 8, "exchange count");
            Check(f.Input.Clock.Valid(at) == pattern.Contains('+') && !f.Input.Faulted &&
                !f.Input.Arm(false, at, true), "initial confidence is not neutral proof");
        }
        foreach (int delta in new[] { -1, 0, 1 })
        {
            var clock = new ClockModel();
            Check(clock.Observe(1, 1, 1, 1) && clock.ExpiredAt(10_000_001 + delta) == (delta > 0), "10s boundary");
            await using var f = new ArmedSession(new ClockOutput(), arm: false);
            long t = f.Now - 120_000;
            Sync(f, t, 17900); // uncertainty reaches 10 ms after 100 ms
            Check(f.Input.Accept(Neutral(t), 7, t, out _) && f.Input.Arm(false, t, true), "initial grant");
            Sync(f, t + 100_000 + delta, delay: 5000);
            Check(f.Input.Armed == (delta <= 0) && f.Input.Faulted == (delta > 0), "P4 vs gate time");
        }
        foreach (int jump in new[] { 3049, 3050, 3051, 100000 })
        {
            await using var f = new ArmedSession(new ClockOutput(), arm: false);
            long t = f.Now - 110_000;
            Sync(f, t);
            Check(f.Input.Accept(Neutral(t), 7, t, out _) && f.Input.Arm(false, t, true), "grant");
            Sync(f, t + 100_000, offset: jump);
            Check(f.Input.Armed == (jump <= 3050) && f.Input.Faulted == (jump > 3050), "intersection");
        }
        Console.WriteLine("PASS initial exchanges, age, uncertainty, delayed gate and conflict boundaries");

        foreach (bool recovery in new[] { false, true })
        foreach (bool watchFirst in new[] { false, true })
        {
            var output = new ClockOutput();
            await using var f = new ArmedSession(output, arm: false);
            long t = f.Now - 120_000;
            var a = f.Input;
            a.RecoveryEnabled = true;
            Sync(f, t, 17900);
            Check(a.Accept(Neutral(t), 7, t, out _) && a.Arm(false, t, true), "grant");
            var move = new InputPacket(3, 7, 2, t+80000, t+80000, 2, 1, 0, 100, 0, 0);
            Check(a.Accept(move, 7, t+81000, out long end), "fresh movement");
            output.Publish(move.Report, end, 2);
            if (recovery) a.SuspendInput(t+82000, "test");
            uint epoch = a.Epoch;
            if (watchFirst) f.Expire(t+101000-f.Now);
            Sync(f, t+118000, offset: 50000);
            f.Expire(0);
            Check(!a.Armed && !a.Recovering && a.Faulted && a.Epoch == epoch+1 &&
                a.Reason.StartsWith("Input clock confidence lost") && output.Withdrawals == 1 &&
                output.AppliedNetworkSequence == 0 && f.Receiver.ReceiveFaultNumber == 1, "one hard withdrawal");
        }
        Console.WriteLine("PASS supervision-first and observation-first active/recovery loss");

        foreach (bool posture in new[] { true, false })
        {
            var output = new ClockOutput();
            await using var f = new ArmedSession(output, arm: false);
            var a = f.Input;
            long t = f.Now - 50000;
            Sync(f, t);
            Check(a.Accept(Neutral(t) with { Flags = posture ? (ushort)14 : (ushort)2 }, 7, t, out _), "proof");
            if (posture)
            {
                Check(a.Arm(true,t,true) && a.SuspendPosture(2,t+1,true), "posture suspension");
                Check(a.Accept(Neutral(t+5000) with { Flags=142, Epoch=3, Sequence=2 },7,t+5000,out _), "pose");
            }
            Sync(f, t+10000, 20000);
            Sync(f, t+12000, -2);
            Sync(f, t-1, delay: 14001); // old P4, current processing time
            Sync(f, t+15000, 500);
            Check(a.Clock.Uncertainty(t+15000) == 1250 && (posture ? a.HasPostureProof : a.LastNeutralUs == t),
                "compatible and rejected observations preserve proof");
            Sync(f, t+20000, offset: 90000);
            Sync(f, t+40000);
            Check(!a.Faulted && !a.HasPostureProof && !a.PostureSuspended && a.LastNeutralUs == 0 &&
                !a.Arm(false,t+40001,true) && output.Withdrawals == 0, "idle rebase cannot reuse proof");
            Check(!a.Accept(Neutral(t+40000) with { Epoch=a.Epoch, Sequence=3 },7,t+40001,out _) &&
                a.LastRejection == "Clock", "queued neutral predates discontinuity");
            long fresh = MonoClock.Us + 5000;
            Check(a.Accept(Neutral(fresh) with { Epoch=a.Epoch, Sequence=4 },7,fresh,out _) &&
                a.Arm(false,fresh,true), "new neutral restores eligibility");
        }
        Console.WriteLine("PASS waiting neutral and posture proof retirement, fresh reactivation");
        await IdleMenu();
        await BlockedConfidence();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await Barrier(limit.Token, clockLoss: true);
        Console.WriteLine("PASS clock loss retires prepared movement, horn and tap before diagnostics, Host neutral verified");
    }

    private static async Task IdleMenu()
    {
        var output = new ClockOutput();
        await using var f = new ArmedSession(output, arm: false);
        long t = f.Now - 10_000;
        Sync(f, t);
        var menu = (RemoteGameButton)f.Session.GetType().GetField("GameButton")!.GetValue(f.Session)!;
        var tap = Neutral(t) with { Flags = 66, ButtonProtocol = true, GameTapUs = t };
        Check(menu.Observe(tap, f.Input.Clock, t, true, out _) == GameButtonCommand.Pulse, "idle Menu");
        Sync(f, t+2000, offset: 90000);
        Sync(f, t+4000);
        Check(!menu.MayBeHeld && output.Withdrawals == 1 && !f.Input.Faulted, "idle Menu withdrawal");
        var next = tap with { Sequence = 2, SentUs = t+5000, SampleUs = t+5000, GameTapUs = t+4000 };
        Check(menu.Observe(next, f.Input.Clock, t+5000, true, out _) == GameButtonCommand.None, "old Menu");
        long fresh = MonoClock.Us + 130_000;
        next = tap with { Sequence = 3, SentUs = fresh, SampleUs = fresh, GameTapUs = fresh };
        Check(menu.Observe(next, f.Input.Clock, fresh, true, out _) == GameButtonCommand.Pulse, "fresh Menu");
        var stop = new Admission { RecoveryEnabled = true };
        stop.Clock.Observe(t,t,t,t);
        Check(stop.Accept(Neutral(t),7,t,out _) && stop.Arm(false,t,true), "Stop setup");
        stop.Accept(Neutral(t) with { Flags = 18, Sequence = 2, Epoch = 2 },7,t+10_000_001,out _);
        Check(stop.Faulted && stop.Epoch == 3 && stop.Reason == "Input clock confidence lost", "Stop race");
        Console.WriteLine("PASS idle Menu and simultaneous Stop");
    }

    private static async Task BlockedConfidence()
    {
        foreach (bool recovering in new[] { false, true })
        foreach (int delay in new[] { 25_000, 55_000 })
        {
            var output = new ClockOutput();
            await using var f = new ArmedSession(output, arm: false);
            var type = f.Session.GetType();
            byte[] key = (byte[])type.GetField("InKey")!.GetValue(f.Session)!;
            var process = typeof(RemoteReceiver).GetMethod("ProcessDatagram", BindingFlags.Instance | BindingFlags.NonPublic)!
                .CreateDelegate<Action<byte[], DatagramSource, long>>(f.Receiver);
            long t = MonoClock.Us;
            Sync(f, t, 17980); // 20 ms to loss
            var a = f.Input;
            Check(a.Accept(Neutral(t),7,t,out _) && a.Arm(false,t,true), "grant");
            a.RecoveryEnabled = true;
            if (recovering) a.SuspendInput(t, "test");
            uint epoch = a.Epoch;
            output.OnRead = () =>
            {
                Check(a.Clock.Valid(MonoClock.Us), "fixture missed confidence window");
                while (MonoClock.Us < t + delay) Thread.Sleep(1);
            };
            var input = Neutral(t) with { Sequence=2, Epoch=epoch, Flags=3, Steering=100 };
            process(input.Encode(key), DatagramSource.ForAddress(IPAddress.Loopback) with { Port=1 }, t);
            Sync(f, MonoClock.Us);
            Check(a.Faulted && a.Reason.StartsWith("Input clock confidence lost") && a.Epoch == epoch+1 &&
                output.Withdrawals == 1 && output.AppliedNetworkSequence == 0, "clock precedence at blocked admission");
        }
        Console.WriteLine("PASS clock-only and simultaneous age/clock loss during readiness");
    }
}
