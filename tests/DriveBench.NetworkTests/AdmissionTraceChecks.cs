using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using DriveBench.Core;
using DriveBench.Transport;

internal static class AdmissionTraceChecks
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly byte[] Key = new byte[32];

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static async Task Run()
    {
        await StallAndOverflow();
        await WrapAndRestart();
        await AuthenticatedLifecycle();
        await CheckJournalExport();
        CheckClockMarker();
    }

    private static async Task StallAndOverflow()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var consumed = new ConcurrentQueue<ulong>();
        var trace = new AdmissionTrace();
        using var socket = Bind();
        using var sender = new UdpClient();
        var destination = (IPEndPoint)socket.LocalEndPoint!;
        var worker = new ReceiveWorker(socket, (bytes, _, _) =>
        {
            trace.ProcessEntered(MonoClock.Us);
            ulong seq = AdmissionTrace.Header.Read(bytes).Sequence;
            if (seq == 1)
            {
                entered.Set();
                Check(release.Wait(Timeout), "Fixture release not signaled");
            }
            consumed.Enqueue(seq);
        }, _ => { }, trace);
        worker.Start();
        try
        {
            await Until(() => Capture(trace).Consumer.Any(r => Kind(r) == "ADMISSION_WAIT_ENTER"));
            Send(sender, destination, 1);
            Check(entered.Wait(Timeout), "Wait-before-signal failed to release consumer");
            for (ulong seq = 2; seq <= 22; seq++) Send(sender, destination, seq);
            await Until(() => worker.Overflow == 5);
            // Only the isolated fixture callback is blocked. Later producer calls continue.
            await Task.Delay(100);
            release.Set();
            await Until(() => consumed.Count == 17 && trace.HasIncident);
            Check(consumed.SequenceEqual(Enumerable.Range(1, 17).Select(i => (ulong)i)), "FIFO/drop-newest changed");
            var snapshot = Capture(trace);
            Check(snapshot.Manifest.GetProperty("incident_ring_ordinal").GetInt64() == 1, "Wrong trigger ordinal");
            long delay = snapshot.Manifest.GetProperty("incident_us").GetInt64() -
                snapshot.Manifest.GetProperty("incident_socket_read_us").GetInt64();
            Check(delay >= 90_000, "Expected at least 90 ms queue delay");
            var reader = ForSequence(snapshot.Reader, 2);
            var consumer = ForSequence(snapshot.Consumer, 2);
            Check(reader.Select(Kind).SequenceEqual(["ADMISSION_SOCKET_READ", "ADMISSION_PUBLISHED",
                "ADMISSION_SET_ENTER", "ADMISSION_SET_RETURN"]), "Incomplete or unordered reader lane");
            Check(consumer.Select(Kind).SequenceEqual(["ADMISSION_CONSUME_ENTER", "ADMISSION_DEQUEUED",
                "ADMISSION_PROCESS_CALL", "ADMISSION_PROCESS_ENTER", "ADMISSION_PROCESS_RETURN"]), "Incomplete consumer lane");
            Check(reader.Skip(1).Concat(consumer).All(r => r.GetProperty("ring_ordinal").GetInt64() == 1 &&
                r.GetProperty("wire_epoch").GetInt32() == 7 && r.GetProperty("wire_session").GetString() == "42"),
                "Bad ordinal or header join");
            Check(reader[^1].GetProperty("flags").GetInt32() == 1 &&
                Time(reader[^1]) < Time(consumer[0]), "Expected signal completion during stall");
            await Until(() => Capture(trace).Consumer.Count(r => Kind(r) == "ADMISSION_WAIT_RETURN") >= 2);
            snapshot = Capture(trace);
            var waits = snapshot.Consumer.Where(r => Kind(r) is "ADMISSION_WAIT_ENTER" or "ADMISSION_WAIT_RETURN").ToArray();
            Check(Time(waits[0]) <= Time(ForSequence(snapshot.Reader, 1)[0]) &&
                Time(waits[1]) <= Time(ForSequence(snapshot.Consumer, 1)[0]), "Wait-before-signal chronology");
            Check(Time(reader[^1]) < Time(waits[2]) && Time(waits[3]) >= Time(waits[2]) &&
                waits[3].GetProperty("flags").GetInt32() == 1, "Pending signal not retained until subsequent wait");
            Check(snapshot.Reader.Count(r => Kind(r) == "ADMISSION_READER_DROP") == 5, "Overflow evidence missing");
            await Task.Delay(260);
            for (ulong seq = 23; seq < 55; seq++)
            {
                Send(sender, destination, seq);
                int count = 18 + (int)(seq - 23);
                await Until(() => consumed.Count == count);
            }
            var retained = Capture(trace);
            Check(retained.Manifest.GetProperty("incident_ring_ordinal").GetInt64() == 1 &&
                ForSequence(retained.Consumer, 2).Length == consumer.Length &&
                retained.Manifest.GetProperty("post_window_elapsed").GetBoolean(), "First incident overwritten");
            Console.WriteLine($"PASS isolated queued stall {delay / 1000.0:F3} ms, ordinal join, both wake orders, exact overflow, retained incident");
        }
        finally
        {
            release.Set(); worker.Stop(); await worker.Completion.WaitAsync(Timeout);
        }
        var closed = Capture(trace).Manifest;
        Check(closed.GetProperty("reader").GetProperty("exited").GetBoolean() &&
            closed.GetProperty("consumer").GetProperty("exited").GetBoolean(), "Worker exit metadata missing");
    }

    private static async Task WrapAndRestart()
    {
        var traces = new List<AdmissionTrace>();
        for (int run = 0; run < 2; run++)
        {
            var trace = new AdmissionTrace();
            traces.Add(trace);
            using var socket = Bind();
            using var sender = new UdpClient();
            var destination = (IPEndPoint)socket.LocalEndPoint!;
            int count = 0;
            // Keep this a rolling-buffer test. The dedicated stall and integration tests own triggering.
            var worker = new ReceiveWorker(socket, (_, _, _) => Interlocked.Increment(ref count), _ => { }, trace);
            worker.Start();
            try
            {
                int total = run == 0 ? 640 : 3;
                for (int i = 1; i <= total; i++)
                {
                    Send(sender, destination, (ulong)i);
                    await Until(() => Volatile.Read(ref count) == i);
                }
            }
            finally { worker.Stop(); await worker.Completion.WaitAsync(Timeout); }
        }
        var wrapped = Capture(traces[0]);
        var restarted = Capture(traces[1]);
        Check(wrapped.Manifest.GetProperty("reader").GetProperty("overwritten_orders").GetInt64() > 0 &&
            wrapped.Reader.Length == 2048 && wrapped.Reader[0].GetProperty("order").GetInt64() > 1,
            "Reader rollover not reported");
        Check(wrapped.Manifest.GetProperty("consumer").GetProperty("overwritten_orders").GetInt64() > 0 &&
            wrapped.Consumer.Length == 2048, "Consumer rollover not reported");
        Check(restarted.Manifest.GetProperty("run").GetString() != wrapped.Manifest.GetProperty("run").GetString() &&
            ForSequence(restarted.Reader, 1)[1].GetProperty("ring_ordinal").GetInt64() == 0,
            "Fresh worker pair reused old capture");
        Console.WriteLine("PASS bounded wraparound, cancel blocked socket/consumer and start a clean pair");
    }

    private static async Task AuthenticatedLifecycle()
    {
        var trace = new AdmissionTrace();
        var output = new FakeOutput();
        await using var server = new RemoteReceiver(output, beforeFeedbackSend: null, admissionTrace: trace);
        server.Start(IPAddress.Loopback, 0, 0);
        string token = server.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
        await using var phone = await TestPhone.Connect(server, token, false);
        await phone.Wait(() => server.View.Sync && phone.NeutralFeedback, "initial neutral");
        phone.Arm();
        await phone.Wait(() => phone.Armed, "resume");
        phone.Throttle = 65535;
        await phone.Wait(() => output.Report.Throttle == 255, "fresh output");
        using (var invalid = new UdpClient())
        {
            Send(invalid, new(IPAddress.Loopback, server.InputPort), ulong.MaxValue);
            await phone.Wait(() => Capture(trace).Reader.Any(r => Seq(r) == ulong.MaxValue), "untrusted trace record");
        }
        Check(server.View.Armed && server.View.ReceivedSequence != ulong.MaxValue, "Tracing affected authorization");
        phone.SendInput = false;
        await phone.Wait(() => server.View.Recovering && output.Report.IsNeutral, "true source expiry");
        phone.SendInput = true;
        await phone.Wait(() => server.View.Armed && output.Report.Throttle == 255, "fresh new-epoch recovery");
        phone.Stop();
        await phone.Wait(() => !server.View.Armed && output.Report.IsNeutral, "explicit Stop");
        Check(phone.SourceHoldUs == 200_000 && Capture(trace).Consumer.Any(r =>
            Kind(r) == "ADMISSION_PROCESS_ENTER" && r.GetProperty("wire_session").GetString() == phone.Session.ToString()),
            "Authenticated loopback not recorded");
        using var off = new MemoryStream();
        new FlightRecorder("test", "test", 2).WriteZip(off, 2);
        using var zip = new ZipArchive(off, ZipArchiveMode.Read);
        Check(zip.GetEntry("admission/manifest.json") == null, "Ordinary diagnostics changed");
        Console.WriteLine("PASS enabled over authenticated TLS/UDP, rejects untrusted writes, expiry/recovery/Stop, ordinary ZIP has no admission entries");
    }

    private static void CheckClockMarker()
    {
        using var listener = new ClockListener();
        var manifest = Capture(new AdmissionTrace()).Manifest;
        Check(listener.Qpc > 0 && listener.Frequency == Stopwatch.Frequency &&
            listener.Qpc == manifest.GetProperty("etw_marker_qpc_before").GetInt64() &&
            listener.Qpc <= manifest.GetProperty("etw_marker_qpc_after").GetInt64(), "Clock marker mismatch");
        Console.WriteLine("PASS EventSource clock payload matches export bracket (managed listener)");
    }

    private static async Task CheckJournalExport()
    {
        string directory = Path.Combine(Path.GetTempPath(), "drivebench-admission-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await using var journal = new FlightJournal(new FlightRecorder("test", "test", 2), directory, () => null);
            string path = Path.Combine(directory, "export.zip");
            journal.Export(path, new AdmissionTrace().WriteZipEntries);
            using var zip = ZipFile.OpenRead(path);
            Check(zip.GetEntry("manifest.json") != null &&
                zip.GetEntry("admission/manifest.json") != null &&
                zip.GetEntry("admission/reader.jsonl") != null &&
                zip.GetEntry("admission/consumer.jsonl") != null, "Standard export omitted evidence");
        }
        finally { Directory.Delete(directory, recursive: true); }
        Console.WriteLine("PASS standard FlightJournal ZIP combines old and new entries");
    }

    private sealed class ClockListener : EventListener
    {
        internal long Qpc, Frequency;
        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name == "DriveBench-AdmissionDiagnostics") EnableEvents(eventSource, EventLevel.Informational);
        }
        protected override void OnEventWritten(EventWrittenEventArgs args)
        {
            if (args.EventId != 1 || args.EventSource.Name != "DriveBench-AdmissionDiagnostics") return;
            Qpc = (long)args.Payload![0]!;
            Frequency = (long)args.Payload[1]!;
        }
    }

    internal static void MeasureCost()
    {
        const int iterations = 500_000;
        var trace = new AdmissionTrace();
        void OnePacket(AdmissionTrace? recorder)
        {
            recorder?.Reader(FlightKind.ADMISSION_SOCKET_READ, new(1, 1, 1), -1, 1, 0, 1, timeUs: 1);
            recorder?.Reader(FlightKind.ADMISSION_PUBLISHED, new(1, 1, 1), 0, 1, 0, 1);
            recorder?.Reader(FlightKind.ADMISSION_SET_ENTER, new(1, 1, 1), 0, 1, 0, 1);
            recorder?.Reader(FlightKind.ADMISSION_SET_RETURN, new(1, 1, 1), 0, 1, 0, 1);
            recorder?.Ring(FlightKind.ADMISSION_RING_CHECK, 1, 0);
            recorder?.Consumer(FlightKind.ADMISSION_CONSUME_ENTER);
            recorder?.Dequeued(1, 1);
            recorder?.Consumer(FlightKind.ADMISSION_PROCESS_CALL);
            recorder?.Consumer(FlightKind.ADMISSION_PROCESS_ENTER);
            recorder?.Consumer(FlightKind.ADMISSION_PROCESS_RETURN);
        }
        foreach (var recorder in new[] { null, trace, trace, null, null, trace })
        {
            for (int i = 0; i < 20_000; i++) OnePacket(recorder);
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < iterations; i++) OnePacket(recorder);
            double elapsedUs = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            Console.WriteLine($"{(recorder == null ? "off" : "on")} {elapsedUs / iterations:F3} µs/ten checkpoints, "
                + $"{GC.GetAllocatedBytesForCurrentThread() - allocated} bytes for {iterations} iterations");
        }
    }

    private static Socket Bind()
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return socket;
    }

    private static void Send(UdpClient udp, IPEndPoint endpoint, ulong seq)
    {
        long now = MonoClock.Us;
        var bytes = new InputPacket(2, 42, seq, now, now, 7, 0, 0, 0, 0, 0).Encode(Key);
        udp.Send(bytes, bytes.Length, endpoint);
    }

    private static async Task Until(Func<bool> check)
    {
        long start = Stopwatch.GetTimestamp();
        while (!check())
        {
            Check(Stopwatch.GetElapsedTime(start) < Timeout, "Timed out waiting for fixture event");
            await Task.Delay(1);
        }
    }

    private static ulong Seq(JsonElement row) => ulong.Parse(row.GetProperty("wire_sequence").GetString()!);
    private static string Kind(JsonElement row) => row.GetProperty("kind").GetString()!;
    private static long Time(JsonElement row) => row.GetProperty("time_us").GetInt64();
    private static JsonElement[] ForSequence(JsonElement[] rows, ulong seq) => rows.Where(r => Seq(r) == seq).ToArray();

    private static (JsonElement Manifest, JsonElement[] Reader, JsonElement[] Consumer) Capture(AdmissionTrace trace)
    {
        using var memory = new MemoryStream();
        using (var output = new ZipArchive(memory, ZipArchiveMode.Create, true)) trace.WriteZipEntries(output);
        using var input = new ZipArchive(memory, ZipArchiveMode.Read);
        using var manifest = JsonDocument.Parse(input.GetEntry("admission/manifest.json")!.Open());
        return (manifest.RootElement.Clone(), Rows("reader"), Rows("consumer"));
        JsonElement[] Rows(string role)
        {
            using var reader = new StreamReader(input.GetEntry($"admission/{role}.jsonl")!.Open());
            var rows = new List<JsonElement>();
            while (reader.ReadLine() is { } line)
            {
                using var document = JsonDocument.Parse(line);
                rows.Add(document.RootElement.Clone());
            }
            return rows.ToArray();
        }
    }
}
