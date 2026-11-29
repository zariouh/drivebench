namespace DriveBench.Core;

public static class HostFlightHistory
{
    private static readonly Queue<HostFlightSnapshot> Retired = new(4);
    public static void Keep(HostFlightSnapshot snapshot)
    {
        lock (Retired)
        {
            if (Retired.Count == 4) Retired.Dequeue();
            Retired.Enqueue(snapshot);
        }
    }
    public static IReadOnlyList<HostFlightSnapshot> Read(HostFlightSnapshot? active)
    {
        lock (Retired)
        {
            var list = Retired.ToList();
            if (active != null && !list.Any(h => h.Instance == active.Instance)) list.Add(active);
            return list;
        }
    }
}

/// <summary>One background checkpoint writer. No disk work is triggered on a producer thread.</summary>
public sealed class FlightJournal : IAsyncDisposable
{
    private readonly FlightRecorder _recorder;
    private readonly string _directory;
    private readonly Func<HostFlightSnapshot?> _activeHost;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private long _last, _incidents;
    private bool _followup;
    private string Current => Path.Combine(_directory, "current.zip");
    private string Previous => Path.Combine(_directory, "previous.zip");
    private string Incident => Path.Combine(_directory, "incident.zip");

    public FlightJournal(FlightRecorder recorder, string directory, Func<HostFlightSnapshot?> activeHost)
    {
        _recorder = recorder; _directory = directory; _activeHost = activeHost;
        _worker = Task.Run(Run);
    }
    private async Task Run()
    {
        try
        {
            Directory.CreateDirectory(_directory);
            if (File.Exists(Current)) File.Move(Current, Previous, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
                Checkpoint(force: false);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        Checkpoint(force: true);
    }
    private void Checkpoint(bool force)
    {
        long at = FlightRecorder.NowUs, count = _recorder.IncidentCount;
        bool incident = count != _incidents;
        if (!force && at - _last < (incident || _followup ? 6_000_000 : 30_000_000)) return;
        _last = at;
        try
        {
            var hosts = HostFlightHistory.Read(_activeHost());
            AtomicWrite(Current, 3072, hosts);
            if (incident || _followup) AtomicWrite(Incident, 8192, hosts);
            _followup = incident;
            _incidents = count;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
    public void Export(string path) => Export(path, null);

    public void Export(string path, Action<System.IO.Compression.ZipArchive>? additional)
    {
        // Unique scratch file prevents replacing an existing export until it is complete.
        AtomicWrite(path, 32768, HostFlightHistory.Read(_activeHost()), Previous, Incident,
            path + "." + Guid.NewGuid().ToString("N") + ".tmp", additional);
    }
    private void AtomicWrite(string path, int limit, IReadOnlyList<HostFlightSnapshot> hosts,
        string? previous = null, string? incident = null, string? temporary = null,
        Action<System.IO.Compression.ZipArchive>? additional = null)
    {
        temporary ??= path + ".tmp";
        try
        {
            using (var file = File.Create(temporary))
                _recorder.WriteZip(file, limit, hosts, previous, incident, additional);
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        await _worker.ConfigureAwait(false);
        _stop.Dispose();
    }
}
