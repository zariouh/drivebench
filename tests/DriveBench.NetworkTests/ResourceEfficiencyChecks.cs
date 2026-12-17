using System.Buffers.Binary;
using System.Net;
using System.Text.Json;
using DriveBench.Transport;

internal static class ResourceEfficiencyChecks
{
    internal static async Task Run()
    {
        const string json = """{"type":"tick","pc1":19999999,"message":"escaped\n\u00E9"}""";
        byte[] frame = Frame(json);
        using var input = new MemoryStream(frame, writable: false);
        using var output = new CountingStream();
        var reader = new ControlFraming.Reader();
        using var writer = new ControlFraming.EstablishedWriter();
        var message = new { type = "tick", pc1 = 19999999, message = "escaped\né" };
        JsonElement Read()
        {
            input.Position = 0;
            return reader.ReadAsync(input, default).GetAwaiter().GetResult();
        }
        void Write()
        {
            output.SetLength(0);
            writer.WriteAsync(output, message, default).GetAwaiter().GetResult();
        }

        var original = Read();
        Write();
        if (output.Writes != 1 || original.GetProperty("message").GetString() != message.message ||
            !output.GetBuffer().AsSpan(0, checked((int)output.Length)).SequenceEqual(frame))
            throw new InvalidOperationException("Framing changed the control payload or its big-endian length.");

        using var partial = new FragmentedStream(frame);
        long start = MonoClock.Us;
        if ((await reader.ReadAsync(partial, default, timestamp: true)).GetProperty("pc1").GetInt64() != message.pc1 ||
            reader.ReceivedUs < start || reader.ReceivedUs > MonoClock.Us)
            throw new InvalidOperationException("Framing lost data on a partial asynchronous read.");
        await Reject<InvalidDataException>([0x10, 1]);
        await Reject<InvalidDataException>([0, 1, 0]);
        await Reject<EndOfStreamException>([0, 2, (byte)'{']);
        await Reject<JsonException>(Frame("{!"));
        await Reject<JsonException>(Frame(new string('[', 9) + new string(']', 9)));
        await Reject<OperationCanceledException>(frame, new CancellationToken(true));
        using var shorter = new MemoryStream(Frame("""{"type":"ack"}"""));
        var next = await reader.ReadAsync(shorter, default);
        if (original.GetProperty("message").GetString() != message.message || next.GetProperty("type").GetString() != "ack")
            throw new InvalidOperationException("Reusing the buffer changed a previously parsed control record.");
        output.SetLength(0);
        await writer.WriteAsync(output, new { type = "ack" }, default);
        if (!output.GetBuffer().AsSpan(0, checked((int)output.Length)).SequenceEqual(Frame("""{"type":"ack"}""")))
            throw new InvalidOperationException("A short control record retained data from its predecessor.");
        using var tooLong = new MemoryStream();
        try
        {
            await writer.WriteAsync(tooLong, new { type = "ack", reason = new string('x', ControlFraming.Maximum) }, default);
            throw new InvalidOperationException("Oversized outgoing control record accepted.");
        }
        catch (InvalidDataException) when (tooLong.Length == 0) { }
        Write(); // A failed encoding must leave the next write usable.

        await using var host = new HostConnection();
        var slot = new OutputSlot();
        var fixture = IPAddress.Parse("127.0.0.1");
        await using var receiver = new RemoteReceiver(slot);
        receiver.Start(fixture, 0, 0);
        Report("read-control-frame", () => _ = Read());
        Report("write-control-frame", Write, requireZero: true);
        Report("uninstalled-slot-availability", () => _ = slot.Availability, requireZero: true);
        slot.Replace(host);
        Report("installed-slot-availability", () => _ = slot.Availability, requireZero: true);
        Report("installed-slot-boolean-readiness", () => { _ = slot.Ready; _ = slot.CanArm; }, requireZero: true);
        Report("disconnected-view", () => _ = receiver.View, requireZero: true);
        var view = receiver.ReadView(out var availability);
        if (view.Connected || view.Message != availability.Reason || availability.Ready || availability.CanArm)
            throw new InvalidOperationException("The view and availability must agree while the installed Host is starting.");
        Report("listening-endpoint", () => _ = receiver.ListeningEndpoint);
    }

    private static byte[] Frame(string json)
    {
        byte[] payload = System.Text.Encoding.UTF8.GetBytes(json);
        byte[] frame = new byte[payload.Length + 2];
        BinaryPrimitives.WriteUInt16BigEndian(frame, checked((ushort)payload.Length));
        payload.CopyTo(frame, 2);
        return frame;
    }

    private static async Task Reject<T>(byte[] bytes, CancellationToken token = default) where T : Exception
    {
        using var input = new MemoryStream(bytes, writable: false);
        try { await ControlFraming.ReadAsync(input, token); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name} from control read.");
    }

    private static void Report(string operation, Action run, bool requireZero = false)
    {
        for (int i = 0; i < 16; ++i) run();
        long before = GC.GetAllocatedBytesForCurrentThread();
        const int calls = 32;
        for (int i = 0; i < calls; ++i) run();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"{operation} calls={calls} B={bytes} B_per_call={bytes / (double)calls:F1}");
        if (requireZero && bytes != 0) throw new InvalidOperationException($"{operation} allocated on the calling thread.");
    }

    private sealed class CountingStream() : MemoryStream(512)
    {
        internal int Writes;
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken token = default)
        {
            Writes++;
            return base.WriteAsync(data, token);
        }
    }

    private sealed class FragmentedStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            return await base.ReadAsync(buffer[..Math.Min(buffer.Length, 1)], cancellationToken);
        }
    }
}
