using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using DriveBench.Core;

namespace DriveBench.Transport;

public static class MonoClock
{
    public static long Us => (long)(Stopwatch.GetTimestamp() * (1_000_000d / Stopwatch.Frequency));
    public static long Ticks(long us) => (long)(us * (Stopwatch.Frequency / 1_000_000d));
}

public readonly record struct InputPacket(ushort Flags, ulong Session, ulong Sequence, long SentUs,
    long SampleUs, uint Epoch, short Steering, ushort Brake, ushort Throttle, uint SensorAgeUs, uint UiAgeUs, bool ButtonProtocol = false, long GameTapUs = 0)
{
    public byte RateHint { get; init; }
    public const int Size = 88;
    public const int ButtonSize = 96;
    internal const byte ButtonVersion = 4;
    public bool Interactive => ButtonProtocol && (Flags & 64) != 0;
    public bool PostureProof => (Flags & 128) != 0;
    public bool Armed => (Flags & 1) != 0;
    public bool Gyro => (Flags & 8) != 0;
    public bool Stop => (Flags & 16) != 0;
    public bool Suspend => (Flags & 32) != 0;
    public bool Neutral => Steering == 0 && Brake == 0 && Throttle == 0;
    public PadReport Report => new(Steering, (byte)((Brake + 128) / 257), (byte)((Throttle + 128) / 257));
    public byte[] Encode(byte[] key)
    {
        byte[] b = new byte[ButtonProtocol ? ButtonSize : Size]; "DRC1"u8.CopyTo(b); b[4] = ButtonProtocol ? ButtonVersion : (byte)1; b[5] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(6), Flags);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(8), Session);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(16), Sequence);
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(24), SentUs);
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(32), SampleUs);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(40), Epoch);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(44), RateHint == InputFrame.Rate500 ? 500u : RateHint);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(48), Steering);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(56), Brake);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(58), Throttle);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(60), SensorAgeUs);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(64), UiAgeUs);
        if (ButtonProtocol) BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(72), GameTapUs);
        Wire.Sign(b, key, b.Length - 16); return b;
    }
    public static bool TryDecode(ReadOnlySpan<byte> b, byte[] key, out InputPacket p)
    {
        p = default;
        if (b.Length is not (Size or ButtonSize or DigitalPacket.Size)) return false;
        bool digital = b.Length == DigitalPacket.Size;
        bool buttons = digital || b.Length == ButtonSize;
        if (!b[..4].SequenceEqual("DRC1"u8) || b[4] != (digital ? 5 : buttons ? ButtonVersion : 1) || b[5] != 1 ||
            !Wire.Authentic(b, key, b.Length - 16)) return false;
        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(b[6..]);
        uint hint = BinaryPrimitives.ReadUInt32LittleEndian(b[44..]);
        if ((flags & ~(buttons ? 255 : 191)) != 0 ||
            hint != 0 && (!buttons || (flags & 1) == 0 || hint is not (165 or 200 or 240 or 500)) ||
            b[50..56].IndexOfAnyExcept((byte)0) >= 0 || b[68..72].IndexOfAnyExcept((byte)0) >= 0) return false;
        p = new(flags, BinaryPrimitives.ReadUInt64LittleEndian(b[8..]), BinaryPrimitives.ReadUInt64LittleEndian(b[16..]),
            BinaryPrimitives.ReadInt64LittleEndian(b[24..]), BinaryPrimitives.ReadInt64LittleEndian(b[32..]),
            BinaryPrimitives.ReadUInt32LittleEndian(b[40..]), BinaryPrimitives.ReadInt16LittleEndian(b[48..]),
            BinaryPrimitives.ReadUInt16LittleEndian(b[56..]), BinaryPrimitives.ReadUInt16LittleEndian(b[58..]),
            BinaryPrimitives.ReadUInt32LittleEndian(b[60..]), BinaryPrimitives.ReadUInt32LittleEndian(b[64..]),
            buttons, buttons && !digital ? BinaryPrimitives.ReadInt64LittleEndian(b[72..]) : 0) { RateHint = hint == 500 ? InputFrame.Rate500 : (byte)hint };
        return (!digital || new DigitalPacket(b).Valid(p)) &&
            (!p.PostureProof || !p.Armed && !p.Stop && !p.Suspend && p.Gyro && p.Neutral && p.GameTapUs == 0) &&
            p.Sequence > 0 && p.Sequence <= long.MaxValue && p.SentUs > 0 && p.SampleUs > 0 &&
            p.SampleUs <= p.SentUs && p.Steering != short.MinValue && p.GameTapUs >= 0 &&
            (p.GameTapUs == 0 || p.Interactive && !p.Stop && !p.Suspend && p.GameTapUs <= p.SentUs);
    }
}

public static class Wire
{
    public static string Token() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static bool EqualToken(string? a, string? b) => a is { Length: 43 } && b is { Length: 43 } &&
        CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(a), System.Text.Encoding.ASCII.GetBytes(b));
    public static void Sign(byte[] bytes, byte[] key, int prefix) => Sign(bytes.AsSpan(), key, prefix);

    private static void Sign(Span<byte> bytes, ReadOnlySpan<byte> key, int prefix)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        try
        {
            HMACSHA256.HashData(key, bytes[..prefix], hash);
            hash[..16].CopyTo(bytes[prefix..]);
        }
        finally { CryptographicOperations.ZeroMemory(hash); }
    }

    public static bool Authentic(ReadOnlySpan<byte> bytes, byte[] key, int prefix)
    {
        if (key.Length != 32 || prefix < 0 || bytes.Length - prefix != 16) return false;
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        try
        {
            HMACSHA256.HashData(key, bytes[..prefix], hash);
            return CryptographicOperations.FixedTimeEquals(hash[..16], bytes[prefix..]);
        }
        finally { CryptographicOperations.ZeroMemory(hash); }
    }

    internal const int StatusSize = 80;
    public static byte[] Status(ulong session, ulong sequence, ushort flags, ulong echoedSequence, long echoedUs,
        long receivedUs, ulong appliedSequence, byte[] key)
    {
        var bytes = new byte[StatusSize];
        WriteStatus(bytes, session, sequence, flags, echoedSequence, echoedUs, receivedUs, appliedSequence, key);
        return bytes;
    }

    internal static void WriteStatus(Span<byte> bytes, ulong session, ulong sequence, ushort flags, ulong echoedSequence,
        long echoedUs, long receivedUs, ulong appliedSequence, byte[] key)
    {
        if (bytes.Length != StatusSize) throw new ArgumentException("Invalid status buffer length.", nameof(bytes));
        "DRC1"u8.CopyTo(bytes);
        bytes[4] = 1;
        bytes[5] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[6..], flags);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[8..], session);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[16..], sequence);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[24..], echoedSequence);
        BinaryPrimitives.WriteInt64LittleEndian(bytes[32..], echoedUs);
        BinaryPrimitives.WriteInt64LittleEndian(bytes[40..], receivedUs);
        BinaryPrimitives.WriteInt64LittleEndian(bytes[48..], MonoClock.Us);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[56..], appliedSequence);
        Sign(bytes, key, 64); // Every byte belongs to a field or the 16-byte tag.
    }
}

// PC-minus-phone interval, derived entirely from the PC's own sync round trips.
public sealed class ClockModel
{
    private double _offset, _uncertainty;
    private long _at;
    public bool Valid(long now) => _at > 0 && now >= _at && now - _at <= 10_000_000 && Uncertainty(now) <= 10_000;
    // An older response cannot expire a newer observation. No evidence at startup is not a loss.
    internal bool ExpiredAt(long now) => _at > 0 && now >= _at && !Valid(now);
    public double Uncertainty(long now) => _uncertainty + Math.Max(0, now - _at) * .0005; // policy: 500 ppm, not a hardware measurement
    // Read-only diagnostic estimate of PC minus phone time at this PC observation.
    public bool TryGetDiagnosticOffset(long now, out long lowerUs, out long upperUs)
    {
        lowerUs = upperUs = 0;
        if (!Valid(now)) return false;
        double uncertainty = Uncertainty(now);
        lowerUs = (long)Math.Floor(_offset - uncertainty);
        upperUs = (long)Math.Ceiling(_offset + uncertainty);
        return true;
    }
    public bool Observe(long pc1, long phone2, long phone3, long pc4)
    {
        if (pc1 <= 0 || pc4 < pc1 || phone2 <= 0 || phone3 < phone2) return false;
        long rtt = (pc4 - pc1) - (phone3 - phone2);
        if (rtt < 0 || rtt > 18_000) return false;
        double offset = ((pc1 - (double)phone2) + (pc4 - (double)phone3)) / 2;
        double uncertainty = rtt / 2d + 1_000;
        if (_at != 0 && pc4 < _at) return false;
        if (_at != 0 && Valid(pc4))
        {
            // Both intervals bound the same offset at pc4. Preserve all compatible evidence;
            // periodic replacement by a noisy asymmetric sample can needlessly age input.
            double previousUncertainty = Uncertainty(pc4);
            double lower = Math.Max(_offset - previousUncertainty, offset - uncertainty);
            double upper = Math.Min(_offset + previousUncertainty, offset + uncertainty);
            if (lower > upper) { _at = 0; return false; }
            offset = lower + (upper - lower) / 2;
            uncertainty = (upper - lower) / 2;
        }
        _offset = offset; _uncertainty = uncertainty; _at = pc4;
        return Valid(pc4);
    }
    public bool ProducedAfter(InputPacket p, long pcUs, long now)
    {
        long source = Math.Min(p.SampleUs,p.SentUs-p.UiAgeUs);
        if(p.Gyro) source=Math.Min(source,p.SentUs-p.SensorAgeUs);
        return TimestampAfter(source, pcUs, now);
    }
    internal bool TimestampAfter(long source, long pcUs, long now) =>
        Valid(now) && source + _offset - Uncertainty(now) > pcUs;
    internal long FreshUntil(long sentUs, long now, int limitUs = 40_000)
    {
        if (!Valid(now) || sentUs <= 0) return 0;
        double earliest = sentUs + _offset - Uncertainty(now);
        return earliest > now || now - earliest >= limitUs ? 0 : (long)(earliest + limitUs);
    }
    public bool Deadline(InputPacket p, long now, out long deadline) => Deadline(p, now, out deadline, out _);
    public bool Deadline(InputPacket p, long now, out long deadline, out string rejection)
    {
        deadline = 0; rejection = "None";
        if (!Valid(now)) { rejection = "Clock"; return false; }
        double uncertainty = Uncertainty(now), earliest = p.SentUs + _offset - uncertainty;
        if (earliest > now) { rejection = "Future"; return false; }
        if (now - earliest > 40_000) { rejection = "PacketAge"; return false; }
        long source = Math.Min(p.SampleUs, p.SentUs - p.UiAgeUs);
        if (p.Gyro) source = Math.Min(source, p.SentUs - p.SensorAgeUs);
        deadline = Math.Min(now + InputTiming.SourceHoldUs, (long)(source + _offset - uncertainty + InputTiming.SourceHoldUs));
        if (deadline <= now) { rejection = "SourceAge"; return false; }
        return true;
    }
}

public sealed class Admission
{
    // Intent recovery while neutral is distinct from the approved200ms active source lease.
    // A successful fresh post-challenge admission ends the current neutral episode.
    public const long RecoveryWindowUs = 1_000_000;
    public const string RecoveryPolicy = "fresh-progress-v1";
    public uint Epoch { get; private set; } = 1;
    public bool Armed { get; private set; }
    public bool RecoveryEnabled { get; set; }
    public bool Recovering { get; private set; }
    public long RecoveryUntilUs { get; private set; }
    public long ChallengeUs { get; private set; }
    public int RecoveryCount { get; private set; }
    public int SuspensionCount { get; private set; }
    private bool _intent;
    public bool SuspendInput(long now, string reason)
    {
        if(!RecoveryEnabled || !_intent) { Disarm(reason,true); return true; }
        if(Recovering) return false; // Requests cannot renew a recovery window.
        if(Epoch==uint.MaxValue) throw new InvalidDataException("Epoch exhausted; reconnect");
        Epoch++;SuspensionCount++;Armed=false;Recovering=true;DeadlineUs=0;LastNeutralUs=0;Faulted=false;
        ChallengeUs=now;RecoveryUntilUs=now+RecoveryWindowUs;Reason="Recovering — waiting for fresh controls";
        return true;
    }
    public bool PostureSuspended { get; private set; }
    private long _postureSince;
    private InputPacket _postureProof;
    internal bool HasPostureProof => _postureProof.Sequence != 0;
    private void ClearPosture()
    {
        PostureSuspended = false;
        _postureProof = default;
    }

    internal bool SuspendPosture(uint epoch, long now, bool driverReady)
    {
        if (epoch != Epoch || !Armed || !Gyro || !driverReady || !Clock.Valid(now)) return false;
        Disarm("Gyro posture suspended");
        _postureSince = now;
        PostureSuspended = true;
        return true;
    }

    internal bool ReacquirePosture(uint epoch, long now, bool driverReady)
    {
        if (epoch != Epoch || !PostureSuspended || !driverReady ||
            _postureProof.Sequence == 0 || !Clock.Deadline(_postureProof, now, out _) ||
            !Clock.ProducedAfter(_postureProof, now - 50_000, now)) return false;
        ClearPosture();
        Grant(now);
        return true;
    }

    public bool Gyro { get; private set; }
    public ulong Sequence { get; private set; }
    public long DeadlineUs { get; private set; }
    public long LastNeutralUs { get; private set; }
    private long _neutralRequiredAfterUs;
    private bool _neutralAfterClockLoss;
    internal void InvalidateNeutral(long now, bool clockLoss = false)
    {
        ClearPosture();
        LastNeutralUs = 0;
        if (now >= _neutralRequiredAfterUs)
        {
            _neutralRequiredAfterUs = now;
            _neutralAfterClockLoss = clockLoss;
        }
    }
    public long LastReceivedUs { get; private set; }
    public long EchoedUs { get; private set; }
    public bool Faulted { get; private set; }
    public string LastRejection { get; private set; } = "None";
    public string Reason { get; private set; } = "Preparing controls";
    public readonly ClockModel Clock = new();
    public void Disarm(string reason, bool fault = false)
    {
        if (Epoch == uint.MaxValue) throw new InvalidDataException("Epoch exhausted; reconnect");
        ClearPosture();
        _intent=false;Recovering=false;RecoveryUntilUs=0;
        Epoch++; Armed = false; DeadlineUs = 0; LastNeutralUs = 0; Faulted = fault; Reason = reason;
    }
    public bool Expire(long now)
    {
        if (PostureSuspended && !Clock.Valid(now)) ClearPosture();
        if((Armed || Recovering) && !Clock.Valid(now)) { Disarm("Input clock confidence lost",true);return true; }
        if(Recovering && now>=RecoveryUntilUs) { Disarm("Input recovery timed out",true);return true; }
        if(Armed && now>=DeadlineUs) return SuspendInput(now,"Input source deadline expired");
        return false;
    }
    internal void AnnotateInterruption(string reason) { if (!Armed) Reason = reason; }
    public bool Arm(bool gyro, long now, bool driverReady)
    {
        Expire(now);
        if (Armed || Recovering || PostureSuspended || !driverReady || !Clock.Valid(now) || LastNeutralUs == 0 || now - LastNeutralUs > 100_000 || Gyro != gyro)
        { Reason = "Waiting for fresh neutral controls and a stable connection"; return false; }
        Grant(now);
        return true;
    }
    private void Grant(long now)
    {
        if (Epoch == uint.MaxValue) throw new InvalidDataException("Epoch exhausted; reconnect");
        Epoch++; Armed = true; _intent=true; DeadlineUs = now + InputTiming.SourceHoldUs; Faulted = false; Reason = "Driving";
    }
    public bool Accept(InputPacket p, ulong session, long now, out long deadline, bool driverReady = true)
    {
        deadline = 0; LastRejection = "None";
        bool expired = Expire(now);
        if (p.Session != session) { LastRejection = "Session"; return false; }
        if (p.Sequence <= Sequence) { LastRejection = "Sequence"; return false; }
        // Authenticated Stop is safe to honor even when clock confidence has been lost.
        if (p.Stop)
        {
            LastRejection = "Stop"; Sequence = p.Sequence;
            // A simultaneous hard loss already withdrew intent and advanced the epoch.
            if (!expired || !Faulted) Disarm("Controls released");
            return false;
        }
        // A Stop from immediately before a recovery challenge still cancels intent; replayed sequences do not.
        if (p.Epoch != Epoch) { LastRejection = "Epoch"; return false; }
        if (PostureSuspended && !p.PostureProof)
        {
            // A newer heartbeat without a usable pose cancels earlier proof,
            // even if it has no fresh sensor timestamp of its own.
            Sequence = p.Sequence;
            _postureProof = default;
            LastRejection = "Posture";
            return false;
        }
        if (p.PostureProof && (!PostureSuspended || p.Armed || p.Suspend || !p.Gyro || !p.Neutral || p.GameTapUs != 0))
        { LastRejection = "Posture"; return false; }
        if(p.Suspend)
        {
            Sequence=p.Sequence;LastRejection="Suspended";
            if(Armed) SuspendInput(now,"Phone input temporarily unavailable");
            return false;
        }
        if (!Clock.Deadline(p, now, out deadline, out string timing)) { LastRejection = timing; return false; }
        if ((p.Flags & 2) == 0 || p.UiAgeUs > 50_000 || p.SentUs - p.SampleUs > 50_000 ||
            (p.Gyro && ((p.Flags & 4) == 0 || p.SensorAgeUs > 50_000)))
        { LastRejection = "PhoneAge"; if (Armed) SuspendInput(now,"Fresh phone input stopped"); return false; }
        Sequence = p.Sequence; LastReceivedUs = now; EchoedUs = p.SentUs;
        if (PostureSuspended)
        {
            if (!p.PostureProof || !Clock.ProducedAfter(p, _postureSince, now))
            { LastRejection = "Posture"; return false; }
            _postureProof = p;
            return true;
        }
        if (!p.Armed)
        {
            if (Armed) { LastRejection = "Released"; Disarm("Controls released"); return false; }
            if (!p.Neutral) { LastRejection = "NotNeutral"; return false; }
            if (_neutralRequiredAfterUs != 0 && !Clock.ProducedAfter(p, _neutralRequiredAfterUs, now))
            { LastRejection = _neutralAfterClockLoss ? "Clock" : "BeforeOutputReplacement"; return false; }
            _neutralRequiredAfterUs = 0;
            Gyro = p.Gyro; LastNeutralUs = now; return true;
        }
        if(Recovering)
        {
            if(p.Gyro!=Gyro || !Clock.ProducedAfter(p,ChallengeUs,now)) { LastRejection="RecoverySource";return false; }
            if(!driverReady) { LastRejection="HostNeutral";return false; }
            if(RecoveryCount==int.MaxValue) throw new InvalidDataException("Recovery progress exhausted; reconnect");
            Armed=true;Recovering=false;Faulted=false;RecoveryUntilUs=0;RecoveryCount++;Reason="Driving";
        }
        if (!Armed || p.Gyro != Gyro) { LastRejection = "NotArmedOrMode"; return false; }
        DeadlineUs = deadline; return true;
    }
}
