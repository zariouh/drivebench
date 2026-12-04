using System.IO.Pipes;
using System.Diagnostics;
using System.Runtime.InteropServices;
using DriveBench.Core;
using DriveBench.Host;
using Nefarius.ViGEm.Client.Exceptions;

if (args.Length is not (2 or 3) || (args.Length == 3 && args[2] != "game-start-v2") || !args[0].StartsWith("DriveBench-", StringComparison.Ordinal) ||
    args[0].Length > 80 || args[1] is not ("dry-run" or "vigem")) return 2;
string pipeName = args[0];
var latency = new LatencyTrace("host");
string logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriveBench", "host.log");
Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
void Log(string text) { try { File.AppendAllText(logPath, $"{DateTimeOffset.Now:O} {text}{Environment.NewLine}"); } catch { } }
try
{
    await using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    await pipe.WaitForConnectionAsync(lifetime.Token);
    lifetime.CancelAfter(Timeout.InfiniteTimeSpan);
    if (args[1] == "vigem")
    {
        try
        {
            string driver = Path.Combine(Environment.SystemDirectory, "drivers", "ViGEmBus.sys");
            Log($"Neutral initialization output-instance={pipeName} pid={Environment.ProcessId} " +
                $"ViGEmBus driver file version={FileVersionInfo.GetVersionInfo(driver).FileVersion ?? "unknown"}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { Log($"Neutral initialization output-instance={pipeName} pid={Environment.ProcessId} driver file version unavailable ({ex.GetType().Name})"); }
    }
    using IBackend backend = args[1] == "vigem" ? new VigemBackend(Log) : new DryRun();
    bool preciseMovementWait = Environment.GetEnvironmentVariable("DRIVEBENCH_PRECISE_OUTPUT_WAIT") == "1";
    using var output = new OutputLoop(preciseMovementWait, latency.Compact);
    using var progress = HostProgressTrace.TryOpen(pipeName, supervisor: false);
    using var completedStatus = HostStatusMailbox.TryOpen(pipeName, supervisor: false);
    using var workerCheckpoint = HostWorkerCheckpoint.TryOpen(pipeName, supervisor: false);
    var receiver = Task.Run(async () =>
    {
        byte[] bytes = new byte[InputFrame.Size];
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                await pipe.ReadExactlyAsync(bytes, lifetime.Token);
                long frameAt = progress != null || latency.Compact ? Stopwatch.GetTimestamp() : 0;
                progress?.Mark(HostProgressTrace.Point.FrameRead, frameAt);
                long receivedUs = latency.Compact ? LatencyTrace.ToUs(frameAt) : latency.HasRoom ? LatencyTrace.NowUs : 0;
                var frame = InputFrame.Decode(bytes);
                if (frame.GameButtonCommand != GameButtonCommand.None && args.Length != 3)
                    throw new InvalidDataException("Xbox Start/Menu commands require a matching Receiver");
                bool accepted = output.Accept(frame, frameAt);
                if (progress != null)
                {
                    long processedAt = Stopwatch.GetTimestamp();
                    progress.Mark(HostProgressTrace.Point.FrameProcessed, processedAt);
                    progress.RecordFrame(frameAt, processedAt, frame.Epoch, frame.Sequence, frame.SentTicks,
                        (accepted ? 1 : 0) | (frame.Armed ? 2 : 0));
                }
                if (receivedUs != 0 && frame.Armed)
                {
                    if (latency.Compact && accepted) latency.NoteHostRead(frame.Sequence, receivedUs);
                    latency.Add(new(LatencyTrace.Stage.HostRead, 0, frame.Sequence, pipeName, receivedUs,
                        latency.Compact ? LatencyTrace.ToUs(frame.SentTicks) : 0, Flags: accepted ? 1 : 0));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidDataException)
        { output.Disconnect(); lifetime.Cancel(); }
    });
    // Separate feedback writer: a blocked pipe write cannot block the device watchdog.
    // Matched Windows peers read completed reports directly. Older peers retain pipe feedback.
    var feedback = completedStatus != null ? Task.CompletedTask : Task.Run(async () =>
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(40));
        try
        {
            while (await timer.WaitForNextTickAsync(lifetime.Token))
            {
                HostStatus status = output.Status;
                if (status.CompletedTicks == 0) continue;
                progress?.Mark(HostProgressTrace.Point.StatusCarriedCompletion, status.CompletedTicks);
                progress?.Mark(HostProgressTrace.Point.StatusStarted, Stopwatch.GetTimestamp());
                await pipe.WriteAsync(status.Encode(), lifetime.Token);
                progress?.Mark(HostProgressTrace.Point.StatusCompleted, Stopwatch.GetTimestamp());
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException) { lifetime.Cancel(); }
    });
    Log($"Started {args[1]} on {Environment.OSVersion}; {RuntimeInformation.OSArchitecture}; " +
        $"movement-wait={(output.PreciseMovementWait ? "precise" : preciseMovementWait ? "managed (precise unavailable)" : "managed")}; " +
        $"output-instance={pipeName} output-pid={Environment.ProcessId} watchdog-trace={progress != null} shared-status={completedStatus != null} worker-checkpoint={workerCheckpoint != null}");
    try
    {
        TaskCompletionSource<string>? startup = OperatingSystem.IsWindows()
            ? new(TaskCreationOptions.RunContinuationsAsynchronously) : null;
        Action<string>? reportStartup = startup == null ? null : detail => startup.TrySetResult(detail);
        Task worker = output.RunAsync(backend.Submit, backend.ReadbackMatches, backend.Real, latency, pipeName,
            lifetime.Token, progress, completedStatus, workerCheckpoint,
            logWorkerStartup: reportStartup, observe: backend.Observe);
        // Write the once-per-worker diagnostic from the startup continuation, off the output thread.
        if (startup != null)
        {
            await Task.WhenAny(startup.Task, worker);
            if (startup.Task.IsCompletedSuccessfully)
                Log($"Output worker startup output-instance={pipeName} output-pid={Environment.ProcessId} {await startup.Task}");
        }
        await worker;
    }
    catch (OperationCanceledException) { }
    finally
    {
        try { backend.Submit(default); }
        finally
        {
            lifetime.Cancel();
            try { await Task.WhenAll(receiver, feedback).WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
        }
    }
    Log("Neutral submitted; closing device"); return 0;
}
catch (VigemBusNotFoundException ex) { Log(ex.ToString()); Console.Error.WriteLine("ViGEmBus driver not found."); return 4; }
catch (VigemBusVersionMismatchException ex) { Log(ex.ToString()); Console.Error.WriteLine("Installed ViGEmBus driver is incompatible."); return 5; }
catch (ControllerInitializationException ex) { Log(ex.ToString()); Console.Error.WriteLine(ex.Message); return 3; }
catch (Exception ex) { Log(ex.ToString()); Console.Error.WriteLine(ex.Message); return 1; }
