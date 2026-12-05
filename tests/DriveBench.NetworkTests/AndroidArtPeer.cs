using System.Net;
using DriveBench.Transport;

internal static class AndroidArtPeer
{
    internal static async Task Run(string invitationFile, string finishFile)
    {
        var output = new FakeOutput();
        await using var receiver = new RemoteReceiver(output);
        receiver.Start(IPAddress.Loopback, 0, 0);
        // The emulator reaches the runner's loopback interfaces via this host alias.
        var invitation = receiver.OpenPairing(IPAddress.Parse("10.0.2.2"))
            ?? throw new InvalidOperationException("Unable to open Android ART test pairing");
        File.WriteAllText(invitationFile + ".pending", invitation.Text);
        File.Move(invitationFile + ".pending", invitationFile);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(40));
        int armedSamples = 0, nonNeutralSamples = 0;
        while (!File.Exists(finishFile))
        {
            if (receiver.View.Armed) armedSamples++;
            if (!output.Report.IsNeutral) nonNeutralSamples++;
            await Task.Delay(50, timeout.Token);
        }
        if (armedSamples < 20 || nonNeutralSamples == 0)
            throw new InvalidOperationException($"Missing authenticated test movement. Armed samples={armedSamples}, movement samples={nonNeutralSamples}");
        Console.WriteLine($"Android ART peer verified authenticated movement. Armed samples={armedSamples}, movement samples={nonNeutralSamples}.");
    }
}
