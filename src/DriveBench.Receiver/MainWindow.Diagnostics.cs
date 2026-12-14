using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Windows;
using DriveBench.Core;
using DriveBench.Transport;
using Microsoft.Win32;

namespace DriveBench.Receiver;

public partial class MainWindow
{
    private readonly ReceiverRecording _recording;
    private readonly Queue<string> _controllerHistory = new();
    private bool _recordingRestart, _recordingConnectionStarted;
    private int _recordingHostCount;
    private string? _recordingDestination;

    private void InitDiagnostics()
    {
        bool active = _recording.ActiveDirectory != null;
        SetVisible(RecordingIndicator, active);
        RecordingButton.Content = active ? "Stop and save" : "Start recording";
        SetText(RecordingStatus, active ? "Recording is on. Stop and save to finish the Windows timing files."
            : "Recording is off. Capture compact Windows timing for a troubleshooting session.");
    }

    private Task<string>? _buildDetails;

    private Task<string> GetBuildDetailsAsync() => _buildDetails ??= Task.Run(() =>
    {
        string host = Path.Combine(AppContext.BaseDirectory, "DriveBench.Host.exe");
        string hostVersion;
        try { hostVersion = File.Exists(host) ? FileVersionInfo.GetVersionInfo(host).FileVersion ?? "Unknown" : "Unavailable"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        { hostVersion = "Unavailable"; }
        return $"Receiver {RemoteReceiver.Version} · Host {hostVersion}\n{WindowsExecutionProfile.Runtime}\n" +
            $"Source {WindowsExecutionProfile.Source}\n{(LatencyTrace.MinimalBuild ? "Minimal diagnostics" : "Full diagnostics")}";
    });

    private async void OnCopyBuild(object sender, RoutedEventArgs e)
    {
        string build = await GetBuildDetailsAsync();
        if (_closing) return;
        try { System.Windows.Clipboard.SetText(build); ShowToast(ToastTone.Success, "Build information copied"); }
        catch (System.Runtime.InteropServices.ExternalException) { ShowToast(ToastTone.Warning, "Windows clipboard is busy", "Try again."); }
    }

    private void OnRecording(object sender, RoutedEventArgs e)
    {
        if (_closing || _connectionBusy || _recordingRestart) return;
        bool stop = _recording.ActiveDirectory != null;
        bool connected = _receiver?.View.Connected == true;
        string reason = stop ? "Receiver must restart to finish and save the timing files." :
            "Receiver must restart to enable compact Windows timing.";
        string effect = connected ? " The phone will disconnect. Reconnect it from DriveBench on Android when Receiver is ready." :
            " Saved pairing and connection settings will be retained.";
        if (!Confirm(stop ? "Stop and save timing?" : "Restart to record timing?", reason + effect,
            stop ? "Stop, save and restart" : "Restart and record")) return;
        try
        {
            if (!stop) _recordingDestination = ReceiverRecording.CreateDestination();
            _ = ReceiverRecording.CreateRelaunch(_recordingDestination, null, null);
            _recordingRestart = true;
            RecordingButton.IsEnabled = false;
            SetText(RecordingStatus, "Closing the current connection before restarting Receiver…");
            Close();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { ShowToast(ToastTone.Error, "Couldn’t prepare the restart", "Check the portable package and recordings folder."); }
    }

    private async Task<bool> RestartAfterCleanup(bool errors)
    {
        string? saved = _recording.ActiveDirectory;
        string? result = saved == null ? null : await Task.Run(() => ReceiverRecording.DescribeExport(saved,
            Environment.ProcessId, _recordingHostCount, _recordingConnectionStarted, errors));
        try
        {
            using var child = Process.Start(ReceiverRecording.CreateRelaunch(_recordingDestination, saved, result))
                ?? throw new IOException("Could not start Receiver.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            _recordingRestart = false;
            SetText(RecordingStatus, "Receiver stopped. Close this window and reopen DriveBench.exe.");
            ShowToast(ToastTone.Error, result ?? "Receiver couldn’t restart", saved == null ? null : "The recording remains in the recordings folder.");
            MessageBox.Show(this, "Receiver stopped safely but could not restart. Close this window and reopen DriveBench.exe.",
                "DriveBench", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private void OnOpenRecordings(object sender, RoutedEventArgs e)
    {
        try
        {
            string path = _recording.ActiveDirectory ?? _recording.SavedDirectory ?? ReceiverRecording.Root;
            Directory.CreateDirectory(path);
            using var opened = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        { ShowToast(ToastTone.Error, "Couldn’t open the recordings folder"); }
    }

    private void RecordControllerEvent(string state)
    {
        if (_controllerHistory.Count == 12) _controllerHistory.Dequeue();
        _controllerHistory.Enqueue($"{DateTimeOffset.Now:O} {state}");
    }

    private void OnCopyConnectionInfo(object sender, RoutedEventArgs e)
    {
        string transport = _boundAdapter == null ? "Receiver not listening" : _boundAdapter.Usb != null ? "Direct USB" : "Local network";
        string output = $"DriveBench Receiver {RemoteReceiver.Version}\n{transport}\n{_controllerSummary}";
        try { Clipboard.SetText(output); ShowToast(ToastTone.Success, "Connection information copied"); }
        catch (System.Runtime.InteropServices.ExternalException) { ShowToast(ToastTone.Error, "Couldn’t copy connection information", "Try again."); }
    }

    private readonly Queue<string> _connectionHistory = new();

    private void RecordConnection(string stage, ReceiverAdapter? adapter, int? port = null, Exception? error = null)
    {
        if (_connectionHistory.Count == 24) _connectionHistory.Dequeue();
        string cause = error switch
        {
            System.Net.Sockets.SocketException socket => $" socket={socket.SocketErrorCode} native={socket.NativeErrorCode}",
            null => "",
            _ => $" error={error.GetType().Name} hresult=0x{error.HResult:X8}"
        };
        _connectionHistory.Enqueue($"{DateTimeOffset.UtcNow:O} monotonic-us={MonoClock.Us} attempt={_connectionAttempt} " +
            $"stage={stage} transport={(adapter?.Usb != null || adapter == null && UsbSelected ? "USB" : "LAN")} " +
            $"adapter={adapter?.Id ?? "unknown"} local={adapter?.Address.ToString() ?? "unknown"} " +
            $"port={port ?? RemoteReceiver.DefaultControlPort}{cause}");
    }

    internal string WindowsSummary()
    {
        string internetEvents;
        lock (_lanInternetEvents) internetEvents = string.Join('\n', _lanInternetEvents);
        var receiver = _receiver;
        var listener = receiver?.ListeningEndpoint;
        var view = receiver?.View;
        var availability = _output.Availability;
        var readback = availability.Ready ? _host?.Readback ?? OutputReadback.Unavailable : OutputReadback.Unavailable;
        return WindowsExecutionProfile.Metadata("receiver", _recording.ActiveDirectory != null) + "\n" +
            $"Exported UTC: {DateTimeOffset.UtcNow:O}; monotonic-us={MonoClock.Us}\n" +
            $"Listener: {(listener == null ? "not listening" : listener.ToString())}\n" +
            $"LAN selection: {(LanSettings.ManualAdapterId == null ? "automatic" : "manual override")}; {_lanSharingReport}\n" +
            $"LAN discovery: {_discovery?.Status ?? "inactive"}\nWLAN: {_wifiLatency?.Report ?? _lastLanWlanReport}\n{internetEvents}\n" +
            $"Connection problem: {_connectionProblem ?? "none"}\n" +
            $"LAN discovery retirement pending: {LanDiscoveryDeferred}; Wi-Fi request deferred: {WifiRequestDeferred}\n" +
            $"Phone connected: {view?.Connected == true}\nControls active: {view?.Armed == true}\n" +
            $"Windows output ready: {availability.Ready} · {availability.Reason}\nWindows readback: {readback}\n" +
            "The phone's saved TCP destination and pre-TLS failures are available in the Android report.\n" +
            "\nConnection history (up to 24 events)\n" + string.Join('\n', _connectionHistory) +
            "\n" + (receiver?.ConnectionEvents ?? "") + "\n\nController history\n" + string.Join('\n', _controllerHistory) +
            (_startup == null ? "" : "\n\n" + _startup.Report(_recording.ActiveDirectory != null));
    }

    internal void SetExportBusy(bool busy)
    {
        DiagnosticsButton.IsEnabled = !busy;
        DiagnosticsOperation.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
        DiagnosticsSubtitle.Visibility = busy ? Visibility.Hidden : Visibility.Visible;
    }

    private async void OnExportDiagnostics(object sender, RoutedEventArgs e)
    {
        if (!_diagnosticsExport.IsCompleted || _closing) return;
        var picker = new SaveFileDialog
        {
            Title = "Export Windows diagnostics", Filter = "ZIP archive (*.zip)|*.zip",
            FileName = $"DriveBench-Windows-{DateTime.Now:yyyyMMdd-HHmmss}.zip"
        };
        if (picker.ShowDialog(this) != true) return;
        EnsurePage(HelpPanel);
        SetExportBusy(true);
        var journal = _flightJournal;
        string summary = WindowsSummary();
        try
        {
            _diagnosticsExport = Task.Run(() =>
            {
                if (journal != null)
                    journal.Export(picker.FileName, zip => { _admissionTrace?.WriteZipEntries(zip); AddSummary(zip); });
                else
                {
                    string partial = picker.FileName + $".{Guid.NewGuid():N}.partial";
                    try
                    {
                        using (var zip = ZipFile.Open(partial, ZipArchiveMode.Create)) AddSummary(zip);
                        File.Move(partial, picker.FileName, overwrite: true);
                    }
                    finally { if (File.Exists(partial)) File.Delete(partial); }
                }
            });
            await _diagnosticsExport;
            ShowToast(ToastTone.Success, "Diagnostics ready", "The Windows diagnostics ZIP was saved.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { ShowToast(ToastTone.Error, "Couldn’t save Windows diagnostics", "Choose a writable folder."); }
        finally { if (!_closing) SetExportBusy(false); }

        void AddSummary(ZipArchive zip)
        {
            using var writer = new StreamWriter(zip.CreateEntry("windows-summary.txt").Open());
            writer.WriteLine("Windows Receiver diagnostics. Android recordings are exported separately on the phone.");
            writer.WriteLine(summary);
        }
    }
}
