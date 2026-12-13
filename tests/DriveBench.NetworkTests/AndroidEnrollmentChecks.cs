using System.Net;
using DriveBench.Transport;

internal static class AndroidEnrollmentChecks
{
    internal static async Task Run(string directory)
    {
        var trust = new TrustedDeviceStore(Path.Combine(directory, "fixture-trust"), value => value.ToArray(), value => value.ToArray());
        await using var receiver = new RemoteReceiver(new FakeOutput(), trust);
        receiver.Start(IPAddress.Loopback, 0, 0);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        string? identity = null;
        for (int run = 1; run <= 3; run++)
        {
            var invitation = receiver.OpenPairing(IPAddress.Parse("10.0.2.2"))
                ?? throw new InvalidOperationException("Pairing invitation was unavailable");
            string path = Path.Combine(directory, $"invitation-{run}");
            File.WriteAllText(path + ".tmp", invitation.Text);
            File.Move(path + ".tmp", path);
            while (!File.Exists(Path.Combine(directory, $"complete-{run}")))
                await Task.Delay(50, timeout.Token);
            while (receiver.View.Connected) await Task.Delay(20, timeout.Token);
            var saved = receiver.TrustedPhones.Single();
            // Read the actual persisted fixture, as well as the receiver's live registry.
            if (ReadFixtureCount(directory) != 1) throw new InvalidOperationException("Persisted count changed");
            if (receiver.LastAuthenticatedPhone != saved.Id || (identity != null && saved.Id != identity))
                throw new InvalidOperationException("Android installation's authenticated identity changed");
            identity = saved.Id;
            Console.WriteLine($"PASS signed Android pass {run}: exactly one stored authenticated phone.");
        }
    }

    private static int ReadFixtureCount(string directory)
    {
        using var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "fixture-trust", "trusted-devices.bin")));
        return saved.RootElement.GetProperty("Devices").GetArrayLength();
    }
}
