#if DB11
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime;

namespace DriveBench.Core;

// Independent of the input clock and worker lifetime. Only the first activation is studied.
public sealed partial class InterruptionWindow
{
    private readonly record struct Point(long At, long Pause, int G0, int G1, int G2, long Locks, long Methods, long Jit, long End);
    private readonly Point[] _points = new Point[3072];
    private readonly object _gate = new(); // counter timer and export only
    private Timer? _timer;
    private EventWaitHandle? _stopSignal;
    private readonly bool _receiver;
    public const string SignalVariable = "DRIVEBENCH_DB11_STOP";
    public string? SignalName { get; }
    private long _active, _ended;
    private int _count, _peer;
    private readonly TaskCompletionSource<int> _host = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _armed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string _status = "counters";
    private Task? _capture;
    private byte[]? _events;
    private string[] _symbols = [];
    public bool FrozenPreview { get; }
    public int Port { get; set; }
    public bool Running => Volatile.Read(ref _ended) == 0;
    internal static bool FreezePreview(bool receiver, string directory) =>
        receiver && File.Exists(Path.Combine(directory, "DB11-FROZEN"));

    internal InterruptionWindow(bool receiver, bool manual = false)
    {
        _receiver = receiver;
        _samples = [];
        if (manual)
        {
            if (receiver) { _samples = new Sample[12288]; _kinds = new byte[73728]; _ipc = new(_kinds.Length); }
            return;
        }
        try
        {
            bool Marker(string name) => File.Exists(Path.Combine(AppContext.BaseDirectory, name));
            FrozenPreview = FreezePreview(receiver, AppContext.BaseDirectory);
            if (Marker("DB11-OFF")) { _status = "disabled"; Stop(); return; }
            // Three meters plus deferred label measure/arrange can add nine rows/frame.
            if (receiver)
            {
                _samples = new Sample[4096 + 16384];
                _kinds = new byte[73728]; _ipc = new(_kinds.Length);
                _ = Array.IndexOf(Names,"set");
                Ipc("prepare", 0); // compile before activation, no row
            }
            if (OperatingSystem.IsWindows())
            {
                SignalName = receiver ? Guid.NewGuid().ToString("N") : Environment.GetEnvironmentVariable(SignalVariable);
                if (Guid.TryParseExact(SignalName, "N", out _))
                    _stopSignal = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\DriveBench-" + SignalName);
            }
            _timer = new Timer(Tick, null, 20, 20);
            if (receiver && Marker("DB11-KERNEL")) _capture = Task.Run(Capture);
        }
        catch (Exception e) { _status = e.GetType().Name; Stop(); }
    }

    public void Host(int pid) => _host.TrySetResult(pid);
    public void Activate(long at, int peer = 0)
    {
        if (Volatile.Read(ref _active) != 0 || !Running) return;
        if (_receiver) MarkPhase(2);
        _peer = peer;
        Interlocked.CompareExchange(ref _active, at, 0);
    }
    public void Stop() => Interlocked.CompareExchange(ref _ended, LatencyTrace.NowUs, 0);
    internal bool Due(long now)
    {
        long start = Volatile.Read(ref _active);
        return start > 0 && now - start >= 45_000_000;
    }
    private void Finish()
    {
        if (_receiver && _phases[3].At == 0) MarkPhase(3);
        _timer?.Dispose();
        _host.TrySetResult(0);
        _armed.TrySetResult();
        _finished.TrySetResult();
        if (_receiver) _stopSignal?.Set();
        _stopSignal?.Dispose();
        _stopSignal = null;
    }
    private void Tick(object? state)
    {
        lock (_gate)
        {
            try
            {
                long at = LatencyTrace.NowUs;
                if (!_receiver && _stopSignal?.WaitOne(0) == true) Stop();
                if (Running)
                {
                    if (_receiver) Heap(at);
                    _points[_count++ % _points.Length] = new(at, GC.GetTotalPauseDuration().Ticks / 10,
                        GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2),
                        Monitor.LockContentionCount, JitInfo.GetCompiledMethodCount(), JitInfo.GetCompilationTime().Ticks / 10,
                        LatencyTrace.NowUs);
                    if (_capture != null && !_armed.Task.IsCompleted && Volatile.Read(ref _active) != 0)
                        _armed.TrySetResult();
                    if (Due(at)) Stop();
                }
            }
            catch { _status = "counter-failed"; Stop(); }
            if (!Running) Finish();
        }
    }

    // No command shell, elevation of the Receiver, file paths passed to the helper or global session control.
    private async Task Capture()
    {
        try
        {
            _status = "waiting-host";
            int host = await _host.Task;
            if (!Running) return;
            string exe = Path.Combine(AppContext.BaseDirectory, "trace", "DriveBench.Trace.exe");
            if (!File.Exists(exe)) { _status = "helper-missing"; return; }
            string id = Guid.NewGuid().ToString("N");
            using var pipe = new NamedPipeServerStream(id, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            _status = "awaiting-consent";
            using var process = Process.Start(new ProcessStartInfo(exe, $"{id} {Environment.ProcessId} {host}")
                { UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(exe)! });
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await pipe.WaitForConnectionAsync(limit.Token);
            _status = "connected";
            // One fixed activation message then EOF/stop. No messages on the driving path.
            await _armed.Task;
            using (var writer = new BinaryWriter(pipe, System.Text.Encoding.UTF8, true))
            {
                writer.Write(Port);
                writer.Write(_peer);
                writer.Write(Volatile.Read(ref _active));
                Owner?.ReadWorkers(Workers);
                foreach (int tid in Workers) writer.Write(tid);
                await _finished.Task;
                writer.Write((byte)1);
            }
            using var drain = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            _drainStart = GcStamp.Now();
            _events = await ReadEvents(pipe, drain.Token);
            using var trailer = new BufferedStream(pipe, 16384);
            _symbols = await ReadSymbols(trailer, drain.Token);
            _drainEnd = GcStamp.Now();
            _status = "kernel";
        }
        catch (Exception ex) { _status = "helper-" + ex.GetType().Name; }
    }

    internal static async Task<byte[]> ReadEvents(Stream pipe, CancellationToken token)
    {
        var length = new byte[4];
        await pipe.ReadExactlyAsync(length, token);
        int size = BitConverter.ToInt32(length);
        if (size < 48 || size > 8_000_000 || size % 24 != 0)
            throw new InvalidDataException("Unavailable provider or invalid trace size");
        var data = new byte[size];
        await pipe.ReadExactlyAsync(data, token);
        if (BitConverter.ToInt32(data, 8) != 0 || BitConverter.ToInt32(data, size-16) != -1)
            throw new InvalidDataException("Missing trace boundaries");
        return data;
    }

    internal static async Task<string[]> ReadSymbols(Stream pipe, CancellationToken token)
    {
        var buffer = new byte[1024];
        await pipe.ReadExactlyAsync(buffer.AsMemory(0,4), token);
        int count = BitConverter.ToInt32(buffer);
        if ((uint)count > 512) throw new InvalidDataException("Invalid CLR symbol count");
        var names = new string[count];
        for (int i = 0; i < count; i++)
        {
            await pipe.ReadExactlyAsync(buffer.AsMemory(0,8), token);
            int id = BitConverter.ToInt32(buffer), size = BitConverter.ToInt32(buffer,4);
            if (id < 1 || id > count || names[id-1] != null || size < 1 || size > buffer.Length)
                throw new InvalidDataException("Invalid CLR symbol");
            await pipe.ReadExactlyAsync(buffer.AsMemory(0,size), token);
            names[id-1] = System.Text.Encoding.UTF8.GetString(buffer,0,size)
                .Replace(',', '_').Replace('"','_').Replace('\r','_').Replace('\n','_');
        }
        return names;
    }

    // Multiple wake producers and one waiter. Keep this out of the movement record budget.
    private struct IpcSample
    {
        public long Start, End, Detail;
        public ulong Network;
    }
    private readonly DiagnosticBuffer<IpcSample>? _ipc;
    private readonly byte[] _kinds = [];
    private static readonly string[] Names = ["","set","release","signaled","select","timeout","pending","raced"];
    private int _ipcCount;
    public bool SamplingIpc => Running && Volatile.Read(ref _active) != 0 && _kinds.Length != 0;

    public void Ipc(string kind, long start, ulong network = 0, long detail = 0)
    {
        if (start == 0 || !SamplingIpc) return;
        long end = LatencyTrace.NowUs;
        int i = Interlocked.Increment(ref _ipcCount)-1;
        if ((uint)i >= _kinds.Length) return;
        _ipc!.Put(i,new() { Start=start,End=end,Network=network,Detail=detail });
        Volatile.Write(ref _kinds[i], (byte)Array.IndexOf(Names,kind));
    }

    private void WriteIpc(TextWriter writer)
    {
        if (_ipc != null) writer.WriteLine($"db11-buffer,ipc,{_ipc.MappedBytes}");
        int count = Volatile.Read(ref _ipcCount), saved = 0;
        for (int i=0; i<Math.Min(count,_kinds.Length); i++)
        {
            int code=Volatile.Read(ref _kinds[i]);
            if (code==0 || code>=Names.Length) continue;
            var kind=Names[code];
            var sample=_ipc!.Get(i);
            writer.WriteLine($"db11-ipc,{kind},{sample.Start},{sample.End},{sample.Network},{sample.Detail}");
            saved++;
        }
        writer.WriteLine($"db11-ipc-coverage,{count},{saved}");
    }

    internal void Write(TextWriter writer)
    {
        Stop();
        lock (_gate) Finish();
        if (_capture != null && !_capture.Wait(3000)) _status = "helper-incomplete";
        lock (_gate)
        {
            if (_receiver) writer.WriteLine("db11-preview," + (FrozenPreview ? "frozen" : "live"));
            writer.WriteLine("db11-duration,45000000");
            WriteAllocations(writer);
            writer.WriteLine($"db11-window,{_status},{_active},{_ended},{_count},{Math.Min(_count, _points.Length)}");
            for (int i = Math.Max(0, _count - _points.Length); i < _count; i++)
            {
                var p = _points[i % _points.Length];
                writer.WriteLine($"db11-runtime,{p.At},{p.Pause},{p.G0},{p.G1},{p.G2},{p.Locks},{p.Methods},{p.Jit},{p.End}");
            }
        }
        if (_receiver) WriteIpc(writer);
        var names = _symbols;
        for (int i=0; i<names.Length; i++) writer.WriteLine($"db11-symbol,{i+1},{names[i]}");
        if (_events is { } data)
            for (int i = 0; i < data.Length; i += 24)
                writer.WriteLine($"db11-etw,{LatencyTrace.ToUs(BitConverter.ToInt64(data,i))},{BitConverter.ToInt32(data,i+8)},{BitConverter.ToInt32(data,i+12)},{BitConverter.ToInt32(data,i+16)},{BitConverter.ToInt32(data,i+20)}");
    }
}
#endif
