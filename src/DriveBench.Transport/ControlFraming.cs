using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace DriveBench.Transport;

public static class ControlFraming
{
    public const int Maximum = 4096;
    private static readonly JsonSerializerOptions ReadOptions = new() { MaxDepth = 8 };

    public static Task<JsonElement> ReadAsync(Stream stream, CancellationToken token) =>
        new Reader().ReadAsync(stream, token).AsTask();

    // Handshake only. Submit the prefix and payload together to SslStream.
    public static async Task WriteAsync(Stream stream, object value, CancellationToken token)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(value);
        byte[]? frame = null;
        try
        {
            if (payload.Length > Maximum) throw new InvalidDataException("Control record too large");
            frame = ArrayPool<byte>.Shared.Rent(payload.Length + 2);
            BinaryPrimitives.WriteUInt16BigEndian(frame, (ushort)payload.Length);
            payload.CopyTo(frame, 2);
            await stream.WriteAsync(frame.AsMemory(0, payload.Length + 2), token);
            await stream.FlushAsync(token);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(payload);
            if (frame != null)
            {
                CryptographicOperations.ZeroMemory(frame.AsSpan(0, payload.Length + 2));
                ArrayPool<byte>.Shared.Return(frame);
            }
        }
    }

    // Owned by one sequential TLS worker. Deserializing a JsonElement detaches
    // it from the supplied UTF-8, including while the next read reuses storage.
    internal sealed class Reader
    {
        private readonly byte[] _header = new byte[2];
        private byte[] _payload = [];
        internal long ReceivedUs { get; private set; }

        internal async ValueTask<JsonElement> ReadAsync(Stream stream, CancellationToken token, bool timestamp = false)
        {
            await stream.ReadExactlyAsync(_header, token);
            int length = BinaryPrimitives.ReadUInt16BigEndian(_header);
            if (length is < 2 or > Maximum) throw new InvalidDataException("Invalid control record size");
            if (_payload.Length < length) _payload = new byte[Math.Max(256, (int)BitOperations.RoundUpToPowerOf2((uint)length))];
            try
            {
                await stream.ReadExactlyAsync(_payload.AsMemory(0, length), token);
                // Complete decrypted frame, before parsing and the caller's continuation.
                if (timestamp) ReceivedUs = MonoClock.Us;
                return JsonSerializer.Deserialize<JsonElement>(_payload.AsSpan(0, length), ReadOptions);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(_payload.AsSpan(0, length));
            }
        }
    }

    // Used for recurring tick and ACK messages only. Enrollment and key material
    // use the separate handshake encoder. The worker awaits TLS writes and flush
    // before reusing the frame.
    internal sealed class EstablishedWriter : IDisposable
    {
        private readonly ArrayBufferWriter<byte> _frame = new(258);
        private readonly Utf8JsonWriter _json;

        internal EstablishedWriter() => _json = new Utf8JsonWriter(_frame);

        internal async ValueTask WriteAsync(Stream stream, object value, CancellationToken token)
        {
            _frame.Advance(2); // reserve the length prefix in the same TLS write
            _json.Reset(_frame);
            try
            {
                JsonSerializer.Serialize(_json, value);
                int length = _frame.WrittenCount - 2;
                if (length > Maximum) throw new InvalidDataException("Control record too large");
                // The writer exclusively owns this memory, including after JSON growth.
                var frame = MemoryMarshal.AsMemory(_frame.WrittenMemory);
                BinaryPrimitives.WriteUInt16BigEndian(frame.Span, (ushort)length);
                await stream.WriteAsync(frame, token);
                await stream.FlushAsync(token);
            }
            finally
            {
                _frame.Clear();
            }
        }

        public void Dispose() => _json.Dispose();
    }
}
