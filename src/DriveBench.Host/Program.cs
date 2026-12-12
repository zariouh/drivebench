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
#if DRIVEBENCH_HOST_WARMUP_EXPERIMENT
string? testWarmup = Environment.GetEnvironmentVariable("DRIVEBENCH_TEST_HOST_WARMUP");
#endif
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
#if DRIVEBENCH_HOST_WARMUP_EXPERIMENT
    if (testWarmup == "timer") HostStartupWarmup.PrepareMovementTimer();
#endif
    using var output = new OutputLoop(captureGaps: latency.Compact);
    string movementWait = output.MovementWaitProfile;
    latency.SetHostMovementWait(movementWait);
    string runtime = $"{RuntimeInformation.FrameworkDescription},{OutputLoop.RuntimeProfile}," +
        $"tiering-env={Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") ?? "default"}," +
        $"pgo-env={Environment.GetEnvironmentVariable("DOTNET_TieredPGO") ?? "default"}," +
        $"quickjit-loops-env={Environment.GetEnvironmentVariable("DOTNET_TC_QuickJitForLoops") ?? "default"}";
    latency.SetHostRuntime(runtime);
    using var progress = HostProgressTrace.TryOpen(pipeName, supervisor: false);
    using var completedStatus = HostStatusMailbox.TryOpen(pipeName, supervisor: false);
    using var workerCheckpoint = HostWorkerCheckpoint.TryOpen(pipeName, supervisor: false);
    async Task ReadFrames()
    {
        try
        {
#if DRIVEBENCH_HOST_WARMUP_EXPERIMENT
            if (latency.Compact && testWarmup == "compact")
                HostStartupWarmup.PrepareCompactReader();
#endif
            if (IpcExecution.DedicatedReader && OperatingSystem.IsWindows())
                HostFrameReader.ReadDedicated(pipe, output, latency, pipeName, args.Length == 3, lifetime.Token, progress);
            else
                await HostFrameReader.ReadAsync(pipe, output, latency, pipeName, args.Length == 3, lifetime.Token, progress);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidDataException or ObjectDisposedException)
        { output.Disconnect(); lifetime.Cancel(); }
    }
    var receiver = IpcExecution.DedicatedReader && OperatingSystem.IsWindows()
        ? Task.Factory.StartNew(ReadFrames, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap()
        : Task.Run(ReadFrames);
    // Separate feedback writer: a blocked pipe write cannot block the device watchdog.
    // Matched Windows peers read completed reports directly. Older peers retain pipe feedback.
    var feedback = completedStatus != null ? Task.CompletedTask : Task.Run(async () =>
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(40));
        byte[] bytes = new byte[HostStatus.Size];
        try
        {
            while (await timer.WaitForNextTickAsync(lifetime.Token))
            {
                HostStatus status = output.Status;
                if (status.CompletedTicks == 0) continue;
                progress?.Mark(HostProgressTrace.Point.StatusCarriedCompletion, status.CompletedTicks);
                progress?.Mark(HostProgressTrace.Point.StatusStarted, Stopwatch.GetTimestamp());
                status.Encode(bytes);
                await pipe.WriteAsync(bytes, lifetime.Token);
                progress?.Mark(HostProgressTrace.Point.StatusCompleted, Stopwatch.GetTimestamp());
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException) { lifetime.Cancel(); }
    });
    Log($"Started {args[1]} on {Environment.OSVersion}; {RuntimeInformation.OSArchitecture}; " +
        $"execution-profile={WindowsExecutionProfile.Metadata("host", latency.HasRoom)}; runtime={runtime}; ipc={IpcExecution.Mode}; movement-wait={movementWait}; " +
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
            try
            {
                if (IpcExecution.DedicatedReader && OperatingSystem.IsWindows()) await receiver;
                await Task.WhenAll(receiver, feedback).WaitAsync(TimeSpan.FromSeconds(1));
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException) { }
        }
        string finalMovementWait = output.MovementWaitProfile;
        latency.SetHostMovementWait(finalMovementWait);
        if (finalMovementWait != movementWait)
            Log($"Movement timer fallback output-instance={pipeName} output-pid={Environment.ProcessId} movement-wait={finalMovementWait}");
    }
    Log("Neutral submitted; closing device"); return 0;
}
catch (VigemBusNotFoundException ex) { Log(ex.ToString()); Console.Error.WriteLine("ViGEmBus driver not found."); return 4; }
catch (VigemBusVersionMismatchException ex) { Log(ex.ToString()); Console.Error.WriteLine("Installed ViGEmBus driver is incompatible."); return 5; }
catch (ControllerInitializationException ex) { Log(ex.ToString()); Console.Error.WriteLine(ex.Message); return 3; }
catch (Exception ex) { Log(ex.ToString()); Console.Error.WriteLine(ex.Message); return 1; }
