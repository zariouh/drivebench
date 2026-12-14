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
    private readonly ReceiverStartup? _startup;
    private bool UsbSelected => UsbChoice.IsChecked == true;
    private Task _monitorStartup = Task.CompletedTask;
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
    private IPAddress? _address;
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
            Closed += (_, _) => NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        }
        if (recording.StartupNotice is { } notice)
            ShowToast(ToastTone.Information, notice);
        if (FlightRecording.Enabled && Environment.GetEnvironmentVariable(AdmissionTrace.EnvironmentVariable) == "1")
        {
            _admissionTrace = new AdmissionTrace();
            ShowToast(ToastTone.Information, "Admission recording is on", "Export diagnostics after a delay.");
        }
        _flightJournal = FlightRecording.Enabled ? new FlightJournal(FlightRecorder.Receiver,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriveBench", "flight"),
            () => Volatile.Read(ref _host)?.FlightSnapshot()) : null;
        if (_preferences.UseUsb) UsbChoice.IsChecked = true;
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

    private bool _controllerRequested;
    private Task _packageCheck = Task.CompletedTask;
    private Task _controllerStartup = Task.CompletedTask;

    private void BeginController()
    {
        if (_closing || _explicitlyStopped || _controllerRequested || !_recovery.TryBeginManual()) return;
        _controllerRequested = _startingOutput = true;
        _offlineState = null;
        _timer.Start();
        _controllerStartup = InitializeControllerAsync();
    }

    private async Task InitializeControllerAsync()
    {
        try
        {
            await ReplaceController(trigger: "startup", startup: _startup);
            if (_receiver?.ListeningEndpoint != null && _output.Ready)
                _startup?.Preparation("listener and controller ready");
        }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception)
        {
            // Replacement reports the fault through the slot. The same bounded
            // recovery policy applies with and without a listener.
            if (_receiver?.ListeningEndpoint != null) _startup?.Preparation("listener ready; initial controller startup failed");
        }
        finally
        {
            _startingOutput = false;
            _recovery.Complete();
            if (!_closing && !_stopping) Refresh();
        }
    }

    private static void CheckControllerPackage(string executable)
    {
        var oldApps = Process.GetProcessesByName("DriveBench.App");
        foreach (var app in oldApps) app.Dispose();
        if (oldApps.Length > 0) throw new IOException("Close the older DriveBench PC test application.");
        if (!File.Exists(executable)) throw new IOException("Extract the full portable package.");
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
            _packageCheck = Task.Run(() => CheckControllerPackage(HostExecutable));
            try { await _packageCheck; }
            catch (IOException error) { startup?.Failure("package", error); throw; }
            if (_closing || !_controllerRequested) return;
            startup?.Mark(StartupPoint.PackageChecked);
            startup?.Mark(StartupPoint.HostPreparationStarted);
            var host = starting = new HostConnection(); _host = host;
            host.Interrupted += reason => _receiver?.OutputHostInterrupted(host, reason, host.WatchdogTiming ?? host.Identity);
            host.SourceLeaseExpired += deadline => _receiver?.OutputSourceExpired(deadline, host);
            await Task.Run(() => host.StartAsync(HostExecutable, _testHostExecutable == null, _lifetime.Token,
                startupObserver: startup == null ? null : stage => startup.Mark(stage switch
                {
                    HostStartupPoint.ProcessCreated => StartupPoint.HostCreated,
                    HostStartupPoint.IpcConnected => StartupPoint.IpcConnected,
                    _ => StartupPoint.ControllerReported
                })));
            if (_recording.ActiveDirectory != null) _recordingHostCount++;
            _lifetime.Token.ThrowIfCancellationRequested();
            if (!_controllerRequested) return;
            if (!_stopping && _receiver is { UsbLost: false } receiver) receiver.InstallOutput(host);
            else _output.Replace(host);
            startup?.Mark(StartupPoint.HostNeutralWaitStarted);
            await host.WaitForStartupNeutralAsync(() => _receiver?.View.Armed == true, _lifetime.Token);
            startup?.Mark(StartupPoint.ControllerNeutralReady);
            _receiver?.RecordOutputLifecycle($"Output ready {host.Identity} host-epoch={host.Status.Epoch}");
        }
        catch (Exception ex)
        {
            startup?.Failure("controller", ex);
            string reason = "Controller unavailable. " + ex.Message + " · Retry in Diagnostics";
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
        if (_closing || _connectionBusy || !_controllerRequested || !_recovery.TryBeginManual()) return;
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
        if (_receiver == null || _address == null || _receiver.OpenPairing(_address) is not { } invitation)
        {
            var message = _receiver?.IdentityHealth == ReceiverIdentityHealth.Expired
                ? "Open Saved phones to renew this PC’s pairing identity."
                : _receiver?.View.Connected == true ? "Disconnect the current phone before pairing another."
                : "Check the selected connection, then try a new pairing code.";
            ShowToast(ToastTone.Warning, "Pairing code unavailable", message);
            return;
        }
        _pairAfterSelection = false;
        ClearBackgroundToast("prepare-failed");
        EnsurePage(PairPanel);
        (_pairText, _qrUntil) = invitation;
        _pairingPage = true;
        using var data = QRCodeGenerator.GenerateQrCode(_pairText, QRCodeGenerator.ECCLevel.Q);
        using var qr = new PngByteQRCode(data);
        using var stream = new MemoryStream(qr.GetGraphic(6));
        var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze();
        PairQr.Source = bitmap;
        SetText(PairCopyStatus, "");
        var usb = _boundAdapter?.Usb != null;
        SetText(PairTitle, "Let’s connect your phone");
        SetText(PairMethod, usb ? "Direct USB" : "Wi-Fi / LAN");
        PairMethodIcon.Content = FindResource(usb ? "CableIcon" : "WifiIcon");
        SetText(PairTransportStep, usb ? "Choose USB" : "Choose Wi-Fi / LAN");
        SetText(PairTransportHint, usb ? "Keep USB tethering switched on." : "Use the same network as this PC.");
        SetText(PairComputer, Environment.MachineName);
        SetText(PairAdapter, _boundAdapter?.Name ?? "Selected connection");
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
        if (_connectionBusy || _scanFeedback || _closing || _explicitlyStopped) return;
        if (_receiver?.UsbLost == true) await RecoverUsbAsync(pair: true);
        else if (_receiver == null)
        {
            ShowPage(ConnectionPanel);
            _pairAfterSelection = true;
            await LoadAdaptersAsync(prepareRemembered: true);
        }
        else MakeQr();
    }
    private bool? _trustedWasConnected;
    private void OnTrustedDevices(object sender, RoutedEventArgs e)
    {
        ShowPage(TrustedPanel);
        PopulateTrusted();
    }
    private sealed record SavedPhone(string Id, string Name, string ProfileDetail, string? Nickname, bool CanEdit, long Revision);
    private int _savedPage;
    private const int SavedPhonesPerPage = 2;
    private void OnPreviousPhones(object sender, RoutedEventArgs e) { _savedPage--; PopulateTrusted(); }
    private void OnNextPhones(object sender, RoutedEventArgs e) { _savedPage++; PopulateTrusted(); }

    private void PopulateTrusted()
    {
        var review = _trust?.ReviewPhones();
        _trustedWasConnected = review?.Connected;
        _displayedRevision = review?.Revision ?? 0;
        var phones = review?.Phones ?? [];
        bool readable = review != null;
        SetText(TrustStatus, _trustFailed ? "Saved pairing could not be opened. Check your Windows account and folder access." :
            !readable ? "Opening saved phones…" : _savingTrust ? "Saving changes…" : "");
        var canEdit = readable && !_savingTrust && !_closing && _trustedWasConnected != true;
        int lastPage = Math.Max(0, (phones.Length - 1) / SavedPhonesPerPage);
        _savedPage = Math.Clamp(_savedPage, 0, lastPage);
        var lastPhone = review?.ProtectedId;
        TrustedPhones.ItemsSource = phones.Skip(_savedPage * SavedPhonesPerPage).Take(SavedPhonesPerPage)
            .Select(p => new SavedPhone(p.Id, p.Nickname ?? p.Name,
                p.Id == lastPhone ? "Most recently connected" : p.Nickname == null ? "Saved on this PC" : p.Name,
                p.Nickname, canEdit, _displayedRevision)).ToArray();
        ReviewPhonesButton.IsEnabled = canEdit && phones.Length > 1;
        SetVisible(SavedPhonePages, lastPage > 0);
        PreviousPhones.IsEnabled = _savedPage > 0;
        NextPhones.IsEnabled = _savedPage < lastPage;
        SetText(SavedPageNumber, $"{_savedPage + 1} / {lastPage + 1}");
        SetVisible(EmptyPhones, readable && phones.Length == 0);
        SetVisible(SavedPairButton, !readable || phones.Length > 0);
        SetVisible(TrustWarning, _trustedWasConnected == true);
        SavedPairButton.IsEnabled = EmptyPair.IsEnabled = !_closing && _trustedWasConnected != true;
        ForgetTrustedButton.IsEnabled = canEdit && phones.Length > 0;
        RenewIdentityButton.IsEnabled = canEdit && _receiver != null && _identityDiscoveryCleanup.IsCompleted;
    }

    private async void OnPairFromSaved(object sender, RoutedEventArgs e)
    {
        if (_closing || _connectionBusy || _receiver?.View.Connected == true) return;
        _editingConnection = false;
        ShowPage(ConnectionPanel);
        if (_explicitlyStopped) { UpdateSetup(); return; }
        if (_receiver is { UsbLost: false }) { MakeQr(); return; }
        _pairAfterSelection = true;
        if (_scanning) return; // The in-flight scan owns completion of this request.
        if (_receiver?.UsbLost == true) { await RecoverUsbAsync(pair: true); return; }
        await LoadAdaptersAsync();
    }

    private async void OnRenewIdentity(object sender, RoutedEventArgs e)
    {
        if (_closing || _connectionBusy || _receiver is not { } receiver || _address is not { } address ||
            receiver.View.Connected || !_identityDiscoveryCleanup.IsCompleted) return;
        if (!Confirm("Renew pairing identity?", "This replaces the Receiver’s pairing identity and removes all saved phones. Every phone will need to pair again.",
            "Renew identity", destructive: true)) return;
        try
        {
            if (_closing || _savingTrust || _connectionBusy || !ReferenceEquals(_receiver, receiver) || !receiver.RenewIdentity())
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
        catch (Exception ex) { RecordConnection("discovery-retirement-failed", _boundAdapter, error: ex); ShowToast(ToastTone.Warning, "Discovery cleanup incomplete"); }
        if (_closing || !ReferenceEquals(_receiver, receiver)) return;
        if (_boundAdapter?.Usb == null && !LanDiscoveryDeferred)
            _discovery = new ReceiverDiscovery(address, receiver.ControlPort, receiver.Fingerprint, Environment.MachineName, _boundAdapter?.Lan?.Index, _boundAdapter?.Id);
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
        if (_receiver is { UsbLost: true } lost && !_connectionBusy && !ReferenceEquals(lost, _lastUsbLoss))
        {
            _lastUsbLoss = lost;
            RecordConnection("usb-lost", _boundAdapter);
            if (!_editingConnection) _ = RecoverUsbAsync();
        }
        var view = RunReceiverOperations();
        if (WindowState != WindowState.Minimized) Refresh(view);
    }

    private (ReceiverView View, OutputAvailability Availability)? RunReceiverOperations()
    {
        if (_closing || _stopping || _connectionNeedsCleanup) return null;
        if (_receiver == null)
        {
            if (_controllerRequested && _recovery.TryBegin(MonoClock.Us, false, _output.Availability))
                _ = RecoverAutomatically();
            return null;
        }
        if (!_reportedAdmissionIncident && _admissionTrace?.HasIncident == true)
        {
            _reportedAdmissionIncident = true;
            ShowToast(ToastTone.Information, "Admission delay captured", "Export diagnostics after driving.", "admission-captured");
        }
        if (!LatencyTrace.MinimalBuild && _timingWrite.IsCompleted && _savedReceiveFault != _receiver.ReceiveFaultNumber)
        {
            _savedReceiveFault = _receiver.ReceiveFaultNumber;
            _timingWrite = SaveReceiveTiming(_receiver.ReceiveTimingReport + "\n" + (_wifiLatency?.Report ?? ""));
        }
        var view = _receiver.ReadView(out var availability);
        if (_preferLanAfterDisconnect && !view.Connected && view.PairingExpiresUs <= MonoClock.Us)
        {
            _preferLanAfterDisconnect = false;
            OnNetworkAddressChanged(null, EventArgs.Empty);
        }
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
        return (view, availability);
    }

    private void Refresh((ReceiverView View, OutputAvailability Availability)? sample = null)
    {
        if (_closing || _stopping || _connectionNeedsCleanup || WindowState == WindowState.Minimized) return;
        if (_receiver == null)
        {
            RefreshOffline();
            return;
        }
        ReceiverView view;
        OutputAvailability availability;
        if (sample is { } current) (view, availability) = current;
        else view = _receiver.ReadView(out availability);
        _offlineState = null;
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
            if (!_savingTrust && _trust != null && (_trustedWasConnected != view.Connected || _trust.Revision != _displayedRevision)) PopulateTrusted();
            var expires = _receiver.IdentityExpires;
            if (IdentityStatus.Tag is not DateTimeOffset previous || previous != expires)
            {
                IdentityStatus.Tag = expires;
                SetText(IdentityStatus, $"Pairing identity expires {expires.LocalDateTime:d}.");
            }
            RenewIdentityButton.IsEnabled = !_savingTrust && !view.Connected && _identityDiscoveryCleanup.IsCompleted;
        }
        if (SettingsPanel.IsVisible)
        {
            UpdateStopAction(!_connectionBusy);
            SetText(ConnectionSettingsStatus, _receiver.ListeningEndpoint == null ? "Waiting for a local connection." :
                _boundAdapter?.Usb != null ? "Receiver listening on direct USB." : "Receiver listening on the local network.");
            SetText(DiscoveryStatus, _discovery?.Status ?? "");
        }
        if (RestartButton != null) RestartButton.IsEnabled = !availability.Ready && !_recovery.InFlight && !_connectionBusy;
        NewQrButton.IsEnabled = !_receiver.UsbLost && !_receiver.LanAdmissionSuspended && !view.Connected && identityHealth != ReceiverIdentityHealth.Expired;
        if (_pairingPage && _pairText == null)
            RegenerateButton.IsEnabled = !_connectionBusy && !_receiver.LanAdmissionSuspended && !view.Connected && identityHealth != ReceiverIdentityHealth.Expired;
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
    private static readonly ReceiverView OfflineView = new("", false, false, false, 0, 0, 0, 0, false);
    private (OutputAvailability Output, OutputReadback Readback, bool Starting, bool Recovering)? _offlineState;

    private ReceiverPresentation OfflinePresentation(OutputAvailability availability, OutputReadback readback) =>
        ReceiverPresentation.From(OfflineView, availability, readback, _startingOutput,
            !_startingOutput && _recovery.InFlight, false, ReceiverIdentityHealth.Valid);

    private void RefreshOffline()
    {
        if (TrustedPanel.IsVisible && !_savingTrust)
        {
            if (_trust != null && (_trustedWasConnected != false || _trust.Revision != _displayedRevision)) PopulateTrusted();
            RenewIdentityButton.IsEnabled = false;
        }
        if (SettingsPanel.IsVisible)
        {
            UpdateStopAction(!_connectionBusy);
            SetText(ConnectionSettingsStatus, _explicitlyStopped ? "Receiver stopped." : "Waiting for a local connection.");
            SetText(DiscoveryStatus, "");
        }
        if (!_controllerRequested) return;
        var availability = _output.Availability;
        var readback = availability.Ready ? _host?.Readback ?? OutputReadback.Unavailable : OutputReadback.Unavailable;
        if (RestartButton != null) RestartButton.IsEnabled = !availability.Ready && !_recovery.InFlight && !_connectionBusy;
        var current = (availability, readback, _startingOutput, _recovery.InFlight);
        if (_offlineState == current) return;
        _offlineState = current;
        var state = OfflinePresentation(availability, readback);
        PresentHealth(OfflineView, state);
        UpdateSetup(state: state, readback: readback);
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
            RecordConnection("listener-stop", _boundAdapter, receiver.ListeningEndpoint?.Port);
            await CleanupAsync(async () => { await (closingWindow ? receiver.CloseFromPcAsync() : receiver.DisposeAsync()); _receiver = null; }, "Receiver", errors);
            RecordConnection(_receiver == null ? "listener-stopped" : "listener-retirement-incomplete", _boundAdapter);
        }
        if (_wifiLatency is { } wifi)
            await CleanupAsync(async () => { await wifi.DisposeAsync(); _wifiLatency = null; }, "Wi-Fi request", errors);
        if (_discovery is { } discovery)
            await CleanupAsync(async () => { await discovery.StopAsync(); _discovery = null; }, "Discovery", errors);
    }

    private async void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_closed) return; e.Cancel = true; if (_closing) return;
        _closing = true; StopToasts(); _recovery.Stop(); _timer.Stop(); _previewTimer.Stop(); _lifetime.Cancel();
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
        await CleanupAsync(() => _monitorStartup, "Network observer", errors);
        if (_lanNetworkEvents is { } observer)
        {
            _lanNetworkEvents = null;
            await Task.Run(observer.Dispose);
        }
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
        await _controllerStartup;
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
        await _openingTrust;
        await CleanupAsync(() => _trustWrite, "Saving phones", errors);
        _trust?.Dispose();
        _trust = null;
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
