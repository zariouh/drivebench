using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DriveBench.Core;
using DriveBench.Transport;

namespace DriveBench.Receiver;

public partial class MainWindow
{
    private static readonly string LocalConnectionSummary = $"{Environment.MachineName} · Local network";
    private static readonly string UsbConnectionSummary = $"{Environment.MachineName} · Direct USB";
    private StatusTone? _tone;
    private OutputReadback? _lastReadback;
    private bool _darkCaption;

    private bool Confirm(string title, string description, string action, bool destructive = false) =>
        new ReceiverConfirmation(this, title, description, action, destructive).ShowDialog() == true;

    private void FitWorkArea()
    {
        var area = SystemParameters.WorkArea;
        if (PresentationSource.FromVisual(this) is HwndSource { CompositionTarget: { } target } hwnd)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(MonitorFromWindow(hwnd.Handle, 2), ref info))
            {
                var work = info.Work;
                var maximum = target.TransformFromDevice.Transform(new Point(work.Right - work.Left, work.Bottom - work.Top));
                area = new Rect(0, 0, maximum.X, maximum.Y);
            }
        }
        MinWidth = Math.Min(424, area.Width);
        MinHeight = Math.Min(380, area.Height);
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorEdges { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public MonitorEdges Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    private void OnWindowDpiChanged(object sender, DpiChangedEventArgs args) => Dispatcher.InvokeAsync(FitWorkArea);

    private void ApplyCaptionAppearance()
    {
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            int dark = _darkCaption ? 1 : 0;
            _ = DwmSetWindowAttribute(source.Handle, 20, ref dark, sizeof(int));
        }
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (ThemePicker.SelectedIndex >= 0)
        {
            var theme = (ReceiverTheme)ThemePicker.SelectedIndex;
            _darkCaption = ReceiverAppearance.Apply(Application.Current.Resources, theme);
            ApplyCaptionAppearance();
            UpdatePairingLayout();
            if (_preferences.Theme != theme) { _preferences = _preferences with { Theme = theme }; SavePreferences(); }
        }
    }

    private void OnSystemAppearanceChanged(object? sender, PropertyChangedEventArgs args) =>
        Dispatcher.InvokeAsync(UpdateAppearance);
    private void OnUserPreferenceChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs args) =>
        Dispatcher.InvokeAsync(UpdateAppearance);

    private void UpdateAppearance()
    {
        if (!_closing && ThemePicker.SelectedIndex >= 0)
        {
            _darkCaption = ReceiverAppearance.Apply(Application.Current.Resources, (ReceiverTheme)ThemePicker.SelectedIndex);
            ApplyCaptionAppearance();
            UpdatePairingLayout();
        }
    }

    private void OnWindowStateChanged(object? sender, EventArgs args)
    {
        if (IsLoaded && WindowState != WindowState.Minimized) Refresh();
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (Body == null || !args.WidthChanged) return;
        bool compact = ActualWidth < 550;
        double gutter = compact ? 15 : 26;
        Body.Margin = new Thickness(gutter, compact ? 15 : 22, gutter, 16);
        BrandBar.Margin = new Thickness(gutter, 12, gutter, 12);
        Footer.Padding = new Thickness(gutter - 9, 6, gutter - 8, 0);
        SessionPanel.Margin = new Thickness(0, compact ? 13 : 20, 0, 0);
        SessionBand.Padding = compact ? new Thickness(0, 8, 0, 4) : new Thickness(0, 14, 0, 10);
        SessionFacts.Columns = compact ? 1 : 2;
        PhoneFact.Margin = compact ? new Thickness(0, 0, 0, 6) : new Thickness(0, 0, 14, 8);
        ControllerFact.Margin = new Thickness(0, 0, 0, compact ? 4 : 8);
        SetVisible(BrandRole, ActualWidth >= 482);
        SetVisible(SetupIllustration, !compact && _receiver == null);
        HelpButton.Content = compact ? "Help" : "Help & diagnostics";
        DisconnectButton.Content = compact ? "Disconnect" : "Disconnect phone";
        var navPadding = new Thickness(compact ? 6 : 10, 8, compact ? 6 : 10, 8);
        var navMargin = new Thickness(0, 0, compact ? 4 : 8, 6);
        SettingsButton.Padding = HelpButton.Padding = navPadding;
        SettingsButton.Margin = HelpButton.Margin = navMargin;
        DisconnectButton.Padding = compact ? new Thickness(8, 8, 8, 8) : new Thickness(14, 8, 14, 8);
        DisconnectButton.Margin = compact ? new Thickness(3, 0, 2, 5) : new Thickness(5, 0, 8, 5);
        UpdatePairingLayout();
    }

    private void UpdatePairingLayout()
    {
        if (QrCard == null || ActualWidth <= 0) return;
        bool narrow = ActualWidth < 550;
        bool stackPairing = ActualWidth < 390 || narrow && PairTitle.FontSize > 44;
        Grid.SetColumn(QrCard, stackPairing ? 0 : 1);
        Grid.SetRow(QrCard, stackPairing ? 1 : 0);
        QrCard.Margin = stackPairing ? new Thickness(0, 12, 0, 0) : default;
        PairStory.Margin = stackPairing ? default : new Thickness(0, 0, narrow ? 14 : 20, 0);
        QrFrame.Width = narrow && !stackPairing ? 144 : 192;
    }

    private void ApplyStatusTone(StatusTone tone)
    {
        if (_tone == tone) return;
        _tone = tone;
        var (brush, icon) = tone switch
        {
            StatusTone.Good => ("GoodBrush", "ActiveGlyph"),
            StatusTone.Warning => ("WarningBrush", "WarningGlyph"),
            StatusTone.Error => ("ErrorBrush", "FailureGlyph"),
            _ => ("TextBrush", null)
        };
        Status.SetResourceReference(TextBlock.ForegroundProperty, brush);
        SetVisible(StatusIcon, icon != null);
        if (icon != null)
        {
            StatusIcon.SetResourceReference(System.Windows.Shapes.Path.StrokeProperty, brush);
            StatusIcon.Data = (Geometry)FindResource(icon);
        }
    }

    private static void SetText(TextBlock element, string text)
    {
        if (element.Text == text) return;
        element.Text = text;
        if (element.IsVisible && AutomationProperties.GetLiveSetting(element) != AutomationLiveSetting.Off &&
            AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(element)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private static void SetVisible(UIElement element, bool visible)
    {
        var value = visible ? Visibility.Visible : Visibility.Collapsed;
        if (element.Visibility != value) element.Visibility = value;
    }

    private void ShowPage(FrameworkElement page)
    {
        foreach (var panel in new FrameworkElement[] { ConnectionPanel, PairPanel, SettingsPanel, TrustedPanel, HelpPanel })
            SetVisible(panel, ReferenceEquals(panel, page));
        bool home = ReferenceEquals(page, ConnectionPanel) && !_editingConnection;
        SetVisible(BackButton, !home && page != PairPanel);
        SetVisible(SettingsButton, home);
        SetVisible(HelpButton, home);
        SetVisible(CancelPairingButton, page == PairPanel);
        SetVisible(DisconnectButton, home && _receiver?.View.Connected == true);
        BodyScroll.ScrollToTop();
        Refresh();
    }

    private void OnSettings(object sender, RoutedEventArgs args) { _editingConnection = false; ShowPage(SettingsPanel); ThemePicker.Focus(); }
    private void OnHelp(object sender, RoutedEventArgs args) { ShowPage(HelpPanel); RecordingButton.Focus(); }
    private void OnBack(object sender, RoutedEventArgs args)
    {
        bool settings = TrustedPanel.IsVisible || _editingConnection;
        _editingConnection = false;
        ShowPage(settings ? SettingsPanel : ConnectionPanel);
        if (settings) ThemePicker.Focus();
        else SettingsButton.Focus();
    }
    private async void OnConnectionSettings(object sender, RoutedEventArgs args)
    {
        _autoPreparePending = false;
        _editingConnection = true;
        ShowPage(ConnectionPanel);
        SetVisible(SetupPanel, true);
        SetVisible(SessionPanel, false);
        SetVisible(DisconnectButton, false);
        await LoadAdaptersAsync();
    }
    private void OnPreviewChanged(object sender, RoutedEventArgs args)
    {
        Refresh();
        Dispatcher.InvokeAsync(() =>
        {
            if (ControlsPreview.IsExpanded && PreviewDetails.IsVisible) PreviewDetails.BringIntoView();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnDriverHelp(object sender, RoutedEventArgs args)
    {
        if (MessageBox.Show(this, "Open the official ViGEmBus download page? After installing the driver, reopen Receiver.",
            "Set up the Xbox controller", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try { Process.Start(new ProcessStartInfo("https://github.com/nefarius/ViGEmBus/releases") { UseShellExecute = true }); }
        catch (Win32Exception) { SetText(DiagnosticStatus, "Could not open the browser. Look for ViGEmBus releases on GitHub."); }
    }

    private void ClearPairingVisual()
    {
        _pairText = null;
        PairQr.Source = null;
        SetVisible(QrFrame, false);
        SetVisible(CopyButton, false);
    }

    private void OnCancelPair(object sender, RoutedEventArgs args)
    {
        _receiver?.CancelPairing(_qrUntil);
        ClearPairingVisual();
        ShowPage(ConnectionPanel);
    }

    private void OnKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Escape || ConnectionPanel.IsVisible && !_editingConnection) return;
        if (PairPanel.IsVisible) OnCancelPair(sender, args);
        else OnBack(sender, args);
        args.Handled = true;
    }

    private void ApplyPresentation(ReceiverPresentation state, ReceiverView view, OutputReadback readback)
    {
        if (_editingConnection || _stopping) return;
        SetVisible(SetupPanel, false);
        SetVisible(SetupIllustration, false);
        SetVisible(TransportLabel, true);
        SetVisible(SessionPanel, true);
        SetVisible(NewQrButton, !view.Connected);
        SetVisible(DisconnectButton, ConnectionPanel.IsVisible && view.Connected);
        bool usb = _boundAdapter?.Usb != null;
        bool showComputer = !view.Connected && !view.Authenticating && !(_receiver?.UsbLost ?? false);
        SetText(TransportLabel, (usb, showComputer) switch
        {
            (true, true) => UsbConnectionSummary,
            (true, false) => "Direct USB",
            (false, true) => LocalConnectionSummary,
            _ => "Local network"
        });
        SetText(Status, state.Headline);
        string controls = view.Connected && view.Armed && readback is OutputReadback.VerificationUnavailable or OutputReadback.PersistentMismatch
            ? " Controls remain active." : "";
        SetText(StatusHint, state.Detail + controls);
        SetText(Output, state.Controller);
        SetText(HelpControllerStatus, state.Controller);
        if (_lastReadback != readback)
        {
            _lastReadback = readback;
            RecordControllerEvent(state.Controller);
        }
        SetText(Details, view.Authenticating ? "Completing authenticated connection" : view.Connected
            ? $"{view.PhoneName ?? "Controller phone"} · Connected"
            : "Phone disconnected");
        ApplyStatusTone(state.Tone);
        if (ConnectionPanel.IsVisible && ControlsPreview.IsExpanded) PresentControls(_host?.CurrentObservation);
    }

    private void PresentControls(ObservedController? observed)
    {
        SetText(PreviewSource, observed.HasValue ? "Observed Windows controller output" : "Windows controller observation unavailable");
        SetVisible(SteeringText, observed.HasValue);
        SetVisible(SteeringPreview, observed.HasValue);
        SetVisible(ThrottleText, observed.HasValue);
        SetVisible(ThrottlePreview, observed.HasValue);
        SetVisible(BrakeText, observed.HasValue);
        SetVisible(BrakePreview, observed.HasValue);
        if (observed is not { } report) return;

        int steering = Math.Clamp((int)Math.Round(report.LeftX * 100d / short.MaxValue), -100, 100);
        int throttle = report.Throttle * 100 / byte.MaxValue;
        int brake = report.Brake * 100 / byte.MaxValue;
        if (SteeringPreview.Value != steering) SteeringPreview.Value = steering;
        if (ThrottlePreview.Value != throttle) ThrottlePreview.Value = throttle;
        if (BrakePreview.Value != brake) BrakePreview.Value = brake;
        SetText(SteeringText, steering == 0 ? "Steering · Center" : $"Steering · {Math.Abs(steering)}% {(steering < 0 ? "left" : "right")}");
        SetText(ThrottleText, $"Throttle · {throttle}%");
        SetText(BrakeText, $"Brake · {brake}%");
    }
}
