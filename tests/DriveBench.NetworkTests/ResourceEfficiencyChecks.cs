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
        using var output = new MemoryStream(512);
        var message = new { type = "tick", pc1 = 19999999, message = "escaped\né" };
        JsonElement Read()
        {
            input.Position = 0;
            return ControlFraming.ReadAsync(input, default).GetAwaiter().GetResult();
        }
        void Write()
        {
            output.SetLength(0);
            ControlFraming.WriteAsync(output, message, default).GetAwaiter().GetResult();
        }

        var original = Read();
        Write();
        if (original.GetProperty("message").GetString() != message.message ||
            !output.GetBuffer().AsSpan(0, checked((int)output.Length)).SequenceEqual(frame))
            throw new InvalidOperationException("Framing changed the control payload or its big-endian length.");

        using var partial = new FragmentedStream(frame);
        if ((await ControlFraming.ReadAsync(partial, default)).GetProperty("pc1").GetInt64() != message.pc1)
            throw new InvalidOperationException("Framing lost data on a partial asynchronous read.");
        await Reject<InvalidDataException>([0x10, 1]);
        await Reject<InvalidDataException>([0, 1, 0]);
        await Reject<EndOfStreamException>([0, 2, (byte)'{']);
        await Reject<JsonException>(Frame("{!"));
        await Reject<JsonException>(Frame(new string('[', 9) + new string(']', 9)));
        await Reject<OperationCanceledException>(frame, new CancellationToken(true));

        await using var host = new HostConnection();
        var slot = new OutputSlot();
        var fixture = IPAddress.Parse("127.0.0.1");
        await using var receiver = new RemoteReceiver(slot);
        receiver.Start(fixture, 0, 0);
        Report("read-control-frame", () => _ = Read());
        Report("write-control-frame", Write);
        Report("uninstalled-slot-availability", () => _ = slot.Availability);
        slot.Replace(host);
        Report("installed-slot-availability", () => _ = slot.Availability);
        Report("installed-slot-boolean-readiness", () => { _ = slot.Ready; _ = slot.CanArm; });
        Report("disconnected-view", () => _ = receiver.View);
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

    private static void Report(string operation, Action run)
    {
        for (int i = 0; i < 16; ++i) run();
        long before = GC.GetAllocatedBytesForCurrentThread();
        const int calls = 32;
        for (int i = 0; i < calls; ++i) run();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"{operation} calls={calls} B={bytes} B_per_call={bytes / (double)calls:F1}");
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
