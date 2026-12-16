using DriveBench.Core;

namespace DriveBench.Host;

// Only accessed under OutputLoop's state gate. An expired hold needs a new down edge.
internal sealed class GameButtonPulse(long frequency)
{
    private readonly long _duration = frequency * 72 / 1000;
    private readonly long[] _until = new long[XboxButtons.Count];
    private ushort _held, _pulses, _first, _releaseFirst;
    private long _holdUntil, _menuRelease;
    private ulong _revision;
    public ushort Submitted { get; private set; }

    public void Clear(ushort mask = XboxButtons.All)
    {
        _releaseFirst |= (ushort)(Submitted & mask);
        _held &= (ushort)~mask;
        _pulses &= (ushort)~mask;
        _first &= (ushort)~mask;
    }

    public bool Request(long now, long firstSubmitBy, int index = 4)
    {
        ushort bit = XboxButtons.Bit(index);
        if (now >= firstSubmitBy || ((_held | _pulses) & bit) != 0 ||
            !XboxButtons.Valid(_held | _pulses | bit)) return false;
        if (bit == XboxButtons.Start) _menuRelease = now + _duration;
        _first |= bit;
        _pulses |= bit;
        _until[index] = firstSubmitBy;
        return true;
    }

    public bool Apply(DigitalFrame frame, long now, bool armed, bool idle)
    {
        if (frame.Revision <= _revision) return false;
        _revision = frame.Revision;
        Current(now, out _);
        Clear(frame.Cancel);
        ushort levels = armed && frame.HoldUntil > now
            ? (ushort)(frame.Held & (_held | frame.Begins)) : (ushort)0;
        Clear((ushort)(_held & ~levels));
        if (XboxButtons.Valid(levels | _pulses))
        {
            _held = levels;
            _holdUntil = frame.HoldUntil;
        }
        if (frame.Pulses != 0)
            for (int i = 0; i < XboxButtons.Count; i++)
                if ((frame.Pulses & XboxButtons.Bit(i)) != 0 && (armed || idle && i == 4))
                    Request(now, frame.Until[i], i);
        return true;
    }

    public ushort Current(long now, out long next)
    {
        next = long.MaxValue;
        if (_held != 0)
        {
            if (now >= _holdUntil) Clear(_held);
            else next = _holdUntil;
        }
        if (_pulses != 0)
            for (int i = 0; i < XboxButtons.Count; i++)
            {
                ushort bit = XboxButtons.Bit(i);
                if ((_pulses & bit) == 0) continue;
                if (now >= _until[i]) Clear(bit);
                else next = Math.Min(next, _until[i]);
            }
        return (ushort)((_held | _pulses) & ~_releaseFirst);
    }

    // Commit only after the final freshness check, immediately before backend submission.
    public ushort Commit(long now, bool neutralBarrier)
        => CommitMask(now, neutralBarrier ? (ushort)0 : Current(now, out _));

    public ushort CommitMask(long now, ushort mask)
    {
        if ((_first & mask) != 0)
            for (int i = 0; i < XboxButtons.Count; i++)
                if ((_first & mask & XboxButtons.Bit(i)) != 0)
                    _until[i] = i == 4 ? _menuRelease : now + _duration;
        _first &= (ushort)~mask;
        _releaseFirst = 0;
        Submitted = mask;
        return mask;
    }
}
