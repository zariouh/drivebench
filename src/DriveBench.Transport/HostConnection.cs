using Microsoft.Win32.SafeHandles;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.IO.Pipes;
using DriveBench.Core;

namespace DriveBench.Transport;

public readonly record struct OutputAvailability(bool Ready, bool CanArm, string Reason)
{
    public bool VerificationWarning { get; init; }
}
public enum OutputReadback { Unavailable, DryRun, Verifying, VerificationUnavailable, Matches, PersistentMismatch }

public enum HostStartupPoint { ProcessCreated, IpcConnected, ControllerReported }

public interface IOutputOwner
{
    OutputAvailability Availability => new(Ready, CanArm, Ready ? "Waiting for the PC controller to confirm neutral" : "PC controller unavailable — click Restart controller on PC");
    bool Ready { get; }
    bool CanArm { get; }
    HostStatus Status { get; }
    ulong AppliedNetworkSequence { get; }
    void Publish(PadReport report, long absoluteDeadlineUs, ulong networkSequence);
    void Publish(PadReport report, long absoluteDeadlineUs, ulong networkSequence, ulong diagnosticSession)
        => Publish(report, absoluteDeadlineUs, networkSequence);
    void Publish(PadReport report, long absoluteDeadlineUs, ulong networkSequence, ulong diagnosticSession, long acceptedUs)
        => Publish(report, absoluteDeadlineUs, networkSequence, diagnosticSession);
    void PublishAtRate(byte rate, DigitalFrame? update, PadReport report, long deadline, ulong sequence, ulong session, long admitted)
    {
        if (update != null) PublishDigital(update, report, deadline, sequence, session, admitted);
        else Publish(report, deadline, sequence, session, admitted);
    }
    bool SupportsDigital => false;
    // The update is borrowed. Implementations copy it before returning.
    void PublishDigital(DigitalFrame update, PadReport report, long deadline, ulong sequence, ulong session, long admitted)
    {
        if (sequence != 0) Publish(report, deadline, sequence, session, admitted);
    }
    void PulseGameButton(long untilUs) { }
    void CancelGameButton() { }
    void Disarm();
}

/// <summary>Owns a separate output process. Its pump never extends the deadline of a received phone sample.</summary>
public sealed class HostConnection : IOutputOwner, IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private Stream? _pipe;
#if DB11_IMMEDIATE
    internal sealed class EventWake : IDisposable
    {
        private readonly AutoResetEvent _signal = new(false);
        private readonly CancellationTokenRegistration _stopWake;
        internal EventWake(CancellationToken stop)
        {
            Set();
            Wait(0); // Prepare both paths before registering cancellation or starting the writer.
            _stopWake = stop.UnsafeRegister(static state => ((EventWake)state!).Set(), this);
        }
        internal void Set() => _signal.Set();
        internal bool Wait(int milliseconds) => _signal.WaitOne(milliseconds);
        public void Dispose()
        {
            _stopWake.Dispose();
            _signal.Dispose();
        }
    }
    private EventWake? _eventWake;
#endif
    private readonly SemaphoreSlim _changed = new(0, 1);
    private Process? _host;
    private Task[] _tasks = [];
    private readonly SemaphoreSlim _retirement = new(1);
    private readonly TaskCompletionSource _failureFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _cancelCallbacks = Task.CompletedTask, _flightPreservation = Task.CompletedTask;
    internal Action? TestPreserveFailure { get; set; }
    internal Action<ProcessStartInfo>? TestHostStartup { get; set; }
    internal Action<InputFrame>? BeforeIpcWriteForTest { get; set; }
    internal Action<InputFrame>? AfterIpcWriteForTest { get; set; }
    private bool _ready, _fault, _failureClaimed, _closing, _disposed;
    private string _failureReason = "";
    private string _failureAvailabilityReason = " · Click Restart controller on PC";
    private uint _epoch = 1;
    private ulong _sequence, _netSequence, _applied, _sourceSession;
    private long _diagnosticAcceptedUs;
    private string? _pipeName;
    private int? _processId;
    internal int? ProcessId => _processId;
    private HostProgressTrace? _progressTrace;
    private int _flightFrozen;
    private string _hostBuild = "unknown";
    public HostFlightSnapshot? FlightSnapshot(string reason = "CURRENT")
    {
        string? instance = _pipeName;
        if (instance == null) return null;
        long now = Stopwatch.GetTimestamp();
        HostStatus status;
        HostStatus[] changes;
        lock (_gate) { status = _status; changes = _verificationChanges.ToArray(); }
        int unavailable = 0;
        var trace = _progressTrace;
        var events = trace?.ReadOutput(1024, out unavailable) ?? [];
        return new(_hostBuild, instance, _processId ?? 0, FlightRecorder.NowUs, status.Epoch, reason,
            Identity + trace?.Describe(now), WatchdogTiming, events, unavailable,
            new HostVerificationHistory(status, changes));
    }
    [Conditional("DRIVEBENCH_FLIGHT_RECORDER")]
    private void ReadHostBuild(string path)
    {
        try { _hostBuild = FileVersionInfo.GetVersionInfo(path).ProductVersion ?? "unknown"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception) { }
    }

    [Conditional("DRIVEBENCH_HOST_FLIGHT_RECORDER")]
    private void EnableHostFlight(ProcessStartInfo start) =>
        start.Environment[HostProgressTrace.EnvironmentVariable] = "1";

    [Conditional("DRIVEBENCH_FLIGHT_RECORDER")]
    private void PreserveFlight(string reason)
    {
        if (Interlocked.Exchange(ref _flightFrozen, 1) != 0) return;
        try { if (FlightSnapshot(reason) is { } snapshot) HostFlightHistory.Keep(snapshot); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OutOfMemoryException)
        { /* A diagnostics failure must not prevent process termination. */ }
    }
    private HostStatusMailbox? _statusMailbox, _previewMailbox;
    private readonly object _previewGate = new();
    private bool _previewRetired;
    private HostWorkerCheckpoint? _workerCheckpoint;
    private bool _sharedStatusObserved;
    private long _pipeStatusReceived, _pipeCompleted;
    private static readonly long ProgressLimit = Stopwatch.Frequency * 150 / 1000;
    private long _deadlineUs, _progress, _completed, _statusReceived;
    private long _verificationSince;
    private readonly Queue<HostStatus> _verificationChanges = new(32);
    private OutputReadback _observedReadback = OutputReadback.Unavailable;
    public string? WatchdogTiming { get; private set; }
    public string Identity => $"output-instance={_pipeName ?? "unassigned"} output-pid={_processId?.ToString() ?? "none"} completion-source={(_sharedStatusObserved ? "shared-report" : "pipe")}";
    private PadReport _report;
    private byte _rateHint;
    private readonly PendingDigital _digital = new();
    private GameButtonCommand _gameButtonCommand;
    private long _gameButtonUntilUs;
    private HostStatus _status;
    // Only the startup/replacement continuation installs a waiter. It shares
    // status and lifecycle ordering with the existing authoritative gate.
    private TaskCompletionSource? _startupReadinessChanged;
    private const int SequenceHistoryCapacity = 128;
    private static readonly Lazy<bool> IpcWriterPrepared = new(PrepareIpcWriter);
    private readonly Dictionary<ulong, ulong> _mapping = new(SequenceHistoryCapacity);
    private readonly Queue<ulong> _mappedSequences = new(SequenceHistoryCapacity);
    public event Action<string>? Interrupted;
    // One expiry per retired output epoch. DisarmLocked supersedes it. Only
    // Receiver supervision consumes it, independently of either status channel.
    private long _pendingExpiryUs;
    internal bool HasSourceExpiry => Volatile.Read(ref _pendingExpiryUs) != 0;

    internal bool TakeSourceExpiry(ulong session, long deadlineUs)
    {
        lock (_gate)
        {
            long expired = _pendingExpiryUs;
            Volatile.Write(ref _pendingExpiryUs, 0);
            // Publish can win after neutral confirmation. Even a replacement
            // with the same deadline is independent of the retired movement.
            return expired > 0 && !_fault && !_closing && _deadlineUs == 0 &&
                _sourceSession == session && expired == deadlineUs;
        }
    }

    // Submission stops duplicate neutral IPC. A real controller also needs matching
    // readback to grant authority. Existing probes can establish it independently.
    private bool CanArmLocked => NeutralAcknowledgedLocked && (!_status.RealDriver || _status.ReadbackMatches);
    public OutputAvailability Availability
    {
        get
        {
            lock (_gate)
            {
                if (_fault) return new(false, false, _failureAvailabilityReason);
                if (!_ready) return new(false, false, "Starting the PC controller…");
                return _observedReadback switch
                {
                    OutputReadback.PersistentMismatch => new(true, false, "PC controller output differs from submitted controls") { VerificationWarning = true },
                    OutputReadback.VerificationUnavailable => new(true, false, "Windows cannot verify controller output") { VerificationWarning = true },
                    _ => new(true, CanArmLocked, "Waiting for the PC controller to confirm neutral")
                };
            }
        }
    }
    public bool Ready { get { lock (_gate) return _ready && !_fault; } }
    public bool CanArm { get { lock (_gate) return CanArmLocked; } }
    public HostStatus Status { get { lock (_gate) return _status; } }
    public OutputReadback Readback
    {
        get { lock (_gate) return _ready && !_fault ? _observedReadback : OutputReadback.Unavailable; }
    }
    public ObservedController? CurrentObservation
    {
        get
        {
            lock (_gate)
                return _ready && !_fault && !_closing && _status.Epoch == _epoch &&
                    _observedReadback is OutputReadback.Matches or OutputReadback.PersistentMismatch
                    ? _status.Verification.Observed : null;
        }
    }
    public HostStatus? ReadPreviewStatus()
    {
        HostStatus sampled;
        lock (_previewGate)
        {
            if (_previewRetired) return null;
            if (_previewMailbox == null || !_previewMailbox.TryRead(out sampled)) sampled = default;
        }
        lock (_gate)
        {
            if (!_ready || _fault || _closing) return null;
            if (sampled.Epoch != _epoch || sampled.CompletedTicks < _status.CompletedTicks) sampled = _status;
            long now = Stopwatch.GetTimestamp();
            return sampled.Epoch == _epoch && sampled.CompletedTicks > 0 && sampled.CompletedTicks <= now &&
                Stopwatch.GetElapsedTime(sampled.CompletedTicks, now) <= TimeSpan.FromMilliseconds(150) ? sampled : null;
        }
    }

    private static OutputReadback ClassifyReadback(HostStatus status, long since)
    {
        if (!status.RealDriver) return OutputReadback.DryRun;
        if (status.ReadbackMatches) return OutputReadback.Matches;
        if (status.CompletedTicks - since < Stopwatch.Frequency / 2) return OutputReadback.Verifying;
        return status.Verification.Kind == VerificationKind.Mismatch
            ? OutputReadback.PersistentMismatch : OutputReadback.VerificationUnavailable;
    }
    public ulong AppliedNetworkSequence { get { lock (_gate) return _applied; } }
    public async Task StartAsync(string executable, bool real, CancellationToken token, string? managedAssembly = null,
        Action<HostStartupPoint>? startupObserver = null)
    {
        string name = "DriveBench-" + Guid.NewGuid().ToString("N");
        _pipeName = name;
        ReadHostBuild(managedAssembly ?? executable);
        _progressTrace = HostProgressTrace.TryOpen(name, supervisor: true, enabled: FlightRecording.HostEnabled);
        _statusMailbox = HostStatusMailbox.TryOpen(name, supervisor: true);
        _workerCheckpoint = HostWorkerCheckpoint.TryOpen(name, supervisor: true);
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        EnableHostFlight(start);
        WindowsExecutionProfile.ConfigureHost(start);
#if !DRIVEBENCH_EXECUTION_LAB
        start.Environment.Remove("DOTNET_TC_QuickJitForLoops");
        start.Environment.Remove("COMPlus_TC_QuickJitForLoops");
#endif
        if (managedAssembly != null) start.ArgumentList.Add(managedAssembly);
        start.ArgumentList.Add(name); start.ArgumentList.Add(real ? "vigem" : "dry-run");
        start.ArgumentList.Add("game-buttons-v3"); // Older Hosts reject the new launch contract before opening output.
#if DB11
        var recording = RemoteReceiver.Latency.Experiment == null ? null : HostRecording.Prepare(start,name);
        if (RemoteReceiver.Latency.Experiment?.Window?.SignalName is { } signal)
            start.Environment[InterruptionWindow.SignalVariable] = signal;
#endif
        TestHostStartup?.Invoke(start);
        _host = Process.Start(start) ?? throw new IOException("Could not start output host");
        _processId = _host.Id;
#if DB11
        recording?.Started(_host.Id);
        if (RemoteReceiver.Latency.Experiment?.Window is { } window) window.Owner=recording;
        RemoteReceiver.Latency.Experiment?.Window?.Host(_host.Id);
#endif
        startupObserver?.Invoke(HostStartupPoint.ProcessCreated);
        FlightRecording.Record(FlightKind.HOST_STATE, FlightRecorder.NowUs, a: _host.Id, reason: FlightReason.START);
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await pipe.ConnectAsync(10_000, token); }
        catch { pipe.Dispose(); throw; }
        startupObserver?.Invoke(HostStartupPoint.IpcConnected);
        await AttachAsync(pipe, token, name);
        startupObserver?.Invoke(HostStartupPoint.ControllerReported);
    }
    // The same pump/status/watchdog can be exercised over a test duplex stream without a virtual driver.
    internal async Task AttachAsync(Stream stream, CancellationToken token, string? pipeName = null,
        HostStatusMailbox? statusMailbox = null, HostProgressTrace? progressTrace = null,
        HostWorkerCheckpoint? workerCheckpoint = null)
    {
        if (_pipe != null) throw new InvalidOperationException("Output already attached");
        _pipe = stream;
        _pipeName = pipeName;
        if (statusMailbox != null) _statusMailbox = statusMailbox;
        // Prepare the independent read-only view before starting the pumps. A minimized
        // Receiver may otherwise first map it while restoring during active driving.
        lock (_previewGate)
        {
            if (!_previewRetired) _previewMailbox = _statusMailbox?.TryCreatePreviewReader();
        }
        if (progressTrace != null) _progressTrace = progressTrace;
        if (workerCheckpoint != null) _workerCheckpoint = workerCheckpoint;
        _progress = Stopwatch.GetTimestamp();
        bool dedicated = IpcExecution.DedicatedWriter && OperatingSystem.IsWindows() && stream is PipeStream;
#if DB11_IMMEDIATE
        if (dedicated && File.Exists(Path.Combine(AppContext.BaseDirectory, "DB11-EVENT")))
            _eventWake = new EventWake(_stop.Token);
        RemoteReceiver.Latency.Experiment?.Window?.WriterMode(
            !dedicated ? "async" : _eventWake != null ? "event" : "semaphore");
#endif
        var pump = dedicated
            ? Task.Factory.StartNew(() => Pump(true), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap()
            : Task.Run(() => Pump(false));
        _tasks = [Task.Run(ReadStatus), pump, Task.Run(Supervise)];
        try { await WaitForStartupReadinessAsync(TimeSpan.FromSeconds(10), token).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            const string reason = "Output host startup timed out";
            Fail(reason);
            throw new IOException(reason);
        }
    }

    public async Task WaitForStartupNeutralAsync(Func<bool> alreadyArmed, CancellationToken token)
    {
        try { await WaitForStartupReadinessAsync(TimeSpan.FromSeconds(2), token, alreadyArmed).ConfigureAwait(false); }
        catch (TimeoutException) { throw new IOException(Availability.Reason); }
    }

    internal async Task WaitForStartupReadinessAsync(TimeSpan budget, CancellationToken token, Func<bool>? alreadyArmed = null)
    {
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            // A phone can Arm after the neutral acknowledgement and before the
            // continuation runs. Read that state outside the Host gate.
            if (alreadyArmed?.Invoke() == true) return;

            TaskCompletionSource signal;
            TimeSpan remaining;
            lock (_gate)
            {
                if (_fault) throw new IOException(_failureReason);
                if (_closing) throw new IOException("Output host closed during startup");
                if (alreadyArmed == null ? Ready : CanArm) return;
                if (alreadyArmed != null && !_ready) throw new IOException(Availability.Reason);
                remaining = budget - Stopwatch.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero) throw new TimeoutException();
                signal = _startupReadinessChanged ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            try { await signal.Task.WaitAsync(remaining, token).ConfigureAwait(false); }
            catch (TimeoutException) { /* Recheck the authoritative state at the deadline. */ }
            finally
            {
                lock (_gate)
                    if (ReferenceEquals(_startupReadinessChanged, signal)) _startupReadinessChanged = null;
            }
        }
    }

    private void SignalStartupReadinessLocked()
    {
        _startupReadinessChanged?.TrySetResult();
        _startupReadinessChanged = null;
    }
    public void Disarm()
    {
        lock (_gate)
        {
            if (_closing) return;
            DisarmLocked();
        }
        Wake();
    }
    private void DisarmLocked(bool expired = false)
    {
        if (_epoch == uint.MaxValue) { _fault = true; return; }
        Volatile.Write(ref _pendingExpiryUs, expired ? _deadlineUs : 0);
        _epoch++; _report = default; _deadlineUs = 0; _netSequence = _applied = 0; _mapping.Clear(); _mappedSequences.Clear();
        _gameButtonCommand = GameButtonCommand.None;
        _digital.Clear();
    }
    public void Publish(PadReport report, long absoluteDeadlineUs, ulong networkSequence)
        => Publish(report, absoluteDeadlineUs, networkSequence, 0);
    public void Publish(PadReport report, long absoluteDeadlineUs, ulong networkSequence, ulong diagnosticSession)
        => Publish(report, absoluteDeadlineUs, networkSequence, diagnosticSession, 0);
    public void Publish(PadReport report, long absoluteDeadlineUs, ulong networkSequence, ulong diagnosticSession, long acceptedUs)
    {
        lock (_gate)
        {
            if (!_ready || _fault || absoluteDeadlineUs <= MonoClock.Us || _status.Epoch!=_epoch || _status.State is not (LeaseState.Idle or LeaseState.Armed)) return;
            _rateHint = 0; _report = report; _deadlineUs = absoluteDeadlineUs; _netSequence = networkSequence; _sourceSession = diagnosticSession; _diagnosticAcceptedUs = acceptedUs;
        }
        Wake(networkSequence);
    }
    public bool SupportsDigital => true;
    public void PublishDigital(DigitalFrame update, PadReport report, long deadline, ulong sequence, ulong session, long admitted)
        => PublishAtRate(0, update, report, deadline, sequence, session, admitted);
    public void PublishAtRate(byte rate, DigitalFrame? update, PadReport report, long deadline, ulong sequence, ulong session, long admitted)
    {
        lock (_gate)
        {
            if (!_ready || _fault || _closing || _status.Epoch != _epoch ||
                _status.State is not (LeaseState.Idle or LeaseState.Armed)) return;
            if (sequence != 0 && deadline > MonoClock.Us)
            {
                _rateHint = rate; _report = report; _deadlineUs = deadline; _netSequence = sequence;
                _sourceSession = session; _diagnosticAcceptedUs = admitted;
            }
            else if (sequence != 0)
            {
                if (update == null) return;
                _digital.CancelAll();
                Wake();
                return;
            }
            if (update != null)
            {
                if ((update.Cancel & XboxButtons.Start) != 0) _gameButtonCommand = GameButtonCommand.None;
                _digital.Merge(update);
            }
        }
        Wake(sequence);
    }
    public void PulseGameButton(long untilUs)
    {
        lock (_gate)
        {
            if (!_ready || _fault || _closing || untilUs <= MonoClock.Us || _status.Epoch != _epoch ||
                _status.State is not (LeaseState.Idle or LeaseState.Armed)) return;
            _gameButtonUntilUs = untilUs;
            _gameButtonCommand = GameButtonCommand.Pulse;
        }
        Wake();
    }
    public void CancelGameButton()
    {
        lock (_gate)
        {
            if (!_ready || _fault || _closing) return;
            _gameButtonCommand = GameButtonCommand.Cancel;
        }
        Wake();
    }
    private void Wake(ulong network = 0)
    {
#if DB11
        var window = RemoteReceiver.Latency.Experiment?.Window;
        long request = window?.SamplingIpc == true ? MonoClock.Us : 0;
#endif
        // The mailbox is the state under _gate, not a queue of old reports. Coalesce wakeups.
#if DB11_IMMEDIATE
        if (_eventWake is { } signal)
        {
            try { signal.Set(); }
            catch (ObjectDisposedException) { return; }
            window?.Ipc("set", request, network);
            return;
        }
#endif
        if (_changed.CurrentCount != 0)
        {
#if DB11
            window?.Ipc("pending", request, network);
#endif
            return;
        }
        try
        {
            _changed.Release();
#if DB11
            window?.Ipc("release", request, network);
#endif
        }
        catch (SemaphoreFullException)
        {
#if DB11
            window?.Ipc("raced", request, network);
#endif
        }
        catch (ObjectDisposedException) { /* A caller can be returning as the retired worker exits. */ }
    }
    private bool NeutralAcknowledgedLocked => _deadlineUs == 0 && _ready && !_fault &&
        _status.Epoch == _epoch && _status.State == LeaseState.Idle && _status.Report.IsNeutral;
    private static bool PrepareIpcWriter()
    {
        // Drive the concrete history through first insertion and eviction without
        // touching an active controller, epoch, sequence, or deadline.
        var mapping = new Dictionary<ulong, ulong>(SequenceHistoryCapacity);
        var sequences = new Queue<ulong>(SequenceHistoryCapacity);
        for (ulong frame = 1; frame <= SequenceHistoryCapacity; frame++)
        {
            sequences.Enqueue(frame);
            mapping.Add(frame, frame);
        }
        mapping.Remove(sequences.Dequeue());
        sequences.Enqueue(SequenceHistoryCapacity + 1);
        mapping.Add(SequenceHistoryCapacity + 1, SequenceHistoryCapacity + 1);
        PrepareDeadlineConversion(MonoClock.Ticks);
        // The first Truck generation can arrive well into driving. Prepare the
        // extended commit path before it can compile under the writer gate.
        try
        {
            RuntimeHelpers.PrepareMethod(typeof(PendingDigital).GetMethod(nameof(PendingDigital.Fits))!.MethodHandle);
            RuntimeHelpers.PrepareMethod(typeof(PendingDigital).GetMethod(nameof(PendingDigital.Encode))!.MethodHandle);
            RuntimeHelpers.PrepareMethod(typeof(DigitalFrame).GetMethod(nameof(DigitalFrame.Encode))!.MethodHandle);
        }
        catch (NotSupportedException) { /* Use ordinary first-call compilation. */ }
        return true;
    }

    // The writer calls this Transport method out of line. Exercise its entry
    // point even if the JIT could inline a direct call in the warmup helper.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PrepareDeadlineConversion(Func<long, long> convert) =>
        _ = convert(InputTiming.SourceHoldUs);

    private async Task Pump(bool dedicated)
    {
        if (dedicated) RemoteReceiver.Latency.RecordWorker("ipc-writer");
        try
        {
            // This writer must progress before the installed Host can acknowledge
            // the new neutral epoch. Warm up here, outside the UI and owner gates.
            if (dedicated && !_stop.IsCancellationRequested)
            {
                _ = IpcWriterPrepared.Value;
            }
            byte[] bytes = new byte[InputFrame.Size];
            byte[] extended = new byte[DigitalFrame.Size];
            using var native = dedicated && OperatingSystem.IsWindows()
                ? new NativePipeIo((PipeStream)_pipe!, _stop.Token) : null;
            ulong sentNetwork = 0; uint sentEpoch = 0; long nextNeutralUs = 0;
#if DB11
            var worker = new InterruptionWindow.Worker();
            var timing = dedicated ? RemoteReceiver.Latency.Experiment?.Window : null;
#endif
            bool splitDigital = false;
            while (!_stop.IsCancellationRequested)
            {
#if DB11
                if (dedicated) worker.Sample(RemoteReceiver.Latency.Experiment?.Window,"ipc-writer");
#endif
                bool neutralFrame = false;
                bool expectDigital;
                InputFrame? frame = null; long waitUntil;
                ulong traceSession = 0, traceNetwork = 0;
                long traceAcceptedUs = 0;
#if DB11
                long checking = timing?.SamplingIpc == true ? MonoClock.Us : 0;
#endif
                lock (_gate)
                {
                    if (_fault || _closing) return;
                    long now = Stopwatch.GetTimestamp();
                    long nowUs = MonoClock.Us;
                    if (_deadlineUs != 0 && nowUs >= _deadlineUs)
                        DisarmLocked(expired: true);
                    bool armed = _ready && !_fault && _deadlineUs != 0;
                    // Only a completed neutral report for this Host's current epoch can stop retries.
                    bool neutralAcknowledged = NeutralAcknowledgedLocked;
                    // A split reserves just one turn, behind all epoch barriers. Leave
                    // the latest movement in its mailbox with its original admission time.
                    if (sentEpoch == _epoch && splitDigital && _digital.Pending)
                        frame = new(++_sequence, now, now + Stopwatch.Frequency / 10, _epoch, false, default);
                    else if (sentEpoch != _epoch || (armed ? sentNetwork != _netSequence : !neutralAcknowledged && nowUs >= nextNeutralUs))
                    {
                        long deadline = armed ? Math.Min(MonoClock.Ticks(_deadlineUs), now + InputTiming.SourceHoldTicks(Stopwatch.Frequency)) : now + Stopwatch.Frequency / 10;
                        neutralFrame = !armed;
                        frame = new(++_sequence, now, deadline, _epoch, armed, armed ? _report : default)
                            { RateHint = armed ? _rateHint : (byte)0 };
                        sentEpoch = _epoch; sentNetwork = _netSequence; nextNeutralUs = nowUs + 16_000;
                        if (armed)
                        {
                            if (_mappedSequences.Count == SequenceHistoryCapacity)
                                _mapping.Remove(_mappedSequences.Dequeue());
                            _mappedSequences.Enqueue(_sequence);
                            _mapping.Add(_sequence, _netSequence);
                            traceSession = _sourceSession;
                            traceNetwork = _netSequence;
                            traceAcceptedUs = _diagnosticAcceptedUs;
                        }
                    }
                    splitDigital = false;
                    expectDigital = _digital.Pending && !neutralFrame;
                    if (frame == null && expectDigital)
                        frame = new(++_sequence, now, now + Stopwatch.Frequency / 10, _epoch, false, default);
                    if (frame == null && _gameButtonCommand != GameButtonCommand.None)
                    {
                        var command = _gameButtonCommand;
                        _gameButtonCommand = GameButtonCommand.None;
                        long deadline = command == GameButtonCommand.Pulse
                            ? MonoClock.Ticks(_gameButtonUntilUs) : now + Stopwatch.Frequency / 25;
                        if (deadline > now) frame = new(++_sequence, now, deadline, _epoch, false, default, command);
                    }
                    // While armed, only NEW input can renew the source deadline. No timer resends.
                    waitUntil = neutralAcknowledged ? 0 : armed ? _deadlineUs : nextNeutralUs;
                }
#if DB11
                if (checking != 0 && frame is { } chosen)
                    timing!.Ipc("select", checking, traceNetwork, unchecked((long)chosen.Sequence));
#endif
                if (frame is { } value)
                {
                    bool traceFrame = traceSession != 0 && _pipeName != null && RemoteReceiver.Latency.HasRoom;
                    // Pump is the sole writer and awaits each write before reusing the frame.
                    // Extended encoding writes its own header. Avoid preparing a discarded
                    // plain frame when digital work is already pending at selection.
                    if (!expectDigital) value.Encode(bytes);
                    FlightRecording.Record(FlightKind.HOST_BRIDGE, FlightRecorder.NowUs, traceSession,
                        value.Epoch, traceNetwork, a: (long)value.Sequence, b: _processId ?? 0,
                        flags: value.Armed ? 1 : 0);
                    BeforeIpcWriteForTest?.Invoke(value);
                    byte[] message = bytes;
                    // A preempted pump may resume with a revoked or expired private copy.
                    lock (_gate)
                    {
                        long commit = Stopwatch.GetTimestamp();
                        if (_stop.IsCancellationRequested || _fault || value.Epoch != _epoch ||
                            value.DeadlineTicks <= commit) continue;
                        if (value.GameButtonCommand == GameButtonCommand.Pulse &&
                            (_gameButtonCommand == GameButtonCommand.Cancel || _digital.CancelsMenu)) continue;
                        // Consume only at commit, so cancellations during preparation win.
                        if (_digital.Pending && !neutralFrame && value.GameButtonCommand == GameButtonCommand.None)
                        {
                            // Never re-date movement. Flush it unchanged, then serve the
                            // still mutable digital mailbox before more movement can crowd it out.
                            if (!_digital.Fits(value.SentTicks))
                            {
                                if (value.Armed) splitDigital = true;
                                else
                                {
                                    // No movement or mapping in this envelope. Select current
                                    // levels/edges at commit, retaining every source deadline.
                                    value = new(value.Sequence, commit, commit + Stopwatch.Frequency / 10,
                                        value.Epoch, false, default);
                                }
                            }
                            if (!splitDigital)
                            {
                                _digital.Encode(extended, value);
                                message = extended;
                            }
                            else if (expectDigital) value.Encode(bytes);
                        }
                        else if (expectDigital) value.Encode(bytes); // Never send stale scratch bytes.
                    }
                    long writeUs = traceFrame ? MonoClock.Us : 0;
                    if (native != null && OperatingSystem.IsWindows()) native.Write(message);
                    else await _pipe!.WriteAsync(message, _stop.Token);
                    AfterIpcWriteForTest?.Invoke(value);
                    if (traceFrame)
                        RemoteReceiver.Latency.Add(new(LatencyTrace.Stage.Bridge, traceSession, traceNetwork,
                            _pipeName, unchecked((long)value.Sequence), writeUs, MonoClock.Us, traceAcceptedUs));
                    continue; // Re-check time after a possibly delayed pipe write, before waiting.
                }
                // Publish and Disarm signal this semaphore. Pipe readers and the completed-output
                // supervisor remain active while no input frames are needed.
                int waitMs = Timeout.Infinite;
                if (waitUntil != 0)
                {
                    long remaining = waitUntil - MonoClock.Us;
                    if (remaining <= 0) continue;
                    waitMs = (int)Math.Min(int.MaxValue, (remaining + 999) / 1000);
                }
                if (dedicated)
                {
#if DB11
                    long start = timing?.SamplingIpc == true ? MonoClock.Us : 0;
                    bool signaled =
#if DB11_IMMEDIATE
                        _eventWake is { } signal ? signal.Wait(waitMs) :
#endif
                        _changed.Wait(waitMs, _stop.Token);
                    timing?.Ipc(signaled ? "signaled" : "timeout", start, detail: waitMs);
#else
                    _changed.Wait(waitMs, _stop.Token);
#endif
                }
                else await _changed.WaitAsync(waitMs, _stop.Token);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        { await FailOutputPipe("Output connection ended"); }
    }
    private async Task ReadStatus()
    {
        byte[] bytes = new byte[HostStatus.Size];
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                await _pipe!.ReadExactlyAsync(bytes, _stop.Token);
                long received = Stopwatch.GetTimestamp();
                var status = HostStatus.Decode(bytes);
                ObserveStatus(status, received, pipe: true);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidDataException or ObjectDisposedException)
        { await FailOutputPipe("Output Host disconnected. Check host.log for startup or device errors."); }
    }

    private async Task FailOutputPipe(string reason)
    {
        if (_stop.IsCancellationRequested) return;
        bool starting;
        lock (_gate) starting = _status.CompletedTicks == 0;
        if (starting && _host is { } host)
        {
            // A startup failure can close the pipe shortly before the process posts its exit code.
            using var exit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            exit.CancelAfter(TimeSpan.FromMilliseconds(250));
            try { await host.WaitForExitAsync(exit.Token); }
            catch (OperationCanceledException) { }
            if (_stop.IsCancellationRequested) return;
            if (host.HasExited) reason = HostExitReason(host.ExitCode);
        }
        Fail(reason);
    }
    internal void ObserveStatus(HostStatus status, long received, bool pipe = false)
    {
        bool expired, lostNeutralAcknowledgment;
        lock (_gate)
        {
            if (_fault || _closing || status.CompletedTicks <= 0 || status.CompletedTicks > received) return;
            if (pipe)
            {
                _pipeStatusReceived = received;
                _pipeCompleted = Math.Max(_pipeCompleted, status.CompletedTicks);
            }
            // Delayed reverse frames can include a matching but already obsolete neutral.
            // Keep receipt diagnostics above, never promote that report to readiness.
            if (status.CompletedTicks <= _completed || received - status.CompletedTicks > ProgressLimit) return;
            bool neutralAcknowledged = NeutralAcknowledgedLocked;
            var previous = _status.Verification;
            var observation = status.Verification;
            bool changed = _completed == 0 || previous.Kind != observation.Kind ||
                previous.PlayerIndex != observation.PlayerIndex || previous.Error != observation.Error ||
                _status.ReadbackMatches != status.ReadbackMatches || _status.RealDriver != status.RealDriver;
            if (observation.SinceTicks > 0 && observation.SinceTicks <= status.CompletedTicks)
                _verificationSince = observation.SinceTicks;
            else if (changed) _verificationSince = status.CompletedTicks;
            var readback = ClassifyReadback(status, _verificationSince);
            if (changed || readback != _observedReadback)
            {
                if (_verificationChanges.Count == 32) _verificationChanges.Dequeue();
                _verificationChanges.Enqueue(status);
            }
            _observedReadback = readback;
            _completed = _progress = status.CompletedTicks; _status = status; _ready = true;
            _statusReceived = received;
            if (_mapping.TryGetValue(status.AppliedSequence, out var seq)) _applied = Math.Max(_applied, seq);
            expired = status.State == LeaseState.Expired && status.Epoch == _epoch;
            if (expired) DisarmLocked(expired: true);
            lostNeutralAcknowledgment = neutralAcknowledged && !NeutralAcknowledgedLocked;
            if (_startupReadinessChanged != null) SignalStartupReadinessLocked();
        }
        if (expired || lostNeutralAcknowledgment) Wake();
    }

    private static string HostExitReason(int code) => code switch
    {
        3 => "Could not verify neutral controller output. Check host.log.",
        4 => "ViGEmBus driver was not found. See docs/WIFI-GETTING-STARTED.md in the extracted DriveBench folder.",
        5 => "Installed ViGEmBus driver is incompatible. See docs/WIFI-GETTING-STARTED.md.",
        _ => "Output host exited. Check host.log."
    };

    private async Task Supervise()
    {
        long start = Stopwatch.GetTimestamp(), lastCheck = start;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(25));
            var host = _host;
            // Borrow the Process-owned handle until worker retirement. Process.HasExited on
            // Windows duplicates a handle to make a zero-time wait on every live check.
            var handle = OperatingSystem.IsWindows() ? host?.SafeHandle : null;
            while (await timer.WaitForNextTickAsync(_stop.Token))
            {
                long now = Stopwatch.GetTimestamp();
                if (host != null && HostHasExited(host, handle)) { Fail(HostExitReason(host.ExitCode)); return; }
                if (CheckWatchdog(now, start, lastCheck)) return;
                lastCheck = now;
            }
        }
        catch (OperationCanceledException) { }
    }
    private static bool HostHasExited(Process host, SafeProcessHandle? handle)
    {
        const uint signaled = 0, timeout = 258;
        if (handle != null)
        {
            uint result = WaitForSingleObject(handle, 0);
            if (result == signaled) return true;
            if (result == timeout) return false;
        }
        // Keep the ordinary Process check on other platforms or if the native wait failed.
        return host.HasExited;
    }

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    internal bool CheckWatchdog(long now, long start, long lastCheck)
    {
        // The mailbox is written only after Submit and Readback return on the device writer.
        // A stuck pipe status continuation cannot hide an actual completed report.
        var mailboxOutcome = HostStatusMailbox.ReadOutcome.Unavailable;
        long mailboxTicks = 0, mailboxReadAt = 0;
        void Sample(HostStatusMailbox mailbox)
        {
            bool stable = mailbox.TryRead(out var completed, out mailboxOutcome);
            if (stable)
            {
                mailboxReadAt = Stopwatch.GetTimestamp();
                if (completed.CompletedTicks <= mailboxReadAt)
                {
                    _sharedStatusObserved = true;
                    mailboxTicks = completed.CompletedTicks;
                    ObserveStatus(completed, mailboxReadAt);
                }
                else mailboxOutcome = HostStatusMailbox.ReadOutcome.Invalid;
            }
        }
        if (_statusMailbox != null) Sample(_statusMailbox);
        const string reason = "Output host stopped progressing; retiring its process";
        bool ready, hasOutputLease;
        HostStatus status;
        long progress, statusReceived, pipeStatusReceived, pipeCompleted;
        lock (_gate)
        {
            if (_fault || _closing) return false;
            if (_ready ? now - _progress <= ProgressLimit : now - start <= Stopwatch.Frequency * 10)
                return false;
            // A busy copy may have committed while we waited for the decision gate.
            // One final bounded sample, never extend the deadline for an unstable copy.
            if (_statusMailbox != null)
            {
                Sample(_statusMailbox);
                if (_ready && now - _progress <= ProgressLimit) return false;
            }
            (ready, hasOutputLease, status) = (_ready, _deadlineUs != 0, _status);
            (progress, statusReceived, pipeStatusReceived, pipeCompleted) =
                (_progress, _statusReceived, _pipeStatusReceived, _pipeCompleted);
            MarkFailedLocked(reason); // Fresh status cannot arrive between the decision and the fault.
        }

        // Only a bounded shared-memory read precedes the termination request. Retain its
        // value locally because the process may be gone when the watchdog report is formatted.
        HostWorkerCheckpoint.Snapshot phase = default;
        var checkpointResult = HostWorkerCheckpoint.ReadResult.Missing;
        long checkpointSample = 0;
        try
        {
            if (_workerCheckpoint != null) checkpointResult = _workerCheckpoint.Read(out phase);
            checkpointSample = Stopwatch.GetTimestamp();
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        finally { StopCommunication(kill: true); }

        try
        {
            string timing = ready
                ? $"host-completion-age-ms={HostProgressTrace.Ms(now - progress)} last-status-received-age-ms={HostProgressTrace.Ms(now - statusReceived)} " +
                  $"completion-age-at-receipt-ms={HostProgressTrace.Ms(statusReceived - progress)} supervisor-gap-ms={HostProgressTrace.Ms(now - lastCheck)}"
                : $"host-startup-age-ms={HostProgressTrace.Ms(now - start)} supervisor-gap-ms={HostProgressTrace.Ms(now - lastCheck)}";
            WatchdogTiming = timing + $" {Identity} pipe-status-received-age-ms={(pipeStatusReceived == 0 ? "missing" : HostProgressTrace.Ms(now - pipeStatusReceived))}" +
                $" pipe-completion-age-ms={(pipeCompleted == 0 ? "missing" : HostProgressTrace.Ms(now - pipeCompleted))}" +
                $" final-mailbox={mailboxOutcome} final-mailbox-completion-qpc={mailboxTicks}" +
                $" final-mailbox-sample-qpc={mailboxReadAt} accepted-completion-qpc={status.CompletedTicks}" +
                $" host-lease-present={hasOutputLease} last-completed-state={status.State}" +
                DescribeWorker(now, status.CompletedTicks, checkpointResult, phase, checkpointSample);
        }
        finally { NotifyFailure(reason, watchdog: true, status, now - progress, now - lastCheck); }
        return true;
    }

    private string DescribeWorker(long pollTicks, long observedCompletion, HostWorkerCheckpoint.ReadResult result,
        HostWorkerCheckpoint.Snapshot phase, long sampled)
    {
        if (_workerCheckpoint == null) return " worker-checkpoint=unavailable";
        if (result != HostWorkerCheckpoint.ReadResult.Stable) return $" worker-checkpoint={result}";
        if ((_processId is { } pid && phase.ProcessId != pid) || phase.Ticks > sampled)
            return " worker-checkpoint=Invalid";
        string freshness = phase.Ticks < observedCompletion ? "predates-completion" : "current";
        return $" worker-checkpoint={freshness} worker-format={HostWorkerCheckpoint.FormatVersion}" +
            $" worker-tid={phase.ThreadId} worker-phase={phase.Phase} worker-seq={phase.Sequence}" +
            $" worker-phase-age-ms={HostProgressTrace.Ms(sampled - phase.Ticks)} worker-phase-qpc={phase.Ticks}" +
            $" worker-published-completion-qpc={phase.LastPublishedTicks}" +
            $" worker-publish-return-qpc={phase.PublishReturnTicks} watchdog-poll-qpc={pollTicks}" +
            $" checkpoint-sample-qpc={sampled} qpc-frequency={Stopwatch.Frequency}";
    }
    private void MarkFailedLocked(string reason)
    {
        _fault = _failureClaimed = true; _failureReason = reason; _ready = false; _report = default;
        _failureAvailabilityReason = reason + " · Click Restart controller on PC";
        SignalStartupReadinessLocked();
    }
    private void Fail(string reason)
    {
        lock (_gate)
        {
            if (_fault || _closing) return;
            MarkFailedLocked(reason);
        }
        StopCommunication(kill: true);
        NotifyFailure(reason);
    }

    private void StopCommunication(bool kill)
    {
        // CancelAsync changes the token state immediately without calling registered callbacks
        // on this thread. A stuck callback cannot defer the process termination request.
        lock (_gate)
        {
            if (!_stop.IsCancellationRequested) _cancelCallbacks = _stop.CancelAsync();
        }
        if (kill)
        {
            try { if (_host is { HasExited: false }) _host.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            { /* Retirement has to confirm exit before replacement. It can retry a failed kill. */ }
        }
        try { _pipe?.Dispose(); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }

    private void NotifyFailure(string reason, bool watchdog = false, HostStatus status = default,
        long progressAge = 0, long supervisorGap = 0)
    {
        try
        {
            QueueFlightPreservation(watchdog ? "WATCHDOG" : "FAILURE", () =>
            {
                TestPreserveFailure?.Invoke();
                if (watchdog)
                {
                    FlightRecording.Record(FlightKind.HOST_WATCHDOG, FlightRecorder.NowUs, epoch: status.Epoch,
                        input: status.AppliedSequence, a: _processId ?? 0, b: LatencyTrace.ToUs(progressAge),
                        c: LatencyTrace.ToUs(supervisorGap), flags: _sharedStatusObserved ? 1 : 0,
                        reason: FlightReason.WATCHDOG, incident: true);
                    if (RemoteReceiver.Latency.Compact)
                        RemoteReceiver.Latency.Add(new(LatencyTrace.Stage.SafetyEvent, 0, status.AppliedSequence,
                            _pipeName, MonoClock.Us, _processId ?? 0, Flags: 6));
                }
                FlightRecording.Record(FlightKind.HOST_STATE, FlightRecorder.NowUs,
                    a: _processId ?? 0, reason: FlightReason.END, incident: !watchdog);
            });
        }
        finally
        {
            _failureFinished.TrySetResult();
            Interrupted?.Invoke(reason);
        }
    }

    private void QueueFlightPreservation(string reason, Action? record = null)
    {
        if (!FlightRecording.Enabled && record == null) return;
        _flightPreservation = Task.Run(() =>
        {
            try
            {
                record?.Invoke();
                PreserveFlight(reason);
            }
            catch (Exception ex) { Debug.WriteLine(ex); }
        });
    }

    public ValueTask DisposeAsync() => DisposeAsync(EnsureProcessStoppedAsync);

    internal async ValueTask DisposeAsync(Func<Process, Task> retireProcess)
    {
        await _retirement.WaitAsync();
        try
        {
            bool failed;
            lock (_gate)
            {
                if (_disposed) return;
                if (!_closing) DisarmLocked();
                _closing = true;
                _ready = false;
                SignalStartupReadinessLocked();
                failed = _failureClaimed;
            }
            StopCommunication(kill: false);
            if (_host is { } process) await retireProcess(process);
            if (!failed) QueueFlightPreservation("CLOSED");
            // A running diagnostic or cancellation callback can outlive retirement. Hold its
            // resources until the task ends, without delaying replacement of an exited process.
            Task workers = Task.WhenAll(_tasks.Append(_cancelCallbacks));
            try { await workers.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
            _ = DisposeWorkerResources(workers, failed);
            _disposed = true;
        }
        finally { _retirement.Release(); }
    }

    private async Task DisposeWorkerResources(Task workers, bool failed)
    {
        try { await workers; } catch { }
        if (failed) await _failureFinished.Task;
        await _flightPreservation;
        lock (_previewGate)
        {
            _previewRetired = true;
            _previewMailbox?.Dispose();
            _statusMailbox?.Dispose();
        }
        _workerCheckpoint?.Dispose();
        _progressTrace?.Dispose();
#if DB11_IMMEDIATE
        _eventWake?.Dispose();
#endif
        _changed.Dispose();
        _host?.Dispose();
        _stop.Dispose();
    }

    internal static async Task EnsureProcessStoppedAsync(Process process)
    {
        if (process.HasExited) return;
        using var graceful = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
        try { await process.WaitForExitAsync(graceful.Token); return; }
        catch (OperationCanceledException) when (graceful.IsCancellationRequested) { }
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) when (process.HasExited) { }
        using var forced = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try { await process.WaitForExitAsync(forced.Token); }
        catch (OperationCanceledException ex) when (forced.IsCancellationRequested)
        { throw new IOException("Previous output host has not exited. Controller replacement blocked.", ex); }
    }
}
