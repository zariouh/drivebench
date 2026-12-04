using System.Collections.Concurrent;
using System.Diagnostics;
using DriveBench.Core;
using DriveBench.Host;

internal static class OutputBoundaryChecks
{
    public static async Task Run()
    {
        await CheckWait(null);
        await CheckWait(GameButtonCommand.Pulse);
        await CheckNotification(OutputLoop.Boundary.BeforeSelection);
        await CheckNotification(OutputLoop.Boundary.WaitPrepared);
        await CheckNotification(OutputLoop.Boundary.WaitEntering);
        await CheckSelection("new epoch");
        await CheckSelection("same epoch disarm");
        await CheckSelection("armed neutral");
        await CheckSelection("cancel");
        await CheckSelection("expiry");
        await CheckSelection("new movement");
        await CheckSelection("cancel press");
        await CheckSelection("expired press");
#if DRIVEBENCH_MINIMAL_DIAGNOSTICS
        await CheckCompactEvidence();
        await CheckPostWakeEvidence();
#endif
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private sealed class Scenario : IDisposable
    {
        private long _now = Stopwatch.GetTimestamp();
        private ulong _sequence;
        internal long Now => Volatile.Read(ref _now);
        internal OutputLoop Loop { get; }
        internal CancellationTokenSource Stop { get; } = new();
        internal ConcurrentQueue<PadReport> Reports { get; } = new();
        internal void Advance(int ms) => AdvanceTo(Now + ms * Stopwatch.Frequency / 1000);
        internal void AdvanceTo(long ticks) => Volatile.Write(ref _now, ticks);

        internal Scenario(bool captureGaps = false)
        {
            Loop = new(captureGaps: captureGaps) { TestClock = () => Now };
        }

        internal void Send(short steer, bool armed = true, uint epoch = 1, int validMs = 150,
            GameButtonCommand command = GameButtonCommand.None)
        {
            Check(Loop.Accept(new(++_sequence, Now, Now + validMs * Stopwatch.Frequency / 1000,
                epoch, armed, new(steer, 0, 0), command)), "fixture input was rejected");
        }

        internal Task Start(Action<PadReport> onReport, LatencyTrace? trace = null, HostWorkerCheckpoint? checkpoint = null) => Loop.RunAsync(report =>
        {
            Reports.Enqueue(report);
            onReport(report);
        }, _ => true, false, trace ?? new LatencyTrace("test"), "DriveBench-boundary", Stop.Token, checkpoint: checkpoint);

        internal async Task Done(Task worker)
        {
            try { await worker.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (OperationCanceledException) when (Stop.IsCancellationRequested) { }
        }

        public void Dispose()
        {
            Loop.Dispose();
            Stop.Dispose();
        }
    }

    private static async Task CheckWait(GameButtonCommand? button)
    {
        using var s = new Scenario();
        s.Send(0, false);
        bool enteredOverdue = false, moved = false, pressed = false;
        s.Loop.TestBoundary = (phase, due) =>
        {
            if (phase == OutputLoop.Boundary.WaitPrepared) s.AdvanceTo(due);
            if (phase == OutputLoop.Boundary.WaitEntering && due <= s.Now) enteredOverdue = true;
        };
        await s.Done(s.Start(report =>
        {
            if (!moved)
            {
                moved = true;
                s.Send(66, validMs: button.HasValue ? 150 : 25);
                if (button is { } action) s.Send(0, false, validMs: 80, command: action);
            }
            else if (report.Start) pressed = true;
            else if (button.HasValue ? pressed : report.IsNeutral) s.Stop.Cancel();
        }));
        Check(!enteredOverdue, "worker entered an OS wait after its absolute deadline");
        Console.WriteLine($"PASS overdue wait entry skipped before {(button.HasValue ? "Start release" : "source expiry")}");
    }

    private static async Task CheckNotification(OutputLoop.Boundary boundary)
    {
        using var s = new Scenario();
        s.Send(0, false);
        int calls = 0;
        s.Loop.TestBoundary = (phase, _) =>
        {
            if (phase != boundary || ++calls != 2) return;
            s.Advance(8);
            for (short steer = 10; steer <= 12; steer++) s.Send(steer);
        };
        await s.Done(s.Start(report =>
        {
            if (report.Steering == 12) s.Stop.Cancel();
        }));
        Check(s.Reports.Count(r => r.Steering != 0) == 1, "a coalesced notification must use latest movement");
        Console.WriteLine($"PASS latest movement wakes the worker at {boundary}");
    }

    private static async Task CheckSelection(string interleaving)
    {
        using var s = new Scenario();
        s.Send(0, false);
        s.Advance(10);
        bool invalidated = false;
        bool selectionMade = false;
        s.Loop.TestBoundary = (phase, steering) =>
        {
            if (phase != OutputLoop.Boundary.SubmitPrepared || steering != 11 || selectionMade) return;
            selectionMade = true;
            switch (interleaving)
            {
                case "new epoch": s.Send(0, false, 2); s.Send(22, epoch: 2); break;
                case "same epoch disarm": s.Send(0, false); s.Send(22); break;
                case "armed neutral": s.Send(0); s.Send(22); break;
                case "cancel": s.Stop.Cancel(); break;
                case "expiry": s.Advance(150); break;
                case "new movement": s.Send(22); break;
                case "cancel press": s.Send(0, false, validMs: 40, command: GameButtonCommand.Cancel); break;
                case "expired press": s.Advance(50); break;
            }
            invalidated = true;
        };
        bool initial = true;
        await s.Done(s.Start(report =>
        {
            if (initial)
            {
                initial = false;
                s.Advance(8);
                s.Send(11);
                if (interleaving is "cancel press" or "expired press")
                    s.Send(0, false, validMs: 45, command: GameButtonCommand.Pulse);
            }
            else if (invalidated)
            {
                if (report.Steering != 22 && interleaving is "new epoch" or "same epoch disarm" or "armed neutral")
                    s.Advance(8);
                else s.Stop.Cancel();
            }
        }));
        var reports = s.Reports.ToArray();
        Check(selectionMade, "fixture did not reach the selection boundary");
        if (interleaving is "new epoch" or "same epoch disarm" or "armed neutral")
            Check(reports.Skip(1).SequenceEqual(new PadReport[] { default, new(22, 0, 0) }),
                $"{interleaving} did not preserve the neutral barrier without submitting revoked movement");
        else if (interleaving is "new movement" or "cancel press" or "expired press")
            Check(reports.Length == 2 && reports[1] == new PadReport(11, 0, 0),
                $"{interleaving} should preserve the selected analog report without a canceled button press");
        else
            Check(reports.Skip(1).All(r => r.IsNeutral), $"{interleaving} submitted invalid movement");
        Console.WriteLine($"PASS submission boundary handles {interleaving}");
    }

    private static async Task CheckCompactEvidence()
    {
        using var s = new Scenario(captureGaps: true);
        string directory = Path.Combine(Path.GetTempPath(), "DriveBench-gap-" + Guid.NewGuid());
        var previous = Environment.GetEnvironmentVariable(LatencyTrace.DirectoryVariable);
        Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable, directory);
        try
        {
            var trace = new LatencyTrace("host-gap-check");
            s.Send(0, false);
            int produced = 0, advanced = 0;
            s.Loop.TestBoundary = (phase, _) =>
            {
                if (phase == OutputLoop.Boundary.BeforeSelection && produced > advanced)
                {
                    advanced = produced;
                    s.Advance(55);
                }
                if (phase == OutputLoop.Boundary.BeforeStatusGate && produced == 40)
                    s.Advance(60);
                if (phase == OutputLoop.Boundary.AfterStatusGate && produced == 60)
                    s.Advance(65);
                if (phase == OutputLoop.Boundary.AfterCompactRecording && produced == 80)
                    s.Advance(70);
            };
            await s.Done(s.Start(_ =>
            {
                if (++produced == 131) s.Stop.Cancel();
                else s.Send((short)produced);
            }, trace));
            Check(!Directory.Exists(directory), "compact worker wrote files before explicit export");
            trace.SaveCompact();
            var rows = File.ReadAllLines(Directory.GetFiles(directory).Single());
            var admissions = rows.Where(row => row.StartsWith("outlier,HostGapAdmission,")).ToArray();
            var waits = rows.Where(row => row.StartsWith("outlier,HostGapWait,")).ToArray();
            var previousWork = rows.Where(row => row.StartsWith("outlier,HostGapPreviousWork,")).ToArray();
            var selectionWork = rows.Where(row => row.StartsWith("outlier,HostGapSelectionWork,")).ToArray();
            Check(admissions.Length == 128 && waits.Length == 128 && previousWork.Length == 128 &&
                selectionWork.Length == 128 &&
                rows.Any(r => r.StartsWith("coverage,HostGapAdmission,130,0,130,2,")),
                "exceptional Host evidence did not retain its bounded tail");
            bool foundStatus = false, foundRecording = false, foundIteration = false;
            for (int i = 0; i < admissions.Length; i++)
            {
                string[] admission = admissions[i].Split(','), wait = waits[i].Split(',');
                string[] prior = previousWork[i].Split(','), selection = selectionWork[i].Split(',');
                Check(admission[2..6].SequenceEqual(wait[2..6]) &&
                    admission[2..6].SequenceEqual(prior[2..6]) &&
                    admission[2..6].SequenceEqual(selection[2..6]), "gap evidence describes different selections");
                Check(wait[6] == "0" && wait[7] == "0" && wait[8] == "0", "injected non-wait gap claimed recorded wait activity");
                foundStatus |= long.Parse(prior[8]) - long.Parse(prior[7]) >= 59_999;
                foundRecording |= long.Parse(prior[11]) - long.Parse(prior[9]) >= 64_999;
                foundIteration |= long.Parse(selection[6]) - long.Parse(prior[11]) >= 69_999;
                Check(long.Parse(admission[8]) <= long.Parse(admission[9]) &&
                    long.Parse(admission[9]) <= long.Parse(admission[5]) &&
                    long.Parse(admission[5]) < long.Parse(admission[11]),
                    "gap eligibility must lie between admission and selection inside the current deadline");
            }
            Check(foundStatus && foundRecording && foundIteration, "worker phases did not distinguish injected non-wait delays");
            Console.WriteLine("PASS bounded gap evidence correlates admission, preceding completion work and next selection; injected non-wait delays are distinguishable");
        }
        finally
        {
            Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable, previous);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task CheckPostWakeEvidence()
    {
        using var s = new Scenario(captureGaps: true);
        string directory = Path.Combine(Path.GetTempPath(), "DriveBench-post-wake-" + Guid.NewGuid());
        string instance = "DriveBench-" + Guid.NewGuid().ToString("N");
        using var supervisor = HostWorkerCheckpoint.TryOpen(instance, supervisor: true);
        using var worker = HostWorkerCheckpoint.TryOpen(instance, supervisor: false);
        var previous = Environment.GetEnvironmentVariable(LatencyTrace.DirectoryVariable);
        Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable, directory);
        try
        {
            var trace = new LatencyTrace("post-wake-check");
            s.Send(0, false);
            bool supplied = false;
            s.Loop.TestBoundary = (phase, _) =>
            {
                switch (phase)
                {
                    case OutputLoop.Boundary.WaitPrepared when !supplied:
                        supplied = true;
                        s.Advance(17);
                        s.Send(39, validMs: 160);
                        break;
                    case OutputLoop.Boundary.BeforeWaitReturnCheckpoint: s.Advance(7); break;
                    case OutputLoop.Boundary.AfterWaitReturnCheckpoint: s.Advance(11); break;
                    case OutputLoop.Boundary.ContinuingAfterWait: s.Advance(61); break;
                }
            };
            await s.Done(s.Start(report => { if (report.Steering == 39) s.Stop.Cancel(); }, trace, worker));
            trace.SaveCompact();
            var rows = File.ReadAllLines(Directory.GetFiles(directory).Single());
            var wake = rows.Single(r => r.StartsWith("outlier,HostGapPostWake,")).Split(',');
            var selected = rows.Single(r => r.StartsWith("outlier,HostGapSelectionWork,")).Split(',');
            Check(wake[2..6].SequenceEqual(selected[2..6]) && wake[10] == selected[7] && wake[12] == "1",
                "wait did not correlate to the immediate next iteration");
            long Us(int field) => long.Parse(wake[field]);
            Check(Math.Abs(Us(10) - Us(9) - 61_000) <= 1 && Math.Abs(Us(9) - Us(6) - 18_000) <= 1,
                "the wake record moved the injected back-edge delay into wait or selection");
            Check(worker == null ? Us(7) == 0 && Us(8) == 0 :
                Math.Abs(Us(8) - Us(7) - 7_000) <= 1 && Math.Abs(Us(9) - Us(8) - 11_000) <= 1,
                "checkpoint evidence did not distinguish its boundaries or absence");
            Console.WriteLine("PASS post-wake checkpoint, continuation and following-iteration timestamps");
        }
        finally
        {
            Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable, previous);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

}
