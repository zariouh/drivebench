using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Text;
using DriveBench.Core;

namespace DriveBench.Receiver;

internal enum StartupPoint
{
    LauncherEntry, ManagedEntry, ApplicationStartup, InstanceAcquired, RecordingConfigured,
    PreferencesLoaded, ThemeApplied, ShellConstructed, WindowInitialized, FirstContentRendered, DispatcherInput,
    AdapterScanStarted, AdaptersEnumerated, RememberedAdapterValidated, AutomaticPreparationStarted,
    PackageChecked, TrustStoreOpened, CertificatePrepared, ListenerReady, HostCreated, IpcConnected,
    ControllerReported, ControllerNeutralReady, AutomaticPreparationFinished,
    OnStartupEntered, ApplicationResourcesStarted, ApplicationResourcesLoaded, WindowCreationStarted,
    WindowConstructorEntered, PreferenceAccessStarted, PreferenceBytesRead, WindowXamlStarted, WindowShowStarted,
    HostPreparationStarted, HostNeutralWaitStarted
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
        Mark(point, Stopwatch.GetTimestamp());

    internal bool Mark(StartupPoint point, long stamp) =>
        Interlocked.CompareExchange(ref _stamps[(int)point], stamp, 0) == 0;

    internal bool Reached(StartupPoint point) => Volatile.Read(ref _stamps[(int)point]) != 0;

    internal void Preparation(string state) => _preparation = state;

    internal void Failure(string stage, Exception error) =>
        Interlocked.CompareExchange(ref _failure, $"{stage} {error.GetType().Name} (0x{error.HResult:X8})", null);

    internal string Report(bool recording = false)
    {
        long origin = _stamps[(int)StartupPoint.LauncherEntry];
        string basis = origin == 0 ? "ManagedEntry" : "LauncherEntry";
        if (origin == 0) origin = _managedEntry;
        var text = new StringBuilder($"Startup timing v2 · {_entry}\nWindows QPC frequency: {Stopwatch.Frequency} ticks/s\nElapsed from {basis}\n");
        text.AppendLine($"Build variant: {BuildVariant()}");
        text.AppendLine(WindowsExecutionProfile.Metadata("receiver", recording));
        text.AppendLine($"ReadyToRun override (DOTNET/COMPlus): {Environment.GetEnvironmentVariable("DOTNET_ReadyToRun") ?? "default"} / {Environment.GetEnvironmentVariable("COMPlus_ReadyToRun") ?? "default"}");
        foreach (var point in Enum.GetValues<StartupPoint>())
        {
            long stamp = Volatile.Read(ref _stamps[(int)point]);
            if (stamp == 0) text.AppendLine($"{point}: unavailable or not reached");
            else text.AppendLine(FormattableString.Invariant($"{point}: {Stopwatch.GetElapsedTime(origin, stamp).TotalMilliseconds:F3} ms"));
        }
        return text.AppendLine($"Automatic preparation: {_preparation}")
            .AppendLine($"First failure: {_failure ?? "none recorded"}").ToString();
    }

    private static string BuildVariant()
    {
        // Inspect the deployed image on export. No file access is added to startup.
        try
        {
            using var file = File.OpenRead(typeof(ReceiverStartup).Assembly.Location);
            using var pe = new PEReader(file);
            int nativeHeader = pe.PEHeaders.CorHeader?.ManagedNativeHeaderDirectory.RelativeVirtualAddress ?? 0;
            if (nativeHeader == 0) return "Conventional";
            return pe.GetSectionData(nativeHeader).GetReader().ReadUInt32() == 0x00525452
                ? "Receiver-only ReadyToRun experiment" : "Unknown managed native header";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or BadImageFormatException or ArgumentException)
        {
            return "Unavailable";
        }
    }
}
