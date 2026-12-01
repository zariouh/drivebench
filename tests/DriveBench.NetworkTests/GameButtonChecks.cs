using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using DriveBench.Core;
using DriveBench.Host;
using DriveBench.Transport;

internal static class GameButtonChecks
{
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
        Console.WriteLine("PASS " + name);
    }

    internal static async Task Run()
    {
        var key = new byte[32];
        var packet = new InputPacket(66, 1, 2, 100, 100, 1, 0, 0, 0, 0, 0, true, 99);
        var bytes = packet.Encode(key);
        Check(InputPacket.TryDecode(bytes, key, out var decoded) && decoded == packet, "authenticated v4 button input round trips");
        bytes[72] ^= 1;
        Check(!InputPacket.TryDecode(bytes, key, out _), "changing the tap invalidates authentication");
        bytes[4] = 2;
        Wire.Sign(bytes, key, 80);
        Check(!InputPacket.TryDecode(bytes, key, out _), "the retired v2 format cannot trigger Start/Menu");
        bytes[4] = 3;
        Wire.Sign(bytes, key, 80);
        Check(!InputPacket.TryDecode(bytes, key, out _), "the Xbox X format cannot trigger Start/Menu");
        bytes[4] = 5;
        Wire.Sign(bytes, key, 80);
        Check(!InputPacket.TryDecode(bytes, key, out _), "unknown button packet version rejected even with a valid signature");

        var output = new FakeOutput();
        await using var receiver = new RemoteReceiver(output);
        receiver.Start(IPAddress.Loopback, 0, 0);
        string Invite() => receiver.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
        await using (var phone = await TestPhone.Connect(receiver, Invite(), false, buttonVersion: 1))
        {
            await phone.Wait(() => phone.Ready && receiver.View.Sync, "legacy pairing");
            Check(!phone.Buttons && output.GameButtonPulses == 0, "legacy Xbox X capability falls back to motion-only v1");
            await phone.Close();
            await phone.Wait(() => !receiver.View.Connected, "legacy session closes");
        }
        await using (var phone = await TestPhone.Connect(receiver, Invite(), false, buttonVersion: 2))
        {
            await phone.Wait(() => phone.Buttons && phone.Ready && receiver.View.Sync && phone.NeutralFeedback, "button pairing");
            phone.TapGameButton(80_000);
            await Task.Delay(140);
            Check(output.GameButtonPulses == 0, "repeated stale taps cannot reach output");
            phone.TapGameButton();
            await phone.Wait(() => output.GameButtonPulses == 1, "idle tap");
            await Task.Delay(145);
            Check(!phone.Armed && output.GameButtonPulses == 1, "idle binding tap is deduplicated without arming");
            phone.Interactive = false;
            await phone.Wait(() => output.GameButtonCancels == 1, "foreground cancellation");
            phone.Interactive = true;
            phone.Arm();
            await phone.Wait(() => phone.Armed, "normal arm");
            phone.Throttle = 32768;
            await phone.Wait(() => output.Report.Throttle == 128, "normal motion");
            phone.TapGameButton();
            await phone.Wait(() => output.GameButtonPulses == 2, "driving tap");
            Check(phone.Armed && output.Report.Throttle == 128, "tap leaves throttle and driving intent intact");
            phone.Stop();
            await phone.Wait(() => !phone.Armed && !receiver.View.Armed && output.Report.IsNeutral, "explicit Stop");
            Check(receiver.View.Connected && output.GameButtonPulses == 2, "internal Stop keeps the connection and never presses Xbox Start/Menu");
            await phone.Close();
            await phone.Wait(() => !receiver.View.Connected && output.Report.IsNeutral, "disconnect releases output");
            Check(output.GameButtonPulses == 2, "disconnect never presses Xbox Start/Menu");
        }
        await OutputEdges();
    }

    private static async Task OutputEdges()
    {
        using var loop = new OutputLoop();
        using var stop = new CancellationTokenSource();
        var reports = new ConcurrentQueue<PadReport>();
        var worker = loop.RunAsync(reports.Enqueue, _ => true, false, new LatencyTrace("start-test"), "start-test", stop.Token);
        ulong sequence = 0;
        InputFrame Frame(uint epoch, bool armed = false, PadReport report = default, GameButtonCommand command = GameButtonCommand.None,
            int milliseconds = 30)
        {
            long now = Stopwatch.GetTimestamp();
            return new(++sequence, now, now + Stopwatch.Frequency * milliseconds / 1000, epoch, armed, report, command);
        }
        async Task Wait(Func<bool> pred)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            while (!pred()) await Task.Delay(1, timeout.Token);
        }
        try
        {
            Check(loop.Accept(Frame(1)), "neutral output epoch accepted");
            await Wait(() => reports.Count > 0);
            var start = Frame(1, command: GameButtonCommand.Pulse);
            Check(loop.Accept(InputFrame.Decode(start.Encode())) && !loop.Accept(start), "one IPC pulse and no duplicate");
            await Wait(() => loop.Status.Report.Start);
            var status = HostStatus.Decode(loop.Status.Encode());
            Check(status.State == LeaseState.Idle && status.Report.ButtonMask == 0x0010 && status.Report == new PadReport(0, 0, 0, true),
                "idle device report holds only Xbox Start/Menu and remains idle");
            await Wait(() => !loop.Status.Report.Start);
            var idleReports = reports.ToArray();
            Check(idleReports.Select(r => r.Start).Where((on, i) => i == 0 || on != idleReports[i - 1].Start)
                .SequenceEqual(new[] { false, true, false }), "one press edge and one release edge");
            var movement = new PadReport(120, 50, 180);
            Check(loop.Accept(Frame(1, true, movement, milliseconds: 180)), "driving lease accepted");
            await Wait(() => loop.Status.Report == movement);
            Check(loop.Accept(Frame(1, command: GameButtonCommand.Pulse)), "driving pulse accepted");
            await Wait(() => loop.Status.Report.Start);
            Check(loop.Status.Report == (movement with { Start = true }), "button overlays all driving axes");
            Check(loop.Accept(Frame(1, command: GameButtonCommand.Cancel)), "background cancellation delivered");
            await Wait(() => !loop.Status.Report.Start);
            Check(loop.Status.Report == movement && loop.Status.Report.ButtonMask == 0, "release clears all digital buttons and preserves active movement");
            Check(loop.Accept(Frame(2)), "stop establishes newer neutral epoch");
            await Wait(() => loop.Status.Epoch == 2 && loop.Status.Report.IsNeutral);
            Check(!loop.Accept(Frame(1, command: GameButtonCommand.Pulse)), "retired host epoch cannot replay Xbox Start/Menu");

            Check(loop.Accept(Frame(2, true, movement, milliseconds: 55)), "short source lease accepted");
            await Wait(() => loop.Status.Report == movement);
            Check(loop.Accept(Frame(2, command: GameButtonCommand.Pulse)), "pulse under short source lease accepted");
            await Wait(() => loop.Status.Report.Start);
            await Wait(() => loop.Status.State == LeaseState.Expired && loop.Status.Report.IsNeutral);
            Check(!loop.Status.Report.Start, "source watchdog neutralizes Xbox Start/Menu and axes");
        }
        finally
        {
            stop.Cancel();
            try { await worker; } catch (OperationCanceledException) { }
        }
    }
}
