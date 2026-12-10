namespace DriveBench.Transport;

// Session-scoped mailbox under the Receiver gate. Only the feedback worker selects
// or starts an attempt. Admission never consults a transmission deadline.
internal struct FeedbackCadence
{
    internal const long StatusIntervalUs = 25_000;
    internal const long NeutralIntervalUs = 25_000;
    internal const long MaximumProofResidenceUs = 150_000;

    internal readonly record struct Candidate(ulong Sequence, uint Epoch, long SentUs, long AdmittedUs,
        long OfferedUs, bool Accepted, bool Neutral);

    private uint _epoch;
    private Candidate _status, _neutral;
    private long _lastAttempt, _lastNeutralAttempt;

    internal int Invalidate(uint epoch, bool paused)
    {
        int count = 0;
        if (_epoch != epoch)
        {
            if (_status.Sequence != 0) count++;
            _status = default;
            _epoch = epoch;
        }
        if (_neutral.Sequence != 0 && (!paused || _neutral.Epoch != epoch))
        {
            _neutral = default;
            count++;
        }
        return count;
    }

    internal bool Offer(Candidate candidate, out bool coalesced)
    {
        ref Candidate pending = ref (candidate.Neutral ? ref _neutral : ref _status);
        bool wake = pending.Sequence == 0;
        coalesced = !wake;
        if (candidate.Sequence >= pending.Sequence) pending = candidate;
        return wake;
    }

    internal Candidate Peek(long now, out long due, out bool expired)
    {
        expired = _neutral.Sequence != 0 && now - _neutral.AdmittedUs >= MaximumProofResidenceUs;
        if (expired) _neutral = default;
        var candidate = _neutral.Sequence != 0 ? _neutral : _status;
        long last = candidate.Neutral ? _lastNeutralAttempt : _lastAttempt;
        long interval = candidate.Neutral ? NeutralIntervalUs : StatusIntervalUs;
        due = last == 0 ? candidate.OfferedUs : Math.Max(candidate.OfferedUs, last + interval);
        return candidate;
    }

    internal bool Take(Candidate candidate)
    {
        if (!candidate.Neutral) { _status = default; return false; }
        _neutral = default;
        if (_status.Sequence == 0 || _status.Sequence > candidate.Sequence) return false;
        _status = default;
        return true;
    }

    internal void StartAttempt(Candidate candidate, long now)
    {
        _lastAttempt = now;
        if (candidate.Neutral) _lastNeutralAttempt = now;
    }
}
