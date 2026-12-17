using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Reflection;
using DriveBench.Core;
using DriveBench.Transport;

internal static class ProgressChecks
{
    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    public static async Task Run()
    {
        long start = Stopwatch.GetTimestamp() - Stopwatch.Frequency;
        long limit = Stopwatch.Frequency * 150 / 1000;
        HostStatus Idle(long ticks) => new(ticks, 0, 1, default, LeaseState.Idle, false, false);
        await using (var pipe = new HostConnection())
        {
            pipe.ObserveStatus(Idle(start), start);
            pipe.ObserveStatus(Idle(long.MaxValue), start + 1);
            pipe.ObserveStatus(Idle(start - 1), start + limit);
            pipe.ObserveStatus(Idle(start), start + limit);
            Require(pipe.Status.CompletedTicks == start, "future pipe timestamp poisoned completion");
            Require(!pipe.CheckWatchdog(start + limit - 1, start, start) &&
                !pipe.CheckWatchdog(start + limit, start, start) &&
                pipe.CheckWatchdog(start + limit + 1, start, start), "progress boundary");
        }
        await using (var delayed = new HostConnection())
        {
            delayed.ObserveStatus(Idle(start), start + limit + 1, pipe: true);
            Require(!delayed.CanArm && !delayed.Ready, "already stale neutral granted startup");
            delayed.ObserveStatus(Idle(start + 1), start + limit + 1, pipe: true);
            Require(delayed.CanArm, "exact boundary neutral rejected");
        }
        foreach (bool finishes in new[] { true, false })
        {
            using var map = MemoryMappedFile.CreateNew(null, HostStatusMailbox.Size);
            using var writer = new HostStatusMailbox(map, false);
            using var raw = map.CreateViewAccessor();
            await using var host = new HostConnection();
            FieldInfo Field(string name) => typeof(HostConnection).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
            Field("_statusMailbox").SetValue(host, new HostStatusMailbox(map, false));
            host.ObserveStatus(Idle(start), start);
            raw.Write(0, 1); // Busy during first sample. Hold the decision gate until the reader parks.
            bool retired = false;
            var worker = new Thread(() => retired = host.CheckWatchdog(start + limit + 1, start, start));
            lock (Field("_gate").GetValue(host)!)
            {
                worker.Start();
                Require(SpinWait.SpinUntil(() => (worker.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0,
                    TimeSpan.FromSeconds(3)), "watchdog did not reach decision");
                if (finishes) writer.Publish(Idle(Stopwatch.GetTimestamp()));
            }
            Require(worker.Join(3000) && retired != finishes, "final mailbox progress decision");
        }
        Console.WriteLine("PASS future, historical, exact boundary, busy and final committed mailbox");
        await ReconnectLifecycleChecks.VerifyWatchdogOrdering();
    }
}
