using System.Diagnostics;
using DriveBench.Core;
using DriveBench.Host;

internal static class MovementWaitChecks
{
    internal static async Task Run()
    {
        await Exercise("creation failure");
        await Exercise("eligible at seven milliseconds");
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134)) return;
        foreach (string scenario in new[] { "native expiry", "new input", "cancel", "late wake", "arm failure", "source deadline" })
            await Exercise(scenario);
    }

    internal static async Task Benchmark()
    {
        string? previousTrace = Environment.GetEnvironmentVariable(LatencyTrace.DirectoryVariable);
        string folder = Path.Combine(Path.GetTempPath(), "DriveBench-movement-waits-" + Guid.NewGuid());
        try
        {
            foreach (bool record in new[] { true, false })
            {
                Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable, record ? folder : null);
                foreach (bool precise in record ? new[] { false, true } : new[] { true, false })
                    await Measure(precise, record);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable, previousTrace);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    private static async Task Measure(bool precise, bool record)
    {
        const int samples = 450;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var trace = new LatencyTrace($"spacing-{precise}-{record}");
        using var loop = new OutputLoop(precise, trace.Compact);
        Check(loop.PreciseMovementWait == precise, "comparison timer availability changed");
        var timedWakeUs = new List<long>(samples);
        var freshIntervalUs = new List<long>(samples);
        long due = 0, previous = 0;
        int waits = 0, nativeWakes = 0, reports = 0;
        loop.TestBoundary = (phase, value) =>
        {
            if (phase == OutputLoop.Boundary.WaitEntering) { due = value; waits++; }
            if (phase == OutputLoop.Boundary.WaitReturned && (value == 2 || value == WaitHandle.WaitTimeout))
            {
                if (value == 2) nativeWakes++;
                timedWakeUs.Add(LatencyTrace.ToUs(Math.Max(0, Stopwatch.GetTimestamp() - due)));
            }
        };
        using var process = Process.GetCurrentProcess();
        var cpuStart = process.TotalProcessorTime;
        long start = Stopwatch.GetTimestamp();
        Feed(0, false);
        await loop.RunAsync(report =>
        {
            long at = Stopwatch.GetTimestamp();
            Check(report.Steering == reports, "unexpected order, repeat or neutralization in paced fixture");
            if (previous != 0 && reports > 1) freshIntervalUs.Add(LatencyTrace.ToUs(at - previous));
            previous = at;
            if (++reports <= samples) Feed((short)reports, true);
            else stop.Cancel();
        }, _ => true, false, trace, "DriveBench-spacing-measure", stop.Token);
        process.Refresh();
        Check(reports == samples + 1 && timedWakeUs.Count >= samples / 2 && (nativeWakes > 0) == precise,
            "insufficient timer-wake or submitted-output evidence");
        trace.SaveCompact();
        string mode = precise ? "precise" : "managed";
        Console.WriteLine(FormattableString.Invariant(
            $"{mode} recording={record} reports={samples} waits={waits} timed_wakes={timedWakeUs.Count} native_wakes={nativeWakes} overshoot_p50_p95_p99_max_us={Describe(timedWakeUs)} fresh_p50_p95_p99_max_us={Describe(freshIntervalUs)} fresh_ge_20ms={freshIntervalUs.Count(us => us >= 20_000)} elapsed_ms={Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} cpu_ms={(process.TotalProcessorTime - cpuStart).TotalMilliseconds:F1} verifies_all=True"));

        void Feed(short steering, bool armed)
        {
            long now = Stopwatch.GetTimestamp();
            Check(loop.Accept(new((ulong)steering + 1, now, now + Stopwatch.Frequency / 5, 1,
                armed, new(steering, 0, 0))), "controlled fresh frame rejected");
        }

        static string Describe(List<long> values)
        {
            values.Sort();
            return string.Join("/", new[] { .50, .95, .99, 1.0 }.Select(p => values[(int)Math.Ceiling(p * values.Count) - 1]));
        }
    }

    private static async Task Exercise(string scenario)
    {
        bool alreadyEligible = scenario == "eligible at seven milliseconds";
        bool creationFailure = scenario == "creation failure" || alreadyEligible;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var timer = creationFailure ? null : MovementWakeTimer.TryCreate();
        var handle = timer?.Handle.SafeWaitHandle;
        Check(creationFailure || timer != null, "could not create the native high-resolution timer");
        long now = Stopwatch.GetTimestamp();
        long lastDue = 0;
        long movementDue = now + Stopwatch.Frequency * 6 / 1000;
        long beforeWait = 0;
        ulong sequence = 0;
        int waits = 0;
        bool nativeWake = false;
        bool managedTimeout = false;
        bool interruptedByInput = false;
        bool cancelledInWait = false;
        var reports = new List<short>();
        using (var loop = new OutputLoop(createTimer: () => (timer, creationFailure ? 5 : null)))
        {
            loop.TestClock = () => now;
            loop.TestTimerArmError = scenario is "arm failure" or "source deadline" ? 5 : null;
            loop.TestBoundary = (phase, value) =>
            {
                if (phase == OutputLoop.Boundary.WaitEntering)
                {
                    lastDue = value;
                    beforeWait = Stopwatch.GetTimestamp();
                    if (++waits != 2) return;
                    if (scenario != "source deadline")
                        Check(value == movementDue, "movement wait did not target the exact 6 ms deadline");
                    if (scenario == "new input") Send(12, validMs: 150);
                    if (scenario == "cancel") stop.Cancel();
                    // Hold the writer past the already armed deadline. WaitAny can then
                    // distinguish the pending timer signal from an expiring managed timeout.
                    if (scenario is "native expiry" or "late wake") Thread.Sleep(25);
                }
                if (phase != OutputLoop.Boundary.WaitReturned) return;
                if (value == 0) cancelledInWait = true;
                if (value == 1 && waits == 2 && scenario == "new input")
                {
                    interruptedByInput = true;
                    now = lastDue;
                }
                if (value == 2)
                {
                    nativeWake = true;
                    Check(Stopwatch.GetElapsedTime(beforeWait).TotalMilliseconds < 150, "one-shot did not fire within the watchdog window");
                    now = scenario == "late wake" ? now + Stopwatch.Frequency / 10 : lastDue;
                }
                if (value == WaitHandle.WaitTimeout)
                {
                    managedTimeout = true;
                    now = lastDue;
                }
                if (scenario == "arm failure") loop.TestTimerArmError = null;
            };

            void Send(short steering, int validMs, bool armed = true)
            {
                Check(loop.Accept(new(++sequence, now, now + Stopwatch.Frequency * validMs / 1000, 1,
                    armed, new(steering, 0, 0))), "movement fixture rejected a frame");
            }

            Send(0, 150, armed: false);
            await loop.RunAsync(report =>
            {
                reports.Add(report.Steering);
                if (reports.Count == 1)
                {
                    now += alreadyEligible ? Stopwatch.Frequency * 7 / 1000 : Stopwatch.Frequency * 3 / 2000;
                    Send(11, scenario == "source deadline" ? 4 : 50);
                    return;
                }
                if (!report.IsNeutral) Check(now >= movementDue, "movement submitted before its 6 ms floor");
                stop.Cancel();
            }, _ => true, false, new LatencyTrace("movement-wait"), "DriveBench-movement-wait", stop.Token)
                .WaitAsync(TimeSpan.FromSeconds(5));

            switch (scenario)
            {
                case "eligible at seven milliseconds":
                    Check(waits <= 1 && reports.SequenceEqual(new short[] { 0, 11 }),
                        "fresh movement already eligible at 7 ms entered a spacing wait");
                    break;
                case "creation failure":
                    Check(managedTimeout && reports.SequenceEqual(new short[] { 0, 11 }) &&
                        loop.MovementWaitProfile.Contains("unavailable (Win32 5)"), "creation failure did not use managed waiting");
                    break;
                case "arm failure":
                    Check(!nativeWake && managedTimeout && reports.SequenceEqual(new short[] { 0, 11 }) &&
                        loop.MovementWaitProfile.Contains("arm failed (Win32 5)"), "arm failed or retried outside managed fallback");
                    break;
                case "source deadline":
                    Check(!nativeWake && managedTimeout && loop.MovementWaitProfile.Contains("arm failed (Win32 5)") && reports.SequenceEqual(new short[] { 0, 0 }),
                        "source timer arm failure did not fall back safely");
                    break;
                case "new input":
                    Check(interruptedByInput && reports.SequenceEqual(new short[] { 0, 12 }), "new input did not interrupt the native wait");
                    break;
                case "cancel":
                    Check(cancelledInWait && reports.SequenceEqual(new short[] { 0 }), "cancellation did not interrupt the native wait");
                    break;
                case "late wake":
                    Check(nativeWake && reports.SequenceEqual(new short[] { 0, 0 }),
                        $"late wake failed: native={nativeWake}, managedTimeout={managedTimeout}, profile={loop.MovementWaitProfile}, reports={string.Join(',', reports)}");
                    break;
                default:
                    Check(nativeWake && reports.SequenceEqual(new short[] { 0, 11 }),
                        $"native wake failed: native={nativeWake}, managedTimeout={managedTimeout}, profile={loop.MovementWaitProfile}, reports={string.Join(',', reports)}");
                    break;
            }
        }
        Check(handle == null || handle.IsClosed, "retiring the output loop leaked the timer handle");
        Console.WriteLine($"PASS precise movement wait {scenario} and handle retirement");
    }

    private static void Check(bool condition, string failure)
    {
        if (!condition) throw new InvalidOperationException(failure);
    }
}
