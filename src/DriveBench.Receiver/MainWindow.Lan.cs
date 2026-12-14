using System.Net.NetworkInformation;
using System.Windows;
using DriveBench.Transport;

namespace DriveBench.Receiver;

public partial class MainWindow
{
    private IDisposable? _lanNetworkEvents;
    private bool _networkRecheck, _preferLanAfterDisconnect, _lanRetryQueued;
    private int _lanRetries;
    private string _lanSharingReport = "", _lastLanWlanReport = "";
    private readonly Queue<string> _lanInternetEvents = new();
    private Task<bool>? _lanDiscoveryRetirement;
    private Task? _wifiRequestRetirement;
    private bool LanDiscoveryDeferred => _lanDiscoveryRetirement is { IsCompletedSuccessfully: false } ||
        _lanDiscoveryRetirement is { IsCompletedSuccessfully: true, Result: false };
    private bool WifiRequestDeferred => _wifiRequestRetirement is { IsCompletedSuccessfully: false };
    private LanPreferences LanSettings => _preferences.Lan ?? new();

    private async Task ObserveLanNetworksAsync()
    {
        var observer = await Task.Run(() => ReceiverNetworkIdentity.Observe(
            () => OnNetworkAddressChanged(null, EventArgs.Empty), internet =>
            {
                lock (_lanInternetEvents)
                {
                    if (_lanInternetEvents.Count == 12) _lanInternetEvents.Dequeue();
                    _lanInternetEvents.Enqueue($"{DateTimeOffset.UtcNow:O} NLM profile internet={internet}");
                }
            }));
        if (_closing || _closed)
        {
            if (observer != null) await Task.Run(observer.Dispose);
        }
        else _lanNetworkEvents = observer;
    }

    private void RecheckNetworkAfterWork()
    {
        if (!_networkRecheck || _closing) return;
        _networkRecheck = false;
        QueueNetworkUpdate();
    }

    private async Task RecheckSettlingLanAsync()
    {
        if (_lanRetryQueued || _lanRetries >= 3 || _closing || _explicitlyStopped) return;
        _lanRetryQueued = true;
        try
        {
            // Bounded retries handle address/profile notifications emitted before DHCP settles.
            await Task.Delay(TimeSpan.FromMilliseconds(250 * (1 << _lanRetries++)), _lifetime.Token);
            if (!_closing && !_explicitlyStopped && !UsbSelected) QueueNetworkUpdate();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally { _lanRetryQueued = false; }
    }

    private async Task LoadLanAdaptersAsync(bool prepareRemembered, bool networkEvent = false, bool showProgress = false)
    {
        if (_closing || _connectionBusy || _connectionNeedsCleanup || UsbSelected) return;
        var scan = ++_scanRevision;
        int revision = Volatile.Read(ref _networkRevision);
        var startup = _startup?.Mark(StartupPoint.AdapterScanStarted) == true ? _startup : null;
        var saved = _preferences.Connection;
        var settings = LanSettings;
        var bound = _boundAdapter;
        BeginAdapterScan(showProgress);

        try
        {
            var result = await Task.Run(ReceiverAdapter.ScanLan);
            startup?.Mark(StartupPoint.AdaptersEnumerated);
            if (_closing || UsbSelected || scan != _scanRevision || _connectionBusy) return;
            if (revision != Volatile.Read(ref _networkRevision))
            {
                _scanning = false;
                QueueNetworkUpdate();
                return;
            }
            _usbLinkPresent = false;
            _lanSharingReport = result.SharingReport;
            var adapters = result.Candidates;
            var selection = ReceiverLanSelection.Choose(adapters, saved, settings, requireAuthorization: false, out string selectionReason);
            var automatic = ReceiverLanSelection.Choose(adapters, saved, settings, requireAuthorization: true, out string automaticReason);
            var current = bound?.Lan == null ? null : adapters.FirstOrDefault(a => ReceiverLanSelection.SameEndpoint(a, bound));
            string? loss = null;
            bool snapshotPending = false;
            if (bound?.Lan != null)
            {
                bool localUnavailable = result.Unavailable.Contains(bound.Id);
                loss = ReceiverLanSelection.BindingLoss(bound, current, localUnavailable,
                    current != null && ReceiverLanSelection.Authorized(current, saved, settings));
                snapshotPending = loss == null && ReceiverLanSelection.AdmissionUncertain(bound, current, localUnavailable);
                UpdateLanAdmission(snapshotPending || loss != null, bound, snapshotPending ?
                    localUnavailable ? "local-snapshot-unavailable" :
                    bound.Lan.Kind == LanAdapterKind.Hotspot && current?.Lan?.Kind != LanAdapterKind.Hotspot
                        ? "hotspot-role-unconfirmed" : "network-identity-unconfirmed" : loss);
            }
            bool invalid = loss != null;
            bool preferHotspot = !invalid && !snapshotPending && automatic?.Lan?.Kind == LanAdapterKind.Hotspot &&
                bound?.Lan is { Kind: not LanAdapterKind.Hotspot } && !ReceiverLanSelection.SameEndpoint(automatic, bound);
            bool mayFollow = !_editingConnection && !_explicitlyStopped;
            // A different ordinary physical adapter needs established intent. In particular,
            // loss of the Wi-Fi adapter must not silently move the listener to Ethernet.
            if (automatic?.Lan is { Kind: not LanAdapterKind.Hotspot } && settings.ManualAdapterId == null)
            {
                string? affinity = settings.Ordinary?.AdapterId ?? (saved is { Usb: false } ? saved.AdapterId : null);
                if (affinity != null && !ReceiverLanSelection.SameId(automatic.Id, affinity))
                {
                    automatic = null;
                    automaticReason = "other interface requires confirmation";
                }
            }
            _lanSharingReport = $"{result.SharingReport}; selection={selectionReason}; automatic={automaticReason}";
            var hint = _receiver != null || !mayFollow ? null : selection == null && adapters.Length > 0
                ? selectionReason switch
                {
                    "one interface has several distinct subnets" => "This adapter serves several local networks. Choose the address on your phone’s network.",
                    "saved override unavailable" => "The saved adapter override is unavailable. Choose Automatic adapter selection to use another connection.",
                    "multiple eligible interfaces" => "Several separate networks can host Receiver. Choose the network your phone is using.",
                    _ => "Windows could not confirm a usable local address. Check the connection or choose an adapter."
                }
                : _autoPreparePending && automatic == null && selection != null
                    ? "Confirm the selected Wi-Fi / LAN connection to prepare Receiver." : null;
            _confirmationNeeded = selection != null && automatic == null;
            CompleteAdapterScan(hint);
            SetAdapterChoices(adapters, !invalid && !_editingConnection ? current ?? bound ?? selection : selection);

            if (snapshotPending && !invalid && mayFollow) _ = RecheckSettlingLanAsync();
            if ((invalid || preferHotspot && mayFollow) && _receiver != null)
            {
                var retiring = RetireLanForReasonAsync(onlyIdle: !invalid, cause: loss ?? "hotspot-preferred");
                _connectionWork = retiring;
                if (await retiring)
                {
                    // Read a fresh snapshot after worker and discovery retirement, even
                    // when the same address is being reused by the next network.
                    _editingConnection = false;
                    _autoPreparePending = !_explicitlyStopped;
                    _networkRecheck = true;
                    RecheckNetworkAfterWork();
                }
                else if (!invalid && !_connectionNeedsCleanup)
                    _preferLanAfterDisconnect = true;
                return;
            }

            if (_receiver != null) return;
            if (mayFollow && _pairAfterSelection && ConnectionPanel.IsVisible && selection != null)
            {
                _pairAfterSelection = false;
                await RequestConnection(pair: true);
            }
            else if (mayFollow && (prepareRemembered || _autoPreparePending) && automatic != null)
            {
                if (_connectionAttempt == 0) startup?.Mark(StartupPoint.RememberedAdapterValidated);
                await QueueConnection(automatic, pair: false, navigate: false);
            }
            else if (mayFollow && _autoPreparePending)
            {
                startup?.Preparation("waiting for an authorized LAN binding");
                _ = RecheckSettlingLanAsync();
            }
        }
        catch (Exception ex) when (ex is NetworkInformationException or InvalidOperationException)
        {
            startup?.Failure("lan-scan", ex);
            if (!_closing && scan == _scanRevision)
            {
                CompleteAdapterScan("Windows could not verify the local network. Check the connection and try again.");
                RecordConnection("lan-scan-failed", _boundAdapter, error: ex);
                if (_boundAdapter is { Lan: not null } currentBinding)
                    UpdateLanAdmission(true, currentBinding, "local-snapshot-unavailable");
                if (_receiver != null && !_editingConnection) Refresh();
                else UpdateSetup();
                if (_autoPreparePending || networkEvent) _ = RecheckSettlingLanAsync();
            }
        }
    }

    private void UpdateLanAdmission(bool suspended, ReceiverAdapter bound, string? cause)
    {
        if (_receiver?.SetLanAdmissionSuspended(suspended) != true) return;
        RecordConnection(suspended ? $"lan-admission-suspended/{cause}" : "lan-admission-restored", bound);
        if (!suspended || _pairText == null) return;
        ClearPairingVisual();
        if (PairPanel.IsVisible) InvalidatePairingPresentation(expired: false, canRenew: false);
    }

    private async Task<bool> RetireLanForChangeAsync(bool onlyIdle) =>
        await RetireLanForReasonAsync(onlyIdle, "adapter-change");

    private async Task<bool> RetireLanForReasonAsync(bool onlyIdle, string cause)
    {
        if (_receiver is not { } receiver || !receiver.TryRetireBinding(onlyIdle, out var retirement))
            return false;
        _preferLanAfterDisconnect = false;
        bool wasBusy = _connectionBusy;
        _connectionBusy = _stopping = true;
        _previewTimer.Stop();
        SetSetupActions(false);
        ClearPairingVisual();
        if (PairPanel.IsVisible) InvalidatePairingPresentation(expired: false, canRenew: false);
        RecordConnection($"lan-retiring/{cause}", _boundAdapter);
        try
        {
            var discovery = _discovery;
            if (discovery != null)
            {
                RecordConnection("lan-discovery-withdrawal-started", _boundAdapter);
                _lanDiscoveryRetirement = discovery.Retirement;
                _ = ResumeLanAdvertisementAfterRetirementAsync(_lanDiscoveryRetirement);
            }
            _discovery = null;
            var wifi = _wifiLatency;
            Task? releaseWifi = wifi?.DisposeAsync().AsTask();
            await retirement;
            _receiver = null;
            _offlineState = null;
            _boundAdapter = null;
            _address = null;
            await _identityDiscoveryCleanup;
            if (wifi != null)
            {
                await releaseWifi!;
                _lastLanWlanReport = wifi.Report;
                _wifiLatency = null;
                _wifiRequestRetirement = wifi.Completion;
            }
            // A Host operation already in progress owns the slot until it completes.
            // No new Host is started here, and a healthy installed Host remains the owner.
            await _controllerGate.WaitAsync();
            _controllerGate.Release();
            RecordConnection("lan-retired", null);
            return true;
        }
        catch (Exception ex)
        {
            _connectionNeedsCleanup = true;
            RecordConnection("lan-retirement-incomplete", _boundAdapter, error: ex);
            _connectionProblem = "The previous connection is still retiring. Close Receiver to finish cleanup.";
            ShowToast(ToastTone.Warning, "Connection cleanup pending", _connectionProblem, "cleanup-pending");
            return false;
        }
        finally
        {
            _connectionBusy = wasBusy;
            _stopping = false;
            if (!_closing && !wasBusy)
            {
                SetSetupActions(true);
                SetVisible(SetupPanel, true);
                SetVisible(SessionPanel, false);
                SetVisible(DisconnectButton, false);
                UpdateSetup();
                RefreshOffline();
            }
        }
    }
    private async Task ResumeLanAdvertisementAfterRetirementAsync(Task<bool> retirement)
    {
        try
        {
            if (!await retirement || _closing || _stopping || _explicitlyStopped ||
                !ReferenceEquals(retirement, _lanDiscoveryRetirement) || _discovery != null ||
                _receiver?.ListeningEndpoint == null || _boundAdapter?.Lan is not { } lan) return;
            _discovery = new ReceiverDiscovery(_boundAdapter.Address, _receiver.ControlPort, _receiver.Fingerprint,
                Environment.MachineName, lan.Index, _boundAdapter.Id);
            RecordConnection("lan-discovery-registration-started", _boundAdapter);
            Refresh();
        }
        catch (Exception ex)
        {
            if (!_closing) RecordConnection("lan-discovery-retirement-unconfirmed", _boundAdapter, error: ex);
        }
    }

}
