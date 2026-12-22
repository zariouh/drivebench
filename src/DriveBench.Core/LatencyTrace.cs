using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace DriveBench.Core;

/// <summary>Opt-in process-local sidecar. Only the background writer touches disk.</summary>
public sealed class LatencyTrace
{
    public const bool MinimalBuild =
#if DRIVEBENCH_MINIMAL_DIAGNOSTICS
        true;
#else
        false;
#endif
    public const int Capacity = 196608;
    public const string DirectoryVariable = "DRIVEBENCH_LATENCY_TRACE_DIR";
    public static long NowUs => ToUs(Stopwatch.GetTimestamp());
    public static long ToUs(long ticks) => (long)(ticks * (1_000_000d / Stopwatch.Frequency));

    public enum Stage { Empty, Receiver, Bridge, HostRead, HostSubmit, FeedbackSent, HostTransition, HostSlowReport, HostGap, HostCompleted, FeedbackCoalesced, SafetyEvent, IngressTotals, HostGapAdmission, HostGapWait, HostGapPreviousWork, HostGapSelectionWork, HostGapPostWake, FeedbackProcessing, FeedbackOverwrite, HostMovementWait, FeedbackScheduler, FeedbackDeadlineWait
#if DB11
        , ClockExchange, UsbCheck, DigitalUpdate, ReceiveGap, IngressDrop
#endif
    }

    public readonly record struct Sample(Stage Kind, ulong Session, ulong Sequence, string? Pipe,
        long A, long B = 0, long C = 0, long D = 0, long E = 0, long F = 0, long G = 0, int Flags = 0);

    private struct Slot { public Sample Sample; public int Committed; }
#if DB11
    public InjectionRecording? Experiment { get; }
#endif
    private readonly CompactLatencyTrace? _compact;
#if DRIVEBENCH_SOAK_WINDOWS
    private readonly SoakWindowTrace? _soak;
#endif
    private readonly long _startedUs = NowUs;
    private readonly Slot[]? _slots;
    private readonly string? _path;
    private readonly string _source;
    private readonly Timer? _writer;
    private readonly object _fileGate = new();
    private int _reserved, _saved, _compactSaved;
    private long _hostWorkerStarted;
    private string? _hostRuntime;
    private string? _hostMovementWait;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _workers = new();
    private string? _feedbackCadence;

    public void RecordFeedbackCadence(long ordinaryUs, long neutralUs)
    {
        if (Compact) _feedbackCadence = $"worker-v2,{ordinaryUs},{neutralUs}";
    }

    public void RecordWorker(string role)
    {
        if (!Compact || !OperatingSystem.IsWindows()) return;
        int tid=GetCurrentThreadId();
        _workers.TryAdd(role,tid);
#if DB11
        Experiment?.Register(role,tid);
#endif
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    internal static extern int GetCurrentThreadId();
    public void HostWorkerStarted(long ticks)
    {
        _hostWorkerStarted = ToUs(ticks);
        RecordWorker("controller-output");
    }
    public void SetHostRuntime(string description) => _hostRuntime = description;
    public void SetHostMovementWait(string description) => _hostMovementWait = description;
    private long _lastHostReadUs, _lastHostReadSequence;
    public bool Compact => _compact != null;
    internal bool PeriodicWriterActive => _writer != null;
    public void NoteHostRead(ulong sequence, long atUs)
    {
        Volatile.Write(ref _lastHostReadUs, 0);
        Volatile.Write(ref _lastHostReadSequence, unchecked((long)sequence));
        Volatile.Write(ref _lastHostReadUs, atUs);
    }
    public long LastHostRead(long after, long through)
    {
        long before = Volatile.Read(ref _lastHostReadUs);
        long sequence = Volatile.Read(ref _lastHostReadSequence);
        return before > after && before <= through && before == Volatile.Read(ref _lastHostReadUs) ? sequence : 0;
    }
    private long _savedBytes;

    public LatencyTrace(string source) : this(source, Environment.GetEnvironmentVariable(DirectoryVariable), MinimalBuild) { }

    internal LatencyTrace(string source, string? directory, bool minimal)
    {
        _source = source;
        if (string.IsNullOrWhiteSpace(directory)) return;
        try
        {
            _path = Path.Combine(Path.GetFullPath(directory),
                $"drivebench-latency-{source}-{Environment.ProcessId}-{Guid.NewGuid():N}.csv");
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"DriveBench latency capture unavailable: {ex.Message}");
            return;
        }
        if (minimal)
        {
#if DB11
            var setup = InterruptionWindow.GcStamp.Now();
            long before = GC.GetAllocatedBytesForCurrentThread();
#endif
            _compact = new CompactLatencyTrace();
#if DB11
            Experiment = new(source);
            Experiment.Window?.Prepared(GC.GetAllocatedBytesForCurrentThread() - before, setup);
#endif
#if DRIVEBENCH_SOAK_WINDOWS
            _soak = SoakWindowTrace.Open();
#endif
            AppDomain.CurrentDomain.ProcessExit += (_, _) => SaveCompact();
            return;
        }
        _slots = new Slot[Capacity];
        _writer = new Timer(_ => Save(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { _writer.Dispose(); Save(); };
    }

    public bool HasRoom => Compact || _slots != null && Volatile.Read(ref _reserved) < Capacity;

    public void Add(Sample sample)
    {
        if (_compact is { } compact)
        {
#if DB11
            // A sparse, nested observation. Do not add these bytes to udp-admission.
            using var observation = sample.Kind == Stage.Receiver && (sample.Sequence & 63)==0
                ? Experiment?.Window?.Measure("recording-sample") ?? default : default;
#endif
            compact.Add(sample);
#if DB11
            if (sample.Kind is Stage.Receiver or Stage.Bridge or Stage.HostRead or Stage.HostCompleted or Stage.HostMovementWait or Stage.IngressTotals)
                Experiment!.Record(sample);
#endif
#if DRIVEBENCH_SOAK_WINDOWS
            _soak?.Record(sample);
#endif
            return;
        }
        if (_slots is not { } slots || Volatile.Read(ref _reserved) >= Capacity) return;
        int index = Interlocked.Increment(ref _reserved) - 1;
        if (index >= Capacity) return;
        slots[index].Sample = sample;
        Volatile.Write(ref slots[index].Committed, 1);
    }

    public void SaveCompact(string? transport = null)
    {
        if (_compact == null || _path == null || Interlocked.Exchange(ref _compactSaved, 1) != 0) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string partial = _path + ".partial";
            using (var writer = new StreamWriter(partial, append: false, new UTF8Encoding(false), 8192))
            {
                writer.WriteLine($"drivebench-latency-minimal-v1,{_source}");
                var build = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                writer.WriteLine($"build,{build},minimal");
                writer.WriteLine($"ipc_mode,{IpcExecution.Mode}");
                writer.WriteLine($"execution_profile,{WindowsExecutionProfile.Metadata(_source, recording: true)}");
                if (_feedbackCadence != null) writer.WriteLine($"feedback_cadence,{_feedbackCadence}");
                foreach (var worker in _workers) writer.WriteLine($"worker,{worker.Key},{worker.Value}");
                if (_hostRuntime != null) writer.WriteLine($"host_runtime,{_hostRuntime}");
                if (_hostMovementWait != null) writer.WriteLine($"host_movement_wait,{_hostMovementWait}");
                if (_hostWorkerStarted != 0) writer.WriteLine($"host_worker_start,{_hostWorkerStarted}");
                writer.WriteLine($"process,{Environment.ProcessId},{Stopwatch.Frequency},{_startedUs},{NowUs}");
                if (transport != null) writer.WriteLine($"transport,{transport.Replace('\r', ' ').Replace('\n', ' ')}");
                _compact.Write(writer);
#if DB11
                Experiment!.Write(writer);
#endif
            }
            File.Move(partial, _path);
#if DRIVEBENCH_SOAK_WINDOWS
            _soak?.Export(_path);
#endif
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Debug.WriteLine("DriveBench compact timing export failed: " + ex.Message); }
    }

    private void Save()
    {
        if (_slots is not { } slots || _path == null) return;
        lock (_fileGate)
        {
            int end = _saved;
            int reserved = Math.Min(Volatile.Read(ref _reserved), Capacity);
            while (end < reserved && Volatile.Read(ref slots[end].Committed) != 0) end++;
            if (end == _saved) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                using var file = new FileStream(_path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
                // On a failed batch, keep only the last flushed checkpoint before retrying.
                file.SetLength(_savedBytes);
                file.Position = _savedBytes;
                using (var output = new StreamWriter(file, new UTF8Encoding(false), 8192, leaveOpen: true))
                {
                    if (_saved == 0)
                    {
                        output.WriteLine($"drivebench-latency-v1,{_source}");
                        var build = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                        if (build != null) output.WriteLine($"build,{build.Replace(',', '_')}");
                    }
                    for (int i = _saved; i < end; i++)
                    {
                        var row = slots[i].Sample;
                        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                            $"{row.Kind},{row.Session},{row.Sequence},{row.Pipe},{row.A},{row.B},{row.C},{row.D},{row.E},{row.F},{row.G},{row.Flags}"));
                    }
                    output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"coverage,{end},{Capacity}"));
                }
                file.Flush();
                _savedBytes = file.Position;
                _saved = end;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Retain the last complete checkpoint and retry on the next background tick.
                Debug.WriteLine($"DriveBench latency capture could not save: {ex.Message}");
            }
        }
    }
}
