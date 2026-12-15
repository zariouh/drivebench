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
            await Exercise(directory);
        }
        finally
        {
            Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable, previous);
            directory.Delete(true);
        }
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
        const ushort horn = 256;
        DigitalFrame Down() => new() { Begins = horn, Held = horn, HoldUntil = At(55000) };
        DigitalFrame Up() => new() { Cancel = horn };
        var tap = new DigitalFrame { Pulses = 4, Held = horn, HoldUntil = At(55000) };
        tap.Until[2] = At(50000);
        (int Us, Action Feed)[] events = [
            (0, () => Send(1)),
            (6000, () => Send(null, Down())), (8333, () => Send(2)),
            (14333, () => Send(null, Up())), (16666, () => Send(3)),
            (20000, () => Send(4, Down())), // early combined edge starts a fresh floor
            (21000, () => Send(5)), (22000, () => Send(6)), // latest wins at 26 ms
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
            (20000,4,horn), (26000,6,horn), (33000,7,0), (34000,7,horn), (35000,7,0),
            (36000,7,horn), (39000,8,horn), (42000,8,horn|4), (55000,8,4),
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
        if (Count(0) != 19 || Count(1) != 10 || Count(4) != 8)
            throw new InvalidOperationException("Incorrect armed, fresh or eligible selection population");
#endif
    }
}
