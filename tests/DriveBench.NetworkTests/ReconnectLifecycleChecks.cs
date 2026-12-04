using System.Diagnostics;
using System.Net;
using DriveBench.Core;
using DriveBench.Transport;

internal static class ReconnectLifecycleChecks
{
    public static async Task Run()
    {
        VerifyProgressTrace();
        await VerifyWatchdogOrdering();
        await VerifyIdleAndMissingStatus();
        await VerifyProcessExit();
        await ReconnectStress();
    }

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }
    private static void VerifyProgressTrace()
    {
        string variable = HostProgressTrace.EnvironmentVariable;
        string? old = Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable, "1");
            string instance = "DriveBench-" + Guid.NewGuid().ToString("N");
            using var supervisor = HostProgressTrace.TryOpen(instance, supervisor: true);
            using var writer = HostProgressTrace.TryOpen(instance, supervisor: false);
            if (!OperatingSystem.IsWindows() || !FlightRecording.HostEnabled)
            {
                Check(supervisor == null && writer == null, "unavailable progress map must use ordinary watchdog diagnostics");
                Console.WriteLine("PASS watchdog trace fallback when Host recording is off or the platform does not support the map");
                return;
            }
            Check(supervisor != null && writer != null, "could not open the optional Windows progress map");
            long now = Stopwatch.GetTimestamp();
            writer!.Mark(HostProgressTrace.Point.SubmitStarted, now - Stopwatch.Frequency / 10);
            string report = supervisor!.Describe(now);
            Check(report.Contains("host-submit-start-age-ms=100.0") &&
                report.Contains("host-submit-return-age-ms=missing"), "shared progress markers were not observed");
            Console.WriteLine("PASS optional Windows progress map distinguishes submit entry from return");
        }
        finally { Environment.SetEnvironmentVariable(variable, old); }
    }

    internal static async Task VerifyWatchdogOrdering()
    {
        long Ms(int ms) => Stopwatch.Frequency * ms / 1000;
        for (int i = 0; i < 300; i++)
        {
            await using var host = new HostConnection();
            long now = Ms(10_000);
            host.ObserveStatus(new(now - Ms(151), 0, 1, default, LeaseState.Idle, false, false), now - Ms(150));
            host.Disarm();
            int expiry = 0, faults = 0;
            host.SourceLeaseExpired += _ => expiry++;
            host.Interrupted += _ => faults++;
            // An old epoch may complete after a new neutral epoch is issued.
            host.ObserveStatus(new(now - Ms(25), 0, 1, default, LeaseState.Expired, false, false), now - Ms(24));
            host.ObserveStatus(new(now - Ms(10), 0, 2, default, LeaseState.Idle, false, false), now - Ms(8));
            Check(host.CanArm && expiry == 0, "old expiry disturbed the new neutral epoch");
            Check(!host.CheckWatchdog(now, now - Ms(500), now - Ms(25)), "new progress must prevent a stale trip");
            host.ObserveStatus(new(now - Ms(10), 0, 2, default, LeaseState.Idle, false, false), now + Ms(130));
            Check(!host.CheckWatchdog(now + Ms(140), now - Ms(500), now + Ms(115)), "150 ms boundary changed");
            Check(host.CheckWatchdog(now + Ms(141), now - Ms(500), now + Ms(116)), "stalled progress escaped watchdog");
            host.ObserveStatus(new(now + Ms(142), 0, 2, default, LeaseState.Idle, false, false), now + Ms(142));
            Check(!host.Ready && faults == 1, "late status resurrected a failed host");
        }
        Console.WriteLine("PASS 300 watchdog/epoch ordering cases, including duplicate status, exact threshold and late readiness");
    }

    private static async Task VerifyIdleAndMissingStatus()
    {
        await using (var host = await LoopbackOutputHost.Connect("DriveBench-idle-delay"))
        {
            long previous = host.LocalCompletion;
            await Task.Delay(1000);
            Check(host.Bridge.CanArm && host.LocalCompletion > previous, "healthy idle output failed");
            var interrupted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            host.Bridge.Interrupted += _ => interrupted.TrySetResult();
            host.SendStatus = false;
            await interrupted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Check(!host.Bridge.Ready, "unobservable status left the owner available");
            long failed = host.LocalCompletion;
            await host.Wait(() => host.LocalCompletion > failed, "host keeps making progress with status gated");
            Check(host.Bridge.WatchdogTiming?.Contains("last-status-received-age-ms=") == true,
                "withheld feedback should fail closed with diagnostic timing");
        }
        await using (var host = await LoopbackOutputHost.Connect("DriveBench-stall"))
        {
            var interrupted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            host.Bridge.Interrupted += _ => interrupted.TrySetResult();
            host.CompleteOutput = false;
            await interrupted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Check(!host.Bridge.Ready, "stalled output with repeated status left the owner available");
            Check(host.Bridge.WatchdogTiming?.Contains("host-completion-age-ms=") == true,
                "duplicate completion cannot keep an actually stalled host alive");
        }
        Console.WriteLine("PASS healthy idle, withheld feedback with live backend, and actual completion stall");
    }

    internal static async Task VerifyRetirementRetry(string dotnet, string assembly)
    {
        await using var bridge = new HostConnection();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await bridge.StartAsync(dotnet, false, timeout.Token, assembly);
        int pid = 0;
        try
        {
            await bridge.DisposeAsync(process =>
            {
                pid = process.Id;
                throw new IOException("Injected failure confirming Host exit");
            });
            throw new InvalidOperationException("Host shutdown swallowed a failed retirement");
        }
        catch (IOException ex) when (ex.Message == "Injected failure confirming Host exit") { }
        Check(!bridge.Ready && pid != 0, "failed retirement must revoke output readiness");
        await bridge.DisposeAsync(async process =>
        {
            Check(process.Id == pid, "retry must use the same retained child process");
            await HostConnection.EnsureProcessStoppedAsync(process);
            Check(process.HasExited, "retry must confirm child exit");
        });
        Console.WriteLine("PASS failed Host retirement keeps the child handle for a safe retry");
    }

    private static async Task VerifyProcessExit()
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(ReconnectLifecycleChecks).Assembly.Location);
        start.ArgumentList.Add("--idle-test-child");
        using var child = Process.Start(start) ?? throw new IOException("test child startup failed");
        try
        {
            await HostConnection.EnsureProcessStoppedAsync(child);
            Check(child.HasExited, "process stop returned before exit");
        }
        finally { if (!child.HasExited) child.Kill(entireProcessTree: true); }
        Console.WriteLine("PASS real child exit confirmed after forced termination");
    }

    private static async Task ReconnectStress()
    {
        var slot = new OutputSlot();
        var retired = new FakeOutput();
        var current = new FakeOutput();
        slot.Replace(retired);
        await using var receiver = new RemoteReceiver(slot);
        receiver.Start(IPAddress.Loopback, 0, 0);
        var token = receiver.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
        Check(receiver.TryPrepareOutputRecovery(() => slot.Replace(null)), "released output cannot detach");
        receiver.InstallOutput(current);
        var sessions = new HashSet<ulong>();
        int overlaps = 0;
        for (int cycle = 0; cycle < 120; cycle++)
        {
            await using var phone = await TestPhone.Connect(receiver, token, resume: cycle != 0);
            token = phone.Credential;
            phone.SendPeriodUs = 16_667;
            Check(sessions.Add(phone.Session), "reconnect reused a session");
            await phone.Wait(() => receiver.View.Sync && phone.Ready && phone.NeutralFeedback, "new session ready");
            Check(!receiver.View.Armed && current.Report.IsNeutral, "reconnect transferred authority");
            phone.Arm();
            await phone.Wait(() => phone.Armed && receiver.View.Armed, "explicit Resume");
            phone.Throttle = 65_535;
            await phone.Wait(() => current.Report.Throttle == 255, "fresh output");
            var epoch = receiver.View.Epoch;
            receiver.OutputHostInterrupted(retired, "stale host event", "test retired owner");
            receiver.OutputSourceExpired(long.MaxValue, retired);
            Check(receiver.View.Armed && receiver.View.Epoch == epoch, "retired owner stopped new input");
            if (cycle % 15 == 0)
            {
                try
                {
                    await using var overlap = await TestPhone.Connect(receiver, token, resume: true);
                    throw new InvalidOperationException("overlapping reconnect took an active session");
                }
                catch (IOException) { overlaps++; }
                Check(receiver.View.Armed && receiver.View.Epoch == epoch, "overlap disturbed the current session");
            }
            if (cycle % 2 == 0)
            {
                phone.Stop();
                await phone.Wait(() => !phone.Armed && !receiver.View.Armed && current.Report.IsNeutral, "Stop acknowledged");
            }
            if (cycle == 119)
            {
                receiver.OutputHostInterrupted(current, "simulated current host fault", "test current owner");
                await phone.Wait(() => !phone.Armed && !receiver.View.Armed && current.Report.IsNeutral, "current host fault neutralizes");
            }
            await phone.Close();
            await phone.Wait(() => !receiver.View.Connected && current.Report.IsNeutral, "prior TLS session retired");
            await TestPhone.WaitForReceiverControlWorkers(receiver);
        }
        Check(overlaps == 8, "overlapping reconnect cases not exercised");
        Check(receiver.ReceiveTimingReport.Contains("Ignored interruption from non-current output") &&
            receiver.ReceiveTimingReport.Contains("Ignored lease expiry from non-current output"),
            "discarded output callbacks were not recorded");
        Console.WriteLine("PASS 120 real TLS/UDP connect–arm–close cycles, including 60 Stop-then-close and 8 concurrent reconnect rejects");
    }
}
