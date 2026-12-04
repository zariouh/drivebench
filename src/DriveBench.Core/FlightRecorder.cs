using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;

namespace DriveBench.Core;

public enum FlightKind
{
    SESSION, CONTROL, LIFECYCLE, WIFI, INPUT_CAPTURE, INPUT_PUBLISHED, SENDER_WAKE,
    INPUT_PLAN, INPUT_SEND_START, INPUT_SEND_END, INPUT_ARRIVAL, INPUT_ADMISSION,
    FEEDBACK_DUE, FEEDBACK_ENQUEUE, FEEDBACK_OVERWRITE, FEEDBACK_DEQUEUE,
    FEEDBACK_COALESCE, FEEDBACK_ENCODED, FEEDBACK_SEND_START, FEEDBACK_SEND_END, FEEDBACK_RECEIPT,
    PROOF, RESUME_ELIGIBILITY, RESUME_UI, RESUME_REQUEST, PAUSE, RECOVERY,
    HOST_BRIDGE, HOST_FRAME, HOST_ITERATION, HOST_WAIT_START, HOST_WAIT_RETURN,
    HOST_SUBMIT_START, HOST_SUBMIT_END, HOST_READBACK_START, HOST_READBACK_END,
    HOST_COMPLETED, HOST_WATCHDOG, HOST_STATE, POWER, GAP, FAILURE,
    ADMISSION_WORKER_START, ADMISSION_WORKER_EXIT, ADMISSION_SOCKET_READ, ADMISSION_READER_DROP,
    ADMISSION_PUBLISHED, ADMISSION_SET_ENTER, ADMISSION_SET_RETURN, ADMISSION_RING_CHECK,
    ADMISSION_WAIT_ENTER, ADMISSION_WAIT_RETURN, ADMISSION_CONSUME_ENTER, ADMISSION_DEQUEUED,
    ADMISSION_PROCESS_CALL, ADMISSION_PROCESS_ENTER, ADMISSION_PROCESS_RETURN
}

public enum FlightReason
{
    NONE, START, END, ACCEPTED, REJECTED, EXPIRED, DUPLICATE, WRONG_EPOCH, INELIGIBLE,
    UNKNOWN_ECHO, FEEDBACK_STALE, RELEASE_NOT_ACKNOWLEDGED, NOT_READY, SESSION_CHANGED,
    TIMEOUT, CANCELLED, AUTHENTICATION, SOCKET, QUEUE, INPUT_DELAY, SENDER_LATE,
    FEEDBACK_GAP, SCHEDULER_LATE, WATCHDOG, STOP, SUSPEND, ARM, RECOVERED,
    FOCUS, BACKGROUND, FOREGROUND, DISPLAY, SYSTEM_SUSPEND, SYSTEM_RESUME,
    POWER_STATUS, IPC, GYRO, DISCONNECTING, ACTIVE
}

public readonly record struct FlightEvent(long Order, long TimeUs, FlightKind Kind, FlightReason Reason,
    ulong Session, long Epoch, ulong Input, ulong Feedback, long A, long B, long C, long D, int Flags);

/// <summary>Bounded multi-producer history. Writers try once. A reader validates each copy.</summary>
public sealed class FlightRing
{
    private struct Slot { public long Stamp; public FlightEvent Event; }
    private readonly Slot[] _slots;
    private long _next, _overwritten, _contended;
    public int Capacity => _slots.Length;
    public long Attempts => Interlocked.Read(ref _next);
    public long Overwritten => Interlocked.Read(ref _overwritten);
    public long Contended => Interlocked.Read(ref _contended);
    public FlightRing(int capacity)
    {
        if (capacity < 2 || (capacity & (capacity - 1)) != 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _slots = new Slot[capacity];
    }
    public void Record(FlightEvent value)
    {
        long order = Interlocked.Increment(ref _next);
        ref Slot slot = ref _slots[(int)(order & (_slots.Length - 1))];
        long previous = Volatile.Read(ref slot.Stamp);
        if (previous < 0 || previous >= order || Interlocked.CompareExchange(ref slot.Stamp, -order, previous) != previous)
        { Interlocked.Increment(ref _contended); return; }
        slot.Event = value with { Order = order };
        Volatile.Write(ref slot.Stamp, order);
        if (previous != 0) Interlocked.Increment(ref _overwritten);
    }
    public FlightEvent[] Snapshot(int limit, out int unavailable)
        => Snapshot(limit, out unavailable, out _);

    public FlightEvent[] Snapshot(int limit, out int unavailable, out long last)
    {
        last = Attempts;
        int count = (int)Math.Min(last, Math.Min(Capacity, limit));
        var result = new FlightEvent[count];
        int written = 0;
        for (long i = last - count + 1; i <= last; i++)
        {
            ref Slot slot = ref _slots[(int)(i & (_slots.Length - 1))];
            if (Volatile.Read(ref slot.Stamp) != i) continue;
            FlightEvent value = slot.Event;
            Thread.MemoryBarrier();
            if (Volatile.Read(ref slot.Stamp) == i) result[written++] = value;
        }
        unavailable = count - written;
        if (written != count) Array.Resize(ref result, written);
        return result;
    }
}

public static class FlightRecording
{
    public const bool Enabled =
#if DRIVEBENCH_FLIGHT_RECORDER
        true;
#else
        false;
#endif
    public const bool HostEnabled =
#if DRIVEBENCH_HOST_FLIGHT_RECORDER
        true;
#else
        false;
#endif
    public const string CandidateLabel = LatencyTrace.MinimalBuild ? "Minimal diagnostics experiment" : Enabled
        ? (HostEnabled ? "A — Recorder On" : "Containment — Receiver On / Host Off")
        : (HostEnabled ? "H — Receiver Off / Host On" : "B — Recorder Off");

    [Conditional("DRIVEBENCH_FLIGHT_RECORDER")]
    public static void Record(FlightKind kind, long at, ulong session = 0, long epoch = 0, ulong input = 0,
        ulong feedback = 0, long a = 0, long b = 0, long c = 0, long d = 0, int flags = 0,
        FlightReason reason = FlightReason.NONE, bool incident = false) =>
        FlightRecorder.Receiver.Add(kind, at, session, epoch, input, feedback, a, b, c, d, flags, reason, incident);
}

public sealed class FlightRecorder
{
    public static long NowUs => (long)(Stopwatch.GetTimestamp() * (1_000_000d / Stopwatch.Frequency));
    public static FlightRecorder Receiver => ReceiverInstance.Value;
    private static class ReceiverInstance
    {
        private static readonly Assembly? Entry = Assembly.GetEntryAssembly();
        internal static readonly FlightRecorder Value = new("receiver",
            Entry?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ??
                Entry?.GetName().Version?.ToString() ?? "unknown", 32768,
            Entry?.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(attribute => attribute.Key == "SourceRevision")?.Value);
    }
    private readonly FlightRing _events, _incidents = new(256);
    private readonly long[] _last = new long[Enum.GetValues<FlightKind>().Length * Enum.GetValues<FlightReason>().Length];
    private readonly long[] _first = new long[Enum.GetValues<FlightKind>().Length * Enum.GetValues<FlightReason>().Length];
    private readonly long[] _counts = new long[Enum.GetValues<FlightKind>().Length * Enum.GetValues<FlightReason>().Length];
    private static readonly int ReasonCount = Enum.GetValues<FlightReason>().Length;
    private long _incidentCount;
    public long IncidentCount => Interlocked.Read(ref _incidentCount);
    public string Component { get; }
    public string Version { get; }
    public string Run { get; } = Guid.NewGuid().ToString("N");
    private readonly long _anchorUs = NowUs;
    private readonly DateTimeOffset _anchorUtc = DateTimeOffset.UtcNow;
    private readonly string? _sourceRevision;
    public FlightRecorder(string component, string version, int capacity, string? sourceRevision = null)
    { Component = component; Version = version; _events = new(capacity); _sourceRevision = sourceRevision; }
    public void Add(FlightKind kind, long at, ulong session = 0, long epoch = 0, ulong input = 0,
        ulong feedback = 0, long a = 0, long b = 0, long c = 0, long d = 0, int flags = 0,
        FlightReason reason = FlightReason.NONE, bool incident = false)
    {
        var value = new FlightEvent(0, at, kind, reason, session, epoch, input, feedback, a, b, c, d, flags);
        _events.Record(value);
        if (!incident) return;
        int key = (int)kind * ReasonCount + (int)reason;
        Interlocked.Increment(ref _incidentCount);
        Interlocked.Increment(ref _counts[key]);
        Interlocked.CompareExchange(ref _first[key], at, 0);
        long prior = Interlocked.Exchange(ref _last[key], at);
        if (prior == 0 || at - prior >= 2_000_000) _incidents.Record(value);
    }
    public void WriteZip(Stream destination, int limit, IReadOnlyList<HostFlightSnapshot>? hosts = null,
        string? prior = null, string? recentIncident = null)
        => WriteZip(destination, limit, hosts, prior, recentIncident, null);

    internal void WriteZip(Stream destination, int limit, IReadOnlyList<HostFlightSnapshot>? hosts,
        string? prior, string? recentIncident, Action<ZipArchive>? additional)
    {
        var events = _events.Snapshot(limit, out int missed);
        var incidents = _incidents.Snapshot(256, out int missedIncidents);
        using var zip = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        Json(zip, "manifest.json", new { schema = 1, component = Component, build = Version, source_revision = _sourceRevision, run = Run,
            recorder_configuration = FlightRecording.CandidateLabel,
            pid = Environment.ProcessId, clock = OperatingSystem.IsWindows() ? "windows-qpc-us" : "local-stopwatch-us",
            qpc_frequency = Stopwatch.Frequency, anchor_us = _anchorUs, anchor_utc = _anchorUtc,
            os = Environment.OSVersion.VersionString, architecture = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString(),
            logical_cpus = Environment.ProcessorCount, detail = "bounded local events", detailed = true, history_capacity = _events.Capacity });
        using (var w = Writer(zip, "summary.txt"))
            w.WriteLine($"DriveBench {Component} {Version}\n{events.Length} recent events, {IncidentCount} incident observations.\nOrder is reservation order. Time is monotonic and local. No payloads, endpoints or secrets. Socket submission is not delivery.");
        Json(zip, "timing-summary.json", new { events = events.Length, attempts = _events.Attempts,
            overwritten = _events.Overwritten, contended = _events.Contended, unavailable = missed,
            incident_attempts = _incidents.Attempts, incident_overwritten = _incidents.Overwritten,
            incident_contended = _incidents.Contended, incident_unavailable = missedIncidents,
            local_metrics = new {
                ingress_queue_us = Stats(events, FlightKind.INPUT_ADMISSION, e => e.A),
                ingress_gate_us = Stats(events, FlightKind.INPUT_ADMISSION, e => e.B),
                feedback_generation_late_us = Stats(events, FlightKind.FEEDBACK_DUE, e => e.B),
                feedback_timer_late_us = Stats(events, FlightKind.FEEDBACK_SEND_START, e => e.C),
                feedback_submit_us = Stats(events, FlightKind.FEEDBACK_SEND_END, e => e.A, FlightReason.ACCEPTED)
            },
            duration_us = events.Length == 0 ? 0 : events.Max(e => e.TimeUs) - events.Min(e => e.TimeUs),
            incident_counts = Enumerable.Range(0, _counts.Length).Where(i => Volatile.Read(ref _counts[i]) != 0).Select(i => new {
                kind = ((FlightKind)(i / ReasonCount)).ToString(), reason = ((FlightReason)(i % ReasonCount)).ToString(),
                count = Volatile.Read(ref _counts[i]), first_us = Volatile.Read(ref _first[i]), last_us = Volatile.Read(ref _last[i]) }) });
        WriteEvents(zip, "events.jsonl", events);
        WriteEvents(zip, "incidents.jsonl", incidents, incident: true);
        if (hosts != null)
        {
            Json(zip, "hosts.json", hosts.Select(h => new { h.Build, h.Instance, h.Pid, h.AtUs, h.Epoch,
                h.Reason, h.Progress, h.Timing, h.Unavailable, h.Verification }));
            using var writer = Writer(zip, "host-events.jsonl");
            foreach (var host in hosts)
                foreach (var value in host.Events)
                    WriteEvent(writer, value, host.Instance, host.Pid);
        }
        Include(zip, prior, "previous-run.zip");
        Include(zip, recentIncident, "recent-incident.zip");
        additional?.Invoke(zip);
    }
    private static object Stats(FlightEvent[] events, FlightKind kind, Func<FlightEvent, long> read, FlightReason? reason = null)
    {
        var values = events.Where(e => e.Kind == kind && (reason == null || e.Reason == reason))
            .Select(read).Order().ToArray();
        long? At(double q) => values.Length == 0 ? null : values[(int)Math.Ceiling(q * values.Length) - 1];
        return new { count = values.Length, p50 = At(.5), p95 = At(.95), p99 = At(.99), max = At(1) };
    }
    private static void Include(ZipArchive zip, string? path, string name)
    {
        if (path == null) return;
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (input.Length > 16 * 1024 * 1024) return;
            using var output = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
            input.CopyTo(output);
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }
    private static StreamWriter Writer(ZipArchive zip, string name) =>
        new(zip.CreateEntry(name, CompressionLevel.Fastest).Open());
    private static void Json<T>(ZipArchive zip, string name, T value)
    {
        using var stream = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
        JsonSerializer.Serialize(stream, value);
    }
    private static void WriteEvents(ZipArchive zip, string name, FlightEvent[] events, bool incident = false)
    {
        using var writer = Writer(zip, name);
        foreach (var value in events) WriteEvent(writer, value, incident: incident);
    }
    private static void WriteEvent(StreamWriter writer, FlightEvent e, string? host = null, int pid = 0, bool incident = false)
    {
        writer.WriteLine(JsonSerializer.Serialize(new { order = e.Order, time_us = e.TimeUs, kind = e.Kind.ToString(),
            reason = e.Reason.ToString(), session = e.Session.ToString(), epoch = e.Epoch,
            input_seq = e.Input.ToString(), feedback_seq = e.Feedback.ToString(),
            a = e.A, b = e.B, c = e.C, d = e.D, flags = e.Flags, host, pid,
            incident_id = incident ? e.Order : (long?)null,
            severity = incident ? e.Kind == FlightKind.HOST_WATCHDOG ? "critical" : "warning" : null }));
    }
}
public sealed record HostVerificationHistory(HostStatus Latest, HostStatus[] Transitions);
public sealed record HostFlightSnapshot(string Build, string Instance, int Pid, long AtUs, long Epoch,
    string Reason, string Progress, string? Timing, FlightEvent[] Events, int Unavailable,
    HostVerificationHistory? Verification = null);
