using DriveBench.Core;

namespace DriveBench.Transport;

/// <summary>Admits one pulse per fresh foreground tap on the authenticated input stream.</summary>
internal sealed class RemoteStart
{
    private ulong _sequence;
    private long _lastTap;
    private long _nextPress;
    private bool _mayBeHeld;

    internal StartCommand Observe(InputPacket packet, ClockModel clock, long now, bool ready, out long deadline)
    {
        deadline = 0;
        if (packet.Sequence <= _sequence || clock.FreshUntil(packet.SentUs, now) == 0) return StartCommand.None;
        _sequence = packet.Sequence;
        if (!packet.Interactive || packet.Stop || packet.Suspend)
        {
            if (!_mayBeHeld) return StartCommand.None;
            _mayBeHeld = false;
            return StartCommand.Cancel;
        }
        if (packet.StartTapUs <= _lastTap) return StartCommand.None;
        _lastTap = packet.StartTapUs;
        if (!ready || now < _nextPress) return StartCommand.None;
        deadline = clock.FreshUntil(packet.StartTapUs, now);
        if (deadline == 0) return StartCommand.None;
        _nextPress = now + 120_000;
        _mayBeHeld = true;
        return StartCommand.Pulse;
    }
}
