#if DB11
using System.Globalization;

namespace DriveBench.Core;

using Stage = LatencyTrace.Stage;
public sealed class InjectionRecording
{
#if DB11_IMMEDIATE
    public const string Policy = "B,immediate";
#else
    public const string Policy = "A,production-spacing";
#endif
    private struct Entry { public LatencyTrace.Sample Value; public int Ready; }
    // Numeric prefix lives in a private anonymous mapping. A compact reference
    // array publishes the original pipe identity (empty string for no pipe).
    private readonly record struct Row(Stage Kind, int Flags, ulong Session, ulong Sequence,
        long A, long B, long C, long D, long E, long F, long G);
    private readonly DiagnosticBuffer<Row>? _rows;
    private readonly string?[] _pipes;
    private readonly Entry[] _exceptions;
    // Only the exceptional reserve exports a previous timestamp.
    private readonly long[] _previous;
    private readonly HostRecording? _handoff;
    private readonly int _capacity;
    private int _exceptionCount;
    private long _lastReceive, _lastCompletion;
    private LatencyTrace.Sample _phone, _submit;
    public InterruptionWindow? Window { get; }

    internal InjectionRecording(string source, int capacity = 131072)
    {
        _handoff = source == "host" ? HostRecording.Connect() : null;
        _capacity = capacity;
        _pipes = _handoff == null ? new string?[capacity] : [];
        if (_handoff == null && capacity > 0) _rows = new(capacity);
        _exceptions = _handoff == null ? new Entry[8192] : [];
        _previous = _handoff == null ? new long[_exceptions.Length] : [];
        if (OperatingSystem.IsWindows() && source is "receiver" or "host")
            Window = new InterruptionWindow(source == "receiver");
    }
    // Written and read on the sole output thread. Zero for a dry-run backend.
    public long DriverEnterUs, DriverReturnUs;
    private int _count;
    private readonly long _start = LatencyTrace.NowUs;
    private readonly long _cpu = Environment.CpuUsage.TotalTime.Ticks;

    internal void Register(string role,int tid)
    {
        int slot=role switch { "wpf"=>0,"udp-ingress"=>1,"udp-admission"=>2,"ipc-writer"=>3,"udp-feedback"=>4,
            "ipc-reader"=>6,"controller-output"=>7,_=>-1 };
        if (Window!=null && slot>=0) Window.Workers[slot]=tid;
        if (slot>=6) _handoff?.Worker(slot-6,tid);
    }

    public void Record(LatencyTrace.Sample sample)
    {
        int index = Interlocked.Increment(ref _count) - 1;
        // Each of the paired stages has one producer (admission or output).
        long previous = 0;
        switch (sample.Kind)
        {
            case Stage.Empty: _phone = sample; break;
            case Stage.HostSubmit: _submit = sample; break;
            case Stage.Receiver:
                previous = _lastReceive;
                _lastReceive = sample.A;
                break;
            case Stage.HostRead when (sample.Flags & 1) != 0:
                Window?.Activate(sample.A);
                break;
            case Stage.HostCompleted:
                previous = _lastCompletion;
                _lastCompletion = sample.C;
                break;
        }
        if ((uint)index < _capacity)
        {
            if (_handoff != null) _handoff.Store(index,sample,0);
            else
            {
                _rows!.Put(index, new(sample.Kind,sample.Flags,sample.Session,sample.Sequence,
                    sample.A,sample.B,sample.C,sample.D,sample.E,sample.F,sample.G));
                Volatile.Write(ref _pipes[index], sample.Pipe ?? string.Empty);
            }
            return;
        }

        bool gap = previous > 0 && (sample.Kind == Stage.Receiver ? sample.A : sample.C) - previous >= 5000;
        bool slow = sample.Kind switch
        {
            Stage.Receiver => sample.E - sample.A >= 2000,
            Stage.Bridge => sample.C - sample.B >= 2000 || sample.D > 0 && sample.C - sample.D >= 2000,
            Stage.HostRead => sample.C - sample.A >= 2000 || sample.B > 0 && sample.A - sample.B >= 2000,
            Stage.HostCompleted => sample.C - sample.D >= 2000 || sample.F > 0 && sample.D - sample.F >= 2000,
            Stage.UsbCheck => sample.B - sample.A >= 2000,
            Stage.IngressTotals or Stage.IngressDrop or Stage.ReceiveGap or Stage.ClockExchange => true,
            _ => false
        };
        if (!gap && !slow) return;
        bool pair = sample.Kind is Stage.Receiver or Stage.HostCompleted;
        int end = Interlocked.Add(ref _exceptionCount, pair ? 2 : 1);
        if ((uint)end > HostRecording.Reserve) return;
        if (_handoff != null)
        {
            if (pair) _handoff.Store(_capacity+end-2, _submit, 0);
            _handoff.Store(_capacity+end-1,sample,previous);
            return;
        }
        if (pair) Store(_exceptions, end - 2, sample.Kind == Stage.Receiver ? _phone : _submit);
        _previous[end - 1] = previous;
        Store(_exceptions, end - 1, sample);
    }

    private static void Store(Entry[] rows, int index, LatencyTrace.Sample sample)
    {
        rows[index].Value = sample;
        Volatile.Write(ref rows[index].Ready, 1);
    }

    internal void Write(TextWriter writer)
    {
        long cpuUs = (Environment.CpuUsage.TotalTime.Ticks - _cpu) / 10;
        writer.WriteLine($"db11-cpu,{cpuUs},{LatencyTrace.NowUs - _start}");
        int total = Volatile.Read(ref _count), saved = 0;
        writer.WriteLine($"db11-policy,{Policy}");
        _handoff?.Seal(total, Volatile.Read(ref _exceptionCount));
        if (_rows != null) writer.WriteLine($"db11-buffer,prefix,{_rows.MappedBytes}");
        Window?.Write(writer);
        if (_handoff != null) { writer.WriteLine("db11-handoff,v1"); return; }
        // Format directly into reusable storage during the bounded Host exit window.
        Span<char> line = stackalloc char[512];
        for (int i = 0; i < Math.Min(total, _pipes.Length); i++)
        {
            if (Volatile.Read(ref _pipes[i]) is not { } pipe) continue;
            var s = _rows!.Get(i);
            string stage = s.Kind == LatencyTrace.Stage.Empty ? "Phone" : s.Kind.ToString();
            if (!line.TryWrite(CultureInfo.InvariantCulture,
                $"db11,{stage},{s.Session},{s.Sequence},{pipe},{s.A},{s.B},{s.C},{s.D},{s.E},{s.F},{s.G},{s.Flags}", out int length)) continue;
            writer.WriteLine(line[..length]);
            saved++;
        }
        writer.WriteLine($"db11-coverage,{total},{saved}");
        int attempted = Volatile.Read(ref _exceptionCount), retained = 0;
        for (int i = 0; i < Math.Min(attempted, _exceptions.Length); i++)
        {
            if (Volatile.Read(ref _exceptions[i].Ready) == 0) continue;
            ref var entry = ref _exceptions[i];
            var s = entry.Value;
            string stage = s.Kind == Stage.Empty ? "Phone" : s.Kind.ToString();
            writer.WriteLine($"db11-tail,{stage},{s.Session},{s.Sequence},{s.Pipe},{s.A},{s.B},{s.C},{s.D},{s.E},{s.F},{s.G},{s.Flags},{_previous[i]}");
            retained++;
        }
        writer.WriteLine($"db11-tail-coverage,{attempted},{retained}");
    }
}
#endif
