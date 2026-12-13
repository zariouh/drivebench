using System.IO;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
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
    private readonly ReceiverStartup? _startup;
    private bool UsbSelected => UsbChoice.IsChecked == true;
    private Task _timingWrite = Task.CompletedTask;
    private Task _startupCleanup = Task.CompletedTask;
    private bool _startingOutput;
    private Task _identityDiscoveryCleanup = Task.CompletedTask;
    private long _savedReceiveFault = -1;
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
    private string? _pairText;
    private bool _pairingPage;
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

    internal MainWindow(ReceiverRecording recording, bool loadConnection = true, string? testHostExecutable = null, ReceiverStartup? startup = null)
    {
        _startup = startup;
        startup?.Mark(StartupPoint.WindowConstructorEntered);
        _recording = recording;
        _testHostExecutable = testHostExecutable;
        _tracksConnection = loadConnection;
        _preferences = ReceiverPreferences.Load(out _persistedPreferences, startup: startup);
        _startup?.Mark(StartupPoint.PreferencesLoaded);
        _darkCaption = ReceiverAppearance.Apply(System.Windows.Application.Current.Resources, _preferences.Theme);
        _startup?.Mark(StartupPoint.ThemeApplied);
        _startup?.Mark(StartupPoint.WindowXamlStarted);
        InitializeComponent();
        _startup?.Mark(StartupPoint.ShellConstructed);
        ReceiverCaption.Attach(this);
        ConnectionButton.IsChecked = true;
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
        if (recording.StartupNotice is { } notice)
            SetText(DiagnosticStatus, recording.SavedDirectory is { } location ? $"{notice}\n{location}" : notice);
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
        UpdateSetup();
        _timer.Tick += (_, _) => TickReceiver();
        _previewTimer.Tick += (_, _) => UpdatePreview();
        if (recording.StartupNotice != null) ShowPage(HelpPanel);
        _startup?.Mark(StartupPoint.WindowInitialized);
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        if (_startup?.Mark(StartupPoint.FirstContentRendered) == true)
            Dispatcher.InvokeAsync(() => { if (!_closing) _startup.Mark(StartupPoint.DispatcherInput); }, DispatcherPriority.Input);
    }

    private async Task ReplaceController(bool automatic = false, string trigger = "manual", ReceiverStartup? startup = null)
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
            startup?.Mark(StartupPoint.HostPreparationStarted);
            var host = starting = new HostConnection(); _host = host;
            host.Interrupted += reason => _receiver?.OutputHostInterrupted(host, reason, host.WatchdogTiming ?? host.Identity);
            host.SourceLeaseExpired += deadline => _receiver?.OutputSourceExpired(deadline, host);
            await host.StartAsync(HostExecutable, _testHostExecutable == null, _lifetime.Token,
                startupObserver: startup == null ? null : stage => startup.Mark(stage switch
                {
                    HostStartupPoint.ProcessCreated => StartupPoint.HostCreated,
                    HostStartupPoint.IpcConnected => StartupPoint.IpcConnected,
                    _ => StartupPoint.ControllerReported
                }));
            if (_recording.ActiveDirectory != null) _recordingHostCount++;
            _lifetime.Token.ThrowIfCancellationRequested();
            if (_stopping) return;
            if (_receiver != null) _receiver.InstallOutput(host);
            else _output.Replace(host);
            startup?.Mark(StartupPoint.HostNeutralWaitStarted);
            await host.WaitForStartupNeutralAsync(() => _receiver?.View.Armed == true, _lifetime.Token);
            startup?.Mark(StartupPoint.ControllerNeutralReady);
            _receiver?.RecordOutputLifecycle($"Output ready {host.Identity} host-epoch={host.Status.Epoch}");
        }
        catch (Exception ex)
        {
            startup?.Failure("controller", ex);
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
        if (RestartButton != null) RestartButton.IsEnabled = false;
        try { await ReplaceController(); }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception ex) { Status.Text = "Controller restart failed: " + ex.Message; }
        finally { _recovery.Complete(); if (!_closing) { if (RestartButton != null) RestartButton.IsEnabled = true; Refresh(); } }
    }
    private async Task RecoverAutomatically()
    {
        if (RestartButton != null) RestartButton.IsEnabled = false;
        try { await ReplaceController(automatic: true, trigger: "automatic"); }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception) { /* Availability retains the failure for both screens; retries are bounded. */ }
        finally
        {
            _recovery.Complete();
            if (!_closing) { if (RestartButton != null) RestartButton.IsEnabled = true; Refresh(); }
        }
    }
    private void MakeQr()
    {
        if (_closing) return;
        var receiver = _receiver;
        var lan = receiver?.EndpointFor(false) != null ? _lanAdapter : null;
        var usbAdapter = receiver?.EndpointFor(true) != null ? _usbAdapter : null;
        ReceiverAdapter? adapter = lan ?? usbAdapter;
        if (receiver?.View.Connected == false && lan != null && usbAdapter != null)
        {
            var options = new StackPanel();
            options.Children.Add(new TextBlock { Text = "Choose which connection the pairing QR should use.",
                Style = (Style)FindResource("Supporting"), Margin = new Thickness(0, 0, 0, 16) });
            var dialog = new ReceiverConfirmation(this, "Pair over USB or Wi-Fi", options);
            foreach (var choice in new[] { usbAdapter, lan })
            {
                var button = new Button { Content = choice.Usb != null ? "USB tethering" : "Wi-Fi / LAN",
                    Margin = new Thickness(0, 0, 0, 8) };
                button.Click += (_, _) => { adapter = choice; dialog.Choose(); };
                options.Children.Add(button);
            }
            if (!ShowReceiverDialog(dialog) || _closing || !ReferenceEquals(_receiver, receiver)) return;
        }
        if (adapter == null || receiver?.OpenPairing(adapter.Address) is not { } invitation)
        {
            var message = _receiver?.IdentityHealth == ReceiverIdentityHealth.Expired
                ? "Open Saved phones to renew this PC’s pairing identity."
                : _receiver?.View.Connected == true ? "Disconnect the current phone before pairing another."
                : "Check the selected connection, then try a new pairing code.";
            SetText(DiagnosticStatus, message);
            return;
        }
        _pairAfterSelection = false;
        SetText(DiagnosticStatus, "");
        EnsurePage(PairPanel);
        (_pairText, _qrUntil) = invitation;
        _pairingPage = true;
        using var data = QRCodeGenerator.GenerateQrCode(_pairText, QRCodeGenerator.ECCLevel.Q);
        using var qr = new PngByteQRCode(data);
        using var stream = new MemoryStream(qr.GetGraphic(6));
        var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze();
        PairQr.Source = bitmap;
        SetText(PairCopyStatus, "");
        var usb = adapter.Usb != null;
        SetText(PairTitle, "Let’s connect your phone");
        SetText(PairMethod, usb ? "Direct USB" : "Wi-Fi / LAN");
        PairMethodIcon.Content = FindResource(usb ? "CableIcon" : "WifiIcon");
        SetText(PairTransportStep, usb ? "Connect the data cable" : "Join the same network");
        SetText(PairTransportHint, usb ? "Keep USB tethering switched on." : "Use the same network as this PC.");
        SetText(PairComputer, Environment.MachineName);
        SetText(PairAdapter, adapter.Name);
        SetVisible(QrFrame, true);
        SetVisible(QrCard, true);
        SetVisible(PairInstructions, true);
        SetVisible(ExpiredCode, false);
        SetVisible(CopyButton, true);
        SetVisible(RegenerateButton, false);
        ShowPage(PairPanel);
        CopyButton.Focus();
        Refresh();
    }
    private async void OnNewQr(object sender, RoutedEventArgs e)
    {
        if (_connectionBusy || _scanning || _closing) return;
        if (_receiver?.ListeningEndpoint == null && PairPanel.IsVisible)
        {
            var adapter = _selectedAdapter;
            if (adapter != null) await QueueConnection(adapter, pair: true, navigate: false);
            else SetText(DiagnosticStatus, "Return to Connection to select an adapter, then try pairing again.");
        }
        else MakeQr();
    }
    private bool? _trustedWasConnected;
    private void OnTrustedDevices(object sender, RoutedEventArgs e)
    {
        ShowPage(TrustedPanel);
        TrustStatus.Text = _receiver == null ? "Start receiver to manage saved phones." : "";
        PopulateTrusted();
    }
    private sealed record SavedPhone(string Id, string Name, bool CanEdit);
    private int _savedPage;
    private const int SavedPhonesPerPage = 2;
    private void OnPreviousPhones(object sender, RoutedEventArgs e) { _savedPage--; PopulateTrusted(); }
    private void OnNextPhones(object sender, RoutedEventArgs e) { _savedPage++; PopulateTrusted(); }

    private void PopulateTrusted()
    {
        _trustedWasConnected = _receiver?.View.Connected;
        TrustedDeviceStore.Phone[] phones;
        bool readable = true;
        try { phones = _receiver?.TrustedPhones ?? (_tracksConnection ? TrustedDeviceStore.ReadUserPhones() : []); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            phones = [];
            readable = false;
            SetText(TrustStatus, "Saved phones could not be read. Check the current Windows user and try again.");
        }
        var canEdit = !_closing && _receiver != null && _trustedWasConnected == false;
        int lastPage = Math.Max(0, (phones.Length - 1) / SavedPhonesPerPage);
        _savedPage = Math.Clamp(_savedPage, 0, lastPage);
        var names = phones.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        TrustedPhones.ItemsSource = phones.Skip(_savedPage * SavedPhonesPerPage).Take(SavedPhonesPerPage)
            .Select(p => new SavedPhone(p.Id, names[p.Name] == 1 ? p.Name : $"{p.Name} · {p.Id[..6]}", canEdit)).ToArray();
        SetVisible(SavedPhonePages, lastPage > 0);
        PreviousPhones.IsEnabled = _savedPage > 0;
        NextPhones.IsEnabled = _savedPage < lastPage;
        SetText(SavedPageNumber, $"{_savedPage + 1} / {lastPage + 1}");
        SetVisible(EmptyPhones, readable && phones.Length == 0);
        SetVisible(SavedPairButton, !readable || phones.Length > 0);
        SetVisible(TrustWarning, _trustedWasConnected == true);
        SavedPairButton.IsEnabled = EmptyPair.IsEnabled = !_closing && _trustedWasConnected != true;
        ForgetTrustedButton.IsEnabled = canEdit && phones.Length > 0;
        RenewIdentityButton.IsEnabled = canEdit && _identityDiscoveryCleanup.IsCompleted;
    }

    private async void OnPairFromSaved(object sender, RoutedEventArgs e)
    {
        if (_closing || _connectionBusy || _receiver?.View.Connected == true) return;
        ShowPage(ConnectionPanel);
        if (_receiver?.ListeningEndpoint != null) { MakeQr(); return; }
        _pairAfterSelection = true;
        if (_scanning) return; // The in-flight scan owns completion of this request.
        await LoadAdaptersAsync();
    }

    private void OnForgetPhone(object sender, RoutedEventArgs e)
    {
        if (_receiver?.View.Connected != false || sender is not FrameworkElement { DataContext: SavedPhone phone } ||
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
        if (_closing || _receiver is not { } receiver ||
            receiver.View.Connected || !_identityDiscoveryCleanup.IsCompleted) return;
        if (!Confirm("Renew pairing identity?", "This replaces the Receiver’s pairing identity and removes all saved phones. Every phone will need to pair again.",
            "Renew identity", destructive: true)) return;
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
        if (_discovery == null && receiver.EndpointFor(false) is { } local)
            _discovery = new ReceiverDiscovery(local.Address, local.Port, receiver.Fingerprint, Environment.MachineName,
                _lanAdapter?.InterfaceIndex ?? 0);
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
        if (_receiver is { } receiver && receiver.View.Connected && Confirm("Disconnect your phone?",
            "Controls will be released. Your phone stays saved, so you can reconnect without pairing again.", "Disconnect", destructive: true))
            receiver.DisconnectPhone();
    }

    private void TickReceiver()
    {
        var view = RunReceiverOperations();
        if (WindowState != WindowState.Minimized) Refresh(view);
    }

    private (ReceiverView View, OutputAvailability Availability)? RunReceiverOperations()
    {
        if (_receiver == null || _closing || _stopping) return null;
        if (!_reportedAdmissionIncident && (_admissionTrace?.HasIncident == true || _receiver.HasAdditionalAdmissionIncident))
        {
            _reportedAdmissionIncident = true;
            SetText(DiagnosticStatus, "Admission delay captured. Export diagnostics after driving.");
        }
        if (!LatencyTrace.MinimalBuild && _timingWrite.IsCompleted && _savedReceiveFault != _receiver.ReceiveFaultNumber)
        {
            _savedReceiveFault = _receiver.ReceiveFaultNumber;
            _timingWrite = SaveReceiveTiming(_receiver.ReceiveTimingReport + "\n" + (_wifiLatency?.Report ?? ""));
        }
        var view = _receiver.ReadView(out var availability);
        _wifiLatency?.SetConnected(view.Connected && !view.UsesUsb);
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
        return (view, availability);
    }

    private void Refresh((ReceiverView View, OutputAvailability Availability)? sample = null)
    {
        if (_receiver == null || _closing || _connectionNeedsCleanup || WindowState == WindowState.Minimized) return;
        ReceiverView view;
        OutputAvailability availability;
        if (sample is { } current) (view, availability) = current;
        else view = _receiver.ReadView(out availability);
        var identityHealth = _receiver.IdentityHealth;
        var readback = availability.Ready ? _host?.Readback ?? OutputReadback.Unavailable : OutputReadback.Unavailable;
        var presentation = ReceiverPresentation.From(view, availability, readback, _startingOutput,
            !_startingOutput && _recovery.InFlight, _receiver.UsbLost, identityHealth);
        ApplyPresentation(presentation, view, readback);
        SetText(ConnectionNotice, _bindingChanged && !_receiver.UsbLost
            ? "The selected adapter or address changed. Check the connection if the phone cannot reconnect." : "");
        SetVisible(ConnectionNotice, ConnectionNotice.Text.Length != 0);
        SetText(RecoveryStatus, !availability.Ready && _recovery.Exhausted && !_recovery.InFlight
            ? "Automatic recovery has ended. You can retry the controller in Diagnostics." : "");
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
            SetText(ConnectionSettingsStatus, (_lanAdapter != null, _usbAdapter != null) switch
            {
                (true, true) => "Receiver listening on USB and the local network.",
                (true, false) => "Receiver listening on the local network.",
                (false, true) => "Receiver listening on direct USB.",
                _ => "No eligible connection is currently listening."
            });
            SetText(DiscoveryStatus, _discovery?.Status ?? "");
        }
        if (RestartButton != null) RestartButton.IsEnabled = !availability.Ready && !_recovery.InFlight && !_connectionBusy;
        NewQrButton.IsEnabled = _receiver.ListeningEndpoint != null && !view.Connected && identityHealth != ReceiverIdentityHealth.Expired;
        if (_pairingPage && _pairText == null)
            RegenerateButton.IsEnabled = !_connectionBusy && !view.Connected && identityHealth != ReceiverIdentityHealth.Expired;
        if (_pairText != null)
        {
            long remaining = _qrUntil - MonoClock.Us;
            if (view.Connected || _receiver.UsbLost || view.PairingExpiresUs != _qrUntil || remaining <= 0 ||
                identityHealth == ReceiverIdentityHealth.Expired)
            {
                if (remaining <= 0) _receiver.CancelPairing(_qrUntil);
                ClearPairingVisual();
                if (view.Connected && PairPanel.IsVisible) ShowPage(ConnectionPanel);
                else if (!view.Connected)
                    InvalidatePairingPresentation(remaining <= 0, !_connectionBusy && identityHealth != ReceiverIdentityHealth.Expired);
            }
            else
            {
                long seconds = (remaining + 999_999) / 1_000_000;
                SetText(QrCaption, $"Expires in {seconds}s");
                SetText(PairTitle, view.PairingAttemptFailed ? "Pairing couldn’t finish" : "Let’s connect your phone");
            }
        }
    }
    private Task SaveReceiveTiming(string report) => Task.Run(() =>
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "DriveBench-receiver-timing.log");
            File.WriteAllText(path, report);
        }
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
        {
            receiver.ConnectionPathLost -= RefreshLostPath;
            RecordConnection("listener-stop", _boundAdapter, receiver.ListeningEndpoint?.Port);
            await CleanupAsync(async () => { await (closingWindow ? receiver.CloseFromPcAsync() : receiver.DisposeAsync()); _receiver = null; }, "Receiver", errors);
            RecordConnection(_receiver == null ? "listener-stopped" : "listener-retirement-incomplete", _boundAdapter);
        }
        if (_wifiLatency is { } wifi)
            await CleanupAsync(async () => { await wifi.DisposeAsync(); _wifiLatency = null; }, "Wi-Fi request", errors);
        if (_discovery is { } discovery)
            await CleanupAsync(async () => { await discovery.StopAsync(); _discovery = null; }, "Discovery", errors);
        if (_receiver == null) _boundAdapter = _lanAdapter = _usbAdapter = null;
    }

    private async void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_closed) return; e.Cancel = true; if (_closing) return;
        _closing = true; _recovery.Stop(); _timer.Stop(); _previewTimer.Stop(); _lifetime.Cancel();
        StartButton.IsEnabled = NewQrButton.IsEnabled = false;
        if (RestartButton != null) RestartButton.IsEnabled = false;
        SetText(Status, "Closing Receiver");
        ApplyStatusTone(StatusTone.Neutral);
        SetText(StatusHint, "Releasing controls and closing the connection.");
        SetText(Output, "Releasing controller");
        SetControllerSummary("Releasing controller");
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
            SetControllerSummary("Controller released");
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
