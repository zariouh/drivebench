using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace DriveBench.Core;

[JsonConverter(typeof(JsonStringEnumConverter<VerificationKind>))]
public enum VerificationKind : byte
{
    Unknown, DryRun, PlayerIndexPending, InvalidPlayerIndex, ReadUnavailable, Match, Mismatch
}

public readonly record struct ObservedController(ushort Buttons, byte Brake, byte Throttle,
    short LeftX, short LeftY, short RightX, short RightY, uint PacketNumber)
{
    public bool Matches(PadReport expected) => Buttons == expected.ButtonMask && Brake == expected.Brake &&
        Throttle == expected.Throttle && LeftX == expected.Steering && LeftY == 0 && RightX == 0 && RightY == 0;
}

/// <summary>Observation of the exact report submitted immediately before the read.</summary>
public readonly record struct ControllerVerification(VerificationKind Kind, int PlayerIndex = -1, int Error = 0,
    ObservedController? Observed = null, long SinceTicks = 0, long DurationTicks = 0)
{
    internal const int Size = 40;

    public static ControllerVerification Read(int index, PadReport report,
        Func<int, (int Error, ObservedController State)> read)
    {
        if (index == -1) return new(VerificationKind.PlayerIndexPending);
        if (index is < 0 or > 3) return new(VerificationKind.InvalidPlayerIndex, Error: index);
        try
        {
            var (error, state) = read(index);
            if (error != 0) return new(VerificationKind.ReadUnavailable, index, error);
            return new(state.Matches(report) ? VerificationKind.Match : VerificationKind.Mismatch, index, Observed: state);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or ExternalException)
        {
            return new(VerificationKind.ReadUnavailable, index, error.HResult);
        }
    }

    internal void Encode(Span<byte> bytes)
    {
        bytes.Clear();
        bytes[0] = (byte)Kind;
        bytes[1] = PlayerIndex is >= 0 and <= 3 && Kind != VerificationKind.Unknown ? (byte)(PlayerIndex + 1) : (byte)0;
        BinaryPrimitives.WriteInt32LittleEndian(bytes[4..], Error);
        BinaryPrimitives.WriteInt64LittleEndian(bytes[8..], SinceTicks);
        if (Observed is { } value)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes[16..], value.Buttons);
            bytes[18] = value.Brake;
            bytes[19] = value.Throttle;
            BinaryPrimitives.WriteInt16LittleEndian(bytes[20..], value.LeftX);
            BinaryPrimitives.WriteInt16LittleEndian(bytes[22..], value.LeftY);
            BinaryPrimitives.WriteInt16LittleEndian(bytes[24..], value.RightX);
            BinaryPrimitives.WriteInt16LittleEndian(bytes[26..], value.RightY);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes[28..], value.PacketNumber);
        }
        BinaryPrimitives.WriteInt64LittleEndian(bytes[32..], DurationTicks);
    }

    internal static ControllerVerification Decode(ReadOnlySpan<byte> bytes)
    {
        var kind = (VerificationKind)bytes[0];
        if (kind == VerificationKind.Unknown || kind > VerificationKind.Mismatch || bytes[1] > 4)
            return default;
        ObservedController? observed = kind is VerificationKind.Match or VerificationKind.Mismatch
            ? new(BinaryPrimitives.ReadUInt16LittleEndian(bytes[16..]), bytes[18], bytes[19],
                BinaryPrimitives.ReadInt16LittleEndian(bytes[20..]), BinaryPrimitives.ReadInt16LittleEndian(bytes[22..]),
                BinaryPrimitives.ReadInt16LittleEndian(bytes[24..]), BinaryPrimitives.ReadInt16LittleEndian(bytes[26..]),
                BinaryPrimitives.ReadUInt32LittleEndian(bytes[28..]))
            : null;
        return new(kind, bytes[1] - 1, BinaryPrimitives.ReadInt32LittleEndian(bytes[4..]), observed,
            BinaryPrimitives.ReadInt64LittleEndian(bytes[8..]), BinaryPrimitives.ReadInt64LittleEndian(bytes[32..]));
    }
}
