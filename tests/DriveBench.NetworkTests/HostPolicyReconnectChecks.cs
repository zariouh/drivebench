using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using DriveBench.Transport;

internal static class HostPolicyReconnectChecks
{
    internal static async Task Run(string executable)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("This check uses packaged Windows IPC.");
        var directory = Directory.CreateTempSubdirectory("DriveBench-policy-trust-");
        try
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var host = new HostConnection();
            var slot = new OutputSlot();
            // Use the same disposable protector as the Windows persistent trust tests.
            using var protector = Aes.Create();
            byte[] Transform(byte[] bytes, bool decrypt)
            {
                using var operation = decrypt ? protector.CreateDecryptor() : protector.CreateEncryptor();
                return operation.TransformFinalBlock(bytes, 0, bytes.Length);
            }
            var trust = new TrustedDeviceStore(directory.FullName, bytes => Transform(bytes, false), bytes => Transform(bytes, true));
            await using var receiver = new RemoteReceiver(slot, trust);
            await host.StartAsync(Path.GetFullPath(executable), false, budget.Token);
            receiver.InstallOutput(host);
            await host.WaitForStartupNeutralAsync(() => receiver.View.Armed, budget.Token);
            receiver.Start(IPAddress.Loopback, 0, 0);
            var invitation = receiver.OpenPairing(IPAddress.Loopback) ?? throw new IOException("Pairing not ready.");
            string token = invitation.Text.Split("token=")[1];
            await using var original = await TestPhone.Connect(receiver, token, false, persistent: true, automatic: true);
            original.AutoActivate = true;
            await original.Wait(() => receiver.View.Armed && original.Armed, "automatic activation of saved phone");
            original.Throttle = 16_000;
            await original.Wait(() => host.Status.Report.Throttle > 0, "active output before disconnect");

            long disconnected = Stopwatch.GetTimestamp();
            receiver.DisconnectPhone();
            await original.Wait(() => !receiver.View.Connected && host.CanArm, "authenticated disconnect and neutral output");
            Console.WriteLine(FormattableString.Invariant($"disconnect_to_neutral_ms={Stopwatch.GetElapsedTime(disconnected).TotalMilliseconds:F2}"));

            long reconnect = Stopwatch.GetTimestamp();
            await using var resumed = await TestPhone.Connect(receiver, original.Credential, true, persistent: true,
                deviceId: original.DeviceId, automatic: true);
            if (resumed.Session == original.Session || resumed.Armed)
                throw new InvalidOperationException("Saved identity reconnected without a fresh disarmed session.");
            resumed.AutoActivate = true;
            await resumed.Wait(() => receiver.View.Armed && resumed.Armed, "fresh neutral proof after saved reconnect");
            Console.WriteLine(FormattableString.Invariant($"saved_reconnect_to_armed_ms={Stopwatch.GetElapsedTime(reconnect).TotalMilliseconds:F2}"));
            resumed.Throttle = 16_000;
            await resumed.Wait(() => host.Status.Report.Throttle > 0, "movement on installed Host after saved reconnect");
            Console.WriteLine("PASS: saved reconnect authenticated a fresh session and retained the current Host.");
        }
        finally { directory.Delete(recursive: true); }
    }
}
