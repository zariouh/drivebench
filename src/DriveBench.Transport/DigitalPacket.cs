using System.Buffers.Binary;
using DriveBench.Core;

namespace DriveBench.Transport;

// Borrowed only during synchronous admission, after the full packet HMAC has been verified.
internal readonly ref struct DigitalPacket
{
    private readonly ReadOnlySpan<byte> bytes;
    internal DigitalPacket(ReadOnlySpan<byte> source) => bytes = source;
    internal const int Size = 180;
    internal ushort Held => BinaryPrimitives.ReadUInt16LittleEndian(bytes[72..]);
    internal ushort Age => BinaryPrimitives.ReadUInt16LittleEndian(bytes[74..]);
    internal uint Generation => BinaryPrimitives.ReadUInt32LittleEndian(bytes[76..]);
    internal ushort Tap(int i) => BinaryPrimitives.ReadUInt16LittleEndian(bytes[(80 + i * 2)..]);
    internal uint Contact(int i) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[(108 + i * 4)..]);

    internal bool Valid(InputPacket p)
    {
        int active = Held;
        if ((Held & XboxButtons.Start) != 0 || Age != ushort.MaxValue && (Age >= 50_000 || Age >= p.SentUs))
            return false;
        for (int i = 0; i < XboxButtons.Count; i++)
        {
            if ((Held & XboxButtons.Bit(i)) != 0 && (Contact(i) & 1) == 0) return false;
            ushort age = Tap(i);
            if (age == ushort.MaxValue) continue;
            int bit = XboxButtons.Bit(i);
            if (age >= 40_000 || age >= p.SentUs || (Held & bit) != 0) return false;
            active |= bit;
        }
        return active == 0 || (XboxButtons.Valid(active) && Age != ushort.MaxValue &&
            p.Interactive && !p.Stop && !p.Suspend && !p.PostureProof &&
            (p.Armed || active == XboxButtons.Start));
    }
}
