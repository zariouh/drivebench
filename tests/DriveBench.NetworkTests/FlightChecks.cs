using System.Diagnostics;
using System.IO.Compression;
using System.IO.MemoryMappedFiles;
using System.Net;
using System.Text.Json;
using DriveBench.Core;
using DriveBench.Transport;

internal static class FlightChecks
{
    private static void Check(bool ok, string message)
    { if (!ok) throw new InvalidOperationException(message); }

    public static void CheckSwitches(bool receiver, bool host)
    {
        Check(FlightRecording.Enabled == receiver && FlightRecording.HostEnabled == host,
            "compiled recorder modes do not match requested modes");

        int receiverArguments = 0;
        FlightRecording.Record(FlightKind.HOST_STATE, FlightRecorder.NowUs, a: ++receiverArguments);
        Check(receiverArguments == (receiver ? 1 : 0), "Receiver recorder evaluated an argument in the wrong mode");

        using var map = MemoryMappedFile.CreateNew(null, HostProgressTrace.Size);
        using var writer = new HostProgressTrace(map, map.CreateViewAccessor());
        using var reader = new HostProgressTrace(map, map.CreateViewAccessor());
        int hostArguments = 0;
        long now = Stopwatch.GetTimestamp();
        writer.RecordOutput(FlightKind.HOST_COMPLETED, now, sequence: (ulong)++hostArguments);
        writer.RecordFrame(now, now, 1, (ulong)++hostArguments, now, 1);
        var rows = reader.ReadOutput(8, out int unavailable);
        Check(hostArguments == (host ? 2 : 0) && rows.Length == hostArguments && unavailable == 0,
            "Host recorder call and mapped history did not follow the Host switch");
        if (host)
            Check(rows[0].Kind == FlightKind.HOST_COMPLETED && rows[0].Input == 1 &&
                rows[1].Kind == FlightKind.HOST_FRAME && rows[1].Input == 2, "mixed-mode Host history did not round-trip");

        if (OperatingSystem.IsWindows())
        {
            string instance = "DriveBench-" + Guid.NewGuid().ToString("N");
            using var supervisor = HostProgressTrace.TryOpen(instance, supervisor: true, enabled: true);
            using var child = HostProgressTrace.TryOpen(instance, supervisor: false, enabled: true);
            Check((supervisor != null) == host && (child != null) == host,
                "named Host map did not follow the Host switch");
        }

        Console.WriteLine($"PASS {FlightRecording.CandidateLabel}: Receiver call, Host call and Host history checked");
    }

    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var ring = new FlightRing(64);
        int raced = 0;
        var tasks = Enumerable.Range(1, 4).Select(producer => Task.Run(() =>
        {
            for (int i = 1; i <= 100_000; i++)
                ring.Record(new(0, i, FlightKind.GAP, FlightReason.NONE, (ulong)producer, 1, (ulong)i,
                    0, i, i * 3L, producer, 0, 0));
        })).ToArray();
        while (tasks.Any(t => !t.IsCompleted))
        {
            Validate(ring.Snapshot(64, out _));
            raced++;
            await Task.Yield();
        }
        await Task.WhenAll(tasks);
        var final = ring.Snapshot(64, out _);
        Validate(final);
        Check(ring.Attempts == 400_000 && ring.Attempts - ring.Overwritten - ring.Contended >= final.Length && ring.Attempts - ring.Overwritten - ring.Contended <= ring.Capacity,
            "ring pressure counters do not reconcile");
        Console.WriteLine($"PASS concurrent writes, {raced} snapshots, {ring.Overwritten} overwritten, {ring.Contended} contended");

        var recorder = FlightRecorder.Receiver;
        using var map = MemoryMappedFile.CreateNew(null, HostProgressTrace.Size);
        using var writer = new HostProgressTrace(map, map.CreateViewAccessor());
        using var receiverView = new HostProgressTrace(map, map.CreateViewAccessor());
        long at = Stopwatch.GetTimestamp();
        writer.Mark(HostProgressTrace.Point.ReadbackStarted, at);
        for (int i = 1; i <= 5000; i++)
            writer.RecordOutput(FlightKind.HOST_COMPLETED, at + i, 3, (ulong)i);
        writer.RecordFrame(at, at + 100, 3, 5000, at - 100, 3);
        var history = receiverView.ReadOutput(1024, out int unavailable);
        Check(history.Length == 1025 && unavailable == 0 && history[1023].Input == 5000,
            "bounded shared host snapshot could not be recovered");
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int hold = 0;
        await using var host = await LoopbackOutputHost.Connect("DriveBench-flight-check", receiverView);
        await using var server = new RemoteReceiver(host.Bridge, token =>
        {
            if (Volatile.Read(ref hold) == 0) return Task.CompletedTask;
            blocked.TrySetResult();
            return release.Task.WaitAsync(token);
        });
        server.Start(IPAddress.Loopback, 0, 0);
        string pairing = server.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
        var observations = new System.Collections.Concurrent.ConcurrentQueue<TestPhone.FeedbackObservation>();
        await using var phone = await TestPhone.Connect(server, pairing, false);
        phone.FeedbackObserved = observations.Enqueue;
        phone.SendPeriodUs = 16_667;
        await phone.Wait(() => phone.NeutralFeedback && server.View.Sync && phone.Ready, "diagnostics link ready");
        Volatile.Write(ref hold, 1);
        await blocked.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(320);
        Volatile.Write(ref hold, 0);
        release.TrySetResult();
        await Task.Delay(160);
        string credential = phone.Credential;
        await phone.Close();
        await phone.Wait(() => !server.View.Connected, "diagnostics link closed");
        await using var reconnect = await TestPhone.Connect(server, credential, true);
        await reconnect.Wait(() => reconnect.NeutralFeedback && server.View.Sync, "diagnostics reconnect");
        Check(phone.Session != reconnect.Session, "reconnect kept old identity");
        Check(observations.Count > 3, "loopback feedback witness missing");

        host.CompleteOutput = false;
        await host.Wait(() => !host.Bridge.Ready, "watchdog must trip for stale host");
        await host.Wait(() => HostFlightHistory.Read(null).Any(h => h.Reason == "WATCHDOG"), "frozen pre-termination history");
        var frozen = HostFlightHistory.Read(null).Single(h => h.Reason == "WATCHDOG");
        Check(frozen.Events.Length == 1025 && frozen.Progress.Contains("host-readback-start"),
            "supervisor did not preserve the shared snapshot");
        var target = Path.Combine(directory, "DriveBench-Windows-example.zip");
        await using (var journal = new FlightJournal(recorder, Path.Combine(directory, "journal"), () => null))
        {
            journal.Export(target);
        }
        using var zip = ZipFile.OpenRead(target);
        using var events = new StreamReader(zip.GetEntry("events.jsonl")!.Open());
        string rows = events.ReadToEnd();
        Check(rows.Contains("FEEDBACK_OVERWRITE") && rows.Contains("FEEDBACK_COALESCE") &&
            rows.Contains("FEEDBACK_SEND_END") && zip.GetEntry("host-events.jsonl") != null,
            "feedback stages, coalescing or frozen host evidence missing");
        Check(!rows.Contains(pairing) && !rows.Contains(credential) && !rows.Contains("127.0.0.1"),
            "sensitive data in trace");
        var sends = rows.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonDocument.Parse(line)).Where(d => d.RootElement.GetProperty("kind").GetString() == "FEEDBACK_SEND_END")
            .Select(d => (d.RootElement.GetProperty("session").GetString(),d.RootElement.GetProperty("feedback_seq").GetString()))
            .ToHashSet();
        Check(observations.All(f => sends.Contains((f.Session.ToString(),f.Feedback.ToString()))),
            "authenticated feedback did not match successful PC send records");
        File.WriteAllLines(Path.Combine(directory,"feedback-witness.tsv"), observations.Select(o =>
            $"{o.Session}\t{o.Epoch}\t{o.Input}\t{o.Feedback}\t{o.OriginalUs}\t{o.ReceiptUs}\t{o.Flags}"));
        using (var checkpoint = ZipFile.OpenRead(Path.Combine(directory,"journal","current.zip")))
            Check(checkpoint.GetEntry("incidents.jsonl") != null, "safe shutdown did not persist incidents");
        var next = new FlightJournal(new FlightRecorder("receiver", "test", 64), Path.Combine(directory,"journal"), () => null);
        await next.DisposeAsync();
        Check(File.Exists(Path.Combine(directory,"journal","previous.zip")), "restart did not preserve previous checkpoint");
        Console.WriteLine($"PASS shared history, coalescing, privacy, {observations.Count} correlated receipts, reconnect, export and checkpoint rotation");
    }

    private static void Validate(FlightEvent[] rows)
    {
        long last = 0;
        foreach (var row in rows)
        {
            Check(row.Order > last && row.A == row.TimeUs && row.B == row.A * 3 && (ulong)row.C == row.Session,
                "unordered or torn flight row");
            last = row.Order;
        }
    }
}
