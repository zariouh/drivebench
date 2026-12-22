// Independent, append-only lanes after activation. No late traffic evicts startup evidence.
internal sealed class Retention(long frequency)
{
    internal readonly Record[][] Lanes = [new Record[8192], new Record[16384], new Record[32768],
        new Record[49152], new Record[98304], new Record[114688]];
    internal readonly int[] Counts = new int[6];
    internal long Active, Stop = long.MaxValue;
    internal void Add(Record r)
    {
        long active = Volatile.Read(ref Active);
        if (r.Time > Volatile.Read(ref Stop) || active > 0 && r.Time-active >= 45*frequency) return;
        int lane = active == 0 || r.Time < active ? 0 : r.Kind switch
        {
            >= 7 => 1, 4 => 2, 5 or 6 => 3,
            _ => r.Time-active < 8*frequency ? 4 : 5
        };
        var rows=Lanes[lane];
        int i=Counts[lane]++;
        if (lane==0) i%=rows.Length;
        if ((uint)i<rows.Length) rows[i]=r;
    }
    internal int Saved(int lane) => Math.Min(Counts[lane],Lanes[lane].Length);
}
internal readonly record struct Record(long Time, int Kind, int A, int B, int C);

// Single ETW consumer. Suppress short switch pairs before they consume the
// scheduler lanes. Preserve the original timestamps and the actual ready event.
internal sealed class Switches(Retention ring, long frequency)
{
    private struct Pending
    {
        public Record Out, Ready;
        public int Successor, Short;
        public bool Gc;
    }
    private readonly Pending[] _pending = new Pending[9];
    internal int Shed;
    internal int WriterOut, WriterReady, WriterYield;
    internal void ResetGc() => _pending[8] = default;

    internal void Out(int slot, Record row, int successor, bool gc = false)
    {
        if (slot == 3 && row.Time >= ring.Active && row.Time-ring.Active < 45*frequency && row.Time <= ring.Stop)
        {
            WriterOut++;
            if ((row.C >> 8) == 1)
            {
                WriterReady++;
                if ((row.C & 255) == 33) WriterYield++;
            }
        }
        ref var p = ref _pending[slot];
        p.Gc = gc;
        p.Out = row;
        p.Ready = default;
        p.Successor = successor;
    }

    internal void Ready(int slot, Record row) => _pending[slot].Ready = row;

    internal void In(int slot, Record row)
    {
        ref var p = ref _pending[slot];
        if (p.Out.Time == 0 || p.Out.A != row.A) return;
        var start = p.Out;
        p.Out = default;
        // After the startup lane, omit ordinary two-millisecond blocking waits.
        // Keep long stalls, ready delays, yields and GC switches at original resolution.
        long elapsed = row.Time-start.Time;
        bool ordinary = start.Time-ring.Active >= 8*frequency && elapsed < 3*frequency/1000 &&
            (start.C >> 8) != 1 && p.Ready.Time >= start.Time && p.Ready.Time <= row.Time &&
            row.Time-p.Ready.Time < frequency/4000;
        // ReadyThread can be absent. Reserve the final quarter for late incidents.
        bool pressure = !p.Gc && !ordinary && start.Time-ring.Active >= 8*frequency &&
            ring.Counts[5] >= ring.Lanes[5].Length*3/4 && elapsed < 3*frequency/1000 &&
            elapsed >= frequency/4000 && (start.C >> 8) != 1 && p.Ready.Time == 0;
        if (pressure) Shed++;
        if (!p.Gc && (elapsed < frequency/4000 || ordinary || pressure))
        {
            p.Short = Math.Min(32767,p.Short+1);
            return;
        }
        ring.Add(start);
        if (p.Ready.Time >= start.Time && p.Ready.Time <= row.Time) ring.Add(p.Ready);
        ring.Add(row with { C = (p.Short << 16) | p.Successor });
        p.Short = 0;
    }
}
