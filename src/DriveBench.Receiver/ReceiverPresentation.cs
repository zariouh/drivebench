using DriveBench.Transport;

namespace DriveBench.Receiver;

internal enum StatusTone { Neutral, Good, Warning, Error }

internal readonly record struct ReceiverPresentation(string Headline, string Detail, string Controller, StatusTone Tone,
    bool UsbLost = false, bool ShowBeforeConnection = false)
{
    internal static ReceiverPresentation From(ReceiverView view, OutputAvailability output, OutputReadback readback,
        bool starting, bool recoveringHost, bool usbLost)
    {
        // Readback is an observation. It never grants or revokes control authority.
#if NATIVE_EXPERIMENT
        starting |= output.Phase == NativePhase.Starting;
        recoveringHost |= output.Phase == NativePhase.Restoring;
        bool waiting = output.Phase == NativePhase.WaitingForPhone;
#else
        const bool waiting = false;
#endif
        string controller = waiting ? "Waiting for phone" : starting ? "Preparing controller" : recoveringHost ? "Restoring controller" :
            !output.Ready ? "Controller unavailable" : readback switch
        {
            OutputReadback.Matches => "Output verified",
            OutputReadback.Verifying => "Verifying controller output",
            OutputReadback.VerificationUnavailable => "Controller verification unavailable",
            OutputReadback.PersistentMismatch => "Confirmed controller output mismatch",
            OutputReadback.DryRun => "Dry run · no virtual controller",
            _ => "Waiting for controller verification"
        };
        if (usbLost) return new("USB connection lost", "Reconnect the data cable and enable USB tethering again.", controller, StatusTone.Warning, UsbLost: true);
        if (recoveringHost) return new("Restoring the controller", "Controls will activate again when the connection and controller are ready.", controller, StatusTone.Warning, ShowBeforeConnection: true);
        if (starting) return new("Preparing Receiver", "Windows is starting the virtual controller.", controller, StatusTone.Neutral, ShowBeforeConnection: true);
        if (!output.Ready && !waiting)
        {
            string remedy = output.Reason.Contains("ViGEmBus driver", StringComparison.Ordinal)
                ? "Check the ViGEmBus installation in Diagnostics, then retry the controller."
                : "Open Diagnostics to check the controller or retry.";
            return new("Controller unavailable", remedy, controller, StatusTone.Error, ShowBeforeConnection: true);
        }
        if (readback == OutputReadback.PersistentMismatch)
            return new("Check controller output", "Windows observed controller output that differs from what DriveBench submitted.", controller, StatusTone.Error, ShowBeforeConnection: true);
        if (readback == OutputReadback.VerificationUnavailable)
            return new("Check controller output", "Windows could not verify the controller output.", controller, StatusTone.Warning, ShowBeforeConnection: true);
        if (view.Connected && view.Recovering)
            return new("Waiting for fresh input", "The phone is still connected. DriveBench is waiting for fresh input.", controller, StatusTone.Warning);
        if (view.Connected && view.ControlsInterrupted)
            return new("Controls inactive", "Open DriveBench on the phone to check the connection.", controller, StatusTone.Warning);
        if (view.Connected && view.Armed)
            return new("Controls active", readback == OutputReadback.Matches
                ? "Your phone is connected and sending controls to Windows." : "Windows controller verification is shown below.", controller,
                readback == OutputReadback.Matches ? StatusTone.Good : StatusTone.Neutral);
        if (view.Authenticating)
            return new(view.Resuming ? "Reconnecting your phone" : "Completing connection", "Confirming the authenticated connection with the phone.", controller, StatusTone.Neutral);
        if (view.Connected && view.WaitingForNeutralProof)
            return new("Almost ready to drive", "Release the pedals and center steering. Controls will activate automatically.", controller, StatusTone.Neutral);
        if (view.Connected)
            return new("Preparing controls", "Controls activate automatically when the phone and controller are ready.", controller, StatusTone.Neutral);
        if (view.Message == "Pairing cancelled")
            return new("Pairing cancelled", "You can generate another code when you’re ready.", controller, StatusTone.Neutral, ShowBeforeConnection: true);
        if (view.DisconnectedOnPc)
            return new("Phone disconnected", "Saved pairing is available. Reconnect from DriveBench on Android when ready.", controller, StatusTone.Neutral, ShowBeforeConnection: true);
        if (view.PreviousPhoneEnded)
            return new("Phone connection ended", "Open DriveBench on the phone and select this PC to reconnect.", controller, StatusTone.Warning, ShowBeforeConnection: true);
        return new("Waiting for your phone", "Open DriveBench on Android. Select this PC from Saved PCs, or pair a new phone.", controller, StatusTone.Neutral);
    }
}
