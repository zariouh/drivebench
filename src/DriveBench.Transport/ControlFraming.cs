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

        internal readonly record struct IdleReply(long Phone2, long Phone3, long Request, string Command);
        internal IdleReply? Idle { get; private set; }

        // One sequential TLS owner. Only canonical replies for commands already
        // processed may skip the DOM. New commands and extensions use the original parser.
        internal static bool TryIdle(ReadOnlySpan<byte> bytes, long acknowledged, out IdleReply result)
        {
            result = default;
            var json = new Utf8JsonReader(bytes, new JsonReaderOptions { MaxDepth = 8 });
            if (!json.Read() || json.TokenType != JsonTokenType.StartObject ||
                !Number(ref json,"phone2"u8,out long phone2) ||
                !Number(ref json,"phone3"u8,out long phone3) ||
                !Property(ref json,"command"u8) || json.TokenType != JsonTokenType.String) return false;
            string? command = json.ValueTextEquals("arm"u8) ? "arm" :
                json.ValueTextEquals("none"u8) ? "none" :
                json.ValueTextEquals("stop"u8) ? "stop" :
                json.ValueTextEquals("suspend"u8) ? "suspend" :
                json.ValueTextEquals("posture-arm"u8) ? "posture-arm" :
                json.ValueTextEquals("posture-stop"u8) ? "posture-stop" : null;
            if (command == null || !Number(ref json,"request"u8,out long request) || request > acknowledged ||
                !Property(ref json,"gyro"u8) || json.TokenType is not (JsonTokenType.True or JsonTokenType.False) ||
                !Number(ref json,"epoch"u8,out _) ||
                !json.Read() || json.TokenType != JsonTokenType.EndObject || json.Read()) return false;
            result = new(phone2,phone3,request,command);
            return true;

            static bool Property(ref Utf8JsonReader r,ReadOnlySpan<byte> key) =>
                r.Read() && r.TokenType == JsonTokenType.PropertyName && r.ValueTextEquals(key) && r.Read();
            static bool Number(ref Utf8JsonReader r,ReadOnlySpan<byte> key,out long value)
            {
                value = 0;
                return Property(ref r,key) && r.TokenType == JsonTokenType.Number && r.TryGetInt64(out value);
            }
        }

        internal async ValueTask<JsonElement> ReadAsync(Stream stream, CancellationToken token,
            bool timestamp = false, long? acknowledged = null)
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
#if DB11
                using var parse=timestamp ? RemoteReceiver.Measure("tls-parse") : default;
#endif
                Idle = null;
                if (acknowledged is long last && TryIdle(_payload.AsSpan(0,length),last,out var idle))
                {
                    Idle = idle;
                    return default;
                }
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
#if DB11
                using (RemoteReceiver.Measure("tls-encode"))
#endif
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
