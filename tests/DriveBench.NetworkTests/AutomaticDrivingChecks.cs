using System.Net;
using System.Security.Cryptography;
using DriveBench.Transport;

internal static class AutomaticDrivingChecks
{
    internal static async Task Run()
    {
        string folder = Path.Combine(Path.GetTempPath(), "drivebench-automatic-" + Guid.NewGuid());
        using var aes = new AesGcm(RandomNumberGenerator.GetBytes(32), 16);
        byte[] Protect(byte[] clear)
        {
            byte[] nonce = RandomNumberGenerator.GetBytes(12), tag = new byte[16], cipher = new byte[clear.Length];
            aes.Encrypt(nonce, clear, cipher, tag);
            return [.. nonce, .. tag, .. cipher];
        }
        byte[] Unprotect(byte[] bytes)
        {
            byte[] clear = new byte[bytes.Length - 28];
            aes.Decrypt(bytes.AsSpan(0, 12), bytes.AsSpan(28), bytes.AsSpan(12, 16), clear);
            return clear;
        }

        try
        {
            var output = new FakeOutput { PermitArm = false };
            await using var server = new RemoteReceiver(output, new TrustedDeviceStore(folder, Protect, Unprotect));
            server.Start(IPAddress.Loopback, 0, 0);
            string invitation = server.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
            await using var first = await TestPhone.Connect(server, invitation, false, persistent: true,
                buttonVersion: 2, automatic: true);
            await first.Wait(() => server.View.Sync && first.NeutralFeedback, "first pairing and neutral input");
            first.Arm();
            await first.Wait(() => first.Acknowledged == 1, "unready output denial");
            Check(!first.Armed && output.Report.IsNeutral, "automatic control request waits for Host readiness");

            output.PermitArm = true;
            await first.Wait(() => first.Ready, "ready output");
            first.Arm(first.Epoch + 1);
            await first.Wait(() => first.Acknowledged == 2, "wrong epoch denial");
            Check(!first.Armed && output.Report.IsNeutral, "automatic control request must match current epoch");
            first.Arm();
            await first.Wait(() => first.Armed, "paired controls activated");
            first.Throttle = 32768;
            await first.Wait(() => output.Report.Throttle == 128, "first driving report");

            first.Stop(); // The phone uses this authenticated exchange on loss of interactive focus.
            await first.Wait(() => first.Acknowledged == 4 && !first.Armed && output.Report.IsNeutral, "background neutral acknowledgement");
            Check(server.View.Connected && first.Buttons && output.GameButtonPulses == 0,
                "background neutralizes the paired controller and generates no Xbox Start/Menu");
            first.Throttle = 0;
            first.Arm();
            await first.Wait(() => first.Armed, "foreground controls activated");
            await first.Close();
            await first.Wait(() => !server.View.Connected && output.Report.IsNeutral, "task-dismissal-equivalent transport close");

            await using var again = await TestPhone.Connect(server, first.Credential, true, persistent: true,
                deviceId: first.DeviceId, buttonVersion: 2, automatic: true);
            await again.Wait(() => server.View.Sync && again.Ready && again.NeutralFeedback, "saved reconnect");
            again.Arm();
            await again.Wait(() => again.Armed, "saved reconnect controls activated");
            again.Throttle = 65535;
            await again.Wait(() => output.Report.Throttle == 255, "reconnected driving report");
            Check(first.Session != again.Session && output.GameButtonPulses == 0,
                "saved PC credentials restore driving in a fresh session without a button press");

            again.SendInput = false;
            await again.Wait(() => server.View.Recovering && output.Report.IsNeutral, "recoverable interruption");
            again.SendInput = true;
            await again.Wait(() => server.View.Armed && output.Report.Throttle == 255, "fresh-input recovery");
            again.SendInput = false;
            await again.Wait(() => again.Terminal && !server.View.Connected, "terminal recovery timeout");
            Check(output.Report.IsNeutral && output.GameButtonPulses == 0,
                "bounded recovery expiry disconnects and cannot leave motion or Xbox Start/Menu pressed");
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    private static void Check(bool passed, string name)
    {
        if (!passed) throw new InvalidOperationException(name);
        Console.WriteLine("PASS " + name);
    }
}
