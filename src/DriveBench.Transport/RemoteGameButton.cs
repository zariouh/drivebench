using DriveBench.Core;

namespace DriveBench.Transport;

/// <summary>Admits one pulse per fresh foreground tap on the authenticated input stream.</summary>
internal sealed class RemoteGameButton
{
    private ulong _sequence;
    private long _lastTap;
    private long _nextPress;
    private bool _mayBeHeld;
    private long _retiredAt;
    internal bool MayBeHeld => _mayBeHeld;

    // Idle Menu can be live independently of movement or neutral proof.
    internal bool Retire(long now)
    {
        _retiredAt = now;
        bool held = _mayBeHeld;
        _mayBeHeld = false;
        return held;
    }

    internal GameButtonCommand Observe(InputPacket packet, ClockModel clock, long now, bool ready, out long deadline)
    {
        deadline = 0;
        if (packet.Sequence <= _sequence || clock.FreshUntil(packet.SentUs, now) == 0) return GameButtonCommand.None;
        _sequence = packet.Sequence;
        if (!packet.Interactive || packet.Stop || packet.Suspend)
        {
            if (!_mayBeHeld) return GameButtonCommand.None;
            _mayBeHeld = false;
            return GameButtonCommand.Cancel;
        }
        if (packet.GameTapUs <= _lastTap) return GameButtonCommand.None;
        _lastTap = packet.GameTapUs;
        if (!ready || now < _nextPress) return GameButtonCommand.None;
        if (_retiredAt != 0 && !clock.TimestampAfter(packet.GameTapUs, _retiredAt, now))
            return GameButtonCommand.None;
        deadline = clock.FreshUntil(packet.GameTapUs, now);
        if (deadline == 0) return GameButtonCommand.None;
        _nextPress = now + 120_000;
        _mayBeHeld = true;
        return GameButtonCommand.Pulse;
    }
}
