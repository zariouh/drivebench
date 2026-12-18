using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using DriveBench.Core;
using DriveBench.Transport;

internal static class DecisionTimeChecks
{
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }

    // Hold the next getter across a measured boundary. There is no background
    // phone traffic: each packet is acknowledged before the next operation.
    private sealed class Output : IOutputOwner
    {
        public bool Ready => true;
        public bool SupportsDigital => true;
        public HostStatus Status => default;
        public ulong AppliedNetworkSequence { get; private set; }
        public byte Rate;
        public void PublishAtRate(byte rate, DigitalFrame? update, PadReport report, long deadline, ulong sequence, ulong session, long admitted)
        {
            Rate = rate;
            if (update == null) Publish(report, deadline, sequence);
            else PublishDigital(update, report, deadline, sequence, session, admitted);
        }
        public long Deadline;
        public ushort Held;
        public long BlockFrom;
        public volatile int DelayUs;
        public volatile bool Permit = true;
        public bool CanArm
        {
            get
            {
                if (DelayUs != 0)
                {
                    long start = MonoClock.Us;
                    long remaining = BlockFrom + DelayUs - start;
                    Check(remaining > 0, "missed readiness barrier");
                    while (remaining > 0)
                    {
                        Thread.Sleep((int)((remaining + 999) / 1000));
                        remaining = BlockFrom + DelayUs - MonoClock.Us;
                    }
                    Console.WriteLine($"readiness age us {start - BlockFrom} -> {MonoClock.Us - BlockFrom}");
                    DelayUs = 0;
                }
                return Permit;
            }
        }
        public void Publish(PadReport report, long deadline, ulong sequence)
        {
            AppliedNetworkSequence = sequence;
            Deadline = deadline;
        }
        public void PublishDigital(DigitalFrame update, PadReport report, long deadline, ulong sequence, ulong session, long admitted)
        {
            if (sequence != 0) Publish(report, deadline, sequence);
            Held = update.Held;
        }
        public void Disarm() { AppliedNetworkSequence = 0; Held = 0; }
    }

    internal static async Task Run()
    {
        const long now = 1_000_000;
        foreach (int delta in new[] { -1, 0, 1 })
        {
            var a = new Admission();
            Check(a.Clock.Observe(now, now, now, now), "1 ms uncertainty");
            long sent = now - 39_000 - delta;
            Check(a.Accept(new(2, 7, 1, sent, sent, 1, 0, 0, 0, 0, 0), 7, now, out _) == (delta <= 0), "40 ms movement");
            Check((a.Clock.FreshUntil(sent, now) > 0) == (delta < 0), "40 ms tap");
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        var output = new Output();
        await using var receiver = new RemoteReceiver(output);
        receiver.Start(IPAddress.Loopback, 0, 0);
        string invitation = receiver.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, receiver.ControlPort, token);
        tcp.NoDelay = true;
        string pin = receiver.Fingerprint;
        using var tls = new SslStream(tcp.GetStream(), false, (_, cert, _, _) => cert != null &&
            Convert.ToHexString(SHA256.HashData(cert.GetRawCertData())).Equals(pin, StringComparison.OrdinalIgnoreCase));
        await tls.AuthenticateAsClientAsync("DriveBench-test");
        await ControlFraming.WriteAsync(tls, new { v = 1, recovery = 4, token = invitation, resume = false,
            name = "Decision test", automaticControls = 1, gameButton = 2, digitalButtons = 1 }, token);
        var welcome = await ControlFraming.ReadAsync(tls, token);
        Check(welcome.GetProperty("movementRateHints").GetInt32() == 1, "missing rate support");
        Check(welcome.GetProperty("movementRateMax").GetInt32() == 500, "missing 500 Hz support");
        byte[] key = Convert.FromBase64String(welcome.GetProperty("inputKey").GetString()!);
        byte[] status = Convert.FromBase64String(welcome.GetProperty("statusKey").GetString()!);
        ulong id = welcome.GetProperty("session").GetUInt64();
        using var udp = new UdpClient();
        udp.Connect(IPAddress.Loopback, receiver.InputPort);

        async Task<JsonElement> Reply(long phone2, int request)
        {
            await ControlFraming.WriteAsync(tls, new { phone2, phone3 = MonoClock.Us, request,
                command = request == 0 ? "none" : "arm", gyro = false, epoch = 1 }, token);
            return await ControlFraming.ReadAsync(tls, token);
        }
        async Task<long> Send(ulong sequence, bool armed, bool digital, int waitUs, int ageUs, bool accepted)
        {
            long stamp = MonoClock.Us - ageUs;
            var packet = new InputPacket(armed ? (ushort)67 : (ushort)2, id, sequence, stamp, stamp,
                armed ? 2u : 1u, armed ? (short)900 : (short)0, 0, 0, 0, 0, true) { RateHint = sequence switch { 4 => 165, 7 => 200, 8 or 9 => InputFrame.Rate500, _ => 0 } };
            var bytes = packet.Encode(key);
            if (digital)
            {
                Array.Resize(ref bytes, DigitalPacket.Size);
                bytes.AsSpan(72).Clear();
                bytes[4] = 5;
                bytes[73] = 1; // held bit 8
                bytes[140] = 1; // first contact
                bytes.AsSpan(80, 28).Fill(255);
                Wire.Sign(bytes, key, 164);
            }
            output.BlockFrom = stamp;
            output.DelayUs = waitUs;
            udp.Send(bytes);
            var reply = (await udp.ReceiveAsync(token)).Buffer;
            Check(Wire.Authentic(reply, status, 64) && BinaryPrimitives.ReadUInt64LittleEndian(reply.AsSpan(24)) == sequence &&
                BinaryPrimitives.ReadInt64LittleEndian(reply.AsSpan(32)) == stamp, "original authenticated echo");
            Check(output.DelayUs == 0 && ((reply[6] & 32) == 0) == accepted, $"admission sequence {sequence}");
            return stamp;
        }

        for (int i = 1; ; i++)
        {
            await ControlFraming.ReadAsync(tls, token);
            if ((await Reply(MonoClock.Us, 0)).GetProperty("sync").GetBoolean())
            {
                Check(i >= 8, "premature synchronization");
                break;
            }
        }
        for (int request = 1; request <= 3; request++)
        {
            await ControlFraming.ReadAsync(tls, token);
            long phone2 = MonoClock.Us;
            await Send((ulong)request, false, false, 0, 0, true);
            output.Permit = request != 2;
            output.BlockFrom = MonoClock.Us;
            output.DelayUs = request == 1 ? 105_000 : 0;
            var grant = await Reply(phone2, request);
            Check(grant.GetProperty("armed").GetBoolean() == (request == 3), $"neutral age and readiness {request}");
        }
        long first = await Send(4, true, false, 0, 0, true);
        Check(output.Rate == 165 && output.AppliedNetworkSequence == 4 && output.Deadline <= first + InputTiming.SourceHoldUs, "V4 deadline");
        await Send(5, true, false, 50_000, 0, false);
        await Send(6, true, false, 0, 55_000, false);
        Check(output.AppliedNetworkSequence == 4, "expired V4 publication");
        await Send(7, true, false, 0, 2_000, true);
        await Send(8, true, true, 50_000, 0, false);
        Check(output.Rate == 200 && output.AppliedNetworkSequence == 7 && output.Held == 0, "expired V5 movement or horn");
        await Send(9, true, true, 0, 0, true);
        Check(output.Rate == InputFrame.Rate500 && output.AppliedNetworkSequence == 9 && output.Held == 256, "fresh V5 after rejection");
        Console.WriteLine("PASS decision time, activation, authenticated V4/V5 and absolute deadlines");
    }
}
