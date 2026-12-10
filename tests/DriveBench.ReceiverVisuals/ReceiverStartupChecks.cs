using System.IO;
using System.Net;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using DriveBench.Receiver;
using DriveBench.Transport;

internal static class ReceiverStartupChecks
{
    private static readonly ReceiverAdapter Adapter = new("fixture-lan", IPAddress.Loopback, "Local test", null);

    internal static void Run(string packagedHost)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/DriveBench.Receiver;component/Themes/Controls.xaml", UriKind.Relative)
        });
        Exception? failure = null;
        app.Startup += async (_, _) =>
        {
            try
            {
                await VerifyPackageRetry(packagedHost);
                await VerifyHostFailure();
                await VerifyCloseDuringPreparation(packagedHost);
            }
            catch (Exception error) { failure = error; }
            finally { app.Shutdown(); }
        };
        app.Run();
        if (failure != null) throw new InvalidOperationException("Receiver startup fault tests failed.", failure);
    }

    private static async Task VerifyPackageRetry(string host)
    {
        // The workflow supplies a disposable extraction, separate from the release ZIP.
        string backup = host + ".missing-host-test";
        File.Move(host, backup);
        var startup = new ReceiverStartup(recordingRestart: false);
        var window = Open(host, startup);
        try
        {
            try { await Prepare(window); }
            finally { File.Move(backup, host); }
            Check(Field(window, "_receiver") == null && !startup.Reached(StartupPoint.ListenerReady) &&
                window.WindowsSummary().Contains("First failure: package IOException"),
                "missing Host is reported before binding the listener");

            await Prepare(window);
            Check(Field(window, "_receiver") is RemoteReceiver { ListeningEndpoint: not null } &&
                Field(window, "_host") is HostConnection { CanArm: true },
                "the same Receiver can retry after the package is repaired");
        }
        finally { await Close(window); }
        Console.WriteLine("PASS missing Host is reported without opening a listener, then a retry starts the actual dry-run Host");
    }

    private static async Task VerifyHostFailure()
    {
        string brokenExecutable = Path.GetTempFileName();
        var startup = new ReceiverStartup(recordingRestart: false);
        var window = Open(brokenExecutable, startup);
        try
        {
            await Prepare(window);
            Check(startup.Reached(StartupPoint.ListenerReady) && !startup.Reached(StartupPoint.ControllerReported) &&
                Field(window, "_host") == null && window.WindowsSummary().Contains("First failure: controller Win32Exception"),
                "failed Host launch leaves the listener distinct from controller readiness");
        }
        finally
        {
            await Close(window);
            File.Delete(brokenExecutable);
        }
        Console.WriteLine("PASS failed Host launch is represented separately from listener readiness");
    }

    private static async Task VerifyCloseDuringPreparation(string host)
    {
        var startup = new ReceiverStartup(recordingRestart: false);
        var window = Open(host, startup);
        var preparing = Prepare(window);
        foreach (string name in new[] { "HelpPanel", "TrustedPanel", "SettingsPanel", "ConnectionPanel", "SettingsPanel" })
            Invoke(window, "ShowPage", window.FindName(name)!);
        bool stopProtected = window.FindName("StopButton") is Button { IsEnabled: false };
        await Close(window);
        await preparing;
        Check(stopProtected, "explicit Stop is guarded during preparation");
        Check(Field(window, "_receiver") == null && Field(window, "_host") == null &&
            !startup.Reached(StartupPoint.HostCreated) &&
            window.WindowsSummary().Contains("Automatic preparation: closed during preparation"),
            "the rapid navigation and close retire in-flight preparation before Host creation");
        Console.WriteLine("PASS rapid navigation, Stop protection, and graceful close during preparation");
    }

    private static MainWindow Open(string host, ReceiverStartup startup)
    {
        var window = new MainWindow(new(null, null, null), loadConnection: false, Path.GetFullPath(host), startup);
        GetField("_autoPreparePending").SetValue(window, true);
        window.Show();
        return window;
    }

    private static Task Prepare(MainWindow window) =>
        ((Task)Invoke(window, "QueueConnection", Adapter, false, true)!).WaitAsync(TimeSpan.FromSeconds(15));

    private static async Task Close(MainWindow window)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        window.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(12));
    }

    private static FieldInfo GetField(string name) => typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static object? Field(MainWindow window, string name) => GetField(name).GetValue(window);
    private static object? Invoke(MainWindow window, string name, params object[] args) =>
        typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
