using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using DriveBench.Core;
using DriveBench.Transport;

internal static class ReceiverLifecycleChecks
{
    internal static async Task Run()
    {
        var admission = new Admission();
        const long replaced = 1_000_000;
        Require(admission.Clock.Observe(900_000, 900_000, 900_000, 900_000), "clock initialized");
        admission.InvalidateNeutral(replaced);
        var prior = new InputPacket(2, 1, 1, replaced - 2_000, replaced - 3_000, 1, 0, 0, 0, 0, 1_000);
        Require(!admission.Accept(prior, 1, replaced + 5_000, out _) &&
            admission.LastRejection == "BeforeOutputReplacement", "delayed pre-replacement neutral packet rejected while still inside packet age limit");
        var current = prior with { Sequence = 2, SentUs = replaced + 3_000, SampleUs = replaced + 2_000 };
        Require(admission.Accept(current, 1, replaced + 5_000, out _), "fresh neutral packet after replacement accepted");

        using var occupied = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int udpPort = ((IPEndPoint)occupied.Client.LocalEndPoint!).Port;
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int tcpPort = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        for (int i = 0; i < 3; i++)
        {
            await using var receiver = new RemoteReceiver(new FakeOutput());
            try
            {
                receiver.Start(IPAddress.Loopback, tcpPort, udpPort);
                throw new InvalidOperationException("UDP port conflict was ignored");
            }
            catch (SocketException) { }
            receiver.Start(IPAddress.Loopback, tcpPort, 0);
        }

        var slot = new OutputSlot();
        await using (var receiver = new RemoteReceiver(slot))
        {
            receiver.Start(IPAddress.Loopback, 0, 0);
            Require(receiver.TryPrepareOutputRecovery(() => slot.Replace(null)), "initial Host can start before pairing");
            receiver.InstallOutput(new FakeOutput());
            Require(!receiver.View.Connected && receiver.View.Message == "Controller ready · Waiting for phone",
                "successful first Host startup publishes ready instead of interrupted");
        }

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (var receiver = new RemoteReceiver(new FakeOutput(), _ =>
        {
            entered.TrySetResult();
            return release.Task;
        }))
        {
            receiver.Start(IPAddress.Loopback, tcpPort, 0);
            var invite = receiver.OpenPairing(IPAddress.Loopback)!.Value;
            await using var phone = await TestPhone.Connect(receiver, invite.Text.Split("token=")[1], false, automatic: true);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            try
            {
                await receiver.DisposeAsync();
                throw new InvalidOperationException("Shutdown did not report the pending worker");
            }
            catch (IOException e) when (e.InnerException is TimeoutException)
            {
                await using var probeReceiver = new RemoteReceiver(new FakeOutput());
                probeReceiver.Start(IPAddress.Loopback, tcpPort, 0);
            }
            finally { release.TrySetResult(); }
            await receiver.DisposeAsync();
        }

        await using var host = new HostConnection();
        long first = Stopwatch.GetTimestamp();
        var expected = new PadReport(2300, 34, 57, Start: true);
        var state = new ObservedController(expected.ButtonMask, expected.Brake, expected.Throttle, expected.Steering, 0, 0, 0, 4);
        var pending = ControllerVerification.Read(-1, expected, _ => throw new InvalidOperationException("must wait for index"));
        var unavailable = ControllerVerification.Read(1, expected, _ => (1167, default));
        var missingDll = ControllerVerification.Read(1, expected, _ => throw new DllNotFoundException());
        var mismatch = ControllerVerification.Read(1, expected, _ => (0, state with { Buttons = 0 }));
        var matches = ControllerVerification.Read(1, expected, _ => (0, state));
        Require(pending.Kind == VerificationKind.PlayerIndexPending && unavailable.Kind == VerificationKind.ReadUnavailable &&
            unavailable.Error == 1167 && unavailable.Observed is null && missingDll.Error != 0 &&
            mismatch.Kind == VerificationKind.Mismatch && mismatch.Observed?.Buttons == 0 &&
            matches.Kind == VerificationKind.Match && matches.Observed == state, "distinguish unavailable from observed analog and Start state");
        void Complete(int seconds, ControllerVerification verification, bool real = true)
        {
            long at = first + seconds * Stopwatch.Frequency;
            host.ObserveStatus(new HostStatus(at, 0, 1, default, LeaseState.Idle, real,
                verification.Kind == VerificationKind.Match) { Verification = verification }, at);
        }
        Complete(0, pending);
        Require(host.Readback == OutputReadback.Verifying && host.CanArm, "enumeration does not change readiness");
        Complete(1, pending);
        Require(host.Readback == OutputReadback.VerificationUnavailable, "missing index never claims a mismatch");
        Complete(2, unavailable);
        Complete(3, unavailable);
        Require(host.Readback == OutputReadback.VerificationUnavailable && host.CanArm, "native error never claims a mismatch");
        Complete(4, mismatch);
        Require(host.Readback == OutputReadback.Verifying, "first observed mismatch starts a grace period");
        Complete(5, mismatch);
        Require(host.Readback == OutputReadback.PersistentMismatch && host.CanArm, "persistent mismatch is visible without changing readiness");
        Complete(6, matches);
        Require(host.Readback == OutputReadback.Matches, "matching output clears the warning");
        Complete(5, mismatch);
        Require(host.Readback == OutputReadback.Matches, "late mismatch cannot replace newer observed state");
        Complete(7, default);
        Complete(8, default);
        Require(host.Readback == OutputReadback.VerificationUnavailable, "legacy false is unclassified");
        Complete(9, new(VerificationKind.DryRun), real: false);
        Require(host.Readback == OutputReadback.DryRun, "dry run remains distinct");
        using var export = new MemoryStream();
        FlightRecorder.Receiver.WriteZip(export, 1, null, null, null, null);
        export.Position = 0;
        using var zip = new ZipArchive(export);
        using var manifest = JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
        var entry = Assembly.GetEntryAssembly()!;
        Require(manifest.RootElement.GetProperty("build").GetString() ==
            entry.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            "diagnostic build comes from the process entry assembly");
        Require(manifest.RootElement.GetProperty("source_revision").GetString() ==
            entry.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "SourceRevision")?.Value,
            "diagnostic revision comes from packaged metadata");
        Console.WriteLine("PASS busy-port retry, delayed Receiver shutdown, and XInput readback status");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
