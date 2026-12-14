using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using DriveBench.Receiver;

internal static class ReceiverToastChecks
{
    internal static void Run(string output)
    {
        Directory.CreateDirectory(output);
        using var display = ReferenceDisplay.Prepare();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/DriveBench.Receiver;component/Themes/Controls.xaml", UriKind.Relative)
        });
        var window = new MainWindow(new(null, null, null), loadConnection: false);
        window.Show();

        T Element<T>(string name) => (T)window.FindName(name);
        var workspace = Element<ScrollViewer>("Workspace");
        var overlay = Element<FrameworkElement>("ToastOverlay");
        var close = Element<Button>("ToastClose");
        var frame = Element<FrameworkElement>("WorkspaceFrame");
        var title = Element<TextBlock>("ToastTitle");

        PumpFor(250);
        var adapter = Element<FrameworkElement>("AdapterName");
        var status = Element<FrameworkElement>("Status");
        object Geometry() => (workspace.PointToScreen(new()), frame.PointToScreen(new()),
            adapter.PointToScreen(new()), status.PointToScreen(new()), workspace.VerticalOffset,
            workspace.RenderSize, frame.RenderSize, window.RestoreBounds);
        object baseline = Geometry();
        int frames = 0;
        bool moved = false;
        void Observe(object? sender, EventArgs e)
        {
            frames++;
            moved |= !baseline.Equals(Geometry());
        }
        void Watch(int ms)
        {
            System.Windows.Media.CompositionTarget.Rendering += Observe;
            window.LayoutUpdated += Observe;
            try { PumpFor(ms); }
            finally
            {
                window.LayoutUpdated -= Observe;
                System.Windows.Media.CompositionTarget.Rendering -= Observe;
            }
            Require(!moved && baseline.Equals(Geometry()), "underlying screen coordinates and scroll stay fixed");
        }
        foreach (var theme in new[] { ReceiverTheme.Dark, ReceiverTheme.Light })
        {
            ReceiverAppearance.Apply(app.Resources, theme);
            window.UpdateLayout();
            PumpFor(150);
            baseline = Geometry();
            var before = workspace.RenderSize;
            var contentBefore = frame.RenderSize;
            foreach (var (tone, heading, detail) in new[]
            {
                (MainWindow.ToastTone.Information, "Recording available", "You can export the recording in Diagnostics."),
                (MainWindow.ToastTone.Success, "Diagnostics ready", "The Windows diagnostics ZIP was saved."),
                (MainWindow.ToastTone.Warning, "Connection needs confirmation", "Review the local network before connecting."),
                (MainWindow.ToastTone.Error, "Receiver couldn’t listen", "Check the local connection and try again.")
            })
            {
                window.ShowToast(tone, heading, detail);
                Watch(220);
                var top = overlay.TranslatePoint(new(), workspace).Y;
                Require(top >= 0 && top < 32, "top of workspace below caption");
                NativeCapture.Save(window, Path.Combine(output, $"{theme}-{tone}.png"));
                Require(overlay.IsVisible && title.Text == heading, "each new message replaces the previous message");
                Require(workspace.RenderSize == before && frame.RenderSize == contentBefore, "toast did not change workspace geometry");
            }
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Watch(210);
            Require(!overlay.IsVisible, "close button hides toast");
        }
        Require(AutomationProperties.GetName(close) == "Dismiss notification" &&
            AutomationProperties.GetLiveSetting(title) == AutomationLiveSetting.Polite, "live region and close have accessibility metadata");
        ReceiverAppearance.Apply(app.Resources, ReceiverTheme.System, highContrast: true);
        window.ShowToast(MainWindow.ToastTone.Warning, "Connection needs confirmation", "Check your selected network.");
        NativeCapture.Save(window, Path.Combine(output, "system-high-contrast.png"));

        PumpFor(200);
        baseline = Geometry();
        var clock = Stopwatch.StartNew();
        window.ShowToast(MainWindow.ToastTone.Error, "Original failure", backgroundKey: "test-failure");
        Watch(2200);
        window.ShowToast(MainWindow.ToastTone.Error, "Repeated failure", backgroundKey: "test-failure");
        Require(title.Text == "Original failure" && overlay.IsVisible, "identical event does not replace or renew a toast");
        Watch(2150);
        Require(clock.ElapsedMilliseconds >= 4000 && !overlay.IsVisible, "toast expired at its original deadline");
        window.ShowToast(MainWindow.ToastTone.Error, "Repeated failure", backgroundKey: "test-failure");
        Require(!overlay.IsVisible, "background refresh cannot reopen an expired toast");
        PumpFor(1800);
        baseline = Geometry();
        window.ShowToast(MainWindow.ToastTone.Success, "Recovered", new string('W', 140));
        Watch(220);
        Require(frames > 0, "layout and render samples collected");
        Require(overlay.IsVisible && title.Text == "Recovered", "a genuinely new notification appears");
        window.Close();
        PumpFor(60);
        Require(!overlay.IsVisible, "closing clears the active overlay");
        app.Shutdown();
        Console.WriteLine("PASS native WPF toast capture, accessibility metadata, unchanged layout, timer, deduplication, replacement and close");
    }

    private static void PumpFor(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }
}
