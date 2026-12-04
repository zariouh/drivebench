using System.IO;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DriveBench.Transport;
using DriveBench.Core;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using QRCoder;

namespace DriveBench.Receiver;
public partial class MainWindow : Window
{
    private bool UsbSelected => TransportPicker.SelectedIndex == 1;
    private Task _timingWrite = Task.CompletedTask;
    private Task _startupCleanup = Task.CompletedTask;
    private bool _startingOutput;
    private Task _identityDiscoveryCleanup = Task.CompletedTask;
    private long _savedReceiveFault = -1;
    private readonly string _timingPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "DriveBench-receiver-timing.log");
    private HostConnection? _host;
    private readonly OutputSlot _output = new();
    private readonly RecoveryPolicy _recovery = new();
    private readonly SemaphoreSlim _controllerGate = new(1,1);
    private RemoteReceiver? _receiver;
    private WifiLatencyController? _wifiLatency;
    private ReceiverDiscovery? _discovery;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private IPAddress? _address;
    private string? _pairText;
    private long _qrUntil;
    private bool _closing, _closed;
    private FlightJournal? _flightJournal;
    private readonly AdmissionTrace? _admissionTrace;
    private bool _reportedAdmissionIncident;
    private Task _diagnosticsExport = Task.CompletedTask;
    private IntPtr _powerNotification;
    private HwndSource? _powerSource;
    private static readonly Guid ConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        RegisterFlightPowerNotifications();
    }

    [Conditional("DRIVEBENCH_FLIGHT_RECORDER")]
    private void RegisterFlightPowerNotifications()
    {
        _powerSource = PresentationSource.FromVisual(this) as HwndSource;
        if (_powerSource == null) return;
        _powerSource.AddHook(PowerMessage);
        var setting = ConsoleDisplayState;
        _powerNotification = RegisterPowerSettingNotification(_powerSource.Handle, ref setting, 0);
        FlightRecording.Record(FlightKind.POWER, FlightRecorder.NowUs, flags: _powerNotification != IntPtr.Zero ? 1 : 0,
            reason: FlightReason.START);
    }
    private IntPtr PowerMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != 0x0218) return IntPtr.Zero;
        var reason = wParam.ToInt64() switch
        {
            0x0004 => FlightReason.SYSTEM_SUSPEND, 0x0012 => FlightReason.SYSTEM_RESUME,
            0x000A => FlightReason.POWER_STATUS, _ => FlightReason.NONE
        };
        long value = 0;
        if (wParam.ToInt64() == 0x8013 && lParam != IntPtr.Zero &&
            Marshal.PtrToStructure<Guid>(lParam) == ConsoleDisplayState && Marshal.ReadInt32(lParam, 16) == 4)
        {
            reason = FlightReason.DISPLAY;
            value = Marshal.ReadInt32(lParam, 20);
        }
        if (reason != FlightReason.NONE)
            FlightRecording.Record(FlightKind.POWER, FlightRecorder.NowUs, a: value, reason: reason,
                incident: reason is FlightReason.SYSTEM_SUSPEND or FlightReason.SYSTEM_RESUME);
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, uint flags);
    [DllImport("user32.dll")]
    private static extern bool UnregisterPowerSettingNotification(IntPtr notification);

    private async void OnExportDiagnostics(object sender, RoutedEventArgs e)
    {
        if (_flightJournal is not { } journal || !_diagnosticsExport.IsCompleted || _closing) return;
        var picker = new Microsoft.Win32.SaveFileDialog {
            Title = "Export DriveBench diagnostics", Filter = "ZIP archive (*.zip)|*.zip",
            FileName = $"DriveBench-Windows-{DateTime.Now:yyyyMMdd-HHmmss}.zip"
        };
        if (picker.ShowDialog(this) != true) return;
        DiagnosticsButton.IsEnabled = false;
        DiagnosticStatus.Text = "Preparing diagnostics…";
        try
        {
            string transport = _receiver?.TransportReport ?? "Receiver not started";
            _diagnosticsExport = Task.Run(() => journal.Export(picker.FileName, zip =>
            {
                _admissionTrace?.WriteZipEntries(zip);
                using var writer = new StreamWriter(zip.CreateEntry("transport.txt").Open());
                writer.WriteLine(transport);
            }));
            await _diagnosticsExport;
            DiagnosticStatus.Text = "Diagnostics ZIP saved.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { DiagnosticStatus.Text = "Could not save the diagnostics ZIP. Choose a writable folder."; }
        finally { if (!_closing) DiagnosticsButton.IsEnabled = true; }
    }
    public MainWindow()
    {
        InitializeComponent();
        BuildStatus.Text = LatencyTrace.MinimalBuild
            ? $"Receiver {RemoteReceiver.Version} · Minimal diagnostics experiment" : $"Receiver {RemoteReceiver.Version}";
        if (FlightRecording.Enabled && Environment.GetEnvironmentVariable(AdmissionTrace.EnvironmentVariable) == "1")
        {
            _admissionTrace = new AdmissionTrace();
            DiagnosticStatus.Text = "Admission recording is on. Export diagnostics after a delay.";
        }
        DiagnosticsButton.IsEnabled = FlightRecording.Enabled;
        _flightJournal = FlightRecording.Enabled ? new FlightJournal(FlightRecorder.Receiver,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriveBench", "flight"),
            () => Volatile.Read(ref _host)?.FlightSnapshot()) : null;
        TransportPicker.SelectedIndex = 0;
        _timer.Tick += (_, _) => Refresh();
    }

    private void OnTransportChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (Adapters != null) LoadAdapters();
    }

    private void OnRefreshAdapters(object sender, RoutedEventArgs e) => LoadAdapters();
    private void LoadAdapters()
    {
        if (_receiver != null || _closing) return;
        try
        {
            var adapters = ReceiverAdapter.Enumerate(UsbSelected);
            Adapters.ItemsSource = adapters;
            Adapters.SelectedIndex = adapters.Length > 0 ? 0 : -1;
            StartButton.IsEnabled = adapters.Length > 0;
            Status.Text = adapters.Length > 0 ? "Select the adapter and start Receiver." :
                UsbSelected ? "Connect a USB data cable, enable USB tethering on Android, then click Refresh." :
                "Connect the PC to your local network, then click Refresh.";
        }
        catch (NetworkInformationException)
        {
            Adapters.ItemsSource = null;
            StartButton.IsEnabled = false;
            Status.Text = "Windows could not list network adapters. Check the connection and click Refresh.";
        }
    }
    private async void OnStart(object sender, RoutedEventArgs e)
    {
        if (_receiver != null || Adapters.SelectedItem is not ReceiverAdapter adapter) return;
        var oldApps = Process.GetProcessesByName("DriveBench.App");
        bool oldOpen = oldApps.Length > 0; foreach (var app in oldApps) app.Dispose();
        if (oldOpen) { Status.Text = "Close the old DriveBench PC test application, then click Start receiver again."; return; }
        StartButton.IsEnabled = Adapters.IsEnabled = TransportPicker.IsEnabled = RefreshAdapters.IsEnabled = false;
        Status.Text = UsbSelected ? "Starting USB Receiver…" : "Starting Wi-Fi Receiver…";
        try
        {
            _address = adapter.Address;
            string executable = Path.Combine(AppContext.BaseDirectory, "DriveBench.Host.exe");
            if (!File.Exists(executable)) throw new IOException("Extract the complete Receiver ZIP into its own folder first.");
            var trust = TrustedDeviceStore.OpenUserStore();
            try { _receiver = new RemoteReceiver(_output, trust, _admissionTrace); }
            catch { trust.Dispose(); throw; }
            _receiver.Start(_address, usb: adapter.Usb);
            if (adapter.Usb == null)
            {
                _wifiLatency = new WifiLatencyController(_address);
                _discovery = new ReceiverDiscovery(_address, _receiver.ControlPort, _receiver.Fingerprint, Environment.MachineName);
            }
            _recovery.TryBeginManual(); // Serialize the initial start with later recovery polls.
            _timer.Start();
            NewQrButton.IsEnabled = true;
            _startingOutput = true;
            try { await ReplaceController(trigger: "startup"); }
            catch (OperationCanceledException) when (_closing) { }
            catch (Exception) { /* Keep pairing available; the bounded recovery policy retries output startup. */ }
            finally
            {
                _startingOutput = false;
                _recovery.Complete();
                if (!_closing) { RestartButton.IsEnabled = true; Refresh(); }
            }
        }
        catch (Exception ex)
        {
            _timer.Stop();
            var errors = new List<string>();
            _startupCleanup = StopNetworkAsync(errors);
            await _startupCleanup;
            if (_closing) return;
            bool retry = _receiver == null && _wifiLatency == null && _discovery == null;
            StartButton.IsEnabled = Adapters.IsEnabled = TransportPicker.IsEnabled = RefreshAdapters.IsEnabled = retry;
            Status.Text = "Could not start Receiver. " + ex.Message +
                (retry ? " Check the network and ports, then retry." : " Close Receiver to finish cleanup.") +
                (errors.Count == 0 ? "" : " " + string.Join(" ", errors));
        }
    }
    private async Task ReplaceController(bool automatic = false, string trigger = "manual")
    {
        await _controllerGate.WaitAsync(_lifetime.Token);
        HostConnection? starting = null;
        try
        {
            if (_receiver != null)
            {
                if (!_receiver.TryPrepareOutputRecovery(() => _output.Replace(null),allowArmed:!automatic)) return;
            }
            else _output.Replace(null);
            _receiver?.RecordOutputLifecycle($"Output replacement trigger={trigger} automatic-attempts={_recovery.Attempts} previous={_host?.Identity ?? "none"}");
            if (_host is { } previous)
            {
                await previous.DisposeAsync();
                _host = null;
                _receiver?.RecordOutputLifecycle($"Previous output retired {previous.Identity}");
            }
            _lifetime.Token.ThrowIfCancellationRequested();
            var host = starting = new HostConnection(); _host = host;
            host.Interrupted += reason => _receiver?.OutputHostInterrupted(host, reason, host.WatchdogTiming ?? host.Identity);
            host.SourceLeaseExpired += deadline => _receiver?.OutputSourceExpired(deadline, host);
            await host.StartAsync(Path.Combine(AppContext.BaseDirectory,"DriveBench.Host.exe"),true,_lifetime.Token);
            _lifetime.Token.ThrowIfCancellationRequested();
            if (_receiver != null) _receiver.InstallOutput(host);
            else _output.Replace(host);
            long until = MonoClock.Us + 2_000_000;
            // A valid Arm can win after neutral acknowledgement but before this UI continuation.
            while (!host.CanArm && _receiver?.View.Armed != true)
            {
                _lifetime.Token.ThrowIfCancellationRequested();
                if (!host.Ready || MonoClock.Us >= until) throw new IOException(host.Availability.Reason);
                await Task.Delay(20,_lifetime.Token);
            }
            _receiver?.RecordOutputLifecycle($"Output ready {host.Identity} host-epoch={host.Status.Epoch}");
        }
        catch (Exception ex)
        {
            string reason = "PC controller could not restart. " + ex.Message + " · Click Restart controller on PC";
            if (_receiver is { } receiver)
                receiver.TryPrepareOutputRecovery(() => _output.Replace(null, reason), allowArmed: true);
            else _output.Replace(null, reason);
            _receiver?.RecordOutputLifecycle($"Output replacement failed trigger={trigger} type={ex.GetType().Name} {starting?.WatchdogTiming ?? _host?.Identity}");
            if (starting != null)
            {
                try { await starting.DisposeAsync(); _host = null; }
                catch (Exception cleanup) when (cleanup is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    // Retain the process handle so the next replacement still waits for exit.
                    _receiver?.RecordOutputLifecycle($"Output retirement failed type={cleanup.GetType().Name} {starting.Identity}");
                }
            }
            throw;
        }
        finally { _controllerGate.Release(); }
    }
    private async void OnRestartController(object sender, RoutedEventArgs e)
    {
        if (_closing || !_recovery.TryBeginManual()) return;
        RestartButton.IsEnabled = false;
        try { await ReplaceController(); }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception ex) { Status.Text = "Controller restart failed: " + ex.Message; }
        finally { _recovery.Complete(); if (!_closing) { RestartButton.IsEnabled = true; Refresh(); } }
    }
    private async Task RecoverAutomatically()
    {
        RestartButton.IsEnabled = false;
        try { await ReplaceController(automatic: true, trigger: "automatic"); }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception) { /* Availability retains the failure for both screens; retries are bounded. */ }
        finally
        {
            _recovery.Complete();
            if (!_closing) { RestartButton.IsEnabled = true; Refresh(); }
        }
    }
    private void MakeQr()
    {
        if (_closing || _receiver == null || _address == null) return;
        if (_receiver.OpenPairing(_address) is not { } invitation) return;
        (_pairText, _qrUntil) = invitation;
        using var data = QRCodeGenerator.GenerateQrCode(_pairText, QRCodeGenerator.ECCLevel.Q);
        using var qr = new PngByteQRCode(data);
        using var stream = new MemoryStream(qr.GetGraphic(6));
        var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze();
        PairQr.Source = bitmap;
    }
    private void OnNewQr(object sender, RoutedEventArgs e) => MakeQr();
    private bool? _trustedWasConnected;
    private void OnTrustedDevices(object sender, RoutedEventArgs e)
    {
        TrustedPanel.Visibility = Visibility.Visible;
        TrustStatus.Text = _receiver == null ? "Start receiver to manage saved phones." : "";
        PopulateTrusted();
    }
    private void OnCloseTrusted(object sender, RoutedEventArgs e) => TrustedPanel.Visibility = Visibility.Collapsed;
    private void PopulateTrusted()
    {
        _trustedWasConnected = _receiver?.View.Connected;
        ForgetTrustedButton.IsEnabled = !_closing && _receiver != null && !_receiver.View.Connected;
        TrustedRows.Children.Clear();
        var phones = _receiver?.TrustedPhones ?? [];
        if (phones.Length == 0) TrustedRows.Children.Add(new System.Windows.Controls.TextBlock { Text = "No trusted phones yet. Use New pairing QR to add one.", Margin = new Thickness(0, 8, 0, 8) });
        foreach (var phone in phones)
        {
            var row = new System.Windows.Controls.StackPanel { Margin = new Thickness(0, 0, 0, 16) };
            row.Children.Add(new System.Windows.Controls.TextBlock { Text = phone.Name, FontSize = 16, FontWeight = FontWeights.SemiBold });
            row.Children.Add(new System.Windows.Controls.TextBlock { Text = "Phone ID · " + phone.Id[..8], Opacity = .7, Margin = new Thickness(0, 4, 0, 8) });
            var revoke = new System.Windows.Controls.Button { Content = "Revoke trust", HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = _receiver != null && !_receiver.View.Connected };
            revoke.Click += (_, _) =>
            {
                try { TrustStatus.Text = _receiver?.RevokeTrustedPhone(phone.Id) == true ? "Trust revoked. This phone needs a new QR invitation." : "Disconnect the active phone before revoking trust."; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
                { TrustStatus.Text = "Could not save revocation. Existing trust was retained."; }
                PopulateTrusted();
            };
            row.Children.Add(revoke); TrustedRows.Children.Add(row);
        }
    }
    private void OnForgetTrusted(object sender, RoutedEventArgs e)
    {
        try { TrustStatus.Text = _receiver?.ForgetTrustedPhones() == true ? "All phone credentials revoked." : "Disconnect the active phone first."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        { TrustStatus.Text = "Could not save revocation. Existing trust was retained."; }
        PopulateTrusted();
    }
    private async void OnRenewIdentity(object sender, RoutedEventArgs e)
    {
        if (_closing || _receiver is not { } receiver || _address is not { } address ||
            receiver.View.Connected || !_identityDiscoveryCleanup.IsCompleted) return;
        if (MessageBox.Show(this, "Renew this Receiver's pairing identity? Every trusted phone will need to scan a new QR.",
            "Renew pairing identity", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        try
        {
            if (!receiver.RenewIdentity())
            {
                TrustStatus.Text = "Disconnect the active phone before renewing the pairing identity.";
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or System.ComponentModel.Win32Exception)
        {
            TrustStatus.Text = "Renewal failed. The existing identity and trusted phones were retained. " + ex.Message;
            return;
        }
        var retiredDiscovery = _discovery;
        _discovery = null;
        MakeQr();
        TrustStatus.Text = "Pairing identity renewed. Close this panel to scan the new QR.";
        PopulateTrusted();
        if (retiredDiscovery != null) _identityDiscoveryCleanup = retiredDiscovery.StopAsync();
        Refresh();
        try { await _identityDiscoveryCleanup; }
        catch (Exception ex) { DiagnosticStatus.Text = "Could not stop the old discovery announcement. " + ex.Message; }
        if (_closing || !ReferenceEquals(_receiver, receiver)) return;
        if (!UsbSelected) _discovery = new ReceiverDiscovery(address, receiver.ControlPort, receiver.Fingerprint, Environment.MachineName);
        Refresh();
    }
    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (_pairText != null && _receiver is { IdentityHealth: not ReceiverIdentityHealth.Expired } receiver &&
            receiver.View.PairingExpiresUs == _qrUntil && MonoClock.Us < _qrUntil)
            Clipboard.SetText(_pairText);
    }
    private void OnDisconnect(object sender, RoutedEventArgs e) => _receiver?.DisconnectPhone();
    private void OnKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) { OnDisconnect(sender, e); e.Handled = true; } }
    private void Refresh()
    {
        if (_receiver == null) return;
        if (!_reportedAdmissionIncident && _admissionTrace?.HasIncident == true)
        {
            _reportedAdmissionIncident = true;
            DiagnosticStatus.Text = "Admission delay captured. Export diagnostics after driving.";
        }
        if(!LatencyTrace.MinimalBuild && _timingWrite.IsCompleted && _savedReceiveFault != _receiver.ReceiveFaultNumber)
        {
            _savedReceiveFault = _receiver.ReceiveFaultNumber;
            _timingWrite = SaveReceiveTiming(_receiver.ReceiveTimingReport+"\n"+(_wifiLatency?.Report ?? ""));
        }
        var view = _receiver.View; var output = _output.Status;
        var identityHealth = _receiver.IdentityHealth;
        IdentityStatus.Text = $"Pairing identity expires {_receiver.IdentityExpires.LocalDateTime:d}.";
        RenewIdentityButton.IsEnabled = !_closing && !view.Connected && _identityDiscoveryCleanup.IsCompleted;
        _wifiLatency?.SetConnected(view.Connected);
        var availability = _output.Availability;
        if (view.Connected && !availability.Ready && _recovery.Exhausted && !_recovery.InFlight)
            _receiver.DisconnectPhone("PC controller recovery exhausted · Restart controller on PC");
        Status.Text = _receiver.UsbLost ? "USB disconnected. Enable tethering again, then reopen Receiver." : identityHealth switch
        {
            ReceiverIdentityHealth.Expired when !view.Connected => "Pairing identity expired. Open Trusted devices to renew it.",
            ReceiverIdentityHealth.ExpiringSoon when !view.Connected => "Pairing identity expires soon. Renew it in Trusted devices.",
            _ => view.Message
        };
        var readback = availability.Ready ? _host?.Readback ?? OutputReadback.Unavailable : OutputReadback.Unavailable;
        string observation = readback switch
        {
            OutputReadback.Matches => "Controller output verified",
            OutputReadback.Verifying => "Verifying controller output",
            OutputReadback.VerificationUnavailable => "Controller verification unavailable",
            OutputReadback.PersistentMismatch => "Controller output problem · XInput differs from the submitted report",
            OutputReadback.DryRun => "Dry run · no virtual controller",
            _ => "Controller output unavailable"
        };
        Output.Text = availability.Ready
            ? $"{observation}\nSubmitted · Steering {output.Report.Steering / 327.67:+0;-0;0}% · Brake {output.Report.Brake * 100 / 255}% · Throttle {output.Report.Throttle * 100 / 255}% · Start {(output.Report.Start ? "pressed" : "released")}"
            : observation;
        Details.Text = (UsbSelected ? "USB tethering" : "Wi-Fi / LAN") +
            (view.Connected ? (view.Recovering ? " · Recovering · controls released" :
                view.Armed ? " · Driving" : " · Preparing controls") : "");
        RecoveryStatus.Text = _startingOutput ? "Starting controller" :
            _recovery.InFlight ? "Restoring controller · controls released" :
            !availability.CanArm && !view.Armed && _recovery.Exhausted ? "Automatic recovery stopped after two attempts · use Restart controller to retry" :
            _recovery.Attempts > 0 && availability.Ready && readback == OutputReadback.Matches ? "PC controller ready" : "";
        if (!_closing && _recovery.TryBegin(MonoClock.Us,view.Armed || view.Recovering,availability)) _ = RecoverAutomatically();
        NewQrButton.IsEnabled = !_closing && !_receiver.UsbLost && !view.Connected && identityHealth != ReceiverIdentityHealth.Expired;
        ForgetTrustedButton.IsEnabled = !_closing && !view.Connected;
        if (TrustedPanel.Visibility == Visibility.Visible && _trustedWasConnected != view.Connected) PopulateTrusted();
        if (TrustedPanel.Visibility == Visibility.Visible)
            foreach (var row in TrustedRows.Children.OfType<System.Windows.Controls.StackPanel>())
                foreach (var button in row.Children.OfType<System.Windows.Controls.Button>()) button.IsEnabled = !_closing && !view.Connected;
        DiscoveryStatus.Text = UsbSelected ? "Use the USB QR to pair or update a saved address." : _discovery?.Status ?? "Discovery not started";
        if (view.Connected || _pairText == null || view.PairingExpiresUs != _qrUntil || MonoClock.Us >= _qrUntil ||
            identityHealth == ReceiverIdentityHealth.Expired)
        {
            PairQr.Source = null; _pairText = null; CopyButton.IsEnabled = false;
            QrCaption.Text = view.Connected ? (view.Recovering ? "Recovering automatically from fresh phone controls." : _output.CanArm || view.Armed ? "Phone paired. Controls activate automatically when ready." : _output.Availability.Reason) : "Click New pairing QR to invite a phone.";
        }
        else { CopyButton.IsEnabled = true; QrCaption.Text = $"Scan within {Math.Max(0, (_qrUntil - MonoClock.Us) / 1_000_000)} seconds."; }
    }
    private Task SaveReceiveTiming(string report) => Task.Run(() =>
    {
        try { File.WriteAllText(_timingPath, report); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine("Receive timing report unavailable: " + ex.Message); }
    });
    private static async Task CleanupAsync(Func<Task> cleanup, string name, List<string> errors)
    {
        try { await cleanup(); }
        catch (Exception ex) { errors.Add($"{name}: {ex.Message}"); }
    }

    private async Task StopNetworkAsync(List<string> errors, bool closingWindow = false)
    {
        if (_receiver is { } receiver)
            await CleanupAsync(async () => { await (closingWindow ? receiver.CloseFromPcAsync() : receiver.DisposeAsync()); _receiver = null; }, "Receiver", errors);
        if (_wifiLatency is { } wifi)
            await CleanupAsync(async () => { await wifi.DisposeAsync(); _wifiLatency = null; }, "Wi-Fi request", errors);
        if (_discovery is { } discovery)
            await CleanupAsync(async () => { await discovery.StopAsync(); _discovery = null; }, "Discovery", errors);
    }

    private async void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_closed) return; e.Cancel = true; if (_closing) return;
        _closing = true; _recovery.Stop(); _timer.Stop(); _lifetime.Cancel();
        StartButton.IsEnabled = RestartButton.IsEnabled = NewQrButton.IsEnabled = false;
        var errors = new List<string>();
        // Cleanup can complete synchronously. Return from WPF's first Closing event
        // before the second Close, while keeping subsequent close requests guarded.
        await Task.Yield();
        await _startupCleanup;
        var receiver = _receiver;
        var wifi = _wifiLatency;
        // Start disarming and closing sockets before waiting for any Host replacement in flight.
        var networkCleanup = StopNetworkAsync(errors, closingWindow: true);
        await _controllerGate.WaitAsync();
        try
        {
            _output.Replace(null);
            if (_host is { } host)
                await CleanupAsync(async () => { await host.DisposeAsync(); _host = null; }, "Output Host", errors);
        }
        finally { _controllerGate.Release(); }
        await networkCleanup;
        await CleanupAsync(() => _identityDiscoveryCleanup, "Previous discovery announcement", errors);
        await CleanupAsync(async () =>
        {
            await _timingWrite;
            if (receiver == null) return;
            if (LatencyTrace.MinimalBuild)
                await Task.Run(receiver.SaveCompactTiming);
            else await SaveReceiveTiming(receiver.ReceiveTimingReport + "\n" + (wifi?.Report ?? ""));
        }, "Timing report", errors);
        await CleanupAsync(() => _diagnosticsExport, "Diagnostic export", errors);
        if (_flightJournal is { } journal)
            await CleanupAsync(async () => await journal.DisposeAsync(), "Diagnostic journal", errors);
        _flightJournal = null;
        if (_powerNotification != IntPtr.Zero) UnregisterPowerSettingNotification(_powerNotification);
        _powerNotification = IntPtr.Zero;
        _powerSource?.RemoveHook(PowerMessage);
        _powerSource = null;
        if (_host != null || _receiver != null || _wifiLatency != null)
        {
            Status.Text = "Shutdown is incomplete. Close this window again to retry. " + string.Join(" ", errors);
            _closing = false;
            return;
        }
        if (errors.Count != 0) Debug.WriteLine(string.Join("\n", errors));
        _controllerGate.Dispose();
        _lifetime.Dispose();
        _closed = true; Close();
    }
}
