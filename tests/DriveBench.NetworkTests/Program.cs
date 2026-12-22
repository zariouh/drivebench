using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Diagnostics;
using System.Reflection;
using DriveBench.Core;
using DriveBench.Transport;
#if DB11
if (args is ["--db11-precision"]) { PrecisionChecks.Run(); return; }
#endif
if (args is ["--usb-binding"]) { UsbBindingChecks.Run(); return; }
if (args is ["--db20-replacement"]) { await StatusDeliveryChecks.Replacement(); return; }
if (args is ["--db20-progress"]) { await ProgressChecks.Run(); return; }
// Run in a fresh process with DOTNET_JitDisasm=DriveBench.Transport.RemoteReceiver:ProcessDatagram
// and Receiver tiering disabled. The preparation-only case never starts a socket.
if (args is ["--db19-decision"]) { await DecisionTimeChecks.Run(); return; }
if (args is ["--db16-prepare"])
{
    var preparationOutput = new FakeOutput();
    await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
    {
        await using var listener = new RemoteReceiver(preparationOutput);
        if (listener.View.Connected || listener.View.Armed || listener.ListeningEndpoint != null)
            throw new InvalidOperationException("Preparation altered listener authority");
    })));
    var prepared = typeof(RemoteReceiver).GetField("DatagramHandlerPrepared", BindingFlags.Static | BindingFlags.NonPublic);
    if (prepared?.GetValue(null) is not Lazy<bool> { IsValueCreated: true, Value: true })
        throw new InvalidOperationException("Handler was not prepared during construction");
    Console.WriteLine("PASS listener construction and retirement before bind");
    return;
}
if (args is ["--db16-session"])
{
    await DigitalChecks.NegotiatedSession();
    Console.WriteLine("PASS authenticated V4 neutral and activation, V5 hold and V4 retirement");
    return;
}
if (args is ["--candidate-ownership", var hostPath]) { await SafetyFirstChecks.Packaged(hostPath); return; }
if (args is ["--db03"]) { await DeadlineChecks.Writer(); return; }
if (args is ["--db06", var check]) { await SafetyFirstChecks.Run(check); return; }

if (args is ["--digital-replay", var replayHost])
{
    await DigitalReplay.Run(replayHost);
    return;
}
if (args is ["--digital-native"])
{
    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
    await DigitalChecks.Native();
    return;
}
if (args is ["--digital-ipc"]) { await DigitalChecks.CheckIpc(); return; }
if (args is ["--digital-lease"]) { DigitalChecks.LeaseIsolation(); return; }
if (args is ["--digital-contract"]) { await DigitalChecks.Run(); return; }
if (args is ["--menu-contract"]) { await GameButtonChecks.Run(); return; }
if (args is ["--android-neutral-arm"])
{
    AndroidArtPeer.VerifyPendingNeutral();
    return;
}

if (args is [var artPeer, var invitationFile, var finishFile] &&
    artPeer is "--android-art-peer" or "--android-art-lifecycle-peer" or "--android-wifi-lifecycle-peer")
{
    await AndroidArtPeer.Run(invitationFile, finishFile, artPeer == "--android-art-peer",
        expectedMenuPulses: artPeer == "--android-wifi-lifecycle-peer" ? 0 : 1);
    return;
}

if (args is ["--resource-efficiency"])
{
    await ResourceEfficiencyChecks.Run();
    return;
}

if (args is ["--udp-retirement"])
{
    await ReceiveRetirementChecks.Run();
    return;
}

if (args is ["--phase4-feedback-contention"])
{
    await DedicatedFeedbackChecks.RunIsolated();
    return;
}
if (args is ["--phase4-feedback-contention-child"])
{
    DedicatedFeedbackChecks.Run();
    return;
}

if (args is ["--phase5-trial", var soakHost, var soakDir, var soakSeconds, var soakMode, var soakTrace])
{
    await Phase4Workload.Run(soakHost, soakDir, int.Parse(soakSeconds), "TR", "dedicated", soakTrace, 0, soakMode);
    return;
}
if (args is ["--integrated-trial", var integratedHost, var integratedDir, var integratedSeconds, var integratedTrace])
{
    await Phase4Workload.Run(integratedHost, integratedDir, int.Parse(integratedSeconds),
        "integrated", "dedicated", integratedTrace, 0);
    return;
}
if (args is ["--phase5-worker", var childHost, var childDir, var childSeconds, var childTrace, var childWarm, var childMode])
{
    await Phase4Workload.Drive(childHost, childDir, int.Parse(childSeconds), childTrace == "trace", int.Parse(childWarm), childMode);
    return;
}
if (args is ["--phase4-trial", var trialHost, var trialDir, var trialSeconds, var trialProfile, var trialMode, var trialEvents, var trialPrior])
{
    await Phase4Workload.Run(trialHost, trialDir, int.Parse(trialSeconds), trialProfile, trialMode, trialEvents, int.Parse(trialPrior));
    return;
}
if (args is ["--phase4-workload", var workloadHost, var workloadDir, var duration, var traceRuntime, var warmup])
{
    await Phase4Workload.Drive(workloadHost, workloadDir, int.Parse(duration), traceRuntime == "trace", int.Parse(warmup));
    return;
}
if (args is ["--host-long", var executable, var folder, var hostSeconds, var hertz, var idle, var warm, var collector, var hostRuntimeMode])
{
    await HostLongRunChecks.Run(executable, folder, int.Parse(hostSeconds), int.Parse(hertz), int.Parse(idle),
        int.Parse(warm), collector == "-" ? null : collector, hostRuntimeMode);
    return;
}

if (args is ["--portable-host", var packagedHost])
{
    var run = Assembly.LoadFrom(Path.ChangeExtension(packagedHost, ".dll"))
        .GetType("DriveBench.Host.OutputLoop", throwOnError: true)!
        .GetMethod("Run", BindingFlags.Instance | BindingFlags.NonPublic)!;
    if (!run.MethodImplementationFlags.HasFlag(MethodImplAttributes.AggressiveOptimization))
        throw new Exception("Packaged OutputLoop.Run is missing its upfront optimization flag");
    bool verifyCompact = Environment.GetEnvironmentVariable("DRIVEBENCH_REQUIRE_COMPACT_PACKAGE") == "1";
    string timingDirectory = Path.Combine(Path.GetTempPath(), "DriveBench-packaged-timing-" + Guid.NewGuid());
    using var portableDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
    if (verifyCompact)
    {
        Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable, null);
        Environment.SetEnvironmentVariable("DRIVEBENCH_PRECISE_OUTPUT_WAIT", null);
        await using var failed = new HostConnection();
        await failed.StartAsync(packagedHost, false, portableDeadline.Token);
        using var previous = Process.GetProcessById(failed.ProcessId!.Value);
        await VerifyTimerStartup(previous.Id, recording: false);
        previous.Kill();
        await WaitForPackaged(() => !failed.Ready);
        await failed.DisposeAsync();
        if (!previous.HasExited) throw new Exception("Previous Host did not retire before replacement");
        Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable, timingDirectory);
        Environment.SetEnvironmentVariable("DRIVEBENCH_PRECISE_OUTPUT_WAIT", "0");
    }
    await using (var bridge = new HostConnection())
    {
        await bridge.StartAsync(packagedHost, false, portableDeadline.Token);
        int pid = bridge.ProcessId ?? throw new Exception("Packaged Host process not found");
        using var process = System.Diagnostics.Process.GetProcessById(pid);
        if (!string.Equals(process.MainModule?.FileName, packagedHost, StringComparison.OrdinalIgnoreCase))
            throw new Exception("An unexpected Host executable started");
        if (verifyCompact)
        {
            await VerifyTimerStartup(pid, recording: true);
            await WaitForPackaged(() => bridge.CanArm);
            bridge.Publish(new PadReport(104, 0, 48), MonoClock.Us + InputTiming.SourceHoldUs, 1);
            await WaitForPackaged(() => bridge.Status.Report.Steering == 104 && bridge.AppliedNetworkSequence == 1);
            bridge.Disarm();
            await WaitForPackaged(() => bridge.CanArm && bridge.Status.Report.IsNeutral);
        }
        if (verifyCompact && Directory.Exists(timingDirectory))
            throw new Exception("Packaged Host wrote latency files while running");
        await bridge.DisposeAsync();
        if (!process.HasExited) throw new Exception("Packaged Host remained after teardown");
    }

    if (verifyCompact)
    {
        string timing = Directory.GetFiles(timingDirectory, "drivebench-latency-host-*.csv").Single();
        string[] rows = File.ReadAllLines(timing);
        string hostVersion = FileVersionInfo.GetVersionInfo(Path.ChangeExtension(packagedHost, ".dll")).ProductVersion!;
        if (!rows.Any(row => row.StartsWith("host_runtime,.NET ", StringComparison.Ordinal) &&
            row.Contains(",optimized-loop,", StringComparison.Ordinal) &&
            row.Contains("quickjit-loops-env=default,quickjit-loops-config=false", StringComparison.OrdinalIgnoreCase)) ||
            !rows.Any(row => row.StartsWith("host_worker_start,", StringComparison.Ordinal)))
            throw new Exception("Package did not identify its Host runtime profile and worker start");
        if (rows[0] != "drivebench-latency-minimal-v1,host" ||
            !rows.Contains($"build,{hostVersion},minimal") ||
            !rows.Contains("ipc_mode,both") ||
            !rows.Contains("host_movement_wait,precise; high-resolution timer created") ||
            !rows.Any(row => row.StartsWith("worker,ipc-reader,", StringComparison.Ordinal)) ||
            !rows.Any(row => row.StartsWith("execution_profile,", StringComparison.Ordinal) &&
                row.Contains("tiering-config=true,tiering-env=default,tiering-env-legacy=default,host-tiering=default,", StringComparison.OrdinalIgnoreCase)) ||
            !rows.Any(row => row.StartsWith("coverage,HostCompleted,", StringComparison.Ordinal)))
            throw new Exception("Packaged Host did not export completed reports in the expected minimal configuration");
        Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable, null);
        Directory.Delete(timingDirectory, true);
    }

    if (!File.Exists(Path.Combine(Environment.SystemDirectory, "drivers", "ViGEmBus.sys")))
    {
        await using var bridge = new HostConnection();
        try
        {
            await bridge.StartAsync(packagedHost, true, portableDeadline.Token);
            throw new Exception("Unexpected real virtual controller on a runner without ViGEmBus");
        }
        catch (IOException error) when (error.Message.Contains("ViGEmBus driver was not found"))
        { Console.WriteLine("PASS packaged Host reports missing ViGEmBus"); }
    }
    Console.WriteLine($"PASS packaged Host loads from the extracted ZIP and retires its process (IPC {IpcExecution.Mode})");
    return;

    async Task WaitForPackaged(Func<bool> predicate)
    {
        while (!predicate()) await Task.Delay(2, portableDeadline.Token);
    }

    async Task VerifyTimerStartup(int pid, bool recording)
    {
        string log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriveBench", "host.log");
        try { await WaitForPackaged(Recorded); }
        catch (OperationCanceledException ex) when (portableDeadline.IsCancellationRequested)
        {
            throw new TimeoutException($"Packaged Host did not log creation of a high-resolution timer (pid {pid}, recording {recording})", ex);
        }
        Console.WriteLine($"PASS packaged Host high-resolution timer startup, recording={recording}");

        bool Recorded()
        {
            // A successfully started Host may still be appending its startup record.
            try
            {
                using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } line)
                {
                    if (line.Contains(" Started dry-run ", StringComparison.Ordinal) &&
                        line.Contains($" output-pid={pid} ", StringComparison.Ordinal) &&
                        line.Contains("movement-wait=precise; high-resolution timer created;", StringComparison.Ordinal) &&
                        line.Contains("quickjit-loops-env=default,quickjit-loops-config=false", StringComparison.OrdinalIgnoreCase) &&
                        line.Contains($"recording={(recording ? "on" : "off")},", StringComparison.Ordinal))
                        return true;
                }
                return false;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }
    }
}
if (args is ["--allocation-contracts"]) { await AllocationChecks.Run(); return; }
if (args is ["--compact-diagnostics"]) { await CompactDiagnosticsChecks.Run(); return; }
if (args is ["--compact-diagnostics-cost", var diagnosticMode]) { await CompactDiagnosticsChecks.Measure(diagnosticMode == "minimal"); return; }
if (args is ["--bridge-sequence-map"]) { await BridgeSequenceMapChecks.Run(); return; }
if (args is ["--bridge-dry-run", var hostDll]) { await BridgeSequenceMapChecks.RealHost(hostDll); return; }
if (args is ["--bridge-output-loop"]) { await BridgeSequenceMapChecks.RealHost(); return; }
if (args is ["--game-button"]) { await AutomaticDrivingChecks.Run(); await GameButtonChecks.Run(); return; }
if (args is ["--pairing"]) { await AutomaticPairingChecks.Run(); return; }
if (args is ["--discovery"]) { await DiscoveryChecks.Run(); return; }
if (args is ["--usb"]) { await PersistentTrustChecks.RunUsb(); return; }
if (args is ["--host-policy-reconnect", var policyHost]) { await HostPolicyReconnectChecks.Run(policyHost); return; }
if (args is ["--startup-readiness"]) { await HostStartupReadinessChecks.Run(); return; }
if (args is ["--db19-confidence"]) { await SafetyFirstChecks.ClockContinuity(); return; }
if (args is ["--posture"]) { await PostureChecks.Run(); return; }
if (args is ["--persistent-trust"]) { await PersistentTrustChecks.Run(); return; }
if (args is ["--receiver-lifecycle"]) { await ReceiverLifecycleChecks.Run(); return; }
if (args is ["--admission-trace"]) { await AdmissionTraceChecks.Run(); return; }
if (args is ["--admission-trace-cost"]) { AdmissionTraceChecks.MeasureCost(); return; }

if (args is ["--flight-workload", var mode]) { await FlightWorkload.Run(mode); return; }
if (args is ["--flight-check", var directory]) { await FlightChecks.Run(directory); return; }
if (args is ["--flight-switches", var receiverFlight, var hostFlight])
{
    FlightChecks.CheckSwitches(bool.Parse(receiverFlight), bool.Parse(hostFlight));
    await ReconnectLifecycleChecks.VerifyWatchdogOrdering();
    return;
}

int checks = 0;
void Check(bool value, string name) { if (!value) throw new Exception("FAIL: " + name); checks++; Console.WriteLine("PASS " + name); }
if (args is ["--idle-test-child"]) { await Task.Delay(Timeout.InfiniteTimeSpan); return; }
if (args is ["--worker-checkpoint"]) { await WorkerCheckpointChecks.Run(); return; }
if (args is ["--worker-checkpoint-child", var checkpointMap])
{
    WorkerCheckpointChecks.HalfWrittenChild(checkpointMap);
    return;
}
if (args is ["--worker-checkpoint-bench"]) { WorkerCheckpointChecks.Benchmark(); return; }
if (args is ["--idle-ipc-bench", var seconds])
{
    await StatusDeliveryChecks.MeasureIdleIpc(int.Parse(seconds));
    return;
}
if (args is ["--fault-ordering"]) { await IdleIpcChecks.FailureOrdering(); return; }
if (args is ["--ipc-phase2", var ipcMode])
{
    if (OperatingSystem.IsWindows()) await DedicatedIpcChecks.RunIsolated(ipcMode);
    else Console.WriteLine("Dedicated IPC validation requires Windows");
    return;
}
if (args is ["--ipc-phase2-child", var ipcChildMode] && OperatingSystem.IsWindows())
{
    DedicatedIpcChecks.Run(ipcChildMode);
    return;
}
if (args is ["--ipc-starvation"]) { await IpcSchedulingChecks.RunIsolated(); return; }
if (args is ["--ipc-starvation-child"]) { IpcSchedulingChecks.Run(); return; }
if (args is ["--idle-ipc"]) { await IdleIpcChecks.Run(); return; }
if (args is ["--worker-priority-check"])
{
    WorkerPriorityChecks.Run();
    return;
}
if (args is ["--worker-priority-bench", var intervals])
{
    WorkerPriorityChecks.Measure(int.Parse(intervals));
    return;
}
if (args is ["--feedback-deadline"]) { FeedbackDeadlineChecks.Run(); return; }
if (args is ["--feedback-failure"]) { await FeedbackFailureChecks(); return; }
if (args is ["--neutral-feedback"]) { await NeutralFeedbackChecks.Run(); return; }
if (args is ["--neutral-feedback-ipv6"]) { await NeutralFeedbackChecks.Run(IPAddress.IPv6Loopback); return; }
if (args is ["--neutral-feedback-rate"]) { await NeutralFeedbackChecks.MeasureRate(); return; }
if (args is ["--status-delivery"]) { await StatusDeliveryChecks.Run(); return; }
if (args is ["--status-delivery-checkpoint-off"]) { await StatusDeliveryChecks.Run(checkpointEnabled: false); return; }
if (args is ["--idle-output"]) { await IdleOutputChecks.Run(); return; }
if (args is ["--idle-output-child", var idleMode])
{
    IdleOutputChecks.ColdStart(idleMode);
    return;
}
if (args is ["--status-mailbox-child", var mailboxName])
{
    using var mailbox = HostStatusMailbox.TryOpen(mailboxName, supervisor: false)
        ?? throw new IOException("Child could not open the status mailbox");
    mailbox.Publish(new HostStatus(Stopwatch.GetTimestamp(), 42, 7, new(123, 0, 99), LeaseState.Armed, true, false)
    { Verification = new(VerificationKind.ReadUnavailable, 2, 1167) });
    return;
}
if (args is ["--reconnect-lifecycle"])
{
    await ReconnectLifecycleChecks.Run();
    return;
}
if (args is ["--host-retirement", var retirementDotnet, var retirementHost])
{
    await ReconnectLifecycleChecks.VerifyRetirementRetry(retirementDotnet, retirementHost);
    return;
}
if (args is ["--latency-loopback"])
{
    if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(LatencyTrace.DirectoryVariable)))
        throw new ArgumentException($"Set {LatencyTrace.DirectoryVariable} to capture the loopback run");
    await using var tracedHost = await LoopbackOutputHost.Connect("DriveBench-latency-loopback");
    await VerifyTracedOutput(tracedHost.Bridge);
    return;
}

if (args is ["--udp-rate-loopback"])
{
    var rateOutput = new FakeOutput();
    await using var rateServer = new RemoteReceiver(rateOutput);
    rateServer.Start(IPAddress.Loopback, 0, 0);
    var rateToken = rateServer.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
    await using var ratePhone = await TestPhone.Connect(rateServer, rateToken, false);
    await ratePhone.Wait(() => rateServer.View.Sync && ratePhone.NeutralFeedback, "rate experiment ready");
    ratePhone.Arm();
    await ratePhone.Wait(() => ratePhone.Armed && rateServer.View.Armed, "rate experiment armed");
    ratePhone.Throttle = 65535;
    uint rateEpoch = rateServer.View.Epoch;
    foreach (int hz in new[] {60, 120, 240, 500, 60})
    {
        ratePhone.SendPeriodUs = 1_000_000 / hz;
        var firstSequence = rateServer.View.ReceivedSequence;
        await ratePhone.Wait(() => rateServer.View.ReceivedSequence >= firstSequence + 30, $"{hz} Hz traffic");
        Check(rateServer.View.Connected && rateServer.View.Armed && rateServer.View.Epoch == rateEpoch &&
            rateOutput.Report.Throttle == 255, $"{hz} Hz authenticated input preserves live epoch and held throttle");
    }
    ratePhone.SendPeriodUs = 8_333;
    ratePhone.SendInput = false;
    await ratePhone.Wait(() => rateServer.View.Recovering && rateOutput.Report.IsNeutral, "silence expiry at experimental rate");
    ratePhone.SendInput = true;
    await ratePhone.Wait(() => rateServer.View.Armed && rateOutput.Report.Throttle == 255, "fresh input recovers at experimental rate");
    Check(rateServer.View.Epoch > rateEpoch, "silence neutralizes and only the fresh recovery epoch resumes");
    return;
}

byte[] key = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
byte[] golden = Convert.FromHexString(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "input-v1.hex")).Trim());
Check(InputPacket.TryDecode(golden, key, out var decoded) && decoded.Session == 7 && decoded.Sequence == 9 && decoded.Epoch == 2 &&
    decoded.Steering == -16384 && decoded.Brake == 65535 && decoded.Throttle == 32768 && decoded.UiAgeUs == 1000, "independent Python golden input vector decodes");
Check(decoded.Encode(key).SequenceEqual(golden), "C# input encoding equals independent golden vector");
byte[] tampered = (byte[])golden.Clone(); tampered[48] ^= 1;
Check(!InputPacket.TryDecode(tampered, key, out _) && !InputPacket.TryDecode(golden[..87], key, out _), "modified and truncated packets rejected");
tampered = (byte[])golden.Clone(); tampered[68] = 1; Wire.Sign(tampered, key, 72);
Check(!InputPacket.TryDecode(tampered, key, out _), "authenticated reserved field rejected");
tampered = (byte[])golden.Clone(); BinaryPrimitives.WriteInt16LittleEndian(tampered.AsSpan(48), short.MinValue); Wire.Sign(tampered, key, 72);
Check(!InputPacket.TryDecode(tampered, key, out _), "asymmetric steering sentinel rejected");
Check(new InputPacket(3, 1, 1, 1, 1, 1, 0, 65535, 32768, 0, 0).Report == new PadReport(0, 255, 128), "wire trigger precision scales to backend correctly");
var clock = new ClockModel();
Check(clock.Observe(1_000_000, 900_500, 900_600, 1_001_100) && clock.Valid(1_010_000), "bounded four-timestamp clock sample");
InputPacket Packet(ulong sequence = 1, uint epoch = 1, ushort flags = 2, long sent = 909_000, short steer = 0, ushort throttle = 0, uint uiAge = 0) =>
    new(flags, 7, sequence, sent, sent, epoch, steer, 0, throttle, 0, uiAge);
Check(clock.TryGetDiagnosticOffset(1_010_000, out long offsetLower, out long offsetUpper) &&
    offsetLower <= 100_000 && offsetUpper >= 100_000 && offsetUpper - offsetLower < 4_000,
    "diagnostic clock interval encloses true offset with independent origins");
Check(!clock.TryGetDiagnosticOffset(11_001_101, out _, out _), "diagnostics omit expired clock evidence");
Check(clock.Deadline(Packet(), 1_010_000, out long deadline) && deadline < 1_210_000 && deadline > 1_200_000, "deadline preserves original sender age");
Check(!clock.Deadline(Packet(sent: 800_000), 1_010_000, out _) && !clock.Deadline(Packet(sent: 950_000), 1_010_000, out _), "stale and implausibly future input rejected");
Check(!clock.Observe(1_020_000, 920_000, 919_000, 1_021_000), "negative phone processing interval rejected");
// Same physical offset (100ms), first a 1ms RTT, then 17ms outbound / 1ms inbound.
// Refresh must intersect the drift-expanded evidence, not throw it away after three seconds.
var asymmetricClock = new ClockModel();
asymmetricClock.Observe(1_000_000, 900_500, 900_500, 1_001_000);
asymmetricClock.Observe(3_984_000, 3_901_000, 3_901_000, 4_002_000);
Check(asymmetricClock.Deadline(Packet(sent:3_878_000), 4_003_000, out long asymmetricDeadline),
    "noisy three-second clock refresh does not falsely reject 25ms-old input");
Check(asymmetricDeadline <= 4_178_000 && asymmetricDeadline > 4_172_000,
    "intersected clock keeps the conservative original source deadline");
Check(!asymmetricClock.Deadline(Packet(sent:3_830_000), 4_003_000, out _) &&
    !asymmetricClock.Deadline(Packet(sent:3_930_000), 4_003_000, out _),
    "interval intersection still rejects genuinely stale and future input");
Check(!asymmetricClock.Observe(4_010_000,3_810_500,3_810_500,4_011_000) && !asymmetricClock.Valid(4_011_000),
    "incompatible clock evidence invalidates confidence instead of accepting a jump");
var oldClock = new ClockModel();
oldClock.Observe(1_000_000,900_500,900_500,1_001_000);
Check(!oldClock.Valid(11_001_001) && !oldClock.Deadline(Packet(sent:10_900_000),11_001_001,out _),
    "unrefreshed clock evidence still expires after ten seconds");
var traceClock = new ClockModel(); bool traceAdmitted=true, traceConservative=true;
for (int i=0;i<1200;i++)
{
    long pc1=1_000_000+i*100_000L;
    long outbound=i%3==1?17_000:500, inbound=i%3==2?17_000:500;
    long pc4=pc1+outbound+inbound, phone2=pc1+outbound-100_000, now=pc4+1_000;
    traceClock.Observe(pc1,phone2,phone2,pc4);
    long sent=now-100_000-25_000;
    traceAdmitted &= traceClock.Deadline(Packet(sent:sent),now,out long until);
    traceConservative &= until<=sent+100_000+InputTiming.SourceHoldUs;
}
Check(traceAdmitted && traceConservative,
    "two-minute alternating asymmetric clock trace admits timely input without extending true source life");
var state = new Admission(); state.Clock.Observe(1_000_000, 900_500, 900_600, 1_001_100);
Check(!state.Arm(false, 1_010_000, true), "cannot arm without neutral UDP proof");
Check(state.Accept(Packet(), 7, 1_010_000, out _) && state.Arm(false, 1_011_000, true) && state.Epoch == 2, "neutral probe then explicit arm grants new epoch");
Check(state.Accept(Packet(2, 2, 3, 912_000, 32767, 65535), 7, 1_013_000, out _), "armed fresh complete state admitted");
Check(!state.Accept(Packet(2, 2, 3, 913_000, 0, 65535), 7, 1_014_000, out _), "replay sequence rejected");
Check(!state.Accept(Packet(3, 2, 3, 1_130_000, 0, 65535), 7, 1_232_000, out _) && !state.Armed && state.Epoch == 3,
    "expiry checked before accepting increasing fresh packets; held throttle cannot revive");
Check(state.LastRejection=="Epoch" && state.Faulted && state.Reason=="Input source deadline expired",
    "Epoch rejection can follow source expiry while the original fault remains source expiry");
Check(!state.Arm(false, 1_233_000, true), "expiry requires fresh neutral proof");
Check(state.Accept(Packet(4, 3, 2, 1_134_000), 7, 1_235_000, out _) && state.Arm(false, 1_236_000, true), "neutral and deliberate resume recover after expiry");
Check(!state.Accept(Packet(5, state.Epoch, 1, 1_137_000, 0, 65535, 60_000), 7, 1_238_000, out _) && !state.Armed,
    "fresh packet from stale UI disarms");
Check(!state.Accept(Packet(6, state.Epoch, 18, 1_138_000), 7, 1_239_000, out _) && !state.Armed, "authenticated Stop is honored without arming");
// Coordinated recovery: original deadlines, authenticated epoch challenge and finite intent lifetime.
Admission SoftReady()
{
    var a=new Admission { RecoveryEnabled=true };
    a.Clock.Observe(1_000_000,900_500,900_600,1_001_100);
    if(!a.Accept(Packet(),7,1_010_000,out _) || !a.Arm(false,1_011_000,true) ||
       !a.Accept(Packet(2,2,3,912_000,0,65535),7,1_013_000,out _)) throw new Exception("fixture");
    return a;
}
var soft=SoftReady();long originalDeadline=soft.DeadlineUs;
Check(soft.Expire(originalDeadline) && !soft.Armed && soft.Recovering && soft.DeadlineUs==0,
    "200ms original source deadline neutralizes immediately but preserves bounded recovery intent");
uint recoveryEpoch=soft.Epoch;long challenge=soft.ChallengeUs;
Check(!soft.Accept(Packet(3,2,3,1_120_000,0,65535),7,1_221_000,out _) && soft.LastRejection=="Epoch",
    "old epoch cannot rearm even with a newly sent packet");
var cached=Packet(4,recoveryEpoch,3,1_121_000,0,65535,30_000) with { SampleUs=1_091_000 };
Check(!soft.Accept(cached,7,1_222_000,out _) && soft.LastRejection=="RecoverySource" && !soft.Armed,
    "post-challenge send time cannot launder a cached pre-challenge source sample");
Check(!soft.Accept(Packet(5,recoveryEpoch,3,1_125_000,0,65535),7,1_226_000,out _,false) && soft.LastRejection=="HostNeutral",
    "fresh recovery waits for the independent Host neutral acknowledgement");
Check(soft.Accept(Packet(6,recoveryEpoch,3,1_129_000,0,65535),7,1_230_000,out var recoveredDeadline) && soft.Armed &&
    !soft.Recovering && soft.RecoveryCount==1 && recoveredDeadline<1_329_000+InputTiming.SourceHoldUs && recoveredDeadline<=1_430_000,
    "fresh post-challenge authenticated input recovers with its own 200ms conservative deadline");
Check(!soft.Accept(Packet(7,recoveryEpoch,19,1_131_000),7,1_232_000,out _) && !soft.Armed && !soft.Recovering,
    "explicit Stop cancels recovery intent rather than temporarily suspending");
Check(!soft.Accept(Packet(8,soft.Epoch,3,1_132_000,0,65535),7,1_233_000,out _) && !soft.Armed,
    "late fresh positive throttle after Stop cannot auto-rearm a cancelled intent");
soft=SoftReady();soft.Expire(soft.DeadlineUs);long bounded=soft.RecoveryUntilUs;
for(int j=0;j<10;j++) soft.SuspendInput(soft.ChallengeUs+1000+j,"neutral request");
Check(soft.RecoveryUntilUs==bounded && soft.Expire(bounded) && !soft.Recovering && !soft.Armed,
    "neutral/suspend requests never extend the bounded recovery window");
soft=SoftReady();soft.Expire(soft.DeadlineUs);bounded=soft.RecoveryUntilUs;
soft.Accept(Packet(4,soft.Epoch,3,1_129_000,0,65535),7,1_230_000,out _);
soft.Expire(soft.DeadlineUs);
Check(soft.Recovering && soft.RecoveryUntilUs>bounded,
    "successful fresh recovery ends the old episode before a subsequent interruption");
soft=SoftReady();soft.Expire(soft.DeadlineUs);soft.Expire(12_000_000);
Check(!soft.Recovering && soft.Faulted && soft.Reason.Contains("clock"),"clock confidence loss remains a hard latched fault");
soft=SoftReady();uint beforeStopEpoch=soft.Epoch;soft.Expire(soft.DeadlineUs);
Check(!soft.Accept(Packet(9,beforeStopEpoch,19,1_120_000),7,1_221_000,out _) && !soft.Recovering && !soft.Armed,
    "authenticated increasing Stop from just before challenge cancels recovery despite epoch race");
soft=SoftReady();uint beforeReplayEpoch=soft.Epoch;soft.Expire(soft.DeadlineUs);
Check(!soft.Accept(Packet(2,beforeReplayEpoch,19,1_120_000),7,1_221_000,out _) && soft.Recovering,
    "replayed Stop cannot cancel a newer recovery sequence");
// Recorded gaps replayed as scheduling intervals; this does not assert unknown original clock state or verify user HMACs.
foreach(int gapMs in new[]{55,72,83,95,108,131,149,168,200})
{
    var replay=SoftReady();long at=1_013_000+gapMs*1000L;
    replay.Expire(at);
    uint epoch=replay.Epoch;
    long source=at-100_000; // test clocks: PC minus phone approximately100ms
    bool accepted=replay.Accept(Packet(10,epoch,3,source,0,65535),7,at+2000,out var until);
    if(!accepted && replay.Recovering) {
        at+=16_000;source=at-100_000;
        accepted=replay.Accept(Packet(11,replay.Epoch,3,source,0,65535),7,at+2000,out until);
    }
    Check(accepted && replay.Armed && until<=source+100_000+InputTiming.SourceHoldUs,
        $"timing replay {gapMs}ms recovers only from fresh input, without extending source life");
}

// Nov2 run: a second short gap around514ms after the first interruption must not be latched
// merely because the old300ms episode window ended before500ms of healthy-input hysteresis.
soft=SoftReady();long clusterStart=soft.DeadlineUs;soft.Expire(clusterStart);
ulong clusterSequence=20;
bool ClusterData(long at)
{
    long sent=at-100_000;
    return soft.Accept(Packet(++clusterSequence,soft.Epoch,3,sent,0,65535),7,at,out long limit) && limit<=at+InputTiming.SourceHoldUs;
}
Check(ClusterData(clusterStart+100_000),"cluster witness recovers only from newly produced full-state input");
for(long at=clusterStart+120_000;at<=clusterStart+410_000;at+=10_000)
    if(!ClusterData(at)) throw new Exception("cluster input fixture");
Check(!soft.Expire(clusterStart+514_000) && soft.Armed,"200ms hold masks the old514ms cluster interruption without rearming");
soft.Expire(clusterStart+714_000);
Check(soft.Recovering && !soft.Armed && soft.DeadlineUs==0,
    "longer cluster interruption remains eligible while neutral instead of latching against an expired300ms budget");
Check(ClusterData(clusterStart+800_000) && soft.RecoveryCount==2,
    "second interruption in one cluster automatically recovers from another genuinely fresh packet");

Check(Admission.RecoveryWindowUs==1_000_000 && Admission.RecoveryPolicy=="fresh-progress-v1",
    "bounded continuous interruption policy stays distinct from200ms source life");
soft=SoftReady();long firstGap=1_030_000;soft.SuspendInput(firstGap,"first interruption");
ulong progressSequence=100;long lastSource=firstGap;
long[] starts={0,200_000,300_000,517_000,926_000},returns={50_000,270_000,310_000,810_000,940_000};
for(int i=0;i<starts.Length;i++)
{
    long interruption=firstGap+starts[i];
    if(i>0) {
        for(long at=lastSource+10_000;at<=interruption;at+=10_000)
            if(!soft.Accept(Packet(++progressSequence,soft.Epoch,3,at-100_000,0,65535),7,at,out _)) throw new Exception("progress fixture");
        soft.SuspendInput(interruption,"another interruption");
    }
    long atReturn=firstGap+returns[i];var source=Packet(++progressSequence,soft.Epoch,3,atReturn-100_000,0,65535);
    Check(InputPacket.TryDecode(source.Encode(key),key,out var genuine) && soft.Accept(genuine,7,atReturn,out long until) &&
        until<=atReturn+InputTiming.SourceHoldUs && soft.RecoveryCount==i+1 && soft.RecoveryUntilUs==0,
        $"cluster recovery{i+1} ends its own episode on fresh authenticated post-challenge input");
    lastSource=atReturn;
}
for(long at=lastSource+10_000;at<=firstGap+1_100_000;at+=10_000)
    if(!soft.Accept(Packet(++progressSequence,soft.Epoch,3,at-100_000,0,65535),7,at,out _)) throw new Exception("continuing fixture");
soft.SuspendInput(firstGap+1_100_000,"sixth interruption");
Check(soft.Recovering && soft.RecoveryUntilUs==firstGap+2_100_000,
    "five-grant cluster no longer hard-latches against the first interruption's old timer");
long fixedUntil=soft.RecoveryUntilUs;int fixedCount=soft.RecoveryCount;
for(long at=firstGap+1_120_000;at<fixedUntil;at+=50_000) {
    soft.Accept(Packet(++progressSequence,soft.Epoch,2,at-100_000),7,at,out _);
    soft.Accept(Packet(++progressSequence,soft.Epoch,34,at-100_000),7,at,out _);
    soft.Accept(Packet(++progressSequence,soft.Epoch,3,at-100_000,0,65535,50_001),7,at,out _);
}
Check(soft.RecoveryUntilUs==fixedUntil && soft.RecoveryCount==fixedCount && soft.Expire(fixedUntil) && !soft.Recovering && soft.Faulted,
    "neutral, Suspend and stale source traffic never renew continuous unusable-input timeout");
checks+=HoldPolicyChecks.Run();
checks+=WifiLatencyChecks.Run();

var feedback = Wire.Status(7, 1, 10, 9, 900_000, 1_000_000, 8, key);
Check(feedback.Length == 80 && Wire.Authentic(feedback, key, 64), "status format and independent-direction authentication");
try { await ControlFraming.ReadAsync(new MemoryStream(new byte[] { 0x20, 0x00 }), CancellationToken.None); Check(false, "oversized control frame"); }
catch (InvalidDataException) { Check(true, "oversized control frame rejected before payload allocation"); }

// Automatic recovery cannot churn on transient neutral handshakes or restart live driving.
var recovery = new RecoveryPolicy();
var unavailable = new OutputAvailability(true,false,"neutral pending");
var available = new OutputAvailability(true,true,"ready");
Check(!recovery.TryBegin(1_000,false,unavailable) && !recovery.TryBegin(1_000_999,false,unavailable),
    "short neutral acknowledgement waits do not restart the controller");
Check(recovery.TryBegin(1_001_000,false,unavailable) && recovery.Attempts==1,
    "sustained released output failure schedules one automatic recovery");
Check(!recovery.TryBegin(9_000_000,false,unavailable) && !recovery.TryBeginManual(),
    "recovery is single flight across automatic and manual requests");
recovery.Complete();
Check(!recovery.TryBegin(10_000_000,true,unavailable) && !recovery.TryBegin(20_000_000,true,unavailable),
    "automatic recovery never replaces a controller while receiver remains armed");
Check(!recovery.TryBegin(21_000_000,false,unavailable) && recovery.TryBegin(22_000_000,false,unavailable),
    "second released failure can consume the final automatic attempt");
recovery.Complete();recovery.TryBegin(23_000_000,false,unavailable);
Check(!recovery.TryBegin(90_000_000,false,unavailable) && recovery.Exhausted,
    "persistent failure opens the circuit instead of creating an endless restart loop");
recovery.TryBegin(91_000_000,false,available);recovery.TryBegin(121_000_000,true,available);
Check(!recovery.Exhausted && recovery.Attempts==0,"thirty seconds of healthy operation restores recovery budget");
recovery.Stop();Check(!recovery.TryBeginManual() && !recovery.TryBegin(200_000_000,false,unavailable),
    "shutdown forbids new controller recovery work");

// Actual bridge pump + host protocol over a loopback duplex stream. No named-pipe/driver claim.
await using (var bridgeTest = await LoopbackOutputHost.Connect())
{
    var bridge = bridgeTest.Bridge;
    Check(bridge.CanArm, "event-driven bridge completes neutral epoch handshake");
    long sourceDeadline = MonoClock.Us + 90_000;
    bridge.Publish(new PadReport(12345, 0, 128), sourceDeadline, 44);
    await bridgeTest.Wait(() => bridgeTest.Report.Throttle == 128, "new input wakes bridge writer");
    await Task.Delay(30);
    Check(bridgeTest.ArmedFramesFor(12345) == 1, "held input is forwarded once, not timer-replayed");
    Check(bridgeTest.LastArmedDeadlineUs <= sourceDeadline + 1, "bridge preserves original source deadline at IPC boundary");
    await bridgeTest.Wait(() => bridge.CanArm && bridgeTest.Report.IsNeutral, "bridge source expiry");
    Check(MonoClock.Us >= sourceDeadline && bridgeTest.Report.IsNeutral, "silence still neutralizes output and returns a new idle epoch");
    bridge.Publish(new PadReport(23456, 0, 200), MonoClock.Us + 90_000, 45);
    await bridgeTest.Wait(() => bridgeTest.Report.Throttle == 200, "new epoch input");
    bridge.Disarm();
    await bridgeTest.Wait(() => bridge.CanArm && bridgeTest.Report.IsNeutral, "explicit disarm wakes writer");
    Check(bridgeTest.Report.IsNeutral, "explicit disarm promptly forwards neutral without deadline extension");
}
var diagnostics = new InputDiagnostics();
diagnostics.Observe(1_000_000,true,"None"); diagnostics.Observe(1_060_000,false,"PacketAge");
Check(diagnostics.Explain("Source expired",1_110_000).Contains("UDP 50ms, valid 110ms, drop PacketAge"),
    "expiry separates handled UDP gap from accepted-input gap and rejection");
Check(diagnostics.Explain("Source expired",1_110_000).Length < 116, "timing reason fits existing phone pause capture");
Check(!clock.Deadline(Packet(sent:800_000),1_010_000,out _,out var timingReason) && timingReason=="PacketAge",
    "clock packet-age rejection is classified without relaxing admission");

// Pairing can survive a failed controller without promising a disabled Resume action.
{
    await using var failedHost=await LoopbackOutputHost.Connect();
    var interruption = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    failedHost.Bridge.Interrupted += _ => interruption.TrySetResult();
    failedHost.SendStatus=false;
    await interruption.Task.WaitAsync(TimeSpan.FromSeconds(3));
    Check(!failedHost.Bridge.Ready && failedHost.Bridge.Availability.Reason.Contains("stopped progressing"),
        "output watchdog fault keeps its actionable cause before pairing");
    Check(failedHost.Bridge.WatchdogTiming is { } timing &&
        timing.Contains("completion-age-at-receipt-ms=") && timing.Contains("supervisor-gap-ms="),
        "watchdog records completion, status receipt and supervisor timing");
    var slot=new OutputSlot();slot.Replace(failedHost.Bridge);
    await using var waitingServer=new RemoteReceiver(slot);
    waitingServer.Start(IPAddress.Loopback,0,0);
    var pair=waitingServer.OpenPairing(IPAddress.Loopback)!.Value.Text;
    await using var waitingPhone=await TestPhone.Connect(waitingServer,pair.Split("token=")[1],false, automatic:true);
    await waitingPhone.Wait(()=>waitingServer.View.Sync && waitingServer.View.ReceivedSequence>5 && waitingPhone.Reason.Contains("Restart controller"),"paired output unavailable");
    Check(!waitingPhone.Ready && !waitingServer.View.Armed && waitingServer.View.Message.Contains("Restart controller"),
        "paired healthy input with dead output reports recovery");
    uint waitingEpoch = waitingPhone.Epoch;
    waitingPhone.Arm();
    await waitingPhone.Wait(()=>waitingPhone.Acknowledged == 1,"unavailable output arm denial");
    Check(!waitingServer.View.Armed,"phone cannot arm while controller is unavailable");
    ulong session=waitingPhone.Session;
    var automatic=new RecoveryPolicy();
    long recoveryAt=MonoClock.Us;
    automatic.TryBegin(recoveryAt,waitingServer.View.Armed,slot.Availability);
    Check(automatic.TryBegin(recoveryAt+RecoveryPolicy.UnavailableUs,waitingServer.View.Armed,slot.Availability),
        "paired released controller failure requests automatic recovery without a button press");
    Check(waitingServer.TryPrepareOutputRecovery(()=>slot.Replace(null)),
        "released recovery atomically detaches output before concurrent Arm can succeed");
    waitingPhone.SendInput = false;
    waitingPhone.Arm();
    await waitingPhone.Wait(()=>waitingPhone.Acknowledged == 2,"Arm racing detached output");
    await using var recoveredHost=await LoopbackOutputHost.Connect();
    waitingServer.InstallOutput(recoveredHost.Bridge);
    await waitingPhone.Wait(()=>waitingPhone.Ready && recoveredHost.Bridge.CanArm,"replacement neutral readiness");
    automatic.Complete();
    Check(waitingPhone.Session==session && waitingPhone.Epoch == waitingEpoch && !waitingPhone.Terminal &&
        !waitingPhone.Armed && recoveredHost.Report.IsNeutral,
        "replacement preserves the automatic phone session and starts a neutral Host epoch");
    waitingPhone.Arm();
    await waitingPhone.Wait(()=>waitingPhone.Acknowledged == 3,"Arm before replacement neutral input");
    Check(!waitingPhone.Armed, "old neutral input cannot authorize Arm after replacement");
    waitingPhone.AutoActivate = true;
    waitingPhone.SendInput = true;
    await waitingPhone.Wait(()=>waitingPhone.Armed,"automatic grant after fresh neutral input");
    waitingPhone.Throttle=32768;
    await waitingPhone.Wait(()=>recoveredHost.Report.Throttle==128,"recovered bridge receives controls");
    Check(waitingServer.View.Armed,"same paired phone can drive after neutral controller recovery");
    waitingPhone.AutoActivate = false;
    waitingServer.OutputHostInterrupted(recoveredHost.Bridge, "Active output failed", "test failure");
    await waitingPhone.Wait(()=>!waitingPhone.Armed && recoveredHost.Report.IsNeutral, "active output failure releases controls");
    Check(!waitingPhone.Terminal && waitingServer.View.Connected, "replacement retains the authenticated session");
}

// Whole recovery bridge: real TLS/UDP, actual HostConnection pump, and independent200ms Core InputLease.
{
    await using var leaseHost=await LoopbackOutputHost.Connect();
    await using var leaseServer=new RemoteReceiver(leaseHost.Bridge);
    leaseHost.Bridge.Interrupted+=reason=>leaseServer.StopInput(reason, includeTiming:true, terminal:true);
    leaseServer.Start(IPAddress.Loopback,0,0);
    var pair=leaseServer.OpenPairing(IPAddress.Loopback)!.Value.Text;
    await using var leasePhone=await TestPhone.Connect(leaseServer,pair.Split("token=")[1],false);
    await leasePhone.Wait(()=>leaseServer.View.Sync && leasePhone.NeutralFeedback && leaseHost.Bridge.CanArm,"whole bridge readiness");
    leasePhone.Arm();await leasePhone.Wait(()=>leaseServer.View.Armed && leasePhone.Armed,"whole bridge arm");
    leasePhone.Throttle=65535;
    await leasePhone.Wait(()=>leaseHost.Report.Throttle==255,"whole bridge positive throttle");
    uint oldHostEpoch=leaseHost.Bridge.Status.Epoch;
    bool bridgeHeld=true;
    foreach(int gap in new[]{120,140,150}) {
        leasePhone.SendInput=false;
        await Task.Delay(gap);
        bridgeHeld &= leaseServer.View.Armed && leaseHost.Report.Throttle==255 && leaseHost.Bridge.Status.Epoch==oldHostEpoch;
        // Begin the next gap only after a packet sent on reopening has actually reached the Host.
        ulong sentBeforeReopening = leasePhone.SentInputSequence;
        leasePhone.SendInput=true;
        try { await leasePhone.Wait(()=>leaseHost.Bridge.AppliedNetworkSequence>sentBeforeReopening,"fresh input after short held gap"); }
        catch(Exception ex) { throw new Exception($"gap={gap}; before={sentBeforeReopening}; applied={leaseHost.Bridge.AppliedNetworkSequence}; host={leaseHost.Bridge.Availability}; report={leaseHost.Report}; {leaseServer.ReceiveTimingReport}",ex); }
    }
    Check(bridgeHeld,"real HostConnection pump and independent Core hold throttle across120-150ms gaps without neutral or epoch change");
    leasePhone.SendInput=false;
    await leasePhone.Wait(()=>leaseServer.View.Recovering && leaseHost.Report.IsNeutral,"whole bridge original cutoff");
    Check(!leaseServer.View.Armed && leaseHost.Report.IsNeutral,"independent Host neutralizes during recoverable data outage");
    leasePhone.SendInput=true;
    await leasePhone.Wait(()=>leaseServer.View.Armed && leaseHost.Report.Throttle==255,"whole bridge automatic recovery");
    Check(leaseHost.Bridge.Status.Epoch>oldHostEpoch,"automatic recovery uses acknowledged NEW Host neutral epoch");
    leaseServer.StopInput("Explicit PC Stop");
    await leasePhone.Wait(()=>leaseHost.Report.IsNeutral && !leaseServer.View.Armed,"whole bridge explicit stop");
    await Task.Delay(120);
    Check(!leaseServer.View.Recovering && leaseHost.Report.IsNeutral,"real Host bridge never auto-recovers after deliberate PC Stop");
}

// Longer observed outage: real fresh frames may resume after420ms, but stale UI frames never do.
{
    var gapOutput=new FakeOutput();
    await using var gapServer=new RemoteReceiver(gapOutput);
    gapServer.Start(IPAddress.Loopback,0,0);var pair=gapServer.OpenPairing(IPAddress.Loopback)!.Value.Text;
    await using var gapPhone=await TestPhone.Connect(gapServer,pair.Split("token=")[1],false);
    await gapPhone.Wait(()=>gapServer.View.Sync && gapPhone.NeutralFeedback,"420ms gap setup");
    gapPhone.Arm();await gapPhone.Wait(()=>gapServer.View.Armed && gapPhone.Armed,"420ms gap arm");
    gapPhone.Throttle=65535;await gapPhone.Wait(()=>gapOutput.Report.Throttle==255,"420ms gap throttle");
    gapPhone.SourceAgeUs=80_000;
    await gapPhone.Wait(()=>gapServer.View.Recovering && gapOutput.Report.IsNeutral,"stale input becomes neutral");
    await Task.Delay(420);
    Check(gapServer.View.Recovering && !gapServer.View.Armed && gapOutput.Report.IsNeutral,
        "420ms of unusable input remains neutral and eligible; neutral/status never renews active throttle");
    gapPhone.SourceAgeUs=0;
    await gapPhone.Wait(()=>gapServer.View.Armed && gapOutput.Report.Throttle==255,"fresh source after420ms");
    Check(gapServer.View.Armed,"live authenticated fresh source recovers after420ms without manual Resume");
}

await FeedbackFailureChecks();

// Real sockets with deliberately blocked admission: ingress must stay independent and bounded.
async Task Until(Func<bool> condition)
{
    long until=MonoClock.Us+3_000_000;
    while(!condition()) { if(MonoClock.Us>until) throw new TimeoutException("receive-worker test"); await Task.Delay(5); }
}
{
    using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
    socket.Bind(new IPEndPoint(IPAddress.Loopback,0));
    using var sender=new UdpClient(AddressFamily.InterNetwork);
    sender.Connect((IPEndPoint)socket.LocalEndPoint!);
    using var entered=new ManualResetEventSlim(); using var release=new ManualResetEventSlim();
    int processed=0; bool poolThread=true; var delivered=new List<int>();
    var worker=new ReceiveWorker(socket,(bytes,endpoint,at)=>
    {
        poolThread=Thread.CurrentThread.IsThreadPoolThread;
        if(Interlocked.Increment(ref processed)==1) { entered.Set(); release.Wait(); }
        delivered.Add(bytes[0]);
    },_=>{});
    worker.Start();
    try
    {
        await sender.SendAsync(new byte[InputPacket.Size]);
        await Until(()=>entered.IsSet);
        for(int j=1;j<=50;j++) { var b=new byte[InputPacket.Size];b[0]=(byte)j;await sender.SendAsync(b); }
        await Until(()=>worker.Received>=51);
        Check(processed==1 && worker.Overflow==50-ReceiveWorker.Capacity,
            "dedicated ingress drains real UDP while admission is blocked; fixed ring overflows without waiting");
        Check(!poolThread && worker.ReaderAlive && worker.ConsumerAlive,"admission and socket ingestion run on dedicated threads");
        release.Set(); await Until(()=>processed==ReceiveWorker.Capacity+1);
        await sender.SendAsync(new byte[87]); await sender.SendAsync(new byte[600]);
        var final=new byte[InputPacket.Size];final[0]=99;await sender.SendAsync(final);
        await Until(()=>processed==ReceiveWorker.Capacity+2);
        Check(worker.Invalid>=2 && worker.ReaderAlive,"malformed and oversized datagrams do not kill ingestion");
        worker.Stop(); await worker.Completion.WaitAsync(TimeSpan.FromSeconds(2));
        Check(delivered.SequenceEqual(Enumerable.Range(0,ReceiveWorker.Capacity+1).Append(99)),
            "bounded FIFO preserves packet copies and never overwrites a packet under admission");
        Check(!worker.ReaderAlive && !worker.ConsumerAlive,"both receive workers complete on shutdown");
    }
    finally { release.Set();worker.Stop();await worker.Completion.WaitAsync(TimeSpan.FromSeconds(2)); }
}
{
    using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
    socket.Bind(new IPEndPoint(IPAddress.Loopback,0));
    using var sender=new UdpClient(AddressFamily.InterNetwork); sender.Connect((IPEndPoint)socket.LocalEndPoint!);
    using var entered=new ManualResetEventSlim(); using var release=new ManualResetEventSlim();
    bool accepted=true, original=false;long now=MonoClock.Us;
    var delayedClock=new ClockModel();delayedClock.Observe(now-1000,now-500,now-500,now);
    byte[] fresh=new InputPacket(3,7,1,now,now,2,0,0,65535,0,0).Encode(key);
    var worker=new ReceiveWorker(socket,(b,ep,at)=>
    {
        entered.Set();release.Wait();
        original=InputPacket.TryDecode(b,key,out var packet) && packet.SentUs==now;
        accepted=delayedClock.Deadline(packet,MonoClock.Us,out _);
    },_=>{});
    worker.Start();
    try
    {
        await sender.SendAsync(fresh);await Until(()=>entered.IsSet);
        await Task.Delay(140);worker.Stop();
        Check(!worker.Completion.IsCompleted,"shutdown does not dispose worker resources while admission is still executing");
        release.Set();await worker.Completion.WaitAsync(TimeSpan.FromSeconds(2));
        Check(original && !accepted,"a packet fresh at socket arrival remains stale after delayed processing; original deadline is preserved");
    }
    finally { release.Set();worker.Stop();await worker.Completion.WaitAsync(TimeSpan.FromSeconds(2)); }
}
{
    using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
    socket.Bind(new IPEndPoint(IPAddress.Loopback,0));
    var worker=new ReceiveWorker(socket,(_,_,_)=>{},_=>{});worker.Start();worker.Stop();
    await worker.Completion.WaitAsync(TimeSpan.FromSeconds(2));
    Check(!worker.ReaderAlive && !worker.ConsumerAlive,"shutdown unblocks an idle synchronous socket read");
}

// Actual TCP/TLS + UDP loopback, not a virtual-driver simulation claimed as real Windows qualification.
var output = new FakeOutput();
await using var server = new RemoteReceiver(output);
server.Start(IPAddress.Loopback, 0, 0);
string qr = server.OpenPairing(IPAddress.Loopback)!.Value.Text;
string token = qr.Split("token=")[1];
bool mismatchRejected=false;
try { await using var oldPeer=await TestPhone.Connect(server,token,false,false); }
catch(InvalidDataException) { mismatchRejected=true; }
Check(mismatchRejected && !server.View.Connected && server.View.Message.Contains("same DriveBench release"),
    "unsupported old peer receives a clear matched-version error without consuming pairing");
await using var phone = await TestPhone.Connect(server, token, false);
await phone.Wait(() => server.View.Sync && phone.NeutralFeedback, "sync and authenticated neutral UDP");
Check(server.View.Connected && !server.View.Armed, "live pinned TLS session and neutral UDP never auto-arm");
Check(phone.ReceiverVersion==RemoteReceiver.Version && phone.SourceHoldUs==200_000 && phone.RecoveryWindowUs==Admission.RecoveryWindowUs && phone.RecoveryPolicy==Admission.RecoveryPolicy, "welcome identifies the running PC receiver version");
bool busy = false;
try { await using var other = await TestPhone.Connect(server, phone.Credential, true); }
catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException) { busy = true; }
Check(busy && server.View.Connected, "a second phone cannot take over an active session");
phone.Arm();
await phone.Wait(() => phone.Armed && server.View.Armed, "arm acknowledgment");
phone.Throttle = 65535;
await phone.Wait(() => output.Report.Throttle == 255, "UDP throttle forwarding");
Check(output.Report.Throttle == 255 && output.DeadlineUs <= MonoClock.Us + InputTiming.SourceHoldUs, "live UDP input reaches output with finite original deadline");
bool detachedDuringArm=false;
Check(!server.TryPrepareOutputRecovery(()=>detachedDuringArm=true) && !detachedDuringArm && server.View.Armed,
    "atomic recovery rejects a stale released UI poll when Resume has already armed");

phone.SendInput = false;
await phone.Wait(() => !server.View.Armed && output.Report.IsNeutral, "silence expiry");
Check(!server.View.Armed && output.Report.IsNeutral, "live UDP silence clears throttle without TLS disconnect");
Check(server.ReceiveFaultNumber>0 && server.ReceiveTimingReport.Contains("Recovering") &&
    server.ReceiveTimingReport.Contains("max-gate-us="),"live expiry freezes the receive-stage report for Desktop export");
Check(server.View.Recovering,"brief silence preserves intent with neutral output and a new recovery challenge");
phone.SendInput = true;
await phone.Wait(()=>server.View.Armed && output.Report.Throttle==255,"automatic fresh-input recovery");
Check(server.View.Armed,"first genuinely fresh post-challenge input resumes without manual Resume");
phone.SendInput=false;
await phone.Wait(()=>!server.View.Armed && !server.View.Recovering && output.Report.IsNeutral,"long outage latches");
phone.SendInput=true;
await Task.Delay(180);
Check(!server.View.Armed && output.Report.IsNeutral,"after bounded recovery timeout fresh data cannot revive cancelled intent");
phone.Throttle = 0; await Task.Delay(150); phone.Arm();
await phone.Wait(() => phone.Armed && server.View.Armed, "deliberate second arm");
phone.Throttle = 32768;
await phone.Wait(() => output.Report.Throttle == 128, "second output");
await phone.Close();
await phone.Wait(() => !server.View.Connected && output.Report.IsNeutral, "TLS EOF clears output");
Check(output.Report.IsNeutral && !server.View.Connected, "live TLS EOF clears input independently of UDP watchdog");
Check(server.ReceiveTimingReport.Contains("Recovery lifetime:") &&
    !server.ReceiveTimingReport.Contains("completed=0; active-recovering"),
    "completed recovery counters survive session closure instead of reverting to misleading zero");
await using var resumed = await TestPhone.Connect(server, phone.Credential, true);
await resumed.Wait(() => server.View.Sync && resumed.NeutralFeedback, "reconnect sync");
Check(!server.View.Armed && resumed.Session != phone.Session, "reconnect creates new traffic session and stays released");
await resumed.Close();
await resumed.Wait(() => !server.View.Connected, "reconnect closed");
bool rejected = false;
try { await using var invalid = await TestPhone.Connect(server, token, false); }
catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException) { rejected = true; }
Check(rejected, "consumed pairing token cannot be reused");
if (args.Length == 2)
{
    await using var bridge = new HostConnection();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
    await bridge.StartAsync(args[0], false, timeout.Token, args[1]);
    await phone.Wait(() => bridge.CanArm, "actual pipe host startup");
    long expiry = MonoClock.Us + 85_000;
    bridge.Publish(new PadReport(12345, 0, 128), expiry, 44);
    await phone.Wait(() => bridge.Status.Report.Throttle == 128 && bridge.AppliedNetworkSequence == 44, "actual pipe report and sequence mapping");
    Check(bridge.Status.Report.Steering == 12345 && bridge.AppliedNetworkSequence == 44, "new bridge reaches separate dry-run Host through actual named pipes");
    await phone.Wait(() => bridge.CanArm && bridge.Status.Report.IsNeutral, "original deadline in separate Host");
    Check(MonoClock.Us >= expiry && bridge.Status.Report.IsNeutral, "running IPC pump cannot renew an expired network sample");
    bridge.Publish(new PadReport(0, 255, 0), MonoClock.Us + 85_000, 45);
    await phone.Wait(() => bridge.Status.Report.Brake == 255, "new report after deliberate re-arm epoch");
    bridge.Disarm();
    await phone.Wait(() => bridge.CanArm, "explicit bridge stop");
    Check(bridge.Status.Report.IsNeutral, "explicit stop clears separate Host output");
    bridge.PulseGameButton(MonoClock.Us + 40_000);
    await phone.Wait(() => bridge.Status.Report.Start, "separate Host Xbox Start/Menu press");
    Check(bridge.Status.State == LeaseState.Idle && bridge.Status.Report == new PadReport(0, 0, 0, true),
        "Xbox Start/Menu reaches the separate Host through the negotiated pipe without arming");
    bridge.CancelGameButton();
    await phone.Wait(() => bridge.CanArm && bridge.Status.Report.IsNeutral, "separate Host Xbox Start/Menu release");
    Check(bridge.Status.Report.IsNeutral, "release restores acknowledged neutral on the separate Host");
    if (Environment.GetEnvironmentVariable(LatencyTrace.DirectoryVariable) is { Length: > 0 })
        await VerifyTracedOutput(bridge);
}
Console.WriteLine($"{checks} network checks passed.");

async Task VerifyTracedOutput(HostConnection bridge)
{
    var slot = new OutputSlot();
    slot.Replace(bridge);
    await using var tracedServer = new RemoteReceiver(slot);
    tracedServer.Start(IPAddress.Loopback, 0, 0);
    string tracedPair = tracedServer.OpenPairing(IPAddress.Loopback)!.Value.Text;
    await using var tracedPhone = await TestPhone.Connect(tracedServer, tracedPair.Split("token=")[1], false);
    await tracedPhone.Wait(() => tracedServer.View.Sync && tracedPhone.NeutralFeedback && bridge.CanArm,
        "traced receiver and output ready");
    tracedPhone.Arm();
    await tracedPhone.Wait(() => tracedPhone.Armed && tracedServer.View.Armed, "traced receiver armed");
    tracedPhone.Throttle = 32768;
    await tracedPhone.Wait(() => bridge.Status.Report.Throttle == 128, "traced UDP through output bridge");
    Check(bridge.AppliedNetworkSequence > 0, "traced receiver and bridge deliver authenticated UDP");
}

async Task FeedbackFailureChecks()
{
    int holdFeedback=0,failFeedback=0;
    var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var reverseOutput=new FakeOutput();
    await using var reverseServer=new RemoteReceiver(reverseOutput, async token=>
    {
        if(Interlocked.Exchange(ref failFeedback,0)==1) throw new SocketException((int)SocketError.NetworkUnreachable);
        if(Volatile.Read(ref holdFeedback)==0) return;
        entered.TrySetResult();await release.Task.WaitAsync(token);
    });
    reverseServer.Start(IPAddress.Loopback,0,0);
    var pairing=reverseServer.OpenPairing(IPAddress.Loopback)!.Value.Text;
    await using var reversePhone=await TestPhone.Connect(reverseServer,pairing.Split("token=")[1],false);
    await reversePhone.Wait(()=>reverseServer.View.Sync && reversePhone.NeutralFeedback,"feedback test setup");
    reversePhone.SourceAgeUs=25_000;reversePhone.Arm();
    await reversePhone.Wait(()=>reverseServer.View.Armed && reversePhone.Armed,"feedback test arm");
    reversePhone.Throttle=65535;
    await reversePhone.Wait(()=>reverseOutput.Report.Throttle==255,"feedback test input");
    Volatile.Write(ref holdFeedback,1);
    try
    {
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        ulong before=reverseServer.View.ReceivedSequence;
        await Task.Delay(500);
        Check(reverseServer.View.Armed && reverseOutput.Report.Throttle==255,
            "continuous input remains armed while outgoing feedback is stalled");
        Check(reverseServer.View.ReceivedSequence>=before+3,
            "UDP receive keeps admitting fresh sequences while feedback is blocked");
    }
    finally { Volatile.Write(ref holdFeedback,0);release.TrySetResult(); }
    Volatile.Write(ref failFeedback,1);
    await reversePhone.Wait(()=>reverseServer.ReceiveTimingReport.Contains("return feedback send failed"),"return send error observed");
    Check(reverseServer.View.Armed && reverseOutput.Report.Throttle==255,"return-only send failure cannot cancel fresh forward input");
    reversePhone.SendInput=false;
    await reversePhone.Wait(()=>!reverseServer.View.Armed && reverseOutput.Report.IsNeutral,"post-feedback silence");
    Check(reverseOutput.Report.IsNeutral,"real silence still expires after the feedback-path fix");
    // Old-session cancellation must free the feedback worker without releasing its test gate.
    entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    reversePhone.SourceAgeUs=0;reversePhone.Throttle=0;reversePhone.SendInput=true;
    Volatile.Write(ref holdFeedback,1);
    try
    {
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Volatile.Write(ref holdFeedback,0);
        await reversePhone.Close();
        await reversePhone.Wait(()=>!reverseServer.View.Connected,"blocked feedback session closed");
        await using var nextPhone=await TestPhone.Connect(reverseServer,reversePhone.Credential,true);
        await nextPhone.Wait(()=>reverseServer.View.Sync && nextPhone.NeutralFeedback,"feedback worker after canceled peer");
        Check(nextPhone.Session!=reversePhone.Session && !reverseServer.View.Armed,
            "closing a peer cancels its blocked feedback and a new session gets feedback unarmed");
    }
    finally { Volatile.Write(ref holdFeedback,0);release.TrySetResult(); }
}

sealed class FakeOutput : IOutputOwner
{
    private readonly object _gate = new();
    private PadReport _report;
    private int _gameButtonPulses, _gameButtonCancels;
    public bool SupportsDigital { get; init; }
    public volatile int DigitalHeld;
    public void PublishDigital(DigitalFrame update, PadReport report, long deadline, ulong sequence, ulong session, long admitted)
    {
        if (sequence != 0) Publish(report, deadline, sequence);
        DigitalHeld = update.Held;
    }
    public int GameButtonPulses => Volatile.Read(ref _gameButtonPulses);
    public int GameButtonCancels => Volatile.Read(ref _gameButtonCancels);
    public void PulseGameButton(long untilUs) { if (untilUs > MonoClock.Us) Interlocked.Increment(ref _gameButtonPulses); }
    public void CancelGameButton() => Interlocked.Increment(ref _gameButtonCancels);
    public long DeadlineUs { get; private set; }
    public bool Ready => true;
    public volatile bool PermitArm = true;
    public bool CanArm => PermitArm;
    public HostStatus Status => default;
    public ulong AppliedNetworkSequence { get; private set; }
    public PadReport Report { get { lock (_gate) return MonoClock.Us < DeadlineUs ? _report : default; } }
    public void Publish(PadReport report, long absoluteDeadlineUs, ulong sequence)
    { lock (_gate) { _report = report; DeadlineUs = absoluteDeadlineUs; AppliedNetworkSequence = sequence; } }
    public void Disarm() { lock (_gate) { _report = default; DeadlineUs = 0; AppliedNetworkSequence = 0; } }
}

sealed class TestPhone : IAsyncDisposable
{
    private readonly TcpClient _tcp = new();
    private SslStream? _tls;
    private UdpClient? _udp;
    private readonly CancellationTokenSource _stop = new();
    private Task[] _tasks = [];
    private readonly object _gate = new();
    private uint _epoch = 1;
    private uint _requestedEpoch;
    private long _command;
    private long _acknowledged;
    private string _commandName = "none";
    private bool _armed, _recovering;
    public bool Ready { get { lock (_gate) return _ready; } }
    public string Reason { get { lock (_gate) return _reason; } }
    private bool _ready; private string _reason = "";
    private byte[] _inputKey = [], _statusKey = [];
    public ulong Session { get; private set; }
    public string Credential { get; private set; } = "";
    public bool Buttons { get; private set; }
    public volatile bool UseDigital;
    public Func<long, byte[], bool>? ReplayDigital;
    public bool Digital { get; private set; }
    public volatile bool Interactive = true;
    private long _gameTapUs, _queuedTapAgeUs = -1;
    public void TapGameButton(long ageUs = 0) => Interlocked.Exchange(ref _queuedTapAgeUs, ageUs);
    public string DeviceId { get; private set; } = "";
    public string ReceiverVersion { get; private set; } = "";
    public long SourceHoldUs { get; private set; }
    public long RecoveryWindowUs { get; private set; }
    public string RecoveryPolicy { get; private set; } = "";
    public readonly record struct FeedbackObservation(ulong Session, uint Epoch, ulong Input, ulong Feedback,
        long OriginalUs, long ReceiptUs, ushort Flags, long ReceiverProducedUs, long ReceiverEncodedUs);
    public Action<FeedbackObservation>? FeedbackObserved;
    public Action<ulong,long,long,long,long>? InputObserved;
    public volatile bool NeutralFeedback;
    public volatile bool AutoActivate;
    public volatile bool SendInput = true;
    public volatile int SendPeriodUs = 12_000;
    public volatile uint SourceAgeUs;
    public volatile int PacketAgeUs;
    public volatile ushort Throttle;
    private ulong _sentInputSequence;
    public ulong SentInputSequence => Volatile.Read(ref _sentInputSequence);
    internal byte[] EncodeNeutralProbeForTest(ulong sequence)
    {
        long now = MonoClock.Us;
        return new InputPacket(2, Session, sequence, now, now, Epoch, 0, 0, 0, 0, 0, Buttons).Encode(_inputKey);
    }
    public bool Armed { get { lock (_gate) return _armed; } }
    public uint Epoch { get { lock (_gate) return _epoch; } }
    public long Acknowledged { get { lock (_gate) return _acknowledged; } }
    public volatile bool Terminal;
    public string? TerminalCause { get; private set; }
    public volatile Func<Task>? BeforeControlReply;
    public volatile bool Gyro;
    public volatile bool SendPostureProof;
    public volatile short Steering;
    public bool PostureSupported { get; private set; }
    private volatile bool _postureSuspended;
    public bool PostureSuspended => _postureSuspended;
    public void PostureCommand(string name, uint? expectedEpoch = null)
    {
        lock (_gate) { _command++; _commandName = name; _requestedEpoch = expectedEpoch ?? _epoch; }
    }
    public void Arm(uint? expectedEpoch = null) { lock (_gate) { _command++; _commandName = "arm"; _requestedEpoch = expectedEpoch ?? _epoch; } }
    public void Stop() { lock (_gate) { _command++; _commandName = "stop"; } }
    public static async Task<TestPhone> Connect(RemoteReceiver receiver, string token, bool resume, bool supportsRecovery=true,
        bool persistent=false, string deviceId="", int buttonVersion=0, bool automatic=false, string? pinnedIdentity=null, bool usb=false, IPAddress? target=null, bool dedicatedInput=false, bool dedicatedFeedbackReader=false, bool posture=false,
        string? enrollmentId=null, string? enrollmentSecret=null, byte[]? expectedKey=null, bool digital=false)
    {
        target ??= IPAddress.Loopback;
        var p = new TestPhone();
        try
        {
            await p._tcp.ConnectAsync(target, receiver.ControlPort); p._tcp.NoDelay = true;
            string pin = pinnedIdentity ?? receiver.Fingerprint;
            p._tls = new SslStream(p._tcp.GetStream(), false, (_, cert, _, _) => cert != null &&
                (expectedKey == null
                    ? Convert.ToHexString(SHA256.HashData(cert.GetRawCertData())).Equals(pin, StringComparison.OrdinalIgnoreCase)
                    : cert.GetPublicKey().SequenceEqual(expectedKey)));
            await p._tls.AuthenticateAsClientAsync("DriveBench-test");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            object hello = persistent
                ? new { v = 1, recovery = supportsRecovery ? 4 : 3, token = resume ? "" : token, resume,
                    name = "Loopback test phone", auth = 2, device = deviceId, enrollDevice = enrollmentId, enrollCredential = enrollmentSecret, gameButton = buttonVersion, digitalButtons = digital ? 1 : 0, posture = posture ? 1 : 0, automaticControls = automatic ? 1 : 0, link = usb ? "usb" : null }
                : new { v = 1, recovery = supportsRecovery ? 4 : 3, token, resume, name = "Loopback test phone", gameButton = buttonVersion, digitalButtons = digital ? 1 : 0, posture = posture ? 1 : 0, automaticControls = automatic ? 1 : 0, link = usb ? "usb" : null };
            await ControlFraming.WriteAsync(p._tls, hello, timeout.Token);
            var welcome = await ControlFraming.ReadAsync(p._tls, timeout.Token);
            if (welcome.GetProperty("type").GetString() == "error")
                throw new InvalidDataException(welcome.GetProperty("reason").GetString());
            if (usb && welcome.GetProperty("link").GetString() != "usb")
                throw new InvalidDataException("Receiver did not confirm USB");
            if (persistent && resume)
            {
                string nonce = welcome.GetProperty("nonce").GetString()!;
                await ControlFraming.WriteAsync(p._tls, new { type = "proof",
                    proof = TrustedDeviceStore.Proof(token, deviceId, nonce, receiver.Fingerprint) }, timeout.Token);
                welcome = await ControlFraming.ReadAsync(p._tls, timeout.Token);
            }
            if(welcome.GetProperty("type").GetString()=="error") throw new InvalidDataException(welcome.GetProperty("reason").GetString());
            if (automatic && welcome.GetProperty("automaticControls").GetInt32() != 1)
                throw new InvalidDataException("Receiver does not support automatic controls");
            p.PostureSupported = welcome.TryGetProperty("posture", out var support) && support.GetInt32() == 1;
            p.Digital = welcome.TryGetProperty("digitalButtons", out var feature) && feature.GetInt32() == 1 &&
                welcome.GetProperty("digitalInputBytes").GetInt32() == DigitalPacket.Size;
            p.Buttons = welcome.TryGetProperty("gameButton", out var buttons) && buttons.GetInt32() == 2;
            if (welcome.GetProperty("inputBytes").GetInt32() != (p.Buttons ? InputPacket.ButtonSize : InputPacket.Size))
                throw new InvalidDataException("Unexpected input format");
            p.Session = welcome.GetProperty("session").GetUInt64();
            p.ReceiverVersion=welcome.TryGetProperty("receiverVersion",out var version)?version.GetString()!:"";
            p.SourceHoldUs=welcome.GetProperty("sourceHoldUs").GetInt64();
            p.RecoveryWindowUs=welcome.GetProperty("recoveryWindowUs").GetInt64();p.RecoveryPolicy=welcome.GetProperty("recoveryPolicy").GetString()!;
            p.Credential = persistent && resume ? token : welcome.GetProperty("credential").GetString()!;
            p.DeviceId = welcome.TryGetProperty("device", out var identity) ? identity.GetString()! : "";
            p._inputKey = Convert.FromBase64String(welcome.GetProperty("inputKey").GetString()!);
            p._statusKey = Convert.FromBase64String(welcome.GetProperty("statusKey").GetString()!);
            p._udp = new UdpClient(target.AddressFamily); p._udp.Connect(target, welcome.GetProperty("inputPort").GetInt32());
            Task input = dedicatedInput
                ? Task.Factory.StartNew(p.SendDedicated, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
                : Task.Run(p.Send);
            Task feedback = dedicatedFeedbackReader
                ? Task.Factory.StartNew(p.ReadFeedbackDedicated, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
                : Task.Run(p.Feedback);
            p._tasks = [Task.Run(p.Control), input, feedback]; return p;
        }
        catch (EndOfStreamException error)
        {
            await p.DisposeAsync();
            throw new EndOfStreamException($"Receiver closed the pairing exchange (reconnect={resume}, " +
                $"persistent={persistent}, active={receiver.View.Connected}). {receiver.LastHandshakeFailure}", error);
        }
        catch { await p.DisposeAsync(); throw; }
    }
    private async Task Control()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                await ControlFraming.ReadAsync(_tls!, _stop.Token); long phone2 = MonoClock.Us - 123_456;
                if (BeforeControlReply is { } pause) await pause();
                long command; string name; uint epoch;
                lock (_gate) { command = _command; name = _commandName; epoch = _requestedEpoch; }
                await ControlFraming.WriteAsync(_tls!, new { phone2, phone3 = MonoClock.Us - 123_456, command = name, request = command, gyro = Gyro, epoch }, _stop.Token);
                var ack = await ControlFraming.ReadAsync(_tls!, _stop.Token);
                lock (_gate)
                {
                    _epoch = ack.GetProperty("epoch").GetUInt32();
                    _postureSuspended = ack.TryGetProperty("postureSuspended", out var posture) && posture.GetBoolean();
                    _armed = ack.GetProperty("armed").GetBoolean();
                    _recovering = ack.GetProperty("recovering").GetBoolean();
                    _ready = ack.GetProperty("ready").GetBoolean();
                    _reason = ack.GetProperty("reason").GetString()!;
                    _acknowledged = ack.GetProperty("command").GetInt64();
                }
                if (ack.GetProperty("terminal").GetBoolean())
                {
                    TerminalCause = ack.TryGetProperty("closeCause", out var cause) ? cause.GetString() : null;
                    Terminal = true;
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
    }
    private async Task Send()
    {
        ulong sequence = 0;
        try
        {
            int periodUs = SendPeriodUs;
            using var timer = new PeriodicTimer(TimeSpan.FromTicks(periodUs * 10L));
            while (await timer.WaitForNextTickAsync(_stop.Token))
            {
                int nextPeriodUs = SendPeriodUs;
                if (nextPeriodUs != periodUs)
                {
                    periodUs = nextPeriodUs;
                    timer.Period = TimeSpan.FromTicks(periodUs * 10L);
                }
                if (!SendInput) continue;
                await _udp!.SendAsync(CreateInput(++sequence), _stop.Token);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or ObjectDisposedException) { }
    }
    // Independent cadence for Windows engineering trials. Never catch up missed slots in a burst.
    private void SendDedicated()
    {
        using var timer = DriveBench.Host.MovementWakeTimer.TryCreate();
        // A faster synthetic sender exposes the Host's movement spacing without changing product traffic.
        int rate = Environment.GetEnvironmentVariable("DRIVEBENCH_TEST_MOVEMENT_SPACING") == "1" ? 240 :
            Environment.GetEnvironmentVariable("DRIVEBENCH_TEST_120HZ") == "1" ? 120 : 60;
        long origin = Stopwatch.GetTimestamp();
        long slot = 0;
        ulong sequence = 0;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                long now = Stopwatch.GetTimestamp();
                long due = origin + slot * Stopwatch.Frequency / rate;
                if (now < due)
                {
                    if (timer?.Arm(due, now) == true) timer.Handle.WaitOne();
                    else Thread.Sleep(TimeSpan.FromMilliseconds(Math.Ceiling((due - now) * 1000d / Stopwatch.Frequency)));
                    continue;
                }
                slot = (now - origin) * rate / Stopwatch.Frequency + 1;
                if (!SendInput) continue;
                if (InputObserved is { } observe)
                {
                    long beforeEncode = MonoClock.Us;
                    var bytes = CreateInput(++sequence);
                    long submit = MonoClock.Us;
                    _udp!.Client.Send(bytes);
                    observe(sequence, LatencyTrace.ToUs(due), beforeEncode, submit, MonoClock.Us);
                }
                else _udp!.Client.Send(CreateInput(++sequence));
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private byte[] CreateInput(ulong sequence)
    {
        bool armed; uint epoch;
        lock (_gate) { armed = _armed || _recovering; epoch = _epoch; }
        long now = MonoClock.Us - 123_456;
        long sent = now - PacketAgeUs;
        bool foreground = Buttons && Interactive;
        long tapAge = Interlocked.Exchange(ref _queuedTapAgeUs, -1);
        if (tapAge >= 0) _gameTapUs = now - tapAge;
        Volatile.Write(ref _sentInputSequence, sequence);
        var packet = new InputPacket((ushort)((armed ? 3 : 2) | (foreground ? 64 : 0) |
            (Gyro ? 12 : 0) | (SendPostureProof && !armed ? 128 : 0)), Session, sequence,
            sent, sent - SourceAgeUs, epoch, armed ? Steering : (short)0, 0,
            armed ? Throttle : (ushort)0, Gyro ? SourceAgeUs : 0, SourceAgeUs,
            Buttons, foreground ? _gameTapUs : 0);
        if (armed && ReplayDigital is { } replay)
        {
            var frame = new byte[DigitalPacket.Size];
            packet.Encode(_inputKey).AsSpan(0, 72).CopyTo(frame);
            frame[4] = 5;
            frame.AsSpan(80, 28).Fill(255);
            if (!replay(sent, frame)) return packet.Encode(_inputKey);
            Wire.Sign(frame, _inputKey, 164);
            return frame;
        }
        if (!UseDigital || !armed) return packet.Encode(_inputKey);
        var bytes = new byte[DigitalPacket.Size];
        packet.Encode(_inputKey).AsSpan(0, 72).CopyTo(bytes);
        bytes[4] = 5;
        bytes[73] = 1;
        bytes[140] = 1;
        bytes.AsSpan(80, 28).Fill(255);
        Wire.Sign(bytes, _inputKey, 164);
        return bytes;
    }
    private async Task Feedback()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var data = await _udp!.ReceiveAsync(_stop.Token);
                ObserveFeedback(data.Buffer);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }
    private void ReadFeedbackDedicated()
    {
        try
        {
            var socket = _udp!.Client;
            var bytes = new byte[128];
            while (!_stop.IsCancellationRequested) ObserveFeedback(bytes.AsSpan(0, socket.Receive(bytes)));
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
    }

    private void ObserveFeedback(ReadOnlySpan<byte> data)
    {
        if (data.Length != 80 || !Wire.Authentic(data, _statusKey, 64)) return;
        long receipt = MonoClock.Us - 123_456;
        NeutralFeedback = true;
        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
        uint epoch;
        lock (_gate)
        {
            if (AutoActivate && Interactive && _ready && !_armed && !_recovering &&
                _command == _acknowledged && (flags & 63) == 10)
            {
                _command++;
                _commandName = "arm";
                _requestedEpoch = _epoch;
            }
            epoch = _epoch;
        }
        FeedbackObserved?.Invoke(new(Session, epoch, BinaryPrimitives.ReadUInt64LittleEndian(data[24..]),
            BinaryPrimitives.ReadUInt64LittleEndian(data[16..]), BinaryPrimitives.ReadInt64LittleEndian(data[32..]),
            receipt, flags, BinaryPrimitives.ReadInt64LittleEndian(data[40..]), BinaryPrimitives.ReadInt64LittleEndian(data[48..])));
    }

    public async Task Wait(Func<bool> condition, string name)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        while (!condition()) { try { await Task.Delay(10, timeout.Token); } catch (OperationCanceledException) { throw new Exception("Timed out: " + name); } }
    }
    internal static async Task WaitForReceiverControlWorkers(RemoteReceiver receiver)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!receiver.ControlClientsDrained)
            await Task.Delay(10, timeout.Token);
    }
    public async Task Close()
    {
        _stop.Cancel(); _tcp.Dispose(); _udp?.Dispose();
        try { await Task.WhenAll(_tasks).WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
    }
    public async ValueTask DisposeAsync() { await Close(); _tls?.Dispose(); }
}
