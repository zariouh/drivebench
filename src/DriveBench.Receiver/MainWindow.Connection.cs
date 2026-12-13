using System.Diagnostics;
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
    private ReceiverAdapter? _boundAdapter, _lanAdapter, _usbAdapter;
    private ReceiverAdapter? _automaticLan, _automaticUsb, _applyingAdapter;
    private bool _networkRefreshPending;
    private Task _connectionWork = Task.CompletedTask;
    private bool _connectionBusy, _stopping, _editingConnection, _explicitlyStopped;
    private int _networkUpdateQueued, _scanRevision;
    private bool _bindingChanged, _connectionNeedsCleanup;
    private int _networkRevision;
    private bool _autoPreparePending;
    private bool _pairAfterSelection;
    private int _connectionAttempt;

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        Loaded -= OnLoaded;
        FitWorkArea();
        _autoPreparePending = true;
        _startup?.Preparation("checking eligible network paths");
        await LoadAdaptersAsync();
    }

    private async void OnTransportChanged(object sender, RoutedEventArgs args)
    {
        if (_tracksConnection && IsLoaded && _editingConnection && !_connectionBusy && !_syncingTransport)
            await LoadAdaptersAsync();
    }

    private async void OnRefreshAdapters(object sender, RoutedEventArgs args) => await LoadAdaptersAsync();

    private void OnNetworkAddressChanged(object? sender, EventArgs args)
    {
        Interlocked.Increment(ref _networkRevision);
        if (Interlocked.Exchange(ref _networkUpdateQueued, 1) != 0) return;
        Dispatcher.InvokeAsync(async () =>
        {
            int processed = Volatile.Read(ref _networkRevision);
            try
            {
                if (_closing || _explicitlyStopped) return;
                if (_connectionBusy) { _networkRefreshPending = true; return; }
                await LoadAdaptersAsync(networkChanged: true);
            }
            finally
            {
                Interlocked.Exchange(ref _networkUpdateQueued, 0);
                if (!_closing && processed != Volatile.Read(ref _networkRevision)) OnNetworkAddressChanged(null, EventArgs.Empty);
            }
        });
    }

    private ReceiverAdapter[] _adapterChoices = [];
    private ReceiverAdapter? _selectedAdapter;
    private bool _scanning, _scanned, _usbLinkPresent, _syncingTransport;

    private void SetAdapterChoices(ReceiverAdapter[] choices, ReceiverAdapter? selected)
    {
        _adapterChoices = choices;
        _selectedAdapter = selected;
        UpdateSetup();
    }

    private async void OnShowAdapters(object sender, RoutedEventArgs args)
    {
        if (_closing || _connectionBusy || _adapterChoices.Length == 0) return;
        var content = new StackPanel();
        var guidance = new TextBlock { Text = "Choose the adapter for this transport. Other available transports stay listening.",
            Margin = new Thickness(0, 0, 0, 20), Style = (Style)FindResource("Supporting") };
        content.Children.Add(guidance);
        var dialog = new ReceiverConfirmation(this, "Choose a connection", content);
        var choices = _adapterChoices;
        ReceiverAdapter? choice = null;
        foreach (var adapter in choices)
        {
            var label = new StackPanel();
            label.Children.Add(new TextBlock { Text = adapter.Name, Style = (Style)FindResource("StrongText") });
            label.Children.Add(new TextBlock { Text = adapter.Address.ToString(), Style = (Style)FindResource("CaptionText") });
            var row = new DockPanel();
            var glyph = new ReceiverIcon { Content = FindResource(adapter.Usb != null ? "CableIcon" : "WifiIcon"),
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
        if (!ShowReceiverDialog(dialog) || choice == null || !_adapterChoices.Contains(choice)) return;
        _editingConnection = true;
        _syncingTransport = true;
        (choice.Usb != null ? UsbChoice : LocalChoice).IsChecked = true;
        _syncingTransport = false;
        SetAdapterChoices(_adapterChoices, choice);
        if (_pairAfterSelection && ConnectionPanel.IsVisible)
        {
            _pairAfterSelection = false;
            await RequestConnection(pair: true);
        }
    }

    private void UpdateSetup(bool usbLost = false, ReceiverPresentation? state = null, OutputReadback readback = OutputReadback.Unavailable)
    {
        bool usb = usbLost || (_editingConnection || _boundAdapter == null ? UsbSelected : _boundAdapter.Usb != null);
        var adapter = _editingConnection ? _selectedAdapter : _boundAdapter ?? _selectedAdapter;
        bool listening = _receiver?.ListeningEndpoint != null && !_editingConnection;
        bool both = _lanAdapter != null && _usbAdapter != null;
        SetVisible(TransportPicker, _editingConnection || _testHostExecutable != null);
        bool choose = adapter == null && _adapterChoices.Length > 0;
        bool available = adapter != null && !usbLost;
        bool stopped = _explicitlyStopped && !listening && !_editingConnection;
        var title = stopped ? "Receiver stopped" : _editingConnection ? "Connection settings" : "Connect your phone";
        string hint = stopped ? "Start the receiver when you’re ready to connect." : "Open Connect on your phone and choose one of the available paths.";
        if (listening && state is { ShowBeforeConnection: true } operationalState)
            (title, hint) = (operationalState.Headline, operationalState.Detail);
        SetText(Status, title);
        SetText(StatusHint, hint);
        SetText(TransportLabel, both && !_editingConnection ? "USB AND LOCAL CONNECTION" : usb ? "USB CONNECTION" : "LOCAL CONNECTION");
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
        SetText(AdapterName, usbLost ? "USB connection ended" : _scanning ? "Checking available connections…" :
            adapter?.Name ?? (choose ? "Choose a network adapter" : !_scanned ? "Checking available connections…" :
                usb ? (_usbLinkPresent ? "Waiting for a USB address" : "Waiting for USB tethering") : "No network connection found"));
        SetText(AdapterAddress, both && !_editingConnection ? $"LAN {_lanAdapter!.Address}  ·  USB {_usbAdapter!.Address}" : usbLost ? "Reconnect the data cable and enable USB tethering." : adapter?.Address.ToString() ??
            (choose ? "More than one local connection is available." : !_scanned ? "" : usb ?
                (_usbLinkPresent ? "Windows is preparing the tethering link." : "Connect your controller phone to this PC.") : "Connect this PC to Wi-Fi or Ethernet."));
        SetText(SetupHint, usbLost ? "Keep USB tethering enabled, then check the connection again." :
            choose ? "Choose the connection that your phone can reach." : stopped ? "Your previous connection is remembered." :
            usb ? "Keep the data cable connected and USB tethering enabled." : "Connect your phone to this network before pairing.");
        SetText(SetupActionTitle, stopped ? "Pairing stays saved." : available ? "Already paired?" : usb ? "Using a USB data cable?" : "Already connected?");
        SetText(SetupActionHint, stopped ? "Your saved phone can reconnect after startup." : available ?
            "Choose this PC in DriveBench on your phone." : usb ? "A charging-only cable cannot carry your controls." :
            "Check again after Windows shows the connection.");
        var controllerText = state?.Controller ?? (stopped ? "Not running" : "Controller not prepared");
        SetText(SetupOutput, controllerText);
        bool verified = readback == OutputReadback.Matches && !stopped;
        SetText(StatusBadgeText, stopped ? "Stopped" : verified ? "Controller ready" : controllerText);
        ApplyStatusTone(verified ? StatusTone.Good : state?.Tone ?? StatusTone.Neutral);
        SetText(ConnectionFooter, stopped ? "Receiver is not listening" : listening ? "Waiting for a phone" :
            available ? "Ready to pair" : "Connection needed");
        SetVisible(Adapters, available && _adapterChoices.Length > 0);
        SetVisible(ChooseAdapterButton, choose && !_scanning);
        SetVisible(RefreshAdapters, usbLost || !available && !choose);
        bool prepare = available && !listening && (stopped || _editingConnection || _autoPreparePending);
        SetVisible(StartButton, prepare);
        SetVisible(ExplicitPairButton, available && !prepare && !listening);
        SetVisible(NewQrButton, available && listening);
        SetVisible(FixConnectionButton, _bindingChanged && !usbLost);
        StartButton.Content = _editingConnection && !stopped ? "Apply connection" : "Start Receiver";
        bool canStart = available && !_closing && !_connectionBusy && !_connectionNeedsCleanup && !_scanning;
        StartButton.IsEnabled = ExplicitPairButton.IsEnabled = canStart;
        RefreshAdapters.IsEnabled = !_scanning && !_closing && !_connectionBusy;
    }

    private async Task LoadAdaptersAsync(bool networkChanged = false)
    {
        if (_closing || _connectionBusy || _connectionNeedsCleanup) return;
        int scan = ++_scanRevision;
        var initialScan = _startup?.Mark(StartupPoint.AdapterScanStarted) == true ? _startup : null;
        var preferences = _preferences;
        var selected = _selectedAdapter;
        bool showUsb = UsbSelected;
        _scanning = true;
        UpdateSetup();
        try
        {
            var result = await Task.Run(() =>
            {
                var (lan, usb, present) = ReceiverAdapter.EnumerateAvailable();
                initialScan?.Mark(StartupPoint.AdaptersEnumerated);
                return (lan, usb, present,
                    local: ReceiverAdapter.SelectAutomatic(lan, preferences.ForTransport(false), false),
                    wired: ReceiverAdapter.SelectAutomatic(usb, preferences.ForTransport(true), true));
            });
            if (_closing || scan != _scanRevision || _connectionBusy) return;
            _scanning = false;
            _scanned = true;
            _usbLinkPresent = result.present;
            _automaticLan = result.local;
            _automaticUsb = result.wired;
            var adapters = _editingConnection ? showUsb ? result.usb : result.lan : result.lan.Concat(result.usb).ToArray();
            var choice = _editingConnection ? adapters.FirstOrDefault(a => a == selected) ?? (showUsb ? result.wired : result.local)
                : _boundAdapter ?? result.local ?? result.wired;
            if (choice == null && adapters.Length == 1 && _editingConnection) choice = adapters[0];
            SetAdapterChoices(adapters, choice);
            if (_explicitlyStopped || _editingConnection && !networkChanged) return;
            if (result.local == null && result.wired == null && _receiver == null)
            {
                initialScan?.Preparation("no unambiguous eligible adapter; adapter selection may be required");
                return;
            }
            if (initialScan != null && preferences.Connection != null && (result.local != null || result.wired != null))
                initialScan.Mark(StartupPoint.RememberedAdapterValidated);
            bool pair = _pairAfterSelection && (ConnectionPanel.IsVisible || PairPanel.IsVisible);
            await QueuePaths(result.local, result.wired, pair, navigate: false);
        }
        catch (Exception ex) when (ex is NetworkInformationException or InvalidOperationException)
        {
            initialScan?.Failure("adapter-scan", ex);
            if (scan == _scanRevision && !_closing)
            {
                _scanning = false;
                _scanned = true;
                SetAdapterChoices([], null);
                SetText(SetupHint, "Windows could not list adapters. Check the connection and try again.");
            }
        }
    }

    private async void OnStart(object sender, RoutedEventArgs args) => await RequestConnection(pair: false);
    private async void OnPrepareAndPair(object sender, RoutedEventArgs args) => await RequestConnection(pair: true);

    private async Task RequestConnection(bool pair)
    {
        if (_closing || _connectionBusy || _connectionNeedsCleanup || _scanning) return;
        if (_selectedAdapter is not { } adapter)
        {
            SetText(SetupHint, "Choose an adapter before preparing Receiver.");
            return;
        }
        bool wired = adapter.Usb != null;
        var old = wired ? _usbAdapter : _lanAdapter;
        if (!ReceiverAdapter.SameBinding(old, adapter) && _receiver?.ActiveUsesUsb == wired &&
            !Confirm("Change connection?", "Applying this adapter will disconnect the current phone. Saved phones stay paired.", "Apply adapter")) return;
        _autoPreparePending = false;
        _explicitlyStopped = false;
        _applyingAdapter = adapter;
        try
        {
            await QueueConnection(adapter, pair);
            if (_testHostExecutable == null && !_closing && _receiver?.EndpointFor(wired) != null &&
                ReceiverAdapter.SameBinding(adapter, wired ? _usbAdapter : _lanAdapter) &&
                _preferences.ForTransport(wired) is { Automatic: true } preference)
            {
                _preferences = _preferences.Remember(preference with { Automatic = false }, manual: true);
                SavePreferences();
            }
        }
        finally { _applyingAdapter = null; }
    }

    private Task QueueConnection(ReceiverAdapter adapter, bool pair, bool navigate = true) => adapter.Usb == null
        ? QueuePaths(adapter, _usbAdapter ?? _automaticUsb, pair, navigate)
        : QueuePaths(_lanAdapter ?? _automaticLan, adapter, pair, navigate);

    private Task QueuePaths(ReceiverAdapter? lan, ReceiverAdapter? usb, bool pair, bool navigate)
    {
        _connectionWork = ChangePathsAsync(lan, usb, pair, navigate);
        return _connectionWork;
    }

    private async Task ChangePathsAsync(ReceiverAdapter? lan, ReceiverAdapter? usb, bool pair, bool navigate)
    {
        if (_closing || _connectionBusy || _explicitlyStopped) return;
        _connectionBusy = true;
        SetSetupActions(false);
        try
        {
            if (_receiver == null)
            {
                if ((lan ?? usb) is { } adapter) await StartReceiverAsync(adapter, lan, usb);
            }
            else await ApplyPathsAsync(_receiver, lan, usb);
            if (_closing || _receiver == null) return;
            bool pairPage = ConnectionPanel.IsVisible || PairPanel.IsVisible;
            if (navigate && (!pair || pairPage))
            {
                _editingConnection = false;
                ShowPage(ConnectionPanel);
            }
            if (pair && pairPage) MakeQr();
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or System.Net.Sockets.SocketException or NetworkInformationException)
        {
            RecordConnection("listener-update-failed", _boundAdapter, error: ex);
            SetText(DiagnosticStatus, "Could not update one connection. Check the adapter and try again.");
        }
        finally
        {
            _connectionBusy = false;
            if (!_closing)
            {
                SetSetupActions(true);
                Refresh();
                if (_networkRefreshPending)
                {
                    _networkRefreshPending = false;
                    OnNetworkAddressChanged(null, EventArgs.Empty);
                }
            }
        }
    }

    private async Task ApplyPathsAsync(RemoteReceiver receiver, ReceiverAdapter? lan, ReceiverAdapter? usb)
    {
        if (!ReceiverAdapter.SameBinding(_lanAdapter, lan) || receiver.EndpointFor(false) == null && lan != null ||
            lan == null && (_discovery != null || _wifiLatency != null))
            await ApplyPathAsync(receiver, lan, wired: false);
        if (!ReceiverAdapter.SameBinding(_usbAdapter, usb) || receiver.EndpointFor(true) == null && usb != null)
            await ApplyPathAsync(receiver, usb, wired: true);
        _boundAdapter = _lanAdapter ?? _usbAdapter;
        _bindingChanged = receiver.ListeningEndpoint == null;
    }

    private async Task ApplyPathAsync(RemoteReceiver receiver, ReceiverAdapter? adapter, bool wired)
    {
        if (wired) _usbAdapter = null; else _lanAdapter = null;
        try
        {
            await receiver.RemovePathAsync(wired);
            if (!wired)
            {
                if (_discovery is { } discovery) { await discovery.StopAsync(); _discovery = null; }
                if (_wifiLatency is { } wifi) { await wifi.DisposeAsync(); _wifiLatency = null; }
            }
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or System.Net.Sockets.SocketException)
        {
            RecordConnection("listener-retirement-pending", adapter, error: ex);
            SetText(DiagnosticStatus, $"The previous {(wired ? "USB" : "LAN")} listener is still stopping. Check this connection and try again.");
            return;
        }
        if (_closing || adapter == null) return;
        var remembered = _preferences.ForTransport(wired);
        bool manual = _applyingAdapter == adapter;
        try
        {
            // Validate the chosen device again after retiring any previous binding.
            string? identity = null;
            if (_testHostExecutable == null)
            {
                var status = await Task.Run(() =>
                {
                    if (!ReceiverAdapter.IsCurrent(adapter)) return (current: false, network: (string?)null);
                    if (wired) return (current: true, network: (string?)null);
                    var network = ReceiverAdapter.ReadNetworkId(adapter.Id);
                    bool allowed = manual || (remembered != null
                        ? network != null && network == remembered.NetworkId &&
                            (!remembered.Automatic || ReceiverNetworkIdentity.AllowsAutomaticListener(adapter.Id))
                        : ReceiverNetworkIdentity.AllowsAutomaticListener(adapter.Id));
                    return (current: allowed, network);
                });
                if (!status.current) return;
                identity = status.network;
            }
            if (_closing) return;
            if (_testHostExecutable != null) receiver.AddPath(adapter.Address, controlPort: 0, inputPort: 0);
            else await Task.Run(() => receiver.AddPath(adapter.Address, adapter.Usb, interfaceIndex: adapter.InterfaceIndex));
            if (_closing) return;
            if (wired) _usbAdapter = adapter;
            else
            {
                _lanAdapter = adapter;
                if (_testHostExecutable == null)
                {
                    _wifiLatency = new WifiLatencyController(adapter.Address);
                    _discovery = new ReceiverDiscovery(adapter.Address, receiver.EndpointFor(false)!.Port,
                        receiver.Fingerprint, Environment.MachineName, adapter.InterfaceIndex);
                }
            }
            RecordConnection("listening", adapter, receiver.EndpointFor(wired)?.Port);
            if (_testHostExecutable == null)
            {
                _preferences = _preferences.Remember(new(wired, adapter.Id, identity, adapter.Address.IsIPv6LinkLocal,
                    Automatic: !manual && (remembered?.Automatic ?? true)), manual);
                SavePreferences();
            }
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or NetworkInformationException)
        {
            RecordConnection("bind-listener-failed", adapter, error: ex);
            SetText(DiagnosticStatus, $"Could not listen on {adapter.Name}. Check this adapter and try again.");
        }
    }

    private void RefreshLostPath() => OnNetworkAddressChanged(null, EventArgs.Empty);

    private async Task StartReceiverAsync(ReceiverAdapter adapter, ReceiverAdapter? lan, ReceiverAdapter? usb)
    {
        var startup = _connectionAttempt == 0 && _autoPreparePending ? _startup : null;
        startup?.Mark(StartupPoint.AutomaticPreparationStarted);
        startup?.Preparation("in progress");
        ++_connectionAttempt;
        RecordConnection("prepare", adapter);
        string stage = "package";
        string previousStatus = Status.Text, previousHint = StatusHint.Text;
        SetText(Status, "Preparing Receiver");
        SetText(StatusHint, "Starting the selected connection and checking the virtual controller.");
        _startingOutput = true;
        try
        {
            var prepared = await Task.Run(() =>
            {
                var oldApps = Process.GetProcessesByName("DriveBench.App");
                foreach (var app in oldApps) app.Dispose();
                if (oldApps.Length > 0) return null;
                if (!File.Exists(HostExecutable)) throw new IOException("Extract the full portable package.");
                startup?.Mark(StartupPoint.PackageChecked);
                stage = "open-trust";
                if (_testHostExecutable != null) return new RemoteReceiver(_output);
                var trust = TrustedDeviceStore.OpenUserStore();
                startup?.Mark(StartupPoint.TrustStoreOpened);
                stage = "prepare-certificate";
                try
                {
                    var receiver = new RemoteReceiver(_output, trust, _admissionTrace);
                    startup?.Mark(StartupPoint.CertificatePrepared);
                    return receiver;
                }
                catch { trust.Dispose(); throw; }
            });
            if (prepared == null)
            {
                startup?.Preparation("blocked by older DriveBench test application");
                if (!_closing)
                {
                    SetText(Status, previousStatus);
                    SetText(StatusHint, previousHint);
                    SetText(SetupHint, "Close the older DriveBench PC test application, then try again.");
                }
                return;
            }
            _receiver = prepared;
            prepared.ConnectionPathLost += RefreshLostPath;
            if (_closing) return;
            stage = "bind-listener";
            await ApplyPathsAsync(prepared, lan, usb);
            if (_closing) return;
            if (prepared.ListeningEndpoint == null) throw new IOException("No selected adapter was available for its listener");
            startup?.Mark(StartupPoint.ListenerReady);
            _recordingConnectionStarted = _recording.ActiveDirectory != null;
            _autoPreparePending = false;
            _explicitlyStopped = false;
            if (_closing) return;
            _recovery.TryBeginManual();
            _timer.Start();
            UpdateStopAction(true);
            Refresh();
            try
            {
                await ReplaceController(trigger: "startup", startup: startup);
                if (startup?.Reached(StartupPoint.ControllerNeutralReady) == true)
                    startup.Preparation("listener and controller ready");
            }
            catch (OperationCanceledException) when (_closing) { }
            catch (Exception)
            {
                startup?.Preparation("listener ready; initial controller startup failed");
                // Replacement retains the failure and the bounded policy can retry.
            }
            finally { _recovery.Complete(); }
        }
        catch (Exception ex)
        {
            startup?.Failure(stage, ex);
            startup?.Preparation("failed");
            RecordConnection($"failed/{stage}", adapter, error: ex);
            _timer.Stop();
            var errors = new List<string>();
            _startupCleanup = StopNetworkAsync(errors);
            await _startupCleanup;
            _connectionNeedsCleanup = errors.Count != 0;
            if (!_closing)
            {
                SetText(Status, "Couldn’t prepare Receiver");
                SetText(StatusHint, errors.Count == 0 ? "Check your selected connection and try again." : "Close Receiver to finish cleaning up the connection.");
                SetText(SetupHint, ex is IOException && !File.Exists(HostExecutable)
                    ? "Extract the complete portable ZIP and open DriveBench.exe from that folder."
                    : "Open Diagnostics for troubleshooting.");
                SetText(DiagnosticStatus, stage switch
                {
                    "package" => "Extract the full portable package, then reopen DriveBench.exe.",
                    "open-trust" or "prepare-certificate" => "Saved pairing could not be opened. Check the Windows user and close other Receiver instances.",
                    "bind-listener" => "Couldn’t listen on this address. Check that the selected connection is still available and close other Receiver instances.",
                    _ => "Connection preparation failed. Export details from Diagnostics."
                });
            }
        }
        finally
        {
            if (_closing) startup?.Preparation("closed during preparation");
            startup?.Mark(StartupPoint.AutomaticPreparationFinished);
            _startingOutput = false;
            if (!_closing && RestartButton != null) RestartButton.IsEnabled = _receiver != null;
        }
    }

    private void SetSetupActions(bool enabled)
    {
        TransportPicker.IsEnabled = Adapters.IsEnabled = RefreshAdapters.IsEnabled = ChooseAdapterButton.IsEnabled = enabled;
        StartButton.IsEnabled = ExplicitPairButton.IsEnabled = enabled && !_connectionNeedsCleanup && _selectedAdapter != null;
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
        StopButton.Content = _receiver == null ? "Start Receiver" : "Stop Receiver";
    }

    private async void OnStopReceiver(object sender, RoutedEventArgs args)
    {
        if (_closing || _connectionBusy || _connectionNeedsCleanup) return;
        if (_receiver == null)
        {
            OnShowConnection(sender, args);
            if (_selectedAdapter != null) await RequestConnection(pair: false);
            else { _explicitlyStopped = false; await LoadAdaptersAsync(); }
            return;
        }
        if (_receiver.View.Connected && !Confirm("Stop the receiver?",
            "The phone will disconnect and controls will be released. Saved pairing is kept.", "Stop receiver", destructive: true)) return;
        _connectionWork = StopByRequestAsync();
        await _connectionWork;
    }

    private async Task StopByRequestAsync()
    {
        _connectionBusy = _explicitlyStopped = true;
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
            if (!_closing) { SetSetupActions(true); UpdateSetup(); }
        }
    }

    private async Task<bool> RetireConnectionAsync()
    {
        _stopping = true;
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
                SetText(DiagnosticStatus, string.Join(" ", errors));
                _connectionNeedsCleanup = true;
                return false;
            }
            RecordConnection("retired", _boundAdapter);
            _boundAdapter = _lanAdapter = _usbAdapter = null;
            return true;
        }
        finally { _stopping = false; }
    }

    private void SavePreferences()
    {
        if (_testHostExecutable != null) return;
        try { _preferences.SaveIfChanged(ref _persistedPreferences); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { SetText(DiagnosticStatus, "Couldn’t save your Receiver preferences."); }
    }
}
