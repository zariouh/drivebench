using System.Buffers.Binary;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using DriveBench.Core;

namespace DriveBench.Transport;

/// <summary>Opt-in evidence for one receive worker pair. Never used for input decisions.</summary>
public sealed class AdmissionTrace
{
    public const string EnvironmentVariable = "DRIVEBENCH_ADMISSION_TRACE";
    internal const long ThresholdUs = 25_000;
    private const long PostWindowUs = 250_000;
    private const int PostRecordsPerWorker = 256;
    private const int LaneCapacity = 2048;

    // One writer per lane. No shared record-order counter on the intake path.
    private sealed class Lane
    {
        internal readonly FlightRing History = new(LaneCapacity);
        internal int NativeTid, ManagedTid, PostRecords;
        internal bool Closed, Exited;
    }
    private readonly Lane _reader = new(), _consumer = new();
    private readonly AdmissionClockMarker _clock = AdmissionClockMarker.Log;
    private readonly string _run = Guid.NewGuid().ToString("N");
    private long _incidentUs, _incidentReadUs, _incidentOrdinal;
    private Header _packet, _incidentPacket;
    private long _ordinal, _readUs, _head, _tail;

    internal readonly record struct Header(ulong Session, ulong Sequence, uint Epoch)
    {
        // These are unverified correlation fields. Admission alone validates authenticity.
        internal static Header Read(ReadOnlySpan<byte> bytes) =>
            (bytes.Length == InputPacket.Size && bytes[..6].SequenceEqual("DRC1\u0001\u0001"u8) ||
             bytes.Length == InputPacket.ButtonSize && bytes[..6].SequenceEqual("DRC1\u0004\u0001"u8))
            ? new(BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..]),
                BinaryPrimitives.ReadUInt64LittleEndian(bytes[16..]), BinaryPrimitives.ReadUInt32LittleEndian(bytes[40..]))
            : default;
    }

    public bool HasIncident => Volatile.Read(ref _incidentUs) != 0;

    internal void Start(bool reader)
    {
        var lane = reader ? _reader : _consumer;
        Volatile.Write(ref lane.NativeTid, OperatingSystem.IsWindows() ? (int)GetCurrentThreadId() : 0);
        Volatile.Write(ref lane.ManagedTid, Environment.CurrentManagedThreadId);
        Add(lane, FlightKind.ADMISSION_WORKER_START, 0, default, -1, 0, 0, 0, 0);
    }

    internal void Exit(bool reader)
    {
        var lane = reader ? _reader : _consumer;
        Add(lane, FlightKind.ADMISSION_WORKER_EXIT, 0, default, -1, 0, 0, 0, 0);
        Volatile.Write(ref lane.Exited, true);
    }

    internal void Reader(FlightKind kind, Header packet, long ordinal, long head, long tail, long readUs,
        int flags = 0, long timeUs = 0) => Add(_reader, kind, timeUs, packet, ordinal, head, tail, readUs, flags);

    internal void Ring(FlightKind kind, long head, long tail, int flags = 0) =>
        Add(_consumer, kind, 0, default, -1, head, tail, 0, flags);

    internal void BeginConsume(byte[] bytes, long ordinal, long head, long readUs)
    {
        _packet = Header.Read(bytes); _ordinal = ordinal; _head = head; _tail = ordinal; _readUs = readUs;
        Consumer(FlightKind.ADMISSION_CONSUME_ENTER);
    }

    internal void Dequeued(long head, long tail)
    {
        _head = head; _tail = tail;
        Consumer(FlightKind.ADMISSION_DEQUEUED);
    }

    internal void Consumer(FlightKind kind, long timeUs = 0) =>
        Add(_consumer, kind, timeUs, _packet, _ordinal, _head, _tail, _readUs, 0);

    internal void ProcessEntered(long timeUs)
    {
        Consumer(FlightKind.ADMISSION_PROCESS_ENTER, timeUs);
        if (_incidentUs != 0 || timeUs - _readUs <= ThresholdUs) return;
        // The consumer is the only trigger writer. Publish once after the trigger metadata.
        _incidentReadUs = _readUs;
        _incidentOrdinal = _ordinal;
        _incidentPacket = _packet;
        Volatile.Write(ref _incidentUs, timeUs);
    }

    private void Add(Lane lane, FlightKind kind, long timeUs, Header packet, long ordinal, long head, long tail,
        long readUs, int flags)
    {
        if (lane.Closed) return;
        if (timeUs == 0) timeUs = MonoClock.Us;
        long incident = Volatile.Read(ref _incidentUs);
        if (incident != 0)
        {
            if (timeUs - incident > PostWindowUs || lane.PostRecords >= PostRecordsPerWorker)
            {
                Volatile.Write(ref lane.Closed, true);
                return;
            }
            lane.PostRecords++;
        }
        lane.History.Record(new(0, timeUs, kind, FlightReason.NONE, packet.Session, packet.Epoch, packet.Sequence,
            0, head, tail, ordinal, readUs, flags));
    }

    /// <summary>Called by the existing export task. A live snapshot can have explicitly counted holes.</summary>
    public void WriteZipEntries(ZipArchive zip) => WriteZipEntries(zip, "admission");

    internal void WriteZipEntries(ZipArchive zip, string directory)
    {
        long incident = Volatile.Read(ref _incidentUs);
        long exported = MonoClock.Us;
        bool markerEnabled = _clock.IsEnabled(EventLevel.Informational, EventKeywords.None);
        long before = Stopwatch.GetTimestamp();
        if (markerEnabled) _clock.ClockCorrelation(before, Stopwatch.Frequency);
        long after = Stopwatch.GetTimestamp();
        var reader = WriteLane(zip, directory, "reader", _reader);
        var consumer = WriteLane(zip, directory, "consumer", _consumer);
        var entry = Assembly.GetEntryAssembly();
        using var manifest = zip.CreateEntry($"{directory}/manifest.json", CompressionLevel.Fastest).Open();
        JsonSerializer.Serialize(manifest, new
        {
            schema = 1, run = _run, pid = Environment.ProcessId,
            receiver_version = entry?.GetName().Version?.ToString(), receiver_mvid = entry?.ManifestModule.ModuleVersionId,
            transport_mvid = typeof(AdmissionTrace).Module.ModuleVersionId,
            clock = OperatingSystem.IsWindows() ? "windows-qpc-us" : "local-stopwatch-us",
            qpc_frequency = Stopwatch.Frequency, threshold_us = ThresholdUs, exported_us = exported,
            etw_clock_marker_enabled = markerEnabled, etw_marker_qpc_before = before, etw_marker_qpc_after = after,
            post_window_us = PostWindowUs, post_record_limit_per_worker = PostRecordsPerWorker,
            incident_us = incident != 0 ? (long?)incident : null,
            incident_socket_read_us = incident != 0 ? (long?)_incidentReadUs : null,
            incident_ring_ordinal = incident != 0 ? (long?)_incidentOrdinal : null,
            incident_queue_us = incident != 0 ? (long?)(incident - _incidentReadUs) : null,
            incident_wire_session = incident != 0 ? _incidentPacket.Session.ToString() : null,
            incident_wire_sequence = incident != 0 ? _incidentPacket.Sequence.ToString() : null,
            incident_wire_epoch = incident != 0 ? (uint?)_incidentPacket.Epoch : null,
            post_window_elapsed = incident != 0 && exported - incident > PostWindowUs,
            unverified_wire_headers = true, reader, consumer
        });
    }

    private static object WriteLane(ZipArchive zip, string directory, string role, Lane lane)
    {
        int tid = Volatile.Read(ref lane.NativeTid), managedTid = Volatile.Read(ref lane.ManagedTid);
        bool closed = Volatile.Read(ref lane.Closed), exited = Volatile.Read(ref lane.Exited);
        var rows = lane.History.Snapshot(LaneCapacity, out int unavailable, out long order);
        using var writer = new StreamWriter(zip.CreateEntry($"{directory}/{role}.jsonl", CompressionLevel.Fastest).Open());
        foreach (var e in rows)
            writer.WriteLine(JsonSerializer.Serialize(new
            {
                order = e.Order, time_us = e.TimeUs, kind = e.Kind.ToString(), ring_ordinal = e.C,
                head = e.A, tail = e.B, socket_read_us = e.D, flags = e.Flags,
                wire_session = e.Session.ToString(), wire_sequence = e.Input.ToString(), wire_epoch = e.Epoch
            }));
        return new
        {
            tid, managed_tid = managedTid, closed, exited, capacity = LaneCapacity, records = rows.Length,
            snapshot_end_order = order, overwritten_orders = Math.Max(0, order - LaneCapacity),
            unavailable, contended_observed = lane.History.Contended
        };
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetCurrentThreadId();

    [EventSource(Name = "DriveBench-AdmissionDiagnostics", Guid = "7a88fa71-fdd8-4ed7-b451-47bc43a26877")]
    private sealed class AdmissionClockMarker : EventSource
    {
        internal static readonly AdmissionClockMarker Log = new();

        [Event(1, Level = EventLevel.Informational)]
        public void ClockCorrelation(long qpc, long frequency) => WriteEvent(1, qpc, frequency);
    }
}
