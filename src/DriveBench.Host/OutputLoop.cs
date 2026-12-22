using System.Diagnostics;
using System.Runtime.CompilerServices;
using DriveBench.Core;

namespace DriveBench.Host;

/// <summary>One device writer, a latest-movement mailbox, and a pending neutral barrier.</summary>
internal sealed class OutputLoop : IDisposable
{
#if DB11_IMMEDIATE
    private static long MovementInterval(byte hint) => 0;
#else
    // Reserve 20% of the 2 ms period at 500 Hz and about 1 ms at 240 Hz.
    private static long MovementInterval(byte hint) => hint switch
    {
        InputFrame.Rate500 => Stopwatch.Frequency * 16 / 10_000,
        240 => Stopwatch.Frequency * 32 / 10_000,
        // Decode-only compatibility for older Android clients.
        200 => Stopwatch.Frequency * 4 / 1000,
        165 => Stopwatch.Frequency * 5 / 1000,
        _ => Stopwatch.Frequency * 6 / 1000
    };
#endif
    private byte _movementRate;
    private static readonly long ProbeInterval = Stopwatch.Frequency * 40 / 1000;
    private static readonly long ExceptionalGap = Stopwatch.Frequency / 20;
    private readonly object _gate = new();
    private readonly InputLease _lease = new(Stopwatch.Frequency);
    private readonly AutoResetEvent _changed = new(false);
    private readonly MovementWakeTimer? _movementTimer;
    private readonly bool _preciseRequested;
    private readonly int? _timerCreationError;
    private int? _timerArmError;
    private readonly bool _captureGaps;
    private MovementAdmission _admission;
    private ulong _committedSequence;
    private readonly record struct MovementAdmission(ulong Sequence, long ReadAt, long AdmittedAt, long PendingSince);
    private Submission? _neutral;
    private readonly GameButtonPulse _gameButton = new(Stopwatch.Frequency);
    private ulong _lastGameButtonCommand, _authority;
    private bool _selectedNeutral = true;
    private HostStatus _status;

    private readonly record struct Submission(PadReport Report, ulong Sequence, uint Epoch, LeaseState State, long DeadlineTicks = 0, byte RateHint = 0);

    private enum ActionKind { Terminate, Wait, NeutralBarrier, ButtonTransition, FreshMovement, Probe }
    private readonly record struct Decision(ActionKind Kind, Submission Output = default, long Due = 0,
        HostProgressTrace.WaitReason WaitReason = default, bool FreshMovement = false);

    // Select under the state gate. A barrier remains pending until execution commits it.
    private Decision Select(long now, long movementAt, long probeAt)
    {
        bool wasArmed = _lease.State == LeaseState.Armed;
        PadReport report = _lease.Sample(now);
        var state = _lease.State;
        if (state == LeaseState.Disconnected) return new(ActionKind.Terminate);
        bool armed = state == LeaseState.Armed;
        ulong sequence = armed ? _lease.CurrentSequence : 0;
        if (wasArmed && !armed)
        {
            _gameButton.Clear();
            RequireNeutral(new(default, 0, _lease.Epoch, state));
        }

        ushort buttons = _gameButton.Current(now, out long buttonDeadline);
        bool fresh = armed && sequence != _lease.LastAppliedSequence;
        ActionKind kind;
        Submission output;
        if (_neutral is { } neutral)
        {
            kind = ActionKind.NeutralBarrier;
            output = neutral;
        }
        else if (buttons != _gameButton.Submitted || now >= movementAt && (fresh || now >= probeAt))
        {
            kind = buttons != _gameButton.Submitted ? ActionKind.ButtonTransition :
                fresh ? ActionKind.FreshMovement : ActionKind.Probe;
            output = new(report, sequence, _lease.Epoch, state, _lease.DeadlineTicks, armed ? _movementRate : (byte)0);
        }
        else
        {
            long due = fresh ? Math.Min(movementAt, probeAt) : probeAt;
            var reason = fresh ? HostProgressTrace.WaitReason.MovementSpacing :
                armed ? HostProgressTrace.WaitReason.ArmedProbe : HostProgressTrace.WaitReason.IdleProbe;
            if (buttonDeadline <= due)
            {
                due = buttonDeadline;
                reason = HostProgressTrace.WaitReason.ButtonDeadline;
            }
            if (armed && _lease.DeadlineTicks <= due)
            {
                due = _lease.DeadlineTicks;
                reason = HostProgressTrace.WaitReason.SourceDeadline;
            }
            return new(ActionKind.Wait, Due: due, WaitReason: reason);
        }
        _selectedNeutral = output.Report.IsNeutral;
        return new(kind, output, FreshMovement: fresh && kind != ActionKind.NeutralBarrier);
    }

    public OutputLoop(bool preciseMovementWait = true, bool captureGaps = false
#if DRIVEBENCH_OUTPUT_TEST
        , Func<(MovementWakeTimer? Timer, int? Error)>? createTimer = null
#endif
        )
    {
        _captureGaps = captureGaps;
        _preciseRequested = preciseMovementWait;
        if (preciseMovementWait)
        {
#if DRIVEBENCH_OUTPUT_TEST
            if (createTimer != null) (_movementTimer, _timerCreationError) = createTimer();
            else
#endif
                _movementTimer = MovementWakeTimer.TryCreate(out _timerCreationError);
        }
    }

#if DRIVEBENCH_OUTPUT_TEST
    internal enum Boundary { BeforeSelection, WaitPrepared, WaitEntering, WaitReturned, SubmitPrepared, BeforeStatusGate, AfterStatusGate, AfterCompactRecording, BeforeWaitReturnCheckpoint, AfterWaitReturnCheckpoint, ContinuingAfterWait }
    internal Action<Boundary, long>? TestBoundary { get; set; }
    internal Func<long>? TestClock { get; set; }
    internal int? TestTimerArmError { get; set; }
#endif
    private long Timestamp()
    {
#if DRIVEBENCH_OUTPUT_TEST
        if (TestClock != null) return TestClock();
#endif
        return Stopwatch.GetTimestamp();
    }

    public bool PreciseMovementWait => _movementTimer != null && _timerArmError == null;

    // Read before the worker starts or after it retires.
    public string MovementWaitProfile => _timerArmError is { } armError ? $"managed; precise arm failed (Win32 {armError})" :
        PreciseMovementWait ? "precise; high-resolution timer created" :
        _timerCreationError is { } createError ? $"managed; precise unavailable (Win32 {createError})" :
        _preciseRequested ? "managed; precise unavailable (unsupported platform)" : "managed; comparison";

    public HostStatus Status { get { lock (_gate) return _status; } }

    internal bool AcceptExtended(InputFrame frame, DigitalFrame digital, long readAt)
    {
        lock (_gate)
        {
            if (frame.Sequence <= _lastGameButtonCommand || frame.Epoch == 0 || frame.Epoch != _lease.Epoch ||
                frame.SentTicks < 0 || frame.SentTicks > Timestamp()) return false;
            _lastGameButtonCommand = frame.Sequence;
            // Digital-only updates never call InputLease.Accept or publish movement admission.
            bool signal = false;
            bool movement = frame.Armed && AcceptMovementLocked(frame, readAt, out signal);
            long now = Timestamp();
            bool valid = !frame.Armed || movement;
            bool armed = valid && _lease.State == LeaseState.Armed && now < _lease.DeadlineTicks;
            bool changed = _gameButton.Apply(digital, now, armed, !frame.Armed && _lease.State == LeaseState.Idle);
            // Wake the higher-priority worker only after both halves are visible.
            // A rejected movement can still have expired the previous lease.
            if (signal || changed) _changed.Set();
            return frame.Armed ? movement : changed;
        }
    }

    public bool Accept(InputFrame frame, long readAt = 0)
    {
        lock (_gate)
        {
            if (frame.GameButtonCommand != GameButtonCommand.None) return AcceptGameButton(frame);
            bool accepted = AcceptMovementLocked(frame, readAt, out bool signal);
            if (signal) _changed.Set();
            return accepted;
        }
    }

    private bool AcceptMovementLocked(InputFrame frame, long readAt, out bool signal)
    {
        var previousState = _lease.State;
        uint previousEpoch = _lease.Epoch;
        long now = Timestamp();
        long previousDeadline = _lease.DeadlineTicks;
        bool accepted = _lease.Accept(frame, now);
        if (accepted) _movementRate = frame.RateHint;
        bool transition = previousState != _lease.State || previousEpoch != _lease.Epoch;
        if (transition && _lease.State is LeaseState.Idle or LeaseState.Expired)
        {
            _gameButton.Clear();
            RequireNeutral(new(default, 0, _lease.Epoch, _lease.State));
        }
        else if (accepted && frame.Armed && frame.Report.IsNeutral && !_selectedNeutral && _neutral == null)
            RequireNeutral(new(default, frame.Sequence, _lease.Epoch, LeaseState.Armed, RateHint: frame.RateHint));

        if (_captureGaps && accepted && frame.Armed)
        {
            long admitted = Timestamp();
            long since = _admission.Sequence != 0 && _admission.Sequence != _committedSequence &&
                admitted < previousDeadline ? _admission.PendingSince : admitted;
            _admission = new(frame.Sequence, readAt, admitted, since);
        }
        signal = transition || (accepted && frame.Armed);
        return accepted;
    }

    private void RequireNeutral(Submission barrier)
    {
        _authority++;
        _neutral = barrier;
        _admission = default;
    }

    private bool AcceptGameButton(InputFrame frame)
    {
        long now = Timestamp();
        if (frame.Sequence <= _lastGameButtonCommand || frame.Epoch != _lease.Epoch || frame.Epoch == 0 ||
            frame.SentTicks > now || frame.SentTicks < 0 || frame.DeadlineTicks <= now ||
            frame.DeadlineTicks - frame.SentTicks > Stopwatch.Frequency / 10) return false;
        _lastGameButtonCommand = frame.Sequence;
        if (frame.GameButtonCommand == GameButtonCommand.Cancel) _gameButton.Clear(XboxButtons.Start);
        else if (_lease.State is not (LeaseState.Idle or LeaseState.Armed) ||
            (_lease.State == LeaseState.Armed && now >= _lease.DeadlineTicks) ||
            (_gameButton.Submitted & XboxButtons.Start) != 0 || !_gameButton.Request(now, frame.DeadlineTicks)) return false;
        _changed.Set();
        return true;
    }

    public void Disconnect()
    {
        lock (_gate)
        {
            _lease.Disconnect();
            _authority++;
            _changed.Set();
        }
    }

    public Task RunAsync(Action<PadReport> submit, Func<PadReport, bool> readback,
        bool real, LatencyTrace trace, string pipeName, CancellationToken token, HostProgressTrace? progress = null,
        HostStatusMailbox? completedStatus = null, HostWorkerCheckpoint? checkpoint = null,
        Action<string>? logWorkerStartup = null, Func<PadReport, ControllerVerification>? observe = null)
        // The idle probe and source deadline must not depend on ThreadPool timer work.
        => Task.Factory.StartNew(() =>
        {
            if (OperatingSystem.IsWindows()) OutputWorkerPriority.Apply(logWorkerStartup);
            checkpoint?.Start();
            try { Run(submit, readback, real, trace, pipeName, token, progress, completedStatus, checkpoint, observe); }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                checkpoint?.Mark(HostWorkerPhase.WorkerStopped);
                throw;
            }
            catch
            {
                checkpoint?.Mark(HostWorkerPhase.WorkerFaulted);
                throw;
            }
            checkpoint?.Mark(HostWorkerPhase.WorkerStopped);
        },
            token, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);

#if !DRIVEBENCH_HOST_LOOP_STANDARD
    internal const string RuntimeProfile = "optimized-loop";
#else
    internal const string RuntimeProfile = "standard-loop";
#endif

#if !DRIVEBENCH_HOST_LOOP_STANDARD
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
#endif
    private void Run(Action<PadReport> submit, Func<PadReport, bool> readback,
        bool real, LatencyTrace trace, string pipeName, CancellationToken token, HostProgressTrace? progress,
        HostStatusMailbox? completedStatus, HostWorkerCheckpoint? checkpoint, Func<PadReport, ControllerVerification>? observe)
    {
        WaitHandle[] signals = [token.WaitHandle, _changed];
        WaitHandle[]? preciseSignals = _movementTimer is { } movementTimer
            ? [token.WaitHandle, _changed, movementTimer.Handle] : null;
        progress?.MarkOutputThread();
        progress?.RecordOutput(FlightKind.HOST_STATE, Stopwatch.GetTimestamp(), flags: PreciseMovementWait ? 1 : 0);
        long movementAt = 0, probeAt = 0, timerWakeSignals = 0, lastIteration = 0;
        long lastWaitStart = 0, lastWaitDue = 0, lastWaitReturn = 0;
        long checkpointEnter = 0, checkpointReturn = 0, loopContinue = 0, nextAfterWait = 0;
        long iterationNumber = 0, waitIteration = 0;
        if (_captureGaps) trace.HostWorkerStarted(Timestamp());
        int lastWake = -1;
        HostProgressTrace.WaitReason lastWaitReason = default;
        ulong previousOutputSequence = 0;
        ulong lastTracedSequence = 0;
        ControllerVerification previousVerification = default;
        LeaseState? previousTracedState = null;
        bool previousTracedStart = false;
        long firstIteration = 0;
        long prevStatusAttempt = 0, prevStatusAcquired = 0, prevStatusReleased = 0;
        long prevPublished = 0, prevRecorded = 0;
        while (!token.IsCancellationRequested)
        {
            long iterationEntry = _captureGaps ? Timestamp() : 0;
            if (_captureGaps)
            {
                iterationNumber++;
                if (waitIteration != 0 && nextAfterWait == 0) nextAfterWait = iterationEntry;
            }
            if (firstIteration == 0) firstIteration = iterationEntry;
            if (progress != null)
            {
                long iteration = Stopwatch.GetTimestamp();
                progress.MarkIteration(iteration, lastIteration);
                progress.RecordOutput(FlightKind.HOST_ITERATION, iteration, a: lastIteration == 0 ? 0 : ToUs(iteration - lastIteration));
                lastIteration = iteration;
            }
            Decision decision;
            ulong authority;
            long selectedAt;
            MovementAdmission admission;
            long gateEnter = !trace.Compact && trace.HasRoom ? Stopwatch.GetTimestamp() : 0;
#if DRIVEBENCH_OUTPUT_TEST
            TestBoundary?.Invoke(Boundary.BeforeSelection, 0);
#endif
            checkpoint?.Mark(HostWorkerPhase.SelectionGateEnter);
            long selectionAttempt = _captureGaps ? Timestamp() : 0;
            long selectionAcquired;
            lock (_gate)
            {
                selectionAcquired = _captureGaps ? Timestamp() : 0;
                checkpoint?.Mark(HostWorkerPhase.SelectionGateAcquired);
                // WaitAny consumes the notification when parking. If a notification is
                // already redundant it costs one extra iteration, without a gate-held poll.
                selectedAt = Timestamp();
                decision = Select(selectedAt, movementAt, probeAt);
                if (_captureGaps) selectedAt = Timestamp();
                authority = _authority;
                admission = _admission;
            }
            progress?.Mark(HostProgressTrace.Point.IterationGateAcquired, selectedAt);
            if (decision.Kind == ActionKind.Terminate) return;

            if (decision.Kind == ActionKind.Wait)
            {
                long due = decision.Due;
                var waitReason = decision.WaitReason;
                bool movementSpacing = waitReason == HostProgressTrace.WaitReason.MovementSpacing && due == movementAt;
                bool preciseDeadline = movementSpacing || waitReason is HostProgressTrace.WaitReason.SourceDeadline
                    or HostProgressTrace.WaitReason.ButtonDeadline;
                bool precise = false;
                long waitStarted = Timestamp();
                int waitMs = RemainingWaitMs(due, waitStarted);
                if (waitMs != 0 && progress != null)
                {
                    progress.MarkWaitStart(waitStarted, waitReason, waitMs, preciseDeadline && preciseSignals != null);
                    progress.RecordOutput(FlightKind.HOST_WAIT_START, waitStarted,
                        a: (long)waitReason, b: waitMs * 1000L, c: ToUs(due));
                }
                checkpoint?.Mark(HostWorkerPhase.WaitEnter);
#if DRIVEBENCH_OUTPUT_TEST
                TestBoundary?.Invoke(Boundary.WaitPrepared, due);
#endif
                // Convert the absolute deadline after the last checkpoint, including on the
                // managed path. A suspended worker must not sleep out its old relative timeout.
                waitStarted = Timestamp();
                waitMs = RemainingWaitMs(due, waitStarted);
                if (waitMs != 0 && preciseDeadline && preciseSignals != null)
                {
                    int error;
#if DRIVEBENCH_OUTPUT_TEST
                    if (TestTimerArmError is { } injectedError) error = injectedError;
                    else
#endif
                        precise = _movementTimer!.Arm(due, waitStarted, out error);
                    if (!precise)
                    {
                        // Keep this Host on the managed path. Its timer handle is released with the worker owner.
                        _timerArmError = error;
                        preciseSignals = null;
                    }
                    waitStarted = Timestamp();
                    waitMs = RemainingWaitMs(due, waitStarted);
                }
                if (waitMs == 0)
                {
                    checkpoint?.Mark(HostWorkerPhase.WaitSkipped);
                    if (_captureGaps)
                    {
                        lastWaitReason = waitReason;
                        lastWaitDue = due;
                        lastWaitStart = lastWaitReturn = 0;
                        lastWake = 4; // Deadline already elapsed before entering the wait.
                        checkpointEnter = checkpointReturn = loopContinue = nextAfterWait = waitIteration = 0;
                    }
                    continue;
                }
#if DRIVEBENCH_OUTPUT_TEST
                TestBoundary?.Invoke(Boundary.WaitEntering, due);
#endif
                int wake = WaitHandle.WaitAny(precise ? preciseSignals! : signals, waitMs);
#if DRIVEBENCH_OUTPUT_TEST
                TestBoundary?.Invoke(Boundary.WaitReturned, wake);
#endif
                if (_captureGaps || !trace.Compact && trace.HasRoom)
                {
                    lastWaitReason = waitReason;
                    lastWaitReturn = Timestamp();
                    lastWaitStart = waitStarted;
                    lastWaitDue = due;
                    lastWake = wake;
                }
                if (_captureGaps)
                {
                    waitIteration = iterationNumber;
                    nextAfterWait = 0;
                    if (movementSpacing)
                        trace.Add(new(LatencyTrace.Stage.HostMovementWait, 0, admission.Sequence, pipeName,
                            ToUs(waitStarted), ToUs(due), ToUs(lastWaitReturn),
                            Flags: (wake == WaitHandle.WaitTimeout ? 3 : wake) | (precise ? 4 : 0)));
                    checkpointEnter = checkpoint == null ? 0 : Timestamp();
                }
#if DRIVEBENCH_OUTPUT_TEST
                TestBoundary?.Invoke(Boundary.BeforeWaitReturnCheckpoint, 0);
#endif
                checkpoint?.Mark(HostWorkerPhase.WaitReturn);
                if (_captureGaps) checkpointReturn = checkpoint == null ? 0 : Timestamp();
#if DRIVEBENCH_OUTPUT_TEST
                TestBoundary?.Invoke(Boundary.AfterWaitReturnCheckpoint, 0);
#endif
                if (wake == 2) timerWakeSignals++;
                if (progress != null)
                {
                    long returned = Stopwatch.GetTimestamp();
                    progress.MarkWaitReturn(returned, wake switch
                    {
                        0 => HostProgressTrace.WakeReason.Cancelled,
                        1 => HostProgressTrace.WakeReason.InputChanged,
                        2 => HostProgressTrace.WakeReason.PreciseTimer,
                        _ => HostProgressTrace.WakeReason.Timeout
                    });
                    progress.RecordOutput(FlightKind.HOST_WAIT_RETURN, returned, a: wake,
                        b: ToUs(returned - waitStarted), c: Math.Max(0, ToUs(returned - due)));
                    progress.Mark(HostProgressTrace.Point.IterationCompleted, returned);
                }
                if (wake == 0) return;
                if (_captureGaps) loopContinue = Timestamp();
#if DRIVEBENCH_OUTPUT_TEST
                TestBoundary?.Invoke(Boundary.ContinuingAfterWait, 0);
#endif
                continue;
            }

            var output = decision.Output;
            bool barrier = decision.Kind == ActionKind.NeutralBarrier;
            token.ThrowIfCancellationRequested();
            bool capture = trace.HasRoom;
            bool traced = capture && !trace.Compact && output.Sequence != 0 && output.Sequence != lastTracedSequence;
            checkpoint?.Mark(HostWorkerPhase.BackendSubmitEnter);
#if DRIVEBENCH_OUTPUT_TEST
            TestBoundary?.Invoke(Boundary.SubmitPrepared, output.Report.Steering);
#endif
            // Commit the specific selection against safety changes, leaving ordinary mailbox
            // replacements for the next iteration so continuous input cannot starve the writer.
            long started;
            long commitAttempt = _captureGaps ? Timestamp() : 0;
            long commitAcquired;
            lock (_gate)
            {
                commitAcquired = _captureGaps ? Timestamp() : 0;
                if (token.IsCancellationRequested || authority != _authority) continue;
                started = Timestamp();
                if (!barrier && output.State == LeaseState.Armed && started >= output.DeadlineTicks)
                {
                    checkpoint?.Mark(HostWorkerPhase.OutputSkippedExpired);
                    continue;
                }
                // Recompose from current per-key authority, including independent cancellations.
                ushort mask = barrier && output.State != LeaseState.Armed
                    ? (ushort)0 : _gameButton.Current(started, out _);
                // Expiry or cancellation may have removed the sole reason to bypass
                // spacing. Leave pulse starts and applied movement untouched on retry.
                if (decision.Kind == ActionKind.ButtonTransition && mask == _gameButton.Submitted &&
                    (started < movementAt || !decision.FreshMovement && started < probeAt)) continue;
                _gameButton.CommitMask(started, mask);
                if (mask != 0) output = output with { Report = output.Report.WithButtons(mask) };
                if (barrier) _neutral = null;
                if (_captureGaps && output.Sequence != 0) _committedSequence = output.Sequence;
            }
            progress?.Mark(HostProgressTrace.Point.SubmitStarted, started);
            submit(output.Report);
            checkpoint?.Mark(HostWorkerPhase.BackendSubmitReturn);
            if (progress != null)
            {
                long returned = Stopwatch.GetTimestamp();
                progress.RecordOutput(FlightKind.HOST_SUBMIT_START, started, output.Epoch, output.Sequence,
                    a: ToUs(selectedAt), b: ToUs(output.DeadlineTicks), flags: (int)output.State);
                progress.Mark(HostProgressTrace.Point.SubmitReturned, returned);
                progress.RecordOutput(FlightKind.HOST_SUBMIT_END, returned, output.Epoch, output.Sequence,
                    a: ToUs(returned - started));
            }
            long submittedUs = capture ? LatencyTrace.NowUs : 0;
            long reading = 0;
            if (progress != null)
            {
                reading = Stopwatch.GetTimestamp();
                progress.Mark(HostProgressTrace.Point.ReadbackStarted, reading);
                progress.RecordOutput(FlightKind.HOST_READBACK_START, reading, output.Epoch, output.Sequence);
            }
            checkpoint?.Mark(HostWorkerPhase.ReadbackEnter);
            long verificationStart = observe == null ? 0 : Stopwatch.GetTimestamp();
            var verification = observe?.Invoke(output.Report) ?? default;
            bool matched = observe == null ? readback(output.Report) : verification.Kind == VerificationKind.Match;
            long completed = Timestamp();
            if (observe != null)
            {
                long since = verification.Kind == previousVerification.Kind &&
                    verification.PlayerIndex == previousVerification.PlayerIndex &&
                    verification.Error == previousVerification.Error && previousVerification.SinceTicks > 0
                    ? previousVerification.SinceTicks : completed;
                previousVerification = verification with { SinceTicks = since, DurationTicks = completed - verificationStart };
            }
            checkpoint?.Mark(HostWorkerPhase.ReadbackReturn);
            progress?.Mark(HostProgressTrace.Point.ReadbackCompleted, completed);
            progress?.RecordOutput(FlightKind.HOST_READBACK_END, completed, output.Epoch, output.Sequence,
                a: ToUs(completed - reading), flags: matched ? 1 : 0);
            long previousCompletion = probeAt == 0 ? 0 : probeAt - ProbeInterval;
            // Rate-limit ordinary movement from submission start. Safety barriers and button edges bypass the floor.
            long movementEligibleAt = barrier ? 0 : movementAt;
            // A button edge can carry fresh movement or repeat the applied sequence.
            // Only the repeat leaves the existing movement deadline untouched.
            if (decision.Kind != ActionKind.ButtonTransition || decision.FreshMovement)
                movementAt = started + MovementInterval(output.RateHint);
            probeAt = completed + ProbeInterval;
            HostStatus status;
            checkpoint?.Mark(HostWorkerPhase.StatusGateEnter);
            long statusAttempt = _captureGaps ? Timestamp() : 0;
#if DRIVEBENCH_OUTPUT_TEST
            TestBoundary?.Invoke(Boundary.BeforeStatusGate, (long)output.Sequence);
#endif
            long statusAcquired;
            lock (_gate)
            {
                statusAcquired = _captureGaps ? Timestamp() : 0;
                checkpoint?.Mark(HostWorkerPhase.StatusGateAcquired);
                _lease.Submitted(output.Sequence);
                _status = status = new(completed, _lease.LastAppliedSequence, output.Epoch, output.Report,
                    output.State, real, matched) { Verification = previousVerification };
            }
            long statusReleased = _captureGaps ? Timestamp() : 0;
#if DRIVEBENCH_OUTPUT_TEST
            TestBoundary?.Invoke(Boundary.AfterStatusGate, (long)output.Sequence);
#endif
            bool exceptional = _captureGaps && previousCompletion != 0 && completed - previousCompletion >= ExceptionalGap;
            long published = 0;
            if (completedStatus != null)
            {
                checkpoint?.Mark(HostWorkerPhase.CompletionPublishEnter);
                completedStatus.Publish(status);
                if (_captureGaps) published = Timestamp();
                checkpoint?.Mark(HostWorkerPhase.CompletionPublishReturn, completed);
            }
            else checkpoint?.Mark(HostWorkerPhase.PipeStatusPrepared);
            if (progress != null)
            {
                long committed = Stopwatch.GetTimestamp();
                if (completedStatus != null) progress.Mark(HostProgressTrace.Point.CompletedReportPublished, committed);
                progress.Mark(HostProgressTrace.Point.IterationCompleted, committed);
                progress.RecordOutput(FlightKind.HOST_COMPLETED, committed, output.Epoch, output.Sequence,
                    a: ToUs(completed), b: previousCompletion == 0 ? 0 : ToUs(completed - previousCompletion),
                    flags: (int)output.State);
            }
            if (trace.Compact)
            {
                long completedUs = ToUs(completed);
                long freshRead = previousCompletion != 0 && ToUs(completed - previousCompletion) >= 50_000
                    ? trace.LastHostRead(ToUs(previousCompletion), ToUs(selectedAt)) : 0;
                bool matching = output.Sequence != 0 && admission.Sequence == output.Sequence;
                // Include combined submissions once ordinary movement was eligible.
                // Early edges bypass spacing and have no ordinary eligibility interval.
                long eligibleAt = matching && decision.FreshMovement && selectedAt >= movementEligibleAt
                    ? Math.Max(admission.PendingSince, movementEligibleAt) : 0;
                if (exceptional)
                {
                    // The mailbox snapshot belongs to the selected frame only when the sequence
                    // matches. A neutral barrier or repeat does not prove fresh work was eligible.
                    long eligibleSince = eligibleAt == 0 ? 0 : Math.Max(previousCompletion, eligibleAt);
                    trace.Add(new(LatencyTrace.Stage.HostGapAdmission, output.Epoch, output.Sequence, pipeName,
                        ToUs(selectedAt), ToUs(previousCompletion), matching ? ToUs(admission.ReadAt) : 0,
                        matching ? ToUs(admission.AdmittedAt) : 0, eligibleSince == 0 ? 0 : ToUs(eligibleSince),
                        ToUs(movementEligibleAt), ToUs(output.DeadlineTicks), Flags: (int)decision.Kind));
                    trace.Add(new(LatencyTrace.Stage.HostGapWait, output.Epoch, output.Sequence, pipeName,
                        ToUs(selectedAt), ToUs(lastWaitDue), ToUs(lastWaitStart), ToUs(lastWaitReturn),
                        ToUs(completed), ToUs(published), unchecked((long)previousOutputSequence),
                        Flags: ((int)lastWaitReason << 4) | (lastWake == WaitHandle.WaitTimeout ? 4 : lastWake + 1)));
                    trace.Add(new(LatencyTrace.Stage.HostGapPreviousWork, output.Epoch, output.Sequence, pipeName,
                        ToUs(selectedAt), ToUs(previousCompletion), ToUs(prevStatusAttempt), ToUs(prevStatusAcquired),
                        ToUs(prevStatusReleased), ToUs(prevPublished), ToUs(prevRecorded)));
                    trace.Add(new(LatencyTrace.Stage.HostGapSelectionWork, output.Epoch, output.Sequence, pipeName,
                        ToUs(selectedAt), ToUs(firstIteration), ToUs(iterationEntry), ToUs(selectionAttempt),
                        ToUs(selectionAcquired), ToUs(commitAttempt), ToUs(commitAcquired)));
                }
                if (exceptional || (_captureGaps && lastWaitReturn != 0 &&
                    nextAfterWait - lastWaitReturn >= Stopwatch.Frequency / 200))
                {
                    trace.Add(new(LatencyTrace.Stage.HostGapPostWake, output.Epoch, output.Sequence, pipeName,
                        ToUs(selectedAt), ToUs(lastWaitReturn), ToUs(checkpointEnter), ToUs(checkpointReturn),
                        ToUs(loopContinue), ToUs(nextAfterWait), iterationNumber,
                        Flags: waitIteration == 0 ? 0 : (int)Math.Min(int.MaxValue, iterationNumber - waitIteration)));
                }
                previousOutputSequence = output.Sequence;
                lastWaitStart = lastWaitDue = lastWaitReturn = 0;
                lastWake = -1;
                lastWaitReason = default;
                checkpointEnter = checkpointReturn = loopContinue = nextAfterWait = waitIteration = 0;
#if DB11
                trace.Experiment?.Record(new(LatencyTrace.Stage.HostSubmit, output.Epoch, output.Sequence, pipeName,
                    ToUs(started), verificationStart == 0 ? 0 : ToUs(verificationStart),
                    output.Report.Steering, output.Report.Brake, output.Report.Throttle, output.Report.ButtonMask,
                    G: trace.Experiment.DriverEnterUs, Flags: (int)decision.Kind));
#endif
                trace.Add(new(LatencyTrace.Stage.HostCompleted, 0, output.Sequence, pipeName,
                    ToUs(started), submittedUs, completedUs, ToUs(selectedAt), freshRead, ToUs(eligibleAt),
#if DB11
                    G: trace.Experiment?.DriverReturnUs ?? 0,
#endif
                    Flags: (int)output.State | ((int)verification.Kind << 8)));
                if (_captureGaps)
                {
                    prevStatusAttempt = statusAttempt;
                    prevStatusAcquired = statusAcquired;
                    prevStatusReleased = statusReleased;
                    prevPublished = published;
                    prevRecorded = Timestamp();
                    firstIteration = 0;
                }
#if DRIVEBENCH_OUTPUT_TEST
                TestBoundary?.Invoke(Boundary.AfterCompactRecording, (long)output.Sequence);
#endif
                continue;
            }
            if (capture && previousCompletion > 0 && ToUs(completed - previousCompletion) >= 50_000)
                trace.Add(new(LatencyTrace.Stage.HostGap, 0, output.Sequence, pipeName,
                    ToUs(previousCompletion), ToUs(completed), ToUs(lastWaitStart), ToUs(lastWaitDue),
                    ToUs(lastWaitReturn), ToUs(gateEnter), ToUs(selectedAt), Flags: lastWake));
            lastWaitStart = lastWaitDue = lastWaitReturn = 0;
            lastWake = -1;
            if (traced)
            {
                lastTracedSequence = output.Sequence;
                trace.Add(new(LatencyTrace.Stage.HostSubmit, 0, output.Sequence, pipeName,
                    ToUs(started), submittedUs, ToUs(completed), ToUs(selectedAt),
                    ToUs(movementEligibleAt), ToUs(previousCompletion), timerWakeSignals,
                    Flags: (real ? 1 : 0) | (PreciseMovementWait ? 2 : 0)));
            }
            if (capture && !traced && ToUs(completed) - ToUs(started) >= 5_000)
                trace.Add(new(LatencyTrace.Stage.HostSlowReport, 0, output.Sequence, pipeName,
                    ToUs(started), submittedUs, ToUs(completed), Flags: (int)verification.Kind));
            if (capture && (previousTracedState != output.State || previousTracedStart != output.Report.Start))
            {
                previousTracedState = output.State;
                previousTracedStart = output.Report.Start;
                trace.Add(new(LatencyTrace.Stage.HostTransition, 0, output.Sequence, pipeName,
                    ToUs(started), ToUs(completed), output.Epoch, Flags: (int)output.State | (output.Report.Start ? 16 : 0)));
            }
        }
    }

    private static int RemainingWaitMs(long due, long now) => now >= due ? 0 :
        (int)Math.Clamp(Math.Ceiling((due - now) * (1000d / Stopwatch.Frequency)), 1, 40);

    private static long ToUs(long ticks) => (long)(ticks * (1_000_000d / Stopwatch.Frequency));

    public void Dispose()
    {
        lock (_gate)
        {
            _lease.Disconnect();
            _changed.Dispose();
        }
        _movementTimer?.Dispose();
    }
}
