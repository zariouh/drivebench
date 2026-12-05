using System.Diagnostics;
using System.Globalization;
using DriveBench.Transport;

internal static class SoakResources
{
    internal static async Task SampleUntilStopped(string directory, Process receiver, Process host, CancellationToken token)
    {
        const long intervalUs = 300_000_000;
        var rows = new List<string>
        {
            "pc_us,process,cpu_ms,working_set_bytes,private_bytes,threads,handles"
        };
        string stop = Path.Combine(directory, "measured-stop");
        long next = 0;
        while (true)
        {
            long now = MonoClock.Us;
            bool done = File.Exists(stop);
            if (done || now >= next)
            {
                Sample(receiver, "receiver");
                Sample(host, "host");
                if (next == 0) next = now;
                next += intervalUs;
            }
            if (done) break;
            if (receiver.HasExited || host.HasExited) throw new IOException("A soak process exited before the workload ended");
            await Task.Delay(TimeSpan.FromSeconds(1), token);
        }
        File.WriteAllLines(Path.Combine(directory, "resources.csv"), rows);

        void Sample(Process process, string role)
        {
            process.Refresh();
            rows.Add(string.Create(CultureInfo.InvariantCulture,
                $"{MonoClock.Us},{role},{process.TotalProcessorTime.TotalMilliseconds:F3},{process.WorkingSet64},{process.PrivateMemorySize64},{process.Threads.Count},{process.HandleCount}"));
        }
    }
}
