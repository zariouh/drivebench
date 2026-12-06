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
    private FrameworkElement? _activeView;
    private Size _preferredSize;

    private bool Confirm(string title, string description, string action, bool destructive = false) =>
        new ReceiverConfirmation(this, title, description, action, destructive).ShowDialog() == true;

    private void FitWorkArea()
    {
        var monitor = ReadMonitorWorkArea(this);
        var maximum = monitor?.Size ?? SystemParameters.WorkArea.Size;
        var preferred = _preferredSize.IsEmpty || _preferredSize.Width <= 0
            ? new Size(Width, Height) : _preferredSize;
        Width = Math.Min(preferred.Width, maximum.Width);
        Height = Math.Min(preferred.Height, maximum.Height);
        if (monitor is { } targetMonitor)
            Dispatcher.InvokeAsync(() => KeepCaptionOnScreen(targetMonitor.Window, targetMonitor.Work),
                System.Windows.Threading.DispatcherPriority.Loaded);
    }

    internal static double MonitorWorkAreaWidth(Window window) =>
        ReadMonitorWorkArea(window)?.Size.Width ?? SystemParameters.WorkArea.Width;

    private static (IntPtr Window, MonitorEdges Work, Size Size)? ReadMonitorWorkArea(Window window)
    {
        if (PresentationSource.FromVisual(window) is not HwndSource { CompositionTarget: { } target } hwnd) return null;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd.Handle, 2), ref info)) return null;
        var work = info.Work;
        var maximum = target.TransformFromDevice.Transform(new Point(work.Right - work.Left, work.Bottom - work.Top));
        return (hwnd.Handle, work, new Size(maximum.X, maximum.Y));
    }

    private static void KeepCaptionOnScreen(IntPtr window, MonitorEdges work)
    {
        if (!GetWindowRect(window, out var actual)) return;
        int left = Math.Clamp(actual.Left, work.Left, Math.Max(work.Left, work.Right - (actual.Right - actual.Left)));
        int top = Math.Clamp(actual.Top, work.Top, Math.Max(work.Top, work.Bottom - (actual.Bottom - actual.Top)));
        const uint keepSize = 0x0001, keepZOrder = 0x0004, doNotActivate = 0x0010;
        if (left != actual.Left || top != actual.Top)
            _ = SetWindowPos(window, IntPtr.Zero, left, top, 0, 0, keepSize | keepZOrder | doNotActivate);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorEdges { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public MonitorEdges Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out MonitorEdges rectangle);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int left, int top, int width, int height, uint flags);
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
            UpdateComposition();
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
            UpdateComposition();
        }
    }

    private void OnWindowStateChanged(object? sender, EventArgs args)
    {
        if (IsLoaded && WindowState != WindowState.Minimized) Refresh();
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (Body == null) return;
        UpdateComposition();
    }

    private void UpdateComposition()
    {
        if (Body == null) return;
        bool compact = ActualWidth < 480 || ActualHeight < 420 ||
                       (double)FindResource("HeadlineSize") > 40;
        Status.SetResourceReference(TextBlock.FontSizeProperty, compact ? "CompactHeadlineSize" : "HeadlineSize");
        Body.SetResourceReference(FrameworkElement.MarginProperty, compact ? "SmallPageInset" : "PageInset");
        Footer.SetResourceReference(FrameworkElement.MarginProperty, compact ? "SmallFooterInset" : "FooterInset");
        SessionBand.SetResourceReference(Border.PaddingProperty, compact ? "CompactFactInset" : "FactInset");
        SessionFacts.Columns = ActualWidth < 380 ? 1 : 2;
        UpdatePairingLayout();
    }

    private void UpdatePairingLayout()
    {
        if (QrCard == null || ActualWidth <= 0) return;
        var pageTitleSize = (double)FindResource("SectionSize");
        bool shortWindow = ActualHeight < 380;
        bool separateInstructions = ActualWidth < 400 || ActualHeight < 360 || pageTitleSize > 35;
        if (separateInstructions && PairInstructionsSection.Content == null)
        {
            PairLayout.Children.Remove(PairStory);
            PairInstructionsSection.Content = PairStory;
        }
        else if (!separateInstructions && ReferenceEquals(PairInstructionsSection.Content, PairStory))
        {
            PairInstructionsSection.Content = null;
            PairLayout.Children.Add(PairStory);
        }
        bool showScanHeading = separateInstructions && !shortWindow && pageTitleSize <= 46;
        SetVisible(PairScanHeading, showScanHeading && QrCard.Visibility == Visibility.Visible);
        SetVisible(PairMethod, !shortWindow);
        PairTitle.Style = (Style)FindResource(shortWindow && pageTitleSize > 35 ? "GroupTitle" : "SectionTitle");
        Grid.SetColumn(QrCard, separateInstructions ? 0 : 1);
        PairStory.SetResourceReference(FrameworkElement.MarginProperty, separateInstructions ? "NoInset" : "ColumnGap");
        QrCard.Width = QrFrame.Width = ActualWidth < 460 || ActualHeight < 410 ? 144 : 160;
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

    private ReceiverPage CurrentPage => _activeView as ReceiverPage ??
        (SessionPanel.Visibility == Visibility.Visible ? SessionPanel : SetupPanel);

    private void PlaceConnectionHeading(ReceiverPage page)
    {
        if (ReferenceEquals(ConnectionHeading.Parent, page)) return;
        (ConnectionHeading.Parent as Panel)?.Children.Remove(ConnectionHeading);
        page.Children.Insert(0, ConnectionHeading);
        page.SelectPage(0);
    }

    private void UpdatePagination()
    {
        var page = CurrentPage;
        SetVisible(Pager, page.PageCount > 1);
        SetText(PageNumber, $"{page.PageIndex + 1} / {page.PageCount}");
        PreviousPage.IsEnabled = page.PageIndex > 0;
        NextPage.IsEnabled = page.PageIndex < page.PageCount - 1;
    }

    private void OnPaginationChanged(object? sender, EventArgs args)
    {
        if (ReferenceEquals(sender, CurrentPage)) UpdatePagination();
    }

    private void OnPreviousPage(object sender, RoutedEventArgs args) => CurrentPage.SelectPage(CurrentPage.PageIndex - 1);
    private void OnNextPage(object sender, RoutedEventArgs args) => CurrentPage.SelectPage(CurrentPage.PageIndex + 1);

    private void ShowPage(FrameworkElement page)
    {
        if (!ReferenceEquals(_activeView, page))
        {
            _activeView = page;
            CurrentPage.SelectPage(0);
        }
        foreach (var panel in new FrameworkElement[] { ConnectionPanel, AdapterPanel, PairPanel, PreviewPanel,
                     SettingsPanel, TrustedPanel, HelpPanel, RecordingPanel, BuildPanel })
            SetVisible(panel, ReferenceEquals(panel, page));
        bool home = ReferenceEquals(page, ConnectionPanel) && !_editingConnection;
        SetVisible(BackButton, !home && page != PairPanel);
        SetVisible(SettingsButton, home);
        SetVisible(HelpButton, home);
        SetVisible(CancelPairingButton, page == PairPanel);
        SetVisible(DisconnectButton, home && _receiver?.View.Connected == true);
        Refresh();
        UpdatePagination();
    }

    private void OnSettings(object sender, RoutedEventArgs args) { _editingConnection = false; ShowPage(SettingsPanel); ThemePicker.Focus(); }
    private void OnHelp(object sender, RoutedEventArgs args) { ShowPage(HelpPanel); OpenTimingButton.Focus(); }
    private void OnShowRecording(object sender, RoutedEventArgs args) { ShowPage(RecordingPanel); RecordingButton.Focus(); }
    private void OnShowBuild(object sender, RoutedEventArgs args) => ShowPage(BuildPanel);
    private void OnShowPreview(object sender, RoutedEventArgs args)
    {
        ShowPage(PreviewPanel);
        PresentControls(_host?.CurrentObservation);
        BackButton.Focus();
    }

    private void OnBack(object sender, RoutedEventArgs args)
    {
        if (AdapterPanel.IsVisible)
        {
            ShowPage(ConnectionPanel);
            Adapters.Focus();
            return;
        }
        if (RecordingPanel.IsVisible || BuildPanel.IsVisible)
        {
            OnHelp(sender, args);
            return;
        }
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
        PlaceConnectionHeading(SetupPanel);
        SetVisible(DisconnectButton, false);
        UpdatePagination();
        await LoadAdaptersAsync();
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
        SetVisible(PairScanHeading, false);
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
        bool leavingSetup = SessionPanel.Visibility != Visibility.Visible;
        SetVisible(SetupPanel, false);
        SetVisible(TransportLabel, true);
        SetVisible(SessionPanel, true);
        if (leavingSetup)
        {
            PlaceConnectionHeading(SessionPanel);
            if (ReferenceEquals(CurrentPage, SessionPanel)) UpdatePagination();
        }
        SetVisible(NewQrButton, !view.Connected && !state.UsbLost);
        SetVisible(FixConnectionButton, state.UsbLost || _bindingChanged);
        SetVisible(DisconnectButton, ConnectionPanel.IsVisible && view.Connected);
        bool usb = state.UsbLost || _boundAdapter?.Usb != null;
        bool showComputer = !view.Connected && !view.Authenticating && !state.UsbLost;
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
        SetText(PhoneLabel, view.Connected ? view.PhoneName ?? "Controller phone" : "Phone");
        SetText(Details, view.Authenticating ? "Authenticating" : view.Connected ? "Connected" : "Disconnected");
        ApplyStatusTone(state.Tone);
        if (PreviewPanel.IsVisible) PresentControls(_host?.CurrentObservation);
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
