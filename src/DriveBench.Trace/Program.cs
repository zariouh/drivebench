using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using K = Microsoft.Diagnostics.Tracing.Parsers.KernelTraceEventParser.Keywords;
using Clr = Microsoft.Diagnostics.Tracing.Parsers.ClrTraceEventParser;
// DB-11 requires the native cross-process QPC domain, not session-relative milliseconds.
#pragma warning disable CS0618

// Separate, optional elevated collector. Only numeric events and bounded CLR symbols leave the helper.
if (!OperatingSystem.IsWindowsVersionAtLeast(10) || args.Length != 3 ||
    !Guid.TryParseExact(args[0], "N", out Guid nonce) ||
    !int.TryParse(args[1], out int receiver) || !int.TryParse(args[2], out int host)) return;

using var pipe = new NamedPipeClientStream(".", nonce.ToString("N"), PipeDirection.InOut,
    PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
try
{
    await pipe.ConnectAsync(5000);
    if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out int server) || server != receiver) return;
    var ring = new Retention(Stopwatch.Frequency);
    var workers = new int[9];
    var symbols = new Dictionary<string,int>(StringComparer.Ordinal);
    int Symbol(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 256) return 0;
        if (symbols.TryGetValue(name, out int id)) return id;
        if (symbols.Count >= 512) return 0;
        symbols.Add(name, id = symbols.Count + 1);
        return id;
    }
    int local = 0, peer = 0;
    var switches = new Switches(ring, Stopwatch.Frequency);
    int Slot(int tid) => tid > 0 ? Array.IndexOf(workers,tid) : -1;
    void Add(long time, int kind, int a = 0, int b = 0, int c = 0) =>
        ring.Add(new(time, kind, a, b, c));
    bool Target(int pid) => pid == receiver || pid == host;
    foreach (int pid in new[] {receiver, host})
    {
        using var target = Process.GetProcessById(pid);
        string name = pid == receiver ? "DriveBench.Receiver.exe" : "DriveBench.Host.exe";
        if (!string.Equals(target.MainModule?.FileName, Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", name)),
            StringComparison.OrdinalIgnoreCase)) return;
    }

    int lost, runtime = 0;
    long start, stop;
    using (var session = new TraceEventSession("DriveBench-" + Guid.NewGuid().ToString("N"),
        TraceEventSessionOptions.Create | TraceEventSessionOptions.NoRestartOnCreate) { BufferSizeMB = 8 })
    {
        session.EnableKernelProvider(K.Thread | K.ContextSwitch | K.Dispatcher | K.NetworkTCPIP |
            K.DeferedProcedureCalls | K.Interrupt, K.None);
        var source = session.Source;
        var k = source.Kernel;
        k.ThreadCSwitch += d =>
        {
            if (Volatile.Read(ref ring.Active) <= 0) return;
            int from = Slot(d.OldThreadID), to = Slot(d.NewThreadID);
            if (from >= 0)
            {
                // Successor 1 idle, 2 untracked, 3..10 registered worker slot.
                // No unrelated thread identifiers or names leave the helper.
                int successor = d.NewThreadID == 0 ? 1 : to+3;
                switches.Out(from, new(d.TimeStampQPC, 1, d.OldThreadID, d.ProcessorNumber,
                    ((int)d.OldThreadState << 8) | (byte)d.OldThreadWaitReason),
                    successor | ((d.NewThreadPriority & 63) << 4) | ((d.OldThreadPriority & 63) << 10), d.OldThreadID == workers[8]);
            }
            if (to >= 0) switches.In(to, new(d.TimeStampQPC, 2, d.NewThreadID, d.ProcessorNumber, 0));
        };
        k.DispatcherReadyThread += d =>
        {
            if (Volatile.Read(ref ring.Active) <= 0) return;
            int slot = Slot(d.AwakenedThreadID);
            if (slot >= 0) switches.Ready(slot, new(d.TimeStampQPC, 3, d.AwakenedThreadID, d.ProcessorNumber, 0));
        };
        void Udp(long time, int dst, int src, int size)
        {
            if (Volatile.Read(ref ring.Active) > 0 && dst == local && src == peer) Add(time, 4, size);
        }
        k.UdpIpRecv += d => Udp(d.TimeStampQPC, d.dport, d.sport, d.size);
        k.UdpIpRecvIPV6 += d => Udp(d.TimeStampQPC, d.dport, d.sport, d.size);
        void Interrupt(long time, int kind, int cpu, double ms)
        {
            if (ms >= .1) Add(time, kind, cpu, (int)(ms * 1000));
        }
        k.PerfInfoISR += d => Interrupt(d.TimeStampQPC, 5, d.ProcessorNumber, d.ElapsedTimeMSec);
        k.PerfInfoDPC += d => Interrupt(d.TimeStampQPC, 6, d.ProcessorNumber, d.ElapsedTimeMSec);
        k.PerfInfoTimerDPC += d => Interrupt(d.TimeStampQPC, 6, d.ProcessorNumber, d.ElapsedTimeMSec);
        try
        {
            session.EnableProvider(Clr.ProviderGuid, TraceEventLevel.Verbose,
                (ulong)(Clr.Keywords.GC | Clr.Keywords.Jit | Clr.Keywords.Contention),
                new TraceEventProviderOptions { ProcessIDFilter = [receiver, host],
                    // GC boundaries, sampled allocation ticks, contention and JIT start.
                    EventIDsToEnable = [1, 2, 3, 7, 8, 9, 10, 81, 91, 145] });
            void Mark(TraceEvent d, int kind)
            {
                if (Target(d.ProcessID)) Add(d.TimeStampQPC, kind, d.ProcessID, d.ThreadID);
            }
            // Follow the CLR event thread even when it is not a registered DriveBench worker.
            void TrackGc(TraceEvent d)
            {
                if (d.ProcessID != receiver || workers[8] == d.ThreadID) return;
                switches.ResetGc();
                workers[8] = d.ThreadID;
            }
            source.Clr.GCSuspendEEStart += d => { TrackGc(d); Mark(d, 7); };
            source.Clr.GCSuspendEEStop += d => Mark(d, 16);
            source.Clr.GCRestartEEStart += d => Mark(d, 17);
            source.Clr.GCRestartEEStop += d =>
            {
                Mark(d, 8);
                if (d.ProcessID == receiver) workers[8] = 0;
            };
            source.Clr.MethodJittingStarted += d =>
            {
                if (!Target(d.ProcessID)) return;
                // Keep every original timestamp. Reserve names for Receiver-side work.
                int id = d.ProcessID == receiver && (d.ThreadID == Volatile.Read(ref workers[2]) ||
                    (symbols.Count < 256 && d.MethodNamespace?.StartsWith("DriveBench.", StringComparison.Ordinal) == true))
                    ? Symbol(d.MethodNamespace + "." + d.MethodName + "#" + d.MethodToken) : 0;
                Add(d.TimeStampQPC, 9, d.ProcessID, d.ThreadID, id);
            };
            source.Clr.GCAllocationTick += d =>
            {
                if (d.ProcessID != receiver || Volatile.Read(ref ring.Active) <= 0 ||
                    d.ThreadID != workers[0]) return;
                // The amount covers a sampling interval, not the size of the named object.
                Add(d.TimeStampQPC, 15, Symbol(d.TypeName), d.ThreadID, d.AllocationAmount);
            };
            source.Clr.ContentionStart += d => Mark(d, 10);
            source.Clr.ContentionStop += d => Mark(d, 11);
            source.Clr.GCStart += d =>
            {
                if (!Target(d.ProcessID)) return;
                TrackGc(d);
                Mark(d,12);
                Add(d.TimeStampQPC,14,d.ProcessID,d.Count,(d.Depth << 16) | (int)d.Reason);
            };
            source.Clr.GCStop += d => Mark(d, 13);
            runtime = 1;
        }
        catch (Exception) { runtime = -1; } // Kernel evidence remains independently useful.
        start = Stopwatch.GetTimestamp();
        var consumer = Task.Run(() => source.Process());
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            var command = new byte[48];
            await pipe.ReadExactlyAsync(command, timeout.Token);
            local = BitConverter.ToInt32(command);
            peer = BitConverter.ToInt32(command, 4);
            Buffer.BlockCopy(command, 16, workers, 0, 32);
            long us = BitConverter.ToInt64(command, 8);
            Volatile.Write(ref ring.Active, (long)(us*(Stopwatch.Frequency/1_000_000d)));
            timeout.CancelAfter(TimeSpan.FromSeconds(46));
            await pipe.ReadExactlyAsync(command.AsMemory(0, 1), timeout.Token);
        }
        finally
        {
            stop = Stopwatch.GetTimestamp();
            Volatile.Write(ref ring.Stop, stop);
            lost = session.EventsLost;
            session.Stop();
            await consumer.WaitAsync(TimeSpan.FromSeconds(3));
            try { lost = Math.Max(lost, source.EventsLost); }
            catch (ObjectDisposedException) { lost = -1; }
        }
    }
    using var output = new BinaryWriter(new BufferedStream(pipe, 65536));
    output.Write((Enumerable.Range(0,6).Sum(ring.Saved) + 10) * 24);
    void Write(Record r)
    {
        output.Write(r.Time); output.Write(r.Kind); output.Write(r.A); output.Write(r.B); output.Write(r.C);
    }
    Write(new(start, 0, runtime, receiver, host));
    for(int lane=0;lane<6;lane++)
    {
        Write(new(stop,-3,lane,ring.Counts[lane],ring.Saved(lane)));
        for(int i=0;i<ring.Saved(lane);i++) Write(ring.Lanes[lane][i]);
    }
    Write(new(stop, -4, switches.WriterOut, switches.WriterReady, switches.WriterYield));
    Write(new(stop, -2, (int)Environment.CpuUsage.TotalTime.TotalMilliseconds, switches.Shed, 0));
    Write(new(stop, -1, lost, ring.Counts.Sum(), Enumerable.Range(0,6).Sum(ring.Saved)));
    output.Write(symbols.Count);
    foreach (var (name,id) in symbols)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(name);
        output.Write(id);
        output.Write(bytes.Length);
        output.Write(bytes);
    }
}
catch
{
    try { if (pipe.IsConnected) await pipe.WriteAsync(BitConverter.GetBytes(-1)); } catch { }
}

[DllImport("kernel32.dll")]
static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out int pid);
