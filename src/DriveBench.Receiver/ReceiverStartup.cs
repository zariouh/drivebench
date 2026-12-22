using System.Text;


namespace DriveBench.Receiver;

internal enum StartupPoint
{
    ApplicationStartup, InstanceAcquired,
    PreferencesLoaded, ThemeApplied, ShellConstructed, WindowInitialized, FirstContentRendered, DispatcherInput,
    AdapterScanStarted, AdaptersEnumerated, RememberedAdapterValidated, AutomaticPreparationStarted,
    PackageChecked, TrustStoreOpened, CertificatePrepared, ListenerReady, HostCreated, IpcConnected,
    ControllerReported, ControllerNeutralReady, AutomaticPreparationFinished,
    ApplicationResourcesStarted, ApplicationResourcesLoaded, WindowCreationStarted,
    WindowConstructorEntered, PreferenceAccessStarted, PreferenceBytesRead, WindowXamlStarted, WindowShowStarted,
    HostPreparationStarted, HostNeutralWaitStarted
}

/// <summary>Retain startup milestones for troubleshooting without collecting timings.</summary>
internal sealed class ReceiverStartup
{
    private long _reached;
    private string? _failure;
    private string _preparation = "not reached";

    internal bool Mark(StartupPoint point)
    {
        long bit = 1L << (int)point;
        return (Interlocked.Or(ref _reached, bit) & bit) == 0;
    }

    internal bool Reached(StartupPoint point) => (Volatile.Read(ref _reached) & (1L << (int)point)) != 0;

    internal void Preparation(string state) => _preparation = state;

    internal void Failure(string stage, Exception error) =>
        Interlocked.CompareExchange(ref _failure, $"{stage} {error.GetType().Name} (0x{error.HResult:X8})", null);

    internal string Report()
    {
        var text = new StringBuilder("Startup status\n");
        foreach (var point in Enum.GetValues<StartupPoint>())
        {
            if (Reached(point)) text.AppendLine(point.ToString());
        }
        return text.AppendLine($"Automatic preparation: {_preparation}")
            .AppendLine($"First failure: {_failure ?? "none recorded"}").ToString();
    }

}
