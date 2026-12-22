using System.Diagnostics;
using DriveBench.Core;
using DriveBench.Host;

internal static class DigitalSpacingChecks
{
    internal static async Task Run()
    {
        var directory = Directory.CreateTempSubdirectory("DriveBench-spacing-");
        var previous = Environment.GetEnvironmentVariable(LatencyTrace.DirectoryVariable);
        try
        {
            Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable, directory.FullName);
            CombinedSignal();
            await Exercise(directory);
            Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable, null);
            foreach (string scenario in new[] { "cancel", "pulseExpiry", "holdExpiry", "newer",
                "survivor", "release", "barrier", "lease", "noEdge", "real", "due", "repress" })
                await FinalEligibility(scenario);
            foreach (byte rate in new byte[] { 165, 200, 240, InputFrame.Rate500 })
                foreach (string scenario in new[] { "noEdge", "cancel", "release", "lease", "barrier" })
                    await FinalEligibility(scenario, rate);
        }
        finally
        {
            Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable, previous);
            directory.Delete(true);
        }
    }

    private static void CombinedSignal()
    {
        using var loop = new OutputLoop(false);
        long now = Stopwatch.Frequency;
        loop.TestClock = () => now;
        var wake = (AutoResetEvent)typeof(OutputLoop).GetField("_changed",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(loop)!;
        var frame = new InputFrame(1, now, now + Stopwatch.Frequency / 10, 1, false, default);
        if (!loop.Accept(frame) || !wake.WaitOne(0)) throw new Exception("Missing neutral wake");
        // Observe the event at each clock read while the same worker holds the gate.
        loop.TestClock = () => wake.WaitOne(0) ? throw new Exception("Premature combined wake") : now;
        var keys = new DigitalFrame { Revision = 1, Cancel = XboxButtons.All };
        frame = frame with { Sequence = 2, Armed = true };
        if (!loop.AcceptExtended(frame, keys, now) || !wake.WaitOne(0))
            throw new Exception("Missing combined wake");
        now = frame.DeadlineTicks;
        if (loop.AcceptExtended(frame with { Sequence = 3 }, keys, now) || !wake.WaitOne(0))
            throw new Exception("Unchanged digital revision masked lease expiry");
    }

    private static async Task Exercise(DirectoryInfo directory)
    {
        static long At(long us) => Stopwatch.Frequency + us * Stopwatch.Frequency / 1_000_000;
        long now = At(-6000);
        using var loop = new OutputLoop(false, true) { TestClock = () => now };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var trace = new LatencyTrace("digital-spacing");
        ulong seq = 0;
        void Send(short? steer, DigitalFrame? keys = null, int expires = 190000)
        {
            var frame = new InputFrame(++seq, now, At(expires), 1, steer.HasValue, new(steer ?? 0, 0, 0));
            if (keys != null) keys.Revision = seq;
            if (!(keys == null ? loop.Accept(frame) : loop.AcceptExtended(frame, keys, now)))
                throw new InvalidOperationException($"Rejected frame {seq}");
        }
        const ushort horn = 0x1000; // Xbox A, default Racing handbrake
        DigitalFrame Down() => new() { Begins = horn, Held = horn, HoldUntil = At(55000) };
        DigitalFrame Up() => new() { Cancel = horn };
        var tap = new DigitalFrame { Pulses = 4, Held = horn, HoldUntil = At(55000) };
        tap.Until[2] = At(50000);
        (int Us, Action Feed)[] events = [
            (0, () => Send(1)),
            (6000, () => Send(null, Down())), (8333, () => Send(2)),
            (14333, () => Send(null, Up())), (16666, () => Send(3)),
            (20000, () => Send(4, Down())), // early combined edge starts a fresh floor
            (21000, () => { Send(99); Send(5); }), (22000, () => Send(6)), // latest wins at 26 ms
            (33000, () => Send(7, Up())), // combined, ordinary movement already eligible
            (34000, () => Send(null, Down())), (35000, () => Send(null, Up())),
            (36000, () => Send(null, Down())), (37000, () => Send(8)),
            (42000, () => Send(null, tap)), (57000, () => Send(9)),
            (116000, () => Send(10)), (117000, () => Send(0)), // immediate neutral barrier
            (118000, () => Send(11, new() { Held = horn, Begins = horn, HoldUntil = At(150000) }, 125000))
        ];
        int next = 0;
        // Advance to the next real scheduling deadline or deliver an earlier input wake.
        loop.TestBoundary = (phase, due) =>
        {
            if (phase != OutputLoop.Boundary.WaitPrepared) return;
            if (next < events.Length && At(events[next].Us) <= due)
            {
                now = At(events[next].Us);
                events[next++].Feed();
            }
            else now = due;
        };
        Send(null);
        var observed = new List<(long Us, int Steering, int Buttons)>();
        await loop.RunAsync(report =>
        {
            observed.Add((LatencyTrace.ToUs(now - At(0)), report.Steering, report.ButtonMask));
            if (now >= At(125000)) stop.Cancel();
        }, _ => true, false, trace, "spacing", stop.Token);
        Console.WriteLine(string.Join(" ", observed));
        (long, int, int)[] expected = [
            (-6000,0,0), (0,1,0), (6000,1,horn), (8333,2,horn), (14333,2,0), (16666,3,0),
#if DB11_IMMEDIATE
            (20000,4,horn), (21000,5,horn), (22000,6,horn), (33000,7,0), (34000,7,horn), (35000,7,0),
            (36000,7,horn), (37000,8,horn), (42000,8,horn|4), (55000,8,4),
#else
            (20000,4,horn), (26000,6,horn), (33000,7,0), (34000,7,horn), (35000,7,0),
            (36000,7,horn), (39000,8,horn), (42000,8,horn|4), (55000,8,4),
#endif
            (57000,9,4), (97000,9,4), (114000,9,0), (116000,10,0), (117000,0,0),
            (118000,11,horn), (125000,0,0)
        ];
        if (!observed.SequenceEqual(expected) || loop.Status.State != LeaseState.Expired)
            throw new InvalidOperationException("Incorrect movement, edge, probe or safety deadline");
#if DRIVEBENCH_MINIMAL_DIAGNOSTICS
        trace.SaveCompact();
        var rows = File.ReadAllLines(directory.GetFiles().Single().FullName);
        int Count(int metric) => rows.Single(r => r.StartsWith($"metric,HostCompleted,{metric},"))
            .Split(',').Skip(4).Sum(int.Parse);
#if DB11
        if (!rows.Contains("db11-policy," + InjectionRecording.Policy) ||
            rows.Count(r => r.StartsWith("db11,HostCompleted,")) != expected.Length ||
            rows.Count(r => r.StartsWith("db11,HostSubmit,")) != expected.Length)
            throw new Exception("Missing DB11 policy or submissions");
#endif
#if DB11_IMMEDIATE
        if (rows.Any(r => r.StartsWith("db11,HostMovementWait,")) ||
            Count(0) != 20 || Count(1) != 11 || Count(4) != 11)
#else
        if (Count(0) != 19 || Count(1) != 10 || Count(4) != 8)
#endif
            throw new InvalidOperationException($"Incorrect armed, fresh or eligible selection population {Count(0)} {Count(1)} {Count(4)}");
#endif
    }

    private static async Task FinalEligibility(string test, byte rate = 0)
    {
        long At(int us) => Stopwatch.Frequency + us * Stopwatch.Frequency / 1000000;
        long now = At(-6000);
        using var loop = new OutputLoop(false) { TestClock = () => now };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        ulong n = 0;
        void Feed(short? x, DigitalFrame? d = null, int expiry = 100000)
        {
            var f = new InputFrame(++n, now, At(expiry), 1, x != null, new(x ?? 0, 0, 0))
                { RateHint = x.HasValue ? rate : (byte)0 };
            f = InputFrame.Decode(f.Encode());
            if (d != null) d.Revision = n;
            if (!(d == null ? loop.Accept(f) : loop.AcceptExtended(f, d, now))) throw new Exception("input " + n);
        }
        var held = new DigitalFrame { Held = 256, Begins = 256, HoldUntil = At(test == "holdExpiry" ? 2500 : 45000) };
        var pulse = new DigitalFrame { Pulses = 4 }; pulse.Until[2] = At(2500);
        var actions = new Queue<(int, Action)>();
        actions.Enqueue((0, () => Feed(1, test == "release" ? held : null)));
        actions.Enqueue((2000, () => Feed(2, test switch
        {
            "noEdge" => null,
            "release" => new() { Cancel = 256 },
            "pulseExpiry" => pulse,
            "survivor" => new() { Held = 768, Begins = 768, HoldUntil = At(40000) },
            _ => held
        }, test == "lease" ? 2500 : 100000)));
        if (test is not ("barrier" or "lease"))
        {
            actions.Enqueue((6100, () => Feed(3)));
            actions.Enqueue((7000, () => Feed(4)));
        }
        bool fired = false;
        loop.TestBoundary = (phase, value) =>
        {
            if (phase == OutputLoop.Boundary.WaitPrepared)
            {
                if (actions.TryPeek(out var item) && At(item.Item1) <= value) { now = At(item.Item1); actions.Dequeue().Item2(); }
                else now = value;
            }
            if (phase != OutputLoop.Boundary.SubmitPrepared || value != 2 || fired) return;
            fired = true;
            if (test is "cancel" or "survivor" or "newer") Feed(null, new() { Cancel = 256, Held = (ushort)(test == "survivor" ? 512 : 0), HoldUntil = test == "survivor" ? At(40000) : 0 });
            if (test == "newer") Feed(9);
            if (test == "due") { now = At(6000); Feed(null, new() { Cancel = 256 }); }
            if (test == "repress") Feed(null, new() { Cancel = 256, Held = 256, Begins = 256, HoldUntil = At(45000) });
            if (test == "barrier") Feed(null);
            if (test is "pulseExpiry" or "holdExpiry" or "lease") now = At(2500);
        };
        Feed(null);
        var results = new List<(long, int, int)>();
        await loop.RunAsync(r =>
        {
            if (now >= At(0)) results.Add((LatencyTrace.ToUs(now - At(0)), r.Steering, r.ButtonMask));
            if (r.Steering == 4 || now >= At(2000) && r.IsNeutral || now > At(19000)) stop.Cancel();
        }, _ => true, false, new LatencyTrace("eligibility"), "eligibility", stop.Token);
#if DB11_IMMEDIATE
        int spacing = 0;
#else
        int spacing = rate switch { InputFrame.Rate500 => 1600, 240 => 3200, 200 => 4000, 165 => 5000, _ => 6000 };
#endif
        int at = test switch
        {
            "barrier" or "real" or "release" or "survivor" or "repress" => 2000,
#if DB11_IMMEDIATE
            "pulseExpiry" or "holdExpiry" => 2500,
            "due" => 6000,
#endif
            "lease" => 2500,
            _ => Math.Max(2000, spacing)
        };
        int mask = test switch { "real" or "repress" => 256, "survivor" => 512, _ => 0 };
        bool neutral = test is "barrier" or "lease";
        var expected = new List<(long, int, int)> {
            (0,1,test=="release"?256:0),
            (at,neutral?0:test=="newer" && spacing>0?9:2,mask)
        };
        if (!neutral)
        {
            if (test == "newer" && spacing == 0) expected.Add((2000,9,0));
            // Input 3 arrives at 6100 and is superseded at 7000 unless already eligible.
            int third = Math.Max(at + spacing, 6100);
            if (third < 7000) expected.Add((third, 3, mask));
            expected.Add((third < 7000 ? Math.Max(7000, third + spacing) : third, 4, mask));
        }
        if (!results.SequenceEqual(expected))
            throw new InvalidOperationException(test + " " + string.Join(" ", results));
    }
}
