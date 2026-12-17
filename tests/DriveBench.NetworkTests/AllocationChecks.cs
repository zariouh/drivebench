using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using DriveBench.Transport;

internal static class AllocationChecks
{
    private static void Check(bool pass, string description)
    {
        if (!pass) throw new InvalidOperationException("FAIL " + description);
        Console.WriteLine("PASS " + description);
    }

    internal static async Task Run()
    {
        WireContracts();
        await SlotReadiness();
        CheckScopedSource();
        await CheckRing(IPAddress.Loopback);
        await CheckRing(IPAddress.IPv6Loopback);
        await CheckPinnedPort(IPAddress.Loopback);
        await CheckPinnedPort(IPAddress.IPv6Loopback);
    }

    private static async Task SlotReadiness()
    {
        await using var host = new HostConnection();
        var slot = new OutputSlot();
        slot.Replace(host);
        for (int i = 0; i < 32; i++) { _ = slot.Ready; _ = slot.CanArm; }
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool readyOrArmed = false;
        for (int i = 0; i < 32; i++) readyOrArmed |= slot.Ready | slot.CanArm;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(!readyOrArmed && bytes == 0, $"64 installed Host readiness queries allocated {bytes} managed bytes");
        var owner = new FakeOutput { PermitArm = false };
        slot.Replace(owner);
        Check(slot.Ready && !slot.CanArm && !slot.Availability.CanArm, "readiness and neutral eligibility remain distinct");
        owner.PermitArm = true;
        Check(slot.CanArm && slot.Availability.CanArm, "eligibility follows the current owner");
        slot.Replace(null, "test retirement");
        Check(!slot.Ready && !slot.CanArm && slot.Availability.Reason == "test retirement", "detachment preserves reason and denies control");
    }

    private static void WireContracts()
    {
        byte[] vector = new byte[24];
        "Hi There"u8.CopyTo(vector);
        byte[] rfcKey = Enumerable.Repeat((byte)0x0b, 20).ToArray();
        Wire.Sign(vector, rfcKey, 8);
        Check(vector.AsSpan(8).SequenceEqual(Convert.FromHexString("B0344C61D8DB38535CA8AFCEAF0BF12B")),
            "RFC 4231 HMAC-SHA256 truncated to the existing 16-byte wire tag");

        byte[] key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        byte[] packet = new InputPacket(3, 33, 47, 775, 770, 4, 111, 55, 123, 200, 400).Encode(key);
        byte[] wrongKey = new byte[key.Length];
        Check(InputPacket.TryDecode(packet, key, out var parsed) && parsed.Sequence == 47 &&
            !InputPacket.TryDecode(packet, wrongKey, out _), "input authenticates only with its session key");
        packet[48] ^= 42;
        Check(!InputPacket.TryDecode(packet, key, out _), "modified input fails authentication");
        packet[48] ^= 42;

        var status = new byte[Wire.StatusSize];
        var expected = new byte[64];
        "DRC1"u8.CopyTo(expected);
        expected[4] = 1;
        expected[5] = 2;
        for (ulong value = 1; value <= 3; value++)
        {
            if (value == 1) Array.Fill(status, (byte)0xff);
            ushort flags = value == 2 ? (ushort)0 : (ushort)31;
            Wire.WriteStatus(status, value, value + 1, flags, value + 2, 21, 37, value + 3, key);
            BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(6), flags);
            BinaryPrimitives.WriteUInt64LittleEndian(expected.AsSpan(8), value);
            BinaryPrimitives.WriteUInt64LittleEndian(expected.AsSpan(16), value + 1);
            BinaryPrimitives.WriteUInt64LittleEndian(expected.AsSpan(24), value + 2);
            BinaryPrimitives.WriteInt64LittleEndian(expected.AsSpan(32), 21);
            BinaryPrimitives.WriteInt64LittleEndian(expected.AsSpan(40), 37);
            BinaryPrimitives.WriteInt64LittleEndian(expected.AsSpan(48), BinaryPrimitives.ReadInt64LittleEndian(status.AsSpan(48)));
            BinaryPrimitives.WriteUInt64LittleEndian(expected.AsSpan(56), value + 3);
            var expectedTag = HMACSHA256.HashData(key, expected);
            Check(status.AsSpan(0, 64).SequenceEqual(expected) && status.AsSpan(64).SequenceEqual(expectedTag.AsSpan(0, 16)),
                "reused status buffer replaces every byte and preserves the authenticated wire layout");
        }

        // Warm the synchronous APIs first. Count only this thread and these operations.
        for (int i = 0; i < 8; i++) EncodeAndVerify(status, packet, key);
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        bool valid = true;
        for (int i = 0; i < 16; i++) valid &= EncodeAndVerify(status, packet, key);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        Check(valid && allocated == 0, $"16 warmed synchronous status writes and input verifications allocated {allocated} managed bytes on this thread");
    }

    private static bool EncodeAndVerify(byte[] status, byte[] packet, byte[] key)
    {
        Wire.WriteStatus(status, 1, 2, 3, 4, 5, 6, 7, key);
        return InputPacket.TryDecode(packet, key, out _) && Wire.Authentic(status, key, 64);
    }

    private static void CheckScopedSource()
    {
        var expected = IPAddress.Parse("fe80::1234%12");
        var differentScope = IPAddress.Parse("fe80::1234%23");
        var differentAddress = IPAddress.Parse("fe80::1235%12");
        var serialized = new IPEndPoint(expected, 49174).Serialize();
        Check(DatagramSource.TryRead(serialized, out var parsed) && parsed.Port == 49174 &&
            (parsed with { Port = 0 }) == DatagramSource.ForAddress(expected) &&
            (parsed with { Port = 0 }) != DatagramSource.ForAddress(differentScope) &&
            (parsed with { Port = 0 }) != DatagramSource.ForAddress(differentAddress),
            "serialized USB link-local identity preserves both IPv6 address and scope");
        serialized.Size = 15;
        Check(!DatagramSource.TryRead(serialized, out _), "an incomplete socket address cannot become a valid peer");
    }

    private static async Task CheckRing(IPAddress loopback)
    {
        using var socket = new Socket(loopback.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(loopback, 0));
        using var first = new Socket(loopback.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        using var second = new Socket(loopback.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        first.Connect(socket.LocalEndPoint!);
        second.Connect(socket.LocalEndPoint!);
        ushort firstPort = (ushort)((IPEndPoint)first.LocalEndPoint!).Port;
        ushort secondPort = (ushort)((IPEndPoint)second.LocalEndPoint!).Port;
        using var release = new ManualResetEventSlim();
        int[] sizes = [InputPacket.Size, InputPacket.ButtonSize, DigitalPacket.Size];
        var observed = new (byte Id, DatagramSource Peer)[ReceiveWorker.Capacity + 2];
        int delivered = 0;
        Exception? failure = null;
        var worker = new ReceiveWorker(socket, (bytes, peer, _) =>
        {
            int index = delivered;
            if (bytes.Length != sizes[bytes[0] % sizes.Length] || bytes[^1] != bytes[0])
                throw new Exception("Mixed ingress payload or datagram size");
            observed[index] = (bytes[0], peer);
            Volatile.Write(ref delivered, index + 1);
            if (index == 0) release.Wait();
        }, message => failure = message);
        worker.Start();
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            byte[] datagram = new byte[InputPacket.Size];
            first.Send(datagram);
            await WaitUntil(() => Volatile.Read(ref delivered) == 1, deadline.Token);
            for (int i = 1; i <= ReceiveWorker.Capacity + 1; i++)
            {
                datagram = new byte[sizes[i % sizes.Length]];
                datagram[0] = datagram[^1] = (byte)i;
                ((i & 1) == 0 ? first : second).Send(datagram);
            }
            await WaitUntil(() => worker.Overflow == 1, deadline.Token);
            release.Set();
            await WaitUntil(() => Volatile.Read(ref delivered) == ReceiveWorker.Capacity + 1, deadline.Token);
            first.Send(new byte[600]);
            datagram = new byte[InputPacket.Size];
            datagram[0] = datagram[^1] = 99;
            second.Send(datagram);
            await WaitUntil(() => Volatile.Read(ref delivered) == observed.Length && worker.Invalid == 1, deadline.Token);
            var template = DatagramSource.ForAddress(loopback);
            for (int i = 0; i < observed.Length - 1; i++)
                Check(observed[i] == ((byte)i, template with { Port = (i & 1) == 0 ? firstPort : secondPort }),
                    $"{loopback.AddressFamily} ingress preserves sender and bytes for slot {i}");
            Check(observed[^1] == ((byte)99, template with { Port = secondPort }),
                $"{loopback.AddressFamily} ring wrap keeps correct sender after malformed and overflow traffic");
        }
        finally
        {
            release.Set();
            worker.Stop();
            await worker.Completion.WaitAsync(TimeSpan.FromSeconds(3));
        }
        Check(failure == null && !worker.ReaderAlive && !worker.ConsumerAlive, "idle receive unblocks and both workers retire");
    }

    private static async Task CheckPinnedPort(IPAddress loopback)
    {
        await using var receiver = new RemoteReceiver(new FakeOutput());
        receiver.Start(loopback, 0, 0);
        string token = receiver.OpenPairing(loopback)!.Value.Text.Split("token=")[1];
        await using var phone = await TestPhone.Connect(receiver, token, false, target: loopback);
        await phone.Wait(() => receiver.View.Sync && receiver.View.AcceptedSequence > 0 && phone.NeutralFeedback,
            "authenticated UDP endpoint pinned");
        using var unpinned = new Socket(loopback.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        unpinned.Connect(new IPEndPoint(loopback, receiver.InputPort));
        const ulong foreignSequence = 1_000_000;
        unpinned.Send(phone.EncodeNeutralProbeForTest(foreignSequence));
        ulong before = phone.SentInputSequence;
        await phone.Wait(() => receiver.View.AcceptedSequence >= before + 3, "pinned UDP sender still reaches admission");
        Check(receiver.View.AcceptedSequence < foreignSequence && receiver.View.ReceivedSequence < foreignSequence,
            $"{loopback.AddressFamily} valid session HMAC cannot move a session to a different UDP source port");
    }

    private static async Task WaitUntil(Func<bool> predicate, CancellationToken stop)
    {
        while (!predicate()) await Task.Delay(1, stop);
    }
}
