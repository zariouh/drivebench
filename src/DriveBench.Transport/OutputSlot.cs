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
            Volatile.Write(ref _current, next); _reason = reason;
        }
    }
    // Hint only. Replacement disarms the old owner under the slot gate.
    internal HostConnection? ExpirySource => Volatile.Read(ref _current) as HostConnection;
    internal bool Owns(IOutputOwner owner) { lock (_gate) return ReferenceEquals(_current, owner); }
    public OutputAvailability Availability { get { lock (_gate) return _current?.Availability ?? new(false,false,_reason); } }
    public bool Ready { get { lock (_gate) return _current?.Ready == true; } }
    public bool CanArm { get { lock (_gate) return _current?.CanArm == true; } }
    public HostStatus Status { get { lock (_gate) return _current?.Status ?? default; } }
    public ulong AppliedNetworkSequence { get { lock (_gate) return _current?.AppliedNetworkSequence ?? 0; } }
    public void Publish(PadReport report, long absoluteDeadlineUs, ulong networkSequence)
    { lock (_gate) _current?.Publish(report,absoluteDeadlineUs,networkSequence); }
    public void Publish(PadReport report, long absoluteDeadlineUs, ulong networkSequence, ulong diagnosticSession)
    { lock (_gate) _current?.Publish(report, absoluteDeadlineUs, networkSequence, diagnosticSession); }
    public void Publish(PadReport report, long absoluteDeadlineUs, ulong networkSequence, ulong diagnosticSession, long acceptedUs)
    { lock (_gate) _current?.Publish(report, absoluteDeadlineUs, networkSequence, diagnosticSession, acceptedUs); }
    public void PublishAtRate(byte rate, DigitalFrame? update, PadReport report, long deadline, ulong sequence, ulong session, long admitted)
    { lock (_gate) _current?.PublishAtRate(rate, update, report, deadline, sequence, session, admitted); }
    public bool SupportsDigital => true; // Replacement Hosts use the same packaged contract.
    public void PublishDigital(DigitalFrame update, PadReport report, long deadline, ulong sequence, ulong session, long admitted)
    { lock (_gate) _current?.PublishDigital(update, report, deadline, sequence, session, admitted); }
    public void PulseGameButton(long untilUs) { lock (_gate) _current?.PulseGameButton(untilUs); }
    public void CancelGameButton() { lock (_gate) _current?.CancelGameButton(); }
    public void Disarm() { lock (_gate) _current?.Disarm(); }
}
