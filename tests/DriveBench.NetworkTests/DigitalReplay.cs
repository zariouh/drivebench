using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using DriveBench.Transport;

// One authenticated loopback session. Only the phone and backend are simulated.
internal static class DigitalReplay
{
    internal static async Task Run(string host)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        await using var bridge = new HostConnection();
        await bridge.StartAsync(host, false, timeout.Token);
        while (!bridge.CanArm) await Task.Delay(5, timeout.Token);
        var slot = new OutputSlot();
        await using var receiver = new RemoteReceiver(slot);
        receiver.InstallOutput(bridge);
        await bridge.WaitForStartupNeutralAsync(() => receiver.View.Armed, timeout.Token);
        receiver.Start(IPAddress.Loopback, 0, 0);
        await using var phone = await TestPhone.Connect(receiver,
            receiver.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1], false,
            buttonVersion: 2, automatic: true, dedicatedInput: true, digital: true);
        if (!phone.Digital) throw new Exception("V5 negotiation");
        phone.AutoActivate = true;
        await phone.Wait(() => phone.Armed && receiver.View.Armed, "activation");
        phone.Throttle = 24000;
        phone.Steering = 4500;
        await phone.Wait(() => bridge.Status.Report.Throttle > 0, "movement");
        var first = phone.SentInputSequence;
        var watch = Stopwatch.StartNew();
        long simultaneous = 0, menu = 0;
        phone.ReplayDigital = (stamp, bytes) =>
        {
            long ms = watch.ElapsedMilliseconds;
            if (ms < 3000 || ms is >= 19000 and < 23000 || ms >= 29000) return false;
            bytes[76] = ms >= 23000 ? (byte)2 : ms >= 14000 ? (byte)1 : (byte)0;
            bytes[140] = ms switch { < 5000 => 0, < 9000 => 1, < 12000 => 2, < 14000 => 3, _ => 4 };
            if ((bytes[140] & 1) != 0) bytes[73] = 1;
            if (ms >= 6500)
            {
                if (simultaneous == 0) simultaneous = stamp;
                if (stamp - simultaneous < 40000)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(84), (ushort)(stamp - simultaneous));
                    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(106), (ushort)(stamp - simultaneous));
                }
            }
            if (ms >= 25000)
            {
                if (menu == 0) menu = stamp;
                if (stamp - menu < 40000)
                    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(88), (ushort)(stamp - menu));
            }
            return true;
        };
        var transitions = new List<int>();
        int interruptions = 0, hornChanges = 0, previousSteering = 0;
        ulong last = 0;
        long lastAdvance = 0, longest = 0;
        while (watch.ElapsedMilliseconds < 32000)
        {
            long ms = watch.ElapsedMilliseconds;
            phone.Steering = (short)(4500 + ms % 1000 * 4);
            var report = bridge.ReadPreviewStatus()?.Report ?? bridge.Status.Report;
            int buttons = report.ButtonMask;
            if (transitions.Count == 0 || transitions[^1] != buttons)
            {
                transitions.Add(buttons);
                Console.WriteLine($"edge ms={ms} mask={buttons:x4} steer={report.Steering} throttle={report.Throttle}");
            }
            if (!phone.Armed || !bridge.Ready || report.Throttle == 0 || report.Steering == 0) interruptions++;
            if ((buttons & 256) != 0 && report.Steering != previousSteering) hornChanges++;
            previousSteering = report.Steering;
            ulong applied = bridge.AppliedNetworkSequence;
            if (last != applied)
            {
                longest = Math.Max(longest, ms - lastAdvance);
                lastAdvance = ms;
                last = applied;
            }
            await Task.Delay(5, timeout.Token);
        }
        var end = receiver.View;
        Console.WriteLine($"replay ms={watch.ElapsedMilliseconds} sent={phone.SentInputSequence-first} acceptedThrough={end.AcceptedSequence} appliedThrough={end.AppliedSequence} interruptedSamples={interruptions} steeringChangesDuringHorn={hornChanges} maxObservedProgressGapMs={longest}");
        Console.WriteLine(receiver.ReceiveTimingReport);
        phone.AutoActivate = false;
        phone.Stop();
        await phone.Wait(() => !phone.Armed && bridge.Status.Report.IsNeutral, "neutral");
        receiver.SaveCompactTiming();
        if (!transitions.SequenceEqual(new[] {0,256,0x8104,256,0,256,0,16,0}) ||
            interruptions != 0 || hornChanges < 2 || !end.Armed || end.AppliedSequence <= first)
            throw new Exception("Inspect replay evidence");
        Console.WriteLine("PASS replay including neutral");
    }
}
