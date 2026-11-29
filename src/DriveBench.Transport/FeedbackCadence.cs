namespace DriveBench.Transport;

// Owned by the Receiver gate. The fast lane applies only to admitted neutral input while paused.
internal struct FeedbackCadence
{
    internal const long StatusIntervalUs = 50_000;
    internal const long NeutralIntervalUs = 25_000;

    internal readonly record struct NeutralEcho(ulong Sequence, uint Epoch, long SentUs, long AdmittedUs);

    private long _lastStatusUs, _lastNeutralOfferUs;
    private NeutralEcho _latestNeutral;
    private ulong _lastPausedEcho;

    internal bool Offer(InputPacket input, bool accepted, bool paused, long now, out long due)
    {
        bool neutral = paused && accepted && !input.Armed && !input.Stop && !input.Suspend && input.Neutral;
        if (neutral)
        {
            if (_latestNeutral.Epoch != input.Epoch) _lastNeutralOfferUs = 0;
            _latestNeutral = new(input.Sequence, input.Epoch, input.SentUs, now);
        }

        // Rejection/status traffic cannot consume the next neutral opportunity.
        long last = neutral ? _lastNeutralOfferUs : _lastStatusUs;
        long interval = neutral ? NeutralIntervalUs : StatusIntervalUs;
        due = last == 0 ? now : last + interval;
        if (now < due) return false;
        _lastStatusUs = now;
        if (neutral) _lastNeutralOfferUs = now;
        return true;
    }

    internal NeutralEcho LatestUnsentNeutral(uint epoch) =>
        _latestNeutral.Epoch == epoch && _latestNeutral.Sequence > _lastPausedEcho ? _latestNeutral : default;

    internal void MarkPausedEcho(ulong sequence) => _lastPausedEcho = Math.Max(_lastPausedEcho, sequence);
}
