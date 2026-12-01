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
    private sealed record Adapter(IPAddress Address, string Name) { public override string ToString() => $"{Name} — {Address}"; }
    private Task _timingWrite = Task.CompletedTask;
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
    private readonly FlightJournal? _flightJournal;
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
            _diagnosticsExport = Task.Run(() => journal.Export(picker.FileName,
                _admissionTrace is { } trace ? trace.WriteZipEntries : null));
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
        Title += " — " + FlightRecording.CandidateLabel;
        if (FlightRecording.Enabled && Environment.GetEnvironmentVariable(AdmissionTrace.EnvironmentVariable) == "1")
        {
            _admissionTrace = new AdmissionTrace();
            Title += " — Admission diagnostics";
            DiagnosticStatus.Text = "Admission recording is on. Export diagnostics after a delay.";
        }
        DiagnosticsButton.IsEnabled = FlightRecording.Enabled;
        _flightJournal = FlightRecording.Enabled ? new FlightJournal(FlightRecorder.Receiver,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriveBench", "flight"),
            () => Volatile.Read(ref _host)?.FlightSnapshot()) : null;
        var adapters = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .OrderByDescending(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && Private(a.Address))
                .Select(a => new Adapter(a.Address, n.Name))).ToArray();
        Adapters.ItemsSource = adapters; if (adapters.Length > 0) Adapters.SelectedIndex = 0;
        else Status.Text = "Connect the PC to a local Wi-Fi network, then reopen this receiver.";
        _timer.Tick += (_, _) => Refresh();
    }
    private static bool Private(IPAddress address)
    { byte[] b = address.GetAddressBytes(); return b.Length == 4 && (b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168); }
    private async void OnStart(object sender, RoutedEventArgs e)
    {
        if (_receiver != null || Adapters.SelectedItem is not Adapter adapter) return;
        var oldApps = Process.GetProcessesByName("DriveBench.App");
        bool oldOpen = oldApps.Length > 0; foreach (var app in oldApps) app.Dispose();
        if (oldOpen) { Status.Text = "Close the old DriveBench PC test application, then click Start receiver again."; return; }
        StartButton.IsEnabled = Adapters.IsEnabled = false; Status.Text = "Starting Wi-Fi receiver…";
        try
        {
            _address = adapter.Address;
            string executable = Path.Combine(AppContext.BaseDirectory, "DriveBench.Host.exe");
            if (!File.Exists(executable)) throw new IOException("Extract the complete Wi-Fi receiver ZIP into its own folder first.");
            _recovery.TryBeginManual(); // Serialize the initial start with later recovery polls.
            var trust = TrustedDeviceStore.OpenUserStore();
            try { _receiver = new RemoteReceiver(_output, trust, _admissionTrace); }
            catch { trust.Dispose(); throw; }
            _wifiLatency = new WifiLatencyController(_address);
            _receiver.Start(_address); _timer.Start();
            _discovery = new ReceiverDiscovery(_address, _receiver.ControlPort, _receiver.Fingerprint, Environment.MachineName);
            NewQrButton.IsEnabled = true;
            try { await ReplaceController(trigger: "startup"); }
            catch (OperationCanceledException) when (_closing) { }
            catch (Exception) { /* Keep pairing available; the bounded recovery policy retries output startup. */ }
            finally
            {
                _recovery.Complete();
                if (!_closing) { RestartButton.IsEnabled = true; Refresh(); }
            }
        }
        catch (Exception ex) { Status.Text = "Could not start: " + ex.Message + " Close this receiver and retry. Ports: UDP 49173, TCP 49174."; }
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
            _output.Replace(null,"PC controller could not restart: " + ex.Message + " · Click Restart controller on PC");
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
    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (_pairText != null && _receiver?.View.PairingExpiresUs == _qrUntil && MonoClock.Us < _qrUntil)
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
        if(_timingWrite.IsCompleted && _savedReceiveFault != _receiver.ReceiveFaultNumber)
        {
            _savedReceiveFault = _receiver.ReceiveFaultNumber;
            _timingWrite = SaveReceiveTiming(_receiver.ReceiveTimingReport+"\n"+(_wifiLatency?.Report ?? ""));
        }
        var view = _receiver.View; var output = _output.Status;
        _wifiLatency?.SetConnected(view.Connected);
        var availability = _output.Availability;
        if (view.Connected && !availability.Ready && _recovery.Exhausted && !_recovery.InFlight)
            _receiver.DisconnectPhone("PC controller recovery exhausted · Restart controller on PC");
        Status.Text = view.Message;
        Output.Text = $"Steering {output.Report.Steering / 327.67:+0;-0;0}% · Brake {output.Report.Brake * 100 / 255}% · Throttle {output.Report.Throttle * 100 / 255}% · Start {(output.Report.Start ? "pressed" : "released")}";
        Details.Text = view.Connected ? $"{(view.Recovering ? "Recovering · neutral" : view.Armed ? "Driving" : "Released")} · {(view.Sync ? "Clock ready" : "Synchronizing")}\nReceived {view.ReceivedSequence} · Applied {view.AppliedSequence}" : $"PC address: {_address}\nUDP {_receiver.InputPort} · TLS {_receiver.ControlPort}";
        RecoveryStatus.Text = _recovery.InFlight ? "Restoring PC controller · controls released" :
            !availability.CanArm && !view.Armed && _recovery.Exhausted ? "Automatic recovery stopped after two attempts · use Restart controller to retry" :
            _recovery.Attempts > 0 ? "PC controller ready" : "";
        if (!_closing && _recovery.TryBegin(MonoClock.Us,view.Armed || view.Recovering,availability)) _ = RecoverAutomatically();
        NewQrButton.IsEnabled = !_closing && !view.Connected;
        ForgetTrustedButton.IsEnabled = !_closing && !view.Connected;
        if (TrustedPanel.Visibility == Visibility.Visible && _trustedWasConnected != view.Connected) PopulateTrusted();
        if (TrustedPanel.Visibility == Visibility.Visible)
            foreach (var row in TrustedRows.Children.OfType<System.Windows.Controls.StackPanel>())
                foreach (var button in row.Children.OfType<System.Windows.Controls.Button>()) button.IsEnabled = !_closing && !view.Connected;
        DiscoveryStatus.Text = _discovery?.Status ?? "Discovery not started";
        if (view.Connected || _pairText == null || view.PairingExpiresUs != _qrUntil || MonoClock.Us >= _qrUntil)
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
    private async void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_closed) return; e.Cancel = true; if (_closing) return;
        _closing = true; _recovery.Stop(); _timer.Stop(); _lifetime.Cancel();
        if (_receiver != null)
        {
            await _receiver.DisposeAsync();
            if(_wifiLatency!=null) await _wifiLatency.DisposeAsync();
            await _timingWrite;
            await SaveReceiveTiming(_receiver.ReceiveTimingReport+"\n"+(_wifiLatency?.Report ?? ""));
        }
        await _controllerGate.WaitAsync();
        try { _output.Replace(null); if (_host != null) await _host.DisposeAsync(); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        { Debug.WriteLine("Output host shutdown could not be confirmed: " + ex.Message); }
        finally { _controllerGate.Release(); }
        if (_discovery != null) await _discovery.StopAsync();
        try { await _diagnosticsExport; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        if (_flightJournal != null) await _flightJournal.DisposeAsync();
        if (_powerNotification != IntPtr.Zero) UnregisterPowerSettingNotification(_powerNotification);
        _powerSource?.RemoveHook(PowerMessage);
        _closed = true; Close();
    }
}
