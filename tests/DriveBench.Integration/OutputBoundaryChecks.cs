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

        internal Scenario()
        {
            Loop = new() { TestClock = () => Now };
        }

        internal void Send(short steer, bool armed = true, uint epoch = 1, int validMs = 150,
            GameButtonCommand command = GameButtonCommand.None)
        {
            Check(Loop.Accept(new(++_sequence, Now, Now + validMs * Stopwatch.Frequency / 1000,
                epoch, armed, new(steer, 0, 0), command)), "fixture input was rejected");
        }

        internal Task Start(Action<PadReport> onReport, HostWorkerCheckpoint? checkpoint = null) => Loop.RunAsync(report =>
        {
            Reports.Enqueue(report);
            onReport(report);
        }, _ => true, false, Stop.Token, checkpoint: checkpoint);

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

}
