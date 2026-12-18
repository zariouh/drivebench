using System.Buffers.Binary;

namespace DriveBench.Core;

public readonly record struct PadReport(short Steering, byte Brake, byte Throttle, bool Start = false)
{
    private ushort OtherButtons { get; init; }
    public ushort ButtonMask => (ushort)(OtherButtons | (Start ? XboxButtons.Start : 0));
    public PadReport WithButtons(ushort mask) => XboxButtons.Valid(mask)
        ? this with { Start = (mask & XboxButtons.Start) != 0, OtherButtons = (ushort)(mask & ~XboxButtons.Start) }
        : throw new InvalidDataException("Invalid Xbox buttons");
    public static PadReport Neutral => default;
    public bool IsNeutral => this == Neutral;
    public static PadReport FromPercent(double steer, double brake, double throttle)
    {
        if (!double.IsFinite(steer) || !double.IsFinite(brake) || !double.IsFinite(throttle))
            throw new ArgumentOutOfRangeException(nameof(steer), "Nonfinite input");
        return new((short)Math.Round(Math.Clamp(steer, -100, 100) * 32767 / 100),
            (byte)Math.Round(Math.Clamp(brake, 0, 100) * 255 / 100),
            (byte)Math.Round(Math.Clamp(throttle, 0, 100) * 255 / 100));
    }
}

// Local pipe messages. Version 1 carries motion. Version 4 carries a transient button command.
public enum GameButtonCommand : byte { None, Pulse, Cancel }
public readonly record struct InputFrame(ulong Sequence, long SentTicks, long DeadlineTicks,
    uint Epoch, bool Armed, PadReport Report, GameButtonCommand GameButtonCommand = GameButtonCommand.None)
{
    // Byte 7 is a scheduling hint attached only to armed movement.
    public const byte Rate500 = 255; // IPC uses one byte. UDP carries literal 500.
    public byte RateHint { get; init; }
    internal static bool ValidRate(byte hint, bool armed) => hint == 0 || armed && hint is 165 or 200 or 240 or Rate500;
    public const int Size = 40;
    public const uint Magic = 0x31494244; // DBI1
    public byte[] Encode()
    {
        byte[] bytes = new byte[Size];
        Encode(bytes);
        return bytes;
    }

    public void Encode(Span<byte> bytes)
    {
        if (bytes.Length != Size) throw new ArgumentException("Invalid local frame buffer size", nameof(bytes));
        if (Report.ButtonMask != 0) throw new InvalidDataException("Xbox Start/Menu is sent as a separate output command");
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, Magic);
        bytes[4] = GameButtonCommand == GameButtonCommand.None ? (byte)1 : (byte)4;
        bytes[5] = Armed ? (byte)1 : (byte)0;
        bytes[6] = (byte)GameButtonCommand;
        if (!ValidRate(RateHint, Armed && GameButtonCommand == GameButtonCommand.None))
            throw new InvalidDataException("Invalid movement rate");
        bytes[7] = RateHint;
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[8..], Sequence);
        BinaryPrimitives.WriteInt64LittleEndian(bytes[16..], SentTicks);
        BinaryPrimitives.WriteInt64LittleEndian(bytes[24..], DeadlineTicks);
        BinaryPrimitives.WriteInt16LittleEndian(bytes[32..], Report.Steering);
        bytes[34] = Report.Brake;
        bytes[35] = Report.Throttle;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[36..], Epoch);
    }
    public static InputFrame Decode(ReadOnlySpan<byte> b)
    {
        if (b.Length != Size || BinaryPrimitives.ReadUInt32LittleEndian(b) != Magic || !ValidRate(b[7], b[5] == 1) ||
            (b[4] == 1 ? b[5] > 1 || b[6] != 0 :
             b[4] != 4 || b[5] != 0 || b[6] is not (1 or 2) || b[32..36].IndexOfAnyExcept((byte)0) >= 0)) throw new InvalidDataException("Invalid local frame");
        return new(BinaryPrimitives.ReadUInt64LittleEndian(b[8..]), BinaryPrimitives.ReadInt64LittleEndian(b[16..]),
            BinaryPrimitives.ReadInt64LittleEndian(b[24..]), BinaryPrimitives.ReadUInt32LittleEndian(b[36..]), b[5] == 1,
            new(BinaryPrimitives.ReadInt16LittleEndian(b[32..]), b[34], b[35]), (GameButtonCommand)b[6]) { RateHint = b[7] };
    }
}

// Approved game-controller hold policy, shared by network admission and the independent output Host.
public static class InputTiming
{
    public const long SourceHoldUs = 200_000;
    public static long SourceHoldTicks(long frequency) => frequency / 5;
}

public enum LeaseState { Idle, Armed, Expired, Disconnected }

// All methods are called under one host lock; time is supplied for deterministic tests.
public sealed class InputLease(long frequency)
{
    private readonly long _duration = InputTiming.SourceHoldTicks(frequency); // 200 ms maximum; source deadlines remain absolute
    private ulong _sequence;
    private uint _epoch;
    private PadReport _report;
    private long _deadline;
    public LeaseState State { get; private set; } = LeaseState.Idle;
    public uint Epoch => _epoch;
    public ulong CurrentSequence => _sequence;
    public long DeadlineTicks => State == LeaseState.Armed ? _deadline : 0;
    public ulong LastAppliedSequence { get; private set; }

    public bool Accept(InputFrame frame, long now)
    {
        // Expire BEFORE accepting another frame: a new heartbeat cannot mask a stale lease.
        Sample(now);
        if (frame.GameButtonCommand != GameButtonCommand.None || frame.Report.ButtonMask != 0 || State == LeaseState.Disconnected || frame.Sequence <= _sequence || frame.Epoch == 0 ||
            frame.SentTicks < 0 || frame.SentTicks > now || frame.DeadlineTicks <= now ||
            frame.DeadlineTicks <= frame.SentTicks || frame.DeadlineTicks - frame.SentTicks > _duration ||
            frame.Report.Steering == short.MinValue) return false;
        if (!frame.Armed)
        {
            if (!frame.Report.IsNeutral || frame.Epoch < _epoch ||
                (State == LeaseState.Expired && frame.Epoch == _epoch)) return false;
            _epoch = frame.Epoch; _sequence = frame.Sequence; _report = default;
            State = LeaseState.Idle; return true;
        }
        if (frame.Epoch != _epoch || State == LeaseState.Expired) return false;
        _sequence = frame.Sequence; _report = frame.Report; _deadline = frame.DeadlineTicks;
        State = LeaseState.Armed; return true;
    }
    public PadReport Sample(long now)
    {
        if (State == LeaseState.Armed && now >= _deadline) { State = LeaseState.Expired; _report = default; }
        return State == LeaseState.Armed ? _report : default;
    }
    public void Submitted(ulong sequence) { if (sequence != 0) LastAppliedSequence = sequence; }
    public void Disconnect() { State = LeaseState.Disconnected; _report = default; }
}

public readonly record struct HostStatus(long CompletedTicks, ulong AppliedSequence, uint Epoch,
    PadReport Report, LeaseState State, bool RealDriver, bool ReadbackMatches)
{
    public ControllerVerification Verification { get; init; }
    public const int Size = 40;
    public byte[] Encode()
    {
        byte[] b = new byte[Size];
        Encode(b);
        return b;
    }
    public void Encode(Span<byte> b)
    {
        if (b.Length != Size) throw new ArgumentException("Invalid host status buffer", nameof(b));
        b.Clear();
        bool extended = (Report.ButtonMask & ~XboxButtons.Start) != 0;
        BinaryPrimitives.WriteUInt32LittleEndian(b, extended ? 0x35534244u : Report.Start ? 0x34534244u : 0x31534244u); // DBS4 carries Xbox Start/Menu.
        if (extended) BinaryPrimitives.WriteUInt16LittleEndian(b[32..], Report.ButtonMask);
        else b[32] = Report.Start ? (byte)1 : (byte)0;
        b[4] = (byte)State; b[5] = RealDriver ? (byte)1 : (byte)0; b[6] = ReadbackMatches ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt64LittleEndian(b[8..], CompletedTicks);
        BinaryPrimitives.WriteUInt64LittleEndian(b[16..], AppliedSequence);
        BinaryPrimitives.WriteUInt32LittleEndian(b[24..], Epoch);
        BinaryPrimitives.WriteInt16LittleEndian(b[28..], Report.Steering); b[30] = Report.Brake; b[31] = Report.Throttle;
    }
    public static HostStatus Decode(ReadOnlySpan<byte> b)
    {
        if (b.Length != Size) throw new InvalidDataException("Invalid host status");
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(b);
        bool extended = magic == 0x35534244;
        ushort mask = extended ? BinaryPrimitives.ReadUInt16LittleEndian(b[32..]) :
            magic == 0x34534244 ? XboxButtons.Start : (ushort)0;
        if ((extended ? !XboxButtons.Valid(mask) || (mask & ~XboxButtons.Start) == 0 :
            magic is not (0x31534244 or 0x34534244) || b[32] != (magic == 0x34534244 ? 1 : 0)) ||
            b[4] > 3 || b[5] > 1 || b[6] > 1 || b[7] != 0 || b[(extended ? 34 : 33)..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("Invalid host status");
        return new(BinaryPrimitives.ReadInt64LittleEndian(b[8..]), BinaryPrimitives.ReadUInt64LittleEndian(b[16..]),
            BinaryPrimitives.ReadUInt32LittleEndian(b[24..]), new PadReport(BinaryPrimitives.ReadInt16LittleEndian(b[28..]), b[30], b[31]).WithButtons(mask),
            (LeaseState)b[4], b[5] != 0, b[6] != 0);
    }
}
