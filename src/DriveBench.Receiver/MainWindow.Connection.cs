using System.IO;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using DriveBench.Transport;

namespace DriveBench.Receiver;

public partial class MainWindow
{
    private ReceiverPreferences _preferences = new(ReceiverTheme.System, null);
    private ReceiverPreferences? _persistedPreferences;
    private ReceiverAdapter? _boundAdapter;
    private Task _connectionWork = Task.CompletedTask;
    private bool _connectionBusy, _stopping, _editingConnection, _explicitlyStopped;
    private int _networkUpdateQueued, _scanRevision;
    private bool _bindingChanged, _connectionNeedsCleanup;
    private int _networkRevision;
    private bool _autoPreparePending, _confirmationNeeded;
    private bool _pairAfterSelection;
    private RemoteReceiver? _lastUsbLoss;
    private int _connectionAttempt;

    private async Task RecoverUsbAsync(bool pair = false, bool showProgress = false)
    {
        if (_closing || _connectionBusy || _connectionNeedsCleanup || _explicitlyStopped || !UsbSelected) return;
        RecordConnection("usb-recovery", _boundAdapter);
        _autoPreparePending = true;
        if (_receiver?.UsbLost == true)
        {
            var retirement = RetireLanForReasonAsync(false, "usb-lost");
            _connectionWork = retirement;
            if (!await retirement || _closing) return;
            _lastUsbLoss = null;
        }
        await LoadAdaptersAsync(prepareRemembered: true, pair: pair, showProgress: showProgress);
        if (pair && _receiver == null && (PairPanel.IsVisible || ConnectionPanel.IsVisible))
            ShowToast(ToastTone.Warning, "Waiting for USB tethering", "Reconnect the data cable and enable tethering.", "usb-unavailable");
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        Loaded -= OnLoaded;
        FitWorkArea();
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        _openingTrust = OpenTrustAsync();
        BeginController();
        _monitorStartup = ObserveLanNetworksAsync();
        _autoPreparePending = true;
        _startup?.Preparation("identifying an authorized connection");
        await LoadAdaptersAsync(prepareRemembered: true);
    }

    private async void OnTransportChanged(object sender, RoutedEventArgs args)
    {
        if (!_tracksConnection || !IsLoaded || _connectionBusy || _syncingTransport || _closing || _connectionNeedsCleanup) return;
        if (_receiver is { } current)
        {
            if ((current.View.Connected || _pairText != null) &&
                !Confirm("Change connection?", "Disconnect the phone and close the current pairing code? Saved phones stay paired.", "Change connection"))
            {
                OnShowConnection(sender, args);
                return;
            }
            if (_closing || _connectionBusy || !ReferenceEquals(current, _receiver)) return;
            var retiring = RetireLanForReasonAsync(false, "transport-change");
            _connectionWork = retiring;
            if (!await retiring || _closing) return;
        }
        ++_scanRevision;
        _preferences = _preferences with { PreferUsb = UsbSelected };
        SavePreferences();
        _editingConnection = _pairAfterSelection = _confirmationNeeded = false;
        _lanRetries = 0;
        _autoPreparePending = !_explicitlyStopped;
        _adapterScanHint = _connectionProblem = null;
        _scanned = false;
        _adapterChoices = [];
        _selectedAdapter = null;
        await LoadAdaptersAsync(prepareRemembered: _autoPreparePending);
    }

    private async void OnRefreshAdapters(object sender, RoutedEventArgs args)
    {
        if (_receiver?.UsbLost == true && !_editingConnection)
        {
            await RecoverUsbAsync(showProgress: true);
            return;
        }
        await LoadAdaptersAsync(prepareRemembered: _autoPreparePending && !_editingConnection, showProgress: true);
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs args)
    {
        Interlocked.Increment(ref _networkRevision);
        QueueNetworkUpdate();
    }

    private void QueueNetworkUpdate()
    {
        if (Dispatcher.HasShutdownStarted || Interlocked.Exchange(ref _networkUpdateQueued, 1) != 0) return;
        Dispatcher.InvokeAsync(async () =>
        {
            int processed = Volatile.Read(ref _networkRevision);
            try
            {
                if (_closing) return;
                if (_connectionBusy)
                {
                    _networkRecheck = true;
                    return;
                }
                if (_lastLanNetworkRevision != processed)
                {
                    _lastLanNetworkRevision = processed;
                    _lanRetries = 0;
                }
                if (!UsbSelected && _boundAdapter?.Usb == null)
                    await LoadLanAdaptersAsync(_autoPreparePending, networkEvent: true);
                else if (!_editingConnection && _receiver?.UsbLost == true)
                    await RecoverUsbAsync();
                else if (_receiver == null || _editingConnection)
                    await LoadAdaptersAsync(prepareRemembered: _autoPreparePending && !_editingConnection);
            }
            finally
            {
                Interlocked.Exchange(ref _networkUpdateQueued, 0);
                if (!_closing && (processed != Volatile.Read(ref _networkRevision) || _networkRecheck && !_connectionBusy))
                {
                    _networkRecheck = false;
                    QueueNetworkUpdate();
                }
            }
        });
    }

    private int _lastLanNetworkRevision;

    private ReceiverAdapter[] _adapterChoices = [];
    private ReceiverAdapter? _selectedAdapter;
    private bool _scanning, _scanned, _scanFeedback, _usbLinkPresent, _syncingTransport;
    private string? _adapterScanHint;

    private void BeginAdapterScan(bool showProgress)
    {
        _scanning = true;
        _scanFeedback = showProgress || _scanFeedback;
        if (_scanFeedback || !_scanned) UpdateSetup();
    }

    private void CompleteAdapterScan(string? hint = null)
    {
        _scanning = _scanFeedback = false;
        _scanned = true;
        _adapterScanHint = hint;
    }

    private void SetAdapterChoices(ReceiverAdapter[] choices, ReceiverAdapter? selected)
    {
        _adapterChoices = choices;
        _selectedAdapter = selected;
        if (_receiver != null && !_editingConnection) Refresh();
        else UpdateSetup();
    }

    private async void OnShowAdapters(object sender, RoutedEventArgs args)
    {
        if (_closing || _connectionBusy || _adapterChoices.Length == 0) return;
        var content = new StackPanel();
        var guidance = new TextBlock { Text = "Choose the connection your phone can reach. Changing it does not switch Windows networks.",
            Margin = new Thickness(0, 0, 0, 20), Style = (Style)FindResource("Supporting") };
        content.Children.Add(guidance);
        var dialog = new ReceiverConfirmation(this, "Choose a connection", content);
        var choices = _adapterChoices;
        ReceiverAdapter? choice = null;
        bool automatic = false;
        bool clearFollow = false;
        int revision = Volatile.Read(ref _networkRevision);
        if (!UsbSelected)
        {
            var useAutomatic = new Button { Content = "Automatic adapter selection", Margin = new Thickness(0, 0, 0, 10) };
            useAutomatic.Click += (_, _) => { automatic = true; dialog.Choose(); };
            content.Children.Add(useAutomatic);
            if (LanSettings.FollowWifiAdapterId != null)
            {
                var disableFollowing = new Button { Content = "Revoke permission to follow Public Wi-Fi networks", Margin = new Thickness(0, 0, 0, 10) };
                disableFollowing.Click += (_, _) => { clearFollow = true; dialog.Choose(); };
                content.Children.Add(disableFollowing);
            }
        }
        foreach (var adapter in choices)
        {
            var label = new StackPanel();
            label.Children.Add(new TextBlock { Text = adapter.Name, Style = (Style)FindResource("StrongText") });
            label.Children.Add(new TextBlock { Text = adapter.Address.ToString(), Style = (Style)FindResource("CaptionText") });
            var row = new DockPanel();
            var glyph = new ReceiverIcon { Content = FindResource(UsbSelected ? "CableIcon" : "WifiIcon"),
                Width = 24, Height = 24, Margin = new Thickness(0, 0, 14, 0) };
            DockPanel.SetDock(glyph, Dock.Left);
            row.Children.Add(glyph);
            if (_selectedAdapter == adapter)
            {
                var check = new ReceiverIcon { Content = FindResource("CheckIcon"), Margin = new Thickness(14, 0, 0, 0) };
                check.SetResourceReference(ForegroundProperty, "AccentBrush");
                DockPanel.SetDock(check, Dock.Right);
                row.Children.Add(check);
            }
            row.Children.Add(label);
            var button = new Button { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(16), Margin = new Thickness(0, 0, 0, 10) };
            System.Windows.Automation.AutomationProperties.SetName(button, $"{adapter.Name}, {adapter.Address}");
            if (_selectedAdapter == adapter)
            {
                button.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "AccentSurfaceBrush");
                button.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "AccentLineBrush");
            }
            button.Click += (_, _) => { choice = adapter; dialog.Choose(); };
            content.Children.Add(button);
        }
        if (!ShowReceiverDialog(dialog) || _closing || _connectionBusy) return;
        if (automatic || clearFollow)
        {
            var settings = LanSettings;
            _preferences = _preferences with { Lan = automatic
                ? settings with { ManualAdapterId = null, ManualNetworkId = null, ManualAddress = null }
                : settings with { FollowWifiAdapterId = null } };
            SavePreferences();
            _editingConnection = false;
            await LoadAdaptersAsync(prepareRemembered: _receiver != null || _autoPreparePending);
            return;
        }
        if (choice == null || !_adapterChoices.Contains(choice) || revision != Volatile.Read(ref _networkRevision)) return;
        if (choice.Lan is { } lan)
        {
            _preferences = _preferences with { Lan = LanSettings with { ManualAdapterId = choice.Id, ManualNetworkId = lan.Network?.Id, ManualAddress = choice.Address.ToString() } };
            if (_explicitlyStopped || _boundAdapter == choice) SavePreferences();
        }
        if (_boundAdapter != null && _boundAdapter != choice) _editingConnection = true;
        SetAdapterChoices(_adapterChoices, choice);
        if (!_explicitlyStopped)
        {
            bool pair = _pairAfterSelection && ConnectionPanel.IsVisible;
            _pairAfterSelection = false;
            await RequestConnection(pair);
        }
    }

    private void UpdateSetup(bool usbLost = false, ReceiverPresentation? state = null, OutputReadback readback = OutputReadback.Unavailable)
    {
        bool usb = usbLost || (_editingConnection || _boundAdapter == null ? UsbSelected : _boundAdapter.Usb != null);
        var adapter = _editingConnection ? _selectedAdapter : _boundAdapter ?? _selectedAdapter;
        bool listening = _receiver?.ListeningEndpoint != null && !_editingConnection && !usbLost;
        bool choose = adapter == null && _adapterChoices.Length > 0;
        bool available = adapter != null && !usbLost;
        bool stopped = _explicitlyStopped;
        var title = stopped ? "Receiver stopped" : _editingConnection ? "Connection settings" : "Connect your phone";
        string hint = stopped ? "Start the receiver when you’re ready to connect." : "Choose how your phone connects to this PC.";
        if (listening && state is { ShowBeforeConnection: true } operationalState)
            (title, hint) = (operationalState.Headline, operationalState.Detail);
        if (!listening && !stopped && _connectionProblem is { } failure)
            (title, hint) = ("Connection needs attention", failure);
        else if (!listening && !stopped && !_editingConnection && _scanned && !available)
            (title, hint) = choose ? ("Choose a connection", "Select the adapter your phone can reach.") :
                usb ? ("Waiting for USB tethering", "Connect your phone and enable tethering.") :
                ("Waiting for a local network", "Receiver will listen when an authorized connection is available.");
        else if (listening && _receiver?.LanAdmissionSuspended == true)
            (title, hint) = ("Checking the local network", "New connections will resume when Windows confirms this network.");
        else if (listening && state is { ShowBeforeConnection: false })
            (title, hint) = ("Ready to connect", "Select this PC on your phone or pair a new phone.");
        SetText(Status, title);
        SetText(StatusHint, hint);
        SetText(TransportLabel, usb ? "USB CONNECTION" : "LOCAL CONNECTION");
        bool missing = usbLost || !available && _scanned;
        var iconKey = (usb, missing) switch
        {
            (true, true) => "UnplugIcon",
            (true, false) => "CableIcon",
            (false, true) => "WifiOffIcon",
            _ => "WifiIcon"
        };
        if (!Equals(AdapterIconBox.Tag, iconKey))
        {
            AdapterIconBox.Tag = iconKey;
            SetupAdapterIcon.Content = FindResource(iconKey);
            AdapterIconBox.SetResourceReference(Border.BackgroundProperty, missing ? "WarningSurfaceBrush" : "ControlBrush");
        }
        SetText(AdapterName, usbLost ? "USB connection ended" : _scanFeedback ? "Checking available connections…" :
            adapter?.Name ?? (choose ? "Choose a network adapter" : !_scanned ? "Checking available connections…" :
                usb ? (_usbLinkPresent ? "Waiting for a USB address" : "Waiting for USB tethering") : "Waiting for a local network"));
        SetText(AdapterAddress, usbLost ? "Reconnect the data cable and enable USB tethering." : adapter?.Address.ToString() ??
            (choose ? "More than one local connection is available." : !_scanned ? "" : usb ?
                (_usbLinkPresent ? "Windows is preparing the tethering link." : "Connect your controller phone to this PC.") : "Connect this PC to Wi-Fi or Ethernet."));
        SetText(SetupHint, _adapterScanHint ?? (usbLost ? "Keep USB tethering enabled, then check the connection again." :
            choose ? "Choose the connection that your phone can reach." : stopped ? "Your previous connection is remembered." :
            usb ? "Keep the data cable connected and USB tethering enabled." :
            _autoPreparePending && !available ? "Waiting for an eligible local network." : "Connect your phone to this network before pairing."));
        SetText(SetupActionTitle, stopped ? "Pairing stays saved." : available ? "Already paired?" : usb ? "Using a USB data cable?" : "Already connected?");
        SetText(SetupActionHint, stopped ? "Your saved phone can reconnect after startup." : available ?
            "Choose this PC in DriveBench on your phone." : usb ? "A charging-only cable cannot carry your controls." :
            "Check again after Windows shows the connection.");
        if (state == null && _controllerRequested)
        {
            var availability = _output.Availability;
            readback = availability.Ready ? _host?.Readback ?? OutputReadback.Unavailable : OutputReadback.Unavailable;
            state = OfflinePresentation(availability, readback);
        }
        var controllerText = state?.Controller ?? (stopped ? "Not running" : "Preparing controller");
        SetText(SetupOutput, controllerText);
        bool verified = readback == OutputReadback.Matches && !stopped && !_startingOutput && !_recovery.InFlight;
        SetText(StatusBadgeText, stopped ? "Stopped" : verified ? "Controller ready" : controllerText);
        ApplyStatusTone(verified ? StatusTone.Good : state?.Tone ?? StatusTone.Neutral);
        SetText(ConnectionFooter, stopped ? "Receiver is not listening" : listening ? "Waiting for a phone" :
            available ? "Checking connection" : "Connection needed");
        SetVisible(Adapters, available && _adapterChoices.Length > 0);
        SetVisible(ChooseAdapterButton, choose);
        SetVisible(RefreshAdapters, !stopped && (usbLost || !available && !choose));
        bool prepare = stopped || available && !listening && (_editingConnection || _confirmationNeeded || _connectionProblem != null);
        SetVisible(StartButton, prepare);
        SetVisible(NewQrButton, available && listening);
        SetVisible(FixConnectionButton, _bindingChanged && !usbLost);
        string action = stopped ? "Restart Receiver" : _editingConnection ? "Apply connection" : _confirmationNeeded ? "Allow connection" : "Retry connection";
        if (!Equals(StartButton.Content, action)) StartButton.Content = action;
        bool canStart = (available || stopped) && !_closing && !_connectionBusy && !_connectionNeedsCleanup && !_scanFeedback;
        StartButton.IsEnabled = canStart;
        RefreshAdapters.IsEnabled = !_scanFeedback && !_closing && !_connectionBusy;
    }

    private async Task LoadAdaptersAsync(bool prepareRemembered = false, bool pair = false, bool showProgress = false)
    {
        if (_closing || _connectionBusy || _connectionNeedsCleanup) return;
        if (!UsbSelected)
        {
            await LoadLanAdaptersAsync(prepareRemembered, showProgress: showProgress);
            return;
        }
        int scan = ++_scanRevision;
        var initialScan = _startup?.Mark(StartupPoint.AdapterScanStarted) == true ? _startup : null;
        bool usb = UsbSelected;
        var saved = _preferences.Connection;
        var selected = _selectedAdapter;
        BeginAdapterScan(showProgress);
        try
        {
            var result = await Task.Run(() =>
            {
                var (adapters, present) = ReceiverAdapter.Enumerate(usb);
                initialScan?.Mark(StartupPoint.AdaptersEnumerated);
                var remembered = ReceiverAdapter.SelectUsb(adapters, saved);
                return (adapters, present, remembered);
            });
            if (_closing || scan != _scanRevision || _connectionBusy) return;
            ReceiverAdapter? choice = result.remembered ?? result.adapters.FirstOrDefault(a => a == selected);
            _confirmationNeeded = choice != null && result.remembered == null;
            bool unverified = result.adapters.Length > 0 && saved is { Usb: true } && result.remembered == null;
            CompleteAdapterScan(unverified ? "The remembered connection could not be verified. Select the intended adapter to continue." : null);
            _usbLinkPresent = result.present;
            SetAdapterChoices(result.adapters, choice);
            if (unverified) initialScan?.Preparation("remembered adapter unavailable or no longer matches");
            if (!_explicitlyStopped && _pairAfterSelection && ConnectionPanel.IsVisible && choice != null)
            {
                _pairAfterSelection = false;
                await RequestConnection(pair: true);
            }
            else if (prepareRemembered && result.remembered is { } adapter && !_explicitlyStopped)
            {
                if (_connectionAttempt == 0) _startup?.Mark(StartupPoint.RememberedAdapterValidated);
                await QueueConnection(adapter, pair && (PairPanel.IsVisible || ConnectionPanel.IsVisible), navigate: false);
            }
        }
        catch (Exception ex) when (ex is NetworkInformationException or InvalidOperationException)
        {
            initialScan?.Failure("adapter-scan", ex);
            if (scan == _scanRevision && !_closing)
            {
                CompleteAdapterScan("Windows could not list adapters. Check the connection and try again.");
                SetAdapterChoices([], null);
            }
        }
    }

    private async void OnStart(object sender, RoutedEventArgs args)
    {
        if (_explicitlyStopped) await RestartReceiverAsync();
        else await RequestConnection(pair: false);
    }

    private async Task RestartReceiverAsync()
    {
        if (_closing || _connectionBusy || _connectionNeedsCleanup) return;
        _explicitlyStopped = _editingConnection = false;
        _autoPreparePending = true;
        _connectionProblem = null;
        BeginController();
        UpdateStopAction(true);
        await LoadAdaptersAsync(prepareRemembered: true);
    }

    private async Task RequestConnection(bool pair)
    {
        if (_closing || _explicitlyStopped || _connectionBusy || _connectionNeedsCleanup) return;
        if (_selectedAdapter is not { } adapter)
        {
            SetText(SetupHint, "Choose an adapter before preparing Receiver.");
            return;
        }
        if (_receiver != null && _boundAdapter != adapter &&
            !Confirm("Change connection?", "Applying this connection will disconnect the current phone and close any pairing code. Saved phones stay paired.", "Apply connection")) return;
        if (adapter.Lan is { Kind: LanAdapterKind.Wifi, Network.Category: LanNetworkCategory.Public } &&
            !ReceiverLanSelection.SameId(adapter.Id, LanSettings.FollowWifiAdapterId) &&
            LanSettings.ManualAdapterId == null && !ReceiverLanSelection.Authorized(adapter, _preferences.Connection, LanSettings))
        {
            int revision = Volatile.Read(ref _networkRevision);
            if (!Confirm("Follow Wi-Fi networks on this adapter?",
                "This permits DriveBench to listen on the local subnet of any Public Wi-Fi network Windows joins on this adapter. Grant it if you want automatic following on this adapter. Windows firewall rules and phone authentication still apply. You can revoke this permission in the adapter picker.",
                "Allow on this Wi-Fi adapter")) return;
            if (_closing || _connectionBusy || UsbSelected || _selectedAdapter != adapter ||
                revision != Volatile.Read(ref _networkRevision)) return;
            _preferences = _preferences with { Lan = LanSettings with { FollowWifiAdapterId = adapter.Id } };
        }
        if (_closing || _explicitlyStopped || _connectionBusy || adapter != _selectedAdapter) return;
        _editingConnection = false;
        _autoPreparePending = true;
        await QueueConnection(adapter, pair);
    }

    private Task QueueConnection(ReceiverAdapter adapter, bool pair, bool navigate = true)
    {
        _connectionWork = ChangeConnectionAsync(adapter, pair, navigate);
        return _connectionWork;
    }

    private async Task ChangeConnectionAsync(ReceiverAdapter adapter, bool pair, bool navigate)
    {
        if (_closing || _connectionBusy || _explicitlyStopped || _connectionNeedsCleanup) return;
        _connectionBusy = true;
        ++_scanRevision;
        _scanning = _scanFeedback = false;
        SetSetupActions(false);
        try
        {
            if (_receiver != null && (_boundAdapter != adapter || _receiver.UsbLost))
            {
                if (!await RetireLanForChangeAsync(onlyIdle: false)) return;
            }
            // Only an explicit retry may reset a failed package preflight.
            // Background network events must not replenish the recovery budget.
            if (navigate && _packageCheck.IsFaulted && !_recovery.InFlight) _controllerRequested = false;
            if (_receiver == null) await StartReceiverAsync(adapter);
            if (_closing || _receiver == null) return;
            bool pairPage = ConnectionPanel.IsVisible || PairPanel.IsVisible;
            if (navigate && (!pair || pairPage))
            {
                _editingConnection = false;
                ShowPage(ConnectionPanel);
            }
            if (pair && pairPage) MakeQr();
        }
        finally
        {
            _connectionBusy = false;
            if (!_closing)
            {
                SetSetupActions(true);
                Refresh();
                RecheckNetworkAfterWork();
            }
        }
    }

    private async Task StartReceiverAsync(ReceiverAdapter adapter)
    {
        var startup = _connectionAttempt == 0 && _autoPreparePending ? _startup : null;
        startup?.Mark(StartupPoint.AutomaticPreparationStarted);
        startup?.Preparation("in progress");
        ++_connectionAttempt;
        RecordConnection("prepare", adapter);
        string stage = "package";
        BeginController();
        try
        {
            _address = adapter.Address;
            await _packageCheck;
            if (_closing) return;
            stage = "open-trust";
            await _openingTrust;
            if (_closing) return;
            var prepared = await Task.Run(() =>
            {
                if (_testHostExecutable != null && _trust == null) return new RemoteReceiver(_output);
                var trust = _trust ?? throw new IOException("Saved pairing could not be opened.");
                stage = "prepare-certificate";
                var receiver = trust.CreateListener(_output, _admissionTrace);
                startup?.Mark(StartupPoint.CertificatePrepared);
                return receiver;
            });
            _receiver = prepared;
            if (_closing) return;
            stage = "bind-listener";
            if (adapter.Lan != null)
            {
                bool valid = await Task.Run(() => ReceiverAdapter.ScanLan().Candidates
                    .Any(a => ReceiverLanSelection.SameNetwork(a, adapter) && a.Lan?.Kind == adapter.Lan.Kind));
                if (_closing) return;
                if (!valid)
                {
                    _autoPreparePending = true;
                    throw new IOException("The selected local binding changed during preparation.");
                }
            }
            if (_testHostExecutable != null) _receiver.Start(adapter.Address, 0, 0);
            else _receiver.Start(adapter.Address, usb: adapter.Usb, lanPrefixLength: adapter.Lan?.PrefixLength);
            _connectionProblem = null;
            ClearBackgroundToast("prepare-failed");
            ClearBackgroundToast("cleanup-pending");
            if (adapter.Usb != null) ClearBackgroundToast("usb-unavailable");
            startup?.Mark(StartupPoint.ListenerReady);
            _recordingConnectionStarted = _recording.ActiveDirectory != null;
            _boundAdapter = adapter;
            RecordConnection("listening", adapter, _receiver.ControlPort);
            stage = "prepare-connection";
            _bindingChanged = false;
            _lanRetries = 0;
            _autoPreparePending = false;
            _explicitlyStopped = false;
            if (adapter.Usb == null && _testHostExecutable == null)
            {
                if (!WifiRequestDeferred)
                    _wifiLatency = adapter.Lan is { } lan && Guid.TryParse(adapter.Id, out var id)
                        ? new WifiLatencyController(id, lan.Index) : new WifiLatencyController(adapter.Address);
                if (!LanDiscoveryDeferred && _discovery == null)
                {
                    _discovery = new ReceiverDiscovery(adapter.Address, _receiver.ControlPort, _receiver.Fingerprint,
                        Environment.MachineName, adapter.Lan?.Index, adapter.Id);
                    RecordConnection("lan-discovery-registration-started", adapter);
                }
                if (LanDiscoveryDeferred)
                    ShowToast(ToastTone.Warning, "Discovery cleanup pending", "Use a new QR or saved address to connect.", "discovery-pending");
            }
            if (_testHostExecutable == null)
            {
                var remembered = new RememberedConnection(adapter.Usb != null, adapter.Id,
                    adapter.Lan?.Network?.Id, adapter.Address.IsIPv6LinkLocal, adapter.Lan == null ? null : adapter.Address.ToString());
                var lanSettings = LanSettings;
                if (adapter.Lan is { Kind: LanAdapterKind.Wifi or LanAdapterKind.Ethernet, Network: not null })
                    lanSettings = lanSettings with { Ordinary = remembered };
                else if (adapter.Lan?.Kind == LanAdapterKind.Hotspot)
                    lanSettings = lanSettings with { Hotspot = remembered };
                _preferences = _preferences with { Connection = remembered, Lan = lanSettings, PreferUsb = adapter.Usb != null };
                SavePreferences();
            }
            if (_closing) return;
            UpdateStopAction(false);
            Refresh();
            if (startup != null) startup.Preparation(_output.Ready
                ? "listener and controller ready" : "listener ready; awaiting controller");
            await _controllerStartup;
        }
        catch (Exception ex)
        {
            if (stage == "package") await _controllerStartup;
            startup?.Failure(stage, ex);
            startup?.Preparation("failed");
            RecordConnection($"failed/{stage}", adapter, error: ex);
            var errors = new List<string>();
            _startupCleanup = StopNetworkAsync(errors);
            await _startupCleanup;
            _connectionNeedsCleanup = errors.Count != 0;
            _boundAdapter = null;
            _address = null;
            _offlineState = null;
            _autoPreparePending = !_explicitlyStopped;
            if (stage == "bind-listener" && _autoPreparePending && !_connectionNeedsCleanup) _ = RecheckSettlingLanAsync();
            if (!_closing)
            {
                SetText(Status, "Couldn’t prepare Receiver");
                SetText(StatusHint, errors.Count == 0 ? "Check your selected connection and try again." : "Close Receiver to finish cleaning up the connection.");
                SetText(SetupHint, ex is IOException && !File.Exists(HostExecutable)
                    ? "Extract the complete portable ZIP and open DriveBench.exe from that folder."
                    : "Open Diagnostics for troubleshooting.");
                _connectionProblem = stage switch
                {
                    "package" => ex.Message,
                    "open-trust" or "prepare-certificate" => "Saved pairing could not be opened. Check the Windows user and close other Receiver instances.",
                    "bind-listener" => "Couldn’t listen on this address. Check that the selected connection is still available and close other Receiver instances.",
                    _ => "Connection preparation failed. Export details from Diagnostics."
                };
                UpdateSetup();
                ShowToast(ToastTone.Error, stage == "bind-listener" ? "Receiver couldn’t listen" : "Receiver couldn’t prepare", _connectionProblem, "prepare-failed");
            }
        }
        finally
        {
            if (_closing) startup?.Preparation("closed during preparation");
            startup?.Mark(StartupPoint.AutomaticPreparationFinished);
            if (!_closing && RestartButton != null) RestartButton.IsEnabled = !_output.Ready && !_recovery.InFlight;
        }
    }

    private void SetSetupActions(bool enabled)
    {
        TransportPicker.IsEnabled = Adapters.IsEnabled = RefreshAdapters.IsEnabled = ChooseAdapterButton.IsEnabled = enabled;
        StartButton.IsEnabled = enabled && !_connectionNeedsCleanup && _selectedAdapter != null;
        UpdateRecordingAction(enabled);
        UpdateStopAction(enabled);
    }

    private void UpdateRecordingAction(bool enabled)
    {
        if (RecordingButton != null)
            RecordingButton.IsEnabled = enabled && !_recordingRestart && !_connectionNeedsCleanup && !_closing;
    }

    private void UpdateStopAction(bool enabled)
    {
        if (StopButton == null) return;
        StopButton.IsEnabled = enabled && !_connectionNeedsCleanup && !_closing;
        string caption = _explicitlyStopped ? "Restart Receiver" : "Stop Receiver";
        if (!Equals(StopButton.Content, caption)) StopButton.Content = caption;
    }

    private async void OnStopReceiver(object sender, RoutedEventArgs args)
    {
        if (_closing || _connectionBusy || _connectionNeedsCleanup) return;
        if (_explicitlyStopped)
        {
            await RestartReceiverAsync();
            return;
        }
        if (_receiver?.View.Connected == true && !Confirm("Stop the receiver?",
            "The phone will disconnect and controls will be released. Saved pairing is kept.", "Stop receiver", destructive: true)) return;
        _connectionWork = StopByRequestAsync();
        await _connectionWork;
    }

    private async Task StopByRequestAsync()
    {
        _connectionBusy = _explicitlyStopped = true;
        ++_scanRevision;
        _scanning = _scanFeedback = false;
        _pairAfterSelection = false;
        _autoPreparePending = false;
        SetSetupActions(false);
        try
        {
            if (await RetireConnectionAsync() && !_closing)
            {
                _editingConnection = false;
                SetVisible(SetupPanel, true);
                SetVisible(SessionPanel, false);
                SetVisible(DisconnectButton, false);
                ShowPage(ConnectionPanel);
                UpdateSetup();
                PresentHealth(new("",false,false,false,0,0,0,0,false), new("Receiver stopped", "Start Receiver to prepare the controller.", "Not running", StatusTone.Neutral));
            }
        }
        finally
        {
            _connectionBusy = false;
            if (!_closing) { SetSetupActions(true); UpdateSetup(); RefreshOffline(); RecheckNetworkAfterWork(); }
        }
    }

    private async Task<bool> RetireConnectionAsync()
    {
        _stopping = true;
        _controllerRequested = false;
        _connectionProblem = null;
        _offlineState = null;
        _timer.Stop();
        _receiver?.CancelPairing(_qrUntil);
        if (PairPanel.IsVisible && _pairText != null)
        {
            ClearPairingVisual();
            InvalidatePairingPresentation(expired: false, canRenew: false);
        }
        else if (!PairPanel.IsVisible) ClearPairingVisual();
        RecordConnection("retiring", _boundAdapter);
        var errors = new List<string>();
        try
        {
            // Neutralization and socket retirement begin before waiting on a pending Host replacement.
            var network = StopNetworkAsync(errors, closingWindow: true);
            await _controllerGate.WaitAsync();
            try
            {
                _output.Replace(null);
                if (_host is { } host)
                    await CleanupAsync(async () => { await host.DisposeAsync(); _host = null; }, "Output Host", errors);
            }
            finally { _controllerGate.Release(); }
            await network;
            await CleanupAsync(() => _identityDiscoveryCleanup, "Discovery", errors);
            if (_receiver != null || _host != null || _wifiLatency != null || _discovery != null || errors.Count != 0)
            {
                SetText(Status, "Receiver cleanup incomplete");
                SetText(StatusHint, "Close Receiver to finish cleaning up the connection.");
                SetText(Output, "Controller status unavailable during cleanup");
                SetControllerSummary("Controller status unavailable during cleanup");
                _connectionProblem = "Receiver cleanup requires attention. See Diagnostics.";
                ShowToast(ToastTone.Warning, "Connection cleanup pending", _connectionProblem, "cleanup-pending");
                _connectionNeedsCleanup = true;
                return false;
            }
            RecordConnection("retired", _boundAdapter);
            _boundAdapter = null;
            return true;
        }
        finally { _stopping = false; }
    }

    private void SavePreferences()
    {
        if (_testHostExecutable != null) return;
        try { _preferences.SaveIfChanged(ref _persistedPreferences); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { ShowToast(ToastTone.Error, "Couldn’t save Receiver preferences"); }
    }
}
