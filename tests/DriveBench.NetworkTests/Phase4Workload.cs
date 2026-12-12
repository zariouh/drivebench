using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using DriveBench.Core;
using DriveBench.Transport;

internal static class Phase4Workload
{
    private const string SuspendVariable = "DOTNET_DefaultDiagnosticPortSuspend";

    internal static async Task Run(string host, string directory, int seconds, string profile, string mode, string collector, int warmup, string activity = "active")
    {
        if (profile is not ("T0" or "TH" or "TR" or "TB" or "integrated") || mode is not ("async" or "dedicated"))
            throw new ArgumentException("Unknown execution profile");
        if (activity is not ("active" or "paused" or "idle")) throw new ArgumentException("Unknown soak activity");
        Directory.CreateDirectory(directory);
        bool trace = collector != "-";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(seconds + warmup + 90));
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Phase4Workload).Assembly.Location);
        foreach (string arg in new[] { "--phase5-worker", host, directory, seconds.ToString(CultureInfo.InvariantCulture),
            trace ? "trace" : "off", warmup.ToString(CultureInfo.InvariantCulture), activity })
            start.ArgumentList.Add(arg);
        if (profile != "integrated")
        {
            start.Environment[WindowsExecutionProfile.HostTieringVariable] = profile is "TH" or "TB" ? "off" : "default";
            start.Environment.Remove("COMPlus_TieredCompilation");
            start.Environment.Remove(WindowsExecutionProfile.TieringVariable);
            if (profile is "TR" or "TB") start.Environment[WindowsExecutionProfile.TieringVariable] = "0";
            start.Environment[WindowsExecutionProfile.FeedbackVariable] = mode;
            start.Environment[IpcExecution.EnvironmentVariable] = "both";
        }
        if (Environment.GetEnvironmentVariable("DRIVEBENCH_SOAK_NO_COMPACT") == "1")
            start.Environment.Remove(LatencyTrace.DirectoryVariable);
        else
            start.Environment[LatencyTrace.DirectoryVariable] = directory;
        if (trace) start.Environment[SuspendVariable] = "1";

        long launchedAt = MonoClock.Us;
        if (Environment.GetEnvironmentVariable("DRIVEBENCH_SOAK_WINDOWS") == "1")
        {
            start.Environment["DRIVEBENCH_SOAK_ORIGIN_US"] = launchedAt.ToString(CultureInfo.InvariantCulture);
            start.Environment["DRIVEBENCH_SOAK_WINDOW_COUNT"] = Math.Min(seconds / 300 + 2, 13).ToString(CultureInfo.InvariantCulture);
        }
        using var child = Process.Start(start) ?? throw new IOException("Could not start the Receiver workload");
        using var receiverEvents = trace ? StartCollector(collector, child.Id, Path.Combine(directory, "receiver")) : null;
        string hostId = Path.Combine(directory, "host-pid");
        using var output = await GetHost();
        using var hostEvents = trace ? StartCollector(collector, output.Id, Path.Combine(directory, "host")) : null;
        try
        {
            if (trace)
            {
                await WaitFile(Path.Combine(directory, "receiver", "runtime-ready"), receiverEvents!, deadline.Token);
                await WaitFile(Path.Combine(directory, "host", "runtime-ready"), hostEvents!, deadline.Token);
            }
            await WaitFile(Path.Combine(directory, "idle-start"), child, deadline.Token);
            var receiverIdleBegin = Meter(child);
            var hostIdleBegin = Meter(output);
            await WaitFile(Path.Combine(directory, "idle-stop"), child, deadline.Token);
            var receiverIdleEnd = Meter(child);
            var hostIdleEnd = Meter(output);
            await WaitFile(Path.Combine(directory, "measured-start"), child, deadline.Token);
            var receiverBegin = Meter(child);
            var hostBegin = Meter(output);
            if (seconds >= 300)
                await SoakResources.SampleUntilStopped(directory, child, output, deadline.Token);
            else
                await WaitFile(Path.Combine(directory, "measured-stop"), child, deadline.Token);
            var receiverEnd = Meter(child);
            var hostEnd = Meter(output);
            if (trace)
            {
                await Task.WhenAll(StopCollector(receiverEvents!, Path.Combine(directory, "receiver")),
                    StopCollector(hostEvents!, Path.Combine(directory, "host")));
            }
            long retireAt = MonoClock.Us;
            File.WriteAllText(Path.Combine(directory, "retire"), "");
            await child.WaitForExitAsync(deadline.Token);
            if (child.ExitCode != 0 || !output.HasExited) throw new Exception("Receiver or Host failed clean retirement");
            double windowMs = (receiverEnd.AtUs - receiverBegin.AtUs) / 1000d;
            File.WriteAllText(Path.Combine(directory, "process-metrics.txt"), string.Create(CultureInfo.InvariantCulture,
                $"profile={profile} feedback={mode} collector={trace} measurement_ms={windowMs:F1} launch_us={launchedAt} retirement_ms={(MonoClock.Us-retireAt)/1000d:F1} receiver_cpu_ms={receiverEnd.CpuMs-receiverBegin.CpuMs:F1} receiver_rss_bytes={receiverEnd.Rss} host_cpu_ms={hostEnd.CpuMs-hostBegin.CpuMs:F1} host_rss_bytes={hostEnd.Rss} idle_ms={(receiverIdleEnd.AtUs-receiverIdleBegin.AtUs)/1000d:F1} receiver_idle_cpu_ms={receiverIdleEnd.CpuMs-receiverIdleBegin.CpuMs:F1} host_idle_cpu_ms={hostIdleEnd.CpuMs-hostIdleBegin.CpuMs:F1} receiver_cycles={DeltaCycles(receiverBegin.Cycles,receiverEnd.Cycles)} host_cycles={DeltaCycles(hostBegin.Cycles,hostEnd.Cycles)} receiver_idle_cycles={DeltaCycles(receiverIdleBegin.Cycles,receiverIdleEnd.Cycles)} host_idle_cycles={DeltaCycles(hostIdleBegin.Cycles,hostIdleEnd.Cycles)} host_handles_start={hostBegin.Handles} host_handles_end={hostEnd.Handles}"));
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            if (!output.HasExited) output.Kill();
            if (receiverEvents is { HasExited: false }) receiverEvents.Kill();
            if (hostEvents is { HasExited: false }) hostEvents.Kill();
        }

        async Task<Process> GetHost()
        {
            try
            {
                await WaitFile(hostId, child, deadline.Token);
                return Process.GetProcessById(int.Parse(File.ReadAllText(hostId), CultureInfo.InvariantCulture));
            }
            catch
            {
                if (!child.HasExited) child.Kill(entireProcessTree: true);
                if (receiverEvents is { HasExited: false }) receiverEvents.Kill();
                throw;
            }
        }
    }

    internal static async Task Drive(string host, string directory, int seconds, bool trace, int warmup, string activity = "active")
    {
        long entered = MonoClock.Us;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(seconds + warmup + 70));
        await using var bridge = new HostConnection();
        bridge.TestHostStartup = start =>
        {
            start.Environment.Remove(SuspendVariable);
            if (trace) start.Environment[SuspendVariable] = "1";
        };
        long launchingHost = MonoClock.Us;
        var attach = host.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            ? bridge.StartAsync(Environment.ProcessPath!, false, deadline.Token, host)
            : bridge.StartAsync(host, false, deadline.Token);
        int pid = bridge.ProcessId ?? throw new Exception("No production Host started");
        WriteMarker("host-pid", pid.ToString(CultureInfo.InvariantCulture));
        await attach;
        while (!bridge.CanArm) await Task.Delay(5, deadline.Token);
        long hostReady = MonoClock.Us;
        bool phase11 = Environment.GetEnvironmentVariable("DRIVEBENCH_PHASE11_SOAK") == "1";
        var slot = phase11 ? new OutputSlot() : null;
        await using var receiver = new RemoteReceiver((IOutputOwner?)slot ?? bridge);
        if (slot != null)
        {
            receiver.InstallOutput(bridge);
            await bridge.WaitForStartupNeutralAsync(() => receiver.View.Armed, deadline.Token);
        }
        receiver.Start(IPAddress.Loopback, 0, 0);
        long started = MonoClock.Us;
        WriteMarker("idle-start", "");
        await Task.Delay(TimeSpan.FromSeconds(3), deadline.Token);
        WriteMarker("idle-stop", "");
        await using var phone = activity == "idle" ? null : await TestPhone.Connect(receiver,
            receiver.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1], false,
            buttonVersion: 2, automatic: true, dedicatedInput: true);
        if (phone != null)
        {
            if (phase11) phone.SendPeriodUs = 8_333;
            phone.AutoActivate = activity == "active";
            await phone.Wait(() => receiver.View.Sync && phone.Ready && phone.NeutralFeedback &&
                (activity != "active" || (receiver.View.Armed && phone.Armed)), "soak connection and controls");
            if (activity == "active") phone.Throttle = 23500;
        }
        using var receiverProcess = Process.GetCurrentProcess();
        long cpuIdleStart = receiverProcess.TotalProcessorTime.Ticks;
        // Steady traffic before measurement optionally separates cold and warmed runs.
        if (warmup > 0) await Task.Delay(TimeSpan.FromSeconds(warmup), deadline.Token);
        receiverProcess.Refresh();
        long warmCpu = receiverProcess.TotalProcessorTime.Ticks - cpuIdleStart;
        using var pressure = Environment.GetEnvironmentVariable("DRIVEBENCH_BENCHMARK_PRESSURE") == "cpu"
            ? new CpuPressure() : null;
        var feedback = new ConcurrentQueue<TestPhone.FeedbackObservation>();
        // The compact Receiver recorder supplies the long-run feedback distributions.
        // Retaining an hour of individual peer receipts would pollute the resource test.
        if (seconds < 1800 && phone != null) phone.FeedbackObserved = feedback.Enqueue;
        var inputSamples = new List<(ulong Sequence, long Due, long Encode, long Submit, long Returned)>();
        if (phone != null && Environment.GetEnvironmentVariable("DRIVEBENCH_SOAK_DETAIL") == "1")
        {
            inputSamples.Capacity = 8192;
            phone.InputObserved = (seq, due, encode, submit, returned) =>
            {
                if (inputSamples.Count < inputSamples.Capacity) inputSamples.Add((seq, due, encode, submit, returned));
            };
        }
        ulong begin = phone?.SentInputSequence ?? 0;
        long allocStart = GC.GetTotalAllocatedBytes(false);
        int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2);
        long startUs = MonoClock.Us;
        WriteMarker("measured-start", startUs.ToString(CultureInfo.InvariantCulture));
#if DRIVEBENCH_SOAK_WINDOWS
        var counters = new List<string>();
        SampleCounters();
        long endUs = startUs + seconds * 1_000_000L;
        for (long nextUs = Math.Min(endUs, startUs + 300_000_000);; nextUs = Math.Min(endUs, nextUs + 300_000_000))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(0, nextUs - MonoClock.Us) / 1000d), deadline.Token);
            SampleCounters();
            if (nextUs == endUs) break;
        }

        void SampleCounters()
        {
            var state = receiver.SoakCounters();
            counters.Add(FormattableString.Invariant(
                $"receiver_counters,{MonoClock.Us},{state.Read},{state.Overflow},{state.Invalid},{state.Suspended},{state.Recovered}"));
        }
#else
        await Task.Delay(TimeSpan.FromSeconds(seconds), deadline.Token);
#endif
        long stopUs = MonoClock.Us;
        pressure?.Stop();
        int gc0 = GC.CollectionCount(0)-gen0, gc1 = GC.CollectionCount(1)-gen1, gc2 = GC.CollectionCount(2)-gen2;
        ulong end = phone?.SentInputSequence ?? 0;
        var view = receiver.View;
        long allocEnd = GC.GetTotalAllocatedBytes(false);
        if (phone != null) phone.FeedbackObserved = null;
        WriteMarker("measured-stop", stopUs.ToString(CultureInfo.InvariantCulture));
        bool validTraffic = activity switch
        {
            "active" => view.Armed && view.AppliedSequence > begin && end - begin >= (ulong)(seconds * 45),
            "paused" => view.Connected && !view.Armed && bridge.Status.Report.IsNeutral && end - begin >= (ulong)(seconds * 45),
            _ => !view.Connected && bridge.Ready && bridge.Status.Report.IsNeutral
        };
        while (!File.Exists(Path.Combine(directory, "retire"))) await Task.Delay(10, deadline.Token);
        await receiver.CloseFromPcAsync();
        receiver.SaveCompactTiming();
#if DRIVEBENCH_SOAK_WINDOWS
        File.WriteAllLines(Path.Combine(directory, "receiver-counters.csv"), counters);
#endif
        if (phone != null) await phone.Close();
        if (inputSamples.Count > 0)
        {
            using var sampleFile = File.CreateText(Path.Combine(directory, "peer-input.csv"));
            sampleFile.WriteLine("sequence,due_us,encode_us,submit_us,return_us");
            foreach (var row in inputSamples)
                sampleFile.WriteLine(FormattableString.Invariant($"{row.Sequence},{row.Due},{row.Encode},{row.Submit},{row.Returned}"));
        }
        using (var file = File.CreateText(Path.Combine(directory, "peer-feedback.csv")))
        {
            file.WriteLine("receipt_us,feedback,input,flags,generated_us,encoded_us");
            foreach (var sample in feedback)
                file.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{sample.ReceiptUs + 123456},{sample.Feedback},{sample.Input},{sample.Flags},{sample.ReceiverProducedUs},{sample.ReceiverEncodedUs}"));
        }
        File.WriteAllText(Path.Combine(directory, "workload.txt"), string.Create(CultureInfo.InvariantCulture,
            $"start_us={startUs} stop_us={stopUs} offered={end-begin} warmup_s={warmup} prior_active_cpu_ms={warmCpu/10000d:F1} receiver_setup_ms={(started-entered)/1000d:F1} host_ready_ms={(hostReady-launchingHost)/1000d:F1} receiver_post_host_setup_ms={(started-hostReady)/1000d:F1} receive_allocated_bytes={allocEnd-allocStart} receiver_gc={gc0}/{gc1}/{gc2} pressure_threads={pressure?.ThreadCount ?? 0} activity={activity} armed_at_end={view.Armed} last_applied={view.AppliedSequence} valid_traffic={validTraffic}"));
        if (!validTraffic && pressure == null)
            throw new Exception($"Unexpected traffic coverage: armed={view.Armed} applied={view.AppliedSequence} offered={end-begin}");

        void WriteMarker(string name, string value)
        {
            string path = Path.Combine(directory, name);
            File.WriteAllText(path + ".tmp", value);
            File.Move(path + ".tmp", path);
        }
    }

    // Engineering workload only. Keep the induced pressure separate from the normal trials.
    private sealed class CpuPressure : IDisposable
    {
        private readonly Thread[] _threads;
        private int _stop;
        internal int ThreadCount => _threads.Length;

        internal CpuPressure()
        {
            _threads = Enumerable.Range(0, Math.Clamp(Environment.ProcessorCount / 2, 1, 4))
                .Select(_ => new Thread(Work) { IsBackground = true, Name = "Phase 4 CPU test" }).ToArray();
            foreach (var thread in _threads) thread.Start();
        }

        private void Work()
        {
            ulong value = 1;
            while (Volatile.Read(ref _stop) == 0)
            {
                for (int i = 0; i < 2000; i++) value = value * 6364136223846793005UL + 1;
            }
            GC.KeepAlive(value);
        }

        internal void Stop() => Volatile.Write(ref _stop, 1);

        public void Dispose()
        {
            Stop();
            foreach (var thread in _threads) thread.Join();
        }
    }

    private static (long AtUs, double CpuMs, long Rss, ulong? Cycles, int Handles) Meter(Process process)
    {
        process.Refresh();
        ulong? cycles = OperatingSystem.IsWindows() && QueryProcessCycleTime(process.SafeHandle, out ulong value) ? value : null;
        return (MonoClock.Us, process.TotalProcessorTime.TotalMilliseconds, process.WorkingSet64, cycles,
            OperatingSystem.IsWindows() ? process.HandleCount : -1);
    }

    private static string DeltaCycles(ulong? start, ulong? stop) =>
        start.HasValue && stop >= start ? (stop.Value - start.Value).ToString(CultureInfo.InvariantCulture) : "unavailable";

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryProcessCycleTime(SafeProcessHandle process, out ulong cycles);

    private static Process StartCollector(string assembly, int pid, string directory)
    {
        Directory.CreateDirectory(directory);
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet") { UseShellExecute = false };
        foreach (string arg in new[] { assembly, pid.ToString(CultureInfo.InvariantCulture), directory, "resume" })
            start.ArgumentList.Add(arg);
        return Process.Start(start) ?? throw new IOException("Could not start EventPipe collector");
    }

    private static async Task StopCollector(Process process, string directory)
    {
        File.WriteAllText(Path.Combine(directory, "runtime-stop"), "");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        if (process.ExitCode != 0) throw new IOException($"EventPipe collector failed in {directory}");
    }

    private static async Task WaitFile(string path, Process process, CancellationToken token)
    {
        while (!File.Exists(path))
        {
            if (process.HasExited) throw new IOException($"Process {process.Id} stopped while waiting for {Path.GetFileName(path)} (exit {process.ExitCode})");
            await Task.Delay(5, token);
        }
    }
}
