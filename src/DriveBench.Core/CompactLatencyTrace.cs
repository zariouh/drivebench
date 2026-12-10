using System.Globalization;

namespace DriveBench.Core;

// Each stage owns a small aggregate and an exceptional-event tail. The guard is a
// try-claim, so an overlapping writer or an export can omit a sample but cannot block a worker.
internal sealed class CompactLatencyTrace
{
    internal const int EvidenceCapacity = 128;
    private static readonly long[] Bounds = [100, 250, 500, 1000, 2000, 5000, 10_000, 15_000,
        20_000, 25_000, 30_000, 40_000, 50_000, 75_000, 100_000, 150_000, 200_000];
    private readonly Lane[] _lanes = Enum.GetValues<LatencyTrace.Stage>().Select(_ => new Lane()).ToArray();

    private sealed class Metric
    {
        private readonly long[] _histogram = new long[Bounds.Length + 1];
        private long _max;
        internal void Add(long us)
        {
            if (us < 0) return;
            int bin = 0;
            while (bin < Bounds.Length && us >= Bounds[bin]) bin++;
            _histogram[bin]++;
            if (us > _max) _max = us;
        }
        internal void Write(TextWriter output, string stage, int metric)
        {
            if (_max == 0 && _histogram[0] == 0) return;
            output.WriteLine(FormattableString.Invariant($"metric,{stage},{metric},{_max},{string.Join(",", _histogram)}"));
        }
    }

    private sealed class Lane
    {
        internal int Busy;
        internal long Omitted, Count, Armed, Exceptions, Missing, Duplicate, Reordered, NewUpdates;
        internal long FirstArmed, LastArmed;
        private ulong _seen;
        internal ulong Session, High, LastSequence;
        internal string? Pipe;
        internal long PreviousUs, PreviousNewUs;
        internal bool PreviousArmed;
        internal readonly LatencyTrace.Sample[] Evidence = new LatencyTrace.Sample[EvidenceCapacity];
        internal readonly Metric[] Metrics = Enumerable.Range(0, 6).Select(_ => new Metric()).ToArray();
        internal readonly long[] Categories = new long[256];
        internal readonly long[] ArmedCategories = new long[256];

        internal void ArmedAt(long at)
        {
            Armed++;
            if (FirstArmed == 0) FirstArmed = at;
            LastArmed = at;
        }
        internal void TrackSequence(ulong sequence)
        {
            if (High == 0)
            {
                High = sequence;
                _seen = 1;
            }
            else if (sequence > High)
            {
                ulong advance = sequence - High;
                Missing += (long)Math.Min(advance - 1, (ulong)long.MaxValue);
                _seen = advance < 64 ? _seen << (int)advance | 1UL : 1UL;
                High = sequence;
            }
            else
            {
                ulong behind = High - sequence;
                if (behind < 64 && (_seen & 1UL << (int)behind) != 0) Duplicate++;
                else
                {
                    Reordered++;
                    if (behind < 64) _seen |= 1UL << (int)behind;
                }
            }
        }
    }

    internal void Add(LatencyTrace.Sample sample)
    {
        var lane = _lanes[(int)sample.Kind];
        if (Interlocked.CompareExchange(ref lane.Busy, 1, 0) != 0)
        {
            Interlocked.Increment(ref lane.Omitted);
            return;
        }
        try
        {
            lane.Count++;
            lane.Pipe = sample.Pipe;
            var m = lane.Metrics;
            bool exceptional = true;
            switch (sample.Kind)
            {
                case LatencyTrace.Stage.Receiver:
                    if (sample.Session != lane.Session)
                    {
                        lane.Session = sample.Session;
                        lane.PreviousUs = 0;
                        lane.High = 0;
                        lane.PreviousArmed = false;
                    }
                    bool armed = (sample.Flags & 4) != 0;
                    long gap = lane.PreviousUs == 0 ? 0 : sample.A - lane.PreviousUs;
                    bool armedGap = armed && lane.PreviousArmed && gap > 0;
                    if (armed) lane.ArmedAt(sample.A);
                    if (armedGap) m[0].Add(gap);
                    long queue = sample.B - sample.A;
                    m[1].Add(queue); m[2].Add(sample.C - sample.B);
                    m[3].Add(sample.D - sample.C); m[4].Add(sample.E - sample.D);
                    CountCategory(lane, sample.Flags >> 8);
                    if (armed) lane.ArmedCategories[(sample.Flags >> 8) & 255]++;
                    exceptional = (armedGap && gap >= 40_000) || queue >= 20_000 ||
                        (sample.Flags & 1) == 0 && armed || (lane.High != 0 && sample.Sequence != lane.High + 1);
                    lane.TrackSequence(sample.Sequence);
                    lane.PreviousUs = sample.A;
                    lane.PreviousArmed = armed;
                    sample = sample with { F = gap };
                    break;
                case LatencyTrace.Stage.Bridge:
                    lane.Session = sample.Session;
                    if (sample.D != 0) m[0].Add(sample.B - sample.D);
                    m[1].Add(sample.C - sample.B);
                    exceptional = sample.C - sample.B >= 10_000 || sample.D != 0 && sample.B - sample.D >= 10_000;
                    break;
                case LatencyTrace.Stage.HostRead:
                    m[0].Add(sample.A - sample.B);
                    if (sample.C != 0) m[1].Add(sample.C - sample.A);
                    exceptional = sample.A - sample.B >= 10_000 || sample.C != 0 && sample.C - sample.A >= 5_000;
                    break;
                case LatencyTrace.Stage.HostCompleted:
                    bool active = (sample.Flags & 15) == (int)LeaseState.Armed;
                    long completionGap = lane.PreviousUs == 0 ? 0 : sample.C - lane.PreviousUs;
                    bool newSequence = active && sample.Sequence != 0 && sample.Sequence != lane.LastSequence;
                    long updateGap = newSequence && lane.PreviousNewUs != 0 ? sample.C - lane.PreviousNewUs : 0;
                    if (active) lane.ArmedAt(sample.C);
                    if (active && lane.PreviousArmed && completionGap > 0) m[0].Add(completionGap);
                    if (updateGap > 0) m[1].Add(updateGap);
                    m[2].Add(sample.B - sample.A); m[3].Add(sample.C - sample.B);
                    if (sample.F != 0) m[4].Add(sample.D - sample.F); // movement eligible to selection
                    CountCategory(lane, sample.Flags >> 8);
                    exceptional = completionGap >= 50_000 || updateGap >= 50_000 ||
                        sample.C - sample.B >= 5_000 || sample.B - sample.A >= 5_000;
                    if (newSequence)
                    {
                        lane.LastSequence = sample.Sequence;
                        lane.PreviousNewUs = sample.C;
                        lane.NewUpdates++;
                    }
                    if (!active) lane.PreviousNewUs = 0;
                    lane.PreviousUs = sample.C;
                    lane.PreviousArmed = active;
                    sample = sample with { F = completionGap, G = updateGap };
                    break;
                case LatencyTrace.Stage.HostMovementWait:
                    // 0 cancellation, 1 input, 2 native timer, 3 timeout. Bit 2 means armed native timer.
                    CountCategory(lane, sample.Flags);
                    int cause = sample.Flags & 3;
                    long overshoot = Math.Max(0, sample.C - sample.B);
                    if (cause is 2 or 3) m[0].Add(overshoot);
                    if (cause == 2) m[1].Add(overshoot);
                    if (cause == 3 && sample.Flags == 3) m[2].Add(overshoot);
                    if (sample.Flags == 7) m[3].Add(overshoot);
                    exceptional = cause is 2 or 3 && overshoot >= 5_000;
                    break;
                case LatencyTrace.Stage.FeedbackSent:
                    if (sample.Session == lane.Session && lane.PreviousUs != 0) m[0].Add(sample.B - lane.PreviousUs);
                    m[1].Add(sample.B - sample.A);
                    m[2].Add(sample.C - sample.B);
                    exceptional = (sample.Session == lane.Session && lane.PreviousUs != 0 &&
                        sample.B - lane.PreviousUs >= 100_000) || sample.B - sample.A >= 50_000;
                    lane.Session = sample.Session;
                    lane.PreviousUs = sample.B;
                    break;
                case LatencyTrace.Stage.FeedbackProcessing:
                    lane.Session = sample.Session;
                    m[0].Add(sample.B - sample.A); // generation to worker dequeue
                    m[1].Add(sample.D - sample.C); // lateness beyond pacing and generation
                    m[2].Add(sample.C - sample.A); // intentional pacing remainder
                    exceptional = sample.B - sample.A >= 30_000 || sample.D - sample.C >= 30_000;
                    break;
                case LatencyTrace.Stage.FeedbackDeadlineWait:
                    lane.Session = sample.Session;
                    CountCategory(lane, sample.Flags);
                    if (sample.Flags is 3 or 4)
                        m[sample.Flags - 3].Add(Math.Max(0, sample.C - sample.B));
                    exceptional = sample.D != 0 || sample.Flags is 3 or 4 && sample.C - sample.B >= 5_000;
                    break;
                case LatencyTrace.Stage.FeedbackScheduler:
                    lane.Session = sample.Session;
                    CountCategory(lane, sample.Flags);
                    if (sample.Flags is 2 or 3)
                    {
                        m[0].Add(sample.A); // Candidate availability to send call.
                        m[1].Add(sample.B); // Intentional wait.
                        m[2].Add(sample.C); // Lateness past the selected deadline.
                        m[3].Add(sample.D); // Status encoding and authentication.
                        m[4].Add(sample.E); // Neutral proof age lower bound.
                        m[5].Add(sample.F); // Neutral proof age upper bound.
                    }
                    exceptional = sample.Flags == 6 || sample.Flags is 2 or 3 && sample.C >= 25_000;
                    break;
                case LatencyTrace.Stage.FeedbackOverwrite:
                case LatencyTrace.Stage.FeedbackCoalesced:
                    lane.Session = sample.Session;
                    exceptional = false; // Count ordinary drops without creating a checkpoint or history.
                    break;
                case LatencyTrace.Stage.SafetyEvent:
                    lane.Session = sample.Session;
                    CountCategory(lane, sample.Flags);
                    break;
            }
            if (exceptional) lane.Evidence[(int)(lane.Exceptions++ % EvidenceCapacity)] = sample;
        }
        finally { Volatile.Write(ref lane.Busy, 0); }
    }

    private static void CountCategory(Lane lane, int category)
    {
        if ((uint)category < lane.Categories.Length) lane.Categories[category]++;
    }

    internal void Write(TextWriter output)
    {
        output.WriteLine("histogram_upper_bounds_exclusive_us," + string.Join(",", Bounds) + ",inf");
        for (int i = 0; i < _lanes.Length; i++)
        {
            var lane = _lanes[i];
            string stage = ((LatencyTrace.Stage)i).ToString();
            if (Interlocked.CompareExchange(ref lane.Busy, 1, 0) != 0)
            {
                output.WriteLine($"unavailable,{stage},writer-active-at-export");
                continue;
            }
            try
            {
                if (lane.Count == 0 && lane.Omitted == 0) continue;
                output.WriteLine(FormattableString.Invariant($"coverage,{stage},{lane.Count},{lane.Armed},{lane.Exceptions},{Math.Max(0, lane.Exceptions - EvidenceCapacity)},{lane.Omitted},{lane.Missing},{lane.Duplicate},{lane.Reordered},{lane.NewUpdates},{lane.FirstArmed},{lane.LastArmed}"));
                output.WriteLine(FormattableString.Invariant($"identity,{stage},{lane.Session},{lane.Pipe}"));
                for (int j = 0; j < lane.Metrics.Length; j++) lane.Metrics[j].Write(output, stage, j);
                for (int j = 0; j < lane.Categories.Length; j++)
                {
                    if (lane.Categories[j] != 0) output.WriteLine($"category,{stage},{j},{lane.Categories[j]}");
                    if (lane.ArmedCategories[j] != 0) output.WriteLine($"category,{stage}Armed,{j},{lane.ArmedCategories[j]}");
                }
                for (long j = Math.Max(0, lane.Exceptions - EvidenceCapacity); j < lane.Exceptions; j++)
                {
                    var row = lane.Evidence[(int)(j % EvidenceCapacity)];
                    output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"outlier,{stage},{row.Session},{row.Sequence},{row.Pipe},{row.A},{row.B},{row.C},{row.D},{row.E},{row.F},{row.G},{row.Flags}"));
                }
            }
            finally { Volatile.Write(ref lane.Busy, 0); }
        }
    }
}
