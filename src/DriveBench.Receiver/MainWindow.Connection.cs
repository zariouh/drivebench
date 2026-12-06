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
    private ReceiverAdapter? _boundAdapter;
    private Task _connectionWork = Task.CompletedTask;
    private bool _connectionBusy, _stopping, _editingConnection, _explicitlyStopped;
    private int _networkUpdateQueued, _scanRevision;
    private bool _bindingChanged, _connectionNeedsCleanup;
    private int _networkRevision;
    private bool _autoPreparePending;

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        Loaded -= OnLoaded;
        FitWorkArea();
        // Only a validated preference from an earlier run can auto-start.
        _autoPreparePending = _preferences.Connection != null;
        await LoadAdaptersAsync(prepareRemembered: _autoPreparePending);
    }

    private async void OnTransportChanged(object sender, RoutedEventArgs args)
    {
        if (_tracksConnection && IsLoaded && !_connectionBusy)
        {
            _autoPreparePending = false;
            await LoadAdaptersAsync();
        }
    }

    private async void OnRefreshAdapters(object sender, RoutedEventArgs args) =>
        await LoadAdaptersAsync(prepareRemembered: _autoPreparePending && !_editingConnection);

    private void OnNetworkAddressChanged(object? sender, EventArgs args)
    {
        Interlocked.Increment(ref _networkRevision);
        if (Interlocked.Exchange(ref _networkUpdateQueued, 1) != 0) return;
        Dispatcher.InvokeAsync(async () =>
        {
            int processed = Volatile.Read(ref _networkRevision);
            try
            {
                if (_closing || _connectionBusy) return;
                if (_boundAdapter is { } binding)
                {
                    try
                    {
                        var remembered = _preferences.Connection;
                        bool current = await Task.Run(() => ReceiverAdapter.Enumerate(binding.Usb != null).Candidates.Contains(binding) &&
                            (binding.Usb != null || remembered?.NetworkId == null || ReceiverAdapter.ReadNetworkId(binding.Id) == remembered.NetworkId));
                        if (!_closing && ReferenceEquals(_boundAdapter, binding)) { _bindingChanged = !current; Refresh(); }
                    }
                    catch (NetworkInformationException) { }
                }
                if (_receiver == null || _editingConnection) await LoadAdaptersAsync(prepareRemembered: _autoPreparePending && !_editingConnection);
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
    private int _adapterIndex;

    private void SetAdapterChoices(ReceiverAdapter[] choices, ReceiverAdapter? selected)
    {
        _adapterChoices = choices;
        _selectedAdapter = selected;
        if (selected != null) _adapterIndex = Array.IndexOf(choices, selected);
        SetVisible(Adapters, choices.Length > 1 || choices.Length == 1 && (selected == null || _editingConnection));
        Adapters.Content = selected == null ? "Choose an adapter" : "Change adapter";
        bool start = selected != null && !_closing && !_connectionBusy && !_connectionNeedsCleanup;
        StartButton.IsEnabled = ExplicitPairButton.IsEnabled = start;
        if (AdapterPanel.IsVisible) DisplayAdapter();
    }

    private void DisplayAdapter()
    {
        _adapterIndex = Math.Clamp(_adapterIndex, 0, Math.Max(0, _adapterChoices.Length - 1));
        var adapter = _adapterChoices.ElementAtOrDefault(_adapterIndex);
        SetText(AdapterName, adapter?.Name ?? "No adapter is available");
        SetText(AdapterAddress, adapter == null ? "" : adapter.Address.ToString());
        SetText(AdapterCount, adapter == null ? "" : $"Adapter {_adapterIndex + 1} of {_adapterChoices.Length}");
        UseAdapter.IsEnabled = adapter != null;
        PreviousAdapter.IsEnabled = _adapterIndex > 0;
        NextAdapter.IsEnabled = _adapterIndex + 1 < _adapterChoices.Length;
        SetVisible(PreviousAdapter, _adapterChoices.Length > 1);
        SetVisible(NextAdapter, _adapterChoices.Length > 1);
    }

    private void OnShowAdapters(object sender, RoutedEventArgs args)
    {
        DisplayAdapter();
        ShowPage(AdapterPanel);
        UseAdapter.Focus();
    }
    private void OnPreviousAdapter(object sender, RoutedEventArgs args) { _adapterIndex--; DisplayAdapter(); }
    private void OnNextAdapter(object sender, RoutedEventArgs args) { _adapterIndex++; DisplayAdapter(); }
    private void OnUseAdapter(object sender, RoutedEventArgs args)
    {
        if (_adapterChoices.ElementAtOrDefault(_adapterIndex) is not { } adapter) return;
        SetAdapterChoices(_adapterChoices, adapter);
        SetText(SetupHint, _editingConnection ? "The selected adapter is available." : "Scan a pairing code in DriveBench on Android.");
        ShowPage(ConnectionPanel);
        (ExplicitPairButton.IsVisible ? ExplicitPairButton : StartButton).Focus();
    }

    private async Task LoadAdaptersAsync(bool prepareRemembered = false)
    {
        if (_closing || _connectionBusy || _connectionNeedsCleanup) return;
        int scan = ++_scanRevision;
        bool usb = UsbSelected;
        var saved = _preferences.Connection;
        var selected = _selectedAdapter;
        StartButton.IsEnabled = ExplicitPairButton.IsEnabled = false;
        SetText(SetupHint, "Checking available connections…");
        try
        {
            var result = await Task.Run(() =>
            {
                var (adapters, present) = ReceiverAdapter.Enumerate(usb);
                var remembered = saved?.Usb == usb && prepareRemembered ? ReceiverAdapter.SelectRemembered(adapters, saved) : null;
                return (adapters, present, remembered);
            });
            if (_closing || scan != _scanRevision || _connectionBusy) return;
            ReceiverAdapter? choice = result.remembered ?? result.adapters.FirstOrDefault(a => a == selected);
            if (choice == null && result.adapters.Length == 1 && (!prepareRemembered || saved == null))
                choice = result.adapters[0];
            SetAdapterChoices(result.adapters, choice);
            SetVisible(ExplicitPairButton, !_editingConnection && !_explicitlyStopped);
            StartButton.Content = _editingConnection ? "Apply connection" : "Prepare Receiver";
            StartButton.IsEnabled = ExplicitPairButton.IsEnabled = choice != null;
            SetText(TransportLabel, usb ? "DIRECT USB" : "LOCAL NETWORK");
            if (_receiver == null || _editingConnection)
            {
                ApplyStatusTone(StatusTone.Neutral);
                SetText(Status, _editingConnection ? "Connection settings" : _explicitlyStopped ? "Receiver stopped" :
                    usb ? "Connect over USB" : "Connect your phone");
                SetText(StatusHint, usb ? "Use a data cable and enable USB tethering."
                    : "Connect both devices to the same network.");
            }
            string hint = result.adapters.Length == 0
                ? usb ? result.present
                    ? "USB adapter detected. Waiting for a usable tethering address."
                    : "Connect a USB data cable and enable USB tethering on your phone."
                    : "Windows has no suitable local network adapter. Connect using Wi-Fi or Ethernet, then check again."
                : prepareRemembered && saved != null && result.remembered == null
                    ? "The remembered connection could not be verified. Select the intended adapter to continue."
                    : choice == null ? "Choose the adapter connected to the phone’s network."
                    : _editingConnection || _explicitlyStopped ? "The selected adapter is available." : "Scan a pairing code in DriveBench on Android.";
            SetText(SetupHint, hint);
            if (prepareRemembered && result.remembered is { } adapter && !_explicitlyStopped)
                await QueueConnection(adapter, pair: false, navigate: false);
        }
        catch (Exception ex) when (ex is NetworkInformationException or InvalidOperationException)
        {
            if (scan == _scanRevision && !_closing)
            {
                SetAdapterChoices([], null);
                SetText(SetupHint, "Windows could not list adapters. Check the connection and try again.");
            }
        }
    }

    private async void OnStart(object sender, RoutedEventArgs args) => await RequestConnection(pair: false);
    private async void OnPrepareAndPair(object sender, RoutedEventArgs args) => await RequestConnection(pair: true);

    private async Task RequestConnection(bool pair)
    {
        if (_closing || _connectionBusy || _connectionNeedsCleanup) return;
        if (_selectedAdapter is not { } adapter)
        {
            SetText(SetupHint, "Choose an adapter before preparing Receiver.");
            return;
        }
        if (_receiver != null && _boundAdapter != adapter &&
            !Confirm("Change connection?", "Applying this connection will disconnect the current phone and close any pairing code. Saved phones stay paired.", "Apply connection")) return;
        _autoPreparePending = false;
        await QueueConnection(adapter, pair);
    }

    private Task QueueConnection(ReceiverAdapter adapter, bool pair, bool navigate = true)
    {
        _connectionWork = ChangeConnectionAsync(adapter, pair, navigate);
        return _connectionWork;
    }

    private async Task ChangeConnectionAsync(ReceiverAdapter adapter, bool pair, bool navigate)
    {
        if (_closing || _connectionBusy) return;
        _connectionBusy = true;
        SetSetupActions(false);
        try
        {
            if (_receiver != null && (_boundAdapter != adapter || _receiver.UsbLost))
            {
                if (!await RetireConnectionAsync()) return;
            }
            if (_receiver == null) await StartReceiverAsync(adapter);
            if (_closing || _receiver == null) return;
            if (navigate)
            {
                _editingConnection = false;
                ShowPage(ConnectionPanel);
            }
            if (pair) MakeQr();
        }
        finally
        {
            _connectionBusy = false;
            if (!_closing)
            {
                SetSetupActions(true);
                Refresh();
            }
        }
    }

    private async Task StartReceiverAsync(ReceiverAdapter adapter)
    {
        var oldApps = Process.GetProcessesByName("DriveBench.App");
        if (oldApps.Length > 0)
        {
            foreach (var app in oldApps) app.Dispose();
            SetText(SetupHint, "Close the older DriveBench PC test application, then try again.");
            return;
        }
        SetText(Status, "Preparing Receiver");
        SetText(StatusHint, "Starting the selected connection and checking the virtual controller.");
        _startingOutput = true;
        try
        {
            _address = adapter.Address;
            if (!File.Exists(HostExecutable)) throw new IOException("Extract the full portable package.");
            var prepared = await Task.Run(() =>
            {
                if (_testHostExecutable != null) return new RemoteReceiver(_output);
                var trust = TrustedDeviceStore.OpenUserStore();
                try { return new RemoteReceiver(_output, trust, _admissionTrace); }
                catch { trust.Dispose(); throw; }
            });
            _receiver = prepared;
            if (_closing) return;
            if (_testHostExecutable != null) _receiver.Start(adapter.Address, 0, 0);
            else _receiver.Start(adapter.Address, usb: adapter.Usb);
            _recordingConnectionStarted = _recording.ActiveDirectory != null;
            _boundAdapter = adapter;
            _bindingChanged = false;
            _autoPreparePending = false;
            _explicitlyStopped = false;
            if (adapter.Usb == null && _testHostExecutable == null)
            {
                _wifiLatency = new WifiLatencyController(adapter.Address);
                _discovery = new ReceiverDiscovery(adapter.Address, _receiver.ControlPort, _receiver.Fingerprint, Environment.MachineName);
            }
            if (_testHostExecutable == null)
            {
                _preferences = _preferences with { Connection = new(adapter.Usb != null, adapter.Id,
                    adapter.Usb == null ? await Task.Run(() => ReceiverAdapter.ReadNetworkId(adapter.Id)) : null, adapter.Address.IsIPv6LinkLocal) };
                SavePreferences();
            }
            if (_closing) return;
            _recovery.TryBeginManual();
            _timer.Start();
            StopButton.IsEnabled = true;
            StopButton.Content = "Stop Receiver";
            Refresh();
            try { await ReplaceController(trigger: "startup"); }
            catch (OperationCanceledException) when (_closing) { }
            catch (Exception) { /* Replacement retains the failure and the bounded policy can retry. */ }
            finally { _recovery.Complete(); }
        }
        catch (Exception ex)
        {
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
                    : "Review Help & diagnostics for troubleshooting.");
                SetText(DiagnosticStatus, $"Connection setup failed ({ex.GetType().Name}).");
            }
        }
        finally
        {
            _startingOutput = false;
            if (!_closing) RestartButton.IsEnabled = _receiver != null;
        }
    }

    private void SetSetupActions(bool enabled)
    {
        TransportPicker.IsEnabled = Adapters.IsEnabled = RefreshAdapters.IsEnabled = enabled;
        StartButton.IsEnabled = ExplicitPairButton.IsEnabled = enabled && !_connectionNeedsCleanup && _selectedAdapter != null;
        RecordingButton.IsEnabled = enabled && !_recordingRestart && !_connectionNeedsCleanup;
        StopButton.IsEnabled = enabled && !_connectionNeedsCleanup;
        StopButton.Content = _receiver == null ? "Start Receiver" : "Stop Receiver";
    }

    private async void OnStopReceiver(object sender, RoutedEventArgs args)
    {
        if (_closing || _connectionBusy || _connectionNeedsCleanup) return;
        if (_receiver == null) { OnConnectionSettings(sender, args); return; }
        if (_receiver.View.Connected && !Confirm("Stop Receiver?", "Stop listening and disconnect the phone? Saved pairing will be retained.", "Stop Receiver")) return;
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
                PlaceConnectionHeading(SetupPanel);
                SetVisible(DisconnectButton, false);
                ShowPage(ConnectionPanel);
                SetText(Status, "Receiver stopped");
                SetText(StatusHint, "Prepare Receiver when you want this PC to listen again.");
                SetText(SetupHint, "Saved pairing will still be available.");
            }
        }
        finally
        {
            _connectionBusy = false;
            if (!_closing) SetSetupActions(true);
        }
    }

    private async Task<bool> RetireConnectionAsync()
    {
        _stopping = true;
        _timer.Stop();
        _receiver?.CancelPairing(_qrUntil);
        ClearPairingVisual();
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
                SetText(HelpControllerStatus, "Controller status unavailable during cleanup");
                SetText(DiagnosticStatus, string.Join(" ", errors));
                _connectionNeedsCleanup = true;
                return false;
            }
            _boundAdapter = null;
            return true;
        }
        finally { _stopping = false; }
    }

    private void SavePreferences()
    {
        if (_testHostExecutable != null) return;
        try { _preferences.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { SetText(DiagnosticStatus, "Couldn’t save your Receiver preferences."); }
    }
}
