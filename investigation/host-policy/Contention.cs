#:property PublishAot=false
#:property RestorePackagesWithLockFile=false
// This executable belongs to the replay runner. It never runs in Receiver or Host.
using System.Diagnostics;

if (args is not [var markers, var evidence, var percent] || !int.TryParse(percent, out int duty) || duty is < 0 or > 95)
    return 2;
using var process = Process.GetCurrentProcess();
using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(7));
int cores = Environment.ProcessorCount;
var workers = new Thread[duty == 0 ? 0 : cores];
for (int i = 0; i < workers.Length; i++)
{
    int phase = i;
    workers[i] = new Thread(() =>
    {
        long quantum = Stopwatch.Frequency / 10;
        Thread.Sleep(100 * phase / cores);
        while (!stop.IsCancellationRequested)
        {
            long until = Stopwatch.GetTimestamp() + quantum * duty / 100;
            while (Stopwatch.GetTimestamp() < until && !stop.IsCancellationRequested) Thread.SpinWait(256);
            Thread.Sleep(100 - duty);
        }
    }) { IsBackground = true };
    workers[i].Start();
}
File.WriteAllText(Path.Combine(markers, "load-ready"), "");
bool Wait(string name)
{
    while (!stop.IsCancellationRequested && !File.Exists(Path.Combine(markers, name)))
        Thread.Sleep(50);
    return !stop.IsCancellationRequested;
}
if (Wait("start"))
{
    process.Refresh();
    double cpu = process.TotalProcessorTime.TotalMilliseconds;
    long start = Stopwatch.GetTimestamp();
    if (Wait("stop"))
    {
        double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
        process.Refresh();
        double cpuMs = process.TotalProcessorTime.TotalMilliseconds - cpu;
        File.WriteAllText(Path.Combine(evidence, "contention.json"), FormattableString.Invariant(
            $"{{\"workers\":{workers.Length},\"logical_cpus\":{cores},\"duty_percent\":{duty},\"duration_s\":{seconds:F3},\"load_cpu_ms\":{cpuMs:F3},\"load_guest_capacity_percent\":{cpuMs/(10*cores*seconds):F2}}}"));
    }
}
stop.Cancel();
foreach (var worker in workers) worker.Join();
return 0;
