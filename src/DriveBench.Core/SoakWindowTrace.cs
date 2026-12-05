#if DRIVEBENCH_SOAK_WINDOWS
using System.Globalization;

namespace DriveBench.Core;

// Engineering build only. All storage is bounded at startup and exported on
// shutdown. The portable product excludes this type and its call sites.
internal sealed class SoakWindowTrace : IDisposable
{
    internal const string OriginVariable = "DRIVEBENCH_SOAK_ORIGIN_US";
    internal const string CountVariable = "DRIVEBENCH_SOAK_WINDOW_COUNT";
    internal const long WindowUs = 300_000_000;
    private const int DetailCapacity = 8192;
    private readonly long _origin;
    private readonly CompactLatencyTrace[] _windows;
    private readonly Timer _resourceTimer;
    private readonly ManagedSample[] _resources;
    private readonly Dictionary<LatencyTrace.Stage, DetailLane>? _details;
    private readonly object _resourceGate = new();
    private int _resourceCount;
    private readonly record struct ManagedSample(long AtUs, long Allocated, long Live, long Heap, int Gen0, int Gen1, int Gen2);

    private sealed class DetailLane
    {
        internal readonly LatencyTrace.Sample[] Samples = new LatencyTrace.Sample[DetailCapacity];
        internal int Count;
    }

    private SoakWindowTrace(long origin, int count)
    {
        _origin = origin;
        _windows = Enumerable.Range(0, count).Select(_ => new CompactLatencyTrace()).ToArray();
        _resources = new ManagedSample[count + 2];
        if (Environment.GetEnvironmentVariable("DRIVEBENCH_SOAK_DETAIL") == "1")
            _details = new[] { LatencyTrace.Stage.Receiver, LatencyTrace.Stage.Bridge, LatencyTrace.Stage.HostRead, LatencyTrace.Stage.HostCompleted }
                .ToDictionary(stage => stage, _ => new DetailLane());
        MeasureResources();
        _resourceTimer = new Timer(_ => MeasureResources(), null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
    }

    internal static SoakWindowTrace? Open() =>
        long.TryParse(Environment.GetEnvironmentVariable(OriginVariable), out long origin) && origin > 0 &&
        int.TryParse(Environment.GetEnvironmentVariable(CountVariable), out int count) && count is >= 1 and <= 13
            ? new(origin, count) : null;

    internal void Record(LatencyTrace.Sample sample)
    {
        long at = sample.Kind switch
        {
            LatencyTrace.Stage.Bridge or LatencyTrace.Stage.FeedbackSent => sample.B,
            LatencyTrace.Stage.HostCompleted => sample.C,
            LatencyTrace.Stage.FeedbackProcessing => sample.D,
            LatencyTrace.Stage.FeedbackCoalesced or LatencyTrace.Stage.FeedbackOverwrite or LatencyTrace.Stage.IngressTotals
                => LatencyTrace.NowUs,
            _ => sample.A
        };
        long index = (at - _origin) / WindowUs;
        if (at >= _origin && index < _windows.Length) _windows[index].Add(sample);

        if (_details?.TryGetValue(sample.Kind, out var lane) == true)
        {
            // These detail lanes each have one production writer. Publish the
            // count last so export can stop before any incomplete record.
            int slot = lane.Count;
            if (slot < lane.Samples.Length) lane.Samples[slot] = sample;
            Volatile.Write(ref lane.Count, slot + 1);
        }
    }

    private void MeasureResources()
    {
        lock (_resourceGate)
            if (_resourceCount < _resources.Length)
                _resources[_resourceCount++] = new(LatencyTrace.NowUs, GC.GetTotalAllocatedBytes(false),
                    GC.GetTotalMemory(false), GC.GetGCMemoryInfo().HeapSizeBytes, GC.CollectionCount(0),
                    GC.CollectionCount(1), GC.CollectionCount(2));
    }

    internal void Export(string basePath)
    {
        Dispose();
        MeasureResources();
        using (var writer = File.CreateText(Path.ChangeExtension(basePath, ".windows.csv")))
        {
            for (int i = 0; i < _windows.Length; i++)
            {
                writer.WriteLine($"window,{i},{_origin + i * WindowUs},{_origin + (i + 1) * WindowUs}");
                _windows[i].Write(writer);
            }
            lock (_resourceGate)
                for (int i = 0; i < _resourceCount; i++)
                {
                    var r = _resources[i];
                    writer.WriteLine(FormattableString.Invariant(
                        $"managed,{r.AtUs},{r.Allocated},{r.Live},{r.Heap},{r.Gen0},{r.Gen1},{r.Gen2}"));
                }
        }
        if (_details == null) return;
        using var detail = File.CreateText(Path.ChangeExtension(basePath, ".detail.csv"));
        foreach (var (stage, lane) in _details)
        {
            int count = Volatile.Read(ref lane.Count);
            detail.WriteLine($"detail_coverage,{stage},{count},{Math.Max(0, count - DetailCapacity)}");
            for (int i = 0; i < Math.Min(count, DetailCapacity); i++)
            {
                var s = lane.Samples[i];
                detail.WriteLine(FormattableString.Invariant(
                    $"sample,{s.Kind},{s.Session},{s.Sequence},{s.Pipe},{s.A},{s.B},{s.C},{s.D},{s.E},{s.F},{s.G},{s.Flags}"));
            }
        }
    }

    public void Dispose() => _resourceTimer.Dispose();
}
#endif
