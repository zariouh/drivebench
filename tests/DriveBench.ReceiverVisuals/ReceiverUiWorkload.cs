using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using DriveBench.Core;
using DriveBench.Receiver;
using DriveBench.Transport;

internal static class ReceiverUiWorkload
{
    internal static void Run(string host, string directory, bool firstHostOnly = false)
    {
        Directory.CreateDirectory(directory);
        Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable, directory);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/DriveBench.Receiver;component/Themes/Controls.xaml", UriKind.Relative)
        });
        var window = new MainWindow(new(directory, null, null), false, Path.GetFullPath(host));
        Exception? failed = null;
        bool windowClosed = false;
        window.Closed += (_, _) => windowClosed = true;
        bool observePolicy = Environment.GetEnvironmentVariable("DRIVEBENCH_HOST_POLICY_CAPTURE") == "1";
        var processes = new List<string> { "role,pid", $"receiver,{Environment.ProcessId}" };
        var report = new List<string> { "Native WPF, authenticated loopback UDP, native named pipes, packaged Host, dry-run controller. CPU includes the local synthetic phone." };
        int layouts = 0;
        window.LayoutUpdated += (_, _) => layouts++;
        app.Startup += async (_, _) =>
        {
            try { await Exercise(); }
            catch (Exception ex) { failed = ex; }
            finally
            {
                if (window.IsLoaded && !windowClosed)
                {
                    var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    window.Closed += (_, _) => closed.TrySetResult();
                    window.Close();
                    try { await closed.Task.WaitAsync(TimeSpan.FromSeconds(12)); }
                    catch (TimeoutException ex) { failed ??= ex; }
                }
                if (observePolicy) File.WriteAllLines(Path.Combine(directory, "processes.csv"), processes);
                File.WriteAllLines(Path.Combine(directory, "ui-workload.txt"), report);
                app.Shutdown(failed == null ? 0 : 1);
            }
        };
        app.Run();
        if (failed != null) throw new InvalidOperationException("Native WPF workload failed", failed);

        async Task Exercise()
        {
            window.Show();
            var loopback = new ReceiverAdapter("wpf-fixture", IPAddress.Loopback, "WPF engineering peer", null);
            var preparing = (Task)Invoke("QueueConnection", loopback, false, true)!;
            await preparing.WaitAsync(TimeSpan.FromSeconds(15));
            var receiver = Field<RemoteReceiver>("_receiver") ?? throw new InvalidOperationException("Receiver did not bind.");
            var firstHost = Field<HostConnection>("_host") ?? throw new InvalidOperationException("Host did not start.");
            await WaitFor(() => firstHost.CanArm, "neutral controller readiness");
            if (observePolicy) processes.Add($"host,{ProcessId(firstHost)}");

            using var metrics = Process.GetCurrentProcess();
            await Measure("listening", TimeSpan.FromSeconds(5), null, null);
            Invoke("OnNewQr", window, new RoutedEventArgs());
            var invitation = Field<string>("_pairText") ?? throw new InvalidOperationException("Pairing action did not create a live invitation.");
            if (!Element<FrameworkElement>("PairPanel").IsVisible || Element<Image>("PairQr").Source == null)
                throw new InvalidOperationException("The live invitation was not rendered in the pairing workspace.");
            Element<RadioButton>("SettingsButton").IsChecked = true;
            Element<RadioButton>("ConnectionButton").IsChecked = true;
            if (!Element<FrameworkElement>("PairPanel").IsVisible || Field<string>("_pairText") != invitation)
                throw new InvalidOperationException("Navigation replaced the current pairing invitation.");
            string token = invitation.Split("token=")[1];
            await using var phone = await TestPhone.Connect(receiver, token, false, buttonVersion: 2, automatic: true,
                dedicatedInput: true, dedicatedFeedbackReader: true, persistent: observePolicy);
            phone.SendPeriodUs = 16_667;
            report.Add($"activation_requested_qpc={Stopwatch.GetTimestamp()}");
            phone.AutoActivate = true;
            await WaitFor(() => receiver.View.Armed && phone.Armed, "automatic neutral activation");
            report.Add($"activation_observed_qpc={Stopwatch.GetTimestamp()}");
            await Measure("active", TimeSpan.FromSeconds(firstHostOnly ? 4 : 12), phone, null);
            if (firstHostOnly)
            {
                report.Add("PASS: authenticated first activation and movement, preserving the initial Host recording on orderly retirement.");
                return;
            }
            window.WindowState = WindowState.Minimized;
            await Measure("minimized", TimeSpan.FromSeconds(12), phone, null);
            window.WindowState = WindowState.Normal;
            await Measure("preview", TimeSpan.FromSeconds(12), phone, iteration =>
            {
                // Exercise the actual meter renderer in the dry-run fixture.
                Invoke("PresentControls", new ObservedController((ushort)(iteration % 2 * 0x10),
                    0, (byte)(iteration % 2 == 0 ? 64 : 140), (short)(iteration % 2 == 0 ? -5900 : 5900), 0, 0, 0, 0), null);
            }, interactionStride: 2);
            await Measure("navigation-theme", TimeSpan.FromSeconds(12), phone, iteration =>
            {
                if (iteration % 2 == 0)
                {
                    Element<RadioButton>("SettingsButton").IsChecked = true;
                    Element<RadioButton>(iteration % 4 == 0 ? "LightTheme" : "DarkTheme").IsChecked = true;
                }
                else Element<RadioButton>("ConnectionButton").IsChecked = true;
            });
            await Measure("resize", TimeSpan.FromSeconds(6), phone, iteration =>
            {
                window.Width = iteration % 2 == 0 ? 820 : 1280;
                window.Height = iteration % 2 == 0 ? 610 : 820;
            }, interactionStride: 12);
            Element<RadioButton>("SettingsButton").IsChecked = true;
            Invoke("OnConnectionSettings", window, new RoutedEventArgs());
            if (!Element<FrameworkElement>("SetupPanel").IsVisible)
                throw new InvalidOperationException("The connection settings did not expose the setup workflow.");
            Invoke("OnRefreshAdapters", window, new RoutedEventArgs());
            await Measure("connection-settings", TimeSpan.FromSeconds(6), phone, null);
            if (!ReferenceEquals(receiver, Field<RemoteReceiver>("_receiver")))
                throw new InvalidOperationException("Adapter inspection replaced the active Receiver.");
            Element<RadioButton>("SettingsButton").IsChecked = true;

            phone.Throttle = 0;
            await WaitFor(() => firstHost.Status.Report.IsNeutral, "neutral after synthetic movement");
            window.WindowState = WindowState.Minimized;
            using var failedHost = Process.GetProcessById(ProcessId(firstHost));
            long recoveryStart = Stopwatch.GetTimestamp();
            failedHost.Kill();
            await failedHost.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await WaitFor(() => Field<HostConnection>("_host") is { } replacement && replacement != firstHost && replacement.CanArm,
                "minimized automatic recovery after previous Host exit");
            var replacement = Field<HostConnection>("_host")!;
            if (observePolicy)
            {
                processes.Add($"host,{ProcessId(replacement)}");
                report.Add(FormattableString.Invariant($"first_replacement_to_neutral_ms={Stopwatch.GetElapsedTime(recoveryStart).TotalMilliseconds:F2}"));
            }
            window.WindowState = WindowState.Normal;
            using var dialogHost = Process.GetProcessById(ProcessId(replacement));
            Exception? recoveryError = null;
            var confirmation = new ReceiverConfirmation(window, "Stop Receiver?",
                "Stop listening and disconnect the phone? Saved pairing will be retained.", "Stop Receiver");
            confirmation.Loaded += async (_, _) =>
            {
                try
                {
                    long modalRecoveryStart = Stopwatch.GetTimestamp();
                    dialogHost.Kill();
                    await dialogHost.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    await WaitFor(() => Field<HostConnection>("_host") is { } next && next != replacement && next.CanArm,
                        "automatic Host recovery while Settings and confirmation remain open");
                    if (observePolicy)
                    {
                        processes.Add($"host,{ProcessId(Field<HostConnection>("_host")!)}");
                        report.Add(FormattableString.Invariant($"modal_replacement_to_neutral_ms={Stopwatch.GetElapsedTime(modalRecoveryStart).TotalMilliseconds:F2}"));
                    }
                    if (!confirmation.IsVisible || !Element<FrameworkElement>("SettingsPanel").IsVisible)
                        throw new InvalidOperationException("Recovery dismissed the confirmation or changed Settings.");
                }
                catch (Exception ex) { recoveryError = ex; }
                finally { confirmation.Close(); }
            };
            confirmation.ShowDialog();
            if (recoveryError != null) throw new InvalidOperationException("Modal recovery failed.", recoveryError);
            if (observePolicy)
            {
                var currentHost = Field<HostConnection>("_host")!;
                long disconnected = Stopwatch.GetTimestamp();
                receiver.DisconnectPhone();
                await WaitFor(() => !receiver.View.Connected && currentHost.CanArm, "authenticated disconnect and neutral output");
                report.Add(FormattableString.Invariant($"disconnect_to_neutral_ms={Stopwatch.GetElapsedTime(disconnected).TotalMilliseconds:F2}"));

                long reconnect = Stopwatch.GetTimestamp();
                await using var resumed = await TestPhone.Connect(receiver, phone.Credential, true, persistent: true,
                    deviceId: phone.DeviceId, buttonVersion: 2, automatic: true);
                if (resumed.Session == phone.Session || resumed.Armed)
                    throw new InvalidOperationException("Saved identity reconnected without a fresh disarmed session.");
                resumed.AutoActivate = true;
                await WaitFor(() => receiver.View.Armed && resumed.Armed, "fresh neutral proof and automatic activation after saved reconnect");
                report.Add(FormattableString.Invariant($"saved_reconnect_to_armed_ms={Stopwatch.GetElapsedTime(reconnect).TotalMilliseconds:F2}"));
                resumed.Throttle = 16_000;
                await WaitFor(() => currentHost.Status.Report.Throttle != 0, "movement after saved reconnect");
                if (!ReferenceEquals(currentHost, Field<HostConnection>("_host")))
                    throw new InvalidOperationException("Phone reconnect replaced the healthy Host.");
                report.Add("PASS: saved reconnect used a fresh authenticated session and retained the current Host policy.");
            }

            using var liveHost = Process.GetProcessById(ProcessId(Field<HostConnection>("_host")!));
            var shutdown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_, _) => shutdown.TrySetResult();
            window.Close();
            await shutdown.Task.WaitAsync(TimeSpan.FromSeconds(12));
            if (!liveHost.HasExited) throw new InvalidOperationException("Window closed before replacement Host retirement.");
            report.Add("PASS: authenticated automatic activation, active motion during minimize/preview/navigation/adapter inspection, minimized and modal Host recovery, and Host retirement before window closure.");

            async Task Measure(string name, TimeSpan duration, TestPhone? driving, Action<int>? interact, int interactionStride = 24)
            {
                TimeSpan cpu = metrics.TotalProcessorTime;
                int beforeLayouts = layouts;
                long allocation = GC.GetTotalAllocatedBytes(false);
                ulong sent = driving?.SentInputSequence ?? 0;
                int iteration = 0;
                var timer = Stopwatch.StartNew();
                var initial = receiver.View;
                while (timer.Elapsed < duration)
                {
                    int i = iteration++;
                    if (driving != null) driving.Throttle = (ushort)(i % 2 == 0 ? 21_000 : 46_000);
                    if (i % interactionStride == 0) interact?.Invoke(i / interactionStride);
                    await Task.Delay(50);
                    if (driving != null && (!receiver.View.Armed || !firstHost.Ready))
                        throw new InvalidOperationException($"Driving authority or Host readiness lost during {name}.");
                }
                metrics.Refresh();
                var view = receiver.View;
                if (driving != null && (view.AcceptedSequence <= initial.AcceptedSequence || firstHost.Status.Report.Throttle == 0))
                    throw new InvalidOperationException($"No authenticated movement delivered during {name}.");
                report.Add(FormattableString.Invariant($"{name},seconds={timer.Elapsed.TotalSeconds:F2},cpu_ms={(metrics.TotalProcessorTime - cpu).TotalMilliseconds:F1},rss_bytes={metrics.WorkingSet64},managed_allocated_bytes={GC.GetTotalAllocatedBytes(false) - allocation},handles={metrics.HandleCount},threads={metrics.Threads.Count},layout_updates={layouts - beforeLayouts},sender_sequences={(driving?.SentInputSequence ?? 0) - sent},accepted_sequence_delta={view.AcceptedSequence - initial.AcceptedSequence}"));
            }
        }

        T? Field<T>(string name) where T : class => typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(window) as T;
        T Element<T>(string name) => (T)window.FindName(name);
        object? Invoke(string method, params object?[] values) => typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, values);
    }

    private static async Task WaitFor(Func<bool> condition, string description)
    {
        var until = Stopwatch.StartNew();
        while (!condition())
        {
            if (until.Elapsed > TimeSpan.FromSeconds(12)) throw new TimeoutException($"Timed out waiting for {description}.");
            await Task.Delay(20);
        }
    }

    private static int ProcessId(HostConnection host) => (int)(typeof(HostConnection)
        .GetProperty("ProcessId", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(host)
        ?? throw new InvalidOperationException("No Host process ID."));
}
