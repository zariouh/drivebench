using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace DriveBench.Core;

/// <summary>Opt-in process-local sidecar. Only the background writer touches disk.</summary>
public sealed class LatencyTrace
{
    public const int Capacity = 196608;
    public const string DirectoryVariable = "DRIVEBENCH_LATENCY_TRACE_DIR";
    public static long NowUs => (long)(Stopwatch.GetTimestamp() * (1_000_000d / Stopwatch.Frequency));

    public enum Stage { Empty, Receiver, Bridge, HostRead, HostSubmit, FeedbackSent, HostTransition, HostSlowReport, HostGap }

    public readonly record struct Sample(Stage Kind, ulong Session, ulong Sequence, string? Pipe,
        long A, long B = 0, long C = 0, long D = 0, long E = 0, long F = 0, long G = 0, int Flags = 0);

    private struct Slot { public Sample Sample; public int Committed; }
    private readonly Slot[]? _slots;
    private readonly string? _path;
    private readonly string _source;
    private readonly Timer? _writer;
    private readonly object _fileGate = new();
    private int _reserved, _saved;
    private long _savedBytes;

    public LatencyTrace(string source)
    {
        _source = source;
        string? directory = Environment.GetEnvironmentVariable(DirectoryVariable);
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
        _slots = new Slot[Capacity];
        _writer = new Timer(_ => Save(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { _writer.Dispose(); Save(); };
    }

    public bool HasRoom => _slots != null && Volatile.Read(ref _reserved) < Capacity;

    public void Add(Sample sample)
    {
        if (_slots is not { } slots || Volatile.Read(ref _reserved) >= Capacity) return;
        int index = Interlocked.Increment(ref _reserved) - 1;
        if (index >= Capacity) return;
        slots[index].Sample = sample;
        Volatile.Write(ref slots[index].Committed, 1);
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
