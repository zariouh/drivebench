using System.Diagnostics;
using System.Globalization;
using DriveBench.Core;
using DriveBench.Host;
using DriveBench.Transport;

internal static class HostLongRunChecks
{
    internal static async Task Run(string host, string directory, int seconds, int hertz, int idleSeconds,
        int warmSeconds, string? collector, string runtimeMode)
    {
        Directory.CreateDirectory(directory);
        Environment.SetEnvironmentVariable(IpcExecution.EnvironmentVariable, OperatingSystem.IsWindows() ? "both" : "async");
        Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable, directory);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60 + seconds + idleSeconds + warmSeconds));
        await using var bridge = new HostConnection();
        bridge.TestHostStartup = start =>
        {
            start.Environment.Remove("DOTNET_TieredCompilation");
            start.Environment.Remove("DOTNET_TieredPGO");
            if (runtimeMode == "no-tiering") start.Environment["DOTNET_TieredCompilation"] = "0";
            if (runtimeMode == "no-pgo") start.Environment["DOTNET_TieredPGO"] = "0";
        };
        long launch = Stopwatch.GetTimestamp();
        var attach = bridge.StartAsync(host, false, timeout.Token);
        while (bridge.ProcessId is null && !attach.IsCompleted)
            await Task.Delay(1, timeout.Token);
        using var recording = collector == null ? null : StartCollector(collector,
            bridge.ProcessId ?? throw new InvalidOperationException("Host did not launch"), directory);
        try
        {
            await attach;
            await Until(() => bridge.CanArm, timeout.Token);
            double startup = Stopwatch.GetElapsedTime(launch).TotalMilliseconds;
            using var child = Process.GetProcessById(bridge.ProcessId!.Value);
            if (recording != null)
            {
                await Until(() => recording.HasExited || File.Exists(Path.Combine(directory, "runtime-ready")), timeout.Token);
                if (recording.HasExited) throw new InvalidOperationException("EventPipe collector exited before readiness");
            }

            if (idleSeconds > 0) await Task.Delay(TimeSpan.FromSeconds(idleSeconds), timeout.Token);
            ulong sequence = 0;
            if (warmSeconds > 0)
            {
                sequence = await Drive(warmSeconds, 60, sequence);
                uint epoch = bridge.Status.Epoch;
                bridge.Disarm();
                await Until(() => bridge.CanArm && bridge.Status.Epoch > epoch, timeout.Token);
            }

            child.Refresh();
            TimeSpan startCpu = child.TotalProcessorTime;
            long start = MonoClock.Us;
            ulong finalSequence = await Drive(seconds, hertz, sequence);
            long stop = MonoClock.Us;
            await Until(() => bridge.AppliedNetworkSequence == finalSequence, timeout.Token);
            child.Refresh();
            double cpu = (child.TotalProcessorTime - startCpu).TotalMilliseconds;
            long rss = child.WorkingSet64;
            if (recording != null) await StopCollector(recording, directory);
            await bridge.DisposeAsync();
            File.WriteAllText(Path.Combine(directory, "workload.csv"), FormattableString.Invariant(
                $"start_us,stop_us,hz,offered,startup_ms,host_cpu_ms,host_rss_bytes,warm_s,idle_s\n{start},{stop},{hertz},{finalSequence-sequence},{startup:F3},{cpu:F3},{rss},{warmSeconds},{idleSeconds}\n"));

            Task<ulong> Drive(int duration, int rate, ulong beginSequence) => Task.Factory.StartNew(() =>
            {
                using var timer = MovementWakeTimer.TryCreate();
                long origin = Stopwatch.GetTimestamp();
                int frames = duration * rate;
                for (int index = 0; index < frames;)
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    long now = Stopwatch.GetTimestamp();
                    long due = origin + index * Stopwatch.Frequency / rate;
                    if (now < due)
                    {
                        if (timer?.Arm(due, now) == true) timer.Handle.WaitOne();
                        else Thread.Sleep(TimeSpan.FromMilliseconds(Math.Max(1, (due - now) * 1000d / Stopwatch.Frequency)));
                        now = Stopwatch.GetTimestamp();
                    }
                    // Skip missed slots. A delayed generator never sends a catch-up burst.
                    index = Math.Min(frames - 1, Math.Max(index, (int)((now - origin) * rate / Stopwatch.Frequency)));
                    ulong next = beginSequence + (ulong)index + 1;
                    bridge.Publish(new((short)(index % 2048 + 1), 0, 40),
                        MonoClock.Us + InputTiming.SourceHoldUs, next);
                    index++;
                }
                if (!bridge.Ready) throw new InvalidOperationException("The dry-run Host failed during the workload");
                return beginSequence + (ulong)frames;
            }, timeout.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        finally
        {
            if (recording is { HasExited: false }) await StopCollector(recording, directory);
        }
    }

    private static async Task StopCollector(Process recording, string directory)
    {
        File.WriteAllText(Path.Combine(directory, "runtime-stop"), "");
        try { await recording.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(12)); }
        catch (TimeoutException) { recording.Kill(entireProcessTree: true); throw; }
        if (recording.ExitCode != 0) throw new InvalidOperationException("EventPipe collector failed");
    }

    private static Process StartCollector(string assembly, int pid, string directory)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        { UseShellExecute = false };
        start.ArgumentList.Add(assembly);
        start.ArgumentList.Add(pid.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(directory);
        return Process.Start(start) ?? throw new IOException("Could not start engineering EventPipe collector");
    }

    private static async Task Until(Func<bool> condition, CancellationToken token)
    {
        while (!condition()) await Task.Delay(2, token);
    }
}
