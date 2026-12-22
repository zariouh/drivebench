using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Windows;
using DriveBench.Core;

namespace DriveBench.Receiver;

public partial class App : Application
{
    private Mutex? _instance;
    private bool _ownsInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        long startupEntered = Stopwatch.GetTimestamp();
        base.OnStartup(e);
        var request = ReceiverRecording.ReadStartup();
        var startup = new ReceiverStartup(request.IsRestart);
        startup.Mark(StartupPoint.ApplicationStartup);
        startup.Mark(StartupPoint.OnStartupEntered, startupEntered);
        using var user = WindowsIdentity.GetCurrent();
        _instance = new Mutex(false, $@"Local\DriveBench.Receiver.{user.User?.Value}");
        try { _ownsInstance = _instance.WaitOne(request.IsRestart ? TimeSpan.FromSeconds(10) : TimeSpan.Zero); }
        catch (AbandonedMutexException) { _ownsInstance = true; }
        if (!_ownsInstance)
        {
            MessageBox.Show("A DriveBench Receiver is already open. Close that window before opening another copy.",
                "DriveBench", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(1);
            return;
        }
        startup.Mark(StartupPoint.InstanceAcquired);
        var recording = ReceiverRecording.Open(request);
#if DB11
        if (recording.ActiveDirectory != null) DriveBench.Transport.RemoteReceiver.InitializeDiagnostics();
#endif
        startup.Mark(StartupPoint.RecordingConfigured);
        startup.Mark(StartupPoint.ApplicationResourcesStarted);
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/DriveBench.Receiver;component/Themes/Controls.xaml", UriKind.Relative)
        });
        startup.Mark(StartupPoint.ApplicationResourcesLoaded);
        if (Debugger.IsAttached)
            Trace.WriteLine(WindowsExecutionProfile.Metadata("receiver", recording.ActiveDirectory != null));
        startup.Mark(StartupPoint.WindowCreationStarted);
        MainWindow = new MainWindow(recording, startup: startup);
        startup.Mark(StartupPoint.WindowShowStarted);
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_ownsInstance) _instance!.ReleaseMutex();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
