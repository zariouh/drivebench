namespace DriveBench.Host;

/// <summary>One device-side press with separate admission and release deadlines.</summary>
internal sealed class GameButtonPulse(long frequency)
{
    private readonly long _hold = frequency * 72 / 1000;
    private long _firstSubmitBy;
    public long ReleaseAt { get; private set; }

    public bool Request(long now, long firstSubmitBy)
    {
        if (now >= firstSubmitBy || now < ReleaseAt) return false;
        _firstSubmitBy = firstSubmitBy;
        ReleaseAt = now + _hold;
        return true;
    }

    public long Deadline(bool alreadySubmitted) => alreadySubmitted ? ReleaseAt : Math.Min(_firstSubmitBy, ReleaseAt);
    public void Clear() => ReleaseAt = 0;
}
