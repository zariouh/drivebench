using System.Diagnostics;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DriveBench.Core;

/// <summary>Optional latest host timestamps, available to the supervisor before terminating the child.</summary>
public sealed class HostProgressTrace : IDisposable
{
    public const string EnvironmentVariable = "DRIVEBENCH_WATCHDOG_TRACE";
    public enum Point
    {
        FrameRead, SubmitStarted, SubmitReturned, ReadbackCompleted, StatusStarted, StatusCompleted,
        StatusCarriedCompletion, CompletedReportPublished, FrameProcessed, IterationStarted,
        IterationGateAcquired, WaitStarted, WaitReturned, ReadbackStarted, IterationCompleted
    }
    public enum WaitReason { None, IdleProbe, ArmedProbe, MovementSpacing, SourceDeadline, ButtonDeadline }
    public enum WakeReason { None, Timeout, InputChanged, PreciseTimer, Cancelled }
    private enum Detail { OutputThreadId, IterationGap, WaitReason, WaitMilliseconds, PreciseWait, WakeReason }
    private static readonly string[] Labels =
        ["frame-read", "submit-start", "submit-return", "readback-complete", "status-write-start",
         "status-write-complete", "status-carried-completion", "completed-report-published", "frame-processed",
         "iteration-start", "iteration-gate", "wait-start", "wait-return", "readback-start", "iteration-complete"];
    private const int History = 4096;
    private const int RowBytes = 64;
    private static readonly long HistoryStart = (Labels.Length + Enum.GetValues<Detail>().Length) * sizeof(long);
    private const int Frames = 1024;
    private static readonly long FrameStart = HistoryStart + sizeof(long) + History * RowBytes;
    internal static readonly long Size = FlightRecording.HostEnabled ? FrameStart + sizeof(long) + Frames * RowBytes : HistoryStart;
    [StructLayout(LayoutKind.Sequential)]
    private struct Row
    {
        public long AtUs, Epoch, Input, A, B, C;
        public int Kind, Flags;
    }
    private long _nextOutput, _nextFrame;

    // Only the output writer writes this lane. The pipe reader has independent point markers.
    [Conditional("DRIVEBENCH_HOST_FLIGHT_RECORDER")]
    public void RecordOutput(FlightKind kind, long ticks, uint epoch = 0, ulong sequence = 0,
        long a = 0, long b = 0, long c = 0, int flags = 0)
    {
        var row = new Row { AtUs = ToUs(ticks), Epoch = epoch, Input = (long)sequence, A = a,
            B = b, C = c, Kind = (int)kind, Flags = flags };
        WriteRow(HistoryStart, History, ++_nextOutput, ref row);
    }
    [Conditional("DRIVEBENCH_HOST_FLIGHT_RECORDER")]
    public void RecordFrame(long ticks, long processed, uint epoch, ulong sequence, long sent, int flags)
    {
        var row = new Row { AtUs = ToUs(ticks), Epoch = epoch, Input = (long)sequence, A = ToUs(processed - ticks),
            B = ToUs(sent), Kind = (int)FlightKind.HOST_FRAME, Flags = flags };
        WriteRow(FrameStart, Frames, ++_nextFrame, ref row);
    }
    private void WriteRow(long origin, int capacity, long ticket, ref Row row)
    {
        long slot = origin + sizeof(long) + (ticket & (capacity - 1)) * RowBytes;
        _view.Write(slot, -ticket);
        Thread.MemoryBarrier();
        _view.Write(slot + sizeof(long), ref row);
        Thread.MemoryBarrier();
        _view.Write(slot, ticket);
        _view.Write(origin, ticket);
    }
    public FlightEvent[] ReadOutput(int limit, out int unavailable)
    {
#if !DRIVEBENCH_HOST_FLIGHT_RECORDER
        unavailable = 0;
        return [];
#else
        var output = ReadLane(HistoryStart, History, limit, out unavailable);
        var frames = ReadLane(FrameStart, Frames, Math.Min(limit, 512), out int missedFrames);
        unavailable += missedFrames;
        return [.. output, .. frames];
#endif
    }
    private FlightEvent[] ReadLane(long origin, int capacity, int limit, out int unavailable)
    {
        unavailable = 0;
        try
        {
            long end = _view.ReadInt64(origin);
            int count = (int)Math.Min(end, Math.Min(limit, capacity));
            var rows = new FlightEvent[count];
            int written = 0;
            for (long ticket = end - count + 1; ticket <= end; ticket++)
            {
                long slot = origin + sizeof(long) + (ticket & (capacity - 1)) * RowBytes;
                if (_view.ReadInt64(slot) != ticket) continue;
                Thread.MemoryBarrier();
                _view.Read(slot + sizeof(long), out Row row);
                Thread.MemoryBarrier();
                if (_view.ReadInt64(slot) == ticket)
                    rows[written++] = new(ticket, row.AtUs, (FlightKind)row.Kind, (FlightKind)row.Kind switch
                    {
                        FlightKind.HOST_ITERATION when row.A > 100_000 => FlightReason.SCHEDULER_LATE,
                        FlightKind.HOST_WAIT_RETURN when row.C > 25_000 => FlightReason.SCHEDULER_LATE,
                        FlightKind.HOST_SUBMIT_END or FlightKind.HOST_READBACK_END when row.A > 25_000 => FlightReason.TIMEOUT,
                        _ => FlightReason.NONE
                    },
                        0, row.Epoch, (ulong)row.Input, 0, row.A, row.B, row.C, 0, row.Flags);
            }
            unavailable = count - written;
            if (written != count) Array.Resize(ref rows, written);
            return rows;
        }
        catch (ObjectDisposedException) { return []; }
    }
    private static long ToUs(long ticks) => (long)(ticks * (1_000_000d / Stopwatch.Frequency));
    private readonly MemoryMappedFile _map;
    private readonly MemoryMappedViewAccessor _view;

    internal HostProgressTrace(MemoryMappedFile map, MemoryMappedViewAccessor view)
    { _map = map; _view = view; }

    public static HostProgressTrace? TryOpen(string instance, bool supervisor, bool enabled = false)
    {
        if (!FlightRecording.HostEnabled || !OperatingSystem.IsWindows() ||
            (!enabled && Environment.GetEnvironmentVariable(EnvironmentVariable) != "1"))
            return null;
        try { return OpenWindows(instance, supervisor); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        { return null; }
    }
    [SupportedOSPlatform("windows")]
    private static HostProgressTrace OpenWindows(string instance, bool supervisor)
    {
        string name = "Local\\" + instance + "-watchdog-v3";
        var map = supervisor ? MemoryMappedFile.CreateNew(name, Size)
            : MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.ReadWrite);
        try
        {
            return new(map, map.CreateViewAccessor(0, Size,
                supervisor ? MemoryMappedFileAccess.Read : MemoryMappedFileAccess.ReadWrite));
        }
        catch { map.Dispose(); throw; }
    }

    public void Mark(Point point, long ticks)
        => Write((int)point, ticks);

    public void MarkOutputThread()
        => Write(Detail.OutputThreadId, OperatingSystem.IsWindows() ? GetCurrentThreadId() : 0);

    public void MarkIteration(long now, long previous)
    {
        Write(Detail.IterationGap, previous == 0 ? 0 : now - previous);
        Mark(Point.IterationStarted, now);
    }

    public void MarkWaitStart(long now, WaitReason reason, int milliseconds, bool precise)
    {
        Write(Detail.WaitReason, (long)reason);
        Write(Detail.WaitMilliseconds, milliseconds);
        Write(Detail.PreciseWait, precise ? 1 : 0);
        Mark(Point.WaitStarted, now);
    }

    public void MarkWaitReturn(long now, WakeReason reason)
    {
        Write(Detail.WakeReason, (long)reason);
        Mark(Point.WaitReturned, now);
    }

    private void Write(Detail detail, long value) => Write(Labels.Length + (int)detail, value);
    private long Read(Detail detail) => _view.ReadInt64((Labels.Length + (int)detail) * sizeof(long));
    private void Write(int index, long value)
    {
        try { _view.Write(index * sizeof(long), value); }
        catch (ObjectDisposedException) { }
    }
    public string Describe(long now)
    {
        // Sample each field independently. A simultaneous host update can appear after the trip time.
        try
        {
            var parts = new string[Labels.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                long ticks = _view.ReadInt64(i * sizeof(long));
                parts[i] = $"host-{Labels[i]}-age-ms={(ticks == 0 ? "missing" : Ms(now - ticks))}";
            }
            long gap = Read(Detail.IterationGap);
            long waitStart = _view.ReadInt64((int)Point.WaitStarted * sizeof(long));
            long waitReturn = _view.ReadInt64((int)Point.WaitReturned * sizeof(long));
            return " " + string.Join(" ", parts) +
                $" host-output-thread-id={Read(Detail.OutputThreadId)} host-iteration-gap-ms={(gap == 0 ? "missing" : Ms(gap))}" +
                $" host-wait-reason={(WaitReason)Read(Detail.WaitReason)} host-wait-request-ms={Read(Detail.WaitMilliseconds)}" +
                $" host-wait-mode={(Read(Detail.PreciseWait) == 1 ? "precise" : "managed")}" +
                $" host-last-wake={(WakeReason)Read(Detail.WakeReason)}" +
                $" host-last-wait-ms={(waitStart == 0 || waitReturn < waitStart ? "pending-or-missing" : Ms(waitReturn - waitStart))}";
        }
        catch (ObjectDisposedException) { return " host-progress-trace=closed"; }
    }
    public static string Ms(long ticks) => (ticks * (1000d / Stopwatch.Frequency))
        .ToString("F1", CultureInfo.InvariantCulture);
    public void Dispose() { _view.Dispose(); _map.Dispose(); }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetCurrentThreadId();
}
