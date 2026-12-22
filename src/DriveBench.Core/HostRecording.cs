#if DB11
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Diagnostics;
using Stage = DriveBench.Core.LatencyTrace.Stage;

namespace DriveBench.Core;

// Receiver owns the lifetime of this pagefile-backed snapshot. No driving IPC uses it.
// One pipe per Host. Keeping the pipe string outside the arrays avoids scanning 139k references.
public sealed class HostRecording : IDisposable
{
    internal const string Variable = "DRIVEBENCH_DB11_HANDOFF";
    internal const int Capacity = 131072, Reserve = 8192;
    private const int Header = 64, Magic = 0x31484244;
    [StructLayout(LayoutKind.Sequential)]
    private struct Row
    {
        public ulong Session, Sequence;
        public long A,B,C,D,E,F,G,Previous;
        public int Flags, Stage, Ready;
    }
    private static readonly int Size = Marshal.SizeOf<Row>();
    private static readonly int CommitOffset = Marshal.OffsetOf<Row>(nameof(Row.Ready)).ToInt32();
    private readonly MemoryMappedFile _map;
    private readonly MemoryMappedViewAccessor _view;
    private readonly string _pipe;
    private static readonly List<HostRecording> Pending = new();
    private int _pid;

    private HostRecording(MemoryMappedFile map, string pipe)
    {
        _map = map;
        _pipe = pipe;
        try { _view = map.CreateViewAccessor(); }
        catch { map.Dispose(); throw; }
    }

    public static HostRecording? Prepare(ProcessStartInfo start, string pipe)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            lock (Pending)
            {
                if (Pending.Count >= 4) return null;
                var owner = new HostRecording(MemoryMappedFile.CreateNew(pipe+"-db11", Header+(Capacity+Reserve)*Size), pipe);
                Pending.Add(owner);
                start.Environment[Variable] = pipe;
                return owner;
            }
        }
        catch (Exception) { return null; } // Original compact recording remains available.
    }
    public void Started(int pid) => _pid = pid;
    internal static HostRecording? Connect()
    {
        string? pipe = Environment.GetEnvironmentVariable(Variable);
        if (!OperatingSystem.IsWindows() || pipe == null || !pipe.StartsWith("DriveBench-") ||
            !Guid.TryParseExact(pipe[11..], "N", out _)) return null;
        try
        {
            var writer = new HostRecording(MemoryMappedFile.OpenExisting(pipe+"-db11"), pipe);
            writer._view.Write(0, Magic);
            return writer;
        }
        catch (Exception) { return null; }
    }
    internal static HostRecording Fixture(int pid=0)
    {
        var map=new HostRecording(MemoryMappedFile.CreateNew(null, Header+(Capacity+Reserve)*Size), "fixture");
        map._view.Write(0,Magic);
        if (pid!=0) { map.Started(pid); lock(Pending) Pending.Add(map); }
        return map;
    }

    // Disjoint slots, one writer per slot. Reader runs only after process retirement.
    internal void Store(int index, LatencyTrace.Sample s, long previous)
    {
        var row = new Row { Session=s.Session, Sequence=s.Sequence, A=s.A, B=s.B, C=s.C, D=s.D,
            E=s.E, F=s.F, G=s.G, Previous=previous, Flags=s.Flags, Stage=(int)s.Kind };
        long offset = Header + index*Size;
        _view.Write(offset, ref row);
        _view.Write(offset+CommitOffset, 1);
    }
    internal void Worker(int slot,int tid) => _view.Write(16+slot*4,tid);
    internal void ReadWorkers(int[] workers)
    {
        workers[6]=_view.ReadInt32(16);
        workers[7]=_view.ReadInt32(20);
    }
    internal void Seal(int total, int late)
    {
        _view.Write(4, total);
        _view.Write(8, late);
        _view.Write(12, Magic);
    }
    internal bool Expand(TextWriter output)
    {
        bool sealedRows = _view.ReadInt32(12)==Magic;
        int total = sealedRows ? _view.ReadInt32(4) : Capacity;
        int late = sealedRows ? _view.ReadInt32(8) : Reserve;
        int saved = WriteLane(0, Math.Min(total,Capacity), "db11");
        output.WriteLine($"db11-coverage,{(sealedRows ? total : -1)},{saved}");
        int extras = WriteLane(Capacity, Math.Min(late,Reserve), "db11-tail");
        output.WriteLine($"db11-tail-coverage,{(sealedRows ? late : -1)},{extras}");
        return sealedRows && saved==Math.Min(total,Capacity) && extras==Math.Min(late,Reserve);

        int WriteLane(int start, int length, string tag)
        {
            int written = 0;
            Span<char> line = stackalloc char[512];
            for (int i=0;i<length;i++)
            {
                _view.Read(Header+(start+i)*Size, out Row r);
                if (r.Ready!=1) continue;
                if (!line.TryWrite(System.Globalization.CultureInfo.InvariantCulture,
                    $"{tag},{(Stage)r.Stage},{r.Session},{r.Sequence},{_pipe},{r.A},{r.B},{r.C},{r.D},{r.E},{r.F},{r.G},{r.Flags}", out int lengthUsed))
                    continue;
                output.Write(line[..lengthUsed]);
                if (start!=0) output.Write($",{r.Previous}");
                output.WriteLine();
                written++;
            }
            return written;
        }
    }
    public static void FinalizeAll(string directory)
    {
        HostRecording[] pending;
        lock (Pending) { pending=Pending.ToArray(); Pending.Clear(); }
        foreach (var owner in pending)
        {
            try
            {
                using var handle = owner;
                if (owner._pid==0 || owner._view.ReadInt32(0)!=Magic) continue;
                string prefix = $"drivebench-latency-host-{owner._pid}-";
                string? original = Directory.EnumerateFiles(directory, prefix+"*.csv").FirstOrDefault();
                if (original!=null && File.GetAttributes(original).HasFlag(FileAttributes.ReparsePoint)) continue;
                string path = original ?? Path.Combine(directory,prefix+"recovered.csv");
                string temp = path+".handoff.partial";
                bool complete;
                using (var output = new StreamWriter(new FileStream(temp,FileMode.CreateNew,FileAccess.Write)))
                {
                    if (original!=null) output.Write(File.ReadAllText(original));
                    else
                    {
                        output.WriteLine("drivebench-latency-minimal-v1,host");
                        output.WriteLine("db11-policy,"+InjectionRecording.Policy);
                    }
                    complete = owner.Expand(output);
                }
                if (complete && original!=null) File.Move(temp,path,true);
                else if (original!=null) File.Move(original,path+".summary.partial");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A failed expansion must not prevent bundling surviving recordings.
                Debug.WriteLine(e.Message);
            }
        }
    }
    public void Dispose() { _view.Dispose(); _map.Dispose(); }
}
#endif
