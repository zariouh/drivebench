using System.Buffers.Binary;
using System.Diagnostics;

namespace DriveBench.Core;

public static class XboxButtons
{
    public const ushort All = 0xf3ff, Start = 0x10;
    public const int Count = 14;
    public static ushort Bit(int i) => (ushort)(1 << (i < 10 ? i : i + 2));
    public static bool Valid(int mask) => (mask & ~All) == 0 && (mask & 3) != 3 && (mask & 12) != 12;
}

// Writer and reader each own one instance. No reference escapes into a pending report.
public sealed class DigitalFrame
{
    public const int Size = 176;
    public ulong Revision;
    public long HoldUntil;
    public ushort Held, Pulses, Cancel, Begins;
    public readonly long[] Until = new long[XboxButtons.Count];

    public void Reset()
    {
        Held = Pulses = Cancel = Begins = 0;
        HoldUntil = 0;
        Array.Clear(Until);
    }

    public static bool Extended(ReadOnlySpan<byte> header, bool negotiated)
    {
        if (header.Length != InputFrame.Size || BinaryPrimitives.ReadUInt32LittleEndian(header) != InputFrame.Magic)
            throw new InvalidDataException("Invalid frame header");
        if (header[4] != 5) return false;
        if (!negotiated || !InputFrame.ValidRate(header[7], header[5] == 1) || header[6] is not (3 or 4) ||
            header[5] != (header[6] == 3 ? 1 : 0))
            throw new InvalidDataException("Unexpected digital frame");
        return true;
    }

    public void Encode(Span<byte> bytes, InputFrame frame)
    {
        if (bytes.Length != Size || frame.GameButtonCommand != GameButtonCommand.None ||
            !frame.Armed && !frame.Report.IsNeutral) throw new InvalidDataException("Invalid digital envelope");
        frame.Encode(bytes[..InputFrame.Size]);
        bytes[4] = 5;
        bytes[6] = frame.Armed ? (byte)3 : (byte)4;
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[40..], Revision);
        BinaryPrimitives.WriteInt64LittleEndian(bytes[48..], HoldUntil);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[56..], Held);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[58..], Pulses);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[60..], Cancel);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[62..], Begins);
        for (int i = 0; i < Until.Length; i++)
            BinaryPrimitives.WriteInt64LittleEndian(bytes[(64 + 8 * i)..], Until[i]);
    }

    public InputFrame Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != Size || !Extended(bytes[..40], true)) throw new InvalidDataException("Digital frame length");
        Span<byte> header = stackalloc byte[InputFrame.Size];
        bytes[..40].CopyTo(header);
        header[4] = 1;
        header[6] = 0;
        var frame = InputFrame.Decode(header);
        Revision = BinaryPrimitives.ReadUInt64LittleEndian(bytes[40..]);
        HoldUntil = BinaryPrimitives.ReadInt64LittleEndian(bytes[48..]);
        Held = BinaryPrimitives.ReadUInt16LittleEndian(bytes[56..]);
        Pulses = BinaryPrimitives.ReadUInt16LittleEndian(bytes[58..]);
        Cancel = BinaryPrimitives.ReadUInt16LittleEndian(bytes[60..]);
        Begins = BinaryPrimitives.ReadUInt16LittleEndian(bytes[62..]);
        if (Revision == 0 || frame.Sequence == 0 || frame.Epoch == 0 || frame.SentTicks < 0 ||
            frame.DeadlineTicks <= frame.SentTicks || frame.Report.Steering == short.MinValue ||
            !frame.Armed && (!frame.Report.IsNeutral || frame.DeadlineTicks - frame.SentTicks > Stopwatch.Frequency / 10) ||
            !XboxButtons.Valid(Held | Pulses) ||
            (Cancel & ~XboxButtons.All) != 0 || (Begins & ~Held) != 0 || (Held & (Pulses | XboxButtons.Start)) != 0 ||
            (Held == 0 ? HoldUntil != 0 : HoldUntil <= 0 || HoldUntil - frame.SentTicks > Stopwatch.Frequency / 20))
            throw new InvalidDataException("Invalid digital state");
        for (int i = 0; i < Until.Length; i++)
        {
            long end = Until[i] = BinaryPrimitives.ReadInt64LittleEndian(bytes[(64 + 8 * i)..]);
            if ((Pulses & XboxButtons.Bit(i)) == 0 ? end != 0 : end <= 0 || end - frame.SentTicks > Stopwatch.Frequency / 25)
                throw new InvalidDataException("Invalid pulse deadline");
        }
        return frame;
    }
}
