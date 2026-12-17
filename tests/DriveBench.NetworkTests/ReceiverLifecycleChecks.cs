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
            Require(!receiver.View.Connected && receiver.View.Message == "Waiting for phone",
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

        foreach (bool pcClose in new[] { true, false })
        {
            var output = new FakeOutput();
            await using var receiver = new RemoteReceiver(output);
            receiver.Start(IPAddress.Loopback, 0, 0);
            var invite = receiver.OpenPairing(IPAddress.Loopback)!.Value;
            await using var phone = await TestPhone.Connect(receiver, invite.Text.Split("token=")[1], false, automatic: true);
            phone.AutoActivate = true;
            await phone.Wait(() => phone.Armed, "automatic activation");
            phone.Throttle = ushort.MaxValue;
            await phone.Wait(() => output.Report.Throttle > 0, "driving before close");
            if (pcClose) await receiver.CloseFromPcAsync();
            else receiver.StopInput("Output fault", terminal: true);
            await phone.Wait(() => phone.Terminal, "authenticated terminal acknowledgment");
            Require(!phone.Armed && output.Report.IsNeutral && phone.TerminalCause == (pcClose ? "receiverClosing" : null),
                "window close and genuine output faults release controls with distinct authenticated outcomes");
        }

        var noReply = new FakeOutput();
        await using (var receiver = new RemoteReceiver(noReply))
        {
            receiver.Start(IPAddress.Loopback, 0, 0);
            var invite = receiver.OpenPairing(IPAddress.Loopback)!.Value;
            await using var phone = await TestPhone.Connect(receiver, invite.Text.Split("token=")[1], false, automatic: true);
            phone.AutoActivate = true;
            await phone.Wait(() => phone.Armed, "activation before silent peer");
            phone.Throttle = ushort.MaxValue;
            await phone.Wait(() => noReply.Report.Throttle > 0, "active output before silent peer");
            var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releasePeer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            phone.BeforeControlReply = () => { waiting.TrySetResult(); return releasePeer.Task; };
            try
            {
                await waiting.Task.WaitAsync(TimeSpan.FromSeconds(2));
                receiver.BeginCloseFromPc();
                Require(noReply.Report.IsNeutral && !receiver.View.Armed, "disarm precedes dispatcher cleanup and peer wait");
                uint released = receiver.View.Epoch;
                receiver.BeginCloseFromPc();
                var closing = receiver.CloseFromPcAsync();
                Require(receiver.View.Epoch == released, "joining shutdown cannot withdraw twice");
                await closing.AsTask().WaitAsync(TimeSpan.FromSeconds(2));
                Require(!phone.Terminal && !receiver.View.Connected, "unreachable peer cannot hold shutdown open");
            }
            finally { releasePeer.TrySetResult(); }
        }

        await VerifyActiveReadback();
        await VerifyLanRetirement();
        VerifyControllerInitialization();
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
        Require(host.Readback == OutputReadback.Verifying && !host.CanArm && host.Ready, "enumeration is progress without neutral proof");
        Complete(1, pending);
        Require(host.Readback == OutputReadback.VerificationUnavailable, "missing index never claims a mismatch");
        Complete(2, unavailable);
        Complete(3, unavailable);
        Require(host.Readback == OutputReadback.VerificationUnavailable && !host.CanArm && host.Availability.VerificationWarning, "native error never claims a match");
        Complete(4, mismatch);
        Require(host.Readback == OutputReadback.Verifying, "first observed mismatch starts a grace period");
        Complete(5, mismatch);
        Require(host.Readback == OutputReadback.PersistentMismatch && !host.CanArm &&
            host.Availability.VerificationWarning && !host.Availability.CanArm && host.Ready,
            "persistent mismatch warns without faking neutral or freezing progress");
        Complete(6, ControllerVerification.Read(1, default, _ => (0, default)));
        Require(host.Readback == OutputReadback.Matches && host.CanArm && !host.Availability.VerificationWarning, "matching output clears the warning");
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

    private static async Task VerifyActiveReadback()
    {
        await using var host = new HostConnection();
        await using var receiver = new RemoteReceiver(host);
        receiver.Start(IPAddress.Loopback, 0, 0);
        string token = receiver.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
        await using var phone = await TestPhone.Connect(receiver, token, false, automatic: true);
        long at = Stopwatch.GetTimestamp();
        void Complete(long elapsed, bool match, LeaseState state)
        {
            var report = state == LeaseState.Idle ? default : new PadReport(0, 0, 255);
            var read = ControllerVerification.Read(0, report, _ =>
                (0, new ObservedController(0, 0, match ? report.Throttle : (byte)0, 0, 0, 0, 0, 0)));
            host.ObserveStatus(new HostStatus(at + elapsed, 0, 3, report, state, true, match)
                { Verification = read }, at + elapsed);
        }
        Complete(0, true, LeaseState.Idle); // Opening the invitation and creating the session each disarm.
        phone.AutoActivate = true;
        await phone.Wait(() => phone.Armed, "verified neutral grant");
        Complete(1, false, LeaseState.Armed);
        Complete(Stopwatch.Frequency / 2, false, LeaseState.Armed);
        Require(!host.Availability.VerificationWarning, "brief mismatch escalated");
        Complete(Stopwatch.Frequency / 2 + 1, false, LeaseState.Armed);
        await phone.Wait(() => phone.Reason.Contains("differs"), "readback warning over TLS");
        Require(phone.Armed && host.Ready, "warning must not imply stalled output");
        Complete(Stopwatch.Frequency, true, LeaseState.Armed);
        await phone.Wait(() => phone.Reason == "Driving", "matching output clears TLS warning");
        Console.WriteLine("PASS active mismatch threshold, authenticated warning and matching readback");
    }

    private static async Task VerifyLanRetirement()
    {
        string directory = Path.Combine(Path.GetTempPath(), "DriveBench-lan-test-" + Guid.NewGuid());
        var owner = new FakeOutput();
        var slot = new OutputSlot();
        slot.Replace(owner);
        try
        {
            await using var old = new RemoteReceiver(slot, new TrustedDeviceStore(directory, b => b.ToArray(), b => b.ToArray()));
            old.Start(IPAddress.Loopback, 0, 0, lanPrefixLength: 32);
            using (var remote = new TcpClient(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 0)))
            {
                await remote.ConnectAsync(IPAddress.Loopback, old.ControlPort);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                Require(await remote.GetStream().ReadAsync(new byte[1], deadline.Token) == 0, "off-subnet TCP peer rejected before TLS");
            }
            int tcp = old.ControlPort, udp = old.InputPort;
            string pin = old.Fingerprint;
            var invite = old.OpenPairing(IPAddress.Loopback)!.Value;
            Require(old.SetLanAdmissionSuspended(true) && old.OpenPairing(IPAddress.Loopback) == null &&
                old.View.PairingExpiresUs == 0, "uncertainty revokes outstanding and new invitations");
            Require(old.SetLanAdmissionSuspended(false), "verified listener resumes pairing");
            invite = old.OpenPairing(IPAddress.Loopback)!.Value;
            string token = invite.Text.Split("token=")[1];
            Require(!old.TryRetireLanBinding(onlyIdle: true, out _), "an elective move preserves a current pairing invitation");
            await using var phone = await TestPhone.Connect(old, token, false, persistent: true, automatic: true);
            phone.AutoActivate = true;
            await phone.Wait(() => phone.Armed, "active phone before LAN loss");
            phone.Throttle = ushort.MaxValue;
            await phone.Wait(() => owner.Report.Throttle > 0, "driving before LAN loss");
            Require(old.SetLanAdmissionSuspended(true) && old.LanAdmissionSuspended &&
                old.View.Armed && owner.Report.Throttle > 0, "uncertain metadata preserves authenticated active controls");
            phone.Throttle = 32768;
            await phone.Wait(() => owner.Report.Throttle == 128, "fresh authenticated input still admitted through the fence");
            Require(old.SetLanAdmissionSuspended(false) && old.View.Armed, "verified local metadata reopens admissions without rearming");
            Require(!old.TryRetireLanBinding(onlyIdle: true, out _), "an elective move preserves the active phone");
            Require(old.TryRetireLanBinding(onlyIdle: false, out var retired), "confirmed LAN loss takes the listener offline");
            Require(owner.Report.IsNeutral && slot.Owns(owner), "retirement releases controls while retaining the output owner");
            Require(old.ListeningEndpoint == null && old.OpenPairing(IPAddress.Loopback) == null, "retired generation cannot advertise a listener or invite");
            await retired;
            Require(slot.Owns(owner), "drained listener does not detach output");
            owner.PermitArm = false;
            await using var next = new RemoteReceiver(slot, new TrustedDeviceStore(directory, b => b.ToArray(), b => b.ToArray()));
            next.Start(IPAddress.Loopback, tcp, udp, lanPrefixLength: 32);
            Require(next.Fingerprint == pin, "replacement at the same address retains Receiver identity");
            try
            {
                await using var stale = await TestPhone.Connect(next, token, false, automatic: true);
                throw new InvalidOperationException("replacement accepted the obsolete QR token");
            }
            catch (Exception error) when (error is IOException or InvalidDataException) { }
            await using var reconnected = await TestPhone.Connect(next, phone.Credential, true,
                persistent: true, deviceId: phone.DeviceId, automatic: true, pinnedIdentity: pin);
            reconnected.AutoActivate = true;
            await reconnected.Wait(() => next.View.Sync, "fresh synchronization after LAN rebind");
            Require(!reconnected.Armed && owner.Report.IsNeutral, "new session cannot bypass the Host neutral barrier");
            owner.PermitArm = true;
            await reconnected.Wait(() => reconnected.Armed, "fresh neutral activation after saved reconnect");
            Require(slot.Owns(owner), "same output owner receives the fresh session");
            Console.WriteLine("PASS LAN retirement, same-address listener reuse, saved trust, and retained output neutral barrier");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    private static void VerifyControllerInitialization()
    {
        var enumeration = new ObservedController(0, 0, 0, -3356, -1869, -3255, -848, 1);
        var visible = enumeration;
        var cache = default(ObservedController);
        int writes = 0;
        void Write(ObservedController report)
        {
            if (report != cache) visible = report;
            cache = report;
            writes++;
        }
        Write(default);
        Require(visible == enumeration, "unchanged neutral write is skipped by simulated driver cache");
        int reads = 0;
        var last = ControllerStartup.Verify(
            () => reads++ == 0 ? new(VerificationKind.PlayerIndexPending) :
                ControllerVerification.Read(0, default, _ => (0, visible)),
            seen => { Require(seen.Observed == visible, "mirror introduces no new external pose"); Write(visible); },
            () => Write(default), TimeSpan.FromSeconds(1));
        Require(last.Kind == VerificationKind.Match && visible.Matches(default) && writes == 3,
            "startup requires a new observed match after correcting the enumeration cache");
        foreach (var alternative in new[] { enumeration with { Buttons = 16 }, enumeration with { RightY = 0 }, enumeration })
        {
            int index = 0;
            var blocked = ControllerStartup.Verify(() => ControllerVerification.Read(
                alternative == enumeration ? ++index % 2 : 0, default, _ => (0, alternative)),
                _ => throw new Exception("unsafe mirror"), () => throw new Exception("unexpected submission"),
                TimeSpan.FromMilliseconds(65));
            Require(blocked.Kind == VerificationKind.Mismatch, "unrelated report or changing slot cannot qualify startup");
        }
        int corrected = 0;
        var stuck = ControllerStartup.Verify(() => ControllerVerification.Read(0, default, _ => (0, enumeration)),
            _ => corrected++, () => { }, TimeSpan.FromMilliseconds(65));
        Require(corrected == 1 && stuck.Kind == VerificationKind.Mismatch, "unchanged bad readback fails after one attempt");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
