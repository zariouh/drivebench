using System.Diagnostics;

namespace DriveBench.Core;

public sealed class ControllerInitializationException(string message) : IOException(message) { }

/// <summary>Executed once by the exclusive pad owner before starting its output worker.</summary>
public static class ControllerStartup
{
    public static ControllerVerification Verify(Func<ControllerVerification> observe,
        Action<ControllerVerification> mirror, Action neutral, TimeSpan budget, Action<string>? log = null)
    {
        long started = Stopwatch.GetTimestamp();
        ControllerVerification previous = default;
        bool aligned = false;
        do
        {
            var current = observe();
            if (previous.Kind != current.Kind || previous.PlayerIndex != current.PlayerIndex || previous.Error != current.Error)
                log?.Invoke($"Startup neutral observation: {current}");
            if (current.Kind == VerificationKind.Match) return current;

            // ViGEmBus XUSB enumeration stage 4 can expose this pose while its
            // report cache holds zeros. Mirror only the state already observed
            // twice on this slot, then send neutral as a changed report.
            if (!aligned && current.Kind == VerificationKind.Mismatch && current == previous &&
                current.PlayerIndex is >= 0 and <= 3 && current.Observed is
                { Buttons: 0, Brake: 0, Throttle: 0, LeftX: -3356, LeftY: -1869, RightX: -3255, RightY: -848 })
            {
                aligned = true;
                log?.Invoke($"Aligning enumeration cache on slot {current.PlayerIndex}");
                try { mirror(current); }
                finally { neutral(); }
            }
            previous = current;
            if (Stopwatch.GetElapsedTime(started) >= budget) break;
            Thread.Sleep(20);
        } while (true);
        return previous;
    }
}
