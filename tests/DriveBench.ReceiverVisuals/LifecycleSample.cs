using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Windows;
using DriveBench.Core;
using DriveBench.Receiver;
using DriveBench.Transport;

// Same fixture in both revisions. No adapter enumeration or real driver in these measurements.
internal static class LifecycleSample
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryProcessCycleTime(IntPtr process, out ulong cycles);
    private static ulong Cycles(Process? process)
    {
        if (process == null) return 0;
        if (!QueryProcessCycleTime(process.Handle, out ulong value)) throw new System.ComponentModel.Win32Exception();
        return value;
    }

    public static void Run(string host, string directory)
    {
        Directory.CreateDirectory(directory);
        Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable, directory);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/DriveBench.Receiver;component/Themes/Controls.xaml", UriKind.Relative)
        });
        Exception? failure = null;
        app.Startup += async (_, _) =>
        {
            var start = Stopwatch.StartNew();
            var window = new MainWindow(new(directory, null, null), false, host);
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            object? Field(string name) => typeof(MainWindow).GetField(name, flags)!.GetValue(window);
            try
            {
                window.Show();
                var show = start.ElapsedMilliseconds;
                typeof(MainWindow).GetMethod("BeginController", flags)?.Invoke(window, null);
                if (typeof(MainWindow).GetField("_controllerStartup", flags)?.GetValue(window) is Task controller)
                    await controller.WaitAsync(TimeSpan.FromSeconds(15));
                Console.WriteLine($"window-show-ms={show} offline-settled-ms={start.ElapsedMilliseconds} host={Field("_host") != null}");
                await Sample("offline", null);
                start.Restart();
                var loop = new ReceiverAdapter("fixture", IPAddress.Loopback, "Fixture", null);
                await ((Task)typeof(MainWindow).GetMethod("QueueConnection", flags)!.Invoke(window, [loop, false, false])!)
                    .WaitAsync(TimeSpan.FromSeconds(15));
                var receiver = (RemoteReceiver)Field("_receiver")!;
                if (Field("_host") is not HostConnection { CanArm: true }) throw new IOException("Neutral handshake failed");
                Console.WriteLine($"prepare-from-offline-ms={start.ElapsedMilliseconds}");
                await Sample("listening", null);
                var token = receiver.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
                await using var phone = await TestPhone.Connect(receiver, token, false, automatic: true, buttonVersion: 2,
                    dedicatedInput: true, dedicatedFeedbackReader: true);
                phone.AutoActivate = true;
                await phone.Wait(() => receiver.View.Armed && phone.Armed, "automatic activation");
                phone.Throttle = 16000;
                await Sample("active", phone);
                if (!receiver.View.Armed || !phone.Armed) throw new IOException("Lost driving authority");
            }
            catch (Exception error) { failure = error; }
            finally
            {
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                window.Closed += (_, _) => done.TrySetResult();
                window.Close();
                try { await done.Task.WaitAsync(TimeSpan.FromSeconds(12)); }
                catch (Exception error) { failure ??= error; }
                app.Shutdown();
            }

            async Task Sample(string phase, TestPhone? phone)
            {
                await Task.Delay(1500);
                using var self = Process.GetCurrentProcess();
                using var child = Field("_host") is HostConnection output ?
                    Process.GetProcessById((int)typeof(HostConnection).GetProperty("ProcessId", flags)!.GetValue(output)!) : null;
                var selfCycles = Cycles(self);
                var hostCycles = Cycles(child);
                var cpu = self.TotalProcessorTime;
                var childCpu = child?.TotalProcessorTime ?? default;
                var before = phone?.SentInputSequence ?? 0;
                var watch = Stopwatch.StartNew();
                long bytes = GC.GetTotalAllocatedBytes(true);
                await Task.Delay(phone == null ? 6000 : 25000);
                bytes = GC.GetTotalAllocatedBytes(true) - bytes;
                var seconds = watch.Elapsed.TotalSeconds;
                var hz = ((phone?.SentInputSequence ?? 0) - before) / seconds;
                self.Refresh();
                child?.Refresh();
                Console.WriteLine(FormattableString.Invariant($"{phase} seconds={seconds:F3} receiver-peer-B={bytes} receiver-peer-cpu-ms={(self.TotalProcessorTime - cpu).TotalMilliseconds:F2} host-cpu-ms={((child?.TotalProcessorTime ?? default) - childCpu).TotalMilliseconds:F2} offered-hz={hz:F2} receiver-cycles={Cycles(self)-selfCycles} host-cycles={Cycles(child)-hostCycles}"));
            }
        };
        app.Run();
        if (failure != null) throw new InvalidOperationException("Lifecycle sample failed", failure);
    }
}
