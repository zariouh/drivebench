using System.Diagnostics;
using System.Runtime.CompilerServices;
using DriveBench.Core;

namespace DriveBench.Host;

/// <summary>One device writer, a latest-movement mailbox, and a pending neutral barrier.</summary>
internal sealed class OutputLoop : IDisposable
{
    private static readonly long ProbeInterval = Stopwatch.Frequency * 40 / 1000;
    private readonly object _gate = new();
    private readonly InputLease _lease = new(Stopwatch.Frequency);
    private readonly AutoResetEvent _changed = new(false);
    private readonly MovementWakeTimer? _movementTimer;
    private readonly bool _preciseRequested;
    private readonly int? _timerCreationError;
    private int? _timerArmError;
    private Submission? _neutral;
    private readonly GameButtonPulse _gameButton = new(Stopwatch.Frequency);
    private ulong _lastGameButtonCommand, _authority;
    private bool _selectedNeutral = true;
    private HostStatus _status;

    private readonly record struct Submission(PadReport Report, ulong Sequence, uint Epoch, LeaseState State, long DeadlineTicks = 0);

    private enum ActionKind { Terminate, Wait, NeutralBarrier, ButtonTransition, FreshMovement, Probe }
    private readonly record struct Decision(ActionKind Kind, Submission Output = default, long Due = 0,
        bool Precise = false, bool FreshMovement = false);

    // Select under the state gate. A barrier remains pending until execution commits it.
    private Decision Select(long now, long probeAt)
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
        else if (buttons != _gameButton.Submitted || fresh || now >= probeAt)
        {
            kind = buttons != _gameButton.Submitted ? ActionKind.ButtonTransition :
                fresh ? ActionKind.FreshMovement : ActionKind.Probe;
            output = new(report, sequence, _lease.Epoch, state, _lease.DeadlineTicks);
        }
        else
        {
            long due = probeAt;
            bool precise = false;
            if (buttonDeadline <= due)
            {
                due = buttonDeadline;
                precise = true;
            }
            if (armed && _lease.DeadlineTicks <= due)
            {
                due = _lease.DeadlineTicks;
                precise = true;
            }
            return new(ActionKind.Wait, Due: due, Precise: precise);
        }
        _selectedNeutral = output.Report.IsNeutral;
        return new(kind, output, FreshMovement: fresh && kind != ActionKind.NeutralBarrier);
    }

    public OutputLoop(bool preciseMovementWait = true
#if DRIVEBENCH_OUTPUT_TEST
        , Func<(MovementWakeTimer? Timer, int? Error)>? createTimer = null
#endif
        )
    {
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
    internal enum Boundary { BeforeSelection, WaitPrepared, WaitEntering, WaitReturned, SubmitPrepared, BeforeStatusGate, AfterStatusGate, BeforeWaitReturnCheckpoint, AfterWaitReturnCheckpoint, ContinuingAfterWait }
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

    internal bool AcceptExtended(InputFrame frame, DigitalFrame digital)
    {
        lock (_gate)
        {
            if (frame.Sequence <= _lastGameButtonCommand || frame.Epoch == 0 || frame.Epoch != _lease.Epoch ||
                frame.SentTicks < 0 || frame.SentTicks > Timestamp()) return false;
            _lastGameButtonCommand = frame.Sequence;
            // Digital-only updates never call InputLease.Accept or publish movement admission.
            bool signal = false;
            bool movement = frame.Armed && AcceptMovementLocked(frame, out signal);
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

    public bool Accept(InputFrame frame)
    {
        lock (_gate)
        {
            if (frame.GameButtonCommand != GameButtonCommand.None) return AcceptGameButton(frame);
            bool accepted = AcceptMovementLocked(frame, out bool signal);
            if (signal) _changed.Set();
            return accepted;
        }
    }

    private bool AcceptMovementLocked(InputFrame frame, out bool signal)
    {
        var previousState = _lease.State;
        uint previousEpoch = _lease.Epoch;
        long now = Timestamp();
        bool accepted = _lease.Accept(frame, now);
        bool transition = previousState != _lease.State || previousEpoch != _lease.Epoch;
        if (transition && _lease.State is LeaseState.Idle or LeaseState.Expired)
        {
            _gameButton.Clear();
            RequireNeutral(new(default, 0, _lease.Epoch, _lease.State));
        }
        else if (accepted && frame.Armed && frame.Report.IsNeutral && !_selectedNeutral && _neutral == null)
            RequireNeutral(new(default, frame.Sequence, _lease.Epoch, LeaseState.Armed));

        signal = transition || (accepted && frame.Armed);
        return accepted;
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
        bool real, CancellationToken token,
        HostStatusMailbox? completedStatus = null, HostWorkerCheckpoint? checkpoint = null,
        Action<string>? logWorkerStartup = null, Func<PadReport, ControllerVerification>? observe = null)
        // The idle probe and source deadline must not depend on ThreadPool timer work.
        => Task.Factory.StartNew(() =>
        {
            if (OperatingSystem.IsWindows()) OutputWorkerPriority.Apply(logWorkerStartup);
            checkpoint?.Start();
            try { Run(submit, readback, real, token, completedStatus, checkpoint, observe); }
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

    internal const string RuntimeProfile = "optimized-loop";

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Run(Action<PadReport> submit, Func<PadReport, bool> readback,
        bool real, CancellationToken token,
        HostStatusMailbox? completedStatus, HostWorkerCheckpoint? checkpoint, Func<PadReport, ControllerVerification>? observe)
    {
        WaitHandle[] signals = [token.WaitHandle, _changed];
        WaitHandle[]? preciseSignals = _movementTimer is { } movementTimer
            ? [token.WaitHandle, _changed, movementTimer.Handle] : null;
        long probeAt = 0;
        ControllerVerification previousVerification = default;
        while (!token.IsCancellationRequested)
        {
            Decision decision;
            ulong authority;
            long selectedAt;
#if DRIVEBENCH_OUTPUT_TEST
            TestBoundary?.Invoke(Boundary.BeforeSelection, 0);
#endif
            checkpoint?.Mark(HostWorkerPhase.SelectionGateEnter);
            lock (_gate)
            {
                checkpoint?.Mark(HostWorkerPhase.SelectionGateAcquired);
                // WaitAny consumes the notification when parking. If a notification is
                // already redundant it costs one extra iteration, without a gate-held poll.
                selectedAt = Timestamp();
                decision = Select(selectedAt, probeAt);
                authority = _authority;
            }
            if (decision.Kind == ActionKind.Terminate) return;

            if (decision.Kind == ActionKind.Wait)
            {
                long due = decision.Due;
                bool precise = false;
                checkpoint?.Mark(HostWorkerPhase.WaitEnter);
#if DRIVEBENCH_OUTPUT_TEST
                TestBoundary?.Invoke(Boundary.WaitPrepared, due);
#endif
                // Convert the absolute deadline after the last checkpoint, including on the
                // managed path. A suspended worker must not sleep out its old relative timeout.
                long waitStarted = Timestamp();
                int waitMs = RemainingWaitMs(due, waitStarted);
                if (waitMs != 0 && decision.Precise && preciseSignals != null)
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
                    continue;
                }
#if DRIVEBENCH_OUTPUT_TEST
                TestBoundary?.Invoke(Boundary.WaitEntering, due);
#endif
                int wake = WaitHandle.WaitAny(precise ? preciseSignals! : signals, waitMs);
#if DRIVEBENCH_OUTPUT_TEST
                TestBoundary?.Invoke(Boundary.WaitReturned, wake);
#endif
#if DRIVEBENCH_OUTPUT_TEST
                TestBoundary?.Invoke(Boundary.BeforeWaitReturnCheckpoint, 0);
#endif
                checkpoint?.Mark(HostWorkerPhase.WaitReturn);
#if DRIVEBENCH_OUTPUT_TEST
                TestBoundary?.Invoke(Boundary.AfterWaitReturnCheckpoint, 0);
#endif
                if (wake == 0) return;
#if DRIVEBENCH_OUTPUT_TEST
                TestBoundary?.Invoke(Boundary.ContinuingAfterWait, 0);
#endif
                continue;
            }

            var output = decision.Output;
            bool barrier = decision.Kind == ActionKind.NeutralBarrier;
            token.ThrowIfCancellationRequested();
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
                // Recompose from current per-key authority, including independent cancellations.
                ushort mask = barrier && output.State != LeaseState.Armed
                    ? (ushort)0 : _gameButton.Current(started, out _);
                // Expiry or cancellation may have removed the sole reason to bypass
                // the probe interval. Leave pulse starts and applied movement untouched on retry.
                if (decision.Kind == ActionKind.ButtonTransition && mask == _gameButton.Submitted &&
                    !decision.FreshMovement && started < probeAt) continue;
                _gameButton.CommitMask(started, mask);
                if (mask != 0) output = output with { Report = output.Report.WithButtons(mask) };
                if (barrier) _neutral = null;
            }
            submit(output.Report);
            checkpoint?.Mark(HostWorkerPhase.BackendSubmitReturn);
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
            probeAt = completed + ProbeInterval;
            HostStatus status;
            checkpoint?.Mark(HostWorkerPhase.StatusGateEnter);
#if DRIVEBENCH_OUTPUT_TEST
            TestBoundary?.Invoke(Boundary.BeforeStatusGate, (long)output.Sequence);
#endif
            lock (_gate)
            {
                checkpoint?.Mark(HostWorkerPhase.StatusGateAcquired);
                _lease.Submitted(output.Sequence);
                _status = status = new(completed, _lease.LastAppliedSequence, output.Epoch, output.Report,
                    output.State, real, matched) { Verification = previousVerification };
            }
#if DRIVEBENCH_OUTPUT_TEST
            TestBoundary?.Invoke(Boundary.AfterStatusGate, (long)output.Sequence);
#endif
            if (completedStatus != null)
            {
                checkpoint?.Mark(HostWorkerPhase.CompletionPublishEnter);
                completedStatus.Publish(status);
                checkpoint?.Mark(HostWorkerPhase.CompletionPublishReturn, completed);
            }
            else checkpoint?.Mark(HostWorkerPhase.PipeStatusPrepared);
        }
    }

    private static int RemainingWaitMs(long due, long now) => now >= due ? 0 :
        (int)Math.Clamp(Math.Ceiling((due - now) * (1000d / Stopwatch.Frequency)), 1, 40);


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
