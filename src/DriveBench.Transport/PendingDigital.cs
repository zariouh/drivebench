using DriveBench.Core;

namespace DriveBench.Transport;

// Owned by HostConnection._gate. Levels replace, edges accumulate, cancellations precede new presses.
internal sealed class PendingDigital
{
    private readonly DigitalFrame _state = new();
    public bool CancelsMenu => (_state.Cancel & XboxButtons.Start) != 0;
    public bool Pending { get; private set; }
    public void Clear()
    {
        Pending = false;
        _state.Reset();
    }
    public void CancelAll()
    {
        Clear();
        _state.Cancel = XboxButtons.All;
        Pending = true;
    }
    public void Merge(DigitalFrame update)
    {
        _state.Cancel |= update.Cancel;
        _state.Begins = (ushort)((_state.Begins & update.Held & ~update.Cancel) | update.Begins);
        _state.Held = update.Held;
        _state.HoldUntil = update.HoldUntil;
        if ((_state.Pulses | update.Pulses) != 0)
        {
            for (int i = 0; i < XboxButtons.Count; i++)
            {
                ushort bit = XboxButtons.Bit(i);
                if (((update.Cancel | update.Held) & bit) != 0 || !XboxButtons.Valid(update.Held | bit))
                {
                    _state.Pulses &= (ushort)~bit;
                    _state.Until[i] = 0;
                }
                if ((update.Pulses & bit) != 0 && XboxButtons.Valid(_state.Pulses | update.Held | bit))
                {
                    _state.Pulses |= bit;
                    _state.Until[i] = update.Until[i];
                }
            }
        }
        Pending = true;
    }
    // An incompatible selection must leave the whole revision pending, including
    // first-down bits. The wire limits also apply when the pump was preempted.
    public bool Fits(long selected)
    {
        if (_state.HoldUntil > selected + System.Diagnostics.Stopwatch.Frequency / 20) return false;
        if (_state.Pulses != 0)
            for (int i = 0; i < _state.Until.Length; i++)
                if (_state.Until[i] > selected + System.Diagnostics.Stopwatch.Frequency / 25) return false;
        return true;
    }

    public void Encode(Span<byte> bytes, InputFrame frame)
    {
        // Defensive cap even for an invalid deadline beyond the current envelope.
        // Never lengthen the deadline or change the historical frame selection timestamp.
        _state.HoldUntil = Math.Min(_state.HoldUntil, frame.SentTicks + System.Diagnostics.Stopwatch.Frequency / 20);
        if (_state.Pulses != 0)
            for (int i = 0; i < _state.Until.Length; i++)
                _state.Until[i] = Math.Min(_state.Until[i], frame.SentTicks + System.Diagnostics.Stopwatch.Frequency / 25);
        _state.Revision++;
        _state.Encode(bytes, frame);
        Clear();
    }
}
