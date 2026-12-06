using DriveBench.Transport;

namespace DriveBench.Receiver;

internal enum StatusTone { Neutral, Good, Warning, Error }

internal readonly record struct ReceiverPresentation(string Headline, string Detail, string Controller, StatusTone Tone)
{
    internal static ReceiverPresentation From(ReceiverView view, OutputAvailability output, OutputReadback readback,
        bool starting, bool recoveringHost, bool usbLost, ReceiverIdentityHealth identity)
    {
        // Readback is an observation. It never grants or revokes control authority.
        string controller = starting ? "Preparing controller" : recoveringHost ? "Restoring controller" :
            !output.Ready ? "Controller unavailable" : readback switch
        {
            OutputReadback.Matches => "Controller output verified",
            OutputReadback.Verifying => "Verifying controller output",
            OutputReadback.VerificationUnavailable => "Controller verification unavailable",
            OutputReadback.PersistentMismatch => "Confirmed controller output mismatch",
            OutputReadback.DryRun => "Dry run · no virtual controller",
            _ => "Waiting for controller verification"
        };
        if (usbLost) return new("USB connection lost", "Reconnect the data cable and enable USB tethering again.", controller, StatusTone.Warning);
        if (recoveringHost) return new("Restoring the controller", "Controls will activate again when the connection and controller are ready.", controller, StatusTone.Warning);
        if (starting) return new("Preparing Receiver", "Windows is starting the virtual controller.", controller, StatusTone.Neutral);
        if (!output.Ready) return new("Virtual controller unavailable", "Open Help & diagnostics to check the controller or retry.", controller, StatusTone.Error);
        if (!view.Connected && identity == ReceiverIdentityHealth.Expired)
            return new("Pairing identity expired", "Open Saved phones in Settings to renew this PC’s pairing identity.", controller, StatusTone.Warning);
        if (readback == OutputReadback.PersistentMismatch)
            return new("Controller output mismatch", "Windows observed controller output that differs from what DriveBench submitted.", controller, StatusTone.Error);
        if (readback == OutputReadback.VerificationUnavailable)
            return new("Controller check unavailable", "Windows could not verify the controller output.", controller, StatusTone.Warning);
        if (view.Connected && view.Recovering)
            return new("Controls temporarily inactive", "The phone is still connected. DriveBench is waiting for fresh input.", controller, StatusTone.Warning);
        if (view.Connected && view.Armed)
            return new("Controls active", readback == OutputReadback.Matches
                ? "Select the Xbox controller in your game if needed." : "Windows controller verification is shown below.", controller,
                readback == OutputReadback.Matches ? StatusTone.Good : StatusTone.Neutral);
        if (view.Authenticating)
            return new("Completing connection", "Confirming the authenticated connection with the phone.", controller, StatusTone.Neutral);
        if (view.Connected)
            return new("Preparing controls", "Controls activate automatically when the phone and controller are ready.", controller, StatusTone.Neutral);
        return new("Waiting for your phone", "Open DriveBench on Android. Select this PC from Saved PCs, or pair a new phone.", controller, StatusTone.Neutral);
    }
}
