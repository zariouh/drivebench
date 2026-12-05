using System.Net;
using System.Security.Cryptography;
using DriveBench.Transport;

internal static class AndroidArtPeer
{
    internal static async Task Run(string invitationFile, string finishFile, bool requireMovement)
    {
        var output = new FakeOutput();
        using var aes = new AesGcm(RandomNumberGenerator.GetBytes(32), 16);
        // Reuse the Receiver's persistent pairing protocol with an ephemeral test identity.
        var trust = new TrustedDeviceStore(Path.Combine(Path.GetDirectoryName(invitationFile)!, "trust"), Protect, Unprotect);
        await using var receiver = new RemoteReceiver(output, trust);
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
        if (armedSamples == 0 || (requireMovement && (armedSamples < 20 || nonNeutralSamples == 0)))
            throw new InvalidOperationException($"Missing authenticated test input. Armed samples={armedSamples}, movement samples={nonNeutralSamples}");
        Console.WriteLine($"Android ART peer verified authenticated input. Armed samples={armedSamples}, movement samples={nonNeutralSamples}.");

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
    }
}
