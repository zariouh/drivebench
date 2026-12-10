using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace DriveBench.Receiver;

internal enum StartupPoint
{
    LauncherEntry, ManagedEntry, ApplicationStartup, InstanceAcquired, RecordingConfigured,
    PreferencesLoaded, ThemeApplied, ShellConstructed, WindowInitialized, FirstContentRendered, DispatcherInput,
    AdapterScanStarted, AdaptersEnumerated, RememberedAdapterValidated, AutomaticPreparationStarted,
    PackageChecked, TrustStoreOpened, CertificatePrepared, ListenerReady, HostCreated, IpcConnected,
    ControllerReported, ControllerNeutralReady, AutomaticPreparationFinished
}

/// <summary>One monotonic timestamp per startup boundary, with no disk writes.</summary>
internal sealed class ReceiverStartup
{
    private const string LauncherVariable = "DRIVEBENCH_LAUNCH_QPC";
    private static long _managedEntry;
    private readonly long[] _stamps = new long[Enum.GetValues<StartupPoint>().Length];
    private readonly string _entry;
    private string? _failure;
    private string _preparation = "not reached";

    [ModuleInitializer]
    internal static void MarkManagedEntry() => _managedEntry = Stopwatch.GetTimestamp();

    internal ReceiverStartup(bool recordingRestart)
    {
        string? launcher = Environment.GetEnvironmentVariable(LauncherVariable);
        if (launcher != null) Environment.SetEnvironmentVariable(LauncherVariable, null);
        _stamps[(int)StartupPoint.ManagedEntry] = _managedEntry;
        long stamp = 0;
        bool launched = !recordingRestart && long.TryParse(launcher, NumberStyles.None, CultureInfo.InvariantCulture,
            out stamp) && stamp > 0 && stamp <= _managedEntry;
        if (launched) _stamps[(int)StartupPoint.LauncherEntry] = stamp;
        _entry = recordingRestart ? "recording restart" : launched ? "portable launcher" : "direct or launcher timestamp unavailable";
    }

    internal bool Mark(StartupPoint point) =>
        Interlocked.CompareExchange(ref _stamps[(int)point], Stopwatch.GetTimestamp(), 0) == 0;

    internal bool Reached(StartupPoint point) => Volatile.Read(ref _stamps[(int)point]) != 0;

    internal void Preparation(string state) => _preparation = state;

    internal void Failure(string stage, Exception error) =>
        Interlocked.CompareExchange(ref _failure, $"{stage} {error.GetType().Name} (0x{error.HResult:X8})", null);

    internal string Report()
    {
        long origin = _stamps[(int)StartupPoint.LauncherEntry];
        string basis = origin == 0 ? "ManagedEntry" : "LauncherEntry";
        if (origin == 0) origin = _managedEntry;
        var text = new StringBuilder($"Startup timing v1 · {_entry}\nWindows QPC frequency: {Stopwatch.Frequency} ticks/s\nElapsed from {basis}\n");
        foreach (var point in Enum.GetValues<StartupPoint>())
        {
            long stamp = Volatile.Read(ref _stamps[(int)point]);
            if (stamp == 0) text.AppendLine($"{point}: unavailable or not reached");
            else text.AppendLine(FormattableString.Invariant($"{point}: {Stopwatch.GetElapsedTime(origin, stamp).TotalMilliseconds:F3} ms"));
        }
        return text.AppendLine($"Automatic preparation: {_preparation}")
            .AppendLine($"First failure: {_failure ?? "none recorded"}").ToString();
    }
}
