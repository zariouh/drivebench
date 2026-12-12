using DriveBench.Core;

namespace DriveBench.Transport;

/// <summary>Stable output owner while a released controller process is replaced.</summary>
public sealed class OutputSlot : IOutputOwner
{
    private readonly object _gate = new();
    private IOutputOwner? _current;
    private string _reason = "PC controller unavailable — click Restart controller on PC";
    public void Replace(IOutputOwner? next, string reason = "Restarting the PC controller…")
    {
        lock (_gate)
        {
            _current?.Disarm();
            next?.Disarm(); // Replacement always starts a fresh neutral handshake.
            _current = next; _reason = reason;
        }
    }
    internal bool Owns(IOutputOwner owner) { lock (_gate) return ReferenceEquals(_current, owner); }
#if DRIVEBENCH_IPC_BOUNDARIES
    [ThreadStatic] private static IpcBoundaryTrace.Lane? _trace;
    [ThreadStatic] private static bool _traceRequested;

    private static IpcBoundaryTrace.Lane? TraceLane()
    {
        if (!_traceRequested && IpcBoundaryTrace.Enabled)
        {
            _traceRequested = true;
            _trace = IpcBoundaryTrace.Open("slot", "operation,attempt,entered,owner_return,allocated,installed,net_seq");
        }
        return _trace;
    }

    public OutputAvailability Availability
    {
        get
        {
            var lane = TraceLane();
            long attempt = lane == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
            OutputAvailability status;
            long enter = 0, returned = 0, bytes = 0, installed = 0;
            lock (_gate)
            {
                if (lane != null)
                {
                    enter = System.Diagnostics.Stopwatch.GetTimestamp();
                    bytes = GC.GetAllocatedBytesForCurrentThread();
                }
                status = _current?.Availability ?? new(false, false, _reason);
                if (lane != null)
                {
                    returned = System.Diagnostics.Stopwatch.GetTimestamp();
                    bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
                    installed = _current == null ? 0 : 1;
                }
            }
            lane?.Add([2, attempt, enter, returned, bytes, installed, 0]);
            return status;
        }
    }

    public bool Ready => ReadFlag(ready: true);
    public bool CanArm => ReadFlag(ready: false);

    private bool ReadFlag(bool ready)
    {
        var lane = TraceLane();
        long attempt = lane == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
        bool value;
        long enter = 0, returned = 0, bytes = 0, installed = 0;
        lock (_gate)
        {
            if (lane != null)
            {
                enter = System.Diagnostics.Stopwatch.GetTimestamp();
                bytes = GC.GetAllocatedBytesForCurrentThread();
            }
            if (IpcBoundaryTrace.OriginalReadiness)
            {
                var status = _current?.Availability ?? new(false, false, _reason);
                value = ready ? status.Ready : status.CanArm;
            }
            else value = (ready ? _current?.Ready : _current?.CanArm) == true;
            if (lane != null)
            {
                returned = System.Diagnostics.Stopwatch.GetTimestamp();
                bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
                installed = _current == null ? 0 : 1;
            }
        }
        lane?.Add([ready ? 1 : 0, attempt, enter, returned, bytes, installed, 0]);
        return value;
    }
#else
    public OutputAvailability Availability { get { lock (_gate) return _current?.Availability ?? new(false,false,_reason); } }
    public bool Ready { get { lock (_gate) return _current?.Ready == true; } }
    public bool CanArm { get { lock (_gate) return _current?.CanArm == true; } }
#endif
    public HostStatus Status { get { lock (_gate) return _current?.Status ?? default; } }
    public ulong AppliedNetworkSequence { get { lock (_gate) return _current?.AppliedNetworkSequence ?? 0; } }
    public void Publish(PadReport report, long absoluteDeadlineUs, ulong networkSequence)
    { lock (_gate) _current?.Publish(report,absoluteDeadlineUs,networkSequence); }
    public void Publish(PadReport report, long absoluteDeadlineUs, ulong networkSequence, ulong diagnosticSession)
    { lock (_gate) _current?.Publish(report, absoluteDeadlineUs, networkSequence, diagnosticSession); }
    public void Publish(PadReport report, long absoluteDeadlineUs, ulong networkSequence, ulong diagnosticSession, long acceptedUs)
#if DRIVEBENCH_IPC_BOUNDARIES
    {
        var lane = TraceLane();
        long attempt = lane == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
        long enter = 0, returned = 0, installed = 0;
        lock (_gate)
        {
            if (lane != null) enter = System.Diagnostics.Stopwatch.GetTimestamp();
            _current?.Publish(report, absoluteDeadlineUs, networkSequence, diagnosticSession, acceptedUs);
            if (lane != null)
            {
                returned = System.Diagnostics.Stopwatch.GetTimestamp();
                installed = _current == null ? 0 : 1;
            }
        }
        lane?.Add([3, attempt, enter, returned, 0, installed, unchecked((long)networkSequence)]);
    }
#else
    { lock (_gate) _current?.Publish(report, absoluteDeadlineUs, networkSequence, diagnosticSession, acceptedUs); }
#endif
    public void PulseGameButton(long untilUs) { lock (_gate) _current?.PulseGameButton(untilUs); }
    public void CancelGameButton() { lock (_gate) _current?.CancelGameButton(); }
    public void Disarm() { lock (_gate) _current?.Disarm(); }
}
