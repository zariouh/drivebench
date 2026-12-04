using System.Diagnostics;
using System.Net;
using DriveBench.Core;
using DriveBench.Transport;

internal static class DedicatedFeedbackChecks
{
    internal static async Task RunIsolated()
    {
        foreach (string mode in new[] { "async", "dedicated" })
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(DedicatedFeedbackChecks).Assembly.Location);
            start.ArgumentList.Add("--phase4-feedback-contention-child");
            start.Environment[WindowsExecutionProfile.FeedbackVariable] = mode;
            using var child = Process.Start(start) ?? throw new IOException("Could not start contention trial");
            try
            {
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
                Check(child.ExitCode == 0, $"Feedback contention failed in {mode}");
            }
            finally { if (!child.HasExited) child.Kill(); }
        }
    }

    internal static void Run()
    {
        bool dedicated = WindowsExecutionProfile.DedicatedFeedback;
        var output = new FakeOutput();
        var receiver = new RemoteReceiver(output);
        try
        {
            receiver.Start(IPAddress.Loopback, 0, 0);
            var token = receiver.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
            var phone = TestPhone.Connect(receiver, token, false, automatic: true, dedicatedInput: true,
                dedicatedFeedbackReader: true).GetAwaiter().GetResult();
            try
            {
                phone.AutoActivate = true;
                phone.Wait(() => receiver.View.Armed && phone.Armed, "feedback contention activation").GetAwaiter().GetResult();
                phone.Throttle = 32100;
                phone.Wait(() => output.Report.Throttle > 0, "feedback contention movement").GetAwaiter().GetResult();
                using var entered = new ManualResetEventSlim();
                using var release = new ManualResetEventSlim();
                using var exited = new ManualResetEventSlim();
                using var newFeedback = new ManualResetEventSlim();
                long heldAt = long.MaxValue;
                long receivedAt = 0;
                phone.FeedbackObserved = sample =>
                {
                    if (sample.ReceiverEncodedUs < Volatile.Read(ref heldAt)) return;
                    Interlocked.CompareExchange(ref receivedAt, sample.ReceiptUs + 123_456, 0);
                    newFeedback.Set();
                };
                ThreadPool.GetMinThreads(out int min, out int minIo);
                ThreadPool.GetMaxThreads(out int max, out int maxIo);
                Check(ThreadPool.SetMinThreads(1, minIo) && ThreadPool.SetMaxThreads(1, maxIo), "Could not hold managed pool");
                try
                {
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        entered.Set();
                        release.Wait();
                        exited.Set();
                    });
                    Check(entered.Wait(3000), "Managed pool did not stop");
                    ulong initial = receiver.View.AcceptedSequence;
                    Volatile.Write(ref heldAt, MonoClock.Us + 15_000);
                    bool progressed = newFeedback.Wait(220);
                    Check(progressed == dedicated, "Feedback did not follow the expected worker boundary");
                    Check(receiver.View.Armed && receiver.View.AcceptedSequence > initial && output.Report.Throttle > 0,
                        "Congested feedback blocked movement");
                    if (dedicated) Check(receiver.FeedbackThreadId != 0, "Dedicated feedback identity missing");
                }
                finally
                {
                    release.Set();
                    if (entered.IsSet) Check(exited.Wait(3000), "Managed pool did not resume");
                    ThreadPool.SetMaxThreads(max, maxIo);
                    ThreadPool.SetMinThreads(min, minIo);
                }
                Check(newFeedback.Wait(2000), "Feedback did not resume");
                phone.FeedbackObserved = null;
                phone.Close().GetAwaiter().GetResult();
                Console.WriteLine($"PASS mode={WindowsExecutionProfile.FeedbackMode} feedback-during-pool-hold={dedicated} first-feedback-ms={(receivedAt-heldAt)/1000d:F3}; authenticated movement continued");
            }
            finally { phone.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        }
        finally { receiver.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
