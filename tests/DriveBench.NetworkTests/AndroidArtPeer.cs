using System.Net;
using System.Security.Cryptography;
using DriveBench.Transport;

internal static class AndroidArtPeer
{
    internal static void VerifyPendingNeutral()
    {
        var first = new InputPacket(2, 7, 1, 909_000, 909_000, 1, 0, 0, 0, 0, 0);
        Admission Prepared()
        {
            var state = new Admission();
            state.Clock.Observe(1_000_000, 900_500, 900_600, 1_001_100);
            if (!state.Accept(first, 7, 1_010_000, out _))
                throw new InvalidOperationException("The initial neutral sample must be accepted");
            return state;
        }
        if (Prepared().Arm(false, 1_110_001, true))
            throw new InvalidOperationException("The original proof must expire before the delayed arm command");
        var admission = Prepared();
        var current = first with { Sequence = 2, SentUs = 1_008_000, SampleUs = 1_008_000 };
        if (!admission.Accept(current, 7, 1_109_500, out _) || admission.Armed || !admission.Arm(false, 1_110_001, true))
            throw new InvalidOperationException("A new neutral still needs an explicit arm decision");
        if (admission.Accept(current with { Sequence = 3 }, 7, 1_111_000, out _) || !admission.Armed || admission.LastRejection != "Epoch")
            throw new InvalidOperationException("An in-flight neutral from the revoked epoch must not undo the grant");
        Console.WriteLine("PASS: expired proof denies the grant, fresh pending neutral permits the explicit grant, and the old epoch cannot disarm it.");
    }

    internal static async Task Run(string invitationFile, string finishFile, bool requireMovement, int expectedMenuPulses)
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
        (bool Connected, bool Armed, bool Sync, bool Recovering) previous = default;
        int reportedTransitions = 0;
        while (!File.Exists(finishFile))
        {
            var view = receiver.View;
            var current = (view.Connected, view.Armed, view.Sync, view.Recovering);
            if (!requireMovement && current != previous && reportedTransitions++ < 32)
                Console.WriteLine($"Receiver transition: connected={view.Connected}, armed={view.Armed}, sync={view.Sync}, recovering={view.Recovering}, epoch={view.Epoch}");
            previous = current;
            if (view.Armed) armedSamples++;
            if (!output.Report.IsNeutral) nonNeutralSamples++;
            await Task.Delay(50, timeout.Token);
        }
        if (armedSamples == 0 || (requireMovement && (armedSamples < 20 || nonNeutralSamples == 0)))
            throw new InvalidOperationException($"Missing authenticated test input. Armed samples={armedSamples}, movement samples={nonNeutralSamples}");
        if (!requireMovement && (output.GameButtonPulses != expectedMenuPulses || receiver.View.Armed))
            throw new InvalidOperationException($"Expected {expectedMenuPulses} Start/Menu pulses and retired controls. Pulses={output.GameButtonPulses}, armed={receiver.View.Armed}");
        Console.WriteLine($"Android ART peer verified authenticated input. Armed samples={armedSamples}, movement samples={nonNeutralSamples}, Start/Menu pulses={output.GameButtonPulses}.");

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
