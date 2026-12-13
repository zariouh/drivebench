using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DriveBench.Core;
using DriveBench.Receiver;
using DriveBench.Transport;

internal static class ReceiverUiCorrections
{
    internal static void Run(string host, string? profile = null, bool lanRebind = false)
    {
        if (profile != null)
        {
            Directory.CreateDirectory(profile);
            File.WriteAllText(Path.Combine(profile, "windows.csv"), "phase,start_qpc,end_qpc,receiver,host\n");
            File.WriteAllText(Path.Combine(profile, "fixture-resources.csv"),
                "phase,measurement_s,receiver_and_phone_allocated_B,receiver_and_phone_gc0,receiver_cpu_ms,host_cpu_ms,offered,receiver_private_end_B,host_private_end_B\n");
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/DriveBench.Receiver;component/Themes/Controls.xaml", UriKind.Relative)
        });
        var startup = new ReceiverStartup(recordingRestart: false);
        var window = new MainWindow(new(null, null, null), loadConnection: false, Path.GetFullPath(host), startup);
        Exception? failure = null;
        app.Startup += async (_, _) =>
        {
            try { await Check(); }
            catch (Exception error) { failure = error; }
            finally
            {
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                window.Closed += (_, _) => closed.TrySetResult();
                window.Close();
                try { await closed.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
                catch (TimeoutException error) { failure ??= error; }
                app.Shutdown(failure == null ? 0 : 1);
            }
        };
        app.Run();
        if (failure != null) throw new InvalidOperationException("Receiver UI correction test failed.", failure);

        async Task Check()
        {
            window.Show();
            var adapter = new ReceiverAdapter("fixture-lan", IPAddress.Loopback, "Local test", null);
            typeof(MainWindow).GetField("_autoPreparePending", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, true);
            var operation = (Task)Invoke("QueueConnection", adapter, false, true)!;
            await operation.WaitAsync(TimeSpan.FromSeconds(15));
            var receiver = Field<RemoteReceiver>("_receiver");
            Assert(receiver.ListeningEndpoint?.Address.Equals(IPAddress.Loopback) == true, "the actual TCP listener is ready");

            Assert(new[] { StartupPoint.FirstContentRendered, StartupPoint.DispatcherInput, StartupPoint.ListenerReady,
                StartupPoint.HostCreated, StartupPoint.IpcConnected, StartupPoint.ControllerReported,
                StartupPoint.ControllerNeutralReady, StartupPoint.AutomaticPreparationFinished }.All(startup.Reached),
                "first render, UI responsiveness and actual dry-run Host readiness milestones were reached");

            Invoke("OnPairFromSaved", window, new RoutedEventArgs());
            Assert(Element<FrameworkElement>("PairPanel").IsVisible && Field<string>("_pairText").Length > 0,
                "Pair another phone opens an actual invitation");
            long deadline = Field<long>("_qrUntil");
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert(receiver.CancelPairing(deadline), "the Receiver invalidates the active invitation");
            Invoke("Refresh", new object?[] { null });
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var regenerate = Element<Button>("RegenerateButton");
            Assert(regenerate.IsVisible && regenerate.IsEnabled,
                $"an invalidated invitation has a direct renewal action (visibility={regenerate.Visibility}, visible={regenerate.IsVisible}, enabled={regenerate.IsEnabled}, invitation={receiver.View.PairingExpiresUs != 0})");
            regenerate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(Field<long>("_qrUntil") > deadline, "renewal creates a fresh invitation");
            Element<Button>("CancelPairingButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(receiver.View.PairingExpiresUs == 0 && !Element<FrameworkElement>("PairPanel").IsVisible,
                "Cancel dismisses and invalidates the actual invitation");

            Invoke("OnPairFromSaved", window, new RoutedEventArgs());
            string token = Field<string>("_pairText").Split("token=")[1];
            await using var phone = await TestPhone.Connect(receiver, token, false, buttonVersion: 2, automatic: true);
            if (profile != null)
            {
                phone.SendPeriodUs = 8_333;
                await phone.Wait(() => receiver.View.Sync && !receiver.View.Armed, "authenticated inactive session");
                await Sample("paired-inactive", false, phone, receiver);
            }
            phone.AutoActivate = true;
            using var time = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!receiver.View.Armed) await Task.Delay(25, time.Token);
            Invoke("Refresh", new object?[] { null });
            var timer = Field<DispatcherTimer>("_previewTimer");
            Assert(timer.IsEnabled && timer.Interval == TimeSpan.FromSeconds(1d / 60), "visible preview uses the independent 60 Hz target");
            if (profile != null)
            {
                phone.Throttle = 16384;
                await phone.Wait(() => Field<HostConnection>("_host").Status.Report.Throttle > 0, "applied movement");
                await Sample("active-connection", true, phone, receiver);
                Invoke("OnHelp", window, new RoutedEventArgs());
                Assert(!timer.IsEnabled && Element<TextBlock>("HealthInputValue").Text == "Controls active",
                    "opening diagnostics paints the current active state");
                await Sample("active-diagnostics", true, phone, receiver);
                Invoke("OnShowConnection", window, new RoutedEventArgs());
            }
            window.WindowState = WindowState.Minimized;
            Assert(!timer.IsEnabled && receiver.View.Armed, "minimize suspends drawing while the session remains armed");
            if (profile != null) await Sample("active-minimized", true, phone, receiver);
            window.WindowState = WindowState.Normal;
            Invoke("OnSettings", window, new RoutedEventArgs());
            Assert(!timer.IsEnabled && receiver.View.Armed, "other views suspend drawing without stopping controls");
            Invoke("RecordConnection", "failed/bind-listener", adapter, null, new IOException("private test sentinel"));
            string summary = window.WindowsSummary();
            Assert(summary.Contains("stage=failed/bind-listener") && summary.Contains("error=IOException") &&
                summary.Contains("Listener: 127.0.0.1:") && !summary.Contains("private test sentinel"),
                "recording-off diagnostics use the listener owner and redact raw exception messages");
            Assert(summary.Contains("Startup timing v2") && summary.Contains("Automatic preparation: listener and controller ready"),
                "startup milestones are exported in the ordinary Windows summary");
            Console.WriteLine("PASS startup milestones reflect real window events, listener binding, IPC and dry-run neutral readiness");
            Console.WriteLine("PASS live WPF pairing, renewal and cancellation, preview scheduling, and sanitized recording-off diagnostics");
            if (lanRebind)
            {
                var retainedHost = Field<HostConnection>("_host");
                var replacement = (await Task.Run(ReceiverAdapter.ScanLan)).Candidates.FirstOrDefault() ??
                    throw new InvalidOperationException("The runner did not expose a real, eligible address to the production LAN scan.");
                Assert(await (Task<bool>)Invoke("RetireLanForChangeAsync", false)!, "the actual WPF retirement completes");
                Assert(retainedHost.Ready && ReferenceEquals(Field<HostConnection>("_host"), retainedHost) &&
                    receiver.ListeningEndpoint == null, "retirement preserves the same initialized Host");
                await ((Task)Invoke("QueueConnection", replacement, false, true)!).WaitAsync(TimeSpan.FromSeconds(15));
                var rebound = Field<RemoteReceiver>("_receiver");
                Assert(rebound.ListeningEndpoint?.Address.Equals(replacement.Address) == true &&
                    ReferenceEquals(Field<HostConnection>("_host"), retainedHost), "WPF rebind starts the replacement listener without restarting Host");
                Invoke("OnPairFromSaved", window, new RoutedEventArgs());
                Assert(rebound.View.PairingExpiresUs > 0 && Field<string>("_pairText").Contains($"host={replacement.Address}"),
                    "fresh QR carries the replacement address");
                await (Task)Invoke("StopByRequestAsync")!;
                await (Task)Invoke("LoadLanAdaptersAsync", true, true, false)!;
                Assert(Field<RemoteReceiver>("_receiver") == null && Field<HostConnection>("_host") == null,
                    "network refresh does not undo explicit Stop");
                Invoke("CompleteAdapterScan", new object?[] { null });
                Invoke("SetAdapterChoices", Array.Empty<ReceiverAdapter>(), null);
                var adapterLabel = Element<TextBlock>("AdapterName");
                var adapterIcon = Element<ContentControl>("SetupAdapterIcon");
                var refreshButton = Element<Button>("RefreshAdapters");
                int mutations = 0;
                var descriptor = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
                EventHandler changed = (_, _) => mutations++;
                descriptor.AddValueChanged(adapterLabel, changed);
                try
                {
                    var originalIcon = adapterIcon.Content;
                    for (int i = 0; i < 3; i++)
                    {
                        Invoke("BeginAdapterScan", false);
                        Invoke("UpdateSetup", false, null, OutputReadback.Unavailable);
                        Invoke("CompleteAdapterScan", new object?[] { null });
                        Invoke("SetAdapterChoices", Array.Empty<ReceiverAdapter>(), null);
                        Assert(adapterLabel.Text == "Waiting for a local network" && ReferenceEquals(originalIcon, adapterIcon.Content) &&
                            refreshButton.IsEnabled, "background scan preserves waiting text, icon and controls");
                    }
                    Assert(mutations == 0, "routine revalidation produces no label change");
                    Invoke("BeginAdapterScan", true);
                    Assert(adapterLabel.Text == "Checking available connections…" && !refreshButton.IsEnabled,
                        "explicit refresh still presents progress");
                    Invoke("CompleteAdapterScan", "Windows could not verify the local network.");
                    Invoke("UpdateSetup", false, null, OutputReadback.Unavailable);
                    Assert(Element<TextBlock>("SetupHint").Text.StartsWith("Windows could not verify"), "scan error is displayed");
                }
                finally { descriptor.RemoveValueChanged(adapterLabel, changed); }
                Console.WriteLine("PASS background scans preserve WPF layout inputs and explicit refresh/error transitions");
                Console.WriteLine("PASS WPF LAN rebind retains the packaged dry-run Host, updates the QR address, and honors Stop");
            }
        }

        async Task Sample(string phase, bool armed, TestPhone phone, RemoteReceiver receiver)
        {
            await Task.Delay(1200); // Settle this presentation transition before sampling.
            using var current = Process.GetCurrentProcess();
            var hostId = typeof(HostConnection).GetProperty("ProcessId", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(Field<HostConnection>("_host")) as int?;
            using var output = Process.GetProcessById(hostId ?? throw new IOException("Missing Host."));
            var receiverCpu = current.TotalProcessorTime;
            var hostCpu = output.TotalProcessorTime;
            int gen0 = GC.CollectionCount(0);
            long bytes = GC.GetTotalAllocatedBytes(precise: true);
            ulong sent = phone.SentInputSequence;
            long from = Stopwatch.GetTimestamp();
            await Task.Delay(TimeSpan.FromSeconds(15));
            long to = Stopwatch.GetTimestamp();
            bytes = GC.GetTotalAllocatedBytes(precise: true) - bytes;
            gen0 = GC.CollectionCount(0) - gen0;
            current.Refresh();
            output.Refresh();
            var view = receiver.View;
            Assert(view.Connected && view.Armed == armed && phone.Armed == armed, $"stable control state through {phase}");
            File.AppendAllText(Path.Combine(profile!, "windows.csv"), FormattableString.Invariant(
                $"{phase},{from},{to},{current.Id},{output.Id}\n"));
            File.AppendAllText(Path.Combine(profile!, "fixture-resources.csv"), FormattableString.Invariant(
                $"{phase},{Stopwatch.GetElapsedTime(from, to).TotalSeconds:F3},{bytes},{gen0},{(current.TotalProcessorTime - receiverCpu).TotalMilliseconds:F2},{(output.TotalProcessorTime - hostCpu).TotalMilliseconds:F2},{phone.SentInputSequence - sent},{current.PrivateMemorySize64},{output.PrivateMemorySize64}\n"));
        }

        T Field<T>(string name) => (T)typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        T Element<T>(string name) => (T)window.FindName(name);
        object? Invoke(string name, params object?[] args) =>
            typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);
        static void Assert(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("Expected " + message);
        }
    }
}
