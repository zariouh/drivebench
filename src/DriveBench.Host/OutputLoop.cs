using System.Diagnostics;
using DriveBench.Core;

namespace DriveBench.Host;

/// <summary>One device writer, a latest-movement mailbox, and a pending neutral barrier.</summary>
internal sealed class OutputLoop : IDisposable
{
    private static readonly long MovementInterval = Stopwatch.Frequency * 8 / 1000;
    private static readonly long ProbeInterval = Stopwatch.Frequency * 40 / 1000;
    private readonly object _gate = new();
    private readonly InputLease _lease = new(Stopwatch.Frequency);
    private readonly AutoResetEvent _changed = new(false);
    private readonly MovementWakeTimer? _movementTimer;
    private Submission? _neutral;
    private readonly GameButtonPulse _gameButton = new(Stopwatch.Frequency);
    private ulong _lastGameButtonCommand, _gameButtonRevision, _authority;
    private bool _submittedGameButton;
    private bool _selectedNeutral = true;
    private HostStatus _status;

    private readonly record struct Submission(PadReport Report, ulong Sequence, uint Epoch, LeaseState State, long DeadlineTicks = 0, long GameButtonDeadline = 0);

    public OutputLoop(bool preciseMovementWait = false)
    {
        if (preciseMovementWait) _movementTimer = MovementWakeTimer.TryCreate();
    }

#if DRIVEBENCH_OUTPUT_TEST
    internal enum Boundary { BeforeSelection, WaitPrepared, WaitEntering, SubmitPrepared }
    internal Action<Boundary, long>? TestBoundary { get; set; }
    internal Func<long>? TestClock { get; set; }
#endif
    private long Timestamp()
    {
#if DRIVEBENCH_OUTPUT_TEST
        if (TestClock != null) return TestClock();
#endif
        return Stopwatch.GetTimestamp();
    }

    public bool PreciseMovementWait => _movementTimer != null;

    public HostStatus Status { get { lock (_gate) return _status; } }

    public bool Accept(InputFrame frame)
    {
        lock (_gate)
        {
            if (frame.GameButtonCommand != GameButtonCommand.None) return AcceptGameButton(frame);
            var previousState = _lease.State;
            uint previousEpoch = _lease.Epoch;
            bool accepted = _lease.Accept(frame, Timestamp());
            bool transition = previousState != _lease.State || previousEpoch != _lease.Epoch;
            if (transition && _lease.State is LeaseState.Idle or LeaseState.Expired)
            {
                _gameButton.Clear();
                RequireNeutral(new(default, 0, _lease.Epoch, _lease.State));
            }
            else if (accepted && frame.Armed && frame.Report.IsNeutral && !_selectedNeutral && _neutral == null)
                RequireNeutral(new(default, frame.Sequence, _lease.Epoch, LeaseState.Armed));

            // One pending signal covers every overwritten movement.
            if (transition || (accepted && frame.Armed)) _changed.Set();
            return accepted;
        }
    }

    private void RequireNeutral(Submission barrier)
    {
        _authority++;
        _neutral = barrier;
    }

    private bool AcceptGameButton(InputFrame frame)
    {
        long now = Timestamp();
        if (frame.Sequence <= _lastGameButtonCommand || frame.Epoch != _lease.Epoch || frame.Epoch == 0 ||
            frame.SentTicks > now || frame.SentTicks < 0 || frame.DeadlineTicks <= now ||
            frame.DeadlineTicks - frame.SentTicks > Stopwatch.Frequency / 10) return false;
        _lastGameButtonCommand = frame.Sequence;
        if (frame.GameButtonCommand == GameButtonCommand.Cancel) _gameButton.Clear();
        else if (_lease.State is not (LeaseState.Idle or LeaseState.Armed) ||
            (_lease.State == LeaseState.Armed && now >= _lease.DeadlineTicks) ||
            _submittedGameButton || !_gameButton.Request(now, frame.DeadlineTicks)) return false;
        _gameButtonRevision++;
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
        int lastWake = -1;
        ulong lastTracedSequence = 0;
        ControllerVerification previousVerification = default;
        LeaseState? previousTracedState = null;
        bool previousTracedStart = false;
        while (!token.IsCancellationRequested)
        {
            if (progress != null)
            {
                long iteration = Stopwatch.GetTimestamp();
                progress.MarkIteration(iteration, lastIteration);
                progress.RecordOutput(FlightKind.HOST_ITERATION, iteration, a: lastIteration == 0 ? 0 : ToUs(iteration - lastIteration));
                lastIteration = iteration;
            }
            Submission? next;
            bool barrier;
            ulong authority, buttonRevision;
            long selectedAt, due, pacedDue = 0, movementEligibleAt = 0;
            HostProgressTrace.WaitReason waitReason;
            long gateEnter = !trace.Compact && trace.HasRoom ? Stopwatch.GetTimestamp() : 0;
#if DRIVEBENCH_OUTPUT_TEST
            TestBoundary?.Invoke(Boundary.BeforeSelection, 0);
#endif
            checkpoint?.Mark(HostWorkerPhase.SelectionGateEnter);
            lock (_gate)
            {
                checkpoint?.Mark(HostWorkerPhase.SelectionGateAcquired);
                _changed.WaitOne(0);
                long now = Timestamp();
                selectedAt = now;
                progress?.Mark(HostProgressTrace.Point.IterationGateAcquired, now);
                bool wasArmed = _lease.State == LeaseState.Armed;
                PadReport report = _lease.Sample(now);
                var state = _lease.State;
                if (state == LeaseState.Disconnected) return;
                bool armed = state == LeaseState.Armed;
                ulong sequence = armed ? _lease.CurrentSequence : 0;
                if (wasArmed && !armed)
                {
                    _gameButton.Clear();
                    RequireNeutral(new(default, 0, _lease.Epoch, state));
                }
                long gameButtonDeadline = _gameButton.Deadline(_submittedGameButton);
                bool buttonPressed = now < gameButtonDeadline;
                if (!buttonPressed) _gameButton.Clear();

                bool fresh = armed && sequence != _lease.LastAppliedSequence;
                next = _neutral;
                barrier = next.HasValue;
                bool neutralBarrier = next is { State: not LeaseState.Armed };
                authority = _authority;
                buttonRevision = _gameButtonRevision;
                if (next == null && (buttonPressed != _submittedGameButton || now >= movementAt && (fresh || now >= probeAt)))
                {
                    next = new(report, sequence, _lease.Epoch, state, _lease.DeadlineTicks);
                    movementEligibleAt = movementAt;
                }

                if (next is { } selected)
                {
                    _selectedNeutral = selected.Report.IsNeutral;
                    if (buttonPressed && !neutralBarrier) next = selected with { Report = selected.Report with { Start = true }, GameButtonDeadline = gameButtonDeadline };
                }
                due = fresh ? Math.Min(movementAt, probeAt) : probeAt;
                if (buttonPressed) due = Math.Min(due, gameButtonDeadline);
                waitReason = fresh ? HostProgressTrace.WaitReason.MovementSpacing :
                    armed ? HostProgressTrace.WaitReason.ArmedProbe : HostProgressTrace.WaitReason.IdleProbe;
                if (armed && _lease.DeadlineTicks <= due)
                {
                    due = _lease.DeadlineTicks;
                    waitReason = HostProgressTrace.WaitReason.SourceDeadline;
                }
                if (next == null && fresh && now < movementAt) pacedDue = due;
            }

            if (next is not { } output)
            {
                bool precise = false;
                long waitStarted = Timestamp();
                int waitMs = RemainingWaitMs(due, waitStarted);
                if (waitMs != 0 && progress != null)
                {
                    progress.MarkWaitStart(waitStarted, waitReason, waitMs, pacedDue != 0 && PreciseMovementWait);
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
                if (waitMs != 0 && pacedDue != 0 && _movementTimer != null)
                {
                    precise = _movementTimer.Arm(pacedDue, waitStarted);
                    waitStarted = Timestamp();
                    waitMs = RemainingWaitMs(due, waitStarted);
                }
                if (waitMs == 0)
                {
                    checkpoint?.Mark(HostWorkerPhase.WaitSkipped);
                    continue;
                }
#if DRIVEBENCH_OUTPUT_TEST
                TestBoundary?.Invoke(Boundary.WaitEntering, due);
#endif
                int wake = WaitHandle.WaitAny(precise ? preciseSignals! : signals, waitMs);
                if (!trace.Compact && trace.HasRoom)
                {
                    lastWaitReturn = Stopwatch.GetTimestamp();
                    lastWaitStart = waitStarted;
                    lastWaitDue = due;
                    lastWake = wake;
                }
                checkpoint?.Mark(HostWorkerPhase.WaitReturn);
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
                continue;
            }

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
            lock (_gate)
            {
                if (token.IsCancellationRequested || authority != _authority) continue;
                started = Timestamp();
                if (!barrier && output.State == LeaseState.Armed && started >= output.DeadlineTicks)
                {
                    checkpoint?.Mark(HostWorkerPhase.OutputSkippedExpired);
                    continue;
                }
                if (output.Report.Start && (buttonRevision != _gameButtonRevision || started >= output.GameButtonDeadline))
                    output = output with { Report = output.Report with { Start = false } };
                if (barrier) _neutral = null;
            }
            submit(output.Report);
            checkpoint?.Mark(HostWorkerPhase.BackendSubmitReturn);
            if (progress != null)
            {
                long returned = Stopwatch.GetTimestamp();
                progress.Mark(HostProgressTrace.Point.SubmitStarted, started);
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
            // Keep movement bursts at the previous nominal maximum. Safety neutral bypasses this.
            movementAt = started + MovementInterval;
            probeAt = completed + ProbeInterval;
            HostStatus status;
            checkpoint?.Mark(HostWorkerPhase.StatusGateEnter);
            lock (_gate)
            {
                checkpoint?.Mark(HostWorkerPhase.StatusGateAcquired);
                _submittedGameButton = output.Report.Start;
                _lease.Submitted(output.Sequence);
                _status = status = new(completed, _lease.LastAppliedSequence, output.Epoch, output.Report,
                    output.State, real, matched) { Verification = previousVerification };
            }
            if (completedStatus != null)
            {
                checkpoint?.Mark(HostWorkerPhase.CompletionPublishEnter);
                completedStatus.Publish(status);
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
                trace.Add(new(LatencyTrace.Stage.HostCompleted, 0, output.Sequence, pipeName,
                    ToUs(started), submittedUs, completedUs, ToUs(selectedAt), freshRead,
                    Flags: (int)output.State | ((int)verification.Kind << 8)));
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
