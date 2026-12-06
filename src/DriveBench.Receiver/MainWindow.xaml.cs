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
    private bool UsbSelected => UsbChoice.IsChecked == true;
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
    private readonly string? _testHostExecutable;
    private readonly bool _tracksConnection;
    private string HostExecutable => _testHostExecutable ?? Path.Combine(AppContext.BaseDirectory, "DriveBench.Host.exe");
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
        ApplyCaptionAppearance();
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

    public MainWindow() : this(new(null, null, null)) { }

    internal MainWindow(ReceiverRecording recording, bool loadConnection = true, string? testHostExecutable = null)
    {
        _recording = recording;
        _testHostExecutable = testHostExecutable;
        _tracksConnection = loadConnection;
        _preferences = ReceiverPreferences.Load();
        _darkCaption = ReceiverAppearance.Apply(System.Windows.Application.Current.Resources, _preferences.Theme);
        InitializeComponent();
        _preferredSize = new Size(Width, Height);
        ReceiverCaption.Attach(this, FitWorkArea);
        ThemePicker.SelectedIndex = (int)_preferences.Theme;
        SystemParameters.StaticPropertyChanged += OnSystemAppearanceChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        Closed += (_, _) =>
        {
            SystemParameters.StaticPropertyChanged -= OnSystemAppearanceChanged;
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        };
        if (loadConnection)
        {
            Loaded += OnLoaded;
            NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
            Closed += (_, _) => NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        }
        InitDiagnostics();
        if (FlightRecording.Enabled && Environment.GetEnvironmentVariable(AdmissionTrace.EnvironmentVariable) == "1")
        {
            _admissionTrace = new AdmissionTrace();
            DiagnosticStatus.Text = "Admission recording is on. Export diagnostics after a delay.";
        }
        _flightJournal = FlightRecording.Enabled ? new FlightJournal(FlightRecorder.Receiver,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriveBench", "flight"),
            () => Volatile.Read(ref _host)?.FlightSnapshot()) : null;
        if (_preferences.Connection?.Usb == true) UsbChoice.IsChecked = true;
        else LocalChoice.IsChecked = true;
        SetText(TransportLabel, "WI-FI / LOCAL NETWORK");
        _timer.Tick += (_, _) => TickReceiver();
        if (recording.StartupNotice != null) ShowPage(RecordingPanel);
    }

    private async Task ReplaceController(bool automatic = false, string trigger = "manual")
    {
        await _controllerGate.WaitAsync(_lifetime.Token);
        HostConnection? starting = null;
        try
        {
            if (_stopping) return;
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
            await host.StartAsync(HostExecutable, _testHostExecutable == null, _lifetime.Token);
            if (_recording.ActiveDirectory != null) _recordingHostCount++;
            _lifetime.Token.ThrowIfCancellationRequested();
            if (_stopping) return;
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
        if (_closing || _connectionBusy || _receiver == null || !_recovery.TryBeginManual()) return;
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
        SetText(PairCopyStatus, "");
        SetText(PairTitle, "Pair a phone");
        SetText(PairMethod, _boundAdapter?.Usb != null ? "Direct USB" : "Local network");
        SetVisible(QrFrame, true);
        SetVisible(QrCard, true);
        SetVisible(PairInstructions, true);
        SetVisible(PairNotice, false);
        SetVisible(CopyButton, true);
        SetVisible(RegenerateButton, false);
        UpdatePairingLayout();
        ShowPage(PairPanel);
        (PairInstructionsSection.Content == null ? CopyButton : CancelPairingButton).Focus();
        Refresh();
    }
    private void OnNewQr(object sender, RoutedEventArgs e) => MakeQr();
    private bool? _trustedWasConnected;
    private void OnTrustedDevices(object sender, RoutedEventArgs e)
    {
        ShowPage(TrustedPanel);
        TrustStatus.Text = _receiver == null ? "Start receiver to manage saved phones." : "";
        PopulateTrusted();
    }
    private TrustedDeviceStore.Phone[] _savedPhones = [];
    private int _phoneIndex;

    private void PopulateTrusted()
    {
        _trustedWasConnected = _receiver?.View.Connected;
        _savedPhones = _receiver?.TrustedPhones ?? [];
        var canEdit = !_closing && _receiver != null && !_receiver.View.Connected;
        ForgetTrustedButton.IsEnabled = canEdit && _savedPhones.Length > 0;
        RenewIdentityButton.IsEnabled = canEdit && _identityDiscoveryCleanup.IsCompleted;
        DisplayPhone();
    }

    private void DisplayPhone()
    {
        _phoneIndex = Math.Clamp(_phoneIndex, 0, Math.Max(0, _savedPhones.Length - 1));
        var phone = _savedPhones.ElementAtOrDefault(_phoneIndex);
        SetText(TrustedName, phone?.Name ?? "No saved phones");
        SetText(TrustedCount, phone != null ? $"Phone {_phoneIndex + 1} of {_savedPhones.Length}" : "");
        SetVisible(ForgetPhoneButton, phone != null);
        ForgetPhoneButton.IsEnabled = !_closing && _receiver?.View.Connected == false;
        SetVisible(PreviousPhone, _savedPhones.Length > 1);
        SetVisible(NextPhone, _savedPhones.Length > 1);
        PreviousPhone.IsEnabled = _phoneIndex > 0;
        NextPhone.IsEnabled = _phoneIndex + 1 < _savedPhones.Length;
    }

    private void OnPreviousPhone(object sender, RoutedEventArgs e) { _phoneIndex--; DisplayPhone(); }
    private void OnNextPhone(object sender, RoutedEventArgs e) { _phoneIndex++; DisplayPhone(); }
    private void OnForgetPhone(object sender, RoutedEventArgs e)
    {
        if (_savedPhones.ElementAtOrDefault(_phoneIndex) is not { } phone ||
            !Confirm("Forget this phone?", "This phone will need a new pairing code before it can reconnect.", "Forget phone", destructive: true)) return;
        try { TrustStatus.Text = _receiver?.RevokeTrustedPhone(phone.Id) == true ? "Trust revoked. This phone needs a new QR invitation." : "Disconnect the active phone before revoking trust."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        { TrustStatus.Text = "Could not save revocation. Existing trust was retained."; }
        PopulateTrusted();
    }
    private void OnForgetTrusted(object sender, RoutedEventArgs e)
    {
        if (!Confirm("Forget all saved phones?", "Each saved phone will need to pair with a new code before it can reconnect.", "Forget all phones", destructive: true)) return;
        try { TrustStatus.Text = _receiver?.ForgetTrustedPhones() == true ? "All phone credentials revoked." : "Disconnect the active phone first."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        { TrustStatus.Text = "Could not save revocation. Existing trust was retained."; }
        PopulateTrusted();
    }
    private async void OnRenewIdentity(object sender, RoutedEventArgs e)
    {
        if (_closing || _receiver is not { } receiver || _address is not { } address ||
            receiver.View.Connected || !_identityDiscoveryCleanup.IsCompleted) return;
        if (!Confirm("Renew pairing identity?", "Renew this PC’s pairing identity? Every saved phone will need to scan a new code.", "Renew identity")) return;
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
        TrustStatus.Text = "Pairing identity renewed. Pair each phone with a new code.";
        PopulateTrusted();
        if (retiredDiscovery != null) _identityDiscoveryCleanup = retiredDiscovery.StopAsync();
        Refresh();
        try { await _identityDiscoveryCleanup; }
        catch (Exception ex) { DiagnosticStatus.Text = "Could not stop the old discovery announcement. " + ex.Message; }
        if (_closing || !ReferenceEquals(_receiver, receiver)) return;
        if (_boundAdapter?.Usb == null) _discovery = new ReceiverDiscovery(address, receiver.ControlPort, receiver.Fingerprint, Environment.MachineName);
        Refresh();
    }
    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (_pairText != null && _receiver is { IdentityHealth: not ReceiverIdentityHealth.Expired } receiver &&
            receiver.View.PairingExpiresUs == _qrUntil && MonoClock.Us < _qrUntil)
        {
            try { Clipboard.SetText(_pairText); SetText(PairCopyStatus, "Pairing text copied."); }
            catch (ExternalException) { SetText(PairCopyStatus, "Couldn’t copy the pairing text. Try again or scan the QR code."); }
        }
    }
    private void OnDisconnect(object sender, RoutedEventArgs e)
    {
        if (_receiver is { } receiver && receiver.View.Connected && Confirm("Disconnect phone?",
            "Disconnect the phone and release controls? Saved pairing will remain available.", "Disconnect"))
            receiver.DisconnectPhone();
    }

    private void TickReceiver()
    {
        var view = RunReceiverOperations();
        if (WindowState != WindowState.Minimized) Refresh(view);
    }

    private ReceiverView? RunReceiverOperations()
    {
        if (_receiver == null || _closing || _stopping) return null;
        if (!_reportedAdmissionIncident && _admissionTrace?.HasIncident == true)
        {
            _reportedAdmissionIncident = true;
            SetText(DiagnosticStatus, "Admission delay captured. Export diagnostics after driving.");
        }
        if (!LatencyTrace.MinimalBuild && _timingWrite.IsCompleted && _savedReceiveFault != _receiver.ReceiveFaultNumber)
        {
            _savedReceiveFault = _receiver.ReceiveFaultNumber;
            _timingWrite = SaveReceiveTiming(_receiver.ReceiveTimingReport + "\n" + (_wifiLatency?.Report ?? ""));
        }
        var view = _receiver.View;
        var availability = _output.Availability;
        _wifiLatency?.SetConnected(view.Connected);
        if (view.Connected && !availability.Ready && _recovery.Exhausted && !_recovery.InFlight)
        {
            _receiver.DisconnectPhone("PC controller recovery exhausted · Restart controller on PC");
            return null;
        }
        if (_recovery.TryBegin(MonoClock.Us, view.Armed || view.Recovering, availability))
        {
            _ = RecoverAutomatically();
            return null;
        }
        return view;
    }

    private void Refresh(ReceiverView? sampledView = null)
    {
        if (_receiver == null || _closing || _connectionNeedsCleanup || WindowState == WindowState.Minimized) return;
        var view = sampledView ?? _receiver.View;
        var availability = _output.Availability;
        var identityHealth = _receiver.IdentityHealth;
        var readback = availability.Ready ? _host?.Readback ?? OutputReadback.Unavailable : OutputReadback.Unavailable;
        var presentation = ReceiverPresentation.From(view, availability, readback, _startingOutput,
            !_startingOutput && _recovery.InFlight, _receiver.UsbLost, identityHealth);
        ApplyPresentation(presentation, view, readback);
        SetVisible(FixConnectionButton, _receiver.UsbLost || _bindingChanged);
        SetText(ConnectionNotice, _bindingChanged && !_receiver.UsbLost
            ? "The selected adapter or address changed. Check the connection if the phone cannot reconnect." : "");
        SetVisible(ConnectionNotice, ConnectionNotice.Text.Length != 0);
        SetText(RecoveryStatus, !availability.Ready && _recovery.Exhausted && !_recovery.InFlight
            ? "Automatic recovery has ended. You can retry the controller in Help & diagnostics." : "");
        SetVisible(RecoveryStatus, RecoveryStatus.Text.Length != 0);
        if (TrustedPanel.IsVisible)
        {
            if (_trustedWasConnected != view.Connected) PopulateTrusted();
            SetText(IdentityStatus, $"Pairing identity expires {_receiver.IdentityExpires.LocalDateTime:d}.");
            RenewIdentityButton.IsEnabled = !view.Connected && _identityDiscoveryCleanup.IsCompleted;
        }
        if (SettingsPanel.IsVisible)
        {
            StopButton.IsEnabled = !_connectionBusy;
            StopButton.Content = "Stop Receiver";
            SetText(ConnectionSettingsStatus, _boundAdapter?.Usb != null ? "Receiver listening on direct USB." : "Receiver listening on the local network.");
            SetText(DiscoveryStatus, _discovery?.Status ?? "");
        }
        NewQrButton.IsEnabled = !_receiver.UsbLost && !view.Connected && identityHealth != ReceiverIdentityHealth.Expired;
        SetVisible(NewQrButton, !view.Connected && !_receiver.UsbLost);
        if (_pairText != null)
        {
            long remaining = _qrUntil - MonoClock.Us;
            if (view.Connected || view.PairingExpiresUs != _qrUntil || remaining <= 0 ||
                identityHealth == ReceiverIdentityHealth.Expired)
            {
                if (remaining <= 0) _receiver.CancelPairing(_qrUntil);
                ClearPairingVisual();
                if (view.Connected && PairPanel.IsVisible) ShowPage(ConnectionPanel);
                else if (PairPanel.IsVisible)
                {
                    SetText(PairTitle, "Pairing code expired");
                    SetText(PairNotice, "This code is no longer valid. Generate a new one to continue.");
                    SetVisible(PairInstructions, false);
                    SetVisible(QrCard, false);
                    SetVisible(PairNotice, true);
                    SetVisible(RegenerateButton, NewQrButton.IsEnabled);
                }
            }
            else
            {
                long seconds = (remaining + 999_999) / 1_000_000;
                SetText(QrCaption, $"{seconds / 60}:{seconds % 60:00} left");
                SetText(PairTitle, view.PairingAttemptFailed ? "Pairing couldn’t finish" : "Pair a phone");
            }
        }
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
        SetText(Status, "Closing Receiver");
        ApplyStatusTone(StatusTone.Neutral);
        SetText(StatusHint, "Releasing controls and closing the connection.");
        SetText(Output, "Releasing controller");
        SetText(HelpControllerStatus, "Releasing controller");
        SetVisible(DisconnectButton, false);
        var errors = new List<string>();
        // Cleanup can complete synchronously. Return from WPF's first Closing event
        // before the second Close, while keeping subsequent close requests guarded.
        await Task.Yield();
        await _connectionWork;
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
        if (_host != null || _receiver != null || _wifiLatency != null || _discovery != null)
        {
            Status.Text = "Shutdown is incomplete. Close this window again to retry. " + string.Join(" ", errors);
            _closing = false;
            return;
        }
        if (_recordingRestart && !await RestartAfterCleanup(errors.Count != 0))
        {
            SetText(Status, "Receiver stopped");
            SetText(StatusHint, "Close this window and reopen DriveBench.exe.");
            SetText(Output, "Controller released");
            SetText(HelpControllerStatus, "Controller released");
            SetText(Details, "Phone disconnected");
            _closing = false;
            return;
        }
        if (errors.Count != 0) Debug.WriteLine(string.Join("\n", errors));
        _controllerGate.Dispose();
        _lifetime.Dispose();
        _closed = true; Close();
    }
}
