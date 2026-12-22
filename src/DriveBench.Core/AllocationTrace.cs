#if DB11
namespace DriveBench.Core;

// Synchronous scopes never cross awaits. The cumulative counter also exposes work between scopes.
public sealed partial class InterruptionWindow
{
    private struct Sample
    {
        public string Role;
        public int Tid, Ready;
        public long Start, End, Bytes, Total;
    }
    private readonly Sample[] _samples;
    private int _used, _setup;
    private readonly (long At,long Index,int Gen,long Heap,long Live,long Total)[] _heap = new (long,long,int,long,long,long)[128];
    // Gen 0, 1, 2, large and pinned heaps. Exclude fragmentation in both snapshots.
    private readonly (long Before,long After)[] _generation = new (long,long)[128*5];
    private readonly (long Promoted,long Pause,bool Concurrent,bool Compact)[] _gc = new (long,long,bool,bool)[128];
    private readonly (long At,long Allocated,long CpuUs,int Gen0)[] _phases = new (long,long,long,int)[4];
    private long _setupBytes;
    private int _connected;
    private string _mode = "unknown";
    public void WriterMode(string mode) => _mode = mode;
    internal readonly record struct GcStamp(long At, int G0, int G1, int G2, long PauseUs)
    {
        internal static GcStamp Now() => new(LatencyTrace.NowUs,GC.CollectionCount(0),
            GC.CollectionCount(1),GC.CollectionCount(2),GC.GetTotalPauseDuration().Ticks/10);
    }
    private GcStamp _setupStart, _setupEnd, _drainStart, _drainEnd;
    internal void Prepared(long bytes, GcStamp start = default)
    {
        _setupStart = start;
        _setupEnd = GcStamp.Now();
        _setupBytes = bytes;
        MarkPhase(0);
    }
    public void Connecting()
    {
        if (Running && Interlocked.Exchange(ref _connected,1)==0) MarkPhase(1);
    }
    private void MarkPhase(int i) => _phases[i] = (LatencyTrace.NowUs,GC.GetTotalAllocatedBytes(false),
        Environment.CpuUsage.TotalTime.Ticks/10,GC.CollectionCount(0));

    private int _collections, _lastG0 = -1;
    public HostRecording? Owner { private get; set; }
    internal readonly int[] Workers = new int[8];
    public readonly struct Scope : IDisposable
    {
        private readonly InterruptionWindow? _window;
        private readonly long _start, _bytes;
        private readonly string _name;
        internal Scope(InterruptionWindow window,string name)
        {
            _window = window;
            _name = name;
            _start = LatencyTrace.NowUs;
            _bytes = GC.GetAllocatedBytesForCurrentThread();
        }
        public void Dispose() => _window?.CaptureAllocation(_name,_start,_bytes);
    }

    public Scope Measure(string role) => Running ? new(this,role) : default;

    public struct Worker
    {
        private long _at, _bytes;
        private int _calls;
        // Dedicated synchronous loops only. Amortize counter reads over 32 iterations.
        public void Sample(InterruptionWindow? window,string name)
        {
            if ((_calls++ & 31)!=0 || window?.Running!=true) return;
            if (_at!=0) window.CaptureAllocation(name,_at,_bytes);
            _at=LatencyTrace.NowUs;
            _bytes=GC.GetAllocatedBytesForCurrentThread();
        }
    }

    private void CaptureAllocation(string role,long start,long prior)
    {
        bool setup=Volatile.Read(ref _active)==0;
        int index=setup ? Interlocked.Increment(ref _setup)-1 : 4096+Interlocked.Increment(ref _used)-1;
        // Reserve a separate range for activation, even after a long setup.
        if (index>=4096 && setup) return;
        if ((uint)index>=_samples.Length) return;
        ref Sample s=ref _samples[index];
        s.Start=start;
        s.End=LatencyTrace.NowUs;
        s.Total=GC.GetAllocatedBytesForCurrentThread();
        s.Bytes=s.Total-prior;
        s.Tid=OperatingSystem.IsWindows()?LatencyTrace.GetCurrentThreadId():Environment.CurrentManagedThreadId;
        s.Role=role;
        Volatile.Write(ref s.Ready,1);
    }

    private void Heap(long at)
    {
        int g0=GC.CollectionCount(0);
        if (g0==_lastG0 || _collections>=_heap.Length) return;
        _lastG0=g0;
        var info=GC.GetGCMemoryInfo();
        var generations = info.GenerationInfo;
        for (int i=0;i<Math.Min(5,generations.Length);i++)
        {
            ref readonly var g = ref generations[i];
            _generation[5*_collections+i]=(g.SizeBeforeBytes-g.FragmentationBeforeBytes,
                g.SizeAfterBytes-g.FragmentationAfterBytes);
        }
        long ticks = 0;
        foreach (var pause in info.PauseDurations) ticks += pause.Ticks;
        _gc[_collections]=(info.PromotedBytes,ticks/10,info.Concurrent,info.Compacted);
        _heap[_collections++]=(at,info.Index,info.Generation,info.HeapSizeBytes,
            info.HeapSizeBytes-info.FragmentedBytes,GC.GetTotalAllocatedBytes(false));
    }

    private void WriteAllocations(TextWriter writer)
    {
        if (_receiver)
        {
            void Bracket(string name, GcStamp start, GcStamp end, long bytes)
            {
                if (start.At == 0 || end.At < start.At) return;
                writer.WriteLine($"db11-cost,{name},{start.At},{end.At},{bytes},{end.G0-start.G0},{end.G1-start.G1},{end.G2-start.G2},{end.PauseUs-start.PauseUs}");
            }
            Bracket("setup",_setupStart,_setupEnd,_setupBytes);
            if (_capture?.IsCompleted == true) Bracket("drain",_drainStart,_drainEnd,_events?.Length ?? 0);
            writer.WriteLine($"db11-wake,{_mode}");
            writer.WriteLine($"db11-prepared,{_setupBytes}");
            for (int i=0;i<_phases.Length;i++)
            {
                var p=_phases[i];
                if (p.At>0) writer.WriteLine($"db11-phase,{i},{p.At},{p.Allocated},{p.CpuUs},{p.Gen0}");
            }
        }
        int count=Volatile.Read(ref _used)+Volatile.Read(ref _setup), saved=0;
        for(int i=0;i<_samples.Length;i++)
        {
            ref Sample s=ref _samples[i];
            if(Volatile.Read(ref s.Ready)==0) continue;
            writer.WriteLine($"db11-alloc,{s.Role},{s.Tid},{s.Start},{s.End},{s.Bytes},{s.Total}");
            saved++;
        }
        writer.WriteLine($"db11-alloc-coverage,{count},{saved}");
        for(int i=0;i<_collections;i++)
        {
            var h=_heap[i];
            var g=_gc[i];
            for (int j=0;j<5;j++)
            {
                var gen=_generation[5*i+j];
                writer.WriteLine($"db11-generation,{h.Index},{j},{gen.Before},{gen.After}");
            }
            writer.WriteLine($"db11-gc,{h.Index},{g.Promoted},{g.Pause},{g.Concurrent},{g.Compact}");
            writer.WriteLine($"db11-heap,{h.At},{h.Index},{h.Gen},{h.Heap},{h.Live},{h.Total}");
        }
    }
}
#endif
